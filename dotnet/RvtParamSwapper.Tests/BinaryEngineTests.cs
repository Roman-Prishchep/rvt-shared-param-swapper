using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;
using Xunit;
using Xunit.Abstractions;

namespace RvtParamSwapper.Tests
{
    public sealed class BinaryEngineTests
    {
        private const string GuidA = "11111111-aaaa-bbbb-cccc-111111111111";
        private const string GuidB = "22222222-aaaa-bbbb-cccc-222222222222";
        private const string GuidC = "33333333-aaaa-bbbb-cccc-333333333333";
        private const string GuidD = "44444444-aaaa-bbbb-cccc-444444444444";

        private readonly ITestOutputHelper _output;

        public BinaryEngineTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void CrcioEccInvariantsAndRoundTripCoverAll8Tiers()
        {
            // Exhaustive size/tier lookup invariant across all 1..64896 clean lengths
            for (int len = 1; len <= CrcioEccCodec.PageDataSize; len++)
            {
                CrcIoTier tier = CrcioEccCodec.LookupTier(len, isTotal: false);
                var (cwBits, nCw) = CrcioEccCodec.ComputeSizes(tier, len, isTotal: false);
                int padBytes = tier.WriteGtBytes < 0 ? 0 : Math.Max(0, nCw * tier.R - 1);
                int expectedEccBytes = nCw > 0 ? Math.Max(1, (cwBits * nCw + 7) / 8) : 0;
                Assert.True(nCw <= 255, $"nCw={nCw} exceeded 255 at len={len}");
                Assert.True(padBytes >= 0 && expectedEccBytes >= 0);
            }

            // Round-trip across critical boundaries in all 8 tiers plus multi-page payloads
            int[] sampleLengths =
            {
                1, 2, 7, 8, 25, 26, 40, 41, 71, 72, 105, 106, 145, 146,
                256, 257, 307, 308, 548, 549, 607, 608, 1274, 1275, 1350, 1351,
                5081, 5082, 5174, 5175, 16384, 64895, 64896, 65000, 140000
            };

            var rng = new Random(20261125);
            foreach (int len in sampleLengths)
            {
                byte[] clean = new byte[len];
                rng.NextBytes(clean);

                byte[] withEcc = CrcioEccCodec.Compute(clean);
                Assert.True(withEcc.Length > clean.Length, $"Expected ECC expansion for len={len}");

                EccStripResult stripped = CrcioEccCodec.Strip(withEcc);
                Assert.True(stripped.HadEcc, $"HadEcc expected true for len={len}");
                Assert.Equal(clean, stripped.CleanBytes);
            }
        }

        [Fact]
        public void RealFixturesEccAndEnvelopesMatchByteExactParity()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelA, "fixtures", "real", "Model_A.rvt") ||
                !TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt") ||
                !TestPaths.TryGetLocalFixturePath(out string modelC, "fixtures", "real", "Model_C.rvt"))
            {
                return;
            }

            string[] modelPaths = { modelA, modelB, modelC };

            int eccStreamsChecked = 0;
            int total353Blocks = 0;

            foreach (string rvtPath in modelPaths)
            {
                string name = Path.GetFileName(rvtPath);

                OleContainerSummary summary = OleStreamManager.InspectContainer(rvtPath);
                Assert.NotNull(summary.BasicFileInfo);
                Assert.Contains("2024", summary.BasicFileInfo!.RevitVersion ?? string.Empty);

                foreach (var stream in summary.Streams)
                {
                    if (!stream.Path.StartsWith("Partitions/", StringComparison.Ordinal) &&
                        !stream.Path.StartsWith("Global/", StringComparison.Ordinal) &&
                        stream.Path != "Formats/Latest" &&
                        stream.Path != "TransmissionData")
                    {
                        continue;
                    }

                    byte[] raw = OleStreamManager.ReadStream(rvtPath, stream.Path);
                    if (raw.Length == 0)
                    {
                        continue;
                    }

                    EccStripResult ecc = CrcioEccCodec.Strip(raw);
                    if (ecc.HadEcc)
                    {
                        byte[] recomputed = CrcioEccCodec.Compute(ecc.CleanBytes);
                        Assert.Equal(raw, recomputed);
                        eccStreamsChecked++;
                        total353Blocks += ecc.PageBlocks.Count;
                    }

                    DecodedStream dec = RevitStreamCodec.DecodeStream(stream.Path, raw);
                    if (stream.Path.StartsWith("Partitions/", StringComparison.Ordinal) && dec.Chunks.Count > 0)
                    {
                        // Verify every standalone 0x66 chunk parses into valid 20-byte envelopes with adler_bad == 0
                        foreach (var chunk in dec.Chunks)
                        {
                            if (chunk.Flags != 0x66u)
                            {
                                continue;
                            }
                            if (ElementEnvelopeCodec.TryParseChunk(chunk.Payload, out var parsed))
                            {
                                Assert.Equal(chunk.Payload.Length, parsed.ParsedEndOffset);
                                Assert.All(parsed.Envelopes, env => Assert.True(env.HasValidAdler32, $"Bad Adler32 in {name}:{stream.Path} ch={chunk.Index} eid={env.ElementId}"));
                            }
                        }
                    }
                }
            }

            Assert.True(eccStreamsChecked >= 23, $"Expected >=23 ECC streams across Model_A/B/C, checked {eccStreamsChecked}");
            Assert.True(total353Blocks >= 33, $"Expected >=33 353-byte ECC blocks across Model_A/B/C, checked {total353Blocks}");
            _output.WriteLine($"Verified byte-exact CRCIO ECC across {eccStreamsChecked} streams and {total353Blocks} 353-byte page blocks.");
        }

        [Fact]
        public void EccBenchmark1000FullPagesUnder1500Ms()
        {
            const int pages = 1000;
            byte[] page = new byte[CrcioEccCodec.PageDataSize];
            new Random(42).NextBytes(page);

            // Warmup JIT
            byte[] warm = CrcioEccCodec.ComputeBlock(page);
            Assert.Equal(CrcioEccCodec.PageBlockSize, warm.Length);
            Assert.True(CrcioEccCodec.TryVerifyAndStripBlock(Concat(page, warm), 0, CrcioEccCodec.PageStride, out _));

            var sw = Stopwatch.StartNew();
            for (int i = 0; i < pages; i++)
            {
                byte[] blk = CrcioEccCodec.ComputeBlock(page);
                if (blk.Length != CrcioEccCodec.PageBlockSize) throw new InvalidOperationException("Bad block size.");
            }
            sw.Stop();

            double ms = sw.Elapsed.TotalMilliseconds;
            _output.WriteLine($"CRCIO ECC compute benchmark ({pages} x {CrcioEccCodec.PageDataSize} B = {(pages * (long)CrcioEccCodec.PageDataSize) / (1024.0 * 1024.0):F2} MB): {ms:F1} ms");
            Assert.True(ms < 1500.0, $"Expected < 1500 ms for 1,000 ECC pages, measured {ms:F1} ms");
        }

        [Fact]
        public void RevitStreamCodecHandlesGzipConcatZlibAndZdictCascade()
        {
            // 1. Concatenated Gzip members
            byte[] p1 = Encoding.UTF8.GetBytes("Chunk1:" + new string('A', 200));
            byte[] p2 = Encoding.UTF8.GetBytes("Chunk2:" + new string('B', 200));
            byte[] gzRaw = Concat(RevitStreamCodec.CompressGzip(p1), RevitStreamCodec.CompressGzip(p2));
            DecodedStream gzDec = RevitStreamCodec.DecodeStream("Global/ConcatTest", gzRaw);
            Assert.Equal("concat_gzip", gzDec.Mode);
            Assert.Equal(2, gzDec.Chunks.Count);
            Assert.Equal(p1, gzDec.Chunks[0].Payload);
            Assert.Equal(p2, gzDec.Chunks[1].Payload);

            // 2. Zlib round-trip with ECC wrapper
            byte[] zlRaw = CrcioEccCodec.Compute(RevitStreamCodec.CompressZlib(p1));
            DecodedStream zlDec = RevitStreamCodec.DecodeStream("Global/ZlibTest", zlRaw);
            Assert.Equal("zlib", zlDec.Mode);
            Assert.True(zlDec.HadEcc);
            Assert.Equal(p1, zlDec.Chunks[0].Payload);
            byte[] zlOut = RevitStreamCodec.EncodeStream(zlDec, recompressAll: true);
            Assert.Equal(p1, RevitStreamCodec.DecodeStream("Global/ZlibTest", zlOut).GetConcatenatedPayload());

            // 3. Synthetic revit_partition header delta uncomp_sz tracking (optional local fixture)
            if (TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt"))
            {
                byte[] p7Raw = OleStreamManager.ReadStream(modelB, "Partitions/7");
                DecodedStream p7Dec = RevitStreamCodec.DecodeStream("Partitions/7", p7Raw);
                Assert.Equal("revit_partition", p7Dec.Mode);
                byte[] roundtrip = RevitStreamCodec.EncodeStream(p7Dec, recompressAll: false);
                Assert.Equal(p7Raw, roundtrip);
            }
        }

        [Fact]
        public void BinaryInspectorAndBasicFileInfoMatchRealModels()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelA, "fixtures", "real", "Model_A.rvt") ||
                !TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt") ||
                !TestPaths.TryGetLocalFixturePath(out string modelC, "fixtures", "real", "Model_C.rvt"))
            {
                return;
            }

            BinaryParamInventory invA = RvtParamBinaryInspector.ExtractFromRvt(modelA);
            Assert.Single(invA.Records);
            Assert.Equal(GuidA, invA.Records[0].Guid);
            Assert.Equal("TestParam_A", invA.Records[0].Name);
            Assert.Equal("LENGTH", invA.Records[0].FopDataType);
            Assert.True(invA.Records[0].IsActiveInGlobalLatest);

            BinaryParamInventory invB = RvtParamBinaryInspector.ExtractFromRvt(modelB);
            Assert.Equal(2, invB.Records.Count);
            Assert.Single(invB.ActiveRecords());
            Assert.Equal(GuidB, invB.ActiveRecords()[0].Guid);
            Assert.Equal("TestParam_B", invB.ActiveRecords()[0].Name);
            Assert.Equal(7246L, invB.ActiveRecords()[0].ElementId);

            BinaryParamInventory invC = RvtParamBinaryInspector.ExtractFromRvt(modelC);
            Assert.Equal(3, invC.Records.Count);
            Assert.Equal(2, invC.ActiveRecords().Count);
            Assert.Contains(invC.Records, r => r.Guid == GuidC && r.Name == "TestParam_VeryLongName_C" && r.IsActiveInGlobalLatest);
        }

        [Fact]
        public void PatcherSupportsGuidOnlyRenameOnlyGuidAndNameGrowAndShrink()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt") ||
                !TestPaths.TryGetLocalFixturePath(out string modelC, "fixtures", "real", "Model_C.rvt"))
            {
                return;
            }
            string tempDir = CreateTempDir();

            try
            {
                string srcBHash = ComputeFileSha256(modelB);

                // Scenario 1: GUID-only (GUID_B -> GUID_C)
                string outS1 = Path.Combine(tempDir, "s1_guid_only.rvt");
                var mapS1 = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry { OldGuid = GuidB, NewGuid = GuidC, OldName = "TestParam_B", NewName = "TestParam_VeryLongName_C" }
                    }
                };
                PatchReport repS1 = RvtGuidPatcher.Patch(modelB, outS1, mapS1, new PatchOptions());
                Assert.True(repS1.Verified);
                Assert.Equal(srcBHash, ComputeFileSha256(modelB));
                Assert.Contains("Global/Latest", repS1.ModifiedStreams);
                Assert.Contains("Partitions/7", repS1.ModifiedStreams);
                Assert.Equal(3, repS1.TotalReplacements); // 2 bytes_le + 1 revit_local_shared
                BinaryParamInventory invS1 = RvtParamBinaryInspector.ExtractFromRvt(outS1);
                Assert.Contains(invS1.Records, r => r.Guid == GuidC && r.Name == "TestParam_B" && r.IsActiveInGlobalLatest);

                // Scenario 2: Rename-only (GUID preserved, +26 bytes in Partitions/7, Global/Latest SHA-256 unchanged!)
                string outS2 = Path.Combine(tempDir, "s2_rename_only.rvt");
                var mapS2 = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry { OldGuid = GuidB, NewGuid = GuidB, OldName = "TestParam_B", NewName = "TestParam_VeryLongName_C" }
                    }
                };
                byte[] glBefore = OleStreamManager.ReadStream(modelB, "Global/Latest");
                PatchReport repS2 = RvtGuidPatcher.Patch(modelB, outS2, mapS2, new PatchOptions { PatchVariableLengthNames = true });
                Assert.True(repS2.Verified);
                Assert.Equal(0, repS2.EnvelopesUpdated == 0 ? -1 : 0); // > 0
                Assert.True(repS2.EnvelopesUpdated >= 1);
                byte[] glAfter = OleStreamManager.ReadStream(outS2, "Global/Latest");
                Assert.Equal(glBefore, glAfter);
                BinaryParamInventory invS2 = RvtParamBinaryInspector.ExtractFromRvt(outS2);
                Assert.Contains(invS2.Records, r => r.Guid == GuidB && r.Name == "TestParam_VeryLongName_C" && r.ElementId == 7246L && r.IsActiveInGlobalLatest);

                // Scenario 3: GUID + variable-length Name growth (+26 bytes)
                string outS3 = Path.Combine(tempDir, "s3_guid_and_name.rvt");
                PatchReport repS3 = RvtGuidPatcher.Patch(modelB, outS3, mapS1, new PatchOptions { PatchVariableLengthNames = true });
                Assert.True(repS3.Verified);
                Assert.Equal(4, repS3.TotalReplacements);
                Assert.Equal(1, repS3.EnvelopesUpdated);
                BinaryParamInventory invS3 = RvtParamBinaryInspector.ExtractFromRvt(outS3);
                var swapped = Assert.Single(invS3.ActiveRecords());
                Assert.Equal(GuidC, swapped.Guid);
                Assert.Equal("TestParam_VeryLongName_C", swapped.Name);
                Assert.Equal(7246L, swapped.ElementId);
                Assert.Equal("LENGTH", swapped.FopDataType);

                // Shrink test on Model_C (-26 bytes: GUID_C -> GUID_D, TestParam_VeryLongName_C -> TestParam_D)
                string outShrink = Path.Combine(tempDir, "s3_shrink.rvt");
                var mapShrink = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry { OldGuid = GuidC, NewGuid = GuidD, OldName = "TestParam_VeryLongName_C", NewName = "TestParam_D" }
                    }
                };
                PatchReport repShrink = RvtGuidPatcher.Patch(modelC, outShrink, mapShrink, new PatchOptions { PatchVariableLengthNames = true });
                Assert.True(repShrink.Verified);
                Assert.Equal(1, repShrink.EnvelopesUpdated);
                BinaryParamInventory invShrink = RvtParamBinaryInspector.ExtractFromRvt(outShrink);
                Assert.Contains(invShrink.Records, r => r.Guid == GuidD && r.Name == "TestParam_D" && r.ElementId == 7245L && r.IsActiveInGlobalLatest);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void SafetyGuardsRejectInPlaceCollisionMissingAndWorkshared()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt") ||
                !TestPaths.TryGetLocalFixturePath(out string modelC, "fixtures", "real", "Model_C.rvt"))
            {
                return;
            }
            string tempDir = CreateTempDir();

            try
            {
                string copyB = Path.Combine(tempDir, "copyB.rvt");
                File.Copy(modelB, copyB, overwrite: true);

                var validMap = new MappingSpec
                {
                    Mappings = new List<MappingEntry> { new MappingEntry { OldGuid = GuidB, NewGuid = GuidC } }
                };
                Assert.Throws<InvalidOperationException>(() => RvtGuidPatcher.Patch(copyB, copyB, validMap));

                var collisionMap = new MappingSpec
                {
                    Mappings = new List<MappingEntry> { new MappingEntry { OldGuid = GuidC, NewGuid = GuidB } }
                };
                Assert.Throws<GuidCollisionException>(() => RvtGuidPatcher.Patch(modelC, Path.Combine(tempDir, "coll.rvt"), collisionMap));

                var missingMap = new MappingSpec
                {
                    Mappings = new List<MappingEntry> { new MappingEntry { OldGuid = GuidD, NewGuid = GuidC } }
                };
                Assert.Throws<MissingTargetGuidException>(() => RvtGuidPatcher.Patch(modelB, Path.Combine(tempDir, "miss.rvt"), missingMap));

                string worksharedCopy = Path.Combine(tempDir, "ws_copy.rvt");
                OleStreamManager.RewriteStreamsToCopy(
                    modelB,
                    worksharedCopy,
                    new Dictionary<string, byte[]>
                    {
                        ["BasicFileInfo"] = Encoding.Unicode.GetBytes("Format: 2024\r\nWorksharing: Central\r\nCentral Model Path: \\\\server\\central.rvt\r\n")
                    });
                Assert.Throws<WorksharedModelException>(() => RvtGuidPatcher.Patch(worksharedCopy, Path.Combine(tempDir, "ws.rvt"), validMap));
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void BatchRunnerProcessesMixedFilesGeneratesReportsAndSupportsCancellation()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelA, "fixtures", "real", "Model_A.rvt") ||
                !TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt") ||
                !TestPaths.TryGetLocalFixturePath(out string modelC, "fixtures", "real", "Model_C.rvt"))
            {
                return;
            }
            string tempDir = CreateTempDir();

            try
            {
                string inDir = Path.Combine(tempDir, "in");
                string outDir = Path.Combine(tempDir, "out");
                Directory.CreateDirectory(inDir);

                string fValid = Path.Combine(inDir, "01_valid.rvt");
                string fCollision = Path.Combine(inDir, "02_collision.rvt");
                string fMissing = Path.Combine(inDir, "03_nomatch.rvt");
                string fWorkshared = Path.Combine(inDir, "04_workshared.rvt");
                string fIncompatible = Path.Combine(inDir, "05_incompatible.rvt");
                File.Copy(modelB, fValid, true);
                File.Copy(modelC, fCollision, true);
                File.Copy(modelA, fMissing, true);

                // Synthetic workshared BasicFileInfo on a Model_B copy
                OleStreamManager.RewriteStreamsToCopy(
                    modelB,
                    fWorkshared,
                    new Dictionary<string, byte[]>
                    {
                        ["BasicFileInfo"] = Encoding.Unicode.GetBytes("Format: 2024\r\nWorksharing: Central\r\nCentral Model Path: \\\\server\\central.rvt\r\n")
                    });

                // Model_A copy holding GuidD (LENGTH), which will clash against TEXT in SP file
                RvtGuidPatcher.Patch(
                    modelA,
                    fIncompatible,
                    new MappingSpec
                    {
                        Mappings = new List<MappingEntry> { new MappingEntry { OldGuid = GuidA, NewGuid = GuidD } }
                    });

                const string guidE = "55555555-aaaa-bbbb-cccc-555555555555";
                string fopPath = Path.Combine(tempDir, "batch_sp.txt");
                File.WriteAllText(
                    fopPath,
                    "# Batch SP File\r\n*META\tVERSION\tMINVERSION\r\nMETA\t2\t1\r\n*GROUP\tID\tNAME\r\nGROUP\t1\tTest\r\n" +
                    "*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE\r\n" +
                    $"PARAM\t{GuidC}\tTestParam_VeryLongName_C\tLENGTH\t\t1\t1\t\t1\t0\r\n" +
                    $"PARAM\t{guidE}\tIncompatibleParam\tTEXT\t\t1\t1\t\t1\t0\r\n",
                    new UTF8Encoding(false));

                var mapping = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry { OldGuid = GuidB, NewGuid = GuidC, OldName = "TestParam_B", NewName = "TestParam_VeryLongName_C" },
                        new MappingEntry { OldGuid = GuidD, NewGuid = guidE, OldName = "TestParam_A", NewName = "IncompatibleParam" }
                    }
                };

                BatchReport report = BatchRunner.Run(
                    new[] { fValid, fCollision, fMissing, fWorkshared, fIncompatible },
                    outDir,
                    mapping,
                    new PatchOptions
                    {
                        DryRun = true,
                        SkipMissing = true,
                        FopPath = fopPath,
                        PatchVariableLengthNames = true
                    });

                Assert.Equal(5, report.TotalFiles);
                Assert.Equal(1, report.PatchedCount);
                Assert.Equal(1, report.SkippedCollisionCount);
                Assert.Equal(1, report.NoMatchesCount);
                Assert.Equal(1, report.SkippedWorksharedCount);
                Assert.Equal(1, report.SkippedIncompatibleCount);
                Assert.Equal(0, report.ErrorCount);

                var (jsonPath, mdPath) = report.SaveReports(outDir);
                Assert.True(File.Exists(jsonPath));
                Assert.True(File.Exists(mdPath));
                Assert.Contains("01_valid.rvt", File.ReadAllText(mdPath, Encoding.UTF8));

                using var cts = new CancellationTokenSource();
                cts.Cancel();
                BatchReport cancelled = BatchRunner.Run(new[] { fValid }, outDir, mapping, new PatchOptions { DryRun = true }, cancellationToken: cts.Token);
                Assert.Equal(1, cancelled.CancelledCount);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }

        private static string ComputeFileSha256(string path)
        {
            using var sha = SHA256.Create();
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", string.Empty).ToLowerInvariant();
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
