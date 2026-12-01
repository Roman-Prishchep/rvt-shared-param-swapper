using System;
using System.Collections.Generic;

namespace RvtParamSwapper.Core.Binary
{
    /// <summary>
    /// Parameters of one CRCIO cyclic Hamming ECC tier from Revit Utility.dll.
    /// </summary>
    public readonly struct CrcIoTier
    {
        public int R { get; }
        public int Poly { get; }
        public int BlockSize { get; }
        public int SmallPad { get; }
        public int Step { get; }
        public int ReadGtBytes { get; }
        public int WriteGtBytes { get; }

        public CrcIoTier(int r, int poly, int blockSize, int smallPad, int step, int readGtBytes, int writeGtBytes)
        {
            R = r;
            Poly = poly;
            BlockSize = blockSize;
            SmallPad = smallPad;
            Step = step;
            ReadGtBytes = readGtBytes;
            WriteGtBytes = writeGtBytes;
        }
    }

    /// <summary>
    /// Result of stripping and verifying CRCIO ECC from a raw OLE2 stream.
    /// </summary>
    public sealed class EccStripResult
    {
        public byte[] CleanBytes { get; }
        public List<byte[]> PageBlocks { get; }
        public bool HadEcc { get; }

        public EccStripResult(byte[] cleanBytes, List<byte[]> pageBlocks, bool hadEcc)
        {
            CleanBytes = cleanBytes;
            PageBlocks = pageBlocks;
            HadEcc = hadEcc;
        }
    }

    /// <summary>
    /// Fast bit-sliced implementation of Autodesk Revit's 8-tier CRCIO cyclic Hamming ECC codec
    /// (Utility.dll CRCFile / CRCIO, 64,896 + 353 = 65,249 byte pages and variable tail blocks).
    /// </summary>
    public static class CrcioEccCodec
    {
        public const int PageDataSize = 64896;       // 0x00FD80
        public const int PageBlockSize = 353;        // 0x0161
        public const int PageStride = PageDataSize + PageBlockSize; // 65249 = 0x0FEE1
        public const int EccMinInterleave = 65;      // 0x41
        public const int EccMinBlockBytes = 25;      // ceil(65 * 3 / 8)

        private const int MaxParityBits = 11;
        private const int MaxWords = 4;              // 4 * 64 = 256 >= max n_cw (255)

        // Exact 8-tier configuration extracted from Utility.dll (0x00F420B8..0x00F422E0)
        private static readonly CrcIoTier[] Tiers =
        {
            new CrcIoTier(11, 0x500, 2047, 9, 2, 5174, 5081),
            new CrcIoTier(9,  0x110,  511, 7, 2, 1350, 1274),
            new CrcIoTier(7,  0x60,   127, 5, 2,  607,  548),
            new CrcIoTier(6,  0x30,    63, 4, 2,  307,  256),
            new CrcIoTier(5,  0x14,    31, 4, 2,  145,  105),
            new CrcIoTier(4,  0x0C,    15, 4, 2,   71,   40),
            new CrcIoTier(3,  0x05,     7, 4, 2,   25,    7),
            new CrcIoTier(2,  0x03,     3, 4, 4,   -1,   -1),
        };

        public static CrcIoTier LookupTier(int sizeBytes, bool isTotal)
        {
            for (int i = 0; i < Tiers.Length; i++)
            {
                int threshold = isTotal ? Tiers[i].ReadGtBytes : Tiers[i].WriteGtBytes;
                if (sizeBytes > threshold)
                {
                    return Tiers[i];
                }
            }
            return Tiers[Tiers.Length - 1];
        }

        public static (int CwBits, int NCw) ComputeSizes(CrcIoTier tier, int sizeBytes, bool isTotal)
        {
            int bits = sizeBytes * 8;
            const int minCw = EccMinInterleave;

            if (isTotal)
            {
                int q = bits / tier.BlockSize;
                if (q > minCw)
                {
                    q -= (q - minCw) % tier.Step;
                }
                if (q < minCw)
                {
                    return (bits / minCw, minCw);
                }
                return (tier.BlockSize, q);
            }

            int dataPerCw = tier.BlockSize - tier.R;
            if (bits + tier.SmallPad <= dataPerCw * minCw)
            {
                int cwData = (bits + tier.SmallPad + (minCw - 1)) / minCw;
                return (cwData + tier.R, minCw);
            }

            int qWrite = (bits + tier.SmallPad - 1 + dataPerCw) / dataPerCw;
            if (qWrite > minCw)
            {
                int rem = (qWrite - minCw) % tier.Step;
                if (rem != 0)
                {
                    qWrite += tier.Step - rem;
                }
            }
            return (tier.BlockSize, qWrite);
        }

        /// <summary>
        /// Compute only the appended padding/tag/ECC bytes for a single data block (1..64,896 bytes).
        /// For a full 64,896-byte page, returns the exact 353-byte ECC block.
        /// </summary>
        public static byte[] ComputeBlock(byte[] dataBytes)
        {
            if (dataBytes == null) throw new ArgumentNullException(nameof(dataBytes));
            return ComputeBlock(dataBytes, 0, dataBytes.Length);
        }

        /// <summary>
        /// Compute only the appended padding/tag/ECC bytes for a slice of <paramref name="dataBytes"/>.
        /// </summary>
        public static byte[] ComputeBlock(byte[] dataBytes, int offset, int length)
        {
            if (dataBytes == null) throw new ArgumentNullException(nameof(dataBytes));
            if (offset < 0 || length < 0 || offset + length > dataBytes.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(length));
            }
            if (length == 0)
            {
                return Array.Empty<byte>();
            }
            if (length > PageDataSize)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(length),
                    $"CRCIO block data length {length} exceeds max page size {PageDataSize}.");
            }

            CrcIoTier tier = LookupTier(length, isTotal: false);
            var (cwBits, nCw) = ComputeSizes(tier, length, isTotal: false);
            int totalBits = cwBits * nCw;
            int totalBytes = (totalBits + 7) >> 3;
            int preBits = (cwBits - tier.R) * nCw;

            int padBitsTotal = preBits - length * 8;
            int padExtraBytes = (padBitsTotal - tier.SmallPad) >> 3;
            int tagBitPos = preBits - tier.SmallPad;

            byte[] buf = new byte[totalBytes];
            Buffer.BlockCopy(dataBytes, offset, buf, 0, length);

            if (padExtraBytes != 0)
            {
                int tb = tagBitPos >> 3;
                int tval = padExtraBytes << (tagBitPos & 7);
                while (tval != 0)
                {
                    buf[tb] |= (byte)(tval & 0xFF);
                    tval >>= 8;
                    tb++;
                }
            }

            Span<ulong> parities = stackalloc ulong[MaxParityBits * MaxWords];
            ComputeInterleavedParities(buf, 0, totalBytes, preBits, tier.R, tier.Poly, nCw, parities);

            int words = (nCw + 63) >> 6;
            for (int p = 0; p < tier.R; p++)
            {
                int pbit = preBits + nCw * p;
                int baseIdx = p * MaxWords;
                for (int w = 0; w < words; w++)
                {
                    ulong val = parities[baseIdx + w];
                    if (val == 0)
                    {
                        continue;
                    }
                    int bitStart = pbit + (w << 6);
                    int bitsInWord = Math.Min(64, nCw - (w << 6));
                    OrBits64(buf, bitStart, val, bitsInWord);
                }
            }

            int eccLen = totalBytes - length;
            byte[] eccOnly = new byte[eccLen];
            Buffer.BlockCopy(buf, length, eccOnly, 0, eccLen);
            return eccOnly;
        }

        /// <summary>
        /// Encode a clean byte stream into Revit CRCIO 64,896+353 pages and final ECC tail.
        /// </summary>
        public static byte[] Compute(byte[] cleanData)
        {
            if (cleanData == null) throw new ArgumentNullException(nameof(cleanData));
            if (cleanData.Length == 0)
            {
                return Array.Empty<byte>();
            }

            int total = cleanData.Length;
            int fullPages = total / PageDataSize;
            int rem = total % PageDataSize;

            int estimatedSize = fullPages * PageStride;
            byte[]? tailEcc = null;
            if (rem > 0)
            {
                tailEcc = ComputeBlock(cleanData, fullPages * PageDataSize, rem);
                estimatedSize += rem + tailEcc.Length;
            }

            byte[] output = new byte[estimatedSize];
            int inPos = 0;
            int outPos = 0;
            for (int p = 0; p < fullPages; p++)
            {
                Buffer.BlockCopy(cleanData, inPos, output, outPos, PageDataSize);
                byte[] pageEcc = ComputeBlock(cleanData, inPos, PageDataSize);
                Buffer.BlockCopy(pageEcc, 0, output, outPos + PageDataSize, pageEcc.Length);
                inPos += PageDataSize;
                outPos += PageStride;
            }

            if (rem > 0 && tailEcc != null)
            {
                Buffer.BlockCopy(cleanData, inPos, output, outPos, rem);
                Buffer.BlockCopy(tailEcc, 0, output, outPos + rem, tailEcc.Length);
            }

            return output;
        }

        /// <summary>
        /// Verify a single CRCIO-encoded block slice and strip padding/tag/ECC bytes.
        /// </summary>
        public static bool TryVerifyAndStripBlock(byte[] blockBytes, int offset, int totalBytes, out byte[] dataBytes)
        {
            if (blockBytes == null) throw new ArgumentNullException(nameof(blockBytes));
            if (offset < 0 || totalBytes < 0 || offset + totalBytes > blockBytes.Length)
            {
                dataBytes = Array.Empty<byte>();
                return false;
            }

            if (totalBytes < EccMinBlockBytes || totalBytes > PageStride)
            {
                dataBytes = Array.Empty<byte>();
                return false;
            }

            CrcIoTier tier = LookupTier(totalBytes, isTotal: true);
            var (cwBits, nCw) = ComputeSizes(tier, totalBytes, isTotal: true);
            if (cwBits < tier.R)
            {
                dataBytes = Array.Empty<byte>();
                return false;
            }

            int preBits = (cwBits - tier.R) * nCw;
            if (preBits < tier.SmallPad)
            {
                dataBytes = Array.Empty<byte>();
                return false;
            }

            int usedBits = preBits + tier.R * nCw;
            int tailByteIdx = usedBits >> 3;
            if (tailByteIdx < totalBytes)
            {
                if ((blockBytes[offset + tailByteIdx] >> (usedBits & 7)) != 0)
                {
                    dataBytes = Array.Empty<byte>();
                    return false;
                }
                for (int i = tailByteIdx + 1; i < totalBytes; i++)
                {
                    if (blockBytes[offset + i] != 0)
                    {
                        dataBytes = Array.Empty<byte>();
                        return false;
                    }
                }
            }
            else if (((usedBits + 7) >> 3) > totalBytes)
            {
                dataBytes = Array.Empty<byte>();
                return false;
            }

            Span<ulong> parities = stackalloc ulong[MaxParityBits * MaxWords];
            ComputeInterleavedParities(blockBytes, offset, totalBytes, preBits, tier.R, tier.Poly, nCw, parities);

            int words = (nCw + 63) >> 6;
            int lastWordBits = nCw - ((words - 1) << 6);
            ulong lastMask = lastWordBits == 64 ? ulong.MaxValue : ((1UL << lastWordBits) - 1UL);

            for (int p = 0; p < tier.R; p++)
            {
                int pbit = preBits + nCw * p;
                int baseIdx = p * MaxWords;
                for (int w = 0; w < words; w++)
                {
                    ulong mask = (w == words - 1) ? lastMask : ulong.MaxValue;
                    ulong actual = ReadBits64(blockBytes, offset, totalBytes, pbit + (w << 6)) & mask;
                    if (parities[baseIdx + w] != actual)
                    {
                        dataBytes = Array.Empty<byte>();
                        return false;
                    }
                }
            }

            int tagBit = preBits - tier.SmallPad;
            ulong tagMask = (1UL << tier.SmallPad) - 1UL;
            int padExtraBytes = (int)(ReadBits64(blockBytes, offset, totalBytes, tagBit) & tagMask);
            int dlen = ((preBits - tier.SmallPad) >> 3) - padExtraBytes;
            if (dlen <= 0 || dlen > PageDataSize || dlen > totalBytes)
            {
                dataBytes = Array.Empty<byte>();
                return false;
            }

            int padGapBits = tagBit - dlen * 8;
            if (padGapBits < 0)
            {
                dataBytes = Array.Empty<byte>();
                return false;
            }

            if (padGapBits > 0)
            {
                int curBit = dlen * 8;
                int remaining = padGapBits;
                while (remaining > 0)
                {
                    int take = Math.Min(64, remaining);
                    ulong gapMask = take == 64 ? ulong.MaxValue : ((1UL << take) - 1UL);
                    if ((ReadBits64(blockBytes, offset, totalBytes, curBit) & gapMask) != 0)
                    {
                        dataBytes = Array.Empty<byte>();
                        return false;
                    }
                    curBit += take;
                    remaining -= take;
                }
            }

            dataBytes = new byte[dlen];
            Buffer.BlockCopy(blockBytes, offset, dataBytes, 0, dlen);
            return true;
        }

        /// <summary>
        /// Verify and strip Revit CRCIO ECC pages and final tail from <paramref name="rawBytes"/>.
        /// If not protected by valid CRCIO ECC, returns <paramref name="rawBytes"/> untouched with <c>HadEcc = false</c>.
        /// </summary>
        public static EccStripResult Strip(byte[] rawBytes)
        {
            if (rawBytes == null) throw new ArgumentNullException(nameof(rawBytes));
            int n = rawBytes.Length;
            if (n < EccMinBlockBytes)
            {
                return new EccStripResult(rawBytes, new List<byte[]>(), hadEcc: false);
            }

            var dataParts = new List<byte[]>();
            var pageBlocks = new List<byte[]>();
            int cleanLen = 0;
            int pos = 0;

            while (pos < n)
            {
                int end = Math.Min(pos + PageStride, n);
                int blkLen = end - pos;
                if (!TryVerifyAndStripBlock(rawBytes, pos, blkLen, out var dataPart))
                {
                    return new EccStripResult(rawBytes, new List<byte[]>(), hadEcc: false);
                }

                if (end < n)
                {
                    if (blkLen != PageStride || dataPart.Length != PageDataSize)
                    {
                        return new EccStripResult(rawBytes, new List<byte[]>(), hadEcc: false);
                    }
                    byte[] pageBlk = new byte[PageBlockSize];
                    Buffer.BlockCopy(rawBytes, pos + PageDataSize, pageBlk, 0, PageBlockSize);
                    pageBlocks.Add(pageBlk);
                }

                dataParts.Add(dataPart);
                cleanLen += dataPart.Length;
                pos = end;
            }

            byte[] clean = new byte[cleanLen];
            int outPos = 0;
            for (int i = 0; i < dataParts.Count; i++)
            {
                byte[] part = dataParts[i];
                Buffer.BlockCopy(part, 0, clean, outPos, part.Length);
                outPos += part.Length;
            }

            return new EccStripResult(clean, pageBlocks, hadEcc: true);
        }

        private static void ComputeInterleavedParities(
            byte[] buf,
            int bufOffset,
            int bufLength,
            int preBits,
            int r,
            int poly,
            int nCw,
            Span<ulong> state)
        {
            state.Clear();
            int words = (nCw + 63) >> 6;
            int lastBits = nCw - ((words - 1) << 6);
            ulong lastMask = lastBits == 64 ? ulong.MaxValue : ((1UL << lastBits) - 1UL);

            Span<int> taps = stackalloc int[MaxParityBits];
            int tapCount = 0;
            for (int k = 0; k < r; k++)
            {
                if (((poly >> k) & 1) != 0)
                {
                    taps[tapCount++] = k;
                }
            }

            if (words == 4)
            {
                ComputeInterleavedParities4Words(buf, bufOffset, bufLength, preBits, r, nCw, lastMask, taps, tapCount, state);
                return;
            }
            if (words == 2)
            {
                ComputeInterleavedParities2Words(buf, bufOffset, bufLength, preBits, r, nCw, lastMask, taps, tapCount, state);
                return;
            }
            if (words == 1)
            {
                ComputeInterleavedParities1Word(buf, bufOffset, bufLength, preBits, r, nCw, lastMask, taps, tapCount, state);
                return;
            }

            for (int pos = 0; pos + nCw <= preBits; pos += nCw)
            {
                for (int w = 0; w < words; w++)
                {
                    ulong mask = (w == words - 1) ? lastMask : ulong.MaxValue;
                    ulong inWord = ReadBits64(buf, bufOffset, bufLength, pos + (w << 6)) & mask;
                    ulong fb = state[w] ^ inWord;
                    for (int k = 0; k < r - 1; k++)
                    {
                        state[k * MaxWords + w] = state[(k + 1) * MaxWords + w];
                    }
                    state[(r - 1) * MaxWords + w] = 0;
                    for (int t = 0; t < tapCount; t++)
                    {
                        state[taps[t] * MaxWords + w] ^= fb;
                    }
                }
            }
        }

        private static void ComputeInterleavedParities1Word(
            byte[] buf, int bufOffset, int bufLength, int preBits, int r, int nCw,
            ulong lastMask, Span<int> taps, int tapCount, Span<ulong> state)
        {
            for (int pos = 0; pos + nCw <= preBits; pos += nCw)
            {
                ulong in0 = ReadBits64(buf, bufOffset, bufLength, pos) & lastMask;
                ulong fb0 = state[0] ^ in0;
                for (int k = 0; k < r - 1; k++)
                {
                    state[k * MaxWords] = state[(k + 1) * MaxWords];
                }
                state[(r - 1) * MaxWords] = 0;
                for (int t = 0; t < tapCount; t++)
                {
                    state[taps[t] * MaxWords] ^= fb0;
                }
            }
        }

        private static void ComputeInterleavedParities2Words(
            byte[] buf, int bufOffset, int bufLength, int preBits, int r, int nCw,
            ulong lastMask, Span<int> taps, int tapCount, Span<ulong> state)
        {
            for (int pos = 0; pos + nCw <= preBits; pos += nCw)
            {
                ulong in0 = ReadBits64(buf, bufOffset, bufLength, pos);
                ulong in1 = ReadBits64(buf, bufOffset, bufLength, pos + 64) & lastMask;
                ulong fb0 = state[0] ^ in0;
                ulong fb1 = state[1] ^ in1;
                for (int k = 0; k < r - 1; k++)
                {
                    int dst = k * MaxWords;
                    int src = (k + 1) * MaxWords;
                    state[dst] = state[src];
                    state[dst + 1] = state[src + 1];
                }
                int lastRow = (r - 1) * MaxWords;
                state[lastRow] = 0;
                state[lastRow + 1] = 0;
                for (int t = 0; t < tapCount; t++)
                {
                    int row = taps[t] * MaxWords;
                    state[row] ^= fb0;
                    state[row + 1] ^= fb1;
                }
            }
        }

        private static void ComputeInterleavedParities4Words(
            byte[] buf, int bufOffset, int bufLength, int preBits, int r, int nCw,
            ulong lastMask, Span<int> taps, int tapCount, Span<ulong> state)
        {
            for (int pos = 0; pos + nCw <= preBits; pos += nCw)
            {
                ulong in0 = ReadBits64(buf, bufOffset, bufLength, pos);
                ulong in1 = ReadBits64(buf, bufOffset, bufLength, pos + 64);
                ulong in2 = ReadBits64(buf, bufOffset, bufLength, pos + 128);
                ulong in3 = ReadBits64(buf, bufOffset, bufLength, pos + 192) & lastMask;

                ulong fb0 = state[0] ^ in0;
                ulong fb1 = state[1] ^ in1;
                ulong fb2 = state[2] ^ in2;
                ulong fb3 = state[3] ^ in3;

                for (int k = 0; k < r - 1; k++)
                {
                    int dst = k * MaxWords;
                    int src = (k + 1) * MaxWords;
                    state[dst] = state[src];
                    state[dst + 1] = state[src + 1];
                    state[dst + 2] = state[src + 2];
                    state[dst + 3] = state[src + 3];
                }
                int lastRow = (r - 1) * MaxWords;
                state[lastRow] = 0;
                state[lastRow + 1] = 0;
                state[lastRow + 2] = 0;
                state[lastRow + 3] = 0;

                for (int t = 0; t < tapCount; t++)
                {
                    int row = taps[t] * MaxWords;
                    state[row] ^= fb0;
                    state[row + 1] ^= fb1;
                    state[row + 2] ^= fb2;
                    state[row + 3] ^= fb3;
                }
            }
        }

        private static ulong ReadBits64(byte[] buf, int bufOffset, int bufLength, int bitPos)
        {
            int byteOff = bitPos >> 3;
            int sh = bitPos & 7;
            if (byteOff >= bufLength)
            {
                return 0;
            }

            if (byteOff + 9 <= bufLength)
            {
                int abs = bufOffset + byteOff;
                ulong lo = ReadUInt64LEUnchecked(buf, abs);
                if (sh == 0)
                {
                    return lo;
                }
                ulong hi = buf[abs + 8];
                return (lo >> sh) | (hi << (64 - sh));
            }

            int absStart = bufOffset + byteOff;
            int avail = bufLength - byteOff;
            ulong acc = 0;
            int count = Math.Min(8, avail);
            for (int i = 0; i < count; i++)
            {
                acc |= (ulong)buf[absStart + i] << (i * 8);
            }
            if (sh == 0)
            {
                return acc;
            }
            ulong res = acc >> sh;
            if (avail > 8)
            {
                res |= (ulong)buf[absStart + 8] << (64 - sh);
            }
            return res;
        }

        private static ulong ReadUInt64LEUnchecked(byte[] buf, int abs)
        {
            uint lo = (uint)(buf[abs] | (buf[abs + 1] << 8) | (buf[abs + 2] << 16) | (buf[abs + 3] << 24));
            uint hi = (uint)(buf[abs + 4] | (buf[abs + 5] << 8) | (buf[abs + 6] << 16) | (buf[abs + 7] << 24));
            return lo | ((ulong)hi << 32);
        }

        private static void OrBits64(byte[] buf, int bitPos, ulong value, int bitCount)
        {
            if (bitCount < 64)
            {
                value &= (1UL << bitCount) - 1UL;
            }
            int byteOff = bitPos >> 3;
            int sh = bitPos & 7;
            int totalBits = sh + bitCount;
            int bytesNeeded = (totalBits + 7) >> 3;

            ulong lowPart = value << sh;
            for (int i = 0; i < Math.Min(8, bytesNeeded); i++)
            {
                buf[byteOff + i] |= (byte)((lowPart >> (i * 8)) & 0xFF);
            }
            if (bytesNeeded > 8 && sh != 0)
            {
                ulong carry = value >> (64 - sh);
                buf[byteOff + 8] |= (byte)(carry & 0xFF);
            }
        }
    }
}
