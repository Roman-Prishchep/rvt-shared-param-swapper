using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;

namespace RvtParamSwapper.Core.Binary
{
    public sealed class BinarySharedParamRecord
    {
        [JsonPropertyName("guid")]
        public string Guid { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("element_id")]
        public long? ElementId { get; set; }

        [JsonPropertyName("group_forge_id")]
        public string GroupForgeId { get; set; } = string.Empty;

        [JsonPropertyName("spec_forge_id")]
        public string SpecForgeId { get; set; } = string.Empty;

        [JsonPropertyName("fop_data_type")]
        public string FopDataType { get; set; } = string.Empty;

        [JsonPropertyName("storage_type")]
        public string StorageType { get; set; } = "Unknown";

        [JsonPropertyName("stream_path")]
        public string StreamPath { get; set; } = string.Empty;

        [JsonPropertyName("chunk_index")]
        public int? ChunkIndex { get; set; }

        [JsonPropertyName("offset")]
        public int Offset { get; set; }

        [JsonPropertyName("is_active_in_global_latest")]
        public bool IsActiveInGlobalLatest { get; set; }

        [JsonPropertyName("data_category")]
        public string DataCategory { get; set; } = string.Empty;

        [JsonPropertyName("class_tag")]
        public ushort? ClassTag { get; set; }

        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;
    }

    public sealed class BinaryParamInventory
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        [JsonPropertyName("file_path")]
        public string FilePath { get; set; } = string.Empty;

        [JsonPropertyName("revit_version")]
        public string? RevitVersion { get; set; }

        [JsonPropertyName("revit_year")]
        public int? RevitYear { get; set; }

        [JsonPropertyName("profile_source")]
        public string ProfileSource { get; set; } = RevitProfileSource.BuiltIn.ToString();

        [JsonPropertyName("is_workshared")]
        public bool? IsWorkshared { get; set; }

        [JsonPropertyName("worksharing_status")]
        public string? WorksharingStatus { get; set; }

        [JsonPropertyName("total_records")]
        public int TotalRecords => Records.Count;

        [JsonPropertyName("active_records")]
        public int ActiveRecordsCount => Records.Count(r => r.IsActiveInGlobalLatest);

        [JsonPropertyName("records")]
        public List<BinarySharedParamRecord> Records { get; set; } = new List<BinarySharedParamRecord>();

        [JsonPropertyName("warnings")]
        public List<string> Warnings { get; set; } = new List<string>();

        [JsonIgnore]
        public Dictionary<string, List<BinarySharedParamRecord>> ByGuid { get; set; } =
            new Dictionary<string, List<BinarySharedParamRecord>>(StringComparer.Ordinal);

        public List<BinarySharedParamRecord> ActiveRecords() =>
            Records.Where(r => r.IsActiveInGlobalLatest).ToList();

        public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
    }

    /// <summary>
    /// GUID binary representations helper (Windows Mixed-Endian bytes_le and revit.local.shared UTF-16LE).
    /// </summary>
    public static class GuidBinaryUtils
    {
        public static byte[] GuidToBytesLe(string guidStr)
        {
            string norm = GuidNormalizer.Normalize(guidStr);
            return System.Guid.Parse(norm).ToByteArray();
        }

        public static string BytesLeToGuid(byte[] raw, int offset = 0)
        {
            if (raw == null) throw new ArgumentNullException(nameof(raw));
            if (offset < 0 || offset + 16 > raw.Length) throw new ArgumentOutOfRangeException(nameof(offset));
            byte[] slice = new byte[16];
            Buffer.BlockCopy(raw, offset, slice, 0, 16);
            return new Guid(slice).ToString("D").ToLowerInvariant();
        }

        public static byte[] GuidToRevitLocalSharedUtf16Le(string guidStr)
        {
            string norm = GuidNormalizer.Normalize(guidStr);
            string hex32 = System.Guid.Parse(norm).ToString("N").ToLowerInvariant();
            return Encoding.Unicode.GetBytes($"revit.local.shared:{hex32}-1.0.0");
        }

        public static byte[] GuidToRevitExternalUtf16Le(string guidStr)
        {
            string norm = GuidNormalizer.Normalize(guidStr);
            string hex32 = System.Guid.Parse(norm).ToString("N").ToLowerInvariant();
            return Encoding.Unicode.GetBytes($"autodesk.parameter.aec.revit.external.-1:{hex32}-1.0.0");
        }
    }

    /// <summary>
    /// Direct binary SharedParameterElement extractor for Autodesk Revit (.rvt / .rte / .rfa) files.
    /// Parity implementation matching Python rvt_swapper.rvt_param_inspector.
    /// </summary>
    public static class RvtParamBinaryInspector
    {
        internal static readonly byte[] RlsSignatureUtf16Le = Encoding.Unicode.GetBytes("revit.local.shared:");
        internal static readonly byte[] ExtSignatureUtf16Le = Encoding.Unicode.GetBytes("autodesk.parameter.aec.revit.external.");

        internal static readonly Regex RlsRegex = new Regex(
            @"^revit\.local\.shared:([0-9a-fA-F]{32})(?:-[0-9.]+)?$",
            RegexOptions.Compiled);

        internal static readonly Regex RlsDocEidRegex = new Regex(
            @"^revit\.local\.shared:[0-9a-fA-F]{40}(?:-[0-9.]+)?$",
            RegexOptions.Compiled);

        internal static readonly Regex ExtRegex = new Regex(
            @"^autodesk\.parameter\.aec\.revit\.external\.-?\d+:([0-9a-fA-F]{32})(?:-[0-9.]+)?$",
            RegexOptions.Compiled);

        private static readonly Regex AsciiForgeRegex = new Regex(
            @"^[a-zA-Z0-9_.:-]+$",
            RegexOptions.Compiled);

        public static int? ParseRevitYear(string? revitVersion)
        {
            if (string.IsNullOrWhiteSpace(revitVersion)) return null;
            return int.TryParse(revitVersion!.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int yr)
                ? yr
                : (int?)null;
        }

        public static BinaryParamInventory ExtractFromRvt(string rvtPath, Action<string>? progressCb = null)
        {
            if (string.IsNullOrWhiteSpace(rvtPath)) throw new ArgumentException("RVT path must not be empty.", nameof(rvtPath));

            OleContainerSummary summary = OleStreamManager.InspectContainer(rvtPath);
            int? revitYear = ParseRevitYear(summary.BasicFileInfo?.RevitVersion);
            RevitVersionProfileRegistry.EnsureSupportedOrThrow(revitYear);

            RevitVersionProfile? activeProfile = null;
            if (revitYear.HasValue)
            {
                RevitVersionProfileRegistry.TryGetProfile(revitYear.Value, out activeProfile);
            }

            var warnings = new List<string>();
            if (revitYear.HasValue && activeProfile == null && revitYear.Value > RevitVersionProfileRegistry.MaxBuiltInRevitYear)
            {
                warnings.Add(
                    $"Revit {revitYear.Value} has no calibrated profile yet; inspection may report UNKNOWN types until calibrated.");
            }
            byte[] globalLatestPayload = Array.Empty<byte>();

            var streamPaths = summary.Streams.Select(s => s.Path).ToList();
            if (streamPaths.Contains("Global/Latest", StringComparer.Ordinal))
            {
                progressCb?.Invoke("Inspecting Global/Latest for active GUIDs...");
                byte[] glRaw = OleStreamManager.ReadStream(rvtPath, "Global/Latest");
                DecodedStream glDec = RevitStreamCodec.DecodeStream("Global/Latest", glRaw);
                globalLatestPayload = glDec.GetConcatenatedPayload();
            }
            else
            {
                warnings.Add("Global/Latest stream not present; is_active_in_global_latest set to False.");
            }

            var partitionStreams = summary.Streams
                .Where(s => s.Path.StartsWith("Partitions/", StringComparison.Ordinal))
                .ToList();

            var records = new List<BinarySharedParamRecord>();
            if (partitionStreams.Count > 0)
            {
                ushort probedMagic = 0;
                ushort probedChain = 0;
                bool useProbedPartition = false;

                int idx = 0;
                OleStreamManager.ForEachStreamReadOnly(rvtPath, partitionStreams.Select(s => s.Path), (sp, raw) =>
                {
                    idx++;
                    double mb = raw.Length / (1024.0 * 1024.0);
                    progressCb?.Invoke($"[{idx}/{partitionStreams.Count}] Scanning {sp} ({mb:F1} MB)...");
                    DecodedStream dec = RevitStreamCodec.DecodeStream(sp, raw);
                    if (dec.Mode != "revit_partition" && activeProfile == null &&
                        revitYear.HasValue && revitYear.Value > RevitVersionProfileRegistry.MaxBuiltInRevitYear)
                    {
                        if (!useProbedPartition && RevitStreamCodec.TryProbePartitionHeaderConstants(raw, out probedMagic, out probedChain))
                        {
                            useProbedPartition = true;
                        }
                        if (useProbedPartition)
                        {
                            dec = RevitStreamCodec.DecodeStreamWithPartitionSpec(sp, raw, probedMagic, probedChain);
                        }
                    }

                    if (dec.Chunks.Count > 0)
                    {
                        for (int c = 0; c < dec.Chunks.Count; c++)
                        {
                            records.AddRange(ExtractRecordsFromBuffer(
                                dec.Chunks[c].Payload,
                                sp,
                                dec.Chunks[c].Index,
                                globalLatestPayload,
                                revitYear,
                                activeProfile));
                        }
                    }
                    else
                    {
                        records.AddRange(ExtractRecordsFromBuffer(
                            dec.GetConcatenatedPayload(),
                            sp,
                            null,
                            globalLatestPayload,
                            revitYear,
                            activeProfile));
                    }
                });
            }

            var byGuid = new Dictionary<string, List<BinarySharedParamRecord>>(StringComparer.Ordinal);
            foreach (var rec in records)
            {
                if (!byGuid.TryGetValue(rec.Guid, out var list))
                {
                    list = new List<BinarySharedParamRecord>();
                    byGuid[rec.Guid] = list;
                }
                list.Add(rec);
            }

            return new BinaryParamInventory
            {
                FilePath = rvtPath,
                RevitVersion = summary.BasicFileInfo?.RevitVersion,
                RevitYear = revitYear,
                ProfileSource = activeProfile != null
                    ? activeProfile.Source.ToString()
                    : (revitYear.HasValue && revitYear.Value > RevitVersionProfileRegistry.MaxBuiltInRevitYear
                        ? "Uncalibrated"
                        : RevitProfileSource.BuiltIn.ToString()),
                IsWorkshared = summary.BasicFileInfo?.IsWorkshared,
                WorksharingStatus = summary.BasicFileInfo?.WorksharingStatus,
                Records = records,
                ByGuid = byGuid,
                Warnings = warnings
            };
        }

        public static List<BinarySharedParamRecord> ExtractRecordsFromBuffer(
            byte[] buf,
            string streamPath,
            int? chunkIndex,
            byte[] globalLatestPayload,
            int? revitYear = null,
            RevitVersionProfile? overrideProfile = null)
        {
            if (buf == null) throw new ArgumentNullException(nameof(buf));
            var records = new List<BinarySharedParamRecord>();

            RevitVersionProfile? profile = overrideProfile;
            if (profile == null && revitYear.HasValue)
            {
                RevitVersionProfileRegistry.TryGetProfile(revitYear.Value, out profile);
            }

            if (profile != null &&
                (profile.ExternalUriKind == RevitExternalUriKind.None ||
                 profile.ExternalUriKind == RevitExternalUriKind.RevitLocalSharedDocEid))
            {
                ScanSharedParamBodyRecords(
                    buf,
                    streamPath,
                    chunkIndex,
                    globalLatestPayload,
                    profile,
                    records);
                return records;
            }

            bool scanRls = profile != null
                ? profile.ExternalUriKind == RevitExternalUriKind.RevitLocalSharedParamGuid
                : (!revitYear.HasValue || revitYear.Value > 2022);
            bool scanExt = profile != null
                ? profile.ExternalUriKind == RevitExternalUriKind.ExternalV1
                : (!revitYear.HasValue || revitYear.Value <= 2022);

            if (scanRls)
            {
                ScanParamSignatureRecords(
                    buf,
                    streamPath,
                    chunkIndex,
                    globalLatestPayload,
                    revitYear,
                    profile,
                    RlsSignatureUtf16Le,
                    RlsRegex,
                    minLen: 45,
                    maxLen: 80,
                    isExternalR2022: false,
                    records);
            }

            if (scanExt)
            {
                ScanParamSignatureRecords(
                    buf,
                    streamPath,
                    chunkIndex,
                    globalLatestPayload,
                    revitYear,
                    profile,
                    ExtSignatureUtf16Le,
                    ExtRegex,
                    minLen: 65,
                    maxLen: 110,
                    isExternalR2022: true,
                    records);
            }

            return records;
        }

        private static byte[] BuildBodyPrefixSignature(uint bodyMagic)
        {
            var sig = new byte[38];
            sig[0] = (byte)(bodyMagic & 0xFF);
            sig[1] = (byte)((bodyMagic >> 8) & 0xFF);
            sig[2] = (byte)((bodyMagic >> 16) & 0xFF);
            sig[3] = (byte)((bodyMagic >> 24) & 0xFF);
            // bytes 4..33 are 30 zeros
            sig[34] = 0x01;
            return sig;
        }

        private static void ScanSharedParamBodyRecords(
            byte[] buf,
            string streamPath,
            int? chunkIndex,
            byte[] globalLatestPayload,
            RevitVersionProfile profile,
            List<BinarySharedParamRecord> records)
        {
            int n = buf.Length;
            byte[] sig = BuildBodyPrefixSignature(profile.SharedParamBodyMagic);
            int descLenRel = profile.DescriptionLenRelativeOffset;
            int descTextRel = profile.DescriptionTextRelativeOffset;
            int refStride = profile.RefStride;

            int pos = 0;
            while (pos < n)
            {
                int bodyStart = IndexOfBytes(buf, sig, pos);
                if (bodyStart == -1)
                {
                    break;
                }
                pos = bodyStart + 4;

                if (bodyStart + descTextRel + 10 > n)
                {
                    continue;
                }

                // Verify 3 zero bytes right before desc_len
                if (buf[bodyStart + descLenRel - 3] != 0x00 ||
                    buf[bodyStart + descLenRel - 2] != 0x00 ||
                    buf[bodyStart + descLenRel - 1] != 0x00)
                {
                    continue;
                }

                uint descChars = ReadUInt32LE(buf, bodyStart + descLenRel);
                if (descChars > 32768)
                {
                    continue;
                }

                int descByteLen = (int)descChars * 2;
                int descEnd = bodyStart + descTextRel + descByteLen;
                if (descEnd + 10 > n)
                {
                    continue;
                }

                if (buf[descEnd] != 0xFF || buf[descEnd + 1] != 0xFF ||
                    buf[descEnd + 2] != 0xFF || buf[descEnd + 3] != 0xFF)
                {
                    continue;
                }

                ushort classTag = ReadUInt16LE(buf, descEnd + 4);
                uint refCount = ReadUInt32LE(buf, descEnd + 6);
                if (refCount > 512)
                {
                    continue;
                }

                int guidOff = descEnd + 10 + (int)refCount * refStride;
                if (guidOff + 22 > n)
                {
                    continue;
                }

                string guidNorm = GuidBinaryUtils.BytesLeToGuid(buf, guidOff);
                string description = descByteLen > 0
                    ? Encoding.Unicode.GetString(buf, bodyStart + descTextRel, descByteLen)
                    : string.Empty;

                string groupId = string.Empty;
                string paramName = string.Empty;
                int afterUri;

                if (profile.ExternalUriKind == RevitExternalUriKind.RevitLocalSharedDocEid)
                {
                    // 2023: guid(16) + marker(6: 00 01 00 00 00 00) + name_len(4) + name + rls_len(4) + rls
                    if (guidOff + 26 > n) continue;
                    uint nameLen23 = ReadUInt32LE(buf, guidOff + 22);
                    if (nameLen23 == 0 || nameLen23 > 512) continue;
                    int nameOff23 = guidOff + 26;
                    int rlsLenOff23 = nameOff23 + (int)nameLen23 * 2;
                    if (rlsLenOff23 + 4 > n) continue;
                    uint rlsLen23 = ReadUInt32LE(buf, rlsLenOff23);
                    if (rlsLen23 < 45 || rlsLen23 > 110 || rlsLenOff23 + 4 + (int)rlsLen23 * 2 > n) continue;
                    paramName = Encoding.Unicode.GetString(buf, nameOff23, (int)nameLen23 * 2);
                    afterUri = rlsLenOff23 + 4 + (int)rlsLen23 * 2;
                }
                else
                {
                    // 2020 & 2021: guid(16) + marker(2: 00 01) + name_len(4) + name
                    if (buf[guidOff + 16] != 0x00 || buf[guidOff + 17] != 0x01) continue;
                    uint nameLen20 = ReadUInt32LE(buf, guidOff + 18);
                    if (nameLen20 == 0 || nameLen20 > 512) continue;
                    int nameOff20 = guidOff + 22;
                    int nameByteLen20 = (int)nameLen20 * 2;
                    if (nameOff20 + nameByteLen20 > n) continue;
                    paramName = Encoding.Unicode.GetString(buf, nameOff20, nameByteLen20);
                    afterUri = nameOff20 + nameByteLen20;
                }

                var (eid, specId, fopDt, storageType, dataCat) = ParseForwardFields(
                    buf,
                    afterUri,
                    classTag,
                    profile.Year,
                    profile,
                    profile.Is32BitElementId);

                byte[] guidBle = GuidBinaryUtils.GuidToBytesLe(guidNorm);
                bool isActive = globalLatestPayload != null &&
                                globalLatestPayload.Length > 0 &&
                                IndexOfBytes(globalLatestPayload, guidBle, 0) != -1;

                records.Add(new BinarySharedParamRecord
                {
                    Guid = guidNorm,
                    Name = paramName,
                    ElementId = eid,
                    GroupForgeId = groupId,
                    SpecForgeId = specId,
                    FopDataType = fopDt,
                    StorageType = storageType,
                    StreamPath = streamPath,
                    ChunkIndex = chunkIndex,
                    Offset = guidOff,
                    IsActiveInGlobalLatest = isActive,
                    DataCategory = dataCat,
                    ClassTag = classTag,
                    Description = description
                });
            }
        }

        private static void ScanParamSignatureRecords(
            byte[] buf,
            string streamPath,
            int? chunkIndex,
            byte[] globalLatestPayload,
            int? revitYear,
            RevitVersionProfile? profile,
            byte[] signatureBytes,
            Regex uriRegex,
            uint minLen,
            uint maxLen,
            bool isExternalR2022,
            List<BinarySharedParamRecord> records)
        {
            int n = buf.Length;
            int pos = 0;

            while (pos < n)
            {
                int sigPos = IndexOfBytes(buf, signatureBytes, pos);
                if (sigPos == -1)
                {
                    break;
                }
                pos = sigPos + 2;
                if (sigPos < 4)
                {
                    continue;
                }

                uint uriCharLenU = ReadUInt32LE(buf, sigPos - 4);
                if (uriCharLenU < minLen || uriCharLenU > maxLen)
                {
                    continue;
                }
                int uriCharLen = (int)uriCharLenU;
                int uriByteLen = uriCharLen * 2;
                if (sigPos + uriByteLen > n)
                {
                    continue;
                }

                string uriStr;
                try
                {
                    uriStr = Encoding.Unicode.GetString(buf, sigPos, uriByteLen);
                }
                catch
                {
                    continue;
                }

                Match m = uriRegex.Match(uriStr);
                if (!m.Success)
                {
                    continue;
                }

                string guidNorm = GuidNormalizer.Normalize(m.Groups[1].Value);
                bool is32Bit = profile?.Is32BitElementId ?? (isExternalR2022 || (revitYear.HasValue && revitYear.Value <= 2023));
                int? effectiveYear = revitYear ?? (isExternalR2022 ? 2022 : (int?)null);

                var (guidOff, groupId, paramName, classTag) = ParseBackwardFields(buf, sigPos, guidNorm, is32Bit, profile);
                int afterUri = sigPos + uriByteLen;
                var (eid, specId, fopDt, storageType, dataCat) = ParseForwardFields(buf, afterUri, classTag, effectiveYear, profile, is32Bit);
                string description = string.Empty;
                if (guidOff.HasValue)
                {
                    DescriptionPatcher.TryExtractDescriptionFromBuffer(buf, guidOff.Value, classTag, out description, effectiveYear);
                }

                byte[] guidBle = GuidBinaryUtils.GuidToBytesLe(guidNorm);
                bool isActive = globalLatestPayload != null &&
                                globalLatestPayload.Length > 0 &&
                                IndexOfBytes(globalLatestPayload, guidBle, 0) != -1;

                records.Add(new BinarySharedParamRecord
                {
                    Guid = guidNorm,
                    Name = paramName,
                    ElementId = eid,
                    GroupForgeId = groupId,
                    SpecForgeId = specId,
                    FopDataType = fopDt,
                    StorageType = storageType,
                    StreamPath = streamPath,
                    ChunkIndex = chunkIndex,
                    Offset = guidOff ?? sigPos,
                    IsActiveInGlobalLatest = isActive,
                    DataCategory = dataCat,
                    ClassTag = classTag,
                    Description = description
                });
            }
        }

        private static ushort? ExtractClassTag(byte[] buf, int guidOffset, bool isR2022)
        {
            int stride = isR2022 ? 4 : 8;
            for (int catCnt = 0; catCnt < 128; catCnt++)
            {
                int cand = guidOffset - 10 - stride * catCnt;
                if (cand >= 0 &&
                    buf[cand] == 0xFF && buf[cand + 1] == 0xFF && buf[cand + 2] == 0xFF && buf[cand + 3] == 0xFF &&
                    ReadUInt32LE(buf, cand + 6) == (uint)catCnt)
                {
                    return ReadUInt16LE(buf, cand + 4);
                }
            }

            for (int catCnt = 0; catCnt < 32; catCnt++)
            {
                int cand2 = guidOffset - 8 - stride * catCnt;
                if (cand2 >= 0 &&
                    buf[cand2] == 0xFF && buf[cand2 + 1] == 0xFF &&
                    ReadUInt32LE(buf, cand2 + 4) == (uint)catCnt)
                {
                    return ReadUInt16LE(buf, cand2 + 2);
                }
            }

            return null;
        }

        private static (int? GuidOff, string GroupId, string Name, ushort? ClassTag) ParseBackwardFields(
            byte[] buf,
            int sigPos,
            string guidNorm,
            bool is32Bit,
            RevitVersionProfile? profile = null)
        {
            byte[] guidBytesLe = GuidBinaryUtils.GuidToBytesLe(guidNorm);
            int winStart = Math.Max(0, sigPos - 800);
            int guidOff = LastIndexOfBytes(buf, guidBytesLe, winStart, sigPos - winStart);
            if (guidOff == -1)
            {
                return (null, string.Empty, string.Empty, null);
            }

            ushort? classTag = ExtractClassTag(buf, guidOff, is32Bit);

            bool hasGroupId = profile?.HasGroupForgeId ?? !is32Bit;
            if (!hasGroupId && (profile == null || profile.GuidToNameMarkerLen == 2))
            {
                // Revit 2022 layout:
                // guid(16) + marker(2: 00 01) + name_len(4) + name + ext_len(4)
                if (guidOff + 22 <= sigPos - 4)
                {
                    uint nameLen22 = ReadUInt32LE(buf, guidOff + 18);
                    if (nameLen22 <= 512 && guidOff + 22 + (int)nameLen22 * 2 == sigPos - 4)
                    {
                        string nameStr22 = Encoding.Unicode.GetString(buf, guidOff + 22, (int)nameLen22 * 2);
                        return (guidOff, string.Empty, nameStr22, classTag);
                    }
                }
            }

            // Standard Revit 2024+ layout:
            // guid(16) + marker(6) + group_len(4) + group + name_len(4) + name + rls_len(4)
            if (hasGroupId && guidOff + 26 <= sigPos - 4)
            {
                uint groupLenU = ReadUInt32LE(buf, guidOff + 22);
                if (groupLenU <= 128)
                {
                    int groupLen = (int)groupLenU;
                    int nameLenOff = guidOff + 26 + groupLen * 2;
                    if (nameLenOff + 4 <= sigPos - 4)
                    {
                        uint nameLenU = ReadUInt32LE(buf, nameLenOff);
                        if (nameLenU <= 512)
                        {
                            int nameLen = (int)nameLenU;
                            int expectedRlsLenOff = nameLenOff + 4 + nameLen * 2;
                            if (expectedRlsLenOff == sigPos - 4)
                            {
                                string groupStr = groupLen > 0
                                    ? Encoding.Unicode.GetString(buf, guidOff + 26, groupLen * 2)
                                    : string.Empty;
                                string nameStr = Encoding.Unicode.GetString(buf, nameLenOff + 4, nameLen * 2);
                                return (guidOff, groupStr, nameStr, classTag);
                            }
                        }
                    }
                }
            }

            // Fallback minimal synthetic layout (without group_forge_id)
            if (guidOff + 22 <= sigPos - 4)
            {
                uint nameLenU2 = ReadUInt32LE(buf, guidOff + 22);
                if (nameLenU2 <= 512 && guidOff + 26 + (int)nameLenU2 * 2 == sigPos - 4)
                {
                    string nameStr2 = Encoding.Unicode.GetString(buf, guidOff + 26, (int)nameLenU2 * 2);
                    return (guidOff, string.Empty, nameStr2, classTag);
                }
            }

            return (guidOff, string.Empty, string.Empty, classTag);
        }

        private static (long? ElementId, string SpecId, string FopDataType, string StorageType, string DataCategory)
            ParseForwardFields(
                byte[] buf,
                int afterRls,
                ushort? classTag,
                int? revitYear = null,
                RevitVersionProfile? profile = null,
                bool is32Bit = false)
        {
            int n = buf.Length;
            long? elementId = null;
            if (is32Bit)
            {
                // Revit 2020–2023: +0..+4 BuiltInParameterGroup (i32), +4..+8 ElementId (u32)
                if (afterRls + 8 <= n)
                {
                    elementId = ReadUInt32LE(buf, afterRls + 4);
                }
            }
            else if (afterRls + 8 <= n)
            {
                elementId = ReadInt64LE(buf, afterRls);
            }

            // 1. Specialized FixtureUnit check FIRST (carries autodesk.spec.aec:number in 2021-2027, but StorageType is ElementId!)
            if (classTag.HasValue && (profile?.IsFixtureUnitClassTag(classTag.Value) ?? FopDataTypeCatalog.IsFixtureUnitClassTag(classTag.Value, revitYear)))
            {
                return (elementId, $"revit.class:0x{classTag.Value:x4}", "FIXTUREUNIT", "ElementId", string.Empty);
            }

            // 2. FamilyType records carry BuiltInCategory (i32 in 2020–2023, i64 in 2024+) immediately after 3-byte flags
            if (classTag.HasValue && (profile?.IsFamilyTypeClassTag(classTag.Value) ?? FopDataTypeCatalog.IsFamilyTypeClassTag(classTag.Value, revitYear)))
            {
                string dataCat = string.Empty;
                if (is32Bit)
                {
                    if (afterRls + 15 <= n)
                    {
                        int catId32 = unchecked((int)ReadUInt32LE(buf, afterRls + 11));
                        dataCat = catId32.ToString(CultureInfo.InvariantCulture);
                    }
                }
                else if (afterRls + 19 <= n)
                {
                    long catId = ReadInt64LE(buf, afterRls + 11);
                    dataCat = catId.ToString(CultureInfo.InvariantCulture);
                }
                return (elementId, $"revit.class:0x{classTag.Value:x4}", "FAMILYTYPE", "ElementId", dataCat);
            }

            // 3. Forge Spec string at +11 after ElementId (+8..+11 is 3-byte flags)
            if (afterRls + 15 <= n)
            {
                uint specLenU = ReadUInt32LE(buf, afterRls + 11);
                if (specLenU >= 4 && specLenU <= 160 && afterRls + 15 + (int)specLenU * 2 <= n)
                {
                    string specCandidate;
                    try
                    {
                        specCandidate = Encoding.Unicode.GetString(buf, afterRls + 15, (int)specLenU * 2);
                    }
                    catch
                    {
                        specCandidate = string.Empty;
                    }

                    if (!string.IsNullOrEmpty(specCandidate) &&
                        AsciiForgeRegex.IsMatch(specCandidate) &&
                        (specCandidate.StartsWith("autodesk.", StringComparison.Ordinal) || specCandidate.IndexOf(':') >= 0))
                    {
                        var (fopDt, stType) = FopDataTypeCatalog.ResolveForgeSpecToFopType(specCandidate);
                        return (elementId, specCandidate, fopDt, stType, string.Empty);
                    }
                }
            }

            // 4. Pre-Forge Revit 2020 UnitType integer code at +11 when class_tag == ForgeBaseClassTag
            if (classTag.HasValue &&
                profile?.Era == RevitBinaryEra.PreForge2020 &&
                profile.ForgeBaseClassTag.HasValue &&
                classTag.Value == profile.ForgeBaseClassTag.Value &&
                afterRls + 15 <= n)
            {
                uint unitTypeCode = ReadUInt32LE(buf, afterRls + 11);
                var (fopDt, stType) = FopDataTypeCatalog.ResolveLegacyUnitType(unitTypeCode, profile.Year);
                return (elementId, $"revit.unittype:{unitTypeCode}", fopDt, stType, string.Empty);
            }

            // 5. Verified non-Forge binary class tags from RevitVersionProfileRegistry / FopDataTypeCatalog
            if (classTag.HasValue)
            {
                if (profile != null)
                {
                    if (profile.TryResolveClassTag(classTag.Value, out var profFopDt))
                    {
                        string canonical = FopDataTypeCatalog.NormalizeFopDataType(profFopDt);
                        return (elementId, $"revit.class:0x{classTag.Value:x4}", canonical, FopDataTypeCatalog.ResolveFopStorageType(canonical), string.Empty);
                    }
                    return (elementId, $"revit.class:0x{classTag.Value:x4}", $"UNKNOWN:revit.class:0x{classTag.Value:x4}", "Unknown", string.Empty);
                }

                var (fopDt, stType) = FopDataTypeCatalog.ResolveBinaryClassTag(classTag.Value, revitYear);
                return (elementId, $"revit.class:0x{classTag.Value:x4}", fopDt, stType, string.Empty);
            }

            return (elementId, "no_spec", "UNKNOWN:no_spec", "Unknown", string.Empty);
        }

        internal static int IndexOfBytes(byte[] haystack, byte[] needle, int start)
        {
            if (needle.Length == 0 || start < 0 || start + needle.Length > haystack.Length) return -1;
            int rel = haystack.AsSpan(start).IndexOf(needle.AsSpan());
            return rel == -1 ? -1 : start + rel;
        }

        internal static int LastIndexOfBytes(byte[] haystack, byte[] needle, int start, int count)
        {
            if (needle.Length == 0 || count < needle.Length) return -1;
            int end = start + count - needle.Length;
            byte first = needle[0];
            for (int i = end; i >= start; i--)
            {
                if (haystack[i] != first) continue;
                bool match = true;
                for (int j = 1; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return i;
            }
            return -1;
        }

        internal static ushort ReadUInt16LE(byte[] buf, int off) =>
            (ushort)(buf[off] | (buf[off + 1] << 8));

        internal static uint ReadUInt32LE(byte[] buf, int off) =>
            (uint)(buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24));

        internal static long ReadInt64LE(byte[] buf, int off)
        {
            uint lo = ReadUInt32LE(buf, off);
            uint hi = ReadUInt32LE(buf, off + 4);
            return unchecked((long)(lo | ((ulong)hi << 32)));
        }
    }
}
