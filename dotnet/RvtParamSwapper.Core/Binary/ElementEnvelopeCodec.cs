using System;
using System.Collections.Generic;
using System.IO;

namespace RvtParamSwapper.Core.Binary
{
    /// <summary>
    /// Revit 0x66/0x67 element framing envelope:
    /// - R2024+ (20-byte overhead): +0x00 (8 B) element_id (u64 LE), +0x08 (4 B) body_adler32 (u32 LE),
    ///   +0x0C (4 B) rec_size (u32 LE), +0x10 (rec_size B) body, +0x10+rec_size (4 B) rec_size_end (u32 LE).
    /// - R2022  (16-byte overhead): +0x00 (4 B) element_id (u32 LE), +0x04 (4 B) body_adler32 (u32 LE),
    ///   +0x08 (4 B) rec_size (u32 LE), +0x0C (rec_size B) body, +0x0C+rec_size (4 B) rec_size_end (u32 LE).
    /// Also supports 20-byte / 16-byte empty/deleted stubs.
    /// </summary>
    public sealed class ElementEnvelope
    {
        public int EnvStart { get; }
        public ulong ElementId { get; }
        public int StampOffset { get; }
        public uint Stamp { get; }
        public int StartSizeOffset { get; }
        public int BodyStart { get; }
        public int BodyEnd { get; }
        public int EndSizeOffset { get; }
        public int RecSize { get; }
        public bool HasValidAdler32 { get; }
        public bool IsStub { get; }
        public bool Is32BitElementId { get; }

        public ElementEnvelope(
            int envStart,
            ulong elementId,
            int stampOffset,
            uint stamp,
            int startSizeOffset,
            int bodyStart,
            int bodyEnd,
            int endSizeOffset,
            int recSize,
            bool hasValidAdler32,
            bool isStub = false,
            bool is32BitElementId = false)
        {
            EnvStart = envStart;
            ElementId = elementId;
            StampOffset = stampOffset;
            Stamp = stamp;
            StartSizeOffset = startSizeOffset;
            BodyStart = bodyStart;
            BodyEnd = bodyEnd;
            EndSizeOffset = endSizeOffset;
            RecSize = recSize;
            HasValidAdler32 = hasValidAdler32;
            IsStub = isStub;
            Is32BitElementId = is32BitElementId;
        }

        public int TotalEnvelopeLength => IsStub ? (Is32BitElementId ? 16 : 20) : (EndSizeOffset + 4 - EnvStart);
    }

    public sealed class ParsedChunkEnvelopes
    {
        public List<ElementEnvelope> Envelopes { get; }
        public int RecordCount { get; }
        public int StubCount { get; }
        public bool AllAdlerValid { get; }
        public int ParsedEndOffset { get; }

        public ParsedChunkEnvelopes(
            List<ElementEnvelope> envelopes,
            int recordCount,
            int stubCount,
            bool allAdlerValid,
            int parsedEndOffset)
        {
            Envelopes = envelopes;
            RecordCount = recordCount;
            StubCount = stubCount;
            AllAdlerValid = allAdlerValid;
            ParsedEndOffset = parsedEndOffset;
        }
    }

    public sealed class Partition0x66Group
    {
        public int StartChunkListIndex { get; set; }
        public int EndChunkListIndexInclusive { get; set; }
        public bool IsMultiChunk => EndChunkListIndexInclusive > StartChunkListIndex;
        public bool ParsedCleanly { get; set; }
        public byte[] CombinedPayload { get; set; } = Array.Empty<byte>();
        public int[] OriginalChunkLengths { get; set; } = Array.Empty<int>();
        public ParsedChunkEnvelopes? Parsed { get; set; }
    }

    /// <summary>
    /// Fail-closed parser and rebuilder for 20-byte Revit element record envelopes.
    /// </summary>
    public static class ElementEnvelopeCodec
    {
        public static readonly byte[] DeletedStubSignature =
        {
            0x8F, 0x00, 0x10, 0x01, 0x02, 0x00, 0x00, 0x00, 0x80, 0x0E, 0x02, 0x00
        };

        private const uint AdlerMod = 65521u;
        private const int AdlerNMax = 5552;

        /// <summary>
        /// Compute RFC 1950 Adler-32 checksum (s1=1, s2=0, mod 65521) matching zlib.adler32.
        /// </summary>
        public static uint ComputeAdler32(byte[] data, int offset, int length)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0 || length < 0 || offset + length > data.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(length));
            }

            uint s1 = 1u;
            uint s2 = 0u;
            int idx = offset;
            int remaining = length;

            while (remaining > 0)
            {
                int chunk = remaining > AdlerNMax ? AdlerNMax : remaining;
                remaining -= chunk;
                int chunkEnd = idx + chunk;
                while (idx < chunkEnd)
                {
                    s1 += data[idx++];
                    s2 += s1;
                }
                s1 %= AdlerMod;
                s2 %= AdlerMod;
            }

            return (s2 << 16) | s1;
        }

        public static bool IsStubAt(byte[] buf, int offset, bool is32BitElementId = false)
        {
            int eidLen = is32BitElementId ? 4 : 8;
            int stubLen = eidLen + DeletedStubSignature.Length;
            if (offset < 0 || offset + stubLen > buf.Length)
            {
                return false;
            }
            for (int i = 0; i < DeletedStubSignature.Length; i++)
            {
                if (buf[offset + eidLen + i] != DeletedStubSignature[i])
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Strictly parse a complete decompressed 0x66 chunk payload from byte 0 to <c>payload.Length</c>.
        /// Returns <c>false</c> (fail-closed) if any envelope length mismatches or trailing bytes remain.
        /// </summary>
        public static bool TryParseChunk(byte[] payload, out ParsedChunkEnvelopes result, int? revitYear = null)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));

            if (revitYear.HasValue)
            {
                bool is32 = ResolveIs32BitElementId(revitYear.Value);
                return TryParseChunkInternal(payload, is32, out result);
            }

            if (TryParseChunkInternal(payload, is32BitElementId: false, out result))
            {
                return true;
            }

            if (TryParseChunkInternal(payload, is32BitElementId: true, out var r22) && r22.AllAdlerValid)
            {
                result = r22;
                return true;
            }

            return false;
        }

        public static bool TryParseChunkExplicit(byte[] payload, bool is32BitElementId, out ParsedChunkEnvelopes result)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            return TryParseChunkInternal(payload, is32BitElementId, out result);
        }

        public static bool ResolveIs32BitElementId(int revitYear)
        {
            if (RevitVersionProfileRegistry.TryGetProfile(revitYear, out var prof) && prof != null)
            {
                return prof.Is32BitElementId;
            }
            return revitYear <= 2023;
        }

        public static bool IsEndOfPartitionSentinelAt(byte[] buf, int offset, bool is32BitElementId)
        {
            int eidLen = is32BitElementId ? 4 : 8;
            int total = eidLen + 12;
            if (offset < 0 || offset + total != buf.Length)
            {
                return false;
            }
            for (int i = 0; i < eidLen; i++)
            {
                if (buf[offset + i] != 0xFF) return false;
            }
            return ReadUInt32LE(buf, offset + eidLen) == 1u &&
                   ReadUInt32LE(buf, offset + eidLen + 4) == 0u &&
                   ReadUInt32LE(buf, offset + eidLen + 8) == 0u;
        }

        /// <summary>
        /// Read a single 0x66 chunk or a contiguous multi-chunk large 0x66 element (&gt;= 131072 B) starting at <paramref name="startIndex"/>.
        /// </summary>
        public static bool TryRead0x66GroupAt(
            IReadOnlyList<StreamChunk> chunks,
            int startIndex,
            int? revitYear,
            out Partition0x66Group group)
        {
            if (chunks == null) throw new ArgumentNullException(nameof(chunks));
            return TryRead0x66GroupInternal(
                chunks.Count,
                idx => (chunks[idx].Flags, chunks[idx].Payload),
                startIndex,
                explicitIs32Bit: null,
                revitYear: revitYear,
                out group);
        }

        /// <summary>
        /// Overload for raw (Flags, Payload) chunk tuples.
        /// </summary>
        public static bool TryRead0x66GroupAt(
            IReadOnlyList<(uint? Flags, byte[] Payload)> chunks,
            int startIndex,
            int? revitYear,
            out Partition0x66Group group)
        {
            if (chunks == null) throw new ArgumentNullException(nameof(chunks));
            return TryRead0x66GroupInternal(
                chunks.Count,
                idx => chunks[idx],
                startIndex,
                explicitIs32Bit: null,
                revitYear: revitYear,
                out group);
        }

        private static bool TryRead0x66GroupInternal(
            int count,
            Func<int, (uint? Flags, byte[] Payload)> getChunk,
            int startIndex,
            bool? explicitIs32Bit,
            int? revitYear,
            out Partition0x66Group group)
        {
            if (startIndex < 0 || startIndex >= count)
            {
                throw new ArgumentOutOfRangeException(nameof(startIndex));
            }

            var first = getChunk(startIndex);
            byte[] buf = first.Payload ?? Array.Empty<byte>();
            if (first.Flags != 0x66u)
            {
                group = new Partition0x66Group
                {
                    StartChunkListIndex = startIndex,
                    EndChunkListIndexInclusive = startIndex,
                    ParsedCleanly = false,
                    CombinedPayload = buf,
                    OriginalChunkLengths = new[] { buf.Length },
                    Parsed = null
                };
                return false;
            }

            ParsedChunkEnvelopes? singleParsed;
            bool singleOk = explicitIs32Bit.HasValue
                ? TryParseChunkExplicit(buf, explicitIs32Bit.Value, out singleParsed)
                : TryParseChunk(buf, out singleParsed, revitYear);
            if (singleOk)
            {
                group = new Partition0x66Group
                {
                    StartChunkListIndex = startIndex,
                    EndChunkListIndexInclusive = startIndex,
                    ParsedCleanly = true,
                    CombinedPayload = buf,
                    OriginalChunkLengths = new[] { buf.Length },
                    Parsed = singleParsed
                };
                return true;
            }

            // Multi-chunk large element (>= 131072 B)
            if (buf.Length >= 131072)
            {
                bool[] widthsToTry;
                if (explicitIs32Bit.HasValue)
                {
                    widthsToTry = new[] { explicitIs32Bit.Value };
                }
                else if (revitYear.HasValue)
                {
                    widthsToTry = new[] { ResolveIs32BitElementId(revitYear.Value) };
                }
                else
                {
                    widthsToTry = new[] { false, true };
                }

                foreach (bool is32 in widthsToTry)
                {
                    int eidLen = is32 ? 4 : 8;
                    int headerLen = eidLen + 8;
                    int overhead = headerLen + 4;
                    if (buf.Length < overhead || IsStubAt(buf, 0, is32))
                    {
                        continue;
                    }

                    uint rsz0 = ReadUInt32LE(buf, eidLen + 4);
                    if (rsz0 <= (uint)(buf.Length - overhead))
                    {
                        continue;
                    }

                    long targetLen = (long)headerLen + rsz0 + 4;
                    var lengths = new List<int> { buf.Length };
                    using var ms = new MemoryStream();
                    ms.Write(buf, 0, buf.Length);

                    int j = startIndex + 1;
                    while (j < count && ms.Length < targetLen)
                    {
                        var nxt = getChunk(j);
                        if (nxt.Flags != 0x66u)
                        {
                            break;
                        }
                        byte[] nxtBuf = nxt.Payload ?? Array.Empty<byte>();
                        ms.Write(nxtBuf, 0, nxtBuf.Length);
                        lengths.Add(nxtBuf.Length);
                        j++;
                    }

                    if (ms.Length == targetLen)
                    {
                        byte[] stitched = ms.ToArray();
                        if (TryParseChunkExplicit(stitched, is32, out var mParsed))
                        {
                            group = new Partition0x66Group
                            {
                                StartChunkListIndex = startIndex,
                                EndChunkListIndexInclusive = j - 1,
                                ParsedCleanly = true,
                                CombinedPayload = stitched,
                                OriginalChunkLengths = lengths.ToArray(),
                                Parsed = mParsed
                            };
                            return true;
                        }
                    }
                }
            }

            group = new Partition0x66Group
            {
                StartChunkListIndex = startIndex,
                EndChunkListIndexInclusive = startIndex,
                ParsedCleanly = false,
                CombinedPayload = buf,
                OriginalChunkLengths = new[] { buf.Length },
                Parsed = null
            };
            return false;
        }

        /// <summary>
        /// Find the non-stub ElementEnvelope whose body contains [<paramref name="editStart"/>..<paramref name="editEnd"/>).
        /// Sets <paramref name="crossesBoundary"/> = true if the edit intersects an envelope header/footer or deleted stub.
        /// </summary>
        public static ElementEnvelope? FindEnclosingEnvelope(
            ParsedChunkEnvelopes parsed,
            int editStart,
            int editEnd,
            out bool crossesBoundary)
        {
            if (parsed == null) throw new ArgumentNullException(nameof(parsed));
            crossesBoundary = false;

            for (int i = 0; i < parsed.Envelopes.Count; i++)
            {
                ElementEnvelope env = parsed.Envelopes[i];
                if (!env.IsStub && env.BodyStart <= editStart && editEnd <= env.BodyEnd)
                {
                    crossesBoundary = false;
                    return env;
                }
                if (editStart < env.EndSizeOffset + 4 && editEnd > env.EnvStart)
                {
                    crossesBoundary = true;
                    return null;
                }
            }

            return null;
        }

        /// <summary>
        /// Split a patched multi-chunk 0x66 buffer back into the original chunk count.
        /// Preserves original chunk boundaries when total length is unchanged, or places variable-length delta into the final chunk.
        /// </summary>
        public static byte[][] SplitMultiChunkPayload(byte[] patchedPayload, int[] originalChunkLengths)
        {
            if (patchedPayload == null) throw new ArgumentNullException(nameof(patchedPayload));
            if (originalChunkLengths == null || originalChunkLengths.Length == 0)
            {
                throw new ArgumentException("Original chunk lengths must not be empty.", nameof(originalChunkLengths));
            }

            int k = originalChunkLengths.Length;
            long origTotal = 0;
            for (int i = 0; i < k; i++)
            {
                if (originalChunkLengths[i] <= 0)
                {
                    throw new InvalidDataException($"Original chunk {i} has non-positive length {originalChunkLengths[i]}.");
                }
                origTotal += originalChunkLengths[i];
            }

            if (patchedPayload.Length == 0)
            {
                throw new InvalidDataException("Patched multi-chunk payload cannot be empty.");
            }

            var slices = new byte[k][];
            if (patchedPayload.Length == origTotal)
            {
                int offset = 0;
                for (int i = 0; i < k; i++)
                {
                    int len = originalChunkLengths[i];
                    var slice = new byte[len];
                    Buffer.BlockCopy(patchedPayload, offset, slice, 0, len);
                    slices[i] = slice;
                    offset += len;
                }
                return slices;
            }

            int pos = 0;
            for (int i = 0; i < k - 1; i++)
            {
                int remainingChunksAfter = k - 1 - i;
                int maxAllowed = patchedPayload.Length - pos - remainingChunksAfter;
                if (maxAllowed <= 0)
                {
                    throw new InvalidDataException(
                        $"Cannot split {patchedPayload.Length}-byte patched payload across {k} chunks without creating an empty chunk.");
                }
                int len = Math.Min(originalChunkLengths[i], maxAllowed);
                if (len <= 0)
                {
                    throw new InvalidDataException(
                        $"Cannot split {patchedPayload.Length}-byte patched payload across {k} chunks without creating an empty chunk.");
                }
                var slice = new byte[len];
                Buffer.BlockCopy(patchedPayload, pos, slice, 0, len);
                slices[i] = slice;
                pos += len;
            }

            int lastLen = patchedPayload.Length - pos;
            if (lastLen <= 0)
            {
                throw new InvalidDataException(
                    $"Cannot split {patchedPayload.Length}-byte patched payload across {k} chunks: final chunk would be empty.");
            }
            var lastSlice = new byte[lastLen];
            Buffer.BlockCopy(patchedPayload, pos, lastSlice, 0, lastLen);
            slices[k - 1] = lastSlice;
            return slices;
        }

        /// <summary>
        /// Validate 100% of decompressed 0x66 chunks (including multi-chunk stitched records) for a given ElementId width.
        /// Used by RevitVersionCalibrator to prove 32-bit vs 64-bit ElementId width with zero ambiguity.
        /// </summary>
        public static bool ValidateAll0x66Chunks(
            IReadOnlyList<byte[]> chunks0x66,
            bool is32BitElementId,
            out int totalRecords,
            out int totalStubs,
            out int adlerBadCount)
        {
            totalRecords = 0;
            totalStubs = 0;
            adlerBadCount = 0;
            if (chunks0x66 == null || chunks0x66.Count == 0)
            {
                return false;
            }

            int i = 0;
            while (i < chunks0x66.Count)
            {
                if (!TryRead0x66GroupInternal(
                    chunks0x66.Count,
                    idx => (0x66u, chunks0x66[idx]),
                    i,
                    explicitIs32Bit: is32BitElementId,
                    revitYear: null,
                    out var group) ||
                    group.Parsed == null)
                {
                    return false;
                }

                totalRecords += group.Parsed.RecordCount;
                totalStubs += group.Parsed.StubCount;
                if (!group.Parsed.AllAdlerValid)
                {
                    for (int e = 0; e < group.Parsed.Envelopes.Count; e++)
                    {
                        if (!group.Parsed.Envelopes[e].IsStub && !group.Parsed.Envelopes[e].HasValidAdler32)
                        {
                            adlerBadCount++;
                        }
                    }
                }
                i = group.EndChunkListIndexInclusive + 1;
            }

            return totalRecords > 0 && adlerBadCount == 0;
        }

        private static bool TryParseChunkInternal(byte[] payload, bool is32BitElementId, out ParsedChunkEnvelopes result)
        {
            int eidLen = is32BitElementId ? 4 : 8;
            int headerLen = eidLen + 8;   // eid + adler32(4) + rec_size(4)
            int overhead = headerLen + 4; // + rec_size_end(4)

            var envs = new List<ElementEnvelope>();
            int pos = 0;
            int n = payload.Length;
            int recordCount = 0;
            int stubCount = 0;
            bool allAdlerValid = true;

            while (pos < n)
            {
                if (pos + overhead > n)
                {
                    result = new ParsedChunkEnvelopes(envs, recordCount, stubCount, false, pos);
                    return false;
                }

                if (IsEndOfPartitionSentinelAt(payload, pos, is32BitElementId))
                {
                    pos = n;
                    break;
                }

                ulong eid = is32BitElementId ? ReadUInt32LE(payload, pos) : ReadUInt64LE(payload, pos);
                if (IsStubAt(payload, pos, is32BitElementId))
                {
                    envs.Add(new ElementEnvelope(
                        envStart: pos,
                        elementId: eid,
                        stampOffset: pos + eidLen,
                        stamp: ReadUInt32LE(payload, pos + eidLen),
                        startSizeOffset: pos + eidLen + 4,
                        bodyStart: pos + overhead,
                        bodyEnd: pos + overhead,
                        endSizeOffset: pos + headerLen,
                        recSize: 0,
                        hasValidAdler32: true,
                        isStub: true,
                        is32BitElementId: is32BitElementId));
                    stubCount++;
                    pos += overhead;
                    continue;
                }

                uint stamp = ReadUInt32LE(payload, pos + eidLen);
                uint recSizeU = ReadUInt32LE(payload, pos + eidLen + 4);
                if (recSizeU > (uint)(n - pos - overhead))
                {
                    result = new ParsedChunkEnvelopes(envs, recordCount, stubCount, false, pos);
                    return false;
                }

                int recSize = (int)recSizeU;
                int bodyStart = pos + headerLen;
                int bodyEnd = bodyStart + recSize;
                uint recSizeEnd = ReadUInt32LE(payload, bodyEnd);
                if (recSizeEnd != recSizeU)
                {
                    result = new ParsedChunkEnvelopes(envs, recordCount, stubCount, false, pos);
                    return false;
                }

                uint actualAdler = ComputeAdler32(payload, bodyStart, recSize);
                bool adlerOk = actualAdler == stamp;
                if (!adlerOk)
                {
                    allAdlerValid = false;
                }

                envs.Add(new ElementEnvelope(
                    envStart: pos,
                    elementId: eid,
                    stampOffset: pos + eidLen,
                    stamp: stamp,
                    startSizeOffset: pos + eidLen + 4,
                    bodyStart: bodyStart,
                    bodyEnd: bodyEnd,
                    endSizeOffset: bodyEnd,
                    recSize: recSize,
                    hasValidAdler32: adlerOk,
                    isStub: false,
                    is32BitElementId: is32BitElementId));
                recordCount++;
                pos = bodyEnd + 4;
            }

            result = new ParsedChunkEnvelopes(envs, recordCount, stubCount, allAdlerValid, pos);
            return pos == n;
        }

        public static ParsedChunkEnvelopes ParseChunkOrThrow(byte[] payload, int? revitYear = null)
        {
            if (!TryParseChunk(payload, out var result, revitYear))
            {
                throw new InvalidDataException(
                    $"Failed to parse Revit 0x66 element envelopes cleanly (stopped at offset {result.ParsedEndOffset} of {payload.Length} bytes).");
            }
            return result;
        }

        /// <summary>
        /// Locate the enclosing Revit element envelope around an inner element offset (e.g. SharedParameterElement GUID).
        /// </summary>
        public static ElementEnvelope? LocateEnclosingEnvelope(
            byte[] buf,
            int innerStart,
            int innerEndRequired,
            int maxLookback = 65536,
            int? revitYear = null)
        {
            if (buf == null) throw new ArgumentNullException(nameof(buf));
            int n = buf.Length;
            if (innerStart < 0 || innerEndRequired > n)
            {
                return null;
            }

            bool is32 = revitYear.HasValue && ResolveIs32BitElementId(revitYear.Value);
            bool try32Bit = !revitYear.HasValue || is32;
            bool try64Bit = !revitYear.HasValue || !is32;

            if (try64Bit && innerEndRequired + 8 <= n)
            {
                ulong eid = ReadUInt64LE(buf, innerEndRequired);
                var env = LocateEnclosingEnvelopeByEid(buf, eid, innerStart, innerEndRequired + 8, maxLookback, is32BitElementId: false);
                if (env != null)
                {
                    return env;
                }
            }

            if (try32Bit)
            {
                // In Revit 2020–2023, int32 BuiltInParameterGroup sits at innerEndRequired..+4, uint32 ElementId sits at +4..+8
                if (innerEndRequired + 8 <= n)
                {
                    uint eid4 = ReadUInt32LE(buf, innerEndRequired + 4);
                    var env = LocateEnclosingEnvelopeByEid(buf, eid4, innerStart, innerEndRequired + 8, maxLookback, is32BitElementId: true);
                    if (env != null)
                    {
                        return env;
                    }
                }
                if (innerEndRequired + 4 <= n)
                {
                    uint eid4Direct = ReadUInt32LE(buf, innerEndRequired);
                    var env = LocateEnclosingEnvelopeByEid(buf, eid4Direct, innerStart, innerEndRequired + 4, maxLookback, is32BitElementId: true);
                    if (env != null)
                    {
                        return env;
                    }
                }
            }

            return null;
        }

        public static ElementEnvelope? LocateEnclosingEnvelopeByEid(
            byte[] buf,
            ulong eid,
            int innerStart,
            int innerEnd,
            int maxLookback = 65536,
            bool is32BitElementId = false)
        {
            int eidLen = is32BitElementId ? 4 : 8;
            int headerLen = eidLen + 8;
            int overhead = headerLen + 4;
            byte[] eidBytes = new byte[eidLen];
            if (is32BitElementId)
            {
                WriteUInt32LE(eidBytes, 0, checked((uint)eid));
            }
            else
            {
                WriteUInt64LE(eidBytes, 0, eid);
            }

            int searchStart = Math.Max(0, innerStart - maxLookback);
            int pos = innerStart;
            while (pos > searchStart)
            {
                int cand = LastIndexOfBytes(buf, eidBytes, searchStart, pos - searchStart);
                if (cand == -1)
                {
                    return null;
                }
                pos = cand;
                if (cand + headerLen <= innerStart)
                {
                    uint stamp = ReadUInt32LE(buf, cand + eidLen);
                    uint recSizeU = ReadUInt32LE(buf, cand + eidLen + 4);
                    if (recSizeU > 0 && recSizeU <= (uint)(buf.Length - cand - overhead))
                    {
                        int recSize = (int)recSizeU;
                        int bodyStart = cand + headerLen;
                        int bodyEnd = bodyStart + recSize;
                        if (bodyStart <= innerStart &&
                            innerEnd <= bodyEnd &&
                            bodyEnd + 4 <= buf.Length &&
                            ReadUInt32LE(buf, bodyEnd) == recSizeU)
                        {
                            uint adler = ComputeAdler32(buf, bodyStart, recSize);
                            return new ElementEnvelope(
                                envStart: cand,
                                elementId: eid,
                                stampOffset: cand + eidLen,
                                stamp: stamp,
                                startSizeOffset: cand + eidLen + 4,
                                bodyStart: bodyStart,
                                bodyEnd: bodyEnd,
                                endSizeOffset: bodyEnd,
                                recSize: recSize,
                                hasValidAdler32: adler == stamp,
                                isStub: false,
                                is32BitElementId: is32BitElementId);
                        }
                    }
                }
            }
            return null;
        }

        public static byte[] RebuildEnvelope(
            ulong elementId,
            byte[] newBody,
            bool computeAdler32 = true,
            uint fallbackStamp = 0,
            bool is32BitElementId = false)
        {
            if (newBody == null) throw new ArgumentNullException(nameof(newBody));
            uint recSize = checked((uint)newBody.Length);
            uint stamp = computeAdler32 ? ComputeAdler32(newBody, 0, newBody.Length) : fallbackStamp;

            int eidLen = is32BitElementId ? 4 : 8;
            int headerLen = eidLen + 8;
            byte[] outBytes = new byte[headerLen + newBody.Length + 4];
            if (is32BitElementId)
            {
                WriteUInt32LE(outBytes, 0, checked((uint)elementId));
            }
            else
            {
                WriteUInt64LE(outBytes, 0, elementId);
            }
            WriteUInt32LE(outBytes, eidLen, stamp);
            WriteUInt32LE(outBytes, eidLen + 4, recSize);
            Buffer.BlockCopy(newBody, 0, outBytes, headerLen, newBody.Length);
            WriteUInt32LE(outBytes, headerLen + newBody.Length, recSize);
            return outBytes;
        }

        private static int LastIndexOfBytes(byte[] haystack, byte[] needle, int start, int count)
        {
            if (count < needle.Length) return -1;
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

        private static uint ReadUInt32LE(byte[] buf, int off) =>
            (uint)(buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24));

        private static ulong ReadUInt64LE(byte[] buf, int off) =>
            ReadUInt32LE(buf, off) | ((ulong)ReadUInt32LE(buf, off + 4) << 32);

        private static void WriteUInt32LE(byte[] buf, int off, uint val)
        {
            buf[off] = (byte)(val & 0xFF);
            buf[off + 1] = (byte)((val >> 8) & 0xFF);
            buf[off + 2] = (byte)((val >> 16) & 0xFF);
            buf[off + 3] = (byte)((val >> 24) & 0xFF);
        }

        private static void WriteUInt64LE(byte[] buf, int off, ulong val)
        {
            WriteUInt32LE(buf, off, (uint)(val & 0xFFFFFFFFUL));
            WriteUInt32LE(buf, off + 4, (uint)(val >> 32));
        }
    }
}
