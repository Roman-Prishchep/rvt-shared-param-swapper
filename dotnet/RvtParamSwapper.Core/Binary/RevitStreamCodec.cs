using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace RvtParamSwapper.Core.Binary
{
    /// <summary>
    /// Single compressed chunk inside a Revit OLE2 stream.
    /// </summary>
    public sealed class StreamChunk
    {
        public int Index { get; set; }
        public string Codec { get; set; } = "gzip"; // "gzip", "zlib", "deflate_zdict", "raw_deflate"
        public byte[] Payload { get; private set; } = Array.Empty<byte>();
        public byte[] OrigCompressed { get; set; } = Array.Empty<byte>();
        public string OrigPayloadSha256 { get; set; } = string.Empty;
        public int OrigPayloadLen { get; set; }
        public int OrigStreamOffset { get; set; }
        public byte[]? Header32 { get; set; }
        public uint? Flags { get; set; }
        public ushort? Tag { get; set; }
        public uint? CompSz { get; set; }
        public uint? UncompSz { get; set; }
        public int? ZdictGroupId { get; set; }
        public bool Modified { get; private set; }

        public StreamChunk(
            int index,
            string codec,
            byte[] payload,
            byte[] origCompressed,
            string origPayloadSha256,
            int origPayloadLen,
            int origStreamOffset,
            byte[]? header32 = null,
            uint? flags = null,
            ushort? tag = null,
            uint? compSz = null,
            uint? uncompSz = null,
            int? zdictGroupId = null)
        {
            Index = index;
            Codec = codec;
            Payload = payload;
            OrigCompressed = origCompressed;
            OrigPayloadSha256 = origPayloadSha256;
            OrigPayloadLen = origPayloadLen;
            OrigStreamOffset = origStreamOffset;
            Header32 = header32;
            Flags = flags;
            Tag = tag;
            CompSz = compSz;
            UncompSz = uncompSz;
            ZdictGroupId = zdictGroupId;
        }

        public void SetPayload(byte[] newPayload)
        {
            if (newPayload == null) throw new ArgumentNullException(nameof(newPayload));
            if (!BytesEqual(newPayload, Payload))
            {
                Payload = newPayload;
                Modified = true;
            }
            else if (!string.Equals(RevitStreamCodec.ComputeSha256Hex(newPayload), OrigPayloadSha256, StringComparison.Ordinal))
            {
                Modified = true;
            }
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a.Length != b.Length) return false;
            return a.AsSpan().SequenceEqual(b.AsSpan());
        }
    }

    /// <summary>
    /// Segment inside a decoded stream: either an immutable raw gap or a chunk reference.
    /// </summary>
    public sealed class StreamSegment
    {
        public string Kind { get; } // "gap" or "chunk"
        public byte[] RawBytes { get; }
        public int? ChunkIndex { get; }

        private StreamSegment(string kind, byte[] rawBytes, int? chunkIndex)
        {
            Kind = kind;
            RawBytes = rawBytes;
            ChunkIndex = chunkIndex;
        }

        public static StreamSegment Gap(byte[] rawBytes) => new StreamSegment("gap", rawBytes, null);
        public static StreamSegment Chunk(int chunkIndex) => new StreamSegment("chunk", Array.Empty<byte>(), chunkIndex);
    }

    /// <summary>
    /// Lossless structural representation of an OLE2 stream supporting decode, modify, and re-encode.
    /// </summary>
    public sealed class DecodedStream
    {
        public string StreamPath { get; }
        public string Mode { get; }
        public int RawSize { get; }
        public bool HadPaging { get; }
        public bool HadEcc { get; }
        public List<byte[]> PageBlocks { get; }
        public List<StreamChunk> Chunks { get; }
        public List<StreamSegment> Segments { get; }
        public List<string> Notes { get; }
        public ushort PartitionChainTag { get; }
        public byte[] PartitionEndBucketMarker { get; }

        public DecodedStream(
            string streamPath,
            string mode,
            int rawSize,
            bool hadPaging = false,
            bool hadEcc = false,
            List<byte[]>? pageBlocks = null,
            List<StreamChunk>? chunks = null,
            List<StreamSegment>? segments = null,
            List<string>? notes = null,
            ushort partitionChainTag = RevitStreamCodec.RevitChainTag,
            byte[]? partitionEndBucketMarker = null)
        {
            StreamPath = streamPath;
            Mode = mode;
            RawSize = rawSize;
            HadPaging = hadPaging;
            HadEcc = hadEcc;
            PageBlocks = pageBlocks ?? new List<byte[]>();
            Chunks = chunks ?? new List<StreamChunk>();
            Segments = segments ?? new List<StreamSegment>();
            Notes = notes ?? new List<string>();
            PartitionChainTag = partitionChainTag;
            PartitionEndBucketMarker = partitionEndBucketMarker ?? RevitStreamCodec.EndBucketMarker2024;
        }

        public byte[] GetConcatenatedPayload()
        {
            if (Chunks.Count > 0)
            {
                int total = 0;
                for (int i = 0; i < Chunks.Count; i++) total += Chunks[i].Payload.Length;
                byte[] combined = new byte[total];
                int pos = 0;
                for (int i = 0; i < Chunks.Count; i++)
                {
                    byte[] p = Chunks[i].Payload;
                    Buffer.BlockCopy(p, 0, combined, pos, p.Length);
                    pos += p.Length;
                }
                return combined;
            }

            int gapTotal = 0;
            for (int i = 0; i < Segments.Count; i++)
            {
                if (Segments[i].Kind == "gap") gapTotal += Segments[i].RawBytes.Length;
            }
            byte[] rawCombined = new byte[gapTotal];
            int gPos = 0;
            for (int i = 0; i < Segments.Count; i++)
            {
                if (Segments[i].Kind == "gap")
                {
                    byte[] rb = Segments[i].RawBytes;
                    Buffer.BlockCopy(rb, 0, rawCombined, gPos, rb.Length);
                    gPos += rb.Length;
                }
            }
            return rawCombined;
        }

        public void ReplaceChunkPayload(int chunkIndex, byte[] newPayload)
        {
            Chunks[chunkIndex].SetPayload(newPayload);
        }

        public void ReplaceRawPayload(byte[] newPayload)
        {
            if (Chunks.Count > 0)
            {
                throw new InvalidOperationException("ReplaceRawPayload() is only valid for mode='raw' streams.");
            }
            Segments.Clear();
            Segments.Add(StreamSegment.Gap(newPayload ?? throw new ArgumentNullException(nameof(newPayload))));
        }
    }

    /// <summary>
    /// Symmetric Revit OLE2 stream codec supporting CRCIO ECC, 32-byte 7c0e04..07 chunk headers,
    /// [END-BUCKET] markers, uncomp_sz delta tracking, Gzip/Zlib, and zdict cascade protection.
    /// </summary>
    public static class RevitStreamCodec
    {
        public const ushort RevitChainTag2022 = 0x0DE2;
        public const ushort RevitChainTag = 0x0E75;
        public const ushort RevitChainTag2027 = 0x0F5C;
        public const int RevitHeaderSize = 32;

        internal static readonly byte[] EndBucketMarker2022 = { 0xE9, 0x0D, 0x00, 0x00, 0x00, 0x00 };
        internal static readonly byte[] EndBucketMarker2024 = { 0x7C, 0x0E, 0x00, 0x00, 0x00, 0x00 };
        internal static readonly byte[] EndBucketMarker2027 = { 0x63, 0x0F, 0x00, 0x00, 0x00, 0x00 };

        public static bool TryProbePartitionHeaderConstants(byte[] rawBytes, out ushort partitionMagic, out ushort partitionChainTag)
        {
            partitionMagic = 0;
            partitionChainTag = 0;
            if (rawBytes == null || rawBytes.Length < RevitHeaderSize)
            {
                return false;
            }

            EccStripResult ecc = CrcioEccCodec.Strip(rawBytes);
            byte[] clean = ecc.HadEcc ? ecc.CleanBytes : DetectAndStripFallbackPages(rawBytes).Clean;
            int n = clean.Length;
            if (n < RevitHeaderSize)
            {
                return false;
            }

            int pos = 9;
            while (pos + 3 <= n)
            {
                int idx = clean.AsSpan(pos).IndexOf(new byte[] { 0x00, 0x00, 0x00 });
                if (idx == -1) break;
                int cand = pos + idx - 9;
                pos += idx + 1;
                if (cand < 0 || cand + RevitHeaderSize > n) continue;

                ushort tagV = ReadUInt16LE(clean, cand);
                ushort magic16 = ReadUInt16LE(clean, cand + 6);
                byte magicType = clean[cand + 8];
                uint compSz = ReadUInt32LE(clean, cand + 16);
                uint flags = ReadUInt32LE(clean, cand + 24);
                uint reserved = ReadUInt32LE(clean, cand + 28);

                if (reserved != 0) continue;
                int delta = magic16 - tagV;
                if (delta <= 0 || delta > 20) continue;

                if (magicType >= 4 && magicType <= 15 &&
                    (flags == 0x65 || flags == 0x66 || flags == 0x67) &&
                    compSz >= 8 &&
                    (long)cand + RevitHeaderSize + compSz - 8 <= n)
                {
                    int dataStart = cand + RevitHeaderSize;
                    int avail = (int)(compSz - 8);
                    if (avail >= 18 && TryDecompressGzipMember(clean, dataStart, avail, out _, out _))
                    {
                        partitionMagic = magic16;
                        partitionChainTag = tagV;
                        return true;
                    }
                }
            }

            return false;
        }

        public static DecodedStream DecodeStreamWithPartitionSpec(
            string streamPath,
            byte[] rawBytes,
            ushort partitionMagic,
            ushort partitionChainTag)
        {
            if (streamPath == null) throw new ArgumentNullException(nameof(streamPath));
            if (rawBytes == null) throw new ArgumentNullException(nameof(rawBytes));

            int rawSize = rawBytes.Length;
            EccStripResult ecc = CrcioEccCodec.Strip(rawBytes);
            byte[] clean;
            List<byte[]> pageBlocks;
            bool hadEcc = ecc.HadEcc;
            bool hadPaging;

            if (hadEcc)
            {
                clean = ecc.CleanBytes;
                pageBlocks = ecc.PageBlocks;
                hadPaging = pageBlocks.Count > 0;
            }
            else
            {
                (clean, pageBlocks, hadPaging) = DetectAndStripFallbackPages(rawBytes);
            }

            var spec = new PartitionStreamSpec
            {
                MagicLo = (byte)(partitionMagic & 0xFF),
                MagicHi = (byte)(partitionMagic >> 8),
                ChainTag = partitionChainTag,
                EndBucketMarker = new byte[] { (byte)(partitionMagic & 0xFF), (byte)(partitionMagic >> 8), 0x00, 0x00, 0x00, 0x00 }
            };
            var specs = new[] { spec };
            DecodedStream? part = DecodeRevitPartition(streamPath, rawSize, clean, pageBlocks, hadPaging, hadEcc, specs);
            return part ?? DecodeStream(streamPath, rawBytes);
        }

        private static readonly uint[] Crc32Table = BuildCrc32Table();

        public static string ComputeSha256Hex(byte[] data)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(data);
            return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
        }

        public static uint ComputeCrc32(byte[] data, int offset, int length)
        {
            uint crc = 0xFFFFFFFFu;
            int end = offset + length;
            for (int i = offset; i < end; i++)
            {
                crc = Crc32Table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            }
            return crc ^ 0xFFFFFFFFu;
        }

        public static DecodedStream DecodeStream(string streamPath, byte[] rawBytes)
        {
            if (streamPath == null) throw new ArgumentNullException(nameof(streamPath));
            if (rawBytes == null) throw new ArgumentNullException(nameof(rawBytes));

            int rawSize = rawBytes.Length;
            if (rawSize == 0)
            {
                return new DecodedStream(
                    streamPath,
                    "raw",
                    0,
                    segments: new List<StreamSegment> { StreamSegment.Gap(Array.Empty<byte>()) },
                    notes: new List<string> { "Empty stream (0 bytes)." });
            }

            EccStripResult ecc = CrcioEccCodec.Strip(rawBytes);
            byte[] clean;
            List<byte[]> pageBlocks;
            bool hadEcc = ecc.HadEcc;
            bool hadPaging;

            if (hadEcc)
            {
                clean = ecc.CleanBytes;
                pageBlocks = ecc.PageBlocks;
                hadPaging = pageBlocks.Count > 0;
            }
            else
            {
                (clean, pageBlocks, hadPaging) = DetectAndStripFallbackPages(rawBytes);
            }

            int cleanSize = clean.Length;

            // 1. Revit Partition streams (32-byte framed headers from RevitVersionProfileRegistry)
            var partitionSpecs = RevitVersionProfileRegistry.GetAllPartitionSpecs();
            if (streamPath.StartsWith("Partitions/", StringComparison.Ordinal) || FindNextPartitionHeader(clean, 0, partitionSpecs, out _) != -1)
            {
                DecodedStream? part = DecodeRevitPartition(streamPath, rawSize, clean, pageBlocks, hadPaging, hadEcc, partitionSpecs);
                if (part != null)
                {
                    return part;
                }
            }

            // 2. Pure or Concatenated Gzip at offset 0
            if (cleanSize >= 3 && clean[0] == 0x1F && clean[1] == 0x8B && clean[2] == 0x08)
            {
                int offset = 0;
                var chunks = new List<StreamChunk>();
                var segments = new List<StreamSegment>();

                while (offset + 3 <= cleanSize && clean[offset] == 0x1F && clean[offset + 1] == 0x8B && clean[offset + 2] == 0x08)
                {
                    if (!TryDecompressGzipMember(clean, offset, cleanSize - offset, out byte[] payload, out int consumed))
                    {
                        break;
                    }
                    int cIdx = chunks.Count;
                    byte[] origComp = Slice(clean, offset, consumed);
                    chunks.Add(new StreamChunk(
                        cIdx,
                        "gzip",
                        payload,
                        origComp,
                        ComputeSha256Hex(payload),
                        payload.Length,
                        offset));
                    segments.Add(StreamSegment.Chunk(cIdx));
                    offset += consumed;
                }

                if (chunks.Count > 0 && (offset == cleanSize || !HasLaterCompressedBlock(clean, offset)))
                {
                    string mode;
                    if (offset < cleanSize)
                    {
                        segments.Add(StreamSegment.Gap(Slice(clean, offset, cleanSize - offset)));
                        mode = "framed_gzip";
                    }
                    else
                    {
                        mode = chunks.Count == 1 ? "gzip" : "concat_gzip";
                    }
                    return new DecodedStream(
                        streamPath,
                        mode,
                        rawSize,
                        hadPaging,
                        hadEcc,
                        pageBlocks,
                        chunks,
                        segments,
                        new List<string> { $"Decoded {chunks.Count} gzip block(s) ({mode})." });
                }
            }

            // 3. Pure or Concatenated Zlib at offset 0
            if (IsValidZlibHeader(clean, 0))
            {
                int offset = 0;
                var chunks = new List<StreamChunk>();
                var segments = new List<StreamSegment>();

                while (offset < cleanSize && IsValidZlibHeader(clean, offset))
                {
                    if (!TryDecompressZlibMember(clean, offset, cleanSize - offset, out byte[] payload, out int consumed))
                    {
                        break;
                    }
                    int cIdx = chunks.Count;
                    byte[] origComp = Slice(clean, offset, consumed);
                    chunks.Add(new StreamChunk(
                        cIdx,
                        "zlib",
                        payload,
                        origComp,
                        ComputeSha256Hex(payload),
                        payload.Length,
                        offset));
                    segments.Add(StreamSegment.Chunk(cIdx));
                    offset += consumed;
                }

                if (chunks.Count > 0 && (offset == cleanSize || !HasLaterCompressedBlock(clean, offset)))
                {
                    string mode;
                    if (offset < cleanSize)
                    {
                        segments.Add(StreamSegment.Gap(Slice(clean, offset, cleanSize - offset)));
                        mode = "framed_zlib";
                    }
                    else
                    {
                        mode = chunks.Count == 1 ? "zlib" : "concat_zlib";
                    }
                    return new DecodedStream(
                        streamPath,
                        mode,
                        rawSize,
                        hadPaging,
                        hadEcc,
                        pageBlocks,
                        chunks,
                        segments,
                        new List<string> { $"Decoded {chunks.Count} zlib block(s) ({mode})." });
                }
            }

            // 4. Framed Gzip / Zlib scanning (e.g., Global/* streams with 8-byte prefix + trailer)
            {
                var chunks = new List<StreamChunk>();
                var segments = new List<StreamSegment>();
                int curr = 0;
                int prevEnd = 0;

                while (curr < cleanSize)
                {
                    bool matched = false;
                    if (curr + 3 <= cleanSize && clean[curr] == 0x1F && clean[curr + 1] == 0x8B && clean[curr + 2] == 0x08)
                    {
                        if (TryDecompressGzipMember(clean, curr, cleanSize - curr, out byte[] payload, out int consumed) &&
                            payload.Length >= 16)
                        {
                            if (curr > prevEnd)
                            {
                                segments.Add(StreamSegment.Gap(Slice(clean, prevEnd, curr - prevEnd)));
                            }
                            int cIdx = chunks.Count;
                            chunks.Add(new StreamChunk(
                                cIdx,
                                "gzip",
                                payload,
                                Slice(clean, curr, consumed),
                                ComputeSha256Hex(payload),
                                payload.Length,
                                curr));
                            segments.Add(StreamSegment.Chunk(cIdx));
                            curr += consumed;
                            prevEnd = curr;
                            matched = true;
                        }
                    }

                    if (!matched && IsValidZlibHeader(clean, curr))
                    {
                        if (TryDecompressZlibMember(clean, curr, cleanSize - curr, out byte[] payload, out int consumed) &&
                            payload.Length >= 16)
                        {
                            if (curr > prevEnd)
                            {
                                segments.Add(StreamSegment.Gap(Slice(clean, prevEnd, curr - prevEnd)));
                            }
                            int cIdx = chunks.Count;
                            chunks.Add(new StreamChunk(
                                cIdx,
                                "zlib",
                                payload,
                                Slice(clean, curr, consumed),
                                ComputeSha256Hex(payload),
                                payload.Length,
                                curr));
                            segments.Add(StreamSegment.Chunk(cIdx));
                            curr += consumed;
                            prevEnd = curr;
                            matched = true;
                        }
                    }

                    if (!matched)
                    {
                        curr++;
                    }
                }

                if (chunks.Count > 0)
                {
                    if (prevEnd < cleanSize)
                    {
                        segments.Add(StreamSegment.Gap(Slice(clean, prevEnd, cleanSize - prevEnd)));
                    }
                    bool hasGzip = false;
                    bool hasZlib = false;
                    for (int i = 0; i < chunks.Count; i++)
                    {
                        if (chunks[i].Codec == "gzip") hasGzip = true;
                        else hasZlib = true;
                    }
                    string mode = (hasGzip && hasZlib) ? "framed_mixed" : (hasGzip ? "framed_gzip" : "framed_zlib");
                    return new DecodedStream(
                        streamPath,
                        mode,
                        rawSize,
                        hadPaging,
                        hadEcc,
                        pageBlocks,
                        chunks,
                        segments,
                        new List<string> { $"Decoded {chunks.Count} framed chunk(s) ({mode})." });
                }
            }

            // 5. Raw fallback
            return new DecodedStream(
                streamPath,
                "raw",
                rawSize,
                hadPaging,
                hadEcc,
                pageBlocks,
                new List<StreamChunk>(),
                new List<StreamSegment> { StreamSegment.Gap(clean) },
                new List<string> { "Uncompressed raw stream." });
        }

        public static byte[] EncodeStream(DecodedStream decoded, bool recompressAll = false)
        {
            if (decoded == null) throw new ArgumentNullException(nameof(decoded));

            if (decoded.Mode == "raw")
            {
                using var msRaw = new MemoryStream();
                for (int i = 0; i < decoded.Segments.Count; i++)
                {
                    if (decoded.Segments[i].Kind == "gap")
                    {
                        byte[] rb = decoded.Segments[i].RawBytes;
                        msRaw.Write(rb, 0, rb.Length);
                    }
                }
                return FinalizeStreamBytes(msRaw.ToArray(), decoded);
            }

            var dirtyGroups = new HashSet<int>();
            if (!recompressAll)
            {
                for (int i = 0; i < decoded.Chunks.Count; i++)
                {
                    StreamChunk ch = decoded.Chunks[i];
                    if (ch.ZdictGroupId.HasValue && ch.Modified)
                    {
                        dirtyGroups.Add(ch.ZdictGroupId.Value);
                    }
                }
            }

            var cascadeActiveGroups = new HashSet<int>();
            using var cleanOut = new MemoryStream();
            uint? prevNewCompSz = null;
            uint? prevOrigCompSz = null;

            for (int sIdx = 0; sIdx < decoded.Segments.Count; sIdx++)
            {
                StreamSegment seg = decoded.Segments[sIdx];
                if (seg.Kind == "gap")
                {
                    byte[] gap = (byte[])seg.RawBytes.Clone();
                    if (decoded.Mode == "revit_partition" &&
                        prevNewCompSz.HasValue &&
                        gap.Length >= 12 &&
                        ReadUInt16LE(gap, 0) == decoded.PartitionChainTag &&
                        SpanEquals(gap, 6, decoded.PartitionEndBucketMarker))
                    {
                        WriteUInt32LE(gap, 2, prevNewCompSz.Value);
                        prevNewCompSz = null;
                        prevOrigCompSz = null;
                    }
                    cleanOut.Write(gap, 0, gap.Length);
                    continue;
                }

                StreamChunk chunk = decoded.Chunks[seg.ChunkIndex!.Value];
                int? gid = chunk.ZdictGroupId;
                if (gid.HasValue && dirtyGroups.Contains(gid.Value) && chunk.Modified)
                {
                    cascadeActiveGroups.Add(gid.Value);
                }

                bool mustRecompress = recompressAll ||
                                      chunk.Modified ||
                                      (gid.HasValue && cascadeActiveGroups.Contains(gid.Value) && chunk.Codec == "deflate_zdict");

                byte[] compBytes;
                if (mustRecompress)
                {
                    if (chunk.Codec == "zlib")
                    {
                        compBytes = CompressZlib(chunk.Payload);
                    }
                    else
                    {
                        byte osByte = (chunk.OrigCompressed.Length >= 10 &&
                                       chunk.OrigCompressed[0] == 0x1F &&
                                       chunk.OrigCompressed[1] == 0x8B &&
                                       chunk.OrigCompressed[2] == 0x08)
                            ? chunk.OrigCompressed[9]
                            : (byte)0x0B;
                        compBytes = CompressGzip(chunk.Payload, osByte);
                    }
                }
                else
                {
                    compBytes = chunk.OrigCompressed;
                }

                if (decoded.Mode == "revit_partition" && chunk.Header32 != null)
                {
                    byte[] hdr = (byte[])chunk.Header32.Clone();
                    uint newCompSz = (mustRecompress || !chunk.CompSz.HasValue)
                        ? checked((uint)(compBytes.Length + 8))
                        : chunk.CompSz.Value;

                    uint origUncompSz = chunk.UncompSz ?? checked((uint)chunk.Payload.Length);
                    long deltaUncomp = (long)chunk.Payload.Length - chunk.OrigPayloadLen;
                    long sumUncomp = (long)origUncompSz + deltaUncomp;
                    if (sumUncomp < 0) sumUncomp = 0;
                    uint newUncompSz = checked((uint)sumUncomp);

                    WriteUInt32LE(hdr, 0x10, newCompSz);
                    WriteUInt32LE(hdr, 0x14, newUncompSz);

                    uint origPrevField = ReadUInt32LE(hdr, 0x02);
                    bool shouldUpdatePrev = chunk.Tag == decoded.PartitionChainTag &&
                                            prevNewCompSz.HasValue &&
                                            (chunk.Flags != 0x65u ||
                                             (prevOrigCompSz.HasValue && origPrevField == prevOrigCompSz.Value));
                    if (shouldUpdatePrev)
                    {
                        WriteUInt32LE(hdr, 0x02, prevNewCompSz!.Value);
                    }

                    cleanOut.Write(hdr, 0, hdr.Length);
                    cleanOut.Write(compBytes, 0, compBytes.Length);
                    prevNewCompSz = newCompSz;
                    prevOrigCompSz = chunk.CompSz;
                }
                else
                {
                    cleanOut.Write(compBytes, 0, compBytes.Length);
                }
            }

            return FinalizeStreamBytes(cleanOut.ToArray(), decoded);
        }

        public static byte[] CompressGzip(byte[] payload, byte osByte = 0x0B)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            using var ms = new MemoryStream();
            using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                gz.Write(payload, 0, payload.Length);
            }
            byte[] compressed = ms.ToArray();
            if (compressed.Length >= 10)
            {
                compressed[9] = osByte;
            }
            return compressed;
        }

        public static byte[] CompressZlib(byte[] payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            using var ms = new MemoryStream();
            ms.WriteByte(0x78);
            ms.WriteByte(0x9C);
            using (var def = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                def.Write(payload, 0, payload.Length);
            }
            uint adler = ElementEnvelopeCodec.ComputeAdler32(payload, 0, payload.Length);
            ms.WriteByte((byte)((adler >> 24) & 0xFF));
            ms.WriteByte((byte)((adler >> 16) & 0xFF));
            ms.WriteByte((byte)((adler >> 8) & 0xFF));
            ms.WriteByte((byte)(adler & 0xFF));
            return ms.ToArray();
        }

        private static byte[] FinalizeStreamBytes(byte[] cleanBytes, DecodedStream decoded)
        {
            if (decoded.HadEcc)
            {
                return CrcioEccCodec.Compute(cleanBytes);
            }
            return ReinsertFallbackPages(cleanBytes, decoded.PageBlocks, decoded.HadPaging);
        }

        private static (byte[] Clean, List<byte[]> Blocks, bool HadPaging) DetectAndStripFallbackPages(byte[] rawData)
        {
            if (rawData.Length < CrcioEccCodec.PageDataSize + CrcioEccCodec.PageBlockSize)
            {
                return (rawData, new List<byte[]>(), false);
            }

            if (IsPureStandardStream(rawData))
            {
                return (rawData, new List<byte[]>(), false);
            }

            var blocks = new List<byte[]>();
            int pos = CrcioEccCodec.PageDataSize;
            while (pos + CrcioEccCodec.PageBlockSize <= rawData.Length)
            {
                if (!MatchesRevitPageBlock(rawData, pos))
                {
                    return (rawData, new List<byte[]>(), false);
                }
                blocks.Add(Slice(rawData, pos, CrcioEccCodec.PageBlockSize));
                pos += CrcioEccCodec.PageStride;
            }

            if (blocks.Count == 0)
            {
                return (rawData, new List<byte[]>(), false);
            }

            using var outMs = new MemoryStream(rawData.Length - blocks.Count * CrcioEccCodec.PageBlockSize);
            int cursor = 0;
            int blockOff = CrcioEccCodec.PageDataSize;
            for (int i = 0; i < blocks.Count; i++)
            {
                outMs.Write(rawData, cursor, blockOff - cursor);
                cursor = blockOff + CrcioEccCodec.PageBlockSize;
                blockOff += CrcioEccCodec.PageStride;
            }
            outMs.Write(rawData, cursor, rawData.Length - cursor);
            return (outMs.ToArray(), blocks, true);
        }

        private static byte[] ReinsertFallbackPages(byte[] cleanBytes, List<byte[]> pageBlocks, bool hadPaging)
        {
            if (!hadPaging || cleanBytes.Length <= CrcioEccCodec.PageDataSize)
            {
                return cleanBytes;
            }

            using var ms = new MemoryStream(cleanBytes.Length + pageBlocks.Count * CrcioEccCodec.PageBlockSize);
            int pos = 0;
            int idx = 0;
            int total = cleanBytes.Length;
            while (pos < total)
            {
                int end = Math.Min(pos + CrcioEccCodec.PageDataSize, total);
                ms.Write(cleanBytes, pos, end - pos);
                pos = end;
                if (pos < total)
                {
                    if (idx < pageBlocks.Count)
                    {
                        ms.Write(pageBlocks[idx], 0, pageBlocks[idx].Length);
                    }
                    else
                    {
                        byte[] zeros = new byte[CrcioEccCodec.PageBlockSize];
                        ms.Write(zeros, 0, zeros.Length);
                    }
                    idx++;
                }
            }
            return ms.ToArray();
        }

        private static bool MatchesRevitPageBlock(byte[] data, int offset)
        {
            return data[offset] == 0x00 &&
                   (data[offset + 1] & 0x0F) == 0x00 &&
                   (data[offset + CrcioEccCodec.PageBlockSize - 1] & 0xFE) == 0x00;
        }

        private static bool IsPureStandardStream(byte[] rawData)
        {
            int n = rawData.Length;
            if (n == 0) return false;

            if (n >= 3 && rawData[0] == 0x1F && rawData[1] == 0x8B && rawData[2] == 0x08)
            {
                int pos = 0;
                int count = 0;
                while (pos + 3 <= n && rawData[pos] == 0x1F && rawData[pos + 1] == 0x8B && rawData[pos + 2] == 0x08)
                {
                    if (!TryDecompressGzipMember(rawData, pos, n - pos, out _, out int consumed))
                    {
                        return false;
                    }
                    pos += consumed;
                    count++;
                }
                return count > 0 && pos == n;
            }

            if (IsValidZlibHeader(rawData, 0))
            {
                int pos = 0;
                int count = 0;
                while (pos < n && IsValidZlibHeader(rawData, pos))
                {
                    if (!TryDecompressZlibMember(rawData, pos, n - pos, out _, out int consumed))
                    {
                        return false;
                    }
                    pos += consumed;
                    count++;
                }
                return count > 0 && pos == n;
            }

            return false;
        }

        private static DecodedStream? DecodeRevitPartition(
            string streamPath,
            int rawSize,
            byte[] clean,
            List<byte[]> pageBlocks,
            bool hadPaging,
            bool hadEcc,
            IReadOnlyList<PartitionStreamSpec> specs)
        {
            int firstH = FindNextPartitionHeader(clean, 0, specs, out PartitionStreamSpec? profile);
            if (firstH == -1 || profile == null)
            {
                return null;
            }

            var singleProfileList = new[] { profile };
            var segments = new List<StreamSegment>();
            var chunks = new List<StreamChunk>();
            var notes = new List<string>();

            if (firstH > 0)
            {
                segments.Add(StreamSegment.Gap(Slice(clean, 0, firstH)));
            }

            int pos = firstH;
            int n = clean.Length;
            var decompHistory = new List<byte[]>();
            int currentGroupId = 0;

            while (pos < n)
            {
                if (!IsRevitPartitionHeader(clean, pos, singleProfileList, profile))
                {
                    segments.Add(StreamSegment.Gap(Slice(clean, pos, n - pos)));
                    break;
                }

                byte[] hdr = Slice(clean, pos, RevitHeaderSize);
                ushort tagV = ReadUInt16LE(hdr, 0);
                uint compSz = ReadUInt32LE(hdr, 16);
                uint uncompSz = ReadUInt32LE(hdr, 20);
                uint flags = ReadUInt32LE(hdr, 24);

                if (compSz == 0 && SpanEquals(hdr, 6, profile.EndBucketMarker))
                {
                    int nxt = FindNextPartitionHeader(clean, pos + 12, singleProfileList, out _);
                    if (nxt == -1)
                    {
                        segments.Add(StreamSegment.Gap(Slice(clean, pos, n - pos)));
                        break;
                    }
                    segments.Add(StreamSegment.Gap(Slice(clean, pos, nxt - pos)));
                    pos = nxt;
                    decompHistory.Clear();
                    currentGroupId++;
                    continue;
                }

                int dataStart = pos + RevitHeaderSize;
                if (flags == 0x65u)
                {
                    decompHistory.Clear();
                    currentGroupId++;
                }

                int expectedNext;
                if (compSz >= 8 && (long)dataStart + compSz - 8 <= n)
                {
                    expectedNext = dataStart + (int)(compSz - 8);
                }
                else
                {
                    int nxt = FindNextPartitionHeader(clean, dataStart, singleProfileList, out _);
                    expectedNext = nxt != -1 ? nxt : n;
                }

                int chunkAvail = expectedNext - dataStart;
                byte[]? outBytes = null;
                string codec = "gzip";
                byte[] actualComp = Array.Empty<byte>();

                // 1. Standard self-contained Gzip
                if (chunkAvail > 0 && TryDecompressGzipMember(clean, dataStart, chunkAvail, out byte[] gzOut, out int gzConsumed))
                {
                    outBytes = gzOut;
                    actualComp = Slice(clean, dataStart, gzConsumed);
                    codec = "gzip";
                }

                // 2. Fallback: raw deflate with zdict from preceding chunk(s) in current group
                if (outBytes == null && decompHistory.Count > 0 && chunkAvail > 0)
                {
                    int gzSkip = (chunkAvail >= 3 && clean[dataStart] == 0x1F && clean[dataStart + 1] == 0x8B && clean[dataStart + 2] == 0x08)
                        ? 10
                        : 0;
                    int minHistIdx = Math.Max(0, decompHistory.Count - 6);
                    for (int hIdx = decompHistory.Count - 1; hIdx >= minHistIdx; hIdx--)
                    {
                        byte[] hist = decompHistory[hIdx];
                        int dictStart = Math.Max(0, hist.Length - 32768);
                        int dictLen = hist.Length - dictStart;
                        if (TryDecompressRawDeflate(clean, dataStart + gzSkip, chunkAvail - gzSkip, hist, dictStart, dictLen, out byte[] zOut, out _))
                        {
                            outBytes = zOut;
                            actualComp = Slice(clean, dataStart, chunkAvail);
                            codec = "deflate_zdict";
                            break;
                        }
                    }
                }

                // 3. Fallback: raw deflate without zdict
                if (outBytes == null && chunkAvail >= 10 && clean[dataStart] == 0x1F && clean[dataStart + 1] == 0x8B && clean[dataStart + 2] == 0x08)
                {
                    if (TryDecompressRawDeflate(clean, dataStart + 10, chunkAvail - 10, null, 0, 0, out byte[] rawOut, out _))
                    {
                        outBytes = rawOut;
                        actualComp = Slice(clean, dataStart, chunkAvail);
                        codec = "raw_deflate";
                    }
                }

                if (outBytes == null)
                {
                    notes.Add($"Failed to decompress Revit partition chunk at 0x{dataStart:x8}.");
                    return null;
                }

                int cIdx = chunks.Count;
                chunks.Add(new StreamChunk(
                    cIdx,
                    codec,
                    outBytes,
                    actualComp,
                    ComputeSha256Hex(outBytes),
                    outBytes.Length,
                    dataStart,
                    hdr,
                    flags,
                    tagV,
                    compSz,
                    uncompSz,
                    currentGroupId));
                segments.Add(StreamSegment.Chunk(cIdx));
                decompHistory.Add(outBytes);

                int consumedEnd = dataStart + actualComp.Length;
                if (consumedEnd < expectedNext)
                {
                    segments.Add(StreamSegment.Gap(Slice(clean, consumedEnd, expectedNext - consumedEnd)));
                }
                pos = expectedNext;
            }

            if (chunks.Count == 0)
            {
                return null;
            }

            notes.Add($"Decoded Revit Partition with {chunks.Count} framed chunk(s).");
            return new DecodedStream(
                streamPath,
                "revit_partition",
                rawSize,
                hadPaging,
                hadEcc,
                pageBlocks,
                chunks,
                segments,
                notes,
                profile.ChainTag,
                profile.EndBucketMarker);
        }

        private static bool HasLaterCompressedBlock(byte[] data, int start)
        {
            int n = data.Length;
            for (int pos = start; pos < n; pos++)
            {
                if (pos + 3 <= n && data[pos] == 0x1F && data[pos + 1] == 0x8B && data[pos + 2] == 0x08)
                {
                    if (TryDecompressGzipMember(data, pos, n - pos, out byte[] o, out _) && o.Length >= 16)
                    {
                        return true;
                    }
                }
                if (IsValidZlibHeader(data, pos))
                {
                    if (TryDecompressZlibMember(data, pos, n - pos, out byte[] o, out _) && o.Length >= 16)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool IsRevitPartitionHeader(
            byte[] data,
            int offset,
            IReadOnlyList<PartitionStreamSpec> specs,
            PartitionStreamSpec? profile = null)
        {
            if (offset < 0 || offset + RevitHeaderSize > data.Length)
            {
                return false;
            }
            if (data[offset + 9] != 0x00 ||
                data[offset + 10] != 0x00 ||
                data[offset + 11] != 0x00)
            {
                return false;
            }

            bool magicMatch = false;
            if (profile != null)
            {
                magicMatch = data[offset + 6] == profile.MagicLo && data[offset + 7] == profile.MagicHi;
            }
            else
            {
                for (int i = 0; i < specs.Count; i++)
                {
                    if (data[offset + 6] == specs[i].MagicLo &&
                        data[offset + 7] == specs[i].MagicHi)
                    {
                        magicMatch = true;
                        break;
                    }
                }
            }
            if (!magicMatch)
            {
                return false;
            }

            byte magicType = data[offset + 8];
            if (magicType == 0)
            {
                return ReadUInt32LE(data, offset + 16) == 0;
            }
            if (magicType < 4 || magicType > 15)
            {
                return false;
            }

            uint compSz = ReadUInt32LE(data, offset + 16);
            uint flags = ReadUInt32LE(data, offset + 24);
            uint reserved = ReadUInt32LE(data, offset + 28);
            return reserved == 0 && compSz >= 8 && (flags == 0x65 || flags == 0x66 || flags == 0x67);
        }

        private static int FindNextPartitionHeader(
            byte[] data,
            int start,
            IReadOnlyList<PartitionStreamSpec> specs,
            out PartitionStreamSpec? matchedProfile)
        {
            matchedProfile = null;
            int pos = start;
            int limit = data.Length - 1;
            while (pos < limit)
            {
                byte b0 = data[pos];
                byte b1 = data[pos + 1];
                for (int i = 0; i < specs.Count; i++)
                {
                    PartitionStreamSpec prof = specs[i];
                    if (b0 == prof.MagicLo && b1 == prof.MagicHi)
                    {
                        int cand = pos - 6;
                        if (cand >= start && IsRevitPartitionHeader(data, cand, specs, prof))
                        {
                            matchedProfile = prof;
                            return cand;
                        }
                    }
                }
                pos++;
            }
            return -1;
        }

        private static bool IsValidZlibHeader(byte[] data, int offset)
        {
            if (offset + 2 > data.Length) return false;
            byte cmf = data[offset];
            byte flg = data[offset + 1];
            if ((cmf & 0x0F) != 8) return false;
            return ((cmf * 256 + flg) % 31) == 0;
        }

        private static bool TryParseGzipHeader(byte[] data, int offset, int maxLen, out int deflateStart)
        {
            deflateStart = 0;
            if (maxLen < 18) return false;
            if (data[offset] != 0x1F || data[offset + 1] != 0x8B || data[offset + 2] != 0x08) return false;

            byte flg = data[offset + 3];
            int pos = offset + 10;
            int end = offset + maxLen;

            if ((flg & 0x04) != 0) // FEXTRA
            {
                if (pos + 2 > end) return false;
                int xlen = ReadUInt16LE(data, pos);
                pos += 2 + xlen;
                if (pos > end) return false;
            }
            if ((flg & 0x08) != 0) // FNAME
            {
                while (pos < end && data[pos] != 0) pos++;
                if (pos >= end) return false;
                pos++;
            }
            if ((flg & 0x10) != 0) // FCOMMENT
            {
                while (pos < end && data[pos] != 0) pos++;
                if (pos >= end) return false;
                pos++;
            }
            if ((flg & 0x02) != 0) // FHCRC
            {
                pos += 2;
                if (pos > end) return false;
            }

            if (pos + 8 > end) return false;
            deflateStart = pos;
            return true;
        }

        private static bool TryDecompressGzipMember(
            byte[] data,
            int offset,
            int maxLen,
            out byte[] payload,
            out int consumed)
        {
            payload = Array.Empty<byte>();
            consumed = 0;

            if (!TryParseGzipHeader(data, offset, maxLen, out int deflateStart))
            {
                return false;
            }

            int end = offset + maxLen;

            // Fast path: native DeflateStream over the exact slice [deflateStart .. end - 8]
            // verified strictly via CRC32 and ISIZE trailer.
            int fastDeflateLen = (end - 8) - deflateStart;
            if (fastDeflateLen > 0)
            {
                try
                {
                    using var inMs = new MemoryStream(data, deflateStart, fastDeflateLen, writable: false);
                    using var def = new DeflateStream(inMs, CompressionMode.Decompress);
                    using var outMs = new MemoryStream();
                    def.CopyTo(outMs);
                    byte[] cand = outMs.ToArray();
                    if (cand.Length > 0)
                    {
                        uint expCrc = ReadUInt32LE(data, end - 8);
                        uint expIsize = ReadUInt32LE(data, end - 4);
                        if (((uint)cand.Length) == expIsize && ComputeCrc32(cand, 0, cand.Length) == expCrc)
                        {
                            // Double-check no extra concatenated gzip member shares the end boundary
                            // by confirming there is no second gzip magic inside? Not possible to match CRC+ISIZE accidentally,
                            // except in concat_gzip where two members exist; in concat_gzip, DeflateStream stops at BFINAL=1
                            // and CopyTo ignores trailing concatenated gzip bytes, which WOULD make ISIZE only match if single!
                            // Wait: in concat_gzip, expIsize is ONLY the last member's size, whereas cand is ONLY the 1st member!
                            // So if concat_gzip has 2 members of different sizes, expIsize fails; what if BOTH members have IDENTICAL payload?!
                            // To be 100% immune even to two identical concatenated members, check for exact EOB when another 1F 8B 08 exists!
                            bool hasAnotherGzipMagic = HasMagicAfter(data, deflateStart, end - 8, 0x1F, 0x8B, 0x08);
                            if (!hasAnotherGzipMagic)
                            {
                                payload = cand;
                                consumed = maxLen;
                                return true;
                            }
                        }
                    }
                }
                catch
                {
                    // Fall through to exact bit-level RFC 1951 inflate
                }
            }

            // Exact RFC 1951 bit-level inflate (gives exact bytesConsumed even with trailers or concat_gzip)
            if (!Rfc1951Inflate.TryDecompress(data, deflateStart, end, null, 0, 0, out byte[] exactOut, out int deflateEnd))
            {
                return false;
            }
            if (exactOut.Length == 0 || deflateEnd + 8 > end)
            {
                return false;
            }
            uint crc = ReadUInt32LE(data, deflateEnd);
            uint isize = ReadUInt32LE(data, deflateEnd + 4);
            if (((uint)exactOut.Length) != isize || ComputeCrc32(exactOut, 0, exactOut.Length) != crc)
            {
                return false;
            }

            payload = exactOut;
            consumed = (deflateEnd + 8) - offset;
            return true;
        }

        private static bool TryDecompressZlibMember(
            byte[] data,
            int offset,
            int maxLen,
            out byte[] payload,
            out int consumed)
        {
            payload = Array.Empty<byte>();
            consumed = 0;

            if (maxLen < 6 || !IsValidZlibHeader(data, offset))
            {
                return false;
            }

            byte flg = data[offset + 1];
            int deflateStart = offset + 2 + ((flg & 0x20) != 0 ? 4 : 0);
            int end = offset + maxLen;
            if (deflateStart + 4 > end)
            {
                return false;
            }

            int fastDeflateLen = (end - 4) - deflateStart;
            if (fastDeflateLen > 0)
            {
                try
                {
                    using var inMs = new MemoryStream(data, deflateStart, fastDeflateLen, writable: false);
                    using var def = new DeflateStream(inMs, CompressionMode.Decompress);
                    using var outMs = new MemoryStream();
                    def.CopyTo(outMs);
                    byte[] cand = outMs.ToArray();
                    if (cand.Length > 0)
                    {
                        uint expAdler = ReadUInt32BE(data, end - 4);
                        if (ElementEnvelopeCodec.ComputeAdler32(cand, 0, cand.Length) == expAdler &&
                            !HasZlibHeaderAfter(data, deflateStart, end - 4))
                        {
                            payload = cand;
                            consumed = maxLen;
                            return true;
                        }
                    }
                }
                catch
                {
                    // Fall through to exact RFC 1951 inflate
                }
            }

            if (!Rfc1951Inflate.TryDecompress(data, deflateStart, end, null, 0, 0, out byte[] exactOut, out int deflateEnd))
            {
                return false;
            }
            if (exactOut.Length == 0 || deflateEnd + 4 > end)
            {
                return false;
            }
            uint adler = ReadUInt32BE(data, deflateEnd);
            if (ElementEnvelopeCodec.ComputeAdler32(exactOut, 0, exactOut.Length) != adler)
            {
                return false;
            }

            payload = exactOut;
            consumed = (deflateEnd + 4) - offset;
            return true;
        }

        private static bool TryDecompressRawDeflate(
            byte[] data,
            int offset,
            int maxLen,
            byte[]? dict,
            int dictOffset,
            int dictLen,
            out byte[] payload,
            out int consumed)
        {
            payload = Array.Empty<byte>();
            consumed = 0;
            if (maxLen <= 0) return false;
            if (!Rfc1951Inflate.TryDecompress(data, offset, offset + maxLen, dict, dictOffset, dictLen, out byte[] outBytes, out int endPos))
            {
                return false;
            }
            if (outBytes.Length == 0) return false;
            payload = outBytes;
            consumed = endPos - offset;
            return true;
        }

        private static bool HasMagicAfter(byte[] data, int start, int end, byte b0, byte b1, byte b2)
        {
            for (int i = start; i + 3 <= end; i++)
            {
                if (data[i] == b0 && data[i + 1] == b1 && data[i + 2] == b2)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasZlibHeaderAfter(byte[] data, int start, int end)
        {
            for (int i = start; i + 2 <= end; i++)
            {
                if (data[i] == 0x78 && IsValidZlibHeader(data, i))
                {
                    return true;
                }
            }
            return false;
        }

        private static byte[] Slice(byte[] src, int offset, int length)
        {
            byte[] dst = new byte[length];
            Buffer.BlockCopy(src, offset, dst, 0, length);
            return dst;
        }

        private static bool SpanEquals(byte[] data, int offset, byte[] expected)
        {
            if (offset + expected.Length > data.Length) return false;
            for (int i = 0; i < expected.Length; i++)
            {
                if (data[offset + i] != expected[i]) return false;
            }
            return true;
        }

        private static ushort ReadUInt16LE(byte[] buf, int offset) =>
            (ushort)(buf[offset] | (buf[offset + 1] << 8));

        private static uint ReadUInt32LE(byte[] buf, int offset) =>
            (uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24));

        private static uint ReadUInt32BE(byte[] buf, int offset) =>
            (uint)((buf[offset] << 24) | (buf[offset + 1] << 16) | (buf[offset + 2] << 8) | buf[offset + 3]);

        private static void WriteUInt32LE(byte[] buf, int offset, uint val)
        {
            buf[offset] = (byte)(val & 0xFF);
            buf[offset + 1] = (byte)((val >> 8) & 0xFF);
            buf[offset + 2] = (byte)((val >> 16) & 0xFF);
            buf[offset + 3] = (byte)((val >> 24) & 0xFF);
        }

        private static uint[] BuildCrc32Table()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int j = 0; j < 8; j++)
                {
                    c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                }
                table[i] = c;
            }
            return table;
        }

        /// <summary>
        /// Exact RFC 1951 Inflate decoder supporting exact consumed-byte boundary detection
        /// and predefined 32 KB zdict sliding-window history on both net48 and net8.0.
        /// </summary>
        private static class Rfc1951Inflate
        {
            private static readonly int[] LenBase =
            {
                3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31,
                35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258
            };
            private static readonly int[] LenExtra =
            {
                0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2,
                3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0
            };
            private static readonly int[] DistBase =
            {
                1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193,
                257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577
            };
            private static readonly int[] DistExtra =
            {
                0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6,
                7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13
            };
            private static readonly int[] CodeLenOrder =
            {
                16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15
            };

            private static readonly HuffmanTable FixedLitTable = BuildFixedLitTable();
            private static readonly HuffmanTable FixedDistTable = BuildFixedDistTable();

            public static bool TryDecompress(
                byte[] input,
                int startOffset,
                int endOffset,
                byte[]? zdict,
                int dictOffset,
                int dictLength,
                out byte[] output,
                out int consumedEndOffset)
            {
                output = Array.Empty<byte>();
                consumedEndOffset = startOffset;
                if (startOffset < 0 || endOffset > input.Length || startOffset >= endOffset)
                {
                    return false;
                }

                var reader = new BitReader(input, startOffset, endOffset);
                var outBuf = new OutputBuffer(zdict, dictOffset, dictLength);

                bool bfinal;
                do
                {
                    if (!reader.TryReadBits(1, out int finalBit) || !reader.TryReadBits(2, out int btype))
                    {
                        return false;
                    }
                    bfinal = finalBit == 1;

                    if (btype == 0)
                    {
                        reader.AlignToByte();
                        if (!reader.TryReadUInt16Aligned(out int len) || !reader.TryReadUInt16Aligned(out int nlen))
                        {
                            return false;
                        }
                        if ((len ^ 0xFFFF) != nlen)
                        {
                            return false;
                        }
                        if (!reader.TryCopyAlignedBytes(len, outBuf))
                        {
                            return false;
                        }
                    }
                    else if (btype == 1 || btype == 2)
                    {
                        HuffmanTable litTable;
                        HuffmanTable distTable;
                        if (btype == 1)
                        {
                            litTable = FixedLitTable;
                            distTable = FixedDistTable;
                        }
                        else
                        {
                            if (!TryReadDynamicTables(ref reader, out litTable, out distTable))
                            {
                                return false;
                            }
                        }

                        while (true)
                        {
                            if (!litTable.TryDecode(ref reader, out int sym))
                            {
                                return false;
                            }
                            if (sym < 256)
                            {
                                outBuf.AppendByte((byte)sym);
                            }
                            else if (sym == 256)
                            {
                                break;
                            }
                            else
                            {
                                int lenIdx = sym - 257;
                                if (lenIdx < 0 || lenIdx >= LenBase.Length) return false;
                                int length = LenBase[lenIdx];
                                int le = LenExtra[lenIdx];
                                if (le > 0)
                                {
                                    if (!reader.TryReadBits(le, out int extra)) return false;
                                    length += extra;
                                }

                                if (!distTable.TryDecode(ref reader, out int dSym)) return false;
                                if (dSym < 0 || dSym >= DistBase.Length) return false;
                                int dist = DistBase[dSym];
                                int de = DistExtra[dSym];
                                if (de > 0)
                                {
                                    if (!reader.TryReadBits(de, out int dextra)) return false;
                                    dist += dextra;
                                }

                                if (!outBuf.CopyMatch(dist, length))
                                {
                                    return false;
                                }
                            }
                        }
                    }
                    else
                    {
                        return false;
                    }
                }
                while (!bfinal);

                reader.AlignToByte();
                consumedEndOffset = reader.BytePosition;
                output = outBuf.ToArray();
                return true;
            }

            private static bool TryReadDynamicTables(ref BitReader reader, out HuffmanTable litTable, out HuffmanTable distTable)
            {
                litTable = null!;
                distTable = null!;

                if (!reader.TryReadBits(5, out int hlitBits) ||
                    !reader.TryReadBits(5, out int hdistBits) ||
                    !reader.TryReadBits(4, out int hclenBits))
                {
                    return false;
                }

                int hlit = hlitBits + 257;
                int hdist = hdistBits + 1;
                int hclen = hclenBits + 4;
                if (hlit > 286 || hdist > 30) return false;

                int[] clLengths = new int[19];
                for (int i = 0; i < hclen; i++)
                {
                    if (!reader.TryReadBits(3, out int l)) return false;
                    clLengths[CodeLenOrder[i]] = l;
                }

                if (!HuffmanTable.TryBuild(clLengths, 19, out HuffmanTable clTable))
                {
                    return false;
                }

                int total = hlit + hdist;
                int[] lengths = new int[total];
                int idx = 0;
                while (idx < total)
                {
                    if (!clTable.TryDecode(ref reader, out int sym)) return false;
                    if (sym < 16)
                    {
                        lengths[idx++] = sym;
                    }
                    else
                    {
                        int repeat = 0;
                        int val = 0;
                        if (sym == 16)
                        {
                            if (idx == 0 || !reader.TryReadBits(2, out int extra)) return false;
                            val = lengths[idx - 1];
                            repeat = 3 + extra;
                        }
                        else if (sym == 17)
                        {
                            if (!reader.TryReadBits(3, out int extra)) return false;
                            val = 0;
                            repeat = 3 + extra;
                        }
                        else if (sym == 18)
                        {
                            if (!reader.TryReadBits(7, out int extra)) return false;
                            val = 0;
                            repeat = 11 + extra;
                        }
                        else
                        {
                            return false;
                        }

                        if (idx + repeat > total) return false;
                        for (int r = 0; r < repeat; r++)
                        {
                            lengths[idx++] = val;
                        }
                    }
                }

                if (lengths[256] == 0) return false;
                int[] litLens = new int[hlit];
                Array.Copy(lengths, 0, litLens, 0, hlit);
                int[] distLens = new int[hdist];
                Array.Copy(lengths, hlit, distLens, 0, hdist);

                if (!HuffmanTable.TryBuild(litLens, hlit, out litTable)) return false;
                // Distance table may be all-zero if no back-references exist in block
                if (!HuffmanTable.TryBuild(distLens, hdist, out distTable, allowEmpty: true)) return false;
                return true;
            }

            private static HuffmanTable BuildFixedLitTable()
            {
                int[] lens = new int[288];
                for (int i = 0; i <= 143; i++) lens[i] = 8;
                for (int i = 144; i <= 255; i++) lens[i] = 9;
                for (int i = 256; i <= 279; i++) lens[i] = 7;
                for (int i = 280; i <= 287; i++) lens[i] = 8;
                HuffmanTable.TryBuild(lens, 288, out var tbl);
                return tbl;
            }

            private static HuffmanTable BuildFixedDistTable()
            {
                int[] lens = new int[32];
                for (int i = 0; i < 32; i++) lens[i] = 5;
                HuffmanTable.TryBuild(lens, 32, out var tbl);
                return tbl;
            }

            private struct BitReader
            {
                private readonly byte[] _buf;
                private int _pos;
                private readonly int _end;
                private uint _bitBuf;
                private int _bitCount;

                public BitReader(byte[] buf, int start, int end)
                {
                    _buf = buf;
                    _pos = start;
                    _end = end;
                    _bitBuf = 0;
                    _bitCount = 0;
                }

                public int BytePosition => _pos - (_bitCount >> 3);

                public void EnsureBits(int n)
                {
                    while (_bitCount < n && _pos < _end)
                    {
                        _bitBuf |= (uint)_buf[_pos++] << _bitCount;
                        _bitCount += 8;
                    }
                }

                public bool TryReadBits(int n, out int value)
                {
                    EnsureBits(n);
                    if (_bitCount < n)
                    {
                        value = 0;
                        return false;
                    }
                    value = (int)(_bitBuf & ((1u << n) - 1u));
                    _bitBuf >>= n;
                    _bitCount -= n;
                    return true;
                }

                public int PeekBits(int n)
                {
                    EnsureBits(n);
                    return (int)(_bitBuf & ((1u << n) - 1u));
                }

                public int AvailableBits => _bitCount;

                public void DropBits(int n)
                {
                    _bitBuf >>= n;
                    _bitCount -= n;
                }

                public void AlignToByte()
                {
                    int discard = _bitCount & 7;
                    if (discard > 0)
                    {
                        _bitBuf >>= discard;
                        _bitCount -= discard;
                    }
                }

                public bool TryReadUInt16Aligned(out int value)
                {
                    AlignToByte();
                    int bytePos = BytePosition;
                    if (bytePos + 2 > _end)
                    {
                        value = 0;
                        return false;
                    }
                    value = _buf[bytePos] | (_buf[bytePos + 1] << 8);
                    _pos = bytePos + 2;
                    _bitBuf = 0;
                    _bitCount = 0;
                    return true;
                }

                public bool TryCopyAlignedBytes(int count, OutputBuffer dst)
                {
                    AlignToByte();
                    int bytePos = BytePosition;
                    if (bytePos + count > _end)
                    {
                        return false;
                    }
                    dst.AppendBytes(_buf, bytePos, count);
                    _pos = bytePos + count;
                    _bitBuf = 0;
                    _bitCount = 0;
                    return true;
                }
            }

            private sealed class OutputBuffer
            {
                private readonly byte[] _dict;
                private readonly int _dictLen;
                private byte[] _data;
                private int _len;

                public OutputBuffer(byte[]? zdict, int dictOffset, int dictLength)
                {
                    if (zdict != null && dictLength > 0)
                    {
                        _dictLen = Math.Min(32768, dictLength);
                        _dict = new byte[_dictLen];
                        Buffer.BlockCopy(zdict, dictOffset + dictLength - _dictLen, _dict, 0, _dictLen);
                    }
                    else
                    {
                        _dict = Array.Empty<byte>();
                        _dictLen = 0;
                    }
                    _data = new byte[4096];
                    _len = 0;
                }

                public void AppendByte(byte b)
                {
                    EnsureCapacity(_len + 1);
                    _data[_len++] = b;
                }

                public void AppendBytes(byte[] src, int offset, int count)
                {
                    EnsureCapacity(_len + count);
                    Buffer.BlockCopy(src, offset, _data, _len, count);
                    _len += count;
                }

                public bool CopyMatch(int dist, int length)
                {
                    if (dist <= 0 || dist > _len + _dictLen)
                    {
                        return false;
                    }
                    EnsureCapacity(_len + length);
                    for (int i = 0; i < length; i++)
                    {
                        int srcPos = _len - dist;
                        if (srcPos >= 0)
                        {
                            _data[_len] = _data[srcPos];
                        }
                        else
                        {
                            _data[_len] = _dict[_dictLen + srcPos];
                        }
                        _len++;
                    }
                    return true;
                }

                public byte[] ToArray()
                {
                    byte[] result = new byte[_len];
                    Buffer.BlockCopy(_data, 0, result, 0, _len);
                    return result;
                }

                private void EnsureCapacity(int needed)
                {
                    if (needed <= _data.Length) return;
                    int nextCap = _data.Length;
                    while (nextCap < needed) nextCap *= 2;
                    Array.Resize(ref _data, nextCap);
                }
            }

            private sealed class HuffmanTable
            {
                private const int MaxBits = 15;
                private const int FastBits = 9;
                private const int FastSize = 1 << FastBits;

                private readonly int[] _fastTable;
                private readonly int[] _counts;
                private readonly int[] _symbols;
                private readonly bool _isEmpty;

                private HuffmanTable(int[] fastTable, int[] counts, int[] symbols, bool isEmpty)
                {
                    _fastTable = fastTable;
                    _counts = counts;
                    _symbols = symbols;
                    _isEmpty = isEmpty;
                }

                public static bool TryBuild(int[] lengths, int numSymbols, out HuffmanTable table, bool allowEmpty = false)
                {
                    int[] counts = new int[MaxBits + 1];
                    int maxLen = 0;
                    for (int i = 0; i < numSymbols; i++)
                    {
                        int l = lengths[i];
                        if (l < 0 || l > MaxBits)
                        {
                            table = null!;
                            return false;
                        }
                        if (l > 0)
                        {
                            counts[l]++;
                            if (l > maxLen) maxLen = l;
                        }
                    }

                    if (maxLen == 0)
                    {
                        table = new HuffmanTable(Array.Empty<int>(), counts, Array.Empty<int>(), isEmpty: true);
                        return allowEmpty;
                    }

                    int left = 1;
                    for (int len = 1; len <= MaxBits; len++)
                    {
                        left <<= 1;
                        left -= counts[len];
                        if (left < 0)
                        {
                            table = null!;
                            return false;
                        }
                    }

                    int[] offsets = new int[MaxBits + 1];
                    int sum = 0;
                    for (int len = 1; len <= MaxBits; len++)
                    {
                        offsets[len] = sum;
                        sum += counts[len];
                    }

                    int[] symbols = new int[sum];
                    for (int sym = 0; sym < numSymbols; sym++)
                    {
                        int l = lengths[sym];
                        if (l != 0)
                        {
                            symbols[offsets[l]++] = sym;
                        }
                    }

                    // Build fast 9-bit lookup table (bit-reversed canonical codes)
                    int[] fastTable = new int[FastSize];
                    for (int i = 0; i < FastSize; i++) fastTable[i] = -1;

                    int code = 0;
                    int symIdx = 0;
                    for (int len = 1; len <= FastBits; len++)
                    {
                        int cnt = counts[len];
                        for (int k = 0; k < cnt; k++)
                        {
                            int rev = ReverseBits(code, len);
                            int entry = (len << 16) | symbols[symIdx++];
                            int step = 1 << len;
                            for (int slot = rev; slot < FastSize; slot += step)
                            {
                                fastTable[slot] = entry;
                            }
                            code++;
                        }
                        code <<= 1;
                    }

                    table = new HuffmanTable(fastTable, counts, symbols, isEmpty: false);
                    return true;
                }

                public bool TryDecode(ref BitReader reader, out int symbol)
                {
                    if (_isEmpty)
                    {
                        symbol = 0;
                        return false;
                    }

                    int peek = reader.PeekBits(FastBits);
                    int fast = _fastTable[peek];
                    if (fast >= 0)
                    {
                        int len = fast >> 16;
                        if (reader.AvailableBits >= len)
                        {
                            reader.DropBits(len);
                            symbol = fast & 0xFFFF;
                            return true;
                        }
                    }

                    int code = 0;
                    int first = 0;
                    int index = 0;
                    for (int len = 1; len <= MaxBits; len++)
                    {
                        if (!reader.TryReadBits(1, out int bit))
                        {
                            symbol = 0;
                            return false;
                        }
                        code |= bit;
                        int count = _counts[len];
                        if (code - count < first)
                        {
                            symbol = _symbols[index + (code - first)];
                            return true;
                        }
                        index += count;
                        first += count;
                        first <<= 1;
                        code <<= 1;
                    }

                    symbol = 0;
                    return false;
                }

                private static int ReverseBits(int val, int bits)
                {
                    int res = 0;
                    for (int i = 0; i < bits; i++)
                    {
                        res = (res << 1) | (val & 1);
                        val >>= 1;
                    }
                    return res;
                }
            }
        }
    }
}
