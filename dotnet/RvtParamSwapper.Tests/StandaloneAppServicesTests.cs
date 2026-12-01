using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using RvtParamSwapper.App.Services;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;
using Xunit;

namespace RvtParamSwapper.Tests
{
    public sealed class StandaloneAppServicesTests
    {
        private const string GuidA = "11111111-aaaa-bbbb-cccc-111111111111";
        private const string GuidB = "22222222-aaaa-bbbb-cccc-222222222222";
        private const string GuidC = "33333333-aaaa-bbbb-cccc-333333333333";

        [Fact]
        public void RevitIniLocatorSelectsNewestValidVersionAndSupportsUtf16AndUtf8()
        {
            string tempDir = CreateTempDir();
            try
            {
                string fop2024 = Path.Combine(tempDir, "sp_2024.txt");
                string fop2023 = Path.Combine(tempDir, "sp_2023.txt");
                File.WriteAllText(fop2024, "# SP 2024\r\n", new UTF8Encoding(false));
                File.WriteAllText(fop2023, "# SP 2023\r\n", new UTF8Encoding(false));

                // 2025 points to a missing file -> must be ignored in favor of 2024!
                string dir2025 = Path.Combine(tempDir, "Autodesk Revit 2025");
                string dir2024 = Path.Combine(tempDir, "Autodesk Revit 2024");
                string dir2023 = Path.Combine(tempDir, "Autodesk Revit 2023");
                Directory.CreateDirectory(dir2025);
                Directory.CreateDirectory(dir2024);
                Directory.CreateDirectory(dir2023);

                string ini2025 = "[Revit.ini]\r\n[Directories]\r\nSharedParametersFilename=" +
                                 Path.Combine(tempDir, "does_not_exist.txt") + "\r\n";
                string ini2024 = "[Revit.ini]\r\n[DirectoriesRUS]\r\nSharedParametersFilename=wrong.txt\r\n" +
                                 "[Directories]\r\nSharedParametersFilename=\"" + fop2024 + "\"\r\n";
                string ini2023 = "[Directories]\r\nSharedParametersFilename=" + fop2023 + "\r\n";

                File.WriteAllText(Path.Combine(dir2025, "Revit.ini"), ini2025, new UTF8Encoding(false));
                File.WriteAllBytes(
                    Path.Combine(dir2024, "Revit.ini"),
                    new UnicodeEncoding(bigEndian: false, byteOrderMark: true).GetPreamble()
                        .ConcatBytes(new UnicodeEncoding(false, false).GetBytes(ini2024)));
                File.WriteAllText(Path.Combine(dir2023, "Revit.ini"), ini2023, new UTF8Encoding(true));

                string? resolved = RevitIniLocator.FindSharedParametersFile(tempDir);
                Assert.Equal(Path.GetFullPath(fop2024), resolved);

                var latest = RevitIniLocator.LocateLatest(tempDir);
                Assert.NotNull(latest);
                Assert.Equal(2024, latest!.RevitYear);
                Assert.Equal(Path.GetFullPath(fop2024), latest.ResolvedFopPath);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void MultiModelAggregatorMergesModelBAndModelCFiltersHistoricalAndDetectsTypeConflict()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt") ||
                !TestPaths.TryGetLocalFixturePath(out string modelC, "fixtures", "real", "Model_C.rvt"))
            {
                return;
            }

            // 1. Default active-only aggregation across Model_B + Model_C
            MultiModelAggregationResult aggActive = MultiModelParameterAggregator.AggregateFiles(
                new[] { modelB, modelC },
                includeHistorical: false);

            Assert.Equal(2, aggActive.Files.Count);
            Assert.Equal(2, aggActive.Snapshot.TotalFilesCount);
            Assert.Equal(0, aggActive.CrossFileConflictsCount);

            // Historical TestParam_A (GuidA) must be filtered out when includeHistorical == false
            Assert.DoesNotContain(aggActive.Snapshot.Parameters, p => p.Guid == GuidA);

            // GuidB is active in Model_B (and also orphan active in Model_C) -> FoundInFilesCount == 2
            var paramB = aggActive.Snapshot.Parameters.FirstOrDefault(p => p.Guid == GuidB);
            Assert.NotNull(paramB);
            Assert.Equal(2, paramB!.FoundInFilesCount);
            Assert.Equal("2 / 2", paramB.FilesSummary);
            Assert.Equal("Dimensions", paramB.GroupName);
            Assert.Equal("LENGTH", paramB.FopDataType);
            Assert.Equal("Double", paramB.StorageType);

            // GuidC is active only in Model_C -> FoundInFilesCount == 1
            var paramC = aggActive.Snapshot.Parameters.FirstOrDefault(p => p.Guid == GuidC);
            Assert.NotNull(paramC);
            Assert.Equal(1, paramC!.FoundInFilesCount);
            Assert.Equal("1 / 2", paramC.FilesSummary);

            // 2. Include historical brings back TestParam_A
            MultiModelAggregationResult aggWithHist = MultiModelParameterAggregator.AggregateInventories(
                aggActive.InventoriesByFile.Values.ToList(),
                includeHistorical: true);
            var paramA = aggWithHist.Snapshot.Parameters.FirstOrDefault(p => p.Guid == GuidA);
            Assert.NotNull(paramA);
            Assert.False(paramA!.IsActive);

            // 3. Synthetic cross-file type conflict blocks Auto-Match
            var inv1 = new BinaryParamInventory
            {
                FilePath = "Model_1.rvt",
                RevitVersion = "2024",
                Records = new List<BinarySharedParamRecord>
                {
                    new BinarySharedParamRecord
                    {
                        Guid = GuidB,
                        Name = "ConflictedParam",
                        ElementId = 100,
                        FopDataType = "LENGTH",
                        StorageType = "Double",
                        IsActiveInGlobalLatest = true
                    }
                }
            };
            var inv2 = new BinaryParamInventory
            {
                FilePath = "Model_2.rvt",
                RevitVersion = "2024",
                Records = new List<BinarySharedParamRecord>
                {
                    new BinarySharedParamRecord
                    {
                        Guid = GuidB,
                        Name = "ConflictedParam",
                        ElementId = 200,
                        FopDataType = "TEXT",
                        StorageType = "String",
                        IsActiveInGlobalLatest = true
                    }
                }
            };

            MultiModelAggregationResult aggConflict = MultiModelParameterAggregator.AggregateInventories(new[] { inv1, inv2 });
            Assert.Equal(1, aggConflict.CrossFileConflictsCount);
            var conflicted = Assert.Single(aggConflict.Snapshot.Parameters);
            Assert.True(conflicted.HasCrossFileConflict);
            Assert.Contains("Cross-File Type Conflict", conflicted.CrossFileConflictReason);

            // Auto-Match must block conflicted parameters
            var fopDoc = FopParser.ParseText(
                "*META\tVERSION\tMINVERSION\nMETA\t2\t1\n*GROUP\tID\tNAME\nGROUP\t1\tTest\n" +
                "*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE\n" +
                $"PARAM\t{GuidC}\tConflictedParam\tLENGTH\t\t1\t1\t\t1\t0\n");

            var suggestions = MappingValidator.SuggestMatches(aggConflict.Snapshot.Parameters, fopDoc);
            Assert.Empty(suggestions);

            var eval = MappingValidator.EvaluateAssignment(conflicted, null, new Dictionary<string, ProjectSharedParameter>());
            Assert.True(eval.HasWarning);
            Assert.Equal("Cross-File Conflict", eval.StatusLabel);
        }

        [Fact]
        public void OfflineSwapComparerPassesOnModelBVsPatchedAndFailsOnTamperedElementIdGuidOrName()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt") ||
                !TestPaths.TryGetLocalFixturePath(out string fopPath, "fixtures", "real", "test_fop.txt"))
            {
                return;
            }

            var expectedMapping = new MappingSpec
            {
                TargetFopPath = fopPath,
                Mappings = new List<MappingEntry>
                {
                    new MappingEntry
                    {
                        OldGuid = GuidB,
                        NewGuid = GuidC,
                        OldName = "TestParam_B",
                        NewName = "TestParam_VeryLongName_C",
                        DataType = "LENGTH",
                        ElementId = 7246,
                        PatchName = true
                    }
                }
            };

            string tempDir = CreateTempDir();
            try
            {
                string patchedPath = Path.Combine(tempDir, "Model_B_patched_test.rvt");
                RvtGuidPatcher.Patch(
                    modelB,
                    patchedPath,
                    expectedMapping,
                    new PatchOptions { FopPath = fopPath, PatchVariableLengthNames = true });

                // 1. PASS with explicit MappingSpec and mapping-free
                OfflineCompareReport passReport = OfflineSwapComparer.Compare(modelB, patchedPath, expectedMapping);
                Assert.True(passReport.Passed, string.Join("; ", passReport.Errors));
                Assert.Equal("PASS", passReport.Status);
                Assert.Equal(1, passReport.PassedCount);
                Assert.Equal(0, passReport.FailedCount);
                var passRow = Assert.Single(passReport.Items);
                Assert.Equal(7246L, passRow.ElementIdBefore);
                Assert.Equal(7246L, passRow.ElementIdAfter);
                Assert.Equal(GuidC, passRow.ActualNewGuid);
                Assert.Equal("TestParam_VeryLongName_C", passRow.ActualNewName);
                Assert.True(passRow.OldGuidRemovedFromGlobalLatest);

                OfflineCompareReport noMapPass = OfflineSwapComparer.Compare(modelB, patchedPath, mapping: (MappingSpec?)null);
                Assert.True(noMapPass.Passed);
                Assert.Equal("PASS", noMapPass.Status);

                // Export verification_report.json
                string reportOut = Path.Combine(tempDir, "verification_report.json");
                passReport.SaveJson(reportOut);
                Assert.True(File.Exists(reportOut));
                Assert.Contains("\"status\": \"PASS\"", File.ReadAllText(reportOut, Encoding.UTF8));

                // 2. FAIL on wrong expected new_name
                var wrongNameMap = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry
                        {
                            OldGuid = GuidB,
                            NewGuid = GuidC,
                            OldName = "TestParam_B",
                            NewName = "WrongExpectedName",
                            PatchName = true
                        }
                    }
                };
                OfflineCompareReport failName = OfflineSwapComparer.Compare(modelB, patchedPath, wrongNameMap);
                Assert.False(failName.Passed);
                Assert.Equal("FAIL", failName.Status);
                Assert.Contains(failName.Errors, e => e.Contains("Name mismatch"));

                // 3. FAIL on wrong expected new_guid
                var wrongGuidMap = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry
                        {
                            OldGuid = GuidB,
                            NewGuid = GuidA,
                            OldName = "TestParam_B",
                            NewName = "TestParam_VeryLongName_C",
                            PatchName = true
                        }
                    }
                };
                OfflineCompareReport failGuid = OfflineSwapComparer.Compare(modelB, patchedPath, wrongGuidMap);
                Assert.False(failGuid.Passed);
                Assert.Equal("FAIL", failGuid.Status);
                Assert.Contains(failGuid.Errors, e => e.Contains("GUID mismatch"));

                // 4. FAIL on tampered ElementId
                BinaryParamInventory origInv = RvtParamBinaryInspector.ExtractFromRvt(modelB);
                BinaryParamInventory tamperedInv = RvtParamBinaryInspector.ExtractFromRvt(patchedPath);
                tamperedInv.ActiveRecords().First().ElementId = 99999L;

                OfflineCompareReport failEid = OfflineSwapComparer.CompareInventories(origInv, tamperedInv, expectedMapping);
                Assert.False(failEid.Passed);
                Assert.Equal("FAIL", failEid.Status);
                Assert.Contains(failEid.Errors, e => e.Contains("ElementId mismatch"));
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void UpdateDescriptionOnlySeamlessFlowUpdatesDescriptionWithoutTouchingGlobalLatest()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt"))
            {
                return;
            }
            string tempDir = CreateTempDir();

            try
            {
                string fopPath = Path.Combine(tempDir, "sp_same_guid_new_desc.txt");
                File.WriteAllText(
                    fopPath,
                    "# SP File\n*META\tVERSION\tMINVERSION\nMETA\t2\t1\n*GROUP\tID\tNAME\nGROUP\t1\tTest\n" +
                    "*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE\n" +
                    $"PARAM\t{GuidB}\tTestParam_B\tLENGTH\t\t1\t1\tUpdated seamless description\t1\t0\n",
                    new UTF8Encoding(false));

                var fopDoc = FopParser.ParseFile(fopPath);
                var agg = MultiModelParameterAggregator.AggregateFiles(new[] { modelB });
                var projParam = Assert.Single(agg.Snapshot.Parameters);
                var projectByGuid = new Dictionary<string, ProjectSharedParameter>(StringComparer.Ordinal)
                {
                    [GuidB] = projParam
                };
                var fopParam = fopDoc.ByGuid[GuidB];

                // Validator evaluation & SuggestMatches
                var eval = MappingValidator.EvaluateAssignment(projParam, fopParam, projectByGuid, null, updateDescriptions: true);
                Assert.Equal(MappingScenario.UpdateDescriptionOnly, eval.Scenario);
                Assert.False(eval.PatchName);
                Assert.True(eval.IsExportable);

                var evalDisabled = MappingValidator.EvaluateAssignment(projParam, fopParam, projectByGuid, null, updateDescriptions: false);
                Assert.Equal(MappingScenario.AlreadyMatchesFop, evalDisabled.Scenario);
                Assert.False(evalDisabled.IsExportable);

                var suggestions = MappingValidator.SuggestMatches(agg.Snapshot.Parameters, fopDoc, updateDescriptions: true);
                var sug = Assert.Single(suggestions);
                Assert.Equal(100, sug.Score);
                Assert.Equal("Update Description", sug.ScenarioLabel);
                Assert.True(sug.IsRecommendedChecked);

                // MappingSpec blocks same-guid/same-name when update_descriptions == false, allows when true
                var sameSpecNoDesc = new MappingSpec
                {
                    Options = new MappingOptions { UpdateDescriptions = false },
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry { OldGuid = GuidB, NewGuid = GuidB, OldName = "TestParam_B", NewName = "TestParam_B" }
                    }
                };
                Assert.Throws<MappingContractException>(() => sameSpecNoDesc.ValidateAndNormalize());

                var sameSpecWithDesc = new MappingSpec
                {
                    Options = new MappingOptions { UpdateDescriptions = true },
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry { OldGuid = GuidB, NewGuid = GuidB, OldName = "TestParam_B", NewName = "TestParam_B", PatchName = false }
                    }
                };
                var normalizedSpec = sameSpecWithDesc.ValidateAndNormalize();
                Assert.Single(normalizedSpec.Mappings);

                // Patch via RvtGuidPatcher + verify Global/Latest unchanged
                string patchedPath = Path.Combine(tempDir, "Model_B_desc_only.rvt");
                var patchRep = RvtGuidPatcher.Patch(
                    modelB,
                    patchedPath,
                    normalizedSpec,
                    new PatchOptions { FopPath = fopPath, UpdateDescriptions = true });

                Assert.True(patchRep.Verified);
                Assert.Equal(1, patchRep.TotalReplacements);
                Assert.Equal(1, patchRep.DescriptionsUpdated);
                Assert.Single(patchRep.ModifiedStreams);
                Assert.DoesNotContain("Global/Latest", patchRep.ModifiedStreams);

                byte[] origGlLatest = OleStreamManager.ReadStream(modelB, "Global/Latest");
                byte[] patchedGlLatest = OleStreamManager.ReadStream(patchedPath, "Global/Latest");
                Assert.Equal(Sha256Hex(origGlLatest), Sha256Hex(patchedGlLatest));

                BinaryParamInventory patchedInv = RvtParamBinaryInspector.ExtractFromRvt(patchedPath);
                Assert.Equal("Updated seamless description", Assert.Single(patchedInv.ActiveRecords()).Description);

                // BatchRunner treats DescriptionsUpdated > 0 as Patched (not NoMatches)
                string batchOutDir = Path.Combine(tempDir, "batch_out");
                var batchRep = BatchRunner.Run(
                    new[] { modelB },
                    batchOutDir,
                    normalizedSpec,
                    new PatchOptions { FopPath = fopPath, UpdateDescriptions = true });
                var item = Assert.Single(batchRep.Items);
                Assert.Equal(BatchFileStatus.Patched, item.StatusKind);
                Assert.Equal(1, item.DescriptionsUpdated);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void AppSettingsMigratesV1AndV2ToV3AndPreservesPaths()
        {
            string tempDir = CreateTempDir();
            try
            {
                // 1. Legacy v1 (no settings_version)
                string v1Path = Path.Combine(tempDir, "settings_v1.json");
                File.WriteAllText(
                    v1Path,
                    "{\n" +
                    "  \"last_fop_path\": \"C:\\\\BIM\\\\FOP_v1.txt\",\n" +
                    "  \"last_output_directory\": \"D:\\\\OutputV1\",\n" +
                    "  \"update_schedule_headers\": false,\n" +
                    "  \"update_descriptions\": false\n" +
                    "}\n",
                    new UTF8Encoding(false));

                AppSettings loadedV1 = AppSettings.Load(v1Path);
                Assert.Equal(AppSettings.CurrentSettingsVersion, loadedV1.SettingsVersion);
                Assert.Equal(3, loadedV1.SettingsVersion);
                Assert.Equal(@"C:\BIM\FOP_v1.txt", loadedV1.LastFopPath);
                Assert.Equal(@"D:\OutputV1", loadedV1.LastOutputDirectory);
                Assert.False(loadedV1.KeepExistingDescriptionIfEmpty);
                string migratedV1 = File.ReadAllText(v1Path, Encoding.UTF8);
                Assert.Contains("\"settings_version\": 3", migratedV1);

                // 2. Legacy v2 (overwrite_empty_descriptions: false) -> migrates to v3 with KeepExistingDescriptionIfEmpty == false
                string v2Path = Path.Combine(tempDir, "settings_v2.json");
                File.WriteAllText(
                    v2Path,
                    "{\n" +
                    "  \"settings_version\": 2,\n" +
                    "  \"last_fop_path\": \"C:\\\\BIM\\\\FOP_v2.txt\",\n" +
                    "  \"last_output_directory\": \"D:\\\\OutputV2\",\n" +
                    "  \"overwrite_empty_descriptions\": false\n" +
                    "}\n",
                    new UTF8Encoding(false));

                AppSettings loadedV2 = AppSettings.Load(v2Path);
                Assert.Equal(3, loadedV2.SettingsVersion);
                Assert.Equal(@"C:\BIM\FOP_v2.txt", loadedV2.LastFopPath);
                Assert.Equal(@"D:\OutputV2", loadedV2.LastOutputDirectory);
                Assert.False(loadedV2.KeepExistingDescriptionIfEmpty);

                string migratedV2 = File.ReadAllText(v2Path, Encoding.UTF8);
                Assert.Contains("\"settings_version\": 3", migratedV2);
                Assert.Contains("\"keep_existing_description_if_empty\": false", migratedV2);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void InvertedDescriptionDefaultClearsEmptyDescriptionsUnlessKeepIsChecked()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt"))
            {
                return;
            }
            string tempDir = CreateTempDir();

            try
            {
                // First seed a non-empty description into a copy of Model_B
                string fopNonEmpty = Path.Combine(tempDir, "fop_non_empty.txt");
                File.WriteAllText(
                    fopNonEmpty,
                    "*META\tVERSION\tMINVERSION\nMETA\t2\t1\n*GROUP\tID\tNAME\nGROUP\t1\tTest\n" +
                    "*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE\n" +
                    $"PARAM\t{GuidB}\tTestParam_B\tLENGTH\t\t1\t1\tExisting model tooltip\t1\t0\n",
                    new UTF8Encoding(false));

                string seededPath = Path.Combine(tempDir, "Model_B_with_desc.rvt");
                var seedSpec = new MappingSpec
                {
                    Options = new MappingOptions { UpdateDescriptions = true },
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry { OldGuid = GuidB, NewGuid = GuidB, OldName = "TestParam_B", NewName = "TestParam_B", PatchName = false }
                    }
                }.ValidateAndNormalize();
                RvtGuidPatcher.Patch(modelB, seededPath, seedSpec, new PatchOptions { FopPath = fopNonEmpty, UpdateDescriptions = true });

                // Now target .txt has EMPTY description
                string fopEmpty = Path.Combine(tempDir, "fop_empty.txt");
                File.WriteAllText(
                    fopEmpty,
                    "*META\tVERSION\tMINVERSION\nMETA\t2\t1\n*GROUP\tID\tNAME\nGROUP\t1\tTest\n" +
                    "*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE\n" +
                    $"PARAM\t{GuidB}\tTestParam_B\tLENGTH\t\t1\t1\t\t1\t0\n",
                    new UTF8Encoding(false));

                var fopEmptyDoc = FopParser.ParseFile(fopEmpty);
                var agg = MultiModelParameterAggregator.AggregateFiles(new[] { seededPath });
                var projParam = Assert.Single(agg.Snapshot.Parameters);
                Assert.Equal("Existing model tooltip", projParam.Description);
                var projectByGuid = new Dictionary<string, ProjectSharedParameter>(StringComparer.Ordinal) { [GuidB] = projParam };
                var fopParam = fopEmptyDoc.ByGuid[GuidB];

                // Default UI state: KeepExistingDescriptionIfEmpty == false => overwriteEmpty == true => UpdateDescriptionOnly
                var defaultSettings = new AppSettings();
                Assert.False(defaultSettings.KeepExistingDescriptionIfEmpty);
                bool overwriteEmptyDefault = !defaultSettings.KeepExistingDescriptionIfEmpty;
                var evalClear = MappingValidator.EvaluateAssignment(projParam, fopParam, projectByGuid, null, updateDescriptions: true, overwriteEmptyDescriptions: overwriteEmptyDefault);
                Assert.Equal(MappingScenario.UpdateDescriptionOnly, evalClear.Scenario);
                Assert.True(evalClear.IsExportable);

                // Checked UI state: KeepExistingDescriptionIfEmpty == true => overwriteEmpty == false => AlreadyMatchesFop
                var evalKeep = MappingValidator.EvaluateAssignment(projParam, fopParam, projectByGuid, null, updateDescriptions: true, overwriteEmptyDescriptions: false);
                Assert.Equal(MappingScenario.AlreadyMatchesFop, evalKeep.Scenario);
                Assert.False(evalKeep.IsExportable);

                // Patch with default (overwriteEmptyDescriptions: true) -> description cleared in model
                string clearedPath = Path.Combine(tempDir, "Model_B_cleared_desc.rvt");
                var clearRep = RvtGuidPatcher.Patch(
                    seededPath,
                    clearedPath,
                    seedSpec,
                    new PatchOptions { FopPath = fopEmpty, UpdateDescriptions = true, OverwriteEmptyDescriptions = overwriteEmptyDefault });
                Assert.True(clearRep.Verified);
                Assert.Equal(1, clearRep.DescriptionsUpdated);
                BinaryParamInventory clearedInv = RvtParamBinaryInspector.ExtractFromRvt(clearedPath);
                Assert.Equal(string.Empty, Assert.Single(clearedInv.ActiveRecords()).Description);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Fact]
        public void BatchProgressReportsSmoothMonotonicPercentForSingleAndMultiFileRuns()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt") ||
                !TestPaths.TryGetLocalFixturePath(out string modelBCombined, "fixtures", "real", "Model_B_combined.rvt"))
            {
                return;
            }
            string tempDir = CreateTempDir();

            try
            {
                var mapping = new MappingSpec
                {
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

                // 1. Single-file batch: must start < 100, emit intermediate Scanning/Patching/Writing/Verifying percentages, and reach 100
                var singleEvents = new List<BatchProgress>();
                var singleProgress = new SyncProgress<BatchProgress>(p => singleEvents.Add(p));
                BatchReport singleRep = BatchRunner.Run(
                    new[] { modelB },
                    Path.Combine(tempDir, "out_single"),
                    mapping,
                    new PatchOptions { PatchVariableLengthNames = true, UpdateScheduleHeaders = true },
                    singleProgress);

                Assert.Equal(1, singleRep.PatchedCount);
                Assert.True(singleEvents.Count >= 6);
                Assert.True(singleEvents[0].OverallPercent < 100.0, $"Expected initial percent < 100, got {singleEvents[0].OverallPercent}");
                Assert.Equal(0.0, singleEvents[0].OverallPercent);
                Assert.Equal(100.0, singleEvents[singleEvents.Count - 1].OverallPercent);
                Assert.Contains(singleEvents, p => p.Stage == "Scanning" && p.OverallPercent > 0.0 && p.OverallPercent < 100.0);
                Assert.Contains(singleEvents, p => p.Stage == "Patching" && p.OverallPercent > 0.0 && p.OverallPercent < 100.0);
                Assert.Contains(singleEvents, p => p.Stage == "Writing" && p.OverallPercent > 0.0 && p.OverallPercent < 100.0);
                Assert.Contains(singleEvents, p => p.Stage == "Verifying" && p.OverallPercent > 0.0);
                for (int i = 1; i < singleEvents.Count; i++)
                {
                    Assert.True(
                        singleEvents[i].OverallPercent >= singleEvents[i - 1].OverallPercent,
                        $"Progress regressed at index {i}: {singleEvents[i - 1].OverallPercent} -> {singleEvents[i].OverallPercent}");
                }

                // 2. Two-file batch: 0 -> ~50 -> 100 monotonically
                var multiEvents = new List<BatchProgress>();
                var multiProgress = new SyncProgress<BatchProgress>(p => multiEvents.Add(p));
                BatchReport multiRep = BatchRunner.Run(
                    new[] { modelB, modelBCombined },
                    Path.Combine(tempDir, "out_multi"),
                    mapping,
                    new PatchOptions { PatchVariableLengthNames = true, UpdateScheduleHeaders = true },
                    multiProgress);

                Assert.Equal(2, multiRep.PatchedCount);
                Assert.Equal(0.0, multiEvents[0].OverallPercent);
                Assert.Equal(100.0, multiEvents[multiEvents.Count - 1].OverallPercent);
                Assert.Contains(multiEvents, p => p.CurrentFileIndex == 1 && p.OverallPercent > 0.0 && p.OverallPercent < 50.0);
                Assert.Contains(multiEvents, p => p.CurrentFileIndex == 2 && p.OverallPercent >= 50.0 && p.OverallPercent < 100.0);
                for (int i = 1; i < multiEvents.Count; i++)
                {
                    Assert.True(
                        multiEvents[i].OverallPercent >= multiEvents[i - 1].OverallPercent,
                        $"Multi progress regressed at index {i}: {multiEvents[i - 1].OverallPercent} -> {multiEvents[i].OverallPercent}");
                }
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        private sealed class SyncProgress<T> : IProgress<T>
        {
            private readonly Action<T> _handler;
            public SyncProgress(Action<T> handler) => _handler = handler;
            public void Report(T value) => _handler(value);
        }

        [Fact]
        public void AppLinksExposesProductRepositoryOnly()
        {
            Assert.Equal("Roman Prishchep", AppLinks.AuthorName);
            Assert.Equal("https://github.com/Roman-Prishchep/rvt-shared-param-swapper", AppLinks.RepositoryUrl);

            var appAssembly = typeof(AppLinks).Assembly;
            Assert.DoesNotContain(appAssembly.GetTypes(), t => string.Equals(t.Name, "Donate" + "Window", StringComparison.OrdinalIgnoreCase));

            var members = typeof(AppLinks).GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance);
            Assert.DoesNotContain(members, m =>
                m.Name.IndexOf("Donate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                m.Name.IndexOf("Donation", StringComparison.OrdinalIgnoreCase) >= 0 ||
                m.Name.IndexOf("Crypto", StringComparison.OrdinalIgnoreCase) >= 0 ||
                m.Name.IndexOf("Wallet", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static string Sha256Hex(byte[] data)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(data);
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash)
            {
                sb.Append(b.ToString("x2"));
            }
            return sb.ToString();
        }

        private static string CreateTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "RvtParamSwapperAppSvcTests", Guid.NewGuid().ToString("N"));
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
                // Ignore cleanup locks
            }
        }
    }
}
