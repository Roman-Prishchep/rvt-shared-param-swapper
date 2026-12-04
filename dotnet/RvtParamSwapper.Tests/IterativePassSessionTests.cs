using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;
using Xunit;
using STATSTG = System.Runtime.InteropServices.ComTypes.STATSTG;

namespace RvtParamSwapper.Tests
{
    public sealed class IterativePassSessionTests
    {
        private const string GuidA = "11111111-aaaa-bbbb-cccc-111111111111";
        private const string GuidB = "22222222-aaaa-bbbb-cccc-222222222222";
        private const string GuidC = "33333333-aaaa-bbbb-cccc-333333333333";
        private const string GuidD = "44444444-aaaa-bbbb-cccc-444444444444";
        private const string GuidE = "55555555-aaaa-bbbb-cccc-555555555555";

        [Fact]
        public void AllocateNextPassDirectoryStartsAtPass01AndIncrementsSequentially()
        {
            string tempDir = CreateTempDir();
            try
            {
                string nonExistentBase = Path.Combine(tempDir, "FreshOutput");
                var (p1, dir1) = BatchRunner.AllocateNextPassDirectory(nonExistentBase);
                Assert.Equal(1, p1);
                Assert.Equal(Path.Combine(nonExistentBase, "Pass_01"), dir1);
                Assert.False(Directory.Exists(nonExistentBase));

                Directory.CreateDirectory(dir1);
                var (p2, dir2) = BatchRunner.AllocateNextPassDirectory(nonExistentBase);
                Assert.Equal(2, p2);
                Assert.Equal(Path.Combine(nonExistentBase, "Pass_02"), dir2);

                Directory.CreateDirectory(Path.Combine(nonExistentBase, "Pass_03"));
                Directory.CreateDirectory(Path.Combine(nonExistentBase, "Pass_abc"));
                Directory.CreateDirectory(Path.Combine(nonExistentBase, "other"));
                var (p4, dir4) = BatchRunner.AllocateNextPassDirectory(nonExistentBase);
                Assert.Equal(4, p4);
                Assert.Equal(Path.Combine(nonExistentBase, "Pass_04"), dir4);

                Directory.CreateDirectory(Path.Combine(nonExistentBase, "Pass_09"));
                var (p10, dir10) = BatchRunner.AllocateNextPassDirectory(nonExistentBase);
                Assert.Equal(10, p10);
                Assert.Equal(Path.Combine(nonExistentBase, "Pass_10"), dir10);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void TwoSequentialPassesAccumulateChangesInPass01AndPass02WithoutTouchingOriginal()
        {
            string tempDir = CreateTempDir();
            try
            {
                string srcPath = Path.Combine(tempDir, "Model.rvt");
                string outBase = Path.Combine(tempDir, "Output");

                CreateSyntheticModelWithTwoParams(srcPath, GuidA, "OldParam_A", GuidB, "OldParam_B");
                string origHash = ComputeFileSha256(srcPath);

                var session = new IterativePassSession();
                Assert.True(session.AddOriginal(srcPath));
                Assert.False(session.AddOriginal(srcPath));

                // Pass 1: OldParam_A -> NewParam_A
                var (pass1Num, pass1Dir) = BatchRunner.AllocateNextPassDirectory(outBase);
                Assert.Equal(1, pass1Num);
                var inputs1 = session.BuildBatchInputs(pass1Dir, null, out var missing1);
                Assert.Empty(missing1);
                Assert.Single(inputs1);
                Assert.Equal(Path.GetFullPath(srcPath), inputs1[0].SourcePath);

                var spec1 = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry
                        {
                            OldGuid = GuidA,
                            NewGuid = GuidC,
                            OldName = "OldParam_A",
                            NewName = "NewParam_A",
                            PatchName = true
                        }
                    }
                };

                var rep1 = BatchRunner.Run(inputs1, pass1Dir, spec1, new PatchOptions { PatchVariableLengthNames = true });
                Assert.Equal(1, rep1.PatchedCount);
                string pass1Model = Path.Combine(pass1Dir, "Model.rvt");
                Assert.True(File.Exists(pass1Model));
                Assert.Contains(GuidC, rep1.Items[0].AppliedNewGuids);

                Assert.True(session.RecordPassResults(rep1, spec1, pass1Num));
                Assert.Equal(1, session.CompletedPassCount);
                Assert.Equal(Path.GetFullPath(pass1Model), session.GetEffectivePath(srcPath));

                Assert.True(session.TryGetProcessedInfo(GuidC, out var infoA1));
                Assert.NotNull(infoA1);
                Assert.Equal(1, infoA1!.LastPassNumber);
                Assert.False(session.TryGetProcessedInfo(GuidB, out _));
                Assert.Equal(origHash, ComputeFileSha256(srcPath));

                var inv1 = RvtParamBinaryInspector.ExtractFromRvt(pass1Model);
                Assert.Contains(inv1.Records, r => r.Guid == GuidC && r.Name == "NewParam_A");
                Assert.Contains(inv1.Records, r => r.Guid == GuidB && r.Name == "OldParam_B");

                // Pass 2: OldParam_B -> NewParam_B (built on top of Pass_01\Model.rvt)
                var (pass2Num, pass2Dir) = BatchRunner.AllocateNextPassDirectory(outBase);
                Assert.Equal(2, pass2Num);
                var inputs2 = session.BuildBatchInputs(pass2Dir, null, out var missing2);
                Assert.Empty(missing2);
                Assert.Single(inputs2);
                Assert.Equal(Path.GetFullPath(pass1Model), inputs2[0].SourcePath);
                Assert.Equal(Path.Combine(pass2Dir, "Model.rvt"), inputs2[0].OutputPath);

                var spec2 = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry
                        {
                            OldGuid = GuidB,
                            NewGuid = GuidD,
                            OldName = "OldParam_B",
                            NewName = "NewParam_B",
                            PatchName = true
                        }
                    }
                };

                var rep2 = BatchRunner.Run(inputs2, pass2Dir, spec2, new PatchOptions { PatchVariableLengthNames = true });
                Assert.Equal(1, rep2.PatchedCount);
                string pass2Model = Path.Combine(pass2Dir, "Model.rvt");
                Assert.True(File.Exists(pass2Model));

                Assert.True(session.RecordPassResults(rep2, spec2, pass2Num));
                Assert.Equal(2, session.CompletedPassCount);

                // Verify Pass_02 has BOTH NewParam_A and NewParam_B plus valid Adler-32
                var inv2 = RvtParamBinaryInspector.ExtractFromRvt(pass2Model);
                Assert.Contains(inv2.Records, r => r.Guid == GuidC && r.Name == "NewParam_A");
                Assert.Contains(inv2.Records, r => r.Guid == GuidD && r.Name == "NewParam_B");

                byte[] part2Raw = OleStreamManager.ReadStream(pass2Model, "Partitions/10");
                DecodedStream dec2 = RevitStreamCodec.DecodeStream("Partitions/10", part2Raw);
                Assert.Equal(2, dec2.Chunks.Count);
                foreach (var chunk in dec2.Chunks)
                {
                    Assert.True(ElementEnvelopeCodec.TryParseChunk(chunk.Payload, out var parsed, revitYear: 2024));
                    Assert.True(parsed.AllAdlerValid);
                }

                // Verify Pass_01 still has NewParam_A + OldParam_B and original is byte-identical
                var inv1After = RvtParamBinaryInspector.ExtractFromRvt(pass1Model);
                Assert.Contains(inv1After.Records, r => r.Guid == GuidC && r.Name == "NewParam_A");
                Assert.Contains(inv1After.Records, r => r.Guid == GuidB && r.Name == "OldParam_B");
                Assert.Equal(origHash, ComputeFileSha256(srcPath));

                // Verify both parameters have markers in session
                Assert.True(session.TryGetProcessedInfo(GuidC, out _));
                Assert.True(session.TryGetProcessedInfo(GuidD, out var infoB2));
                Assert.NotNull(infoB2);
                Assert.Equal(2, infoB2!.LastPassNumber);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void MultiFolderBatchPreservesOriginalRelativePathsAcrossPasses()
        {
            string tempDir = CreateTempDir();
            try
            {
                string srcRoot = Path.Combine(tempDir, "Models");
                string arDir = Path.Combine(srcRoot, "AR");
                string krDir = Path.Combine(srcRoot, "KR");
                Directory.CreateDirectory(arDir);
                Directory.CreateDirectory(krDir);

                string modelA = Path.Combine(arDir, "ModelA.rvt");
                string modelB = Path.Combine(krDir, "ModelB.rvt");
                CreateSyntheticModelWithTwoParams(modelA, GuidA, "Arch_Param", GuidB, "Common_Param");
                CreateSyntheticModelWithTwoParams(modelB, GuidD, "Struct_Param", GuidE, "Other_Param");

                string outBase = Path.Combine(tempDir, "Out");
                var session = new IterativePassSession();
                session.AddOriginal(modelA);
                session.AddOriginal(modelB);

                // Pass 1: patch only ModelA
                var (p1, dir1) = BatchRunner.AllocateNextPassDirectory(outBase);
                var inputs1 = session.BuildBatchInputs(dir1, srcRoot, out _);
                var spec1 = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry
                        {
                            OldGuid = GuidA,
                            NewGuid = GuidC,
                            OldName = "Arch_Param",
                            NewName = "Arch_New",
                            PatchName = true
                        }
                    }
                };

                var rep1 = BatchRunner.Run(inputs1, dir1, spec1, new PatchOptions { SkipMissing = true, PatchVariableLengthNames = true });
                Assert.Equal(1, rep1.PatchedCount);
                Assert.Equal(1, rep1.NoMatchesCount);
                Assert.Equal(BatchFileStatus.Patched, rep1.Items[0].StatusKind);
                Assert.Equal(BatchFileStatus.NoMatches, rep1.Items[1].StatusKind);
                Assert.True(File.Exists(Path.Combine(dir1, "AR", "ModelA.rvt")));

                session.RecordPassResults(rep1, spec1, p1);
                Assert.Equal(Path.Combine(dir1, "AR", "ModelA.rvt"), session.GetEffectivePath(modelA));
                Assert.Equal(Path.GetFullPath(modelB), session.GetEffectivePath(modelB));

                // Pass 2: ModelA reads from Pass_01\AR\ModelA.rvt, ModelB reads from original KR\ModelB.rvt, both preserve relative output paths
                var (_, dir2) = BatchRunner.AllocateNextPassDirectory(outBase);
                var inputs2 = session.BuildBatchInputs(dir2, srcRoot, out var missing2);
                Assert.Empty(missing2);
                Assert.Equal(2, inputs2.Count);

                Assert.Equal(Path.Combine(dir1, "AR", "ModelA.rvt"), inputs2[0].SourcePath);
                Assert.Equal(Path.Combine(dir2, "AR", "ModelA.rvt"), inputs2[0].OutputPath);
                Assert.Equal(Path.GetFullPath(modelB), inputs2[1].SourcePath);
                Assert.Equal(Path.Combine(dir2, "KR", "ModelB.rvt"), inputs2[1].OutputPath);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void RemappedParameterPreservesFullPassHistoryAndMissingWorkingFileIsReported()
        {
            string tempDir = CreateTempDir();
            try
            {
                string srcPath = Path.Combine(tempDir, "Model.rvt");
                string outBase = Path.Combine(tempDir, "Output");
                CreateSyntheticModelWithTwoParams(srcPath, GuidA, "Stage1_Name", GuidB, "Untouched");

                var session = new IterativePassSession();
                session.AddOriginal(srcPath);

                // Pass 1: GuidA -> GuidC
                var (p1, dir1) = BatchRunner.AllocateNextPassDirectory(outBase);
                var inputs1 = session.BuildBatchInputs(dir1, null, out _);
                var spec1 = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry
                        {
                            OldGuid = GuidA,
                            NewGuid = GuidC,
                            OldName = "Stage1_Name",
                            NewName = "Stage2_Name",
                            PatchName = true
                        }
                    }
                };
                var rep1 = BatchRunner.Run(inputs1, dir1, spec1, new PatchOptions { PatchVariableLengthNames = true });
                Assert.True(session.RecordPassResults(rep1, spec1, p1));

                // Pass 2: GuidC -> GuidD
                var (p2, dir2) = BatchRunner.AllocateNextPassDirectory(outBase);
                var inputs2 = session.BuildBatchInputs(dir2, null, out _);
                var spec2 = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry
                        {
                            OldGuid = GuidC,
                            NewGuid = GuidD,
                            OldName = "Stage2_Name",
                            NewName = "Stage3_Name",
                            PatchName = true
                        }
                    }
                };
                var rep2 = BatchRunner.Run(inputs2, dir2, spec2, new PatchOptions { PatchVariableLengthNames = true });
                Assert.True(session.RecordPassResults(rep2, spec2, p2));

                Assert.False(session.TryGetProcessedInfo(GuidA, out _));
                Assert.False(session.TryGetProcessedInfo(GuidC, out _));
                Assert.True(session.TryGetProcessedInfo(GuidD, out var hist));
                Assert.NotNull(hist);
                Assert.Equal(2, hist!.LastPassNumber);
                Assert.Equal(2, hist.HistoryLines.Count);
                Assert.Contains("Pass 1:", hist.HistoryLines[0]);
                Assert.Contains("Pass 2:", hist.HistoryLines[1]);

                // Deleting the latest working file reports it in missingWorkingFiles without silent fallback
                string pass2File = Path.Combine(dir2, "Model.rvt");
                File.Delete(pass2File);
                var (_, dir3) = BatchRunner.AllocateNextPassDirectory(outBase);
                session.BuildBatchInputs(dir3, null, out var missing3);
                Assert.Single(missing3);
                Assert.Equal(Path.GetFullPath(pass2File), missing3[0]);

                // Remove + re-add resets back to original
                Assert.True(session.RemoveOriginal(srcPath));
                Assert.Equal(0, session.CompletedPassCount);
                Assert.False(session.TryGetProcessedInfo(GuidD, out _));

                Assert.True(session.AddOriginal(srcPath));
                Assert.Equal(Path.GetFullPath(srcPath), session.GetEffectivePath(srcPath));
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void ParameterSearchMatcherFindsByPartialNameAndGuidFormatsForProjectAndTarget()
        {
            const string projGuid = "11111111-aaaa-bbbb-cccc-111111111111";
            const string targGuid = "22222222-dddd-eeee-ffff-222222222222";

            // Empty / whitespace always matches
            Assert.True(ParameterSearchMatcher.Matches(null, "P", projGuid, "Text", "Grp", "T", targGuid, "Ready"));
            Assert.True(ParameterSearchMatcher.Matches("   ", "P", projGuid, "Text", "Grp", "T", targGuid, "Ready"));

            // Partial & full names (Latin and Cyrillic, case-insensitive)
            Assert.True(ParameterSearchMatcher.Matches("марк", "ADSK_Марка_Элемента", projGuid, "Text", "Общие", "Corp_Mark", targGuid, "GUID + Name"));
            Assert.True(ParameterSearchMatcher.Matches("CORP_M", "ADSK_Марка_Элемента", projGuid, "Text", "Общие", "Corp_Mark", targGuid, "GUID + Name"));

            // Project GUID in dashed, braced, uppercase, compact 32-hex, and 8-char fragment
            Assert.True(ParameterSearchMatcher.Matches("11111111-aaaa-bbbb", "P", projGuid, "Text", "Grp", "T", targGuid, "Ready"));
            Assert.True(ParameterSearchMatcher.Matches("{11111111-AAAA-BBBB-CCCC-111111111111}", "P", projGuid, "Text", "Grp", "T", targGuid, "Ready"));
            Assert.True(ParameterSearchMatcher.Matches("11111111aaaabbbbcccc111111111111", "P", projGuid, "Text", "Grp", "T", targGuid, "Ready"));
            Assert.True(ParameterSearchMatcher.Matches("aaaabbbb", "P", projGuid, "Text", "Grp", "T", targGuid, "Ready"));

            // Target GUID in braced and compact 32-hex formats
            Assert.True(ParameterSearchMatcher.Matches("{22222222-DDDD-EEEE-FFFF-222222222222}", "P", projGuid, "Text", "Grp", "T", targGuid, "Ready"));
            Assert.True(ParameterSearchMatcher.Matches("22222222ddddeeeeffff222222222222", "P", projGuid, "Text", "Grp", "T", targGuid, "Ready"));
            Assert.True(ParameterSearchMatcher.Matches("dddd-eeee", "P", projGuid, "Text", "Grp", "T", targGuid, "Ready"));

            // Non-matching query
            Assert.False(ParameterSearchMatcher.Matches("NoSuchParamXYZ", "ADSK_Марка", projGuid, "Text", "Общие", "Corp_Mark", targGuid, "Ready"));
            Assert.False(ParameterSearchMatcher.Matches("99999999deadbeef", "ADSK_Марка", projGuid, "Text", "Общие", "Corp_Mark", targGuid, "Ready"));
        }

        [Fact]
        public void ParameterSearchMatcherMatchesCandidateFiltersDropdownByPartialNameGroupAndGuid()
        {
            const string candGuid = "abcdef12-3456-7890-abcd-ef1234567890";

            Assert.True(ParameterSearchMatcher.MatchesCandidate(null, "ADSK_Марка", candGuid, "Общие"));
            Assert.True(ParameterSearchMatcher.MatchesCandidate("", "ADSK_Марка", candGuid, "Общие"));

            // Partial name (Cyrillic & Latin)
            Assert.True(ParameterSearchMatcher.MatchesCandidate("марк", "ADSK_Марка", candGuid, "Общие"));
            Assert.True(ParameterSearchMatcher.MatchesCandidate("adsk_", "ADSK_Марка", candGuid, "Общие"));

            // Group name
            Assert.True(ParameterSearchMatcher.MatchesCandidate("общ", "ADSK_Марка", candGuid, "Общие"));

            // GUID formats: dashed, braced, compact 32-hex, partial hex
            Assert.True(ParameterSearchMatcher.MatchesCandidate("abcdef12-3456", "ADSK_Марка", candGuid, "Общие"));
            Assert.True(ParameterSearchMatcher.MatchesCandidate("{ABCDEF12-3456-7890-ABCD-EF1234567890}", "ADSK_Марка", candGuid, "Общие"));
            Assert.True(ParameterSearchMatcher.MatchesCandidate("abcdef1234567890abcdef1234567890", "ADSK_Марка", candGuid, "Общие"));
            Assert.True(ParameterSearchMatcher.MatchesCandidate("34567890", "ADSK_Марка", candGuid, "Общие"));

            // Non-matching
            Assert.False(ParameterSearchMatcher.MatchesCandidate("Elevation", "ADSK_Марка", candGuid, "Общие"));
            Assert.False(ParameterSearchMatcher.MatchesCandidate("0000ffff", "ADSK_Марка", candGuid, "Общие"));
        }

        #region Synthetic OLE2 Model Builders

        private static void CreateSyntheticModelWithTwoParams(
            string path,
            string guid1,
            string name1,
            string guid2,
            string name2)
        {
            byte[] body1 = BuildSyntheticR24SharedParamBody(5001UL, guid1, name1, "Desc 1", 0x02A0);
            byte[] body2 = BuildSyntheticR24SharedParamBody(5002UL, guid2, name2, "Desc 2", 0x02A0);
            byte[] chunk0 = ElementEnvelopeCodec.RebuildEnvelope(5001UL, body1, computeAdler32: true, is32BitElementId: false);
            byte[] chunk1 = ElementEnvelopeCodec.RebuildEnvelope(5002UL, body2, computeAdler32: true, is32BitElementId: false);

            byte[] partStream = BuildR24PartitionStream((0x66u, chunk0), (0x66u, chunk1));
            byte[] globalLatest = Concat(
                GuidBinaryUtils.GuidToBytesLe(guid1),
                GuidBinaryUtils.GuidToBytesLe(guid2));

            var streams = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["BasicFileInfo"] = Encoding.Unicode.GetBytes("Format: 2024\r\nWorksharing: Not enabled\r\n"),
                ["Global/Latest"] = CrcioEccCodec.Compute(globalLatest),
                ["Partitions/10"] = partStream
            };

            WriteOle2Container(path, streams);
        }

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

            WU32(0x0BC0u);
            W(new byte[30]);
            WU32(1u);
            W(BitConverter.GetBytes(eid));
            W(Enumerable.Repeat((byte)0xFF, 48).ToArray());
            W(Enumerable.Repeat((byte)0xFF, 8).ToArray());
            W(new byte[3]);

            byte[] descU16 = Encoding.Unicode.GetBytes(description);
            WU32((uint)(descU16.Length / 2));
            W(descU16);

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
                WriteUInt16LE(hdr, 6, 0x0E7C);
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

        private static string ComputeFileSha256(string path)
        {
            using var sha = SHA256.Create();
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", string.Empty).ToLowerInvariant();
        }

        private static string CreateTempDir()
        {
            string d = Path.Combine(Path.GetTempPath(), "rvt_iter_pass_" + Guid.NewGuid().ToString("N"));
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

        #endregion
    }
}
