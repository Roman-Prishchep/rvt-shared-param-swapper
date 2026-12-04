using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;
using Xunit;
using STATSTG = System.Runtime.InteropServices.ComTypes.STATSTG;

namespace RvtParamSwapper.Tests
{
    public sealed class EnvelopeAdlerAndReliabilityTests
    {
        private const string OldGuid = "11111111-aaaa-bbbb-cccc-111111111111";
        private const string NewGuid = "22222222-aaaa-bbbb-cccc-222222222222";
        private const string CollisionGuid = "33333333-aaaa-bbbb-cccc-333333333333";

        [Fact]
        public void PatchRecalculatesAdler32ForNonSharedParamElementBytesLeAndBothUriFormats()
        {
            string tempDir = CreateTempDir();
            try
            {
                string srcPath = Path.Combine(tempDir, "model_src.rvt");
                string dstPath = Path.Combine(tempDir, "model_dst.rvt");

                byte[] sharedParamBody = BuildSyntheticR24SharedParamBody(
                    eid: 5001UL,
                    guidStr: OldGuid,
                    name: "Param_Alpha",
                    description: "Original description",
                    classTag: 0x02A0);
                byte[] chunk0Payload = ElementEnvelopeCodec.RebuildEnvelope(5001UL, sharedParamBody, computeAdler32: true, is32BitElementId: false);

                // Non-SharedParameterElement record (no NameSlot) containing bytes_le + revit.local.shared: + external.42:
                byte[] otherBody = Concat(
                    BitConverter.GetBytes(0x00001234u),
                    new byte[24],
                    GuidBinaryUtils.GuidToBytesLe(OldGuid),
                    new byte[12],
                    GuidBinaryUtils.GuidToRevitLocalSharedUtf16Le(OldGuid),
                    new byte[12],
                    Encoding.Unicode.GetBytes($"autodesk.parameter.aec.revit.external.42:{ToHex32(OldGuid)}-1.0.0"),
                    new byte[16]);
                byte[] chunk1Payload = ElementEnvelopeCodec.RebuildEnvelope(9001UL, otherBody, computeAdler32: true, is32BitElementId: false);

                byte[] partStream = BuildR24PartitionStream(
                    (0x66u, chunk0Payload),
                    (0x66u, chunk1Payload));

                CreateSyntheticR24Rvt(
                    srcPath,
                    isWorkshared: false,
                    globalLatestPayload: GuidBinaryUtils.GuidToBytesLe(OldGuid),
                    partitions: new Dictionary<string, byte[]> { ["Partitions/10"] = partStream });

                var mapping = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry
                        {
                            OldGuid = OldGuid,
                            NewGuid = NewGuid,
                            OldName = "Param_Alpha",
                            NewName = "Param_Beta_New",
                            PatchName = true
                        }
                    }
                };

                PatchReport report = RvtGuidPatcher.Patch(
                    srcPath,
                    dstPath,
                    mapping,
                    new PatchOptions { PatchVariableLengthNames = true });

                Assert.True(report.Verified);
                Assert.True(report.EnvelopesUpdated >= 2);

                byte[] dstPartRaw = OleStreamManager.ReadStream(dstPath, "Partitions/10");
                DecodedStream decOut = RevitStreamCodec.DecodeStream("Partitions/10", dstPartRaw);
                Assert.Equal(2, decOut.Chunks.Count);

                Assert.True(ElementEnvelopeCodec.TryParseChunk(decOut.Chunks[0].Payload, out var parsed0, revitYear: 2024));
                Assert.True(parsed0.AllAdlerValid);

                Assert.True(ElementEnvelopeCodec.TryParseChunk(decOut.Chunks[1].Payload, out var parsed1, revitYear: 2024));
                Assert.True(parsed1.AllAdlerValid);

                byte[] ch1 = decOut.Chunks[1].Payload;
                Assert.Empty(RvtGuidPatcher.FindAllOffsets(ch1, GuidBinaryUtils.GuidToBytesLe(OldGuid)));
                Assert.Single(RvtGuidPatcher.FindAllOffsets(ch1, GuidBinaryUtils.GuidToBytesLe(NewGuid)));
                Assert.Single(RvtGuidPatcher.FindAllOffsets(ch1, GuidBinaryUtils.GuidToRevitLocalSharedUtf16Le(NewGuid)));

                byte[] expectedExt42 = Encoding.Unicode.GetBytes($"autodesk.parameter.aec.revit.external.42:{ToHex32(NewGuid)}-1.0.0");
                byte[] oldExt42 = Encoding.Unicode.GetBytes($"autodesk.parameter.aec.revit.external.42:{ToHex32(OldGuid)}-1.0.0");
                Assert.Empty(RvtGuidPatcher.FindAllOffsets(ch1, oldExt42));
                Assert.Single(RvtGuidPatcher.FindAllOffsets(ch1, expectedExt42));
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void PatchRecalculatesAdler32ForMultiChunkLarge0x66Element()
        {
            string tempDir = CreateTempDir();
            try
            {
                string srcPath = Path.Combine(tempDir, "large_src.rvt");
                string dstPath = Path.Combine(tempDir, "large_dst.rvt");

                byte[] spBody = BuildSyntheticR24SharedParamBody(5002UL, OldGuid, "LargeHostParam", "Desc", 0x02A0);
                byte[] spChunk = ElementEnvelopeCodec.RebuildEnvelope(5002UL, spBody, computeAdler32: true, is32BitElementId: false);
                byte[] part10 = BuildR24PartitionStream((0x66u, spChunk));

                // Build a single >128 KB (131072 + 4096) 0x66 element with OldGuid + URI inside the second chunk (>131072)
                int firstSliceLen = 131072;
                int secondSliceLen = 4096;
                int totalEnvLen = firstSliceLen + secondSliceLen;
                int bodyLen = totalEnvLen - 20; // 20B overhead for 64-bit ElementId
                byte[] largeBody = new byte[bodyLen];
                for (int i = 0; i < largeBody.Length; i++)
                {
                    largeBody[i] = (byte)(i & 0x7F);
                }

                int secondChunkOffsetInBody = firstSliceLen - 16 + 128; // strictly past 131072 byte boundary
                byte[] oldBle = GuidBinaryUtils.GuidToBytesLe(OldGuid);
                byte[] oldRls = GuidBinaryUtils.GuidToRevitLocalSharedUtf16Le(OldGuid);
                Buffer.BlockCopy(oldBle, 0, largeBody, secondChunkOffsetInBody, oldBle.Length);
                Buffer.BlockCopy(oldRls, 0, largeBody, secondChunkOffsetInBody + 64, oldRls.Length);

                byte[] largeEnv = ElementEnvelopeCodec.RebuildEnvelope(88001UL, largeBody, computeAdler32: true, is32BitElementId: false);
                Assert.Equal(totalEnvLen, largeEnv.Length);

                byte[] slice0 = new byte[firstSliceLen];
                byte[] slice1 = new byte[secondSliceLen];
                Buffer.BlockCopy(largeEnv, 0, slice0, 0, firstSliceLen);
                Buffer.BlockCopy(largeEnv, firstSliceLen, slice1, 0, secondSliceLen);
                byte[] part11 = BuildR24PartitionStream((0x66u, slice0), (0x66u, slice1));

                CreateSyntheticR24Rvt(
                    srcPath,
                    isWorkshared: false,
                    globalLatestPayload: oldBle,
                    partitions: new Dictionary<string, byte[]>
                    {
                        ["Partitions/10"] = part10,
                        ["Partitions/11"] = part11
                    });

                var mapping = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry { OldGuid = OldGuid, NewGuid = NewGuid }
                    }
                };

                PatchReport report = RvtGuidPatcher.Patch(srcPath, dstPath, mapping);
                Assert.True(report.Verified);

                byte[] dstPart11 = OleStreamManager.ReadStream(dstPath, "Partitions/11");
                DecodedStream dec11 = RevitStreamCodec.DecodeStream("Partitions/11", dstPart11);
                Assert.Equal(2, dec11.Chunks.Count);

                Assert.Empty(RvtGuidPatcher.FindAllOffsets(dec11.Chunks[1].Payload, oldBle));
                Assert.Single(RvtGuidPatcher.FindAllOffsets(dec11.Chunks[1].Payload, GuidBinaryUtils.GuidToBytesLe(NewGuid)));
                Assert.Empty(RvtGuidPatcher.FindAllOffsets(dec11.Chunks[1].Payload, oldRls));
                Assert.Single(RvtGuidPatcher.FindAllOffsets(dec11.Chunks[1].Payload, GuidBinaryUtils.GuidToRevitLocalSharedUtf16Le(NewGuid)));

                var chunks0x66 = dec11.Chunks.Where(c => c.Flags == 0x66u).Select(c => c.Payload).ToList();
                bool valid = ElementEnvelopeCodec.ValidateAll0x66Chunks(
                    chunks0x66,
                    is32BitElementId: false,
                    out int totalRecords,
                    out _,
                    out int adlerBadCount);
                Assert.True(valid);
                Assert.Equal(1, totalRecords);
                Assert.Equal(0, adlerBadCount);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void PatchIgnoresPreExistingInvalidStampInUntouchedChunk()
        {
            string tempDir = CreateTempDir();
            try
            {
                string srcPath = Path.Combine(tempDir, "stamp_src.rvt");
                string dstPath = Path.Combine(tempDir, "stamp_dst.rvt");

                byte[] untouchedBody = Encoding.UTF8.GetBytes("UntouchedElementWithCustomStamp_1234567890");
                byte[] chunk0Untouched = ElementEnvelopeCodec.RebuildEnvelope(
                    7001UL,
                    untouchedBody,
                    computeAdler32: false,
                    fallbackStamp: 0xDEADBEEFu,
                    is32BitElementId: false);

                byte[] spBody = BuildSyntheticR24SharedParamBody(5003UL, OldGuid, "Param_StampTest", "Desc", 0x02A0);
                byte[] chunk1Valid = ElementEnvelopeCodec.RebuildEnvelope(5003UL, spBody, computeAdler32: true, is32BitElementId: false);

                byte[] part12 = BuildR24PartitionStream(
                    (0x66u, chunk0Untouched),
                    (0x66u, chunk1Valid));

                CreateSyntheticR24Rvt(
                    srcPath,
                    isWorkshared: false,
                    globalLatestPayload: GuidBinaryUtils.GuidToBytesLe(OldGuid),
                    partitions: new Dictionary<string, byte[]> { ["Partitions/12"] = part12 });

                var mapping = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry { OldGuid = OldGuid, NewGuid = NewGuid }
                    }
                };

                PatchReport report = RvtGuidPatcher.Patch(srcPath, dstPath, mapping);
                Assert.True(report.Verified);

                byte[] dstPart12 = OleStreamManager.ReadStream(dstPath, "Partitions/12");
                DecodedStream dec12 = RevitStreamCodec.DecodeStream("Partitions/12", dstPart12);
                Assert.Equal(2, dec12.Chunks.Count);

                Assert.Equal(chunk0Untouched, dec12.Chunks[0].Payload);
                Assert.True(ElementEnvelopeCodec.TryParseChunk(dec12.Chunks[1].Payload, out var parsed1, revitYear: 2024));
                Assert.True(parsed1.AllAdlerValid);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void FailedVerificationDeletesTempFileAndLeavesNoCorruptedOutput()
        {
            string tempDir = CreateTempDir();
            try
            {
                string srcPath = Path.Combine(tempDir, "atomic_src.rvt");
                string outDir = Path.Combine(tempDir, "out");
                Directory.CreateDirectory(outDir);

                byte[] spBody = BuildSyntheticR24SharedParamBody(5004UL, OldGuid, "Param_Atomic", "Desc", 0x02A0);
                byte[] chunk0 = ElementEnvelopeCodec.RebuildEnvelope(5004UL, spBody, computeAdler32: true, is32BitElementId: false);
                CreateSyntheticR24Rvt(
                    srcPath,
                    isWorkshared: false,
                    globalLatestPayload: GuidBinaryUtils.GuidToBytesLe(OldGuid),
                    partitions: new Dictionary<string, byte[]> { ["Partitions/10"] = BuildR24PartitionStream((0x66u, chunk0)) });

                var mapping = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry { OldGuid = OldGuid, NewGuid = NewGuid }
                    }
                };

                // Case 1: No pre-existing destination file; cancel right after tempDst is written before verification/commit
                string dstNew = Path.Combine(outDir, "new_target.rvt");
                using (var cts = new CancellationTokenSource())
                {
                    var progress = new SyncProgress(p =>
                    {
                        if (p.Stage == "Writing" && p.CurrentStep == 1)
                        {
                            cts.Cancel();
                        }
                    });

                    Assert.ThrowsAny<OperationCanceledException>(() =>
                        RvtGuidPatcher.Patch(srcPath, dstNew, mapping, progress: progress, cancellationToken: cts.Token));
                }

                Assert.False(File.Exists(dstNew));
                Assert.Empty(Directory.GetFiles(outDir, "*.tmp", SearchOption.AllDirectories));

                // Case 2: Pre-existing destination file must remain intact if verification/commit aborts
                string dstExisting = Path.Combine(outDir, "existing_target.rvt");
                byte[] sentinelBytes = Encoding.ASCII.GetBytes("ORIGINAL_TARGET_SENTINEL_BYTES");
                File.WriteAllBytes(dstExisting, sentinelBytes);

                using (var cts = new CancellationTokenSource())
                {
                    var progress = new SyncProgress(p =>
                    {
                        if (p.Stage == "Verifying" && p.CurrentStep == 1)
                        {
                            cts.Cancel();
                        }
                    });

                    Assert.ThrowsAny<OperationCanceledException>(() =>
                        RvtGuidPatcher.Patch(srcPath, dstExisting, mapping, progress: progress, cancellationToken: cts.Token));
                }

                Assert.True(File.Exists(dstExisting));
                Assert.Equal(sentinelBytes, File.ReadAllBytes(dstExisting));
                Assert.Empty(Directory.GetFiles(outDir, "*.tmp", SearchOption.AllDirectories));
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void BatchRunnerPopulatesRevitVersionOnErrorAndCollision()
        {
            string tempDir = CreateTempDir();
            try
            {
                string collisionRvt = Path.Combine(tempDir, "collision.rvt");
                string worksharedRvt = Path.Combine(tempDir, "workshared.rvt");
                string outDir = Path.Combine(tempDir, "batch_out");

                byte[] spOld = BuildSyntheticR24SharedParamBody(5010UL, OldGuid, "Param_Old", "Desc", 0x02A0);
                byte[] spColl = BuildSyntheticR24SharedParamBody(5011UL, CollisionGuid, "Param_Coll", "Desc", 0x02A0);
                byte[] chunk = Concat(
                    ElementEnvelopeCodec.RebuildEnvelope(5010UL, spOld, computeAdler32: true, is32BitElementId: false),
                    ElementEnvelopeCodec.RebuildEnvelope(5011UL, spColl, computeAdler32: true, is32BitElementId: false));

                CreateSyntheticR24Rvt(
                    collisionRvt,
                    isWorkshared: false,
                    globalLatestPayload: Concat(GuidBinaryUtils.GuidToBytesLe(OldGuid), GuidBinaryUtils.GuidToBytesLe(CollisionGuid)),
                    partitions: new Dictionary<string, byte[]> { ["Partitions/10"] = BuildR24PartitionStream((0x66u, chunk)) });

                CreateSyntheticR24Rvt(
                    worksharedRvt,
                    isWorkshared: true,
                    globalLatestPayload: GuidBinaryUtils.GuidToBytesLe(OldGuid),
                    partitions: new Dictionary<string, byte[]>
                    {
                        ["Partitions/10"] = BuildR24PartitionStream((0x66u, ElementEnvelopeCodec.RebuildEnvelope(5010UL, spOld, computeAdler32: true, is32BitElementId: false)))
                    });

                var mapping = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry { OldGuid = OldGuid, NewGuid = CollisionGuid }
                    }
                };

                BatchReport report = BatchRunner.Run(
                    new[] { collisionRvt, worksharedRvt },
                    outDir,
                    mapping,
                    new PatchOptions { DryRun = true, AllowWorkshared = false });

                Assert.Equal(2, report.TotalFiles);

                BatchItemResult collItem = report.Items[0];
                Assert.Equal("SKIPPED_COLLISION", collItem.Status);
                Assert.False(string.IsNullOrWhiteSpace(collItem.RevitVersion));
                Assert.Contains("2024", collItem.RevitVersion!, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(collItem.ErrorMessage));

                BatchItemResult wsItem = report.Items[1];
                Assert.Equal("SKIPPED_WORKSHARED", wsItem.Status);
                Assert.False(string.IsNullOrWhiteSpace(wsItem.RevitVersion));
                Assert.Contains("2024", wsItem.RevitVersion!, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(wsItem.ErrorMessage));
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void PatchFailClosedWhenEditCrossesEnvelopeHeader()
        {
            byte[] body = Encoding.ASCII.GetBytes("ValidEnvelopeBodyPayload_123456");
            byte[] envBytes = ElementEnvelopeCodec.RebuildEnvelope(1001UL, body, computeAdler32: true, is32BitElementId: false);

            byte[] stub = new byte[20];
            BitConverter.GetBytes(1002UL).CopyTo(stub, 0);
            Buffer.BlockCopy(ElementEnvelopeCodec.DeletedStubSignature, 0, stub, 8, ElementEnvelopeCodec.DeletedStubSignature.Length);

            byte[] payload = Concat(envBytes, stub);
            Assert.True(ElementEnvelopeCodec.TryParseChunk(payload, out var parsed, revitYear: 2024));
            Assert.Equal(2, parsed.Envelopes.Count);

            ElementEnvelope active = parsed.Envelopes[0];
            ElementEnvelope deleted = parsed.Envelopes[1];

            // Inside body -> returns active envelope with crossesBoundary = false
            ElementEnvelope? inside = ElementEnvelopeCodec.FindEnclosingEnvelope(
                parsed, active.BodyStart + 2, active.BodyStart + 10, out bool crossInside);
            Assert.False(crossInside);
            Assert.NotNull(inside);
            Assert.Equal(active.ElementId, inside!.ElementId);

            // Crossing header -> crossesBoundary = true, returns null
            ElementEnvelope? crossHdr = ElementEnvelopeCodec.FindEnclosingEnvelope(
                parsed, active.EnvStart + 4, active.BodyStart + 2, out bool crossHeaderFlag);
            Assert.True(crossHeaderFlag);
            Assert.Null(crossHdr);

            // Crossing footer (rec_size_end) -> crossesBoundary = true, returns null
            ElementEnvelope? crossFtr = ElementEnvelopeCodec.FindEnclosingEnvelope(
                parsed, active.BodyEnd - 2, active.EndSizeOffset + 4, out bool crossFooterFlag);
            Assert.True(crossFooterFlag);
            Assert.Null(crossFtr);

            // Overlapping deleted stub -> crossesBoundary = true, returns null
            ElementEnvelope? crossStub = ElementEnvelopeCodec.FindEnclosingEnvelope(
                parsed, deleted.EnvStart + 2, deleted.EnvStart + 12, out bool crossStubFlag);
            Assert.True(crossStubFlag);
            Assert.Null(crossStub);
        }

        private static string ToHex32(string guidStr) =>
            Guid.Parse(guidStr).ToString("N").ToLowerInvariant();

        private static byte[] BuildSyntheticR24SharedParamBody(
            ulong eid,
            string guidStr,
            string name,
            string description,
            ushort classTag)
        {
            using var ms = new MemoryStream();
            void W(byte[] b) => ms.Write(b, 0, b.Length);
            void WU32(uint v) => W(BitConverter.GetBytes(v));

            WU32(0x0BC0u); // R2024 outer header magic
            W(new byte[30]); // +0x04..+0x22
            WU32(1u); // +0x22..+0x26
            W(BitConverter.GetBytes(eid)); // +0x26..+0x2E
            W(Enumerable.Repeat((byte)0xFF, 48).ToArray()); // +0x2E..+0x5E
            W(Enumerable.Repeat((byte)0xFF, 8).ToArray());  // +0x5E..+0x66
            W(new byte[3]); // +0x66..+0x69

            byte[] descU16 = Encoding.Unicode.GetBytes(description);
            WU32((uint)(descU16.Length / 2));
            W(descU16);

            // [FF*4][class_tag:u16][ref_count=0:u32]
            W(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });
            W(BitConverter.GetBytes(classTag));
            WU32(0u);

            W(GuidBinaryUtils.GuidToBytesLe(guidStr));
            W(new byte[6]);
            byte[] grpU16 = Encoding.Unicode.GetBytes("autodesk.parameter.group:text-1.0.0");
            WU32((uint)(grpU16.Length / 2));
            W(grpU16);
            byte[] nameU16 = Encoding.Unicode.GetBytes(name);
            WU32((uint)(nameU16.Length / 2));
            W(nameU16);
            byte[] rlsU16 = GuidBinaryUtils.GuidToRevitLocalSharedUtf16Le(guidStr);
            WU32((uint)(rlsU16.Length / 2));
            W(rlsU16);

            W(BitConverter.GetBytes(eid));
            W(new byte[] { 0x00, 0x00, 0x01 });
            return ms.ToArray();
        }

        private static byte[] BuildR24PartitionStream(params (uint Flags, byte[] Payload)[] chunks)
        {
            using var cleanMs = new MemoryStream();
            byte[] prefix = new byte[12];
            cleanMs.Write(prefix, 0, prefix.Length);

            uint prevCompSz = 0xAC01u;
            for (int i = 0; i < chunks.Length; i++)
            {
                byte[] comp = RevitStreamCodec.CompressGzip(chunks[i].Payload);
                uint compSz = (uint)(comp.Length + 8);
                ushort tag = i == 0 ? (ushort)0x0000 : RevitStreamCodec.RevitChainTag;

                byte[] hdr = new byte[32];
                WriteUInt16LE(hdr, 0, tag);
                WriteUInt32LE(hdr, 2, prevCompSz);
                WriteUInt16LE(hdr, 6, 0x0E7C); // R2024 partition magic
                hdr[8] = 4;
                WriteUInt32LE(hdr, 12, 1u);
                WriteUInt32LE(hdr, 16, compSz);
                WriteUInt32LE(hdr, 20, (uint)chunks[i].Payload.Length);
                WriteUInt32LE(hdr, 24, chunks[i].Flags);

                cleanMs.Write(hdr, 0, hdr.Length);
                cleanMs.Write(comp, 0, comp.Length);
                prevCompSz = compSz;
            }

            byte[] endBucket = new byte[16];
            WriteUInt16LE(endBucket, 0, RevitStreamCodec.RevitChainTag);
            WriteUInt32LE(endBucket, 2, prevCompSz);
            endBucket[6] = 0x7C;
            endBucket[7] = 0x0E;
            cleanMs.Write(endBucket, 0, endBucket.Length);

            return CrcioEccCodec.Compute(cleanMs.ToArray());
        }

        private static void CreateSyntheticR24Rvt(
            string path,
            bool isWorkshared,
            byte[] globalLatestPayload,
            Dictionary<string, byte[]> partitions)
        {
            var streams = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            string bfiText = isWorkshared
                ? "Format: 2024\r\nWorksharing: Central\r\nCentral Model Path: \\\\server\\central.rvt\r\n"
                : "Format: 2024\r\nWorksharing: Not enabled\r\n";
            streams["BasicFileInfo"] = Encoding.Unicode.GetBytes(bfiText);
            streams["Global/Latest"] = CrcioEccCodec.Compute(globalLatestPayload);
            foreach (var kvp in partitions)
            {
                streams[kvp.Key] = kvp.Value;
            }

            WriteOle2Container(path, streams);
        }

        private static void WriteOle2Container(string path, Dictionary<string, byte[]> streams)
        {
            const uint stgmCreate = 0x00001000;
            const uint stgmReadWrite = 0x00000002;
            const uint stgmShareExclusive = 0x00000010;
            const uint stgfMtDocfile = 5;

            Guid iid = new Guid("0000000B-0000-0000-C000-000000000046");
            int hr = StgCreateStorageEx(
                path,
                stgmCreate | stgmReadWrite | stgmShareExclusive,
                stgfMtDocfile,
                0,
                IntPtr.Zero,
                IntPtr.Zero,
                ref iid,
                out object? rootObj);
            if (hr != 0 || rootObj is not IStorage rootStg)
            {
                throw new IOException($"StgCreateStorageEx failed (0x{hr:X8}).");
            }

            var subStorages = new Dictionary<string, IStorage>(StringComparer.Ordinal);
            try
            {
                foreach (var kvp in streams)
                {
                    string[] parts = kvp.Key.Split('/');
                    IStorage parent = rootStg;
                    for (int i = 0; i < parts.Length - 1; i++)
                    {
                        string subKey = string.Join("/", parts.Take(i + 1));
                        if (!subStorages.TryGetValue(subKey, out var subStg))
                        {
                            int subHr = parent.CreateStorage(
                                parts[i],
                                stgmCreate | stgmReadWrite | stgmShareExclusive,
                                0,
                                0,
                                out subStg);
                            if (subHr != 0) Marshal.ThrowExceptionForHR(subHr);
                            subStorages[subKey] = subStg;
                        }
                        parent = subStg;
                    }

                    int stHr = parent.CreateStream(
                        parts[parts.Length - 1],
                        stgmCreate | stgmReadWrite | stgmShareExclusive,
                        0,
                        0,
                        out IStream stream);
                    if (stHr != 0) Marshal.ThrowExceptionForHR(stHr);

                    try
                    {
                        byte[] data = kvp.Value;
                        if (data.Length > 0)
                        {
                            IntPtr writtenPtr = Marshal.AllocHGlobal(sizeof(int));
                            try
                            {
                                stream.Write(data, data.Length, writtenPtr);
                            }
                            finally
                            {
                                Marshal.FreeHGlobal(writtenPtr);
                            }
                        }
                        stream.Commit(0);
                    }
                    finally
                    {
                        ReleaseCom(stream);
                    }
                }

                foreach (var sub in subStorages.Values)
                {
                    sub.Commit(0);
                }
                rootStg.Commit(0);
            }
            finally
            {
                foreach (var sub in subStorages.Values)
                {
                    ReleaseCom(sub);
                }
                ReleaseCom(rootStg);
            }
        }

        private static void ReleaseCom(object? comObj)
        {
#if NET5_0_OR_GREATER
            if (!OperatingSystem.IsWindows()) return;
#endif
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try
                {
                    Marshal.FinalReleaseComObject(comObj);
                }
                catch
                {
                    // Ignore already-released RCW
                }
            }
        }

        [DllImport("ole32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int StgCreateStorageEx(
            string pwcsName,
            uint grfMode,
            uint stgfmt,
            uint grfAttrs,
            IntPtr pStgOptions,
            IntPtr pSecurityDescriptor,
            [In] ref Guid riid,
            [MarshalAs(UnmanagedType.IUnknown)] out object? ppObjectOpen);

        [ComImport]
        [Guid("0000000B-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IStorage
        {
            [PreserveSig]
            int CreateStream(string pwcsName, uint grfMode, uint reserved1, uint reserved2, out IStream ppstm);
            [PreserveSig]
            int OpenStream(string pwcsName, IntPtr reserved1, uint grfMode, uint reserved2, out IStream ppstm);
            [PreserveSig]
            int CreateStorage(string pwcsName, uint grfMode, uint reserved1, uint reserved2, out IStorage ppstg);
            [PreserveSig]
            int OpenStorage(string pwcsName, IStorage? pstgPriority, uint grfMode, IntPtr snbExclude, uint reserved, out IStorage ppstg);
            [PreserveSig]
            int CopyTo(uint ciidExclude, IntPtr rgiidExclude, IntPtr snbExclude, IStorage pstgDest);
            [PreserveSig]
            int MoveElementTo(string pwcsName, IStorage pstgDest, string pwcsNewName, uint grfFlags);
            [PreserveSig]
            int Commit(uint grfCommitFlags);
            [PreserveSig]
            int Revert();
            [PreserveSig]
            int EnumElements(uint reserved1, IntPtr reserved2, uint reserved3, out IntPtr ppenum);
            [PreserveSig]
            int DestroyElement(string pwcsName);
            [PreserveSig]
            int RenameElement(string pwcsOldName, string pwcsNewName);
            [PreserveSig]
            int SetElementTimes(string pwcsName, IntPtr pctime, IntPtr patime, IntPtr pmtime);
            [PreserveSig]
            int SetClass(ref Guid clsid);
            [PreserveSig]
            int SetStateBits(uint grfStateBits, uint grfMask);
            [PreserveSig]
            int Stat(out STATSTG pstatstg, uint grfStatFlag);
        }

        private sealed class SyncProgress : IProgress<PatchProgress>
        {
            private readonly Action<PatchProgress> _handler;
            public SyncProgress(Action<PatchProgress> handler) => _handler = handler;
            public void Report(PatchProgress value) => _handler(value);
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
            string d = Path.Combine(Path.GetTempPath(), "rvt_env_adler_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }

        private static void TryDeleteDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup races
            }
        }
    }
}
