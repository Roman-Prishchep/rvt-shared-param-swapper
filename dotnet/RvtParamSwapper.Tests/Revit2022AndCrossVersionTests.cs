using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Services;
using Xunit;
using Xunit.Abstractions;

namespace RvtParamSwapper.Tests
{
    public sealed class Revit2022AndCrossVersionTests
    {
        private readonly ITestOutputHelper _output;

        public Revit2022AndCrossVersionTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void FopDataTypeCatalogIsVersionAwareAcrossR2022R2024AndR2027WithoutCollisions()
        {
            var r22Expected = new (ushort Tag, string FopType, string Storage)[]
            {
                (0x025E, "TEXT", "String"),
                (0x0AC4, "INTEGER", "Integer"),
                (0x0B32, "YESNO", "Integer"),
                (0x0B24, "URL", "String"),
                (0x0B20, "MULTILINETEXT", "String"),
                (0x0AB1, "FAMILYTYPE", "ElementId"),
                (0x0AC0, "IMAGE", "ElementId"),
                (0x0ADD, "MATERIAL", "ElementId"),
                (0x0AE2, "NOOFPOLES", "Integer")
            };

            var r24Expected = new (ushort Tag, string FopType, string Storage)[]
            {
                (0x02A0, "TEXT", "String"),
                (0x0202, "INTEGER", "Integer"),
                (0x0BBA, "YESNO", "Integer"),
                (0x0BAB, "URL", "String"),
                (0x0BA7, "MULTILINETEXT", "String"),
                (0x0B37, "FAMILYTYPE", "ElementId"),
                (0x0B4A, "IMAGE", "ElementId"),
                (0x0B64, "MATERIAL", "ElementId"),
                (0x0B69, "NOOFPOLES", "Integer")
            };

            var r27Expected = new (ushort Tag, string FopType, string Storage)[]
            {
                (0x02D3, "TEXT", "String"),
                (0x022E, "INTEGER", "Integer"),
                (0x0C7E, "YESNO", "Integer"),
                (0x0C70, "URL", "String"),
                (0x0C6B, "MULTILINETEXT", "String"),
                (0x0BF2, "FAMILYTYPE", "ElementId"),
                (0x0C04, "IMAGE", "ElementId"),
                (0x0C22, "MATERIAL", "ElementId"),
                (0x0C27, "NOOFPOLES", "Integer")
            };

            // Verify zero tag collisions across all 27 versioned tags
            var allTags = r22Expected.Select(x => x.Tag)
                .Concat(r24Expected.Select(x => x.Tag))
                .Concat(r27Expected.Select(x => x.Tag))
                .ToList();
            Assert.Equal(27, allTags.Distinct().Count());

            foreach (var item in r22Expected)
            {
                var (dt22, st22) = FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2022);
                Assert.Equal(item.FopType, dt22);
                Assert.Equal(item.Storage, st22);

                Assert.StartsWith("UNKNOWN:", FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2024).FopDataType, StringComparison.Ordinal);
                Assert.StartsWith("UNKNOWN:", FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2027).FopDataType, StringComparison.Ordinal);

                var (dtAny, stAny) = FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, null);
                Assert.Equal(item.FopType, dtAny);
                Assert.Equal(item.Storage, stAny);
            }

            foreach (var item in r24Expected)
            {
                var (dt24, st24) = FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2024);
                Assert.Equal(item.FopType, dt24);
                Assert.Equal(item.Storage, st24);

                Assert.StartsWith("UNKNOWN:", FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2022).FopDataType, StringComparison.Ordinal);
                Assert.StartsWith("UNKNOWN:", FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2027).FopDataType, StringComparison.Ordinal);
            }

            foreach (var item in r27Expected)
            {
                var (dt27, st27) = FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2027);
                Assert.Equal(item.FopType, dt27);
                Assert.Equal(item.Storage, st27);

                Assert.StartsWith("UNKNOWN:", FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2022).FopDataType, StringComparison.Ordinal);
                Assert.StartsWith("UNKNOWN:", FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2024).FopDataType, StringComparison.Ordinal);
            }

            Assert.True(FopDataTypeCatalog.IsFamilyTypeClassTag(0x0AB1, 2022));
            Assert.False(FopDataTypeCatalog.IsFamilyTypeClassTag(0x0AB1, 2024));
            Assert.True(FopDataTypeCatalog.IsFamilyTypeClassTag(0x0B37, 2024));
            Assert.True(FopDataTypeCatalog.IsFamilyTypeClassTag(0x0BF2, 2027));
        }

        [Fact]
        public void SyntheticR2022EnvelopeInspectorDescriptionAndPartitionCodecWork()
        {
            const string guidStr = "77777777-aaaa-bbbb-cccc-777777777777";
            const ulong eid = 43258;
            const string paramName = "ADSK_R22_FamilyType";
            const string desc = "Описание параметра R2022";
            const int builtInCat = -2000270;

            byte[] body = BuildSyntheticR22SharedParamBody(
                eid,
                guidStr,
                paramName,
                desc,
                classTag: 0x0AB1,
                refCount: 2,
                builtInCategory: builtInCat);

            byte[] envelope = ElementEnvelopeCodec.RebuildEnvelope(eid, body, computeAdler32: true, is32BitElementId: true);
            byte[] stub = new byte[16];
            BitConverter.GetBytes(999u).CopyTo(stub, 0);
            Buffer.BlockCopy(ElementEnvelopeCodec.DeletedStubSignature, 0, stub, 4, ElementEnvelopeCodec.DeletedStubSignature.Length);
            byte[] chunkPayload = Concat(envelope, stub);

            Assert.True(ElementEnvelopeCodec.TryParseChunk(chunkPayload, out var parsed, revitYear: 2022));
            Assert.Equal(1, parsed.RecordCount);
            Assert.Equal(1, parsed.StubCount);
            Assert.True(parsed.AllAdlerValid);
            Assert.True(parsed.Envelopes[0].Is32BitElementId);
            Assert.Equal(16, parsed.Envelopes[1].TotalEnvelopeLength);

            var recs = RvtParamBinaryInspector.ExtractRecordsFromBuffer(
                chunkPayload,
                "Partitions/98",
                0,
                GuidBinaryUtils.GuidToBytesLe(guidStr),
                revitYear: 2022);

            var rec = Assert.Single(recs);
            Assert.Equal(guidStr, rec.Guid);
            Assert.Equal(paramName, rec.Name);
            Assert.Equal((long)eid, rec.ElementId);
            Assert.Equal("FAMILYTYPE", rec.FopDataType);
            Assert.Equal("ElementId", rec.StorageType);
            Assert.Equal(builtInCat.ToString(), rec.DataCategory);
            Assert.Equal((ushort)0x0AB1, rec.ClassTag);
            Assert.Equal(desc, rec.Description);
            Assert.True(rec.IsActiveInGlobalLatest);

            ElementEnvelope env = parsed.Envelopes[0];
            DescriptionSlot? descSlot = DescriptionPatcher.LocateSharedParamDescription(
                chunkPayload,
                env,
                rec.Offset,
                expectedClassTag: 0x0AB1,
                revitYear: 2022);
            Assert.NotNull(descSlot);
            Assert.Equal(desc, descSlot!.CurrentDescription);
            Assert.Equal(2, descSlot.RefCount);

            // R2024 mode rejects R2022 0x0B39 magic
            Assert.Null(DescriptionPatcher.LocateSharedParamDescription(chunkPayload, env, rec.Offset, expectedClassTag: 0x0AB1, revitYear: 2024));

            // Partition 0x0DE9 / 0x0DE2 + [END-BUCKET] + delta uncomp_sz + CRCIO ECC roundtrip
            byte[] c0Comp = RevitStreamCodec.CompressGzip(chunkPayload);
            byte[] c1Payload = Encoding.UTF8.GetBytes("SecondChunkPayload_R22_Test");
            byte[] c1Comp = RevitStreamCodec.CompressGzip(c1Payload);

            byte[] hdr0 = BuildPartitionHeader32(0x0000, 0xAC01, 0x0DE9, 4, (uint)(c0Comp.Length + 8), (uint)chunkPayload.Length, 0x65);
            byte[] hdr1 = BuildPartitionHeader32(RevitStreamCodec.RevitChainTag2022, (uint)(c0Comp.Length + 8), 0x0DE9, 7, (uint)(c1Comp.Length + 8), (uint)c1Payload.Length, 0x66);
            byte[] endBucket = new byte[16];
            WriteUInt16LE(endBucket, 0, RevitStreamCodec.RevitChainTag2022);
            WriteUInt32LE(endBucket, 2, (uint)(c1Comp.Length + 8));
            endBucket[6] = 0xE9;
            endBucket[7] = 0x0D;

            byte[] cleanStream = Concat(new byte[12], hdr0, c0Comp, hdr1, c1Comp, endBucket);
            byte[] rawEcc = CrcioEccCodec.Compute(cleanStream);

            DecodedStream dec = RevitStreamCodec.DecodeStream("Partitions/98", rawEcc);
            Assert.Equal("revit_partition", dec.Mode);
            Assert.True(dec.HadEcc);
            Assert.Equal(RevitStreamCodec.RevitChainTag2022, dec.PartitionChainTag);
            Assert.Equal(2, dec.Chunks.Count);
            Assert.Equal(rawEcc, RevitStreamCodec.EncodeStream(dec, recompressAll: false));

            BufferEdit? descEd = DescriptionPatcher.BuildDescriptionEdit(descSlot, "Обновлённое описание R22!", guidStr, guidStr);
            Assert.NotNull(descEd);
            BufferPatchResult patchRes = NamePatcher.ApplyEditsWithEnvelopes(
                chunkPayload,
                new List<BufferEdit> { descEd! },
                new Dictionary<int, ElementEnvelope> { [env.EnvStart] = env });
            dec.ReplaceChunkPayload(0, patchRes.Data);
            byte[] reencoded = RevitStreamCodec.EncodeStream(dec, recompressAll: false);

            DecodedStream redec = RevitStreamCodec.DecodeStream("Partitions/98", reencoded);
            Assert.Equal((uint)patchRes.Data.Length, redec.Chunks[0].UncompSz);
            Assert.Equal(redec.Chunks[0].CompSz, ReadUInt32LE(redec.Chunks[1].Header32!, 2));
            Assert.True(ElementEnvelopeCodec.TryParseChunk(redec.Chunks[0].Payload, out var postParsed, revitYear: 2022));
            Assert.True(postParsed.AllAdlerValid);
        }

        [Fact]
        public void SecondaryCachePatcherSupportsR2022ViewScheduleAndTagLabel()
        {
            const ulong paramEid = 35964;
            const string oldName = "ADSK_Единица измерения";
            const string newName = "UZ_Единица_измерения_R22";

            byte[] fieldMarker22 = { 0xFF, 0xFF, 0xFF, 0xFF, 0x52, 0x0F };
            byte[] oldU16 = Encoding.Unicode.GetBytes(oldName);

            using var bodyMs = new MemoryStream();
            void WriteBytes(byte[] b) => bodyMs.Write(b, 0, b.Length);
            void WriteU32(uint v) => WriteBytes(BitConverter.GetBytes(v));

            WriteBytes(Encoding.Unicode.GetBytes("lightAndMaterialAccuracy"));
            WriteU32((uint)oldName.Length);
            WriteBytes(oldU16);
            // 62-byte ScheduleField footer (R2022: markers at +12 / +22 / +36, +58 4B zero) + 4B uint32 paramEid
            WriteU32(0); // +0 combinedCount = 0
            WriteBytes(new byte[8]); // +4..+12
            WriteBytes(fieldMarker22); // +12..+18
            WriteBytes(new byte[4]); // +18..+22
            WriteBytes(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }); // +22..+26
            WriteBytes(new byte[10]); // +26..+36
            WriteBytes(fieldMarker22); // +36..+42
            WriteBytes(new byte[16]); // +42..+58
            WriteBytes(new byte[4]); // +58..+62
            WriteU32((uint)paramEid); // +62..+66

            // TableSectionData cell (4B 0xFF tail in R2022)
            WriteBytes(fieldMarker22);
            WriteBytes(new byte[8]);
            byte[] unitBytes = Encoding.Unicode.GetBytes("autodesk.unit.unit:meters-1.0.0");
            WriteU32((uint)(unitBytes.Length / 2));
            WriteBytes(unitBytes);
            WriteBytes(new byte[8]);
            WriteBytes(new byte[7]);
            WriteBytes(new byte[] { 0x01, 0x00, 0x00 });
            WriteU32((uint)oldName.Length);
            WriteBytes(oldU16);
            WriteBytes(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });

            byte[] schedChunk = ElementEnvelopeCodec.RebuildEnvelope(253424, bodyMs.ToArray(), computeAdler32: true, is32BitElementId: true);
            Assert.True(ElementEnvelopeCodec.TryParseChunk(schedChunk, out var parsedSched, revitYear: 2022));

            var target = new SecondaryCacheTarget
            {
                ElementId = paramEid,
                OldGuid = "11111111-1111-1111-1111-111111111111",
                NewGuid = "22222222-2222-2222-2222-222222222222",
                OldName = oldName,
                NewName = newName
            };

            var schedEdits = new List<BufferEdit>();
            var schedCounters = new SecondaryCacheCounters();
            SecondaryCachePatcher.CollectEditsForEnvelope(
                schedChunk,
                parsedSched.Envelopes[0],
                new[] { target },
                new SecondaryCacheOptions { UpdateScheduleHeaders = true },
                schedEdits,
                schedCounters,
                revitYear: 2022);

            Assert.Equal(1, schedCounters.ScheduleFieldsUpdated);
            Assert.Equal(1, schedCounters.ScheduleHeaderCellsUpdated);
            Assert.Equal(2, schedEdits.Count);

            // R2022 TagLabel with 16-byte bridge [00*4 FF*4 00*4 01000000] + uint32 paramEid + RTF
            byte[] encodedOldRtf = SecondaryCachePatcher.EncodeRtfVisibleText(oldName);
            byte[] rtfPrefix = Encoding.ASCII.GetBytes("{\\rtf1\\ansi\\deff0\\uc1 ");
            byte[] rtfSuffix = Encoding.ASCII.GetBytes("\\par}\r\n\0");
            byte[] rtfAscii = Concat(rtfPrefix, encodedOldRtf, rtfSuffix);
            using var tagMs = new MemoryStream();
            void WT(byte[] b) => tagMs.Write(b, 0, b.Length);
            void WU32(uint v) => WT(BitConverter.GetBytes(v));
            WU32(1u);
            WU32((uint)oldName.Length);
            WT(oldU16);
            WU32((uint)oldName.Length);
            WU32((uint)oldName.Length);
            WT(oldU16);
            WT(new byte[]
            {
                0x00, 0x00, 0x00, 0x00,
                0xFF, 0xFF, 0xFF, 0xFF,
                0x00, 0x00, 0x00, 0x00,
                0x01, 0x00, 0x00, 0x00
            }); // 16B R2022 bridge
            WU32((uint)paramEid);
            WU32((uint)rtfAscii.Length);
            WT(rtfAscii);

            byte[] tagChunk = ElementEnvelopeCodec.RebuildEnvelope(9001, tagMs.ToArray(), computeAdler32: true, is32BitElementId: true);
            Assert.True(ElementEnvelopeCodec.TryParseChunk(tagChunk, out var parsedTag, revitYear: 2022));

            var tagEdits = new List<BufferEdit>();
            var tagCounters = new SecondaryCacheCounters();
            SecondaryCachePatcher.CollectEditsForEnvelope(
                tagChunk,
                parsedTag.Envelopes[0],
                new[] { target },
                new SecondaryCacheOptions { UpdateTagLabelPreviews = true },
                tagEdits,
                tagCounters,
                revitYear: 2022);

            Assert.Equal(1, tagCounters.TagLabelParamSlotsUpdated);
            Assert.Equal(1, tagCounters.TagLabelDisplaySlotsUpdated);
            Assert.Equal(1, tagCounters.TagLabelRtfPreviewsUpdated);
            Assert.Equal(3, tagEdits.Count);
        }

        [Fact]
        public void SinglePassGuidScannerMatchesReferenceFindAllOffsetsByteForByteAndIsFast()
        {
            var guids = Enumerable.Range(1, 200)
                .Select(i => $"{i:x8}-aaaa-bbbb-cccc-{i:x12}")
                .ToList();

            // Build synthetic 1 MB buffer with scattered bytes_le, overlapping bytes_le, revit.local.shared, and revit.external
            byte[] buf = new byte[1024 * 1024];
            new Random(20261126).NextBytes(buf);

            var expected = new List<(int Offset, string Guid, string Rep)>();

            // Inject overlapping/adjacent GUIDs + standard GUIDs
            byte[] ble0 = GuidBinaryUtils.GuidToBytesLe(guids[0]);
            byte[] ble1 = GuidBinaryUtils.GuidToBytesLe(guids[1]);
            byte[] rls0 = GuidBinaryUtils.GuidToRevitLocalSharedUtf16Le(guids[2]);
            byte[] ext0 = GuidBinaryUtils.GuidToRevitExternalUtf16Le(guids[3]);
            byte[] ble4 = GuidBinaryUtils.GuidToBytesLe(guids[4]);

            Buffer.BlockCopy(ble0, 0, buf, 100, 16);
            Buffer.BlockCopy(ble1, 0, buf, 116, 16);
            Buffer.BlockCopy(rls0, 0, buf, 4096, rls0.Length);
            Buffer.BlockCopy(ext0, 0, buf, 16384, ext0.Length);
            Buffer.BlockCopy(ble4, 0, buf, buf.Length - 16, 16); // boundary at end of buffer

            // Overlapping pattern test: 16 bytes of 0xAA followed by another matching GUID at +1
            string overlapG = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
            guids.Add(overlapG);
            byte[] overlapBle = GuidBinaryUtils.GuidToBytesLe(overlapG);
            for (int k = 0; k < 18; k++) buf[50000 + k] = 0xAA;

            // Reference naive scan
            foreach (string g in guids.OrderBy(x => x, StringComparer.Ordinal))
            {
                foreach (int off in RvtGuidPatcher.FindAllOffsets(buf, GuidBinaryUtils.GuidToBytesLe(g)))
                {
                    expected.Add((off, g, "bytes_le"));
                }
                foreach (int off in RvtGuidPatcher.FindAllOffsets(buf, GuidBinaryUtils.GuidToRevitLocalSharedUtf16Le(g)))
                {
                    expected.Add((off, g, "revit_local_shared_utf16le"));
                }
                foreach (int off in RvtGuidPatcher.FindAllOffsets(buf, GuidBinaryUtils.GuidToRevitExternalUtf16Le(g)))
                {
                    expected.Add((off, g, "revit_external_utf16le"));
                }
            }

            var scanner = new RvtGuidPatcher.MultiPatternGuidScanner(guids, scanRls: true, scanExt: true);
            var actual = scanner.ScanBuffer(buf)
                .Select(m => (m.Offset, m.Guid, Rep: m.Representation))
                .OrderBy(x => x.Offset)
                .ThenBy(x => x.Guid, StringComparer.Ordinal)
                .ThenBy(x => x.Rep, StringComparer.Ordinal)
                .ToList();

            var expectedSorted = expected
                .OrderBy(x => x.Offset)
                .ThenBy(x => x.Guid, StringComparer.Ordinal)
                .ThenBy(x => x.Rep, StringComparer.Ordinal)
                .ToList();

            Assert.Equal(expectedSorted, actual);
            Assert.Equal(3, actual.Count(x => x.Guid == overlapG && x.Rep == "bytes_le"));

            // Speed sanity check: 201 GUIDs over 10 x 1 MB = 10 MB must complete in well under 1.5s
            var sw = Stopwatch.StartNew();
            for (int iter = 0; iter < 10; iter++)
            {
                scanner.ScanBuffer(buf);
            }
            sw.Stop();
            _output.WriteLine($"Single-pass MultiPatternGuidScanner (201 GUIDs x 10 MB): {sw.Elapsed.TotalMilliseconds:F1} ms");
            Assert.True(sw.Elapsed.TotalMilliseconds < 1500.0, $"Scanner too slow: {sw.Elapsed.TotalMilliseconds:F1} ms");
        }

        private static byte[] BuildSyntheticR22SharedParamBody(
            ulong eid,
            string guidStr,
            string name,
            string description,
            ushort classTag,
            int refCount = 0,
            int? builtInCategory = null)
        {
            using var ms = new MemoryStream();
            void WriteBytes(byte[] b) => ms.Write(b, 0, b.Length);
            void WriteU32(uint v) => WriteBytes(BitConverter.GetBytes(v));

            WriteU32(0x0B39u); // R2022 outer header magic
            WriteBytes(new byte[30]); // +0x04..+0x22
            WriteU32(1u); // +0x22..+0x26
            WriteU32((uint)eid); // +0x26..+0x2A
            WriteBytes(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }); // +0x2A..+0x2E
            WriteBytes(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }); // +0x2E..+0x32 ownerEid = -1
            WriteBytes(Enumerable.Repeat((byte)0xFF, 16).ToArray()); // +0x32..+0x42
            WriteBytes(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }); // +0x42..+0x46
            WriteBytes(new byte[3]); // +0x46..+0x49

            byte[] descU16 = Encoding.Unicode.GetBytes(description);
            WriteU32((uint)(descU16.Length / 2));
            WriteBytes(descU16);

            // [FF*4][class_tag:u16][ref_count:u32][uint32 * ref_count]
            WriteBytes(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });
            WriteBytes(BitConverter.GetBytes(classTag));
            WriteU32((uint)refCount);
            for (int i = 0; i < refCount; i++)
            {
                WriteU32((uint)(1000 + i));
            }

            WriteBytes(GuidBinaryUtils.GuidToBytesLe(guidStr));
            WriteBytes(new byte[] { 0x00, 0x01 });
            byte[] nameU16 = Encoding.Unicode.GetBytes(name);
            WriteU32((uint)(nameU16.Length / 2));
            WriteBytes(nameU16);
            byte[] extU16 = GuidBinaryUtils.GuidToRevitExternalUtf16Le(guidStr);
            WriteU32((uint)(extU16.Length / 2));
            WriteBytes(extU16);

            WriteBytes(BitConverter.GetBytes(-5000103)); // int32 BuiltInParameterGroup
            WriteU32((uint)eid);
            WriteBytes(new byte[] { 0x00, 0x00, 0x01 });
            if (builtInCategory.HasValue)
            {
                WriteBytes(BitConverter.GetBytes(builtInCategory.Value));
            }
            return ms.ToArray();
        }

        private static byte[] BuildPartitionHeader32(
            ushort tag,
            uint prevCompSz,
            ushort magic,
            byte magicType,
            uint compSz,
            uint uncompSz,
            uint flags)
        {
            byte[] hdr = new byte[32];
            WriteUInt16LE(hdr, 0, tag);
            WriteUInt32LE(hdr, 2, prevCompSz);
            WriteUInt16LE(hdr, 6, magic);
            hdr[8] = magicType;
            WriteUInt32LE(hdr, 12, 1u);
            WriteUInt32LE(hdr, 16, compSz);
            WriteUInt32LE(hdr, 20, uncompSz);
            WriteUInt32LE(hdr, 24, flags);
            return hdr;
        }

        private static void WriteUInt16LE(byte[] buf, int off, ushort val)
        {
            buf[off] = (byte)(val & 0xFF);
            buf[off + 1] = (byte)((val >> 8) & 0xFF);
        }

        private static void WriteUInt32LE(byte[] buf, int off, uint val)
        {
            buf[off] = (byte)(val & 0xFF);
            buf[off + 1] = (byte)((val >> 8) & 0xFF);
            buf[off + 2] = (byte)((val >> 16) & 0xFF);
            buf[off + 3] = (byte)((val >> 24) & 0xFF);
        }

        private static uint ReadUInt32LE(byte[] buf, int off) =>
            (uint)(buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24));

        private static byte[] Concat(params byte[][] parts)
        {
            int len = parts.Sum(p => p.Length);
            byte[] res = new byte[len];
            int pos = 0;
            foreach (var p in parts)
            {
                Buffer.BlockCopy(p, 0, res, pos, p.Length);
                pos += p.Length;
            }
            return res;
        }
    }
}
