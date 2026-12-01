using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;
using Xunit;
using Xunit.Abstractions;

namespace RvtParamSwapper.Tests
{
    public sealed class Revit2027AndUpgradeTests
    {
        private readonly ITestOutputHelper _output;

        public Revit2027AndUpgradeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void OleStreamManagerCompactsOutputAndLeavesZeroFreeSectors()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt"))
            {
                return;
            }
            string tempDir = CreateTempDir();

            try
            {
                string dst = Path.Combine(tempDir, "compacted_model_b.rvt");
                var mapping = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry
                        {
                            OldGuid = "22222222-aaaa-bbbb-cccc-222222222222",
                            NewGuid = "33333333-aaaa-bbbb-cccc-333333333333",
                            OldName = "TestParam_B",
                            NewName = "TestParam_VeryLongName_C"
                        }
                    }
                };

                PatchReport report = RvtGuidPatcher.Patch(
                    modelB,
                    dst,
                    mapping,
                    new PatchOptions { PatchVariableLengthNames = true });
                Assert.True(report.Verified);

                var origLayout = OleStreamManager.InspectCfbLayout(modelB);
                var dstLayout = OleStreamManager.InspectCfbLayout(dst);
                long origLen = new FileInfo(modelB).Length;
                long dstLen = new FileInfo(dst).Length;

                _output.WriteLine($"Model_B orig: size={origLen}, firstDir={origLayout.FirstDirectorySector}, free={origLayout.FreeSectorsCount}");
                _output.WriteLine($"Model_B dst : size={dstLen}, firstDir={dstLayout.FirstDirectorySector}, free={dstLayout.FreeSectorsCount}");

                Assert.Equal(4096u, dstLayout.SectorSize);
                Assert.Equal(0, dstLayout.FreeSectorsCount);
                Assert.True(dstLayout.FirstDirectorySector <= 4u, $"Expected compact FirstDirectorySector near start, got {dstLayout.FirstDirectorySector}");
                Assert.True(dstLen <= origLen + 16384, $"Expected no uncompacted 2x bloat: orig={origLen}, dst={dstLen}");

                // Re-patching the already-patched file with an enlarged stream must stay compacted (0 FREE sectors)
                string dst2 = Path.Combine(tempDir, "compacted_twice.rvt");
                byte[] bigGlobal = new byte[250_000];
                new Random(123).NextBytes(bigGlobal);
                OleStreamManager.RewriteStreamsToCopy(
                    dst,
                    dst2,
                    new Dictionary<string, byte[]> { ["Global/Latest"] = bigGlobal });

                var dst2Layout = OleStreamManager.InspectCfbLayout(dst2);
                Assert.Equal(0, dst2Layout.FreeSectorsCount);
                Assert.True(dst2Layout.FirstDirectorySector <= 4u);
                Assert.Equal(bigGlobal, OleStreamManager.ReadStream(dst2, "Global/Latest"));
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void FopDataTypeCatalogIsVersionAwareBetweenR2024AndR2027()
        {
            var r24Expected = new (ushort Tag, string FopType, string Storage)[]
            {
                (0x02A0, "TEXT", "String"),
                (0x0202, "INTEGER", "Integer"),
                (0x0BBA, "YESNO", "Integer"),
                (0x0BAB, "URL", "String"),
                (0x0BA7, "MULTILINETEXT", "String"),
                (0x0B37, "FAMILYTYPE", "ElementId")
            };

            var r27Expected = new (ushort Tag, string FopType, string Storage)[]
            {
                (0x02D3, "TEXT", "String"),
                (0x022E, "INTEGER", "Integer"),
                (0x0C7E, "YESNO", "Integer"),
                (0x0C70, "URL", "String"),
                (0x0C6B, "MULTILINETEXT", "String"),
                (0x0BF2, "FAMILYTYPE", "ElementId")
            };

            foreach (var item in r24Expected)
            {
                var (dt24, st24) = FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2024);
                Assert.Equal(item.FopType, dt24);
                Assert.Equal(item.Storage, st24);

                // Strictly isolated: R2024 tag must not resolve under R2027
                var (dt27, _) = FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2027);
                Assert.StartsWith("UNKNOWN:", dt27, StringComparison.Ordinal);

                // Null fallback resolves cleanly
                var (dtAny, stAny) = FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, null);
                Assert.Equal(item.FopType, dtAny);
                Assert.Equal(item.Storage, stAny);
            }

            foreach (var item in r27Expected)
            {
                var (dt27, st27) = FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2027);
                Assert.Equal(item.FopType, dt27);
                Assert.Equal(item.Storage, st27);

                // Strictly isolated: R2027 tag must not resolve under R2024
                var (dt24, _) = FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, 2024);
                Assert.StartsWith("UNKNOWN:", dt24, StringComparison.Ordinal);

                var (dtAny, stAny) = FopDataTypeCatalog.ResolveBinaryClassTag(item.Tag, null);
                Assert.Equal(item.FopType, dtAny);
                Assert.Equal(item.Storage, stAny);
            }
        }

        [Fact]
        public void SyntheticR2027SharedParamDescriptionAndPartitionCodecWork()
        {
            // 1. Synthetic R2027 SharedParameterElement (0x0C85 magic, 0x0BF2 FAMILYTYPE, Cyrillic DESCRIPTION)
            const string guidStr = "77777777-aaaa-bbbb-cccc-777777777777";
            const ulong eid = 900123;
            const string paramName = "UZ_R27_FamilyType";
            const string desc = "Описание параметра R27";
            const long builtInCat = -2000150;

            byte[] body = BuildSyntheticR27SharedParamBody(
                eid,
                guidStr,
                paramName,
                desc,
                classTag: 0x0BF2,
                builtInCategory: builtInCat);

            byte[] envelope = ElementEnvelopeCodec.RebuildEnvelope(eid, body, computeAdler32: true);

            var recs = RvtParamBinaryInspector.ExtractRecordsFromBuffer(
                envelope,
                "Partitions/950",
                0,
                GuidBinaryUtils.GuidToBytesLe(guidStr),
                revitYear: 2027);

            var rec = Assert.Single(recs);
            Assert.Equal(guidStr, rec.Guid);
            Assert.Equal(paramName, rec.Name);
            Assert.Equal((long)eid, rec.ElementId);
            Assert.Equal("FAMILYTYPE", rec.FopDataType);
            Assert.Equal("ElementId", rec.StorageType);
            Assert.Equal(builtInCat.ToString(), rec.DataCategory);
            Assert.Equal((ushort)0x0BF2, rec.ClassTag);
            Assert.Equal(desc, rec.Description);
            Assert.True(rec.IsActiveInGlobalLatest);

            Assert.True(ElementEnvelopeCodec.TryParseChunk(envelope, out var parsed));
            var env = Assert.Single(parsed.Envelopes);
            var descSlot = DescriptionPatcher.LocateSharedParamDescription(
                envelope,
                env,
                rec.Offset,
                expectedClassTag: 0x0BF2,
                revitYear: 2027);
            Assert.NotNull(descSlot);
            Assert.Equal(desc, descSlot!.CurrentDescription);

            // R2024 mode rejects 0x0C85 magic & 0x0BF2 tag
            Assert.Null(DescriptionPatcher.LocateSharedParamDescription(envelope, env, rec.Offset, expectedClassTag: 0x0BF2, revitYear: 2024));

            // 2. Synthetic R2027 partition framing (0x0F63 magic, 0x0F5C chain tag, 63 0F 00 00 00 00 END-BUCKET)
            byte[] c0Comp = RevitStreamCodec.CompressGzip(envelope);
            byte[] c1Payload = Encoding.UTF8.GetBytes("SecondChunkPayload_R27_Test");
            byte[] c1Comp = RevitStreamCodec.CompressGzip(c1Payload);

            byte[] hdr0 = BuildPartitionHeader32(0x0000, 0x5E13, 0x0F63, 4, (uint)(c0Comp.Length + 8), (uint)envelope.Length, 0x65);
            byte[] hdr1 = BuildPartitionHeader32(0x0F5C, (uint)(c0Comp.Length + 8), 0x0F63, 7, (uint)(c1Comp.Length + 8), (uint)c1Payload.Length, 0x66);
            byte[] endBucket = new byte[16];
            WriteUInt16LE(endBucket, 0, 0x0F5C);
            WriteUInt32LE(endBucket, 2, (uint)(c1Comp.Length + 8));
            endBucket[6] = 0x63;
            endBucket[7] = 0x0F;

            byte[] cleanStream = Concat(
                new byte[12],
                hdr0, c0Comp,
                hdr1, c1Comp,
                endBucket);
            byte[] rawEcc = CrcioEccCodec.Compute(cleanStream);

            DecodedStream dec = RevitStreamCodec.DecodeStream("Partitions/950", rawEcc);
            Assert.Equal("revit_partition", dec.Mode);
            Assert.True(dec.HadEcc);
            Assert.Equal((ushort)0x0F5C, dec.PartitionChainTag);
            Assert.Equal(2, dec.Chunks.Count);
            Assert.Equal(rawEcc, RevitStreamCodec.EncodeStream(dec, recompressAll: false));

            // Modify chunk 0 and verify prev_comp_sz / END-BUCKET propagation
            byte[] modifiedChunk0 = Concat(envelope, new byte[0]);
            modifiedChunk0[16] ^= 0x01; // flip a byte safely? Better: use real DescriptionEdit!
            BufferEdit? descEd = DescriptionPatcher.BuildDescriptionEdit(descSlot, "Новое длинное описание R27!", guidStr, guidStr);
            Assert.NotNull(descEd);
            var patchRes = NamePatcher.ApplyEditsWithEnvelopes(
                envelope,
                new List<BufferEdit> { descEd! },
                new Dictionary<int, ElementEnvelope> { [env.EnvStart] = env });
            dec.ReplaceChunkPayload(0, patchRes.Data);
            byte[] reencoded = RevitStreamCodec.EncodeStream(dec, recompressAll: false);
            DecodedStream redec = RevitStreamCodec.DecodeStream("Partitions/950", reencoded);
            Assert.Equal("revit_partition", redec.Mode);
            Assert.Equal(2, redec.Chunks.Count);
            Assert.Equal((uint)patchRes.Data.Length, redec.Chunks[0].UncompSz);
            Assert.Equal(redec.Chunks[0].CompSz, ReadUInt32LE(redec.Chunks[1].Header32!, 2));
        }

        [Fact]
        public void SecondaryCachePatcherRecognizesR2027ViewScheduleMarker()
        {
            const ulong paramEid = 5696581;
            const string oldName = "PRJ_15_BuildingNumber";
            const string newName = "STD_15_BuildingNumber_R27";

            byte[] fieldMarker27 = { 0xFF, 0xFF, 0xFF, 0xFF, 0xE8, 0x10 };
            byte[] oldU16 = Encoding.Unicode.GetBytes(oldName);

            using var bodyMs = new MemoryStream();
            void WriteBytes(byte[] b) => bodyMs.Write(b, 0, b.Length);
            void WriteU32(uint v) => WriteBytes(BitConverter.GetBytes(v));
            void WriteU64(ulong v) => WriteBytes(BitConverter.GetBytes(v));

            WriteBytes(Encoding.Unicode.GetBytes("lightAndMaterialAccuracy"));
            WriteU32((uint)oldName.Length);
            WriteBytes(oldU16);
            // 62-byte ScheduleField footer + 8B paramEid
            WriteU32(0); // +0 combinedCount = 0
            WriteBytes(new byte[12]); // +4..+16
            WriteBytes(fieldMarker27); // +16..+22
            WriteBytes(new byte[4]);  // +22..+26
            WriteBytes(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }); // +26..+30
            WriteBytes(new byte[10]); // +30..+40
            WriteBytes(fieldMarker27); // +40..+46
            WriteBytes(new byte[16]); // +46..+62
            WriteU64(paramEid);       // +62..+70

            // TableSectionData cell
            WriteBytes(fieldMarker27);
            WriteBytes(new byte[8]);
            byte[] unitBytes = Encoding.Unicode.GetBytes("autodesk.unit.unit:meters-1.0.0");
            WriteU32((uint)(unitBytes.Length / 2));
            WriteBytes(unitBytes);
            WriteBytes(new byte[8]); // 1.0 double
            WriteBytes(new byte[7]); // 7 zero bytes
            WriteBytes(new byte[] { 0x01, 0x00, 0x00 });
            WriteU32((uint)oldName.Length);
            WriteBytes(oldU16);
            WriteBytes(Enumerable.Repeat((byte)0xFF, 16).ToArray());

            byte[] chunk = ElementEnvelopeCodec.RebuildEnvelope(7564215, bodyMs.ToArray(), computeAdler32: true);
            Assert.True(ElementEnvelopeCodec.TryParseChunk(chunk, out var parsed));

            var edits = new List<BufferEdit>();
            var counters = new SecondaryCacheCounters();
            SecondaryCachePatcher.CollectEditsForEnvelope(
                chunk,
                parsed.Envelopes[0],
                new List<SecondaryCacheTarget>
                {
                    new SecondaryCacheTarget
                    {
                        ElementId = paramEid,
                        OldGuid = "11111111-1111-1111-1111-111111111111",
                        NewGuid = "22222222-2222-2222-2222-222222222222",
                        OldName = oldName,
                        NewName = newName
                    }
                },
                new SecondaryCacheOptions { UpdateScheduleHeaders = true },
                edits,
                counters,
                revitYear: 2027);

            Assert.Equal(1, counters.ScheduleFieldsUpdated);
            Assert.Equal(1, counters.ScheduleHeaderCellsUpdated);
            Assert.Equal(2, edits.Count);
        }

        private static byte[] BuildSyntheticR27SharedParamBody(
            ulong eid,
            string guidStr,
            string name,
            string description,
            ushort classTag,
            long? builtInCategory = null)
        {
            using var ms = new MemoryStream();
            void WriteBytes(byte[] b) => ms.Write(b, 0, b.Length);
            void WriteU32(uint v) => WriteBytes(BitConverter.GetBytes(v));

            WriteU32(0x0C85u); // R2027 outer header magic
            WriteBytes(new byte[30]); // +0x04..+0x22
            WriteU32(1u); // +0x22..+0x26
            WriteBytes(BitConverter.GetBytes(eid)); // +0x26..+0x2E
            WriteBytes(Enumerable.Repeat((byte)0xFF, 48).ToArray()); // +0x2E..+0x5E
            WriteBytes(Enumerable.Repeat((byte)0xFF, 8).ToArray());  // +0x5E..+0x66
            WriteBytes(new byte[3]); // +0x66..+0x69

            byte[] descU16 = Encoding.Unicode.GetBytes(description);
            WriteU32((uint)(descU16.Length / 2));
            WriteBytes(descU16);

            // [FF*4][class_tag:u16][ref_count=0:u32]
            WriteBytes(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });
            WriteBytes(BitConverter.GetBytes(classTag));
            WriteU32(0u);

            WriteBytes(GuidBinaryUtils.GuidToBytesLe(guidStr));
            WriteBytes(new byte[6]);
            byte[] grpU16 = Encoding.Unicode.GetBytes("autodesk.parameter.group:text-1.0.0");
            WriteU32((uint)(grpU16.Length / 2));
            WriteBytes(grpU16);
            byte[] nameU16 = Encoding.Unicode.GetBytes(name);
            WriteU32((uint)(nameU16.Length / 2));
            WriteBytes(nameU16);
            byte[] rlsU16 = GuidBinaryUtils.GuidToRevitLocalSharedUtf16Le(guidStr);
            WriteU32((uint)(rlsU16.Length / 2));
            WriteBytes(rlsU16);

            WriteBytes(BitConverter.GetBytes(eid));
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

        private static string CreateTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "RvtParamSwapperTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void TryDeleteDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup locks
            }
        }
    }
}
