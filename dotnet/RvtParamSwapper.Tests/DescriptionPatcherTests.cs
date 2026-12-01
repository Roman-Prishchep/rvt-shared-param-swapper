using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;
using Xunit;

namespace RvtParamSwapper.Tests
{
    public sealed class DescriptionPatcherTests
    {
        private const string GuidA = "11111111-aaaa-bbbb-cccc-111111111111";
        private const string GuidB = "22222222-aaaa-bbbb-cccc-222222222222";
        private const string GuidC = "33333333-aaaa-bbbb-cccc-333333333333";

        [Fact]
        public void ExtractsEmptyDescriptionsFromLocalSyntheticModel()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt"))
            {
                return;
            }

            BinaryParamInventory invB = RvtParamBinaryInspector.ExtractFromRvt(modelB);
            var recB = Assert.Single(invB.ActiveRecords());
            Assert.Equal("TestParam_B", recB.Name);
            Assert.Equal(string.Empty, recB.Description);
        }

        [Fact]
        public void SyncDescriptionsSupportsFullLifecycleIdempotencyEmptyGuardAndGlobalLatestPreservation()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt"))
            {
                return;
            }
            string tempDir = CreateTempDir();

            try
            {
                string fopFilled = Path.Combine(tempDir, "sp_filled.txt");
                WriteFop(fopFilled,
                    (GuidB, "TestParam_B", "LENGTH", "\u041F\u0435\u0440\u0432\u0438\u0447\u043D\u043E\u0435 \u043E\u043F\u0438\u0441\u0430\u043D\u0438\u0435 / Initial Tooltip 123"),
                    (GuidA, "TestParam_A", "LENGTH", "SHOULD_NOT_TOUCH_INACTIVE"));

                // 1. empty -> filled (Cyrillic + Latin growth)
                string step1Out = Path.Combine(tempDir, "modelB_desc1.rvt");
                DescriptionSyncReport rep1 = RvtGuidPatcher.SyncDescriptionsFromFop(modelB, step1Out, fopFilled);
                Assert.Equal("UPDATED", rep1.Status);
                Assert.True(rep1.Verified);
                Assert.Equal(1, rep1.UpdatedCount);
                Assert.Equal(rep1.GlobalLatestSha256Before, rep1.GlobalLatestSha256After);
                Assert.Equal(
                    OleStreamManager.ReadStream(modelB, "Global/Latest"),
                    OleStreamManager.ReadStream(step1Out, "Global/Latest"));
                // Inactive eid=2823 in Partitions/6 MUST stay untouched!
                Assert.Equal(
                    OleStreamManager.ReadStream(modelB, "Partitions/6"),
                    OleStreamManager.ReadStream(step1Out, "Partitions/6"));

                BinaryParamInventory inv1 = RvtParamBinaryInspector.ExtractFromRvt(step1Out);
                var rec1 = Assert.Single(inv1.ActiveRecords());
                Assert.Equal("\u041F\u0435\u0440\u0432\u0438\u0447\u043D\u043E\u0435 \u043E\u043F\u0438\u0441\u0430\u043D\u0438\u0435 / Initial Tooltip 123", rec1.Description);
                Assert.Equal(GuidB, rec1.Guid);
                Assert.Equal("TestParam_B", rec1.Name);

                // 2. Idempotency: re-running with the same SP file reports NO_CHANGES (0 edits)
                string step2Out = Path.Combine(tempDir, "modelB_desc_idem.rvt");
                DescriptionSyncReport repIdem = RvtGuidPatcher.SyncDescriptionsFromFop(step1Out, step2Out, fopFilled);
                Assert.Equal("NO_CHANGES", repIdem.Status);
                Assert.Equal(0, repIdem.UpdatedCount);
                Assert.Equal(1, repIdem.NoChangeCount);
                Assert.Empty(repIdem.ModifiedStreams);

                // 3. filled -> updated (shrink length)
                string fopUpdated = Path.Combine(tempDir, "fop_updated.txt");
                WriteFop(fopUpdated, (GuidB, "TestParam_B", "LENGTH", "Коротко 456"));
                string step3Out = Path.Combine(tempDir, "modelB_desc2.rvt");
                DescriptionSyncReport rep2 = RvtGuidPatcher.SyncDescriptionsFromFop(step1Out, step3Out, fopUpdated);
                Assert.Equal("UPDATED", rep2.Status);
                Assert.True(rep2.Verified);
                Assert.Equal(1, rep2.UpdatedCount);
                Assert.Equal(rep2.GlobalLatestSha256Before, rep2.GlobalLatestSha256After);

                BinaryParamInventory inv2 = RvtParamBinaryInspector.ExtractFromRvt(step3Out);
                Assert.Equal("Коротко 456", Assert.Single(inv2.ActiveRecords()).Description);

                // 4. overwriteWithEmpty = false preserves existing non-empty description
                string fopEmpty = Path.Combine(tempDir, "fop_empty.txt");
                WriteFop(fopEmpty, (GuidB, "TestParam_B", "LENGTH", ""));
                string step4Guarded = Path.Combine(tempDir, "modelB_desc_guard.rvt");
                DescriptionSyncReport repGuard = RvtGuidPatcher.SyncDescriptionsFromFop(
                    step3Out,
                    step4Guarded,
                    fopEmpty,
                    new DescriptionSyncOptions { OverwriteWithEmpty = false });
                Assert.Equal("NO_CHANGES", repGuard.Status);
                Assert.Equal(0, repGuard.UpdatedCount);
                Assert.Equal(1, repGuard.SkippedEmptyGuardCount);
                Assert.Equal("Коротко 456", Assert.Single(RvtParamBinaryInspector.ExtractFromRvt(step4Guarded).ActiveRecords()).Description);

                // 5. overwriteWithEmpty = true clears back to empty
                string step5Cleared = Path.Combine(tempDir, "modelB_desc_cleared.rvt");
                DescriptionSyncReport repClear = RvtGuidPatcher.SyncDescriptionsFromFop(
                    step3Out,
                    step5Cleared,
                    fopEmpty,
                    new DescriptionSyncOptions { OverwriteWithEmpty = true });
                Assert.Equal("UPDATED", repClear.Status);
                Assert.Equal(1, repClear.UpdatedCount);
                Assert.Equal(string.Empty, Assert.Single(RvtParamBinaryInspector.ExtractFromRvt(step5Cleared).ActiveRecords()).Description);

                // 6. BatchRunner.RunSyncDescriptions across folder
                string batchInDir = Path.Combine(tempDir, "batch_in");
                string batchOutDir = Path.Combine(tempDir, "batch_out");
                Directory.CreateDirectory(batchInDir);
                File.Copy(modelB, Path.Combine(batchInDir, "Model1.rvt"), true);
                File.Copy(step1Out, Path.Combine(batchInDir, "Model2_already.rvt"), true);

                BatchReport batchRep = BatchRunner.RunSyncDescriptions(
                    BatchRunner.DiscoverFiles(batchInDir),
                    batchOutDir,
                    fopFilled);
                Assert.Equal(2, batchRep.TotalFiles);
                Assert.Equal(1, batchRep.PatchedCount);
                Assert.Contains(batchRep.Items, i => i.Status == "NO_CHANGES");
                Assert.Contains(batchRep.Items, i => i.Status == "PATCHED" && i.DescriptionsUpdated == 1);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void CombinedPatchUpdatesGuidNameAndDescriptionInSingleEnvelopePass()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt"))
            {
                return;
            }
            string tempDir = CreateTempDir();

            try
            {
                string fopCombo = Path.Combine(tempDir, "fop_combo.txt");
                const string comboDesc = "Обновлено одновременно с GUID и именем / Combined tooltip 789";
                WriteFop(fopCombo, (GuidC, "TestParam_VeryLongName_C", "LENGTH", comboDesc));

                var mapping = new MappingSpec
                {
                    TargetFopPath = fopCombo,
                    Options = new MappingOptions { UpdateDescriptions = true },
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry
                        {
                            OldGuid = GuidB,
                            NewGuid = GuidC,
                            OldName = "TestParam_B",
                            NewName = "TestParam_VeryLongName_C"
                        }
                    }
                };

                string outCombo = Path.Combine(tempDir, "modelB_combo.rvt");
                PatchReport rep = RvtGuidPatcher.Patch(
                    modelB,
                    outCombo,
                    mapping,
                    new PatchOptions
                    {
                        FopPath = fopCombo,
                        PatchVariableLengthNames = true,
                        UpdateDescriptions = true
                    });

                Assert.True(rep.Verified);
                Assert.True(rep.UpdateDescriptions);
                Assert.Equal(1, rep.DescriptionsUpdated);
                Assert.Equal(1, rep.EnvelopesUpdated);
                Assert.Equal(5, rep.TotalReplacements); // 2 bytes_le + 1 rls + 1 var_name + 1 description

                // Verify extracted fields + full ECC + Adler32 integrity
                BinaryParamInventory inv = RvtParamBinaryInspector.ExtractFromRvt(outCombo);
                var swapped = Assert.Single(inv.ActiveRecords());
                Assert.Equal(GuidC, swapped.Guid);
                Assert.Equal("TestParam_VeryLongName_C", swapped.Name);
                Assert.Equal(comboDesc, swapped.Description);
                Assert.Equal(7246L, swapped.ElementId);

                DecodedStream p7Dec = RevitStreamCodec.DecodeStream("Partitions/7", OleStreamManager.ReadStream(outCombo, "Partitions/7"));
                Assert.True(p7Dec.HadEcc);
                foreach (var ch in p7Dec.Chunks)
                {
                    if (ch.Flags == 0x66u && ElementEnvelopeCodec.TryParseChunk(ch.Payload, out var parsed))
                    {
                        Assert.All(parsed.Envelopes, e => Assert.True(e.HasValidAdler32));
                    }
                }
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        private static void WriteFop(string path, params (string Guid, string Name, string DataType, string Description)[] rows)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Temp test SP file");
            sb.AppendLine("*META\tVERSION\tMINVERSION");
            sb.AppendLine("META\t2\t1");
            sb.AppendLine("*GROUP\tID\tNAME");
            sb.AppendLine("GROUP\t1\tTest");
            sb.AppendLine("*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE");
            foreach (var r in rows)
            {
                sb.AppendLine($"PARAM\t{r.Guid}\t{r.Name}\t{r.DataType}\t\t1\t1\t{r.Description}\t1\t0");
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private static string CreateTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "RvtParamSwapperDescTests", Guid.NewGuid().ToString("N"));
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
                // Ignore cleanup lock
            }
        }
    }
}
