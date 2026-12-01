using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RvtParamSwapper.Core.Models;

namespace RvtParamSwapper.Core.Binary
{
    public sealed class NameSlot
    {
        public int LenOffset { get; set; }
        public int NameOffset { get; set; }
        public int NameByteLen { get; set; }
        public string OldName { get; set; } = string.Empty;
        public int RlsLenOffset { get; set; }
        public int RlsOffset { get; set; }
        public int RlsByteLen { get; set; }
        public int AfterRlsOffset { get; set; }
    }

    public sealed class BufferEdit
    {
        public int Start { get; set; }
        public int End { get; set; }
        public byte[] OldBytes { get; set; } = Array.Empty<byte>();
        public byte[] NewBytes { get; set; } = Array.Empty<byte>();
        public string Representation { get; set; } = string.Empty;
        public string OldGuid { get; set; } = string.Empty;
        public string NewGuid { get; set; } = string.Empty;
        public long? ElementId { get; set; }
    }

    public sealed class BufferPatchResult
    {
        public byte[] Data { get; set; } = Array.Empty<byte>();
        public List<BufferEdit> AppliedEdits { get; set; } = new List<BufferEdit>();
        public int DeltaBytes { get; set; }
        public int EnvelopesUpdated { get; set; }
    }

    /// <summary>
    /// Structural same-length and variable-length name patcher for SharedParameterElement records,
    /// recalculating enclosing ElementEnvelope rec_size, rec_size_end, and body_adler32.
    /// </summary>
    public static class NamePatcher
    {
        public static NameSlot? LocateSharedParamName(
            byte[] buf,
            int guidOffset,
            string? expectedOldName = null,
            string? guidNorm = null,
            int? revitYear = null)
        {
            if (buf == null) throw new ArgumentNullException(nameof(buf));
            int n = buf.Length;
            if (guidOffset < 0 || guidOffset + 22 > n)
            {
                return null;
            }

            RevitVersionProfile? profile = null;
            if (revitYear.HasValue)
            {
                RevitVersionProfileRegistry.TryGetProfile(revitYear.Value, out profile);
            }

            // 1. Revit 2024+ layout (HasGroupForgeId == true):
            //    guid(16) + marker(6) + group_len(4) + group(2*group_len) + name_len(4) + name + rls_len(4) + rls
            if ((profile == null || profile.HasGroupForgeId) && guidOffset + 26 <= n)
            {
                uint groupLenU = RvtParamBinaryInspector.ReadUInt32LE(buf, guidOffset + 22);
                if (groupLenU <= 128)
                {
                    int nameLenOff = guidOffset + 26 + (int)groupLenU * 2;
                    if (nameLenOff + 4 <= n)
                    {
                        uint nameLenU = RvtParamBinaryInspector.ReadUInt32LE(buf, nameLenOff);
                        if (nameLenU > 0 && nameLenU <= 512)
                        {
                            int nameOff = nameLenOff + 4;
                            int nameByteLen = (int)nameLenU * 2;
                            int rlsLenOff = nameOff + nameByteLen;
                            if (TryValidateRlsAt(buf, rlsLenOff, guidNorm, out int rlsOff, out int rlsByteLen))
                            {
                                string decodedName = Encoding.Unicode.GetString(buf, nameOff, nameByteLen);
                                if (expectedOldName == null || string.Equals(decodedName, expectedOldName, StringComparison.Ordinal))
                                {
                                    return new NameSlot
                                    {
                                        LenOffset = nameLenOff,
                                        NameOffset = nameOff,
                                        NameByteLen = nameByteLen,
                                        OldName = decodedName,
                                        RlsLenOffset = rlsLenOff,
                                        RlsOffset = rlsOff,
                                        RlsByteLen = rlsByteLen,
                                        AfterRlsOffset = rlsOff + rlsByteLen
                                    };
                                }
                            }
                        }
                    }
                }
            }

            // 1b. Revit 2023 layout (ExternalUriKind == RevitLocalSharedDocEid, no group_forge_id, 6B marker):
            //     guid(16) + marker(6: 00 01 00 00 00 00) + name_len(4) + name + rls_len(4) + rls(65: doc_guid+eid)
            if ((profile == null || profile.ExternalUriKind == RevitExternalUriKind.RevitLocalSharedDocEid) &&
                guidOffset + 26 <= n &&
                buf[guidOffset + 16] == 0x00 && buf[guidOffset + 17] == 0x01 &&
                RvtParamBinaryInspector.ReadUInt32LE(buf, guidOffset + 18) == 0u)
            {
                uint nameLen23 = RvtParamBinaryInspector.ReadUInt32LE(buf, guidOffset + 22);
                if (nameLen23 > 0 && nameLen23 <= 512)
                {
                    int nameOff23 = guidOffset + 26;
                    int nameByteLen23 = (int)nameLen23 * 2;
                    int rlsLenOff23 = nameOff23 + nameByteLen23;
                    if (TryValidateRls2023DocEidAt(buf, rlsLenOff23, out int rlsOff23, out int rlsByteLen23))
                    {
                        string decodedName23 = Encoding.Unicode.GetString(buf, nameOff23, nameByteLen23);
                        if (expectedOldName == null || string.Equals(decodedName23, expectedOldName, StringComparison.Ordinal))
                        {
                            return new NameSlot
                            {
                                LenOffset = guidOffset + 22,
                                NameOffset = nameOff23,
                                NameByteLen = nameByteLen23,
                                OldName = decodedName23,
                                RlsLenOffset = rlsLenOff23,
                                RlsOffset = rlsOff23,
                                RlsByteLen = rlsByteLen23,
                                AfterRlsOffset = rlsOff23 + rlsByteLen23
                            };
                        }
                    }
                }
            }

            // 1c. Revit 2022 layout (ExternalUriKind == ExternalV1, 2B marker):
            //     guid(16) + marker(2: 00 01) + name_len(4) + name + ext_len(4) + ext
            if ((profile == null || profile.ExternalUriKind == RevitExternalUriKind.ExternalV1) &&
                guidOffset + 22 <= n)
            {
                uint nameLen22 = RvtParamBinaryInspector.ReadUInt32LE(buf, guidOffset + 18);
                if (nameLen22 > 0 && nameLen22 <= 512)
                {
                    int nameOff22 = guidOffset + 22;
                    int nameByteLen22 = (int)nameLen22 * 2;
                    int extLenOff = nameOff22 + nameByteLen22;
                    if (TryValidateExtAt(buf, extLenOff, guidNorm, out int extOff, out int extByteLen))
                    {
                        string decodedName22 = Encoding.Unicode.GetString(buf, nameOff22, nameByteLen22);
                        if (expectedOldName == null || string.Equals(decodedName22, expectedOldName, StringComparison.Ordinal))
                        {
                            return new NameSlot
                            {
                                LenOffset = guidOffset + 18,
                                NameOffset = nameOff22,
                                NameByteLen = nameByteLen22,
                                OldName = decodedName22,
                                RlsLenOffset = extLenOff,
                                RlsOffset = extOff,
                                RlsByteLen = extByteLen,
                                AfterRlsOffset = extOff + extByteLen
                            };
                        }
                    }
                }
            }

            // 1d. Revit 2020 & 2021 pre-URI layout (ExternalUriKind == None, 2B marker):
            //     guid(16) + marker(2: 00 01) + name_len(4) + name + [i32 group][u32 eid][3B flags]
            if ((profile == null || profile.ExternalUriKind == RevitExternalUriKind.None) &&
                guidOffset + 22 <= n &&
                buf[guidOffset + 16] == 0x00 && buf[guidOffset + 17] == 0x01)
            {
                uint nameLen20 = RvtParamBinaryInspector.ReadUInt32LE(buf, guidOffset + 18);
                if (nameLen20 > 0 && nameLen20 <= 512)
                {
                    int nameOff20 = guidOffset + 22;
                    int nameByteLen20 = (int)nameLen20 * 2;
                    int afterName20 = nameOff20 + nameByteLen20;
                    if (afterName20 + 11 <= n && buf[afterName20 + 9] == 0x00)
                    {
                        string decodedName20 = Encoding.Unicode.GetString(buf, nameOff20, nameByteLen20);
                        if (decodedName20.Length == (int)nameLen20 &&
                            !decodedName20.Any(c => char.IsControl(c) || c == '\uFFFD') &&
                            (expectedOldName == null || string.Equals(decodedName20, expectedOldName, StringComparison.Ordinal)))
                        {
                            return new NameSlot
                            {
                                LenOffset = guidOffset + 18,
                                NameOffset = nameOff20,
                                NameByteLen = nameByteLen20,
                                OldName = decodedName20,
                                RlsLenOffset = afterName20,
                                RlsOffset = afterName20,
                                RlsByteLen = 0,
                                AfterRlsOffset = afterName20
                            };
                        }
                    }
                }
            }

            // 2. Fallback minimal synthetic layout (without group_forge_id):
            //    guid(16) + marker(6) + name_len(4) + name + rls_len(4) + rls
            if (guidOffset + 26 <= n)
            {
                int nameLenOff2 = guidOffset + 22;
                uint nameLenU2 = RvtParamBinaryInspector.ReadUInt32LE(buf, nameLenOff2);
                if (nameLenU2 > 0 && nameLenU2 <= 512)
                {
                    int nameOff2 = nameLenOff2 + 4;
                    int nameByteLen2 = (int)nameLenU2 * 2;
                    int rlsLenOff2 = nameOff2 + nameByteLen2;
                    if (TryValidateRlsAt(buf, rlsLenOff2, guidNorm, out int rlsOff2, out int rlsByteLen2))
                    {
                        string decodedName2 = Encoding.Unicode.GetString(buf, nameOff2, nameByteLen2);
                        if (expectedOldName == null || string.Equals(decodedName2, expectedOldName, StringComparison.Ordinal))
                        {
                            return new NameSlot
                            {
                                LenOffset = nameLenOff2,
                                NameOffset = nameOff2,
                                NameByteLen = nameByteLen2,
                                OldName = decodedName2,
                                RlsLenOffset = rlsLenOff2,
                                RlsOffset = rlsOff2,
                                RlsByteLen = rlsByteLen2,
                                AfterRlsOffset = rlsOff2 + rlsByteLen2
                            };
                        }
                    }
                }
            }

            return null;
        }

        public static BufferEdit? BuildNameEdit(NameSlot slot, string newName, string oldGuid, string newGuid)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));
            if (newName == null) throw new ArgumentNullException(nameof(newName));

            byte[] oldU16 = Encoding.Unicode.GetBytes(slot.OldName);
            byte[] newU16 = Encoding.Unicode.GetBytes(newName);
            if (oldU16.AsSpan().SequenceEqual(newU16.AsSpan()))
            {
                return null;
            }

            if (oldU16.Length == newU16.Length)
            {
                return new BufferEdit
                {
                    Start = slot.NameOffset,
                    End = slot.NameOffset + slot.NameByteLen,
                    OldBytes = oldU16,
                    NewBytes = newU16,
                    Representation = "same_length_name_utf16le",
                    OldGuid = oldGuid,
                    NewGuid = newGuid
                };
            }

            byte[] oldBuf = new byte[4 + oldU16.Length];
            WriteUInt32LE(oldBuf, 0, (uint)(slot.NameByteLen / 2));
            Buffer.BlockCopy(oldU16, 0, oldBuf, 4, oldU16.Length);

            byte[] newBuf = new byte[4 + newU16.Length];
            WriteUInt32LE(newBuf, 0, (uint)(newU16.Length / 2));
            Buffer.BlockCopy(newU16, 0, newBuf, 4, newU16.Length);

            return new BufferEdit
            {
                Start = slot.LenOffset,
                End = slot.NameOffset + slot.NameByteLen,
                OldBytes = oldBuf,
                NewBytes = newBuf,
                Representation = "variable_length_name_utf16le",
                OldGuid = oldGuid,
                NewGuid = newGuid
            };
        }

        public static BufferPatchResult ApplyEditsWithEnvelopes(
            byte[] origBuf,
            IReadOnlyList<BufferEdit> edits,
            IReadOnlyDictionary<int, ElementEnvelope> envelopes)
        {
            if (origBuf == null) throw new ArgumentNullException(nameof(origBuf));
            if (edits == null) throw new ArgumentNullException(nameof(edits));
            if (envelopes == null) throw new ArgumentNullException(nameof(envelopes));

            if (edits.Count == 0)
            {
                return new BufferPatchResult
                {
                    Data = origBuf,
                    AppliedEdits = new List<BufferEdit>(),
                    DeltaBytes = 0,
                    EnvelopesUpdated = 0
                };
            }

            var uniqueMap = new Dictionary<(int Start, int End, string Rep), BufferEdit>();
            for (int i = 0; i < edits.Count; i++)
            {
                BufferEdit ed = edits[i];
                uniqueMap[(ed.Start, ed.End, ed.Representation)] = ed;
            }

            var orderedEdits = uniqueMap.Values
                .OrderBy(e => e.Start)
                .ThenBy(e => e.End)
                .ToList();

            for (int i = 1; i < orderedEdits.Count; i++)
            {
                BufferEdit prev = orderedEdits[i - 1];
                BufferEdit curr = orderedEdits[i];
                if (prev.End > curr.Start)
                {
                    throw new InvalidOperationException(
                        $"Overlapping replacement spans: [{prev.Start}..{prev.End}] ({prev.Representation}) vs [{curr.Start}..{curr.End}] ({curr.Representation})");
                }
            }

            var sortedEnvs = envelopes.Values.OrderBy(env => env.EnvStart).ToList();
            for (int i = 1; i < sortedEnvs.Count; i++)
            {
                if (sortedEnvs[i - 1].EndSizeOffset + 4 > sortedEnvs[i].EnvStart)
                {
                    throw new InvalidOperationException(
                        $"Overlapping ElementEnvelopes at 0x{sortedEnvs[i - 1].EnvStart:x} and 0x{sortedEnvs[i].EnvStart:x}");
                }
            }

            var editsByEnv = new Dictionary<int, List<BufferEdit>>();
            foreach (var env in sortedEnvs)
            {
                editsByEnv[env.EnvStart] = new List<BufferEdit>();
            }
            var standaloneEdits = new List<BufferEdit>();

            foreach (var ed in orderedEdits)
            {
                ElementEnvelope? matchedEnv = null;
                foreach (var env in sortedEnvs)
                {
                    if (env.BodyStart <= ed.Start && ed.End <= env.BodyEnd)
                    {
                        matchedEnv = env;
                        break;
                    }
                    if (ed.Start < env.EndSizeOffset + 4 && ed.End > env.EnvStart)
                    {
                        throw new InvalidOperationException(
                            $"BufferEdit [{ed.Start}..{ed.End}] crosses ElementEnvelope boundary [{env.EnvStart}..{env.EndSizeOffset + 4}]");
                    }
                }
                if (matchedEnv != null)
                {
                    editsByEnv[matchedEnv.EnvStart].Add(ed);
                }
                else
                {
                    standaloneEdits.Add(ed);
                }
            }

            var actions = new List<(int Start, int End, byte[] Bytes, bool IsEnv)>();
            foreach (var env in sortedEnvs)
            {
                var inner = editsByEnv[env.EnvStart];
                if (inner.Count == 0)
                {
                    continue;
                }

                var relEdits = inner.Select(e => new BufferEdit
                {
                    Start = e.Start - env.BodyStart,
                    End = e.End - env.BodyStart,
                    OldBytes = e.OldBytes,
                    NewBytes = e.NewBytes,
                    Representation = e.Representation,
                    OldGuid = e.OldGuid,
                    NewGuid = e.NewGuid,
                    ElementId = e.ElementId
                }).ToList();

                byte[] newBody = ApplyRawEdits(origBuf, env.BodyStart, env.BodyEnd - env.BodyStart, relEdits);
                byte[] rebuiltEnv = ElementEnvelopeCodec.RebuildEnvelope(
                    env.ElementId,
                    newBody,
                    computeAdler32: env.HasValidAdler32,
                    fallbackStamp: env.Stamp,
                    is32BitElementId: env.Is32BitElementId);

                actions.Add((env.EnvStart, env.EndSizeOffset + 4, rebuiltEnv, true));
            }

            foreach (var ed in standaloneEdits)
            {
                actions.Add((ed.Start, ed.End, ed.NewBytes, false));
            }

            actions.Sort((a, b) =>
            {
                int cmp = a.Start.CompareTo(b.Start);
                return cmp != 0 ? cmp : a.End.CompareTo(b.End);
            });

            using var ms = new MemoryStream(origBuf.Length + 256);
            int cursor = 0;
            int envelopesUpdated = 0;

            foreach (var (actStart, actEnd, actBytes, isEnv) in actions)
            {
                if (actStart < cursor)
                {
                    throw new InvalidOperationException($"Overlapping buffer assembly action at {actStart} < {cursor}");
                }
                if (actStart > cursor)
                {
                    ms.Write(origBuf, cursor, actStart - cursor);
                }
                ms.Write(actBytes, 0, actBytes.Length);
                cursor = actEnd;
                if (isEnv)
                {
                    envelopesUpdated++;
                }
            }
            if (cursor < origBuf.Length)
            {
                ms.Write(origBuf, cursor, origBuf.Length - cursor);
            }

            byte[] resultData = ms.ToArray();
            int expectedDelta = orderedEdits.Sum(e => e.NewBytes.Length - e.OldBytes.Length);
            int actualDelta = resultData.Length - origBuf.Length;
            if (actualDelta != expectedDelta)
            {
                throw new InvalidDataException(
                    $"Buffer assembly length delta mismatch: expected {expectedDelta:+#;-#;0}, got {actualDelta:+#;-#;0}");
            }

            return new BufferPatchResult
            {
                Data = resultData,
                AppliedEdits = orderedEdits,
                DeltaBytes = actualDelta,
                EnvelopesUpdated = envelopesUpdated
            };
        }

        private static byte[] ApplyRawEdits(byte[] origBuf, int sliceStart, int sliceLen, List<BufferEdit> relEdits)
        {
            using var ms = new MemoryStream(sliceLen + 64);
            int cursor = 0;
            foreach (var ed in relEdits)
            {
                if (ed.Start < cursor)
                {
                    throw new InvalidOperationException($"Overlapping BufferEdit at {ed.Start} < {cursor}");
                }
                if (ed.Start > cursor)
                {
                    ms.Write(origBuf, sliceStart + cursor, ed.Start - cursor);
                }
                ms.Write(ed.NewBytes, 0, ed.NewBytes.Length);
                cursor = ed.End;
            }
            if (cursor < sliceLen)
            {
                ms.Write(origBuf, sliceStart + cursor, sliceLen - cursor);
            }
            return ms.ToArray();
        }

        private static bool TryValidateRlsAt(
            byte[] buf,
            int rlsLenOff,
            string? guidNorm,
            out int rlsOff,
            out int rlsByteLen)
        {
            rlsOff = 0;
            rlsByteLen = 0;
            int n = buf.Length;
            if (rlsLenOff < 0 || rlsLenOff + 4 > n)
            {
                return false;
            }

            uint rlsLenU = RvtParamBinaryInspector.ReadUInt32LE(buf, rlsLenOff);
            if (rlsLenU < 45 || rlsLenU > 80)
            {
                return false;
            }

            rlsOff = rlsLenOff + 4;
            rlsByteLen = (int)rlsLenU * 2;
            if (rlsOff + rlsByteLen > n)
            {
                return false;
            }

            byte[] sig = RvtParamBinaryInspector.RlsSignatureUtf16Le;
            for (int i = 0; i < sig.Length; i++)
            {
                if (buf[rlsOff + i] != sig[i])
                {
                    return false;
                }
            }

            string rlsStr;
            try
            {
                rlsStr = Encoding.Unicode.GetString(buf, rlsOff, rlsByteLen);
            }
            catch
            {
                return false;
            }

            var m = RvtParamBinaryInspector.RlsRegex.Match(rlsStr);
            if (!m.Success)
            {
                return false;
            }

            if (guidNorm != null)
            {
                string extracted = GuidNormalizer.Normalize(m.Groups[1].Value);
                if (!string.Equals(extracted, GuidNormalizer.Normalize(guidNorm), StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool TryValidateRls2023DocEidAt(
            byte[] buf,
            int rlsLenOff,
            out int rlsOff,
            out int rlsByteLen)
        {
            rlsOff = 0;
            rlsByteLen = 0;
            int n = buf.Length;
            if (rlsLenOff < 0 || rlsLenOff + 4 > n) return false;
            uint rlsLenU = RvtParamBinaryInspector.ReadUInt32LE(buf, rlsLenOff);
            if (rlsLenU < 55 || rlsLenU > 90) return false;
            rlsOff = rlsLenOff + 4;
            rlsByteLen = (int)rlsLenU * 2;
            if (rlsOff + rlsByteLen > n) return false;
            byte[] sig = RvtParamBinaryInspector.RlsSignatureUtf16Le;
            for (int i = 0; i < sig.Length; i++)
            {
                if (buf[rlsOff + i] != sig[i]) return false;
            }
            string rlsStr;
            try
            {
                rlsStr = Encoding.Unicode.GetString(buf, rlsOff, rlsByteLen);
            }
            catch
            {
                return false;
            }
            return RvtParamBinaryInspector.RlsDocEidRegex.IsMatch(rlsStr);
        }

        private static bool TryValidateExtAt(
            byte[] buf,
            int extLenOff,
            string? guidNorm,
            out int extOff,
            out int extByteLen)
        {
            extOff = 0;
            extByteLen = 0;
            int n = buf.Length;
            if (extLenOff < 0 || extLenOff + 4 > n)
            {
                return false;
            }

            uint extLenU = RvtParamBinaryInspector.ReadUInt32LE(buf, extLenOff);
            if (extLenU < 65 || extLenU > 110)
            {
                return false;
            }

            extOff = extLenOff + 4;
            extByteLen = (int)extLenU * 2;
            if (extOff + extByteLen > n)
            {
                return false;
            }

            byte[] sig = RvtParamBinaryInspector.ExtSignatureUtf16Le;
            for (int i = 0; i < sig.Length; i++)
            {
                if (buf[extOff + i] != sig[i])
                {
                    return false;
                }
            }

            string extStr;
            try
            {
                extStr = Encoding.Unicode.GetString(buf, extOff, extByteLen);
            }
            catch
            {
                return false;
            }

            var m = RvtParamBinaryInspector.ExtRegex.Match(extStr);
            if (!m.Success)
            {
                return false;
            }

            if (guidNorm != null)
            {
                string extracted = GuidNormalizer.Normalize(m.Groups[1].Value);
                if (!string.Equals(extracted, GuidNormalizer.Normalize(guidNorm), StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static void WriteUInt32LE(byte[] buf, int off, uint val)
        {
            buf[off] = (byte)(val & 0xFF);
            buf[off + 1] = (byte)((val >> 8) & 0xFF);
            buf[off + 2] = (byte)((val >> 16) & 0xFF);
            buf[off + 3] = (byte)((val >> 24) & 0xFF);
        }
    }
}
