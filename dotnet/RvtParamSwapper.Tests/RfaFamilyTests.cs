using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;
using Xunit;

namespace RvtParamSwapper.Tests
{
    public sealed class RfaFamilyTests
    {
        private const string GuidB = "22222222-aaaa-bbbb-cccc-222222222222";
        private const string GuidC = "33333333-aaaa-bbbb-cccc-333333333333";

        [Fact]
        public void RfaFixturesEccAndEnvelopesMatchByteExactParity()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string windowRfa, "fixtures", "real", "\u041E\u043A\u043D\u043E_B.rfa") ||
                !TestPaths.TryGetLocalFixturePath(out string tagRfa, "fixtures", "real", "\u041C\u0430\u0440\u043A\u0430_B.rfa"))
            {
                return;
            }

            string[] rfaPaths = { windowRfa, tagRfa };

            int eccStreamsChecked = 0;
            foreach (string rfaPath in rfaPaths)
            {
                string name = Path.GetFileName(rfaPath);
                OleContainerSummary summary = OleStreamManager.InspectContainer(rfaPath);
                Assert.NotNull(summary.BasicFileInfo);
                Assert.Contains("2024", summary.BasicFileInfo!.RevitVersion ?? string.Empty);
                Assert.False(summary.BasicFileInfo.IsWorkshared);

                foreach (var stream in summary.Streams)
                {
                    if (!stream.Path.StartsWith("Partitions/", StringComparison.Ordinal) &&
                        !stream.Path.StartsWith("Global/", StringComparison.Ordinal) &&
                        stream.Path != "Formats/Latest" &&
                        stream.Path != "TransmissionData")
                    {
                        continue;
                    }

                    byte[] raw = OleStreamManager.ReadStream(rfaPath, stream.Path);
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
                    }

                    DecodedStream dec = RevitStreamCodec.DecodeStream(stream.Path, raw);
                    if (stream.Path.StartsWith("Partitions/", StringComparison.Ordinal) && dec.Chunks.Count > 0)
                    {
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

            Assert.True(eccStreamsChecked >= 12, $"Expected >=12 ECC streams across local RFA fixtures, got {eccStreamsChecked}");
        }

        [Fact]
        public void RfaFamiliesInspectPatchAndCompareEndToEnd()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string oknoB, "fixtures", "real", "\u041E\u043A\u043D\u043E_B.rfa") ||
                !TestPaths.TryGetLocalFixturePath(out string markaB, "fixtures", "real", "\u041C\u0430\u0440\u043A\u0430_B.rfa"))
            {
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "RvtParamSwapperRfaTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                string fopPath = Path.Combine(tempDir, "fop_rfa_test.txt");
                File.WriteAllText(
                    fopPath,
                    "# This is a Revit shared parameter file.\n" +
                    "*META\tVERSION\tMINVERSION\n" +
                    "META\t2\t1\n" +
                    "*GROUP\tID\tNAME\n" +
                    "GROUP\t1\tTestGroup\n" +
                    "*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE\n" +
                    $"PARAM\t{GuidC}\tTestParam_VeryLongName_C\tLENGTH\t\t1\t1\tRFA Test Description C\t1\t0\n",
                    new UTF8Encoding(false));

                var mapping = new MappingSpec
                {
                    Mappings = new List<MappingEntry>
                    {
                        new MappingEntry
                        {
                            OldGuid = GuidB,
                            NewGuid = GuidC,
                            OldName = "TestParam_B",
                            NewName = "TestParam_VeryLongName_C",
                            PatchName = true
                        }
                    }
                };

                var options = new PatchOptions
                {
                    PatchVariableLengthNames = true,
                    UpdateTagLabelPreviews = true,
                    UpdateDescriptions = true,
                    FopPath = fopPath
                };

                // 1. Window family (.rfa)
                BinaryParamInventory invOknoOrig = RvtParamBinaryInspector.ExtractFromRvt(oknoB);
                var oknoRec = Assert.Single(invOknoOrig.ActiveRecords());
                Assert.Equal(7246L, oknoRec.ElementId);
                Assert.Equal(GuidB, oknoRec.Guid);
                Assert.Equal("TestParam_B", oknoRec.Name);

                string oknoOut = Path.Combine(tempDir, "Window_C.rfa");
                PatchReport repOkno = RvtGuidPatcher.Patch(oknoB, oknoOut, mapping, options);
                Assert.True(repOkno.Verified);
                Assert.True(repOkno.TotalReplacements >= 3);
                Assert.True(repOkno.EnvelopesUpdated >= 1);
                Assert.Equal(1, repOkno.DescriptionsUpdated);

                BinaryParamInventory invOknoPatched = RvtParamBinaryInspector.ExtractFromRvt(oknoOut);
                var oknoPatchedRec = Assert.Single(invOknoPatched.ActiveRecords());
                Assert.Equal(GuidC, oknoPatchedRec.Guid);
                Assert.Equal("TestParam_VeryLongName_C", oknoPatchedRec.Name);
                Assert.Equal("RFA Test Description C", oknoPatchedRec.Description);

                OfflineCompareReport cmpOkno = OfflineSwapComparer.Compare(oknoB, oknoOut, mapping);
                Assert.True(cmpOkno.Passed, string.Join("; ", cmpOkno.Errors));

                // 2. Tag family (.rfa with Secondary Cache slots & RTF preview)
                BinaryParamInventory invMarkaOrig = RvtParamBinaryInspector.ExtractFromRvt(markaB);
                var markaRec = Assert.Single(invMarkaOrig.ActiveRecords());
                Assert.Equal(7246L, markaRec.ElementId);
                Assert.Equal(GuidB, markaRec.Guid);

                string markaOut = Path.Combine(tempDir, "Tag_C.rfa");
                PatchReport repMarka = RvtGuidPatcher.Patch(markaB, markaOut, mapping, options);
                Assert.True(repMarka.Verified);
                Assert.True(repMarka.EnvelopesUpdated >= 2);
                Assert.Equal(1, repMarka.DescriptionsUpdated);
                Assert.Equal(1, repMarka.SecondaryCaches.TagLabelParamSlotsUpdated);
                Assert.Equal(1, repMarka.SecondaryCaches.TagLabelDisplaySlotsUpdated);
                Assert.Equal(1, repMarka.SecondaryCaches.TagLabelRtfPreviewsUpdated);

                BinaryParamInventory invMarkaPatched = RvtParamBinaryInspector.ExtractFromRvt(markaOut);
                var markaPatchedRec = Assert.Single(invMarkaPatched.ActiveRecords());
                Assert.Equal(GuidC, markaPatchedRec.Guid);
                Assert.Equal("TestParam_VeryLongName_C", markaPatchedRec.Name);
                Assert.Equal("RFA Test Description C", markaPatchedRec.Description);

                OfflineCompareReport cmpMarka = OfflineSwapComparer.Compare(markaB, markaOut, mapping);
                Assert.True(cmpMarka.Passed, string.Join("; ", cmpMarka.Errors));
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
                }
                catch
                {
                    // Ignore cleanup locks
                }
            }
        }
    }
}
