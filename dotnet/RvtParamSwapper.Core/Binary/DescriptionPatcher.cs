using System;
using System.Text;

namespace RvtParamSwapper.Core.Binary
{
    public sealed class DescriptionSlot
    {
        public int LenOffset { get; set; }
        public int DescOffset { get; set; }
        public int DescByteLen { get; set; }
        public string CurrentDescription { get; set; } = string.Empty;
        public ulong ElementId { get; set; }
        public ushort ClassTag { get; set; }
        public int RefCount { get; set; }
        public int AfterDescOffset { get; set; }
    }

    /// <summary>
    /// Structural locator and variable-length UTF-16LE patcher for SharedParameterElement.DESCRIPTION:
    /// double-anchored at body+0x69 (forward) and [FF*4][class_tag:u16][ref_count:u32][u64*cnt]
    /// ending exactly at guidOffset (backward).
    /// </summary>
    public static class DescriptionPatcher
    {
        public const string RepDescriptionUtf16 = "shared_param_description_utf16le";

        private const int HeaderMagicRelOffset = 0;
        private const int BodyEidRelOffset = 0x26;          // uint32 (2020–2023) or uint64 (2024+) == env.ElementId
        private const int PadZerosRelOffset32 = 0x46;       // 3 zero bytes (2020–2023)
        private const int DescLenRelOffset32 = 0x49;        // 73: uint32 char len (2020–2023)
        private const int DescTextRelOffset32 = 0x4D;       // 77: UTF-16LE bytes (2020–2023)
        private const int PadZerosRelOffset64 = 0x66;       // 3 zero bytes (2024+)
        private const int DescLenRelOffset64 = 0x69;        // 105: uint32 char len (2024+)
        private const int DescTextRelOffset64 = 0x6D;       // 109: UTF-16LE bytes (2024+)

        private static bool ResolveIs32BitPrefix(int? revitYear, bool fallbackIs32Bit)
        {
            if (revitYear.HasValue)
            {
                if (RevitVersionProfileRegistry.TryGetProfile(revitYear.Value, out var prof) && prof != null)
                {
                    return prof.Is32BitElementId;
                }
                return revitYear.Value <= 2023;
            }
            return fallbackIs32Bit;
        }

        /// <summary>
        /// Locate and double-anchor the DESCRIPTION slot inside an enclosing ElementEnvelope.
        /// </summary>
        public static DescriptionSlot? LocateSharedParamDescription(
            byte[] buf,
            ElementEnvelope env,
            int guidOffset,
            ushort? expectedClassTag = null,
            int? revitYear = null)
        {
            if (buf == null) throw new ArgumentNullException(nameof(buf));
            if (env == null) throw new ArgumentNullException(nameof(env));

            bool is32Bit = ResolveIs32BitPrefix(revitYear, env.Is32BitElementId);
            int descLenRel = is32Bit ? DescLenRelOffset32 : DescLenRelOffset64;
            int descTextRel = is32Bit ? DescTextRelOffset32 : DescTextRelOffset64;
            int refStride = is32Bit ? 4 : 8;

            if (env.IsStub || env.RecSize < descTextRel + 10)
            {
                return null;
            }

            int bodyStart = env.BodyStart;
            if (guidOffset < bodyStart + descTextRel + 10 || guidOffset + 16 > env.BodyEnd)
            {
                return null;
            }

            // 1. Forward prefix verification inside SharedParameterElement body
            if (!VerifyPrefixHeaderAt(buf, bodyStart + descLenRel, env.ElementId, revitYear, is32Bit))
            {
                return null;
            }

            int lenOff = bodyStart + descLenRel;
            int descOff = bodyStart + descTextRel;
            uint descCharsU = RvtParamBinaryInspector.ReadUInt32LE(buf, lenOff);
            if (descCharsU > 32768)
            {
                return null;
            }
            int descByteLen = (int)descCharsU * 2;
            int descEnd = descOff + descByteLen;
            if (descEnd + 10 > guidOffset)
            {
                return null;
            }

            // 2. Backward structural verification: [FF FF FF FF][class_tag:u16][ref_count:u32][eid*ref_count] == guidOffset
            if (!TryVerifyClassRefBlock(buf, descEnd, guidOffset, expectedClassTag, refStride, out ushort classTag, out int refCount))
            {
                return null;
            }

            string currentDesc = descByteLen > 0
                ? Encoding.Unicode.GetString(buf, descOff, descByteLen)
                : string.Empty;

            return new DescriptionSlot
            {
                LenOffset = lenOff,
                DescOffset = descOff,
                DescByteLen = descByteLen,
                CurrentDescription = currentDesc,
                ElementId = env.ElementId,
                ClassTag = classTag,
                RefCount = refCount,
                AfterDescOffset = descEnd
            };
        }

        /// <summary>
        /// Buffer-only DESCRIPTION extractor (used by RvtParamBinaryInspector when scanning chunk payloads).
        /// Verifies both the trailing [FF*4][class_tag][ref_count] anchor before guidOffset and the prefix header.
        /// </summary>
        public static bool TryExtractDescriptionFromBuffer(
            byte[] buf,
            int guidOffset,
            ushort? expectedClassTag,
            out string description,
            int? revitYear = null)
        {
            description = string.Empty;
            if (buf == null || guidOffset < DescTextRelOffset32 + 10 || guidOffset > buf.Length)
            {
                return false;
            }

            if (revitYear.HasValue)
            {
                bool is32 = ResolveIs32BitPrefix(revitYear, false);
                return TryExtractDescriptionForProfile(
                    buf, guidOffset, expectedClassTag, revitYear, is32Bit: is32, out description);
            }

            if (TryExtractDescriptionForProfile(buf, guidOffset, expectedClassTag, null, is32Bit: false, out description))
            {
                return true;
            }
            return TryExtractDescriptionForProfile(buf, guidOffset, expectedClassTag, null, is32Bit: true, out description);
        }

        private static bool TryExtractDescriptionForProfile(
            byte[] buf,
            int guidOffset,
            ushort? expectedClassTag,
            int? revitYear,
            bool is32Bit,
            out string description)
        {
            description = string.Empty;
            int descLenRel = is32Bit ? DescLenRelOffset32 : DescLenRelOffset64;
            int descTextRel = is32Bit ? DescTextRelOffset32 : DescTextRelOffset64;
            int refStride = is32Bit ? 4 : 8;

            if (guidOffset < descTextRel + 10)
            {
                return false;
            }

            // Locate [FF FF FF FF][class_tag][ref_count] right before [eid*ref_count] ending at guidOffset
            int? descEndOpt = null;
            for (int refCnt = 0; refCnt < 128; refCnt++)
            {
                int cand = guidOffset - 10 - refStride * refCnt;
                if (cand < descTextRel)
                {
                    break;
                }
                if (buf[cand] == 0xFF && buf[cand + 1] == 0xFF && buf[cand + 2] == 0xFF && buf[cand + 3] == 0xFF &&
                    RvtParamBinaryInspector.ReadUInt32LE(buf, cand + 6) == (uint)refCnt)
                {
                    ushort cls = RvtParamBinaryInspector.ReadUInt16LE(buf, cand + 4);
                    if (!expectedClassTag.HasValue || cls == expectedClassTag.Value)
                    {
                        descEndOpt = cand;
                        break;
                    }
                }
            }

            if (!descEndOpt.HasValue)
            {
                return false;
            }

            int descEnd = descEndOpt.Value;
            int maxChars = Math.Min(4096, (descEnd - descTextRel) / 2);
            for (int chars = 0; chars <= maxChars; chars++)
            {
                int lenOff = descEnd - 4 - chars * 2;
                if (lenOff < descLenRel)
                {
                    break;
                }
                if (RvtParamBinaryInspector.ReadUInt32LE(buf, lenOff) != (uint)chars)
                {
                    continue;
                }
                if (!VerifyPrefixHeaderAt(buf, lenOff, expectedEid: null, revitYear: revitYear, is32Bit: is32Bit))
                {
                    continue;
                }

                description = chars > 0
                    ? Encoding.Unicode.GetString(buf, lenOff + 4, chars * 2)
                    : string.Empty;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Build a single contiguous edit replacing [u32 len][UTF-16LE Description].
        /// Returns null when the description already matches OR when overwriteWithEmpty=false guards against wiping a non-empty description.
        /// </summary>
        public static BufferEdit? BuildDescriptionEdit(
            DescriptionSlot slot,
            string? newDescription,
            string oldGuid,
            string newGuid,
            bool overwriteWithEmpty = false,
            bool allowNoOp = false)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));

            string targetDesc = newDescription ?? string.Empty;
            if (!overwriteWithEmpty && targetDesc.Length == 0 && slot.CurrentDescription.Length > 0)
            {
                return null;
            }
            if (!allowNoOp && string.Equals(slot.CurrentDescription, targetDesc, StringComparison.Ordinal))
            {
                return null;
            }

            byte[] oldU16 = Encoding.Unicode.GetBytes(slot.CurrentDescription);
            byte[] newU16 = Encoding.Unicode.GetBytes(targetDesc);
            if (oldU16.AsSpan().SequenceEqual(newU16.AsSpan()))
            {
                return null;
            }

            byte[] oldSpan = new byte[4 + slot.DescByteLen];
            WriteUInt32LE(oldSpan, 0, (uint)(slot.DescByteLen / 2));
            Buffer.BlockCopy(oldU16, 0, oldSpan, 4, oldU16.Length);

            byte[] newSpan = new byte[4 + newU16.Length];
            WriteUInt32LE(newSpan, 0, checked((uint)(newU16.Length / 2)));
            Buffer.BlockCopy(newU16, 0, newSpan, 4, newU16.Length);

            return new BufferEdit
            {
                Start = slot.LenOffset,
                End = slot.AfterDescOffset,
                OldBytes = oldSpan,
                NewBytes = newSpan,
                Representation = RepDescriptionUtf16,
                OldGuid = oldGuid,
                NewGuid = newGuid,
                ElementId = (long)slot.ElementId
            };
        }

        private static bool TryVerifyClassRefBlock(
            byte[] buf,
            int descEnd,
            int guidOffset,
            ushort? expectedClassTag,
            int refStride,
            out ushort classTag,
            out int refCount)
        {
            classTag = 0;
            refCount = 0;

            int gap = guidOffset - descEnd - 10;
            if (gap < 0 || (gap % refStride) != 0)
            {
                return false;
            }
            if (buf[descEnd] != 0xFF || buf[descEnd + 1] != 0xFF || buf[descEnd + 2] != 0xFF || buf[descEnd + 3] != 0xFF)
            {
                return false;
            }

            classTag = RvtParamBinaryInspector.ReadUInt16LE(buf, descEnd + 4);
            if (expectedClassTag.HasValue && classTag != expectedClassTag.Value)
            {
                return false;
            }

            uint refCntU = RvtParamBinaryInspector.ReadUInt32LE(buf, descEnd + 6);
            int expectedRefCnt = gap / refStride;
            if (refCntU != (uint)expectedRefCnt)
            {
                return false;
            }

            refCount = expectedRefCnt;
            return true;
        }

        private static bool VerifyPrefixHeaderAt(byte[] buf, int lenOff, ulong? expectedEid, int? revitYear, bool is32Bit)
        {
            int descLenRel = is32Bit ? DescLenRelOffset32 : DescLenRelOffset64;
            int bodyStart = lenOff - descLenRel;
            if (bodyStart < 0 || lenOff > buf.Length)
            {
                return false;
            }

            // +0x00..+0x04: SharedParamBodyMagic from RevitVersionProfileRegistry
            uint magic = RvtParamBinaryInspector.ReadUInt32LE(buf, bodyStart + HeaderMagicRelOffset);
            bool magicOk = false;
            if (revitYear.HasValue && RevitVersionProfileRegistry.TryGetProfile(revitYear.Value, out var prof) && prof != null)
            {
                magicOk = magic == prof.SharedParamBodyMagic;
            }
            else
            {
                foreach (var p in RevitVersionProfileRegistry.GetAllProfiles())
                {
                    if (p.Is32BitElementId == is32Bit && p.SharedParamBodyMagic == magic)
                    {
                        magicOk = true;
                        break;
                    }
                }
                // Future 2028+ calibration fallback before profile registration
                if (!magicOk && revitYear.HasValue && revitYear.Value > RevitVersionProfileRegistry.MaxBuiltInRevitYear)
                {
                    magicOk = magic >= 0x0C85u && magic <= 0x2000u;
                }
            }
            if (!magicOk)
            {
                return false;
            }

            // +0x04..+0x22: 30 zero bytes
            for (int i = 0x04; i < 0x22; i++)
            {
                if (buf[bodyStart + i] != 0x00)
                {
                    return false;
                }
            }
            // +0x22..+0x26: 1
            if (RvtParamBinaryInspector.ReadUInt32LE(buf, bodyStart + 0x22) != 1u)
            {
                return false;
            }

            if (is32Bit)
            {
                // +0x26..+0x2A: uint32 element_id
                if (expectedEid.HasValue)
                {
                    uint bodyEid32 = RvtParamBinaryInspector.ReadUInt32LE(buf, bodyStart + BodyEidRelOffset);
                    if (bodyEid32 != expectedEid.Value)
                    {
                        return false;
                    }
                }
                // +0x2A..+0x2E: 4 bytes of 0xFF (int32 -1)
                for (int i = 0x2A; i < 0x2E; i++)
                {
                    if (buf[bodyStart + i] != 0xFF) return false;
                }
                // +0x2E..+0x32: int32 owner ElementId (-1 in .rvt, >0 in .rfa)
                int ownerEid32 = unchecked((int)RvtParamBinaryInspector.ReadUInt32LE(buf, bodyStart + 0x2E));
                if (ownerEid32 != -1 && ownerEid32 <= 0)
                {
                    return false;
                }
                // +0x32..+0x42: 16 bytes of 0xFF (4 x int32 -1)
                for (int i = 0x32; i < 0x42; i++)
                {
                    if (buf[bodyStart + i] != 0xFF) return false;
                }
                // +0x46..+0x49: 3 zero bytes right before desc_char_len
                if (buf[bodyStart + PadZerosRelOffset32] != 0x00 ||
                    buf[bodyStart + PadZerosRelOffset32 + 1] != 0x00 ||
                    buf[bodyStart + PadZerosRelOffset32 + 2] != 0x00)
                {
                    return false;
                }
                return true;
            }

            // +0x26..+0x2E: uint64 element_id
            if (expectedEid.HasValue)
            {
                ulong bodyEid = (ulong)RvtParamBinaryInspector.ReadInt64LE(buf, bodyStart + BodyEidRelOffset);
                if (bodyEid != expectedEid.Value)
                {
                    return false;
                }
            }
            // +0x2E..+0x36: 8 bytes of 0xFF (int64 -1)
            for (int i = 0x2E; i < 0x36; i++)
            {
                if (buf[bodyStart + i] != 0xFF)
                {
                    return false;
                }
            }
            // +0x36..+0x3E: owner ElementId (-1 in .rvt project models, positive FamilyManager ElementId in .rfa families)
            long ownerEid = RvtParamBinaryInspector.ReadInt64LE(buf, bodyStart + 0x36);
            if (ownerEid != -1L && ownerEid <= 0L)
            {
                return false;
            }
            // +0x3E..+0x5E: 32 bytes of 0xFF (4 x int64 -1)
            for (int i = 0x3E; i < 0x5E; i++)
            {
                if (buf[bodyStart + i] != 0xFF)
                {
                    return false;
                }
            }
            // +0x66..+0x69: 3 zero bytes right before desc_char_len
            if (buf[bodyStart + PadZerosRelOffset64] != 0x00 ||
                buf[bodyStart + PadZerosRelOffset64 + 1] != 0x00 ||
                buf[bodyStart + PadZerosRelOffset64 + 2] != 0x00)
            {
                return false;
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
