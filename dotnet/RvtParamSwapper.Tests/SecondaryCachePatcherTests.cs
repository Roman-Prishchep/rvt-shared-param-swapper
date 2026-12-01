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
    public sealed class SecondaryCachePatcherTests
    {
        private const string GuidB = "22222222-aaaa-bbbb-cccc-222222222222";
        private const string GuidC = "33333333-aaaa-bbbb-cccc-333333333333";

        [Fact]
        public void ViewScheduleDoubleGuardRequiresMatchingElementIdAndCurrentText()
        {
            // Build synthetic ViewSchedule containing 3 fields:
            //  - Field 1: eid=7246 heading="TestParam_B" (should patch)
            //  - Field 2: eid=9999 heading="TestParam_B" (same name, different ElementId -> MUST NOT touch!)
            //  - Field 3: eid=7247 heading="User_Custom_Header" (manual override -> SkippedManualOverride)
            // Plus TableSectionData header cells for the first 3 columns.
            using var bodyMs = new MemoryStream();
            void WriteBytes(byte[] b) => bodyMs.Write(b, 0, b.Length);
            void WriteU32(uint v) => WriteBytes(BitConverter.GetBytes(v));

            WriteU32(0x12345678); // preamble
            WriteScheduleField(bodyMs, "TestParam_B", 7246UL);
            WriteScheduleField(bodyMs, "TestParam_B", 9999UL);
            WriteScheduleField(bodyMs, "User_Custom_Header", 7247UL);
            WriteScheduleHeaderCell(bodyMs, "TestParam_B");
            WriteScheduleHeaderCell(bodyMs, "TestParam_B");
            WriteScheduleHeaderCell(bodyMs, "User_Custom_Header");

            byte[] chunk = ElementEnvelopeCodec.RebuildEnvelope(4454UL, bodyMs.ToArray(), computeAdler32: true);
            Assert.True(ElementEnvelopeCodec.TryParseChunk(chunk, out var parsed));
            ElementEnvelope env = Assert.Single(parsed.Envelopes);

            var targets = new List<SecondaryCacheTarget>
            {
                new SecondaryCacheTarget { ElementId = 7246UL, OldGuid = GuidB, NewGuid = GuidC, OldName = "TestParam_B", NewName = "TestParam_VeryLongName_C" },
                new SecondaryCacheTarget { ElementId = 7247UL, OldGuid = GuidB, NewGuid = GuidC, OldName = "TestParam_B", NewName = "New_7247" }
            };

            var edits = new List<BufferEdit>();
            var counters = new SecondaryCacheCounters();
            SecondaryCachePatcher.CollectEditsForEnvelope(
                chunk,
                env,
                targets,
                new SecondaryCacheOptions { UpdateScheduleHeaders = true },
                edits,
                counters);

            Assert.Equal(1, counters.ScheduleFieldsUpdated);
            Assert.Equal(1, counters.ScheduleHeaderCellsUpdated);
            Assert.Equal(1, counters.SkippedManualOverride);
            Assert.Equal(2, edits.Count);
            Assert.All(edits, ed => Assert.Equal(7246L, ed.ElementId));

            var envMap = new Dictionary<int, ElementEnvelope> { [env.EnvStart] = env };
            BufferPatchResult patched = NamePatcher.ApplyEditsWithEnvelopes(chunk, edits, envMap);
            Assert.Equal(1, patched.EnvelopesUpdated);
            Assert.True(ElementEnvelopeCodec.TryParseChunk(patched.Data, out var postParsed));
            ElementEnvelope postEnv = Assert.Single(postParsed.Envelopes);
            Assert.True(postEnv.HasValidAdler32);

            string postUtf16 = Encoding.Unicode.GetString(patched.Data, postEnv.BodyStart, postEnv.RecSize);
            Assert.Contains("TestParam_VeryLongName_C", postUtf16);
            Assert.Contains("User_Custom_Header", postUtf16);
            // Second field (eid=9999) still retains "TestParam_B"
            Assert.Contains("TestParam_B", postUtf16);
            Assert.DoesNotContain("New_7247", postUtf16);
        }

        [Fact]
        public void TagLabelAndRtfPatchingHandlesAsciiCyrillicHexAndManualOverrides()
        {
            // 1. Direct RTF tests (ASCII, Cyrillic \uN?, Cyrillic \'hh cp1251, \u1055\'ef fallback, manual override, malformed)
            byte[] asciiRtf = Encoding.ASCII.GetBytes("{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Arial;}}\\pard\\f0\\fs24 TestParam_B\\par}\r\n\0");
            Assert.True(SecondaryCachePatcher.TryPatchRtfBytes(asciiRtf, "TestParam_B", "TestParam_VeryLongName_C", out byte[]? outAscii, out _));
            Assert.Contains("TestParam_VeryLongName_C", Encoding.ASCII.GetString(outAscii!));
            Assert.EndsWith("}\r\n\0", Encoding.ASCII.GetString(outAscii!));

            byte[] cyrHexRtf = Encoding.ASCII.GetBytes("{\\rtf1\\ansi\\ansicpg1251\\deff0{\\fonttbl{\\f0 Arial;}}\\uc1\\pard\\f0 \\'cc\\'e0\\'f0\\'ea\\'e0\\par}\r\n\0");
            Assert.True(SecondaryCachePatcher.TryPatchRtfBytes(cyrHexRtf, "Марка", "Новое_Имя_123", out byte[]? outCyr, out _));
            string cyrAscii = Encoding.ASCII.GetString(outCyr!);
            Assert.Contains("\\u", cyrAscii);
            // Round-trip via TryPatchRtfBytes back from \uN?
            Assert.True(SecondaryCachePatcher.TryPatchRtfBytes(outCyr!, "Новое_Имя_123", "Короткое", out byte[]? outCyrBack, out _));
            Assert.True(SecondaryCachePatcher.TryPatchRtfBytes(outCyrBack!, "Короткое", "End", out byte[]? outEnd, out _));
            Assert.Contains("End\\par", Encoding.ASCII.GetString(outEnd!));

            // \uN\'hh fallback test: make sure \'ff after \u1055 does NOT dangle after replacement
            byte[] mixedFallbackRtf = Encoding.ASCII.GetBytes("{\\rtf1\\ansicpg1251\\uc1 \\u1055\\'ef\\par}\r\n\0");
            Assert.True(SecondaryCachePatcher.TryPatchRtfBytes(mixedFallbackRtf, "П", "OK", out byte[]? outMixed, out _));
            Assert.Equal("{\\rtf1\\ansicpg1251\\uc1 OK\\par}\r\n\0", Encoding.ASCII.GetString(outMixed!));

            // Manual override in RTF
            byte[] overrideRtf = Encoding.ASCII.GetBytes("{\\rtf1\\ansi CustomText\\par}\r\n\0");
            Assert.False(SecondaryCachePatcher.TryPatchRtfBytes(overrideRtf, "TestParam_B", "NewName", out _, out string? reason1));
            Assert.Equal("MANUAL_OVERRIDE", reason1);

            // Malformed RTF -> fail closed safely
            byte[] malformedRtf = Encoding.ASCII.GetBytes("{\\rtf1\\ansi TestParam_B\\par");
            Assert.False(SecondaryCachePatcher.TryPatchRtfBytes(malformedRtf, "TestParam_B", "NewName", out _, out string? reason2));
            Assert.NotNull(reason2);

            // 2. Full synthetic TagLabel envelope update (display twin-len + bound LabelParameter + RTF preview)
            using var tagMs = new MemoryStream();
            byte[] oldU16 = Encoding.Unicode.GetBytes("TestParam_B");
            void W(byte[] b) => tagMs.Write(b, 0, b.Length);
            void WU32(uint v) => W(BitConverter.GetBytes(v));
            void WU64(ulong v) => W(BitConverter.GetBytes(v));

            WU32(0x11223344);
            // Twin-length display slot
            WU32(1u);
            WU32(11u);
            W(oldU16);
            WU32(11u);
            // Some filler
            WU64(0);
            // Bound LabelParameter slot: [u32 len][UTF-16LE][12B bridge][uint64 7246]
            WU32(11u);
            W(oldU16);
            W(new byte[] { 0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });
            WU64(7246UL);
            WU32(0);
            // RTF block
            WU32((uint)asciiRtf.Length);
            W(asciiRtf);

            byte[] tagChunk = ElementEnvelopeCodec.RebuildEnvelope(7342UL, tagMs.ToArray(), computeAdler32: true);
            Assert.True(ElementEnvelopeCodec.TryParseChunk(tagChunk, out var tagParsed));
            ElementEnvelope tagEnv = Assert.Single(tagParsed.Envelopes);

            var target = new SecondaryCacheTarget
            {
                ElementId = 7246UL,
                OldGuid = GuidB,
                NewGuid = GuidC,
                OldName = "TestParam_B",
                NewName = "TestParam_VeryLongName_C"
            };

            var edits = new List<BufferEdit>();
            var counters = new SecondaryCacheCounters();
            SecondaryCachePatcher.CollectEditsForEnvelope(
                tagChunk,
                tagEnv,
                new[] { target },
                new SecondaryCacheOptions { UpdateTagLabelPreviews = true },
                edits,
                counters);

            Assert.Equal(1, counters.TagLabelParamSlotsUpdated);
            Assert.Equal(1, counters.TagLabelDisplaySlotsUpdated);
            Assert.Equal(1, counters.TagLabelRtfPreviewsUpdated);
            Assert.Equal(3, edits.Count);

            BufferPatchResult res = NamePatcher.ApplyEditsWithEnvelopes(tagChunk, edits, new Dictionary<int, ElementEnvelope> { [tagEnv.EnvStart] = tagEnv });
            Assert.True(ElementEnvelopeCodec.TryParseChunk(res.Data, out var postTag));
            Assert.True(Assert.Single(postTag.Envelopes).HasValidAdler32);
        }

        [Fact]
        public void ModelBLiveSecondaryCachesDefaultOffAndOptInOn()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelB, "fixtures", "real", "Model_B.rvt"))
            {
                return;
            }
            string tempDir = Path.Combine(Path.GetTempPath(), "RvtParamSwapperSecTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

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

                // 1. Default OFF: Partitions/8 untouched & SecondaryCaches counts == 0
                string outOff = Path.Combine(tempDir, "modelB_sec_off.rvt");
                PatchReport repOff = RvtGuidPatcher.Patch(
                    modelB,
                    outOff,
                    mapping,
                    new PatchOptions { PatchVariableLengthNames = true });

                Assert.True(repOff.Verified);
                Assert.False(repOff.UpdateScheduleHeaders);
                Assert.False(repOff.UpdateTagLabelPreviews);
                Assert.Equal(0, repOff.SecondaryCaches.ScheduleFieldsUpdated);
                Assert.Equal(0, repOff.SecondaryCaches.ScheduleHeaderCellsUpdated);
                Assert.Equal(0, repOff.SecondaryCaches.TagLabelParamSlotsUpdated);
                Assert.Equal(0, repOff.SecondaryCaches.TagLabelDisplaySlotsUpdated);
                Assert.Equal(0, repOff.SecondaryCaches.TagLabelRtfPreviewsUpdated);
                Assert.DoesNotContain("Partitions/8", repOff.ModifiedStreams);
                Assert.Equal(
                    OleStreamManager.ReadStream(modelB, "Partitions/8"),
                    OleStreamManager.ReadStream(outOff, "Partitions/8"));

                // 2. Opt-in ON: Partitions/8 schedules (eid=4454, 7231) and Partitions/7 tag (eid=7342) updated cleanly
                string outOn = Path.Combine(tempDir, "modelB_sec_on.rvt");
                PatchReport repOn = RvtGuidPatcher.Patch(
                    modelB,
                    outOn,
                    mapping,
                    new PatchOptions
                    {
                        PatchVariableLengthNames = true,
                        UpdateScheduleHeaders = true,
                        UpdateTagLabelPreviews = true
                    });

                Assert.True(repOn.Verified);
                Assert.True(repOn.UpdateScheduleHeaders);
                Assert.True(repOn.UpdateTagLabelPreviews);
                Assert.True(repOn.SecondaryCaches.ScheduleFieldsUpdated >= 2);
                Assert.True(repOn.SecondaryCaches.ScheduleHeaderCellsUpdated >= 2);
                Assert.Equal(1, repOn.SecondaryCaches.TagLabelParamSlotsUpdated);
                Assert.Equal(1, repOn.SecondaryCaches.TagLabelDisplaySlotsUpdated);
                Assert.Equal(1, repOn.SecondaryCaches.TagLabelRtfPreviewsUpdated);
                Assert.Contains("Partitions/7", repOn.ModifiedStreams);
                Assert.Contains("Partitions/8", repOn.ModifiedStreams);

                // Validate Partitions/7 & Partitions/8 full decode + Adler32 + ECC + historical eid=2823 untouched
                foreach (string sp in new[] { "Partitions/6", "Partitions/7", "Partitions/8" })
                {
                    byte[] raw = OleStreamManager.ReadStream(outOn, sp);
                    DecodedStream dec = RevitStreamCodec.DecodeStream(sp, raw);
                    Assert.True(dec.HadEcc);
                    foreach (var chunk in dec.Chunks)
                    {
                        if (chunk.Flags != 0x66u) continue;
                        if (ElementEnvelopeCodec.TryParseChunk(chunk.Payload, out var parsed))
                        {
                            Assert.All(parsed.Envelopes, e => Assert.True(e.HasValidAdler32));
                        }
                    }
                }

                // Partitions/6 must be bit-for-bit identical (historical eid=2823 TestParam_A untouched)
                Assert.Equal(
                    OleStreamManager.ReadStream(modelB, "Partitions/6"),
                    OleStreamManager.ReadStream(outOn, "Partitions/6"));

                // Check eid=7342 RTF in Partitions/7 contains TestParam_VeryLongName_C and does NOT contain TestParam_B
                DecodedStream p7Out = RevitStreamCodec.DecodeStream("Partitions/7", OleStreamManager.ReadStream(outOn, "Partitions/7"));
                var tagMatch = p7Out.Chunks
                    .Where(c => c.Flags == 0x66u)
                    .SelectMany(c => ElementEnvelopeCodec.TryParseChunk(c.Payload, out var p)
                        ? p.Envelopes.Select(e => (Chunk: c, Env: e))
                        : Enumerable.Empty<(StreamChunk Chunk, ElementEnvelope Env)>())
                    .FirstOrDefault(x => x.Env.ElementId == 7342UL);
                Assert.NotNull(tagMatch.Env);
                Assert.NotNull(tagMatch.Chunk);
                string tagAscii = Encoding.UTF8.GetString(tagMatch.Chunk.Payload, tagMatch.Env.BodyStart, tagMatch.Env.RecSize);
                Assert.Contains("TestParam_VeryLongName_C", tagAscii);
                Assert.DoesNotContain("TestParam_B", tagAscii);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ModelBCombinedLiveViewScheduleUpdatesSampleHeadingAndCellAndPreservesOtherComponents()
        {
            if (!TestPaths.TryGetLocalFixturePath(out string modelBCombined, "fixtures", "real", "Model_B_combined.rvt"))
            {
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "RvtParamSwapperCombinedTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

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

                string patchedPath = Path.Combine(tempDir, "Model_B_combined_patched_to_C.rvt");
                PatchReport rep = RvtGuidPatcher.Patch(
                    modelBCombined,
                    patchedPath,
                    mapping,
                    new PatchOptions
                    {
                        PatchVariableLengthNames = true,
                        UpdateScheduleHeaders = true,
                        UpdateTagLabelPreviews = true
                    });

                Assert.True(rep.Verified);
                Assert.True(rep.SecondaryCaches.CombinedScheduleSampleValuesUpdated >= 1);
                Assert.True(rep.SecondaryCaches.ScheduleFieldsUpdated >= 2);
                Assert.True(rep.SecondaryCaches.ScheduleHeaderCellsUpdated >= 2);
                Assert.Contains("Partitions/9", rep.ModifiedStreams);

                // Verify ECC, uncomp_sz, and Adler32 across all Partitions/* (matching ModelBLiveSecondaryCachesDefaultOffAndOptInOn)
                foreach (string sp in new[] { "Partitions/6", "Partitions/7", "Partitions/8", "Partitions/9" })
                {
                    byte[] raw = OleStreamManager.ReadStream(patchedPath, sp);
                    DecodedStream dec = RevitStreamCodec.DecodeStream(sp, raw);
                    Assert.True(dec.HadEcc);
                    foreach (var chunk in dec.Chunks)
                    {
                        if (chunk.Flags != 0x66u) continue;
                        if (ElementEnvelopeCodec.TryParseChunk(chunk.Payload, out var parsed))
                        {
                            Assert.All(parsed.Envelopes, e => Assert.True(e.HasValidAdler32));
                            if (chunk.UncompSz.HasValue)
                            {
                                Assert.Equal((uint)parsed.Envelopes.Sum(e => e.RecSize), chunk.UncompSz.Value);
                            }
                        }
                        else if (sp == "Partitions/9")
                        {
                            Assert.Fail("Expected Partitions/9 chunk to parse cleanly as ElementEnvelope.");
                        }
                    }
                }

                // Inspect Partitions/9 ViewSchedule eid=4454 to confirm combined SampleValue, ColumnHeading, and TableSectionData cell updated
                DecodedStream p9Out = RevitStreamCodec.DecodeStream("Partitions/9", OleStreamManager.ReadStream(patchedPath, "Partitions/9"));
                var schedMatch = p9Out.Chunks
                    .Where(c => c.Flags == 0x66u)
                    .SelectMany(c => ElementEnvelopeCodec.TryParseChunk(c.Payload, out var p)
                        ? p.Envelopes.Select(e => (Chunk: c, Env: e))
                        : Enumerable.Empty<(StreamChunk Chunk, ElementEnvelope Env)>())
                    .FirstOrDefault(x => x.Env.ElementId == 4454UL);
                Assert.NotNull(schedMatch.Env);
                Assert.NotNull(schedMatch.Chunk);

                string schedText = Encoding.Unicode.GetString(schedMatch.Chunk.Payload, schedMatch.Env.BodyStart, schedMatch.Env.RecSize);
                Assert.Contains("TestParam_VeryLongName_C/Марка/", schedText);
                Assert.DoesNotContain("TestParam_B/Марка/", schedText);
                Assert.DoesNotContain("TestParam_B", schedText);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void CombinedScheduleFieldProtectsHomonymsByElementId()
        {
            using var bodyMs = new MemoryStream();
            bodyMs.Write(BitConverter.GetBytes(0x12345678u), 0, 4);
            WriteCombinedScheduleField(
                bodyMs,
                "DupParam/DupParam/",
                new[]
                {
                    ("DupParam", string.Empty, "DupParam", "/", string.Empty, -100L, 7246L),
                    ("DupParam", string.Empty, "DupParam", "/", string.Empty, -100L, 9999L)
                });
            WriteScheduleHeaderCell(bodyMs, "DupParam/DupParam/");

            byte[] chunk = ElementEnvelopeCodec.RebuildEnvelope(4454UL, bodyMs.ToArray(), computeAdler32: true);
            Assert.True(ElementEnvelopeCodec.TryParseChunk(chunk, out var parsed));
            ElementEnvelope env = Assert.Single(parsed.Envelopes);

            var targets = new List<SecondaryCacheTarget>
            {
                new SecondaryCacheTarget
                {
                    ElementId = 7246UL,
                    OldGuid = GuidB,
                    NewGuid = GuidC,
                    OldName = "DupParam",
                    NewName = "RenamedParam"
                }
            };

            var edits = new List<BufferEdit>();
            var counters = new SecondaryCacheCounters();
            SecondaryCachePatcher.CollectEditsForEnvelope(
                chunk,
                env,
                targets,
                new SecondaryCacheOptions { UpdateScheduleHeaders = true },
                edits,
                counters);

            Assert.Equal(1, counters.CombinedScheduleSampleValuesUpdated);
            Assert.Equal(1, counters.CombinedScheduleParamNamesUpdated);
            Assert.Equal(1, counters.ScheduleFieldsUpdated);
            Assert.Equal(1, counters.ScheduleHeaderCellsUpdated);
            Assert.Equal(0, counters.SkippedManualOverride);
            Assert.All(edits, ed => Assert.Equal(7246L, ed.ElementId));

            var envMap = new Dictionary<int, ElementEnvelope> { [env.EnvStart] = env };
            BufferPatchResult patched = NamePatcher.ApplyEditsWithEnvelopes(chunk, edits, envMap);
            Assert.True(ElementEnvelopeCodec.TryParseChunk(patched.Data, out var postParsed));
            ElementEnvelope postEnv = Assert.Single(postParsed.Envelopes);
            Assert.True(postEnv.HasValidAdler32);

            string postUtf16 = Encoding.Unicode.GetString(patched.Data, postEnv.BodyStart, postEnv.RecSize);
            Assert.Contains("RenamedParam/DupParam/", postUtf16);
            Assert.DoesNotContain("DupParam/DupParam/", postUtf16);
            // Slot 9999 must still retain "DupParam" (not overwritten to RenamedParam/RenamedParam/)
            Assert.DoesNotContain("RenamedParam/RenamedParam/", postUtf16);
        }

        [Fact]
        public void CombinedScheduleFieldRespectsManualSampleAndHeadingOverrides()
        {
            // Case 1: SampleValue manually customized -> SampleValue & ColumnHeading stay untouched, SkippedManualOverride++
            using var ms1 = new MemoryStream();
            ms1.Write(BitConverter.GetBytes(0x11112222u), 0, 4);
            WriteCombinedScheduleField(
                ms1,
                "CustomSample/Марка/",
                new[]
                {
                    ("TestParam_B", string.Empty, "CustomSample", "/", string.Empty, -100L, 7246L),
                    ("Марка", string.Empty, "Марка", "/", string.Empty, -100L, -1001203L)
                });
            WriteScheduleHeaderCell(ms1, "CustomSample/Марка/");

            byte[] chunk1 = ElementEnvelopeCodec.RebuildEnvelope(4454UL, ms1.ToArray(), computeAdler32: true);
            Assert.True(ElementEnvelopeCodec.TryParseChunk(chunk1, out var parsed1));
            var target = new SecondaryCacheTarget
            {
                ElementId = 7246UL,
                OldGuid = GuidB,
                NewGuid = GuidC,
                OldName = "TestParam_B",
                NewName = "TestParam_VeryLongName_C"
            };

            var edits1 = new List<BufferEdit>();
            var counters1 = new SecondaryCacheCounters();
            SecondaryCachePatcher.CollectEditsForEnvelope(
                chunk1,
                parsed1.Envelopes[0],
                new[] { target },
                new SecondaryCacheOptions { UpdateScheduleHeaders = true },
                edits1,
                counters1);

            Assert.Equal(0, counters1.CombinedScheduleSampleValuesUpdated);
            Assert.Equal(0, counters1.ScheduleFieldsUpdated);
            Assert.Equal(0, counters1.ScheduleHeaderCellsUpdated);
            Assert.Equal(1, counters1.SkippedManualOverride);
            var patched1 = NamePatcher.ApplyEditsWithEnvelopes(
                chunk1,
                edits1,
                new Dictionary<int, ElementEnvelope> { [parsed1.Envelopes[0].EnvStart] = parsed1.Envelopes[0] });
            string text1 = Encoding.Unicode.GetString(patched1.Data);
            Assert.Contains("CustomSample/Марка/", text1);
            Assert.DoesNotContain("TestParam_VeryLongName_C/Марка/", text1);

            // Case 2: SampleValue matches OldName, but ColumnHeading was manually customized -> SampleValue updates, ColumnHeading & Cell untouched
            using var ms2 = new MemoryStream();
            ms2.Write(BitConverter.GetBytes(0x33334444u), 0, 4);
            WriteCombinedScheduleField(
                ms2,
                "Manual Column Title",
                new[]
                {
                    ("TestParam_B", string.Empty, "TestParam_B", "/", string.Empty, -100L, 7246L),
                    ("Марка", string.Empty, "Марка", "/", string.Empty, -100L, -1001203L)
                });
            WriteScheduleHeaderCell(ms2, "Manual Column Title");

            byte[] chunk2 = ElementEnvelopeCodec.RebuildEnvelope(4454UL, ms2.ToArray(), computeAdler32: true);
            Assert.True(ElementEnvelopeCodec.TryParseChunk(chunk2, out var parsed2));

            var edits2 = new List<BufferEdit>();
            var counters2 = new SecondaryCacheCounters();
            SecondaryCachePatcher.CollectEditsForEnvelope(
                chunk2,
                parsed2.Envelopes[0],
                new[] { target },
                new SecondaryCacheOptions { UpdateScheduleHeaders = true },
                edits2,
                counters2);

            Assert.Equal(1, counters2.CombinedScheduleSampleValuesUpdated);
            Assert.Equal(0, counters2.ScheduleFieldsUpdated);
            Assert.Equal(0, counters2.ScheduleHeaderCellsUpdated);
            Assert.Equal(1, counters2.SkippedManualOverride);
            var patched2 = NamePatcher.ApplyEditsWithEnvelopes(
                chunk2,
                edits2,
                new Dictionary<int, ElementEnvelope> { [parsed2.Envelopes[0].EnvStart] = parsed2.Envelopes[0] });
            string text2 = Encoding.Unicode.GetString(patched2.Data);
            Assert.Contains("Manual Column Title", text2);
            Assert.DoesNotContain("TestParam_VeryLongName_C/Марка/", text2);
        }

        private static void WriteCombinedScheduleField(
            MemoryStream ms,
            string heading,
            IReadOnlyList<(string ParamName, string Prefix, string Sample, string Separator, string Suffix, long CatFlag, long ParamEid)> components)
        {
            void WriteStr(string s)
            {
                byte[] u16 = Encoding.Unicode.GetBytes(s);
                ms.Write(BitConverter.GetBytes((uint)s.Length), 0, 4);
                if (u16.Length > 0) ms.Write(u16, 0, u16.Length);
            }

            WriteStr(heading);
            ms.Write(BitConverter.GetBytes((uint)components.Count), 0, 4);
            foreach (var c in components)
            {
                WriteStr(c.ParamName);
                WriteStr(c.Prefix);
                WriteStr(c.Sample);
                WriteStr(c.Separator);
                WriteStr(c.Suffix);
                ms.Write(BitConverter.GetBytes(c.CatFlag), 0, 8);
                ms.Write(BitConverter.GetBytes(c.ParamEid), 0, 8);
            }

            // 12 zero bytes + standard 58-byte tail + 8B Field ParamElementId (-1)
            byte[] tail = new byte[78];
            // +12..+18: FF FF FF FF EC 0F
            tail[12] = 0xFF; tail[13] = 0xFF; tail[14] = 0xFF; tail[15] = 0xFF; tail[16] = 0xEC; tail[17] = 0x0F;
            // +22..+26: FF FF FF FF
            tail[22] = 0xFF; tail[23] = 0xFF; tail[24] = 0xFF; tail[25] = 0xFF;
            // +36..+42: FF FF FF FF EC 0F
            tail[36] = 0xFF; tail[37] = 0xFF; tail[38] = 0xFF; tail[39] = 0xFF; tail[40] = 0xEC; tail[41] = 0x0F;
            // +58..+66: Field ParamElementId = -1 (0xFFFFFFFFFFFFFFFF)
            Buffer.BlockCopy(BitConverter.GetBytes(-1L), 0, tail, 58, 8);
            ms.Write(tail, 0, tail.Length);
        }

        private static void WriteScheduleField(MemoryStream ms, string heading, ulong paramEid)
        {
            byte[] u16 = Encoding.Unicode.GetBytes(heading);
            byte[] len = BitConverter.GetBytes((uint)heading.Length);
            ms.Write(len, 0, 4);
            ms.Write(u16, 0, u16.Length);

            byte[] footer = new byte[70];
            // +16..+22: FF FF FF FF EC 0F
            footer[16] = 0xFF; footer[17] = 0xFF; footer[18] = 0xFF; footer[19] = 0xFF; footer[20] = 0xEC; footer[21] = 0x0F;
            // +26..+30: FF FF FF FF
            footer[26] = 0xFF; footer[27] = 0xFF; footer[28] = 0xFF; footer[29] = 0xFF;
            // +40..+46: FF FF FF FF EC 0F
            footer[40] = 0xFF; footer[41] = 0xFF; footer[42] = 0xFF; footer[43] = 0xFF; footer[44] = 0xEC; footer[45] = 0x0F;
            // +62..+70: paramEid
            Buffer.BlockCopy(BitConverter.GetBytes(paramEid), 0, footer, 62, 8);
            ms.Write(footer, 0, footer.Length);
        }

        private static void WriteScheduleHeaderCell(MemoryStream ms, string cellText)
        {
            byte[] secMarker = { 0xFF, 0xFF, 0xFF, 0xFF, 0xEC, 0x0F };
            ms.Write(secMarker, 0, secMarker.Length);
            ms.Write(new byte[8], 0, 8);

            byte[] unit = Encoding.Unicode.GetBytes("autodesk.unit.unit:general-1.0.0");
            ms.Write(BitConverter.GetBytes((uint)(unit.Length / 2)), 0, 4);
            ms.Write(unit, 0, unit.Length);
            ms.Write(BitConverter.GetBytes(1.0), 0, 8);
            ms.Write(new byte[7], 0, 7);
            ms.Write(new byte[] { 0x01, 0x00, 0x00 }, 0, 3);

            byte[] textBytes = Encoding.Unicode.GetBytes(cellText);
            ms.Write(BitConverter.GetBytes((uint)cellText.Length), 0, 4);
            ms.Write(textBytes, 0, textBytes.Length);
            byte[] ffTail = new byte[16];
            for (int i = 0; i < 16; i++) ffTail[i] = 0xFF;
            ms.Write(ffTail, 0, ffTail.Length);
        }
    }
}
