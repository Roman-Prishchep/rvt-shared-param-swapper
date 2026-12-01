using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;

namespace RvtParamSwapper.Core.Binary
{
    public sealed class CalibrationException : InvalidOperationException
    {
        public CalibrationException(string message) : base(message) { }
        public CalibrationException(string message, Exception inner) : base(message, inner) { }
    }

    public sealed class CalibrationProbeResult
    {
        public string RvtPath { get; set; } = string.Empty;
        public string? RevitVersion { get; set; }
        public int Year { get; set; }
        public RevitBinaryEra Era { get; set; }
        public ushort PartitionMagic { get; set; }
        public ushort PartitionChainTag { get; set; }
        public bool Is32BitElementId { get; set; }
        public uint SharedParamBodyMagic { get; set; }
        public int DescriptionLenRelativeOffset { get; set; }
        public RevitExternalUriKind ExternalUriKind { get; set; }
        public string ExternalIdPrefix { get; set; } = string.Empty;
        public bool HasGroupForgeId { get; set; }
        public int GuidToNameMarkerLen { get; set; }
        public int AfterUriElementIdOffset { get; set; }
        public ushort ScheduleSectionMarker { get; set; }
        public int TagBridgeLen { get; set; }
        public int Total0x66Chunks { get; set; }
        public int ValidatedRecords { get; set; }
        public int ValidatedStubs { get; set; }
        public int AdlerBadCount { get; set; }
        public int CandidateSharedParamBodies { get; set; }
        public List<string> Notes { get; } = new List<string>();
        public RevitVersionProfile Profile { get; set; } = new RevitVersionProfile();
    }

    public sealed class CalibrationPairResult
    {
        public CalibrationProbeResult Probe { get; set; } = new CalibrationProbeResult();
        public RevitVersionProfile Profile { get; set; } = new RevitVersionProfile();
        public int MatchedGuidCount { get; set; }
        public int NewlyLearnedClassTagsCount { get; set; }
        public int TotalClassTagsCount { get; set; }
        public ushort LearnedForgeBaseClassTag { get; set; }
        public List<string> MatchedFopDataTypes { get; } = new List<string>();
        public List<string> UnmatchedModelGuids { get; } = new List<string>();
    }

    /// <summary>
    /// Structural binary probe &amp; class-tag learner for Autodesk Revit 2028+ (and verification self-tests on 2025–2027)
    /// without consulting the built-in class-tag dictionary.
    /// </summary>
    public static class RevitVersionCalibrator
    {
        private static readonly byte[] RlsSigUtf16 = Encoding.Unicode.GetBytes("revit.local.shared:");
        private static readonly byte[] ExtSigUtf16 = Encoding.Unicode.GetBytes("autodesk.parameter.aec.revit.external.");
        private static readonly byte[] ScheduleLightSig = Encoding.Unicode.GetBytes("lightAndMaterialAccuracy");
        private static readonly byte[] RtfHeaderBytes = Encoding.ASCII.GetBytes("{\\rtf");
        private static readonly byte[] TagBridgeMarker16 =
        {
            0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF,
            0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00
        };
        private static readonly byte[] TagBridgeMarker12 =
        {
            0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF
        };

        private static readonly Regex RlsParamGuidRegex = new Regex(
            @"^revit\.local\.shared:([0-9a-fA-F]{32})(?:-[0-9.]+)?$",
            RegexOptions.Compiled);
        private static readonly Regex RlsDocEidRegex = new Regex(
            @"^revit\.local\.shared:[0-9a-fA-F]{40}(?:-[0-9.]+)?$",
            RegexOptions.Compiled);
        private static readonly Regex ExtUriRegex = new Regex(
            @"^autodesk\.parameter\.aec\.revit\.external\.-?\d+:([0-9a-fA-F]{32})(?:-[0-9.]+)?$",
            RegexOptions.Compiled);
        private static readonly Regex AsciiForgeRegex = new Regex(
            @"^[a-zA-Z0-9_.:-]+$",
            RegexOptions.Compiled);

        private static readonly HashSet<string> DedicatedSubclassDataTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TEXT",
            "INTEGER",
            "YESNO",
            "URL",
            "MULTILINETEXT",
            "IMAGE",
            "MATERIAL",
            "NOOFPOLES",
            "LOADCLASSIFICATION",
            "FILL_PATTERN",
            "FIXTUREUNIT",
            "FAMILYTYPE"
        };

        /// <summary>
        /// All special non-Forge (plus FIXTUREUNIT, FAMILYTYPE, FILL_PATTERN) and 1 control LENGTH
        /// parameters needed to fully calibrate a new Revit version.
        /// </summary>
        private static readonly (string Guid, string Name, string DataType)[] CalibrationTemplateParams =
        {
            ("a1000001-0001-4000-8000-000000000001", "Calib_Control_Length", "LENGTH"),
            ("a1000001-0001-4000-8000-000000000002", "Calib_Text", "TEXT"),
            ("a1000001-0001-4000-8000-000000000003", "Calib_Integer", "INTEGER"),
            ("a1000001-0001-4000-8000-000000000004", "Calib_YesNo", "YESNO"),
            ("a1000001-0001-4000-8000-000000000005", "Calib_Url", "URL"),
            ("a1000001-0001-4000-8000-000000000006", "Calib_MultilineText", "MULTILINETEXT"),
            ("a1000001-0001-4000-8000-000000000007", "Calib_Image", "IMAGE"),
            ("a1000001-0001-4000-8000-000000000008", "Calib_Material", "MATERIAL"),
            ("a1000001-0001-4000-8000-000000000009", "Calib_NumberOfPoles", "NOOFPOLES"),
            ("a1000001-0001-4000-8000-00000000000a", "Calib_LoadClassification", "LOADCLASSIFICATION"),
            ("a1000001-0001-4000-8000-00000000000b", "Calib_FillPattern", "FILL_PATTERN"),
            ("a1000001-0001-4000-8000-00000000000c", "Calib_FixtureUnit", "FIXTUREUNIT"),
            ("a1000001-0001-4000-8000-00000000000d", "Calib_FamilyType", "FAMILYTYPE")
        };

        /// <summary>
        /// Probe structural constants directly from any RVT/RTE >= 2020 without reading built-in profile tables.
        /// Fails closed for Revit &lt; 2020 or if Adler32 validation fails across 0x66 chunks.
        /// </summary>
        public static CalibrationProbeResult ProbeStructure(string rvtPath)
        {
            var internalProbe = ProbeStructureInternal(rvtPath);
            return internalProbe.Result;
        }

        /// <summary>
        /// Learn ForgeBaseClassTag and non-Forge ClassTags by pairing an RVT/RTE model with its source Shared Parameters .txt file.
        /// Enforces zero tolerance for class-tag conflicts; merges cleanly with an existing profile.
        /// </summary>
        public static CalibrationPairResult CalibrateFromPair(
            string rvtPath,
            string sharedParamTxtPath,
            RevitVersionProfile? existingProfile = null)
        {
            if (string.IsNullOrWhiteSpace(rvtPath) || !File.Exists(rvtPath))
            {
                throw new FileNotFoundException("Model file not found for calibration.", rvtPath);
            }
            if (string.IsNullOrWhiteSpace(sharedParamTxtPath) || !File.Exists(sharedParamTxtPath))
            {
                throw new FileNotFoundException("Shared parameter (.txt) file not found for calibration.", sharedParamTxtPath);
            }

            FopDocument fopDoc = FopParser.ParseFile(sharedParamTxtPath);
            var probe = ProbeStructureInternal(rvtPath);
            RevitVersionProfile working = MergeStructuralBaseline(probe.Result.Profile, existingProfile);

            var classTagObservations = new Dictionary<ushort, List<(string FopType, bool HasForgeSpec)>>();
            var matchedGuids = new HashSet<string>(StringComparer.Ordinal);
            var unmatchedGuids = new HashSet<string>(StringComparer.Ordinal);
            var matchedFopTypes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var rec in probe.RawBodyCandidates)
            {
                if (!fopDoc.ByGuid.TryGetValue(rec.Guid, out var fopParam))
                {
                    unmatchedGuids.Add(rec.Guid);
                    continue;
                }

                matchedGuids.Add(rec.Guid);
                string normDt = FopDataTypeCatalog.NormalizeFopDataType(fopParam.DataType);
                if (string.IsNullOrEmpty(normDt))
                {
                    throw new CalibrationException(
                        $"Shared parameter '{fopParam.Name}' ({rec.Guid}) in '{sharedParamTxtPath}' has empty DATATYPE.");
                }
                matchedFopTypes.Add(normDt);

                if (!classTagObservations.TryGetValue(rec.ClassTag, out var obsList))
                {
                    obsList = new List<(string, bool)>();
                    classTagObservations[rec.ClassTag] = obsList;
                }
                obsList.Add((normDt, rec.HasForgeSpecString));
            }

            if (matchedGuids.Count == 0)
            {
                throw new CalibrationException(
                    $"No shared parameters from '{Path.GetFileName(sharedParamTxtPath)}' matched any GUID inside '{Path.GetFileName(rvtPath)}'.");
            }

            ushort learnedForgeBase = existingProfile?.ForgeBaseClassTag ?? 0;
            var existingMap = working.BuildClassTagMap();
            int newlyLearned = 0;

            foreach (var kvp in classTagObservations.OrderBy(k => k.Key))
            {
                ushort tag = kvp.Key;
                var distinctTypes = kvp.Value
                    .Select(x => x.FopType)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                bool anyForgeSpec = kvp.Value.Any(x => x.HasForgeSpec);
                bool allForgeSpec = kvp.Value.All(x => x.HasForgeSpec);

                if (distinctTypes.Count > 1)
                {
                    // Multiple measurable Forge Spec types sharing one base class_tag
                    if (!allForgeSpec || distinctTypes.Any(t => DedicatedSubclassDataTypes.Contains(t)))
                    {
                        throw new CalibrationException(
                            $"ClassTag conflict for 0x{tag:X4}: mapped to incompatible types [{string.Join(", ", distinctTypes)}].");
                    }
                    if (existingMap.TryGetValue(tag, out var conflictDt))
                    {
                        throw new CalibrationException(
                            $"ClassTag conflict: 0x{tag:X4} was previously mapped to '{conflictDt}', cannot reassign as ForgeBaseClassTag.");
                    }
                    if (learnedForgeBase != 0 && learnedForgeBase != tag)
                    {
                        throw new CalibrationException(
                            $"ForgeBaseClassTag conflict for Revit {working.Year}: existing 0x{learnedForgeBase:X4} vs newly observed 0x{tag:X4}.");
                    }
                    learnedForgeBase = tag;
                    continue;
                }

                string singleDt = distinctTypes[0];
                if (DedicatedSubclassDataTypes.Contains(singleDt))
                {
                    if (learnedForgeBase == tag)
                    {
                        throw new CalibrationException(
                            $"ClassTag conflict: 0x{tag:X4} cannot be both ForgeBaseClassTag and dedicated subclass '{singleDt}'.");
                    }
                    if (existingMap.TryGetValue(tag, out var prevDt) &&
                        !string.Equals(prevDt, singleDt, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new CalibrationException(
                            $"ClassTag conflict for 0x{tag:X4}: previously '{prevDt}', new calibration observed '{singleDt}'.");
                    }
                    if (!existingMap.ContainsKey(tag))
                    {
                        existingMap[tag] = singleDt.ToUpperInvariant();
                        newlyLearned++;
                    }
                }
                else if (anyForgeSpec)
                {
                    // Single Forge type (e.g., LENGTH control parameter)
                    if (existingMap.TryGetValue(tag, out var conflictDt))
                    {
                        throw new CalibrationException(
                            $"ClassTag conflict: 0x{tag:X4} is mapped to '{conflictDt}', cannot use as ForgeBaseClassTag for '{singleDt}'.");
                    }
                    if (learnedForgeBase != 0 && learnedForgeBase != tag)
                    {
                        throw new CalibrationException(
                            $"ForgeBaseClassTag conflict for Revit {working.Year}: existing 0x{learnedForgeBase:X4} vs newly observed 0x{tag:X4}.");
                    }
                    learnedForgeBase = tag;
                }
                else
                {
                    throw new CalibrationException(
                        $"Unclassified non-Forge parameter type '{singleDt}' for ClassTag 0x{tag:X4}.");
                }
            }

            working.ForgeBaseClassTag = learnedForgeBase;
            working.SetClassTagMap(existingMap);
            working.Source = RevitProfileSource.UserCalibrated;

            var result = new CalibrationPairResult
            {
                Probe = probe.Result,
                Profile = working,
                MatchedGuidCount = matchedGuids.Count,
                NewlyLearnedClassTagsCount = newlyLearned,
                TotalClassTagsCount = existingMap.Count,
                LearnedForgeBaseClassTag = learnedForgeBase
            };
            result.MatchedFopDataTypes.AddRange(matchedFopTypes);
            result.UnmatchedModelGuids.AddRange(unmatchedGuids.OrderBy(g => g, StringComparer.Ordinal));
            return result;
        }

        /// <summary>
        /// Generate a valid UTF-16LE (with BOM) Revit Shared Parameters .txt file containing
        /// all 12 dedicated non-Forge/special types plus a control LENGTH parameter.
        /// </summary>
        public static string GenerateCalibrationSharedParamFile(string outputPath)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                throw new ArgumentException("Output path cannot be empty.", nameof(outputPath));
            }

            string fullPath = Path.GetFullPath(outputPath);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var sb = new StringBuilder();
            sb.AppendLine("# This is a Revit shared parameter file generated for Revit version calibration.");
            sb.AppendLine("# Do not edit manually.");
            sb.AppendLine("*META\tVERSION\tMINVERSION");
            sb.AppendLine("META\t2\t1");
            sb.AppendLine("*GROUP\tID\tNAME");
            sb.AppendLine("GROUP\t1\tCalibration");
            sb.AppendLine("*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE");
            foreach (var (guid, name, dataType) in CalibrationTemplateParams)
            {
                string dataCat = string.Equals(dataType, "FAMILYTYPE", StringComparison.Ordinal) ? "-2000150" : "";
                sb.AppendLine($"PARAM\t{guid}\t{name}\t{dataType}\t{dataCat}\t1\t1\tCalibration template parameter ({dataType})\t1\t0");
            }

            // Standard Revit Shared Parameter files use UTF-16LE with BOM
            File.WriteAllText(fullPath, sb.ToString(), new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
            return fullPath;
        }

        private class RawBodyCandidate
        {
            public string Guid { get; set; } = string.Empty;
            public ushort ClassTag { get; set; }
            public bool HasForgeSpecString { get; set; }
            public uint BodyMagic { get; set; }
            public ElementEnvelope? Envelope { get; set; }
            public int GuidOffset { get; set; }
            public int AfterUriOffset { get; set; }
        }

        private sealed class InternalProbeOutcome
        {
            public CalibrationProbeResult Result { get; set; } = new CalibrationProbeResult();
            public List<RawBodyCandidate> RawBodyCandidates { get; } = new List<RawBodyCandidate>();
        }

        private static InternalProbeOutcome ProbeStructureInternal(string rvtPath)
        {
            if (string.IsNullOrWhiteSpace(rvtPath) || !File.Exists(rvtPath))
            {
                throw new FileNotFoundException("Model file not found.", rvtPath);
            }

            OleContainerSummary summary = OleStreamManager.InspectContainer(rvtPath);
            string? revitVer = summary.BasicFileInfo?.RevitVersion;
            int? parsedYear = RvtParamBinaryInspector.ParseRevitYear(revitVer);
            RevitVersionProfileRegistry.EnsureSupportedOrThrow(parsedYear);
            if (!parsedYear.HasValue)
            {
                throw new CalibrationException($"Cannot parse numeric Revit year from BasicFileInfo version '{revitVer}'.");
            }
            int year = parsedYear.Value;

            var partitionStreams = summary.Streams
                .Where(s => s.Path.StartsWith("Partitions/", StringComparison.Ordinal))
                .Select(s => s.Path)
                .ToList();
            if (partitionStreams.Count == 0)
            {
                throw new CalibrationException($"No Partitions/* streams found in '{rvtPath}'.");
            }

            ushort partMagic = 0;
            ushort partChain = 0;
            bool foundHeader = false;
            var chunks0x66 = new List<byte[]>();
            var notes = new List<string>();

            OleStreamManager.ForEachStreamReadOnly(rvtPath, partitionStreams, (sp, raw) =>
            {
                if (!foundHeader && RevitStreamCodec.TryProbePartitionHeaderConstants(raw, out ushort m, out ushort c))
                {
                    partMagic = m;
                    partChain = c;
                    foundHeader = true;
                }
            });

            if (!foundHeader)
            {
                throw new CalibrationException($"Could not probe PartitionMagic / ChainTag from Partitions/* streams in '{rvtPath}'.");
            }

            OleStreamManager.ForEachStreamReadOnly(rvtPath, partitionStreams, (sp, raw) =>
            {
                DecodedStream dec = RevitStreamCodec.DecodeStreamWithPartitionSpec(sp, raw, partMagic, partChain);
                foreach (var ch in dec.Chunks)
                {
                    if (ch.Flags == 0x66u)
                    {
                        chunks0x66.Add(ch.Payload);
                    }
                }
            });

            if (chunks0x66.Count == 0)
            {
                throw new CalibrationException($"No compressed 0x66 partition chunks found in '{rvtPath}'.");
            }

            bool ok64 = ElementEnvelopeCodec.ValidateAll0x66Chunks(
                chunks0x66, is32BitElementId: false, out int rec64, out int stub64, out int bad64);
            bool ok32 = ElementEnvelopeCodec.ValidateAll0x66Chunks(
                chunks0x66, is32BitElementId: true, out int rec32, out int stub32, out int bad32);

            bool is32Bit;
            int totalRecs;
            int totalStubs;
            int adlerBad;
            if (ok64 && !ok32)
            {
                is32Bit = false;
                totalRecs = rec64;
                totalStubs = stub64;
                adlerBad = bad64;
            }
            else if (ok32 && !ok64)
            {
                is32Bit = true;
                totalRecs = rec32;
                totalStubs = stub32;
                adlerBad = bad32;
            }
            else if (ok64 && ok32)
            {
                is32Bit = rec32 > rec64;
                totalRecs = is32Bit ? rec32 : rec64;
                totalStubs = is32Bit ? stub32 : stub64;
                adlerBad = 0;
            }
            else
            {
                throw new CalibrationException(
                    $"ElementEnvelope validation failed on 0x66 chunks (64-bit bad={bad64}, 32-bit bad={bad32}).");
            }

            // Probe SharedParameterElement bodies inside validated 0x66 chunks
            var outcome = new InternalProbeOutcome();
            var uriKindCounts = new Dictionary<RevitExternalUriKind, int>();
            var bodyMagicCounts = new Dictionary<uint, int>();
            var descRelCounts = new Dictionary<int, int>();
            var hasGroupCounts = new Dictionary<bool, int>();
            var markerLenCounts = new Dictionary<int, int>();
            var schedMarkerCounts = new Dictionary<ushort, int>();
            int tag12Hits = 0;
            int tag16Hits = 0;

            int refStride = is32Bit ? 4 : 8;
            int expectedDescRel = is32Bit ? 0x49 : 0x69;

            foreach (var chunkBuf in chunks0x66)
            {
                if (!ElementEnvelopeCodec.TryParseChunkExplicit(chunkBuf, is32Bit, out var parsed) && parsed.Envelopes.Count == 0)
                {
                    // Stitch multi-chunk parsing if needed via full list below; individual TryParseChunk works on per-chunk aligned streams
                }
                foreach (var env in parsed.Envelopes)
                {
                    if (env.IsStub) continue;
                    int bodyStart = env.BodyStart;
                    int bodyLen = env.BodyEnd - bodyStart;

                    // 1. Check SharedParameterElement candidate via body+0x26 == env.ElementId and [00 00 00] + descLen at +0x49 / +0x69
                    if (TryExtractRawSharedParamCandidate(chunkBuf, env, is32Bit, refStride, expectedDescRel, out var cand))
                    {
                        outcome.RawBodyCandidates.Add(cand);
                        bodyMagicCounts[cand.BodyMagic] = bodyMagicCounts.TryGetValue(cand.BodyMagic, out int mc) ? mc + 1 : 1;
                        descRelCounts[expectedDescRel] = descRelCounts.TryGetValue(expectedDescRel, out int dc) ? dc + 1 : 1;

                        var uk = cand.UriKind;
                        uriKindCounts[uk] = uriKindCounts.TryGetValue(uk, out int uc) ? uc + 1 : 1;
                        hasGroupCounts[cand.HasGroup] = hasGroupCounts.TryGetValue(cand.HasGroup, out int gc) ? gc + 1 : 1;
                        markerLenCounts[cand.MarkerLen] = markerLenCounts.TryGetValue(cand.MarkerLen, out int mlc) ? mlc + 1 : 1;
                    }

                    // 2. Check ViewSchedule body for ScheduleSectionMarker
                    if (ContainsBytes(chunkBuf, bodyStart, bodyLen, ScheduleLightSig))
                    {
                        if (TryProbeScheduleSectionMarker(chunkBuf, bodyStart, bodyLen, is32Bit, out ushort sm))
                        {
                            schedMarkerCounts[sm] = schedMarkerCounts.TryGetValue(sm, out int sc) ? sc + 1 : 1;
                        }
                    }

                    // 3. Check Tag RTF label bridge length
                    if (ContainsBytes(chunkBuf, bodyStart, bodyLen, RtfHeaderBytes))
                    {
                        if (ContainsBytes(chunkBuf, bodyStart, bodyLen, TagBridgeMarker12)) tag12Hits++;
                        if (ContainsBytes(chunkBuf, bodyStart, bodyLen, TagBridgeMarker16)) tag16Hits++;
                    }
                }
            }

            if (outcome.RawBodyCandidates.Count == 0)
            {
                notes.Add("Warning: no SharedParameterElement bodies found inside 0x66 chunks; structural body constants use bitness defaults.");
            }

            uint bodyMagic = bodyMagicCounts.Count > 0
                ? bodyMagicCounts.OrderByDescending(k => k.Value).First().Key
                : 0u;
            int descRel = descRelCounts.Count > 0
                ? descRelCounts.OrderByDescending(k => k.Value).First().Key
                : expectedDescRel;
            RevitExternalUriKind uriKind = uriKindCounts.Count > 0
                ? uriKindCounts.OrderByDescending(k => k.Value).First().Key
                : (is32Bit ? RevitExternalUriKind.None : RevitExternalUriKind.RevitLocalSharedParamGuid);
            bool hasGroup = hasGroupCounts.Count > 0
                ? hasGroupCounts.OrderByDescending(k => k.Value).First().Key
                : !is32Bit;
            int guidMarkerLen = markerLenCounts.Count > 0
                ? markerLenCounts.OrderByDescending(k => k.Value).First().Key
                : (uriKind == RevitExternalUriKind.ExternalV1 || uriKind == RevitExternalUriKind.None ? 2 : 6);
            string extPrefix = uriKind switch
            {
                RevitExternalUriKind.RevitLocalSharedParamGuid => "revit.local.shared:",
                RevitExternalUriKind.RevitLocalSharedDocEid => "revit.local.shared:",
                RevitExternalUriKind.ExternalV1 => "autodesk.parameter.aec.revit.external.-1:",
                _ => string.Empty
            };
            int afterUriEidOff = is32Bit ? 4 : 0;

            ushort schedMarker = schedMarkerCounts.Count > 0
                ? schedMarkerCounts.OrderByDescending(k => k.Value).First().Key
                : (ushort)0;
            if (schedMarker == 0)
            {
                notes.Add("No ViewSchedule elements found in model; ScheduleSectionMarker left as 0.");
            }

            int tagBridgeLen = tag12Hits > tag16Hits
                ? 12
                : (tag16Hits > 0 ? 16 : (is32Bit ? 16 : 12));

            RevitBinaryEra era = !is32Bit
                ? RevitBinaryEra.Forge64Bit2024Plus
                : uriKind == RevitExternalUriKind.RevitLocalSharedDocEid
                    ? RevitBinaryEra.RevitLocalShared32Bit2023
                    : uriKind == RevitExternalUriKind.ExternalV1
                        ? RevitBinaryEra.ForgeExternal2022
                        : year == 2020
                            ? RevitBinaryEra.PreForge2020
                            : RevitBinaryEra.Hybrid2021;

            var profile = new RevitVersionProfile
            {
                Year = year,
                Era = era,
                Source = year <= RevitVersionProfileRegistry.MaxBuiltInRevitYear
                    ? RevitProfileSource.BuiltIn
                    : RevitProfileSource.UserCalibrated,
                PartitionMagic = partMagic,
                PartitionChainTag = partChain,
                Is32BitElementId = is32Bit,
                SharedParamBodyMagic = bodyMagic,
                DescriptionLenRelativeOffset = descRel,
                ExternalUriKind = uriKind,
                ExternalIdPrefix = extPrefix,
                HasGroupForgeId = hasGroup,
                GuidToNameMarkerLen = guidMarkerLen,
                AfterUriElementIdOffset = afterUriEidOff,
                ScheduleSectionMarker = schedMarker,
                ScheduleFieldMarker1Rel = is32Bit ? 12 : 16,
                ScheduleFieldFf4Rel = is32Bit ? 22 : 26,
                ScheduleFieldMarker2Rel = is32Bit ? (guidMarkerLen == 2 && year <= 2021 ? 34 : 36) : 40,
                ScheduleFieldParamEidRel = is32Bit ? (guidMarkerLen == 2 && year <= 2021 ? 60 : 62) : 62,
                ScheduleFieldZerosLen = is32Bit ? 8 : 12,
                ScheduleTableCellHasForgeUnits = year != 2020,
                ScheduleTableCellTrailingFfBytes = is32Bit ? 4 : 16,
                TagBridgeLen = tagBridgeLen,
                ForgeBaseClassTag = 0
            };

            outcome.Result = new CalibrationProbeResult
            {
                RvtPath = rvtPath,
                RevitVersion = revitVer,
                Year = year,
                Era = era,
                PartitionMagic = partMagic,
                PartitionChainTag = partChain,
                Is32BitElementId = is32Bit,
                SharedParamBodyMagic = bodyMagic,
                DescriptionLenRelativeOffset = descRel,
                ExternalUriKind = uriKind,
                ExternalIdPrefix = extPrefix,
                HasGroupForgeId = hasGroup,
                GuidToNameMarkerLen = guidMarkerLen,
                AfterUriElementIdOffset = afterUriEidOff,
                ScheduleSectionMarker = schedMarker,
                TagBridgeLen = tagBridgeLen,
                Total0x66Chunks = chunks0x66.Count,
                ValidatedRecords = totalRecs,
                ValidatedStubs = totalStubs,
                AdlerBadCount = adlerBad,
                CandidateSharedParamBodies = outcome.RawBodyCandidates.Count,
                Profile = profile
            };
            outcome.Result.Notes.AddRange(notes);
            return outcome;
        }

        private sealed class DetailedBodyCandidate : RawBodyCandidate
        {
            public RevitExternalUriKind UriKind { get; set; }
            public bool HasGroup { get; set; }
            public int MarkerLen { get; set; }
        }

        private static bool TryExtractRawSharedParamCandidate(
            byte[] buf,
            ElementEnvelope env,
            bool is32Bit,
            int refStride,
            int descLenRel,
            out DetailedBodyCandidate candidate)
        {
            candidate = null!;
            int bodyStart = env.BodyStart;
            int bodyEnd = env.BodyEnd;
            int descTextRel = descLenRel + 4;
            if (bodyEnd - bodyStart < descTextRel + 32)
            {
                return false;
            }

            // Check element id echo at bodyStart + 0x26
            ulong bodyEid = is32Bit
                ? RvtParamBinaryInspector.ReadUInt32LE(buf, bodyStart + 0x26)
                : ((ulong)RvtParamBinaryInspector.ReadUInt32LE(buf, bodyStart + 0x2A) << 32)
                  | RvtParamBinaryInspector.ReadUInt32LE(buf, bodyStart + 0x26);
            if (bodyEid != env.ElementId)
            {
                return false;
            }

            // Check 3 zero bytes right before descLenRel
            if (buf[bodyStart + descLenRel - 3] != 0 ||
                buf[bodyStart + descLenRel - 2] != 0 ||
                buf[bodyStart + descLenRel - 1] != 0)
            {
                return false;
            }

            uint descChars = RvtParamBinaryInspector.ReadUInt32LE(buf, bodyStart + descLenRel);
            if (descChars > 32768)
            {
                return false;
            }

            int descEnd = bodyStart + descTextRel + (int)descChars * 2;
            if (descEnd + 10 > bodyEnd)
            {
                return false;
            }

            if (buf[descEnd] != 0xFF || buf[descEnd + 1] != 0xFF ||
                buf[descEnd + 2] != 0xFF || buf[descEnd + 3] != 0xFF)
            {
                return false;
            }

            ushort classTag = RvtParamBinaryInspector.ReadUInt16LE(buf, descEnd + 4);
            uint refCount = RvtParamBinaryInspector.ReadUInt32LE(buf, descEnd + 6);
            if (refCount > 512)
            {
                return false;
            }

            int guidOff = descEnd + 10 + (int)refCount * refStride;
            if (guidOff + 24 > bodyEnd)
            {
                return false;
            }

            uint bodyMagic = RvtParamBinaryInspector.ReadUInt32LE(buf, bodyStart);
            string guidNorm = GuidBinaryUtils.BytesLeToGuid(buf, guidOff);

            // Detect trailing URI & group_forge_id layout after guidOff
            RevitExternalUriKind uriKind = RevitExternalUriKind.None;
            bool hasGroup = false;
            int markerLen = 6;
            int afterUri = -1;

            int bodyLen = bodyEnd - guidOff;
            int rlsIdx = IndexOfBytes(buf, guidOff, bodyLen, RlsSigUtf16);
            if (rlsIdx >= guidOff + 22 && rlsIdx <= guidOff + 400)
            {
                uint uLen = RvtParamBinaryInspector.ReadUInt32LE(buf, rlsIdx - 4);
                if (uLen >= 45 && uLen <= 100 && rlsIdx + (int)uLen * 2 <= bodyEnd)
                {
                    string uriStr = Encoding.Unicode.GetString(buf, rlsIdx, (int)uLen * 2);
                    if (RlsParamGuidRegex.IsMatch(uriStr))
                    {
                        uriKind = RevitExternalUriKind.RevitLocalSharedParamGuid;
                        hasGroup = CheckHasGroupField(buf, guidOff, rlsIdx - 4);
                        markerLen = 6;
                        afterUri = rlsIdx + (int)uLen * 2;
                    }
                    else if (RlsDocEidRegex.IsMatch(uriStr))
                    {
                        uriKind = RevitExternalUriKind.RevitLocalSharedDocEid;
                        hasGroup = false;
                        markerLen = 6;
                        afterUri = rlsIdx + (int)uLen * 2;
                    }
                }
            }

            if (afterUri == -1)
            {
                int extIdx = IndexOfBytes(buf, guidOff, bodyLen, ExtSigUtf16);
                if (extIdx >= guidOff + 22 && extIdx <= guidOff + 400)
                {
                    uint uLen = RvtParamBinaryInspector.ReadUInt32LE(buf, extIdx - 4);
                    if (uLen >= 65 && uLen <= 115 && extIdx + (int)uLen * 2 <= bodyEnd)
                    {
                        string uriStr = Encoding.Unicode.GetString(buf, extIdx, (int)uLen * 2);
                        if (ExtUriRegex.IsMatch(uriStr))
                        {
                            uriKind = RevitExternalUriKind.ExternalV1;
                            hasGroup = false;
                            markerLen = 2;
                            afterUri = extIdx + (int)uLen * 2;
                        }
                    }
                }
            }

            if (afterUri == -1)
            {
                // Pre-URI 2020/2021 style: guid(16) + marker(2) + nameLen(4) + name
                if (buf[guidOff + 16] == 0x00 && buf[guidOff + 17] == 0x01)
                {
                    uint nameLen = RvtParamBinaryInspector.ReadUInt32LE(buf, guidOff + 18);
                    if (nameLen > 0 && nameLen <= 512 && guidOff + 22 + (int)nameLen * 2 + 11 <= bodyEnd)
                    {
                        uriKind = RevitExternalUriKind.None;
                        hasGroup = false;
                        markerLen = 2;
                        afterUri = guidOff + 22 + (int)nameLen * 2;
                    }
                }
            }

            if (afterUri == -1 || afterUri + 11 > bodyEnd)
            {
                return false;
            }

            bool hasForgeSpec = false;
            if (afterUri + 15 <= bodyEnd)
            {
                uint specLen = RvtParamBinaryInspector.ReadUInt32LE(buf, afterUri + 11);
                if (specLen >= 4 && specLen <= 160 && afterUri + 15 + (int)specLen * 2 <= bodyEnd)
                {
                    string candSpec = Encoding.Unicode.GetString(buf, afterUri + 15, (int)specLen * 2);
                    if (AsciiForgeRegex.IsMatch(candSpec) &&
                        (candSpec.StartsWith("autodesk.", StringComparison.Ordinal) || candSpec.Contains(":")))
                    {
                        hasForgeSpec = true;
                    }
                }
            }

            candidate = new DetailedBodyCandidate
            {
                Guid = guidNorm,
                ClassTag = classTag,
                HasForgeSpecString = hasForgeSpec,
                BodyMagic = bodyMagic,
                Envelope = env,
                GuidOffset = guidOff,
                AfterUriOffset = afterUri,
                UriKind = uriKind,
                HasGroup = hasGroup,
                MarkerLen = markerLen
            };
            return true;
        }

        private static bool CheckHasGroupField(byte[] buf, int guidOff, int uriLenOff)
        {
            if (guidOff + 26 > uriLenOff) return false;
            uint groupLen = RvtParamBinaryInspector.ReadUInt32LE(buf, guidOff + 22);
            int nameLenOff = guidOff + 26 + (int)groupLen * 2;
            if (groupLen <= 128 && nameLenOff + 4 <= uriLenOff)
            {
                uint nameLen = RvtParamBinaryInspector.ReadUInt32LE(buf, nameLenOff);
                if (nameLen <= 512 && nameLenOff + 4 + (int)nameLen * 2 == uriLenOff)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryProbeScheduleSectionMarker(
            byte[] buf,
            int bodyStart,
            int bodyLen,
            bool is32Bit,
            out ushort sectionMarker)
        {
            sectionMarker = 0;
            int marker1Rel = is32Bit ? 12 : 16;
            int ff4Rel = is32Bit ? 22 : 26;
            int[] marker2Candidates = is32Bit ? new[] { 36, 34 } : new[] { 40 };
            int zerosLen = is32Bit ? 8 : 12;

            int end = bodyStart + bodyLen;
            for (int pos = bodyStart; pos + 64 <= end; pos++)
            {
                // Footer starts at [u32] + [zerosLen zero bytes]
                bool hasZeros = true;
                for (int z = 0; z < zerosLen; z++)
                {
                    if (buf[pos + 4 + z] != 0)
                    {
                        hasZeros = false;
                        break;
                    }
                }
                if (!hasZeros) continue;

                // [FF FF FF FF] at marker1 and ff4Rel
                if (buf[pos + marker1Rel] != 0xFF || buf[pos + marker1Rel + 1] != 0xFF ||
                    buf[pos + marker1Rel + 2] != 0xFF || buf[pos + marker1Rel + 3] != 0xFF)
                {
                    continue;
                }
                if (pos + ff4Rel + 4 > end ||
                    buf[pos + ff4Rel] != 0xFF || buf[pos + ff4Rel + 1] != 0xFF ||
                    buf[pos + ff4Rel + 2] != 0xFF || buf[pos + ff4Rel + 3] != 0xFF)
                {
                    continue;
                }

                ushort cand = RvtParamBinaryInspector.ReadUInt16LE(buf, pos + marker1Rel + 4);
                if (cand < 0x0500) continue;

                foreach (int m2Rel in marker2Candidates)
                {
                    if (pos + m2Rel + 6 <= end &&
                        buf[pos + m2Rel] == 0xFF && buf[pos + m2Rel + 1] == 0xFF &&
                        buf[pos + m2Rel + 2] == 0xFF && buf[pos + m2Rel + 3] == 0xFF &&
                        RvtParamBinaryInspector.ReadUInt16LE(buf, pos + m2Rel + 4) == cand)
                    {
                        sectionMarker = cand;
                        return true;
                    }
                }
            }
            return false;
        }

        private static RevitVersionProfile MergeStructuralBaseline(RevitVersionProfile probed, RevitVersionProfile? existing)
        {
            if (existing == null)
            {
                return probed.Clone();
            }

            if (existing.Year != probed.Year)
            {
                throw new CalibrationException($"Profile year mismatch: existing Revit {existing.Year} vs probed Revit {probed.Year}.");
            }
            if (existing.PartitionMagic != probed.PartitionMagic || existing.PartitionChainTag != probed.PartitionChainTag)
            {
                throw new CalibrationException(
                    $"Partition header mismatch for Revit {probed.Year}: existing 0x{existing.PartitionMagic:X4}/0x{existing.PartitionChainTag:X4} " +
                    $"vs probed 0x{probed.PartitionMagic:X4}/0x{probed.PartitionChainTag:X4}.");
            }
            if (existing.Is32BitElementId != probed.Is32BitElementId)
            {
                throw new CalibrationException($"ElementId bitness mismatch for Revit {probed.Year}.");
            }
            if (existing.SharedParamBodyMagic != 0 && probed.SharedParamBodyMagic != 0 &&
                existing.SharedParamBodyMagic != probed.SharedParamBodyMagic)
            {
                throw new CalibrationException(
                    $"SharedParamBodyMagic mismatch: existing 0x{existing.SharedParamBodyMagic:X4} vs probed 0x{probed.SharedParamBodyMagic:X4}.");
            }
            if (existing.ScheduleSectionMarker != 0 && probed.ScheduleSectionMarker != 0 &&
                existing.ScheduleSectionMarker != probed.ScheduleSectionMarker)
            {
                throw new CalibrationException(
                    $"ScheduleSectionMarker mismatch: existing 0x{existing.ScheduleSectionMarker:X4} vs probed 0x{probed.ScheduleSectionMarker:X4}.");
            }

            var merged = probed.Clone();
            if (merged.SharedParamBodyMagic == 0) merged.SharedParamBodyMagic = existing.SharedParamBodyMagic;
            if (merged.ScheduleSectionMarker == 0) merged.ScheduleSectionMarker = existing.ScheduleSectionMarker;
            merged.ForgeBaseClassTag = existing.ForgeBaseClassTag;
            merged.SetClassTagMap(existing.BuildClassTagMap());
            return merged;
        }

        private static int IndexOfBytes(byte[] haystack, int start, int length, byte[] needle)
        {
            if (needle.Length == 0 || length < needle.Length) return -1;
            int limit = start + length - needle.Length;
            for (int i = start; i <= limit; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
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

        private static bool ContainsBytes(byte[] haystack, int start, int length, byte[] needle) =>
            IndexOfBytes(haystack, start, length, needle) != -1;
    }
}
