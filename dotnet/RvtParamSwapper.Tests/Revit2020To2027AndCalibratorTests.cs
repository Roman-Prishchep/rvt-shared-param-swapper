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
    public sealed class Revit2020To2027AndCalibratorTests
    {
        private readonly ITestOutputHelper _output;

        public Revit2020To2027AndCalibratorTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void NormalizationAndStorageTypesCoverAllRevitCanonicalTokens()
        {
            Assert.Equal("TIMEINTERVAL", FopDataTypeCatalog.NormalizeFopDataType("TIME"));
            Assert.Equal("TIMEINTERVAL", FopDataTypeCatalog.NormalizeFopDataType("TIMEINTERVAL"));
            Assert.Equal("CABLETRAY_SIZE", FopDataTypeCatalog.NormalizeFopDataType("CABLE_TRAY_SIZE"));
            Assert.Equal("PIPE_MASS", FopDataTypeCatalog.NormalizeFopDataType("PIPING_MASS"));
            Assert.Equal("PEN SIZE", FopDataTypeCatalog.NormalizeFopDataType("DECIMAL_SHEET_LENGTH"));
            Assert.Equal("PAPER LENGTH", FopDataTypeCatalog.NormalizeFopDataType("SHEET_LENGTH"));
            Assert.Equal("DISPLACEMENT/DEFLECTION", FopDataTypeCatalog.NormalizeFopDataType("DISPLACEMENT"));
            Assert.Equal("SURFACE_AREA", FopDataTypeCatalog.NormalizeFopDataType("SURFACE_AREA_PER_UNIT_LENGTH"));
            Assert.Equal("VELOCITY", FopDataTypeCatalog.NormalizeFopDataType("STRUCTURAL_VELOCITY"));
            Assert.Equal("FILL_PATTERN", FopDataTypeCatalog.NormalizeFopDataType("FILLPATTERN"));

            Assert.Equal("ElementId", FopDataTypeCatalog.ResolveFopStorageType("FIXTUREUNIT"));
            Assert.Equal("ElementId", FopDataTypeCatalog.ResolveFopStorageType("FILL_PATTERN"));
            Assert.Equal("ElementId", FopDataTypeCatalog.ResolveFopStorageType("FAMILYTYPE"));
            Assert.Equal("Integer", FopDataTypeCatalog.ResolveFopStorageType("NOOFPOLES"));
            Assert.Equal("Integer", FopDataTypeCatalog.ResolveFopStorageType("YESNO"));
            Assert.Equal("Double", FopDataTypeCatalog.ResolveFopStorageType("MASS_EQUIVALENT"));
            Assert.Equal("Double", FopDataTypeCatalog.ResolveFopStorageType("MASS_EQUIVALENT_PER_UNIT_VOLUME"));
        }

        [Fact]
        public void UnsupportedPre2020ModelsFailClosedEverywhere()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt"))
            {
                return;
            }

            string tempDir = CreateTempDir();
            try
            {
                foreach (int year in new[] { 2018, 2019 })
                {
                    string fakeOld = Path.Combine(tempDir, $"Fake_{year}.rvt");
                    RewriteBasicFileInfoYear(modelB, fakeOld, year);

                    string expectedMsg = RevitVersionProfileRegistry.FormatUnsupportedMessage(year);

                    var exInspect = Assert.Throws<UnsupportedRevitVersionException>(() => RvtParamBinaryInspector.ExtractFromRvt(fakeOld));
                    Assert.Equal(expectedMsg, exInspect.Message);

                    var dummyMap = new MappingSpec
                    {
                        Mappings = new List<MappingEntry>
                        {
                            new MappingEntry
                            {
                                OldGuid = "11111111-aaaa-bbbb-cccc-111111111111",
                                NewGuid = "22222222-aaaa-bbbb-cccc-222222222222",
                                OldName = "Dummy",
                                NewName = "Dummy2"
                            }
                        }
                    };
                    var exPatch = Assert.Throws<UnsupportedRevitVersionException>(() =>
                        RvtGuidPatcher.Patch(fakeOld, Path.Combine(tempDir, $"Out_{year}.rvt"), dummyMap, new PatchOptions { DryRun = true }));
                    Assert.Equal(expectedMsg, exPatch.Message);

                    var dummyTxt = RevitVersionCalibrator.GenerateCalibrationSharedParamFile(Path.Combine(tempDir, $"dummy_{year}.txt"));
                    var exSync = Assert.Throws<UnsupportedRevitVersionException>(() =>
                        RvtGuidPatcher.SyncDescriptionsFromFop(fakeOld, Path.Combine(tempDir, $"Sync_{year}.rvt"), dummyTxt, new DescriptionSyncOptions { DryRun = true }));
                    Assert.Equal(expectedMsg, exSync.Message);

                    var exCalib = Assert.Throws<UnsupportedRevitVersionException>(() => RevitVersionCalibrator.ProbeStructure(fakeOld));
                    Assert.Equal(expectedMsg, exCalib.Message);
                }
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        }

        [Theory]
        [InlineData(2020, (ushort)0x0ED6, false)]
        [InlineData(2021, (ushort)0x0ED8, true)]
        public void SyntheticViewScheduleLayoutSupportsRevit2020PreForgeAndRevit2021WithDoubleGuard(
            int revitYear,
            ushort sectionMarker,
            bool hasForgeUnits)
        {
            const string guidOld = "22222222-aaaa-bbbb-cccc-222222222222";
            const string guidNew = "33333333-aaaa-bbbb-cccc-333333333333";

            using var bodyMs = new MemoryStream();
            void W(byte[] b) => bodyMs.Write(b, 0, b.Length);
            void WU32(uint v) => W(BitConverter.GetBytes(v));

            WU32(0x12345678u);
            W(Encoding.Unicode.GetBytes("lightAndMaterialAccuracy"));

            // 1. Normal matching field (eid=7246)
            WritePre2022ScheduleField(bodyMs, "TestParam_B", 7246UL, sectionMarker, revitYear);
            // 2. Homonym field with different ElementId (eid=9999 -> must stay untouched)
            WritePre2022ScheduleField(bodyMs, "TestParam_B", 9999UL, sectionMarker, revitYear);
            // 3. Manual override normal field (eid=7247 -> SkippedManualOverride)
            WritePre2022ScheduleField(bodyMs, "User_Custom_Header", 7247UL, sectionMarker, revitYear);
            // 4. Combined field with auto-assembled heading (eid=7248)
            WritePre2022CombinedScheduleField(
                bodyMs,
                "TestParam_B2/Марка/",
                new[]
                {
                    (string.Empty, "TestParam_B2", "/", string.Empty, -100, 7248),
                    (string.Empty, "Марка", "/", string.Empty, -100, -1001203)
                },
                sectionMarker,
                revitYear);
            // 5. Combined field with manual heading override (eid=7249 -> SampleValue updates, heading stays untouched)
            WritePre2022CombinedScheduleField(
                bodyMs,
                "Manual_Combined_Title",
                new[]
                {
                    (string.Empty, "TestParam_B3", "/", string.Empty, -100, 7249),
                    (string.Empty, "Марка", "/", string.Empty, -100, -1001203)
                },
                sectionMarker,
                revitYear);

            // TableSectionData header cells (Pre-Forge 2020 vs Forge 2021)
            WritePre2022HeaderCell(bodyMs, "TestParam_B", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "TestParam_B", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "User_Custom_Header", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "TestParam_B2/Марка/", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "Manual_Combined_Title", sectionMarker, hasForgeUnits);

            // 32-bit ElementEnvelope (2020/2021)
            byte[] chunk = ElementEnvelopeCodec.RebuildEnvelope(4454UL, bodyMs.ToArray(), computeAdler32: true, is32BitElementId: true);
            Assert.True(ElementEnvelopeCodec.TryParseChunkExplicit(chunk, is32BitElementId: true, out var parsed));
            ElementEnvelope env = Assert.Single(parsed.Envelopes);

            var targets = new List<SecondaryCacheTarget>
            {
                new SecondaryCacheTarget { ElementId = 7246UL, OldGuid = guidOld, NewGuid = guidNew, OldName = "TestParam_B", NewName = "NewParam_VeryLong_C" },
                new SecondaryCacheTarget { ElementId = 7247UL, OldGuid = guidOld, NewGuid = guidNew, OldName = "TestParam_B", NewName = "ShouldNotTouch_7247" },
                new SecondaryCacheTarget { ElementId = 7248UL, OldGuid = guidOld, NewGuid = guidNew, OldName = "TestParam_B2", NewName = "NewParam_Combined_C2" },
                new SecondaryCacheTarget { ElementId = 7249UL, OldGuid = guidOld, NewGuid = guidNew, OldName = "TestParam_B3", NewName = "NewParam_SampleOnly_C3" }
            };

            var edits = new List<BufferEdit>();
            var counters = new SecondaryCacheCounters();
            SecondaryCachePatcher.CollectEditsForEnvelope(
                chunk,
                env,
                targets,
                new SecondaryCacheOptions { UpdateScheduleHeaders = true },
                edits,
                counters,
                revitYear);

            Assert.Equal(2, counters.ScheduleFieldsUpdated);
            Assert.Equal(2, counters.ScheduleHeaderCellsUpdated);
            Assert.Equal(2, counters.CombinedScheduleSampleValuesUpdated);
            Assert.Equal(0, counters.CombinedScheduleParamNamesUpdated);
            Assert.Equal(2, counters.SkippedManualOverride);
            Assert.Empty(counters.Warnings);

            BufferPatchResult patched = NamePatcher.ApplyEditsWithEnvelopes(
                chunk,
                edits,
                new Dictionary<int, ElementEnvelope> { [env.EnvStart] = env });
            Assert.Equal(1, patched.EnvelopesUpdated);
            Assert.True(ElementEnvelopeCodec.TryParseChunkExplicit(patched.Data, is32BitElementId: true, out var postParsed));
            ElementEnvelope postEnv = Assert.Single(postParsed.Envelopes);
            Assert.True(postEnv.HasValidAdler32);

            string postUtf16 = Encoding.Unicode.GetString(patched.Data, postEnv.BodyStart, postEnv.RecSize);
            Assert.Contains("NewParam_VeryLong_C", postUtf16);
            Assert.Contains("NewParam_Combined_C2/Марка/", postUtf16);
            Assert.Contains("NewParam_SampleOnly_C3", postUtf16);
            Assert.Contains("Manual_Combined_Title", postUtf16);
            Assert.Contains("User_Custom_Header", postUtf16);
            Assert.Contains("TestParam_B", postUtf16); // homonym eid=9999 preserved
            Assert.DoesNotContain("ShouldNotTouch_7247", postUtf16);
            Assert.DoesNotContain("TestParam_B2", postUtf16);
            Assert.DoesNotContain("TestParam_B3", postUtf16);
        }

        [Theory]
        [InlineData(2020, (ushort)0x0ED6, false)]
        [InlineData(2021, (ushort)0x0ED8, true)]
        public void SyntheticViewSchedule_AlignsHeadersCleanlyAcrossTitleGroupAndHiddenFields(
            int revitYear,
            ushort sectionMarker,
            bool hasForgeUnits)
        {
            const string guidOld = "22222222-aaaa-bbbb-cccc-222222222222";
            const string guidNew = "33333333-aaaa-bbbb-cccc-333333333333";

            using var bodyMs = new MemoryStream();
            bodyMs.Write(BitConverter.GetBytes(0x12345678u), 0, 4);
            byte[] lightSig = Encoding.Unicode.GetBytes("lightAndMaterialAccuracy");
            bodyMs.Write(lightSig, 0, lightSig.Length);

            WritePre2022ScheduleField(bodyMs, "ADSK_Поз", 7100UL, sectionMarker, revitYear);
            WritePre2022ScheduleField(bodyMs, "Target_Hidden_Param", 7246UL, sectionMarker, revitYear);
            WritePre2022ScheduleField(bodyMs, "Target_Visible_Param", 7247UL, sectionMarker, revitYear);
            WritePre2022ScheduleField(bodyMs, "Объедин_Неизм", 7101UL, sectionMarker, revitYear);

            // Title + visible columns + group header row (hidden field absent from TableSectionData)
            WritePre2022HeaderCell(bodyMs, "Спецификация оборудования", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "ADSK_Поз", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "Target_Visible_Param", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "Объедин_Неизм", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "Раздел: Пожарная сигнализация", sectionMarker, hasForgeUnits);

            byte[] chunk = ElementEnvelopeCodec.RebuildEnvelope(4455UL, bodyMs.ToArray(), computeAdler32: true, is32BitElementId: true);
            Assert.True(ElementEnvelopeCodec.TryParseChunkExplicit(chunk, is32BitElementId: true, out var parsed));
            ElementEnvelope env = Assert.Single(parsed.Envelopes);

            var targets = new List<SecondaryCacheTarget>
            {
                new SecondaryCacheTarget { ElementId = 7246UL, OldGuid = guidOld, NewGuid = guidNew, OldName = "Target_Hidden_Param", NewName = "New_Hidden_Param_Renamed" },
                new SecondaryCacheTarget { ElementId = 7247UL, OldGuid = guidOld, NewGuid = guidNew, OldName = "Target_Visible_Param", NewName = "New_Visible_Param_Renamed" }
            };

            var edits = new List<BufferEdit>();
            var counters = new SecondaryCacheCounters();
            SecondaryCachePatcher.CollectEditsForEnvelope(
                chunk,
                env,
                targets,
                new SecondaryCacheOptions { UpdateScheduleHeaders = true },
                edits,
                counters,
                revitYear);

            Assert.Equal(2, counters.ScheduleFieldsUpdated);
            Assert.Equal(1, counters.ScheduleHeaderCellsUpdated);
            Assert.Empty(counters.Warnings);

            BufferPatchResult patched = NamePatcher.ApplyEditsWithEnvelopes(
                chunk,
                edits,
                new Dictionary<int, ElementEnvelope> { [env.EnvStart] = env });
            Assert.True(ElementEnvelopeCodec.TryParseChunkExplicit(patched.Data, is32BitElementId: true, out var postParsed));
            ElementEnvelope postEnv = Assert.Single(postParsed.Envelopes);
            Assert.True(postEnv.HasValidAdler32);

            string postUtf16 = Encoding.Unicode.GetString(patched.Data, postEnv.BodyStart, postEnv.RecSize);
            Assert.Contains("New_Hidden_Param_Renamed", postUtf16);
            Assert.Contains("New_Visible_Param_Renamed", postUtf16);
            Assert.Contains("Спецификация оборудования", postUtf16);
            Assert.Contains("Раздел: Пожарная сигнализация", postUtf16);
            Assert.Contains("ADSK_Поз", postUtf16);
            Assert.DoesNotContain("Target_Hidden_Param", postUtf16);
            Assert.DoesNotContain("Target_Visible_Param", postUtf16);
        }

        [Theory]
        [InlineData(2020, (ushort)0x0ED6, false)]
        [InlineData(2021, (ushort)0x0ED8, true)]
        public void SyntheticViewSchedule_ManualGostHeadersAndHiddenFields_NoFalseAmbiguousWarning(
            int revitYear,
            ushort sectionMarker,
            bool hasForgeUnits)
        {
            const string guidOld = "22222222-aaaa-bbbb-cccc-222222222222";
            const string guidNew = "33333333-aaaa-bbbb-cccc-333333333333";

            using var bodyMs = new MemoryStream();
            bodyMs.Write(BitConverter.GetBytes(0x12345678u), 0, 4);
            byte[] lightSig = Encoding.Unicode.GetBytes("lightAndMaterialAccuracy");
            bodyMs.Write(lightSig, 0, lightSig.Length);

            WritePre2022ScheduleField(bodyMs, "Target_Hidden_A", 7301UL, sectionMarker, revitYear);
            WritePre2022ScheduleField(bodyMs, "Target_Hidden_B", 7302UL, sectionMarker, revitYear);
            WritePre2022ScheduleField(bodyMs, "Примечание", 7303UL, sectionMarker, revitYear);

            // Manual GOST TableSectionData headers + title + group header; targeted parameters are hidden
            WritePre2022HeaderCell(bodyMs, "Ведомость чертежей", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "Поз.", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "Наименование и техническая характеристика", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "Примечание", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "Оборудование", sectionMarker, hasForgeUnits);

            byte[] chunk = ElementEnvelopeCodec.RebuildEnvelope(4456UL, bodyMs.ToArray(), computeAdler32: true, is32BitElementId: true);
            Assert.True(ElementEnvelopeCodec.TryParseChunkExplicit(chunk, is32BitElementId: true, out var parsed));
            ElementEnvelope env = Assert.Single(parsed.Envelopes);

            var targets = new List<SecondaryCacheTarget>
            {
                new SecondaryCacheTarget { ElementId = 7301UL, OldGuid = guidOld, NewGuid = guidNew, OldName = "Target_Hidden_A", NewName = "New_Hidden_A" },
                new SecondaryCacheTarget { ElementId = 7302UL, OldGuid = guidOld, NewGuid = guidNew, OldName = "Target_Hidden_B", NewName = "New_Hidden_B" }
            };

            var edits = new List<BufferEdit>();
            var counters = new SecondaryCacheCounters();
            SecondaryCachePatcher.CollectEditsForEnvelope(
                chunk,
                env,
                targets,
                new SecondaryCacheOptions { UpdateScheduleHeaders = true },
                edits,
                counters,
                revitYear);

            Assert.Equal(2, counters.ScheduleFieldsUpdated);
            Assert.Equal(0, counters.ScheduleHeaderCellsUpdated);
            Assert.Empty(counters.Warnings);

            BufferPatchResult patched = NamePatcher.ApplyEditsWithEnvelopes(
                chunk,
                edits,
                new Dictionary<int, ElementEnvelope> { [env.EnvStart] = env });
            Assert.True(ElementEnvelopeCodec.TryParseChunkExplicit(patched.Data, is32BitElementId: true, out var postParsed));
            ElementEnvelope postEnv = Assert.Single(postParsed.Envelopes);
            Assert.True(postEnv.HasValidAdler32);

            string postUtf16 = Encoding.Unicode.GetString(patched.Data, postEnv.BodyStart, postEnv.RecSize);
            Assert.Contains("New_Hidden_A", postUtf16);
            Assert.Contains("New_Hidden_B", postUtf16);
            Assert.Contains("Наименование и техническая характеристика", postUtf16);
            Assert.Contains("Примечание", postUtf16);
        }

        [Theory]
        [InlineData(2020, (ushort)0x0ED6, false)]
        [InlineData(2021, (ushort)0x0ED8, true)]
        public void SyntheticViewSchedule_RealAmbiguityOnTargetedHomonym_FailsClosedWithWarning(
            int revitYear,
            ushort sectionMarker,
            bool hasForgeUnits)
        {
            const string guidOld = "22222222-aaaa-bbbb-cccc-222222222222";
            const string guidNew = "33333333-aaaa-bbbb-cccc-333333333333";

            using var bodyMs = new MemoryStream();
            bodyMs.Write(BitConverter.GetBytes(0x12345678u), 0, 4);
            byte[] lightSig = Encoding.Unicode.GetBytes("lightAndMaterialAccuracy");
            bodyMs.Write(lightSig, 0, lightSig.Length);

            // Two fields with identical OldName (one targeted, one untargeted homonym) and only ONE cell in TableSectionData
            WritePre2022ScheduleField(bodyMs, "Homonym_Header", 7401UL, sectionMarker, revitYear);
            WritePre2022ScheduleField(bodyMs, "Homonym_Header", 9999UL, sectionMarker, revitYear);

            WritePre2022HeaderCell(bodyMs, "Заголовок спецификации", sectionMarker, hasForgeUnits);
            WritePre2022HeaderCell(bodyMs, "Homonym_Header", sectionMarker, hasForgeUnits);

            byte[] chunk = ElementEnvelopeCodec.RebuildEnvelope(4457UL, bodyMs.ToArray(), computeAdler32: true, is32BitElementId: true);
            Assert.True(ElementEnvelopeCodec.TryParseChunkExplicit(chunk, is32BitElementId: true, out var parsed));
            ElementEnvelope env = Assert.Single(parsed.Envelopes);

            var targets = new List<SecondaryCacheTarget>
            {
                new SecondaryCacheTarget { ElementId = 7401UL, OldGuid = guidOld, NewGuid = guidNew, OldName = "Homonym_Header", NewName = "Renamed_Homonym_Header" }
            };

            var edits = new List<BufferEdit>();
            var counters = new SecondaryCacheCounters();
            SecondaryCachePatcher.CollectEditsForEnvelope(
                chunk,
                env,
                targets,
                new SecondaryCacheOptions { UpdateScheduleHeaders = true },
                edits,
                counters,
                revitYear);

            Assert.Equal(1, counters.ScheduleFieldsUpdated);
            Assert.Equal(0, counters.ScheduleHeaderCellsUpdated);
            string warn = Assert.Single(counters.Warnings);
            Assert.Contains("ambiguous TableSectionData column header alignment", warn);
            Assert.Contains("Homonym_Header", warn);

            BufferPatchResult patched = NamePatcher.ApplyEditsWithEnvelopes(
                chunk,
                edits,
                new Dictionary<int, ElementEnvelope> { [env.EnvStart] = env });
            Assert.True(ElementEnvelopeCodec.TryParseChunkExplicit(patched.Data, is32BitElementId: true, out var postParsed));
            ElementEnvelope postEnv = Assert.Single(postParsed.Envelopes);
            Assert.True(postEnv.HasValidAdler32);

            string postUtf16 = Encoding.Unicode.GetString(patched.Data, postEnv.BodyStart, postEnv.RecSize);
            Assert.Contains("Renamed_Homonym_Header", postUtf16);
            // Homonym field eid=9999 and the untouched ambiguous TableSectionData cell still hold Homonym_Header
            Assert.Contains("Homonym_Header", postUtf16);
        }

        [Fact]
        public void CalibratorTemplateConflictGuardIncrementalMergeAndProfilePersistenceWorkEndToEnd()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt"))
            {
                return;
            }

            string tempDir = CreateTempDir();
            try
            {
                // 1. Generate 13-parameter UTF-16LE template and verify FopParser reads all 13
                string templateTxt = Path.Combine(tempDir, "Calibration_Template.txt");
                RevitVersionCalibrator.GenerateCalibrationSharedParamFile(templateTxt);
                byte[] rawBom = File.ReadAllBytes(templateTxt);
                Assert.True(rawBom.Length >= 2 && rawBom[0] == 0xFF && rawBom[1] == 0xFE, "Calibration template must be UTF-16LE with BOM.");

                FopDocument parsedTpl = FopParser.ParseFile(templateTxt);
                Assert.Equal(13, parsedTpl.Parameters.Count);
                Assert.Contains(parsedTpl.Parameters, p => p.DataType == "FIXTUREUNIT");
                Assert.Contains(parsedTpl.Parameters, p => p.DataType == "FAMILYTYPE");
                Assert.Contains(parsedTpl.Parameters, p => p.DataType == "FILL_PATTERN");
                Assert.Contains(parsedTpl.Parameters, p => p.DataType == "LENGTH");

                // 2. Prepare synthetic Revit 2028 RVT using Model_B's validated 64-bit streams
                string model2028 = Path.Combine(tempDir, "Synth_2028.rvt");
                RewriteBasicFileInfoYear(modelB, model2028, 2028);

                BinaryParamInventory origInv24 = RvtParamBinaryInspector.ExtractFromRvt(modelB);
                var activeRecs = origInv24.ActiveRecords();
                Assert.NotEmpty(activeRecs);
                var targetRec = activeRecs.First();
                Assert.True(targetRec.ClassTag.HasValue);

                // 3. Calibrate incremental part 1: teach targetRec's ClassTag from matching SP file
                string sp1 = Path.Combine(tempDir, "calib_part1.txt");
                WriteSingleParamFop(sp1, targetRec.Guid, targetRec.Name, "TEXT");
                CalibrationPairResult res1 = RevitVersionCalibrator.CalibrateFromPair(model2028, sp1);
                Assert.Equal(2028, res1.Profile.Year);
                Assert.Equal(RevitProfileSource.UserCalibrated, res1.Profile.Source);
                Assert.True(res1.Profile.BuildClassTagMap().ContainsKey(targetRec.ClassTag!.Value));

                // 4. SaveUserProfile + ReloadUserProfiles in custom temp directory
                string profilesDir = Path.Combine(tempDir, "user_profiles");
                string savedJsonPath = RevitVersionProfileRegistry.SaveUserProfile(res1.Profile, profilesDir);
                Assert.True(File.Exists(savedJsonPath));
                RevitVersionProfileRegistry.ReloadUserProfiles(profilesDir);
                Assert.True(RevitVersionProfileRegistry.TryGetProfile(2028, out var reloaded));
                Assert.NotNull(reloaded);
                Assert.Equal(RevitProfileSource.UserCalibrated, reloaded!.Source);

                // Clean up in-memory user profile cache back to default directory so other tests stay isolated
                RevitVersionProfileRegistry.UnregisterUserProfileInMemory(2028);

                // 5. Conflict guard: same ClassTag mapped to a conflicting DATATYPE -> must throw CalibrationException
                string spConflict = Path.Combine(tempDir, "calib_conflict.txt");
                WriteSingleParamFop(spConflict, targetRec.Guid, targetRec.Name, "INTEGER");
                Assert.Throws<CalibrationException>(() =>
                    RevitVersionCalibrator.CalibrateFromPair(model2028, spConflict, existingProfile: res1.Profile));

                // 6. Incremental merge without conflict succeeds & preserves previous tags
                string spSame = Path.Combine(tempDir, "calib_same.txt");
                WriteSingleParamFop(spSame, targetRec.Guid, targetRec.Name, "TEXT");
                CalibrationPairResult resMerged = RevitVersionCalibrator.CalibrateFromPair(model2028, spSame, existingProfile: res1.Profile);
                Assert.Equal(res1.Profile.BuildClassTagMap().Count, resMerged.Profile.BuildClassTagMap().Count);
            }
            finally
            {
                RevitVersionProfileRegistry.UnregisterUserProfileInMemory(2028);
                TryDeleteDir(tempDir);
            }
        }

        private static void RewriteBasicFileInfoYear(string srcRvt, string dstRvt, int targetYear)
        {
            byte[] bfi = OleStreamManager.ReadStream(srcRvt, "BasicFileInfo");
            byte[] patchedBfi = new byte[bfi.Length];
            Buffer.BlockCopy(bfi, 0, patchedBfi, 0, bfi.Length);

            // Replace UTF-16LE "2024" (or current year) at either even or odd byte alignment
            string parsedVer = BasicFileInfoParser.Parse(bfi).RevitVersion ?? "2024";
            byte[] findBytes = Encoding.Unicode.GetBytes(parsedVer);
            byte[] repBytes = Encoding.Unicode.GetBytes(targetYear.ToString());
            int replaced = 0;
            for (int i = 0; i <= patchedBfi.Length - findBytes.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < findBytes.Length; j++)
                {
                    if (patchedBfi[i + j] != findBytes[j]) { match = false; break; }
                }
                if (match)
                {
                    Buffer.BlockCopy(repBytes, 0, patchedBfi, i, repBytes.Length);
                    replaced++;
                    i += repBytes.Length - 1;
                }
            }
            Assert.True(replaced > 0, $"Could not find UTF-16LE '{parsedVer}' in BasicFileInfo of '{srcRvt}'.");

            OleStreamManager.RewriteStreamsToCopy(
                srcRvt,
                dstRvt,
                new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["BasicFileInfo"] = patchedBfi });
        }

        private static void WriteSingleParamFop(string path, string guid, string name, string dataType)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Calibration test SP file");
            sb.AppendLine("*META\tVERSION\tMINVERSION");
            sb.AppendLine("META\t2\t1");
            sb.AppendLine("*GROUP\tID\tNAME");
            sb.AppendLine("GROUP\t1\tCalib");
            sb.AppendLine("*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE");
            sb.AppendLine($"PARAM\t{guid}\t{name}\t{dataType}\t\t1\t1\t\t1\t0");
            File.WriteAllText(path, sb.ToString(), new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
        }

        private static void WritePre2022ScheduleField(
            MemoryStream ms,
            string heading,
            ulong paramEid,
            ushort sectionMarker,
            int revitYear)
        {
            byte[] u16 = Encoding.Unicode.GetBytes(heading);
            ms.Write(BitConverter.GetBytes((uint)heading.Length), 0, 4);
            ms.Write(u16, 0, u16.Length);

            // 62-byte R2020/R2021 ScheduleField footer:
            // +0..+4: 0; +4..+12: 8 zeros; +12..+18: Marker1; +18..+22: 0; +22..+26: FF*4;
            // +26..+32: 6B (0x0133 in 2020 / 0x0049 in 2021); +32..+38: Marker2;
            // +38..+54: 2 doubles; +54..+58: 4 zeros; +58..+62: uint32 paramEid.
            byte[] footer = new byte[62];
            byte lo = (byte)(sectionMarker & 0xFF);
            byte hi = (byte)(sectionMarker >> 8);
            footer[12] = 0xFF; footer[13] = 0xFF; footer[14] = 0xFF; footer[15] = 0xFF; footer[16] = lo; footer[17] = hi;
            footer[22] = 0xFF; footer[23] = 0xFF; footer[24] = 0xFF; footer[25] = 0xFF;
            if (revitYear == 2020) { footer[26] = 0x33; footer[27] = 0x01; } else { footer[26] = 0x49; footer[27] = 0x00; }
            footer[32] = 0xFF; footer[33] = 0xFF; footer[34] = 0xFF; footer[35] = 0xFF; footer[36] = lo; footer[37] = hi;
            Buffer.BlockCopy(BitConverter.GetBytes(checked((uint)paramEid)), 0, footer, 58, 4);
            ms.Write(footer, 0, footer.Length);
        }

        private static void WritePre2022CombinedScheduleField(
            MemoryStream ms,
            string heading,
            IReadOnlyList<(string Prefix, string Sample, string Separator, string Suffix, int CatFlag, int ParamEid)> components,
            ushort sectionMarker,
            int revitYear)
        {
            void WriteStr(string s)
            {
                byte[] u16 = Encoding.Unicode.GetBytes(s);
                ms.Write(BitConverter.GetBytes((uint)s.Length), 0, 4);
                if (u16.Length > 0) ms.Write(u16, 0, u16.Length);
            }

            WriteStr(heading);
            ms.Write(BitConverter.GetBytes((uint)components.Count), 0, 4);
            for (int i = 0; i < components.Count; i++)
            {
                var c = components[i];
                WriteStr(c.Prefix);
                WriteStr(c.Sample);
                WriteStr(c.Separator);
                WriteStr(c.Suffix);
                if (i == 0)
                {
                    ms.Write(new byte[2], 0, 2); // Observed 2 zero bytes before CategoryFlag on Comp[0] in R2020/R2021
                }
                ms.Write(BitConverter.GetBytes(c.CatFlag), 0, 4);
                ms.Write(BitConverter.GetBytes(c.ParamEid), 0, 4);
            }

            // 8 zero bytes + 58-byte tail starting at Marker1 (+8..+58) -> total 66 bytes (rawLeadingU32 overlaps last 4B of ParamEid)
            byte[] tail = new byte[58];
            byte lo = (byte)(sectionMarker & 0xFF);
            byte hi = (byte)(sectionMarker >> 8);
            // +8..+14: Marker1
            tail[8] = 0xFF; tail[9] = 0xFF; tail[10] = 0xFF; tail[11] = 0xFF; tail[12] = lo; tail[13] = hi;
            // +18..+22: FF*4
            tail[18] = 0xFF; tail[19] = 0xFF; tail[20] = 0xFF; tail[21] = 0xFF;
            if (revitYear == 2020) { tail[22] = 0x33; tail[23] = 0x01; } else { tail[22] = 0x49; tail[23] = 0x00; }
            // +28..+34: Marker2
            tail[28] = 0xFF; tail[29] = 0xFF; tail[30] = 0xFF; tail[31] = 0xFF; tail[32] = lo; tail[33] = hi;
            // +54..+58: Field ParamElementId = -1
            Buffer.BlockCopy(BitConverter.GetBytes(-1), 0, tail, 54, 4);
            ms.Write(tail, 0, tail.Length);
        }

        private static void WritePre2022HeaderCell(
            MemoryStream ms,
            string cellText,
            ushort sectionMarker,
            bool hasForgeUnits)
        {
            byte[] secMarker = { 0xFF, 0xFF, 0xFF, 0xFF, (byte)(sectionMarker & 0xFF), (byte)(sectionMarker >> 8) };
            ms.Write(secMarker, 0, secMarker.Length);

            if (hasForgeUnits)
            {
                ms.Write(new byte[8], 0, 8);
                byte[] unit = Encoding.Unicode.GetBytes("autodesk.unit.unit:meters-1.0.0");
                ms.Write(BitConverter.GetBytes((uint)(unit.Length / 2)), 0, 4);
                ms.Write(unit, 0, unit.Length);
                ms.Write(BitConverter.GetBytes(1.0), 0, 8);
                ms.Write(new byte[7], 0, 7);
                ms.Write(new byte[] { 0x01, 0x00, 0x00 }, 0, 3);
            }
            else
            {
                // Pre-Forge 2020 layout: [4B zeros] [8B double 1.0] [15B zeros] [01 00 00]
                ms.Write(new byte[4], 0, 4);
                ms.Write(BitConverter.GetBytes(1.0), 0, 8);
                ms.Write(new byte[15], 0, 15);
                ms.Write(new byte[] { 0x01, 0x00, 0x00 }, 0, 3);
            }

            byte[] textBytes = Encoding.Unicode.GetBytes(cellText);
            ms.Write(BitConverter.GetBytes((uint)cellText.Length), 0, 4);
            ms.Write(textBytes, 0, textBytes.Length);
            ms.Write(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, 0, 4);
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
