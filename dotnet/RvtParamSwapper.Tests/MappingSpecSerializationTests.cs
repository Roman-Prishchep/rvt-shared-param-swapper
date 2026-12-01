using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using RvtParamSwapper.Core.Models;
using Xunit;

namespace RvtParamSwapper.Tests
{
    public sealed class MappingSpecSerializationTests
    {
        [Fact]
        public void ImportsSemicolonUtf8BomCsvAndExportsBack()
        {
            const string g1 = "11111111-aaaa-bbbb-cccc-111111111111";
            const string g2 = "22222222-aaaa-bbbb-cccc-222222222222";

            var tempDir = Path.Combine(Path.GetTempPath(), "RvtParamSwapperTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var csvPath = Path.Combine(tempDir, "mapping_semicolon.csv");
                var csvContent =
                    "old_guid;new_guid;old_name;new_name;data_type;element_id;patch_name\r\n" +
                    $"{g1};{g2};GP_Длина;UZ_Длина_Расширенная;LENGTH;7246;true\r\n";
                File.WriteAllText(csvPath, csvContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

                var spec = MappingSpec.LoadFromFile(csvPath);
                Assert.Single(spec.Mappings);
                Assert.Equal(g1, spec.Mappings[0].OldGuid);
                Assert.Equal(g2, spec.Mappings[0].NewGuid);
                Assert.Equal("GP_Длина", spec.Mappings[0].OldName);
                Assert.Equal("UZ_Длина_Расширенная", spec.Mappings[0].NewName);
                Assert.Equal("LENGTH", spec.Mappings[0].DataType);
                Assert.Equal(7246, spec.Mappings[0].ElementId);
                Assert.True(spec.Mappings[0].PatchName);
                Assert.False(spec.Options.UpdateScheduleHeaders);
                Assert.False(spec.Options.UpdateTagLabelPreviews);

                var outCsv = Path.Combine(tempDir, "roundtrip.csv");
                spec.SaveCsv(outCsv, ';');
                var rawOut = File.ReadAllBytes(outCsv);
                Assert.True(rawOut.Length >= 3 && rawOut[0] == 0xEF && rawOut[1] == 0xBB && rawOut[2] == 0xBF);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Fact]
        public void SerializesAndDeserializesOptionsWithDefaultsAndStrictValidation()
        {
            const string g1 = "22222222-aaaa-bbbb-cccc-222222222222";
            const string g2 = "33333333-aaaa-bbbb-cccc-333333333333";

            // 1. Legacy JSON without options -> defaults false
            const string legacyJson =
                "{\"schema_version\":\"1.0\",\"mappings\":[{\"old_guid\":\"" + g1 + "\",\"new_guid\":\"" + g2 + "\"}]}";
            var legacySpec = MappingSpec.FromJson(legacyJson);
            Assert.False(legacySpec.Options.UpdateScheduleHeaders);
            Assert.False(legacySpec.Options.UpdateTagLabelPreviews);
            Assert.False(legacySpec.Options.UpdateDescriptions);

            // 2. Round-trip with explicit options
            var spec = new MappingSpec
            {
                SchemaVersion = "1.0",
                SourceProject = "Model_B.rvt",
                RevitVersion = "2024",
                Options = new MappingOptions
                {
                    UpdateScheduleHeaders = true,
                    UpdateTagLabelPreviews = false,
                    UpdateDescriptions = true
                },
                Mappings =
                {
                    new MappingEntry
                    {
                        OldGuid = g1,
                        NewGuid = g2,
                        OldName = "TestParam_B",
                        NewName = "TestParam_VeryLongName_C",
                        DataType = "LENGTH",
                        ElementId = 7246,
                        PatchName = true
                    }
                }
            };

            var serialized = spec.ToJson();
            using (var doc = JsonDocument.Parse(serialized))
            {
                var opts = doc.RootElement.GetProperty("options");
                Assert.True(opts.GetProperty("update_schedule_headers").GetBoolean());
                Assert.False(opts.GetProperty("update_tag_label_previews").GetBoolean());
                Assert.True(opts.GetProperty("update_descriptions").GetBoolean());
            }

            var reloaded = MappingSpec.FromJson(serialized);
            Assert.True(reloaded.Options.UpdateScheduleHeaders);
            Assert.False(reloaded.Options.UpdateTagLabelPreviews);
            Assert.True(reloaded.Options.UpdateDescriptions);
            Assert.True(reloaded.Mappings[0].PatchName);

            // 3. Invalid boolean in options throws MappingContractException
            const string badOptsJson =
                "{\"schema_version\":\"1.0\",\"options\":{\"update_schedule_headers\":\"yes\"},\"mappings\":[{\"old_guid\":\"" + g1 + "\",\"new_guid\":\"" + g2 + "\"}]}";
            Assert.Throws<MappingContractException>(() => MappingSpec.FromJson(badOptsJson));
        }
    }
}
