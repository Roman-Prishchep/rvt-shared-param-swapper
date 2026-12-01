using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RvtParamSwapper.Core.Binary
{
    public sealed class SecondaryCacheOptions
    {
        public bool UpdateScheduleHeaders { get; set; }
        public bool UpdateTagLabelPreviews { get; set; }

        public bool IsEnabled => UpdateScheduleHeaders || UpdateTagLabelPreviews;
    }

    public sealed class SecondaryCacheTarget
    {
        public ulong ElementId { get; set; }
        public string OldGuid { get; set; } = string.Empty;
        public string NewGuid { get; set; } = string.Empty;
        public string OldName { get; set; } = string.Empty;
        public string NewName { get; set; } = string.Empty;
    }

    public sealed class SecondaryCacheCounters
    {
        public int ScheduleFieldsUpdated { get; set; }
        public int CombinedScheduleSampleValuesUpdated { get; set; }
        public int CombinedScheduleParamNamesUpdated { get; set; }
        public int ScheduleHeaderCellsUpdated { get; set; }
        public int TagLabelParamSlotsUpdated { get; set; }
        public int TagLabelDisplaySlotsUpdated { get; set; }
        public int TagLabelRtfPreviewsUpdated { get; set; }
        public int SkippedManualOverride { get; set; }
        public List<string> Warnings { get; } = new List<string>();
    }

    internal sealed class CombinedFieldComponent
    {
        public int ParamNameLenOffset { get; set; }
        public int ParamNameByteLen { get; set; }
        public string ParamName { get; set; } = string.Empty;
        public string Prefix { get; set; } = string.Empty;
        public int SampleLenOffset { get; set; }
        public int SampleByteLen { get; set; }
        public string SampleValue { get; set; } = string.Empty;
        public string Separator { get; set; } = string.Empty;
        public string Suffix { get; set; } = string.Empty;
        public long CategoryFlag { get; set; }
        public long ParamElementId { get; set; }
    }

    internal sealed class ScheduleFieldSlot
    {
        public int LenOffset { get; set; }
        public int ByteLen { get; set; }
        public string Heading { get; set; } = string.Empty;
        public ulong ParamElementId { get; set; }
        public bool IsCombined { get; set; }
        public List<CombinedFieldComponent> CombinedComponents { get; } = new List<CombinedFieldComponent>();
    }

    internal sealed class ScheduleHeaderCellSlot
    {
        public int LenOffset { get; set; }
        public int ByteLen { get; set; }
        public string Text { get; set; } = string.Empty;
    }

    /// <summary>
    /// Optional, strictly opt-in secondary name cache patcher for ViewSchedule column headings
    /// (including combined parameters) and Tag Family label preview texts/RTFs.
    /// Enforces simultaneous double guard: (1) ElementId binding AND (2) current_text == old_name.
    /// </summary>
    public static class SecondaryCachePatcher
    {
        public const string RepScheduleFieldHeading = "schedule_column_heading";
        public const string RepScheduleCombinedSampleValue = "schedule_combined_sample_value";
        public const string RepScheduleCombinedParamName = "schedule_combined_param_name";
        public const string RepScheduleTableCell = "schedule_table_header_cell";
        public const string RepTagLabelParam = "tag_label_param_utf16le";
        public const string RepTagLabelDisplay = "tag_label_display_utf16le";
        public const string RepTagLabelRtf = "tag_label_rtf_utf8";

        private static readonly byte[] TagBridgeMarker16 =
        {
            0x00, 0x00, 0x00, 0x00,
            0xFF, 0xFF, 0xFF, 0xFF,
            0x00, 0x00, 0x00, 0x00,
            0x01, 0x00, 0x00, 0x00
        };
        private static readonly byte[] TagBridgeMarker12 = { 0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };
        private static readonly byte[] RtfHeaderBytes = Encoding.ASCII.GetBytes("{\\rtf");
        private static readonly byte[] ScheduleLightSig = Encoding.Unicode.GetBytes("lightAndMaterialAccuracy");
        private static readonly byte[] UnitPrefixUtf16 = Encoding.Unicode.GetBytes("autodesk.unit.unit:");

        private sealed class ScheduleFieldLayout
        {
            public int Marker1Rel { get; set; }
            public int Ff4Rel { get; set; }
            public int Marker2Rel { get; set; }
            public int ParamEidRel { get; set; }
            public int ZerosLen { get; set; }
            public int FooterTotalLen { get; set; }
            public bool Is32Bit { get; set; }
            public bool CombinedComponentHasParamName { get; set; } = true;
            public bool TableCellHasForgeUnits { get; set; } = true;
            public int TableCellTrailingFfBytes { get; set; }
            public int? RevitYear { get; set; }
        }

#if !NETFRAMEWORK
        static SecondaryCachePatcher()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
#endif

        /// <summary>
        /// Scan a single element body (inside an ElementEnvelope) for secondary cache edits matching
        /// <paramref name="targets"/>, returning relative-to-chunk BufferEdits and updating counters.
        /// </summary>
        public static void CollectEditsForEnvelope(
            byte[] chunkBuf,
            ElementEnvelope env,
            IReadOnlyList<SecondaryCacheTarget> targets,
            SecondaryCacheOptions options,
            List<BufferEdit> editsOut,
            SecondaryCacheCounters counters,
            int? revitYear = null)
        {
            if (chunkBuf == null) throw new ArgumentNullException(nameof(chunkBuf));
            if (env == null) throw new ArgumentNullException(nameof(env));
            if (targets == null) throw new ArgumentNullException(nameof(targets));
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (editsOut == null) throw new ArgumentNullException(nameof(editsOut));
            if (counters == null) throw new ArgumentNullException(nameof(counters));

            if (!options.IsEnabled || env.IsStub || env.RecSize <= 0)
            {
                return;
            }

            var activeTargets = new List<SecondaryCacheTarget>();
            var targetByEid = new Dictionary<ulong, SecondaryCacheTarget>();
            for (int i = 0; i < targets.Count; i++)
            {
                SecondaryCacheTarget t = targets[i];
                if (t.ElementId == 0 ||
                    string.IsNullOrEmpty(t.OldName) ||
                    string.IsNullOrEmpty(t.NewName) ||
                    string.Equals(t.OldName, t.NewName, StringComparison.Ordinal))
                {
                    continue;
                }
                if (!targetByEid.ContainsKey(t.ElementId))
                {
                    targetByEid[t.ElementId] = t;
                    activeTargets.Add(t);
                }
            }

            if (activeTargets.Count == 0)
            {
                return;
            }

            RevitVersionProfile? profile = null;
            if (revitYear.HasValue)
            {
                RevitVersionProfileRegistry.TryGetProfile(revitYear.Value, out profile);
            }

            int bodyStart = env.BodyStart;
            int bodyLen = env.BodyEnd - env.BodyStart;
            bool is32Bit = profile?.Is32BitElementId ?? (revitYear.HasValue ? revitYear.Value <= 2023 : env.Is32BitElementId);

            // Quick filter: does this element body contain ANY target ElementId (uint32 in 2020–2023, uint64 in 2024+)?
            bool hasAnyTargetEid = false;
            for (int i = 0; i < activeTargets.Count; i++)
            {
                bool found = is32Bit
                    ? ContainsUInt32LE(chunkBuf, bodyStart, bodyLen, checked((uint)activeTargets[i].ElementId))
                    : ContainsUInt64LE(chunkBuf, bodyStart, bodyLen, activeTargets[i].ElementId);
                if (found)
                {
                    hasAnyTargetEid = true;
                    break;
                }
            }
            if (!hasAnyTargetEid)
            {
                return;
            }

            byte[] sectionMarker = ResolveScheduleSectionMarker(chunkBuf, bodyStart, bodyLen, revitYear, profile, is32Bit);
            if (options.UpdateScheduleHeaders && IsViewScheduleBody(chunkBuf, bodyStart, bodyLen, sectionMarker))
            {
                var layout = BuildScheduleLayout(revitYear, profile, sectionMarker, is32Bit);
                CollectViewScheduleEdits(chunkBuf, env, bodyStart, bodyLen, targetByEid, editsOut, counters, sectionMarker, layout);
            }

            if (options.UpdateTagLabelPreviews && ContainsBytes(chunkBuf, bodyStart, bodyLen, RtfHeaderBytes))
            {
                byte[] bridgeMarker = profile?.GetTagBridgeMarkerBytes() ?? (is32Bit ? TagBridgeMarker16 : TagBridgeMarker12);
                CollectTagLabelEdits(chunkBuf, env, bodyStart, bodyLen, targetByEid, editsOut, counters, bridgeMarker, is32Bit);
            }
        }

        private static byte[] ResolveScheduleSectionMarker(
            byte[] buf,
            int bodyStart,
            int bodyLen,
            int? revitYear,
            RevitVersionProfile? profile,
            bool is32Bit)
        {
            if (profile != null && profile.ScheduleSectionMarker != 0)
            {
                return profile.GetScheduleSectionMarkerBytes();
            }

            foreach (var p in RevitVersionProfileRegistry.GetAllProfiles())
            {
                if (p.Is32BitElementId != is32Bit || p.ScheduleSectionMarker == 0) continue;
                byte[] candidate = p.GetScheduleSectionMarkerBytes();
                if (ContainsBytes(buf, bodyStart, bodyLen, candidate))
                {
                    return candidate;
                }
            }

            int fallbackYear = revitYear ?? (is32Bit ? 2022 : 2024);
            if (RevitVersionProfileRegistry.TryGetProfile(fallbackYear, out var fb) && fb != null)
            {
                return fb.GetScheduleSectionMarkerBytes();
            }
            return RevitVersionProfileRegistry.GetProfileOrThrow(2024).GetScheduleSectionMarkerBytes();
        }

        private static ScheduleFieldLayout BuildScheduleLayout(
            int? revitYear,
            RevitVersionProfile? profile,
            byte[] sectionMarker,
            bool is32Bit)
        {
            if (profile != null)
            {
                return new ScheduleFieldLayout
                {
                    Marker1Rel = profile.ScheduleFieldMarker1Rel,
                    Ff4Rel = profile.ScheduleFieldFf4Rel,
                    Marker2Rel = profile.ScheduleFieldMarker2Rel,
                    ParamEidRel = profile.ScheduleFieldParamEidRel,
                    ZerosLen = profile.ScheduleFieldZerosLen,
                    FooterTotalLen = profile.ScheduleFieldFooterTotalLen,
                    Is32Bit = profile.Is32BitElementId,
                    CombinedComponentHasParamName = profile.ScheduleCombinedComponentHasParamName,
                    TableCellHasForgeUnits = profile.ScheduleTableCellHasForgeUnits,
                    TableCellTrailingFfBytes = profile.ScheduleTableCellTrailingFfBytes,
                    RevitYear = profile.Year
                };
            }

            ushort marker16 = (ushort)(sectionMarker[4] | (sectionMarker[5] << 8));
            foreach (var p in RevitVersionProfileRegistry.GetAllProfiles())
            {
                if (p.ScheduleSectionMarker == marker16)
                {
                    return new ScheduleFieldLayout
                    {
                        Marker1Rel = p.ScheduleFieldMarker1Rel,
                        Ff4Rel = p.ScheduleFieldFf4Rel,
                        Marker2Rel = p.ScheduleFieldMarker2Rel,
                        ParamEidRel = p.ScheduleFieldParamEidRel,
                        ZerosLen = p.ScheduleFieldZerosLen,
                        FooterTotalLen = p.ScheduleFieldFooterTotalLen,
                        Is32Bit = p.Is32BitElementId,
                        CombinedComponentHasParamName = p.ScheduleCombinedComponentHasParamName,
                        TableCellHasForgeUnits = p.ScheduleTableCellHasForgeUnits,
                        TableCellTrailingFfBytes = p.ScheduleTableCellTrailingFfBytes,
                        RevitYear = revitYear ?? p.Year
                    };
                }
            }

            return is32Bit
                ? new ScheduleFieldLayout
                {
                    Marker1Rel = 12,
                    Ff4Rel = 22,
                    Marker2Rel = 36,
                    ParamEidRel = 62,
                    ZerosLen = 8,
                    FooterTotalLen = 66,
                    Is32Bit = true,
                    TableCellHasForgeUnits = true,
                    TableCellTrailingFfBytes = 4,
                    RevitYear = revitYear
                }
                : new ScheduleFieldLayout
                {
                    Marker1Rel = 16,
                    Ff4Rel = 26,
                    Marker2Rel = 40,
                    ParamEidRel = 62,
                    ZerosLen = 12,
                    FooterTotalLen = 70,
                    Is32Bit = false,
                    TableCellHasForgeUnits = true,
                    TableCellTrailingFfBytes = 16,
                    RevitYear = revitYear
                };
        }

        private static bool IsViewScheduleBody(byte[] buf, int bodyStart, int bodyLen, byte[] sectionMarker)
        {
            return ContainsBytes(buf, bodyStart, bodyLen, ScheduleLightSig) ||
                   ContainsBytes(buf, bodyStart, bodyLen, sectionMarker);
        }

        private static void CollectViewScheduleEdits(
            byte[] buf,
            ElementEnvelope env,
            int bodyStart,
            int bodyLen,
            Dictionary<ulong, SecondaryCacheTarget> targetByEid,
            List<BufferEdit> editsOut,
            SecondaryCacheCounters counters,
            byte[] sectionMarker,
            ScheduleFieldLayout layout)
        {
            var fields = ExtractScheduleFields(buf, bodyStart, bodyLen, sectionMarker, layout, env.ElementId, counters);
            if (fields.Count == 0)
            {
                return;
            }

            var patchedHeadings = new Dictionary<int, (string ExpectedOldHeading, string ExpectedNewHeading, SecondaryCacheTarget Target)>();

            for (int i = 0; i < fields.Count; i++)
            {
                ScheduleFieldSlot f = fields[i];
                if (!f.IsCombined)
                {
                    if (!targetByEid.TryGetValue(f.ParamElementId, out var target))
                    {
                        continue;
                    }

                    if (!string.Equals(f.Heading, target.OldName, StringComparison.Ordinal))
                    {
                        counters.SkippedManualOverride++;
                        continue;
                    }

                    byte[] newU16 = Encoding.Unicode.GetBytes(target.NewName);
                    editsOut.Add(BuildU32LengthPrefixedEdit(
                        buf,
                        f.LenOffset,
                        f.ByteLen,
                        newU16,
                        RepScheduleFieldHeading,
                        target));
                    counters.ScheduleFieldsUpdated++;
                    patchedHeadings[i] = (target.OldName, target.NewName, target);
                }
                else
                {
                    CollectCombinedFieldEdits(buf, f, i, targetByEid, editsOut, counters, patchedHeadings);
                }
            }

            if (patchedHeadings.Count == 0)
            {
                return;
            }

            var headerCells = ExtractScheduleHeaderCells(
                buf,
                bodyStart,
                bodyLen,
                sectionMarker,
                layout.TableCellHasForgeUnits,
                layout.TableCellTrailingFfBytes);
            if (headerCells.Count == 0)
            {
                return;
            }

            var cellToField = AlignHeaderCellsToFields(fields, headerCells, patchedHeadings, env.ElementId, counters);
            if (cellToField == null)
            {
                return;
            }

            foreach (var kvp in cellToField)
            {
                int cellIdx = kvp.Key;
                int fieldIdx = kvp.Value;
                if (!patchedHeadings.TryGetValue(fieldIdx, out var patchInfo))
                {
                    continue;
                }

                ScheduleHeaderCellSlot cell = headerCells[cellIdx];
                if (!string.Equals(cell.Text, patchInfo.ExpectedOldHeading, StringComparison.Ordinal))
                {
                    // Header cell was customized separately or differs from expectedOldHeading
                    continue;
                }

                byte[] newU16 = Encoding.Unicode.GetBytes(patchInfo.ExpectedNewHeading);
                editsOut.Add(BuildU32LengthPrefixedEdit(
                    buf,
                    cell.LenOffset,
                    cell.ByteLen,
                    newU16,
                    RepScheduleTableCell,
                    patchInfo.Target));
                counters.ScheduleHeaderCellsUpdated++;
            }
        }

        private static void CollectCombinedFieldEdits(
            byte[] buf,
            ScheduleFieldSlot field,
            int fieldIndex,
            Dictionary<ulong, SecondaryCacheTarget> targetByEid,
            List<BufferEdit> editsOut,
            SecondaryCacheCounters counters,
            Dictionary<int, (string ExpectedOldHeading, string ExpectedNewHeading, SecondaryCacheTarget Target)> patchedHeadings)
        {
            var comps = field.CombinedComponents;
            if (comps.Count == 0)
            {
                return;
            }

            string expectedOldHeading = BuildCombinedHeading(comps, overrideSamples: null);
            var updatedSamples = new string[comps.Count];
            for (int k = 0; k < comps.Count; k++)
            {
                updatedSamples[k] = comps[k].SampleValue;
            }

            bool anySampleUpdated = false;
            SecondaryCacheTarget? primaryTarget = null;

            for (int k = 0; k < comps.Count; k++)
            {
                CombinedFieldComponent comp = comps[k];
                if (comp.ParamElementId <= 0 || !targetByEid.TryGetValue((ulong)comp.ParamElementId, out var target))
                {
                    continue;
                }

                primaryTarget ??= target;

                // Update cached parameter display name slot when present (Revit 2022+) and matching old name
                if (!string.IsNullOrEmpty(comp.ParamName) &&
                    string.Equals(comp.ParamName, target.OldName, StringComparison.Ordinal))
                {
                    byte[] newParamNameU16 = Encoding.Unicode.GetBytes(target.NewName);
                    editsOut.Add(BuildU32LengthPrefixedEdit(
                        buf,
                        comp.ParamNameLenOffset,
                        comp.ParamNameByteLen,
                        newParamNameU16,
                        RepScheduleCombinedParamName,
                        target));
                    counters.CombinedScheduleParamNamesUpdated++;
                }

                // Layer 1 (Strict double guard): SampleValue ("Выборочное")
                if (string.Equals(comp.SampleValue, target.OldName, StringComparison.Ordinal))
                {
                    byte[] newSampleU16 = Encoding.Unicode.GetBytes(target.NewName);
                    editsOut.Add(BuildU32LengthPrefixedEdit(
                        buf,
                        comp.SampleLenOffset,
                        comp.SampleByteLen,
                        newSampleU16,
                        RepScheduleCombinedSampleValue,
                        target));
                    updatedSamples[k] = target.NewName;
                    anySampleUpdated = true;
                    counters.CombinedScheduleSampleValuesUpdated++;
                }
                else
                {
                    counters.SkippedManualOverride++;
                }
            }

            if (!anySampleUpdated || primaryTarget == null)
            {
                return;
            }

            // Layer 2 (Strict positional assembly, never string.Replace): ColumnHeading
            string expectedNewHeading = BuildCombinedHeading(comps, updatedSamples);
            if (!string.Equals(field.Heading, expectedOldHeading, StringComparison.Ordinal))
            {
                counters.SkippedManualOverride++;
                return;
            }

            if (!string.Equals(expectedNewHeading, expectedOldHeading, StringComparison.Ordinal))
            {
                byte[] newHeadingU16 = Encoding.Unicode.GetBytes(expectedNewHeading);
                editsOut.Add(BuildU32LengthPrefixedEdit(
                    buf,
                    field.LenOffset,
                    field.ByteLen,
                    newHeadingU16,
                    RepScheduleFieldHeading,
                    primaryTarget));
                counters.ScheduleFieldsUpdated++;
                patchedHeadings[fieldIndex] = (expectedOldHeading, expectedNewHeading, primaryTarget);
            }
        }

        private static string BuildCombinedHeading(IReadOnlyList<CombinedFieldComponent> components, string[]? overrideSamples)
        {
            var sb = new StringBuilder();
            for (int k = 0; k < components.Count; k++)
            {
                CombinedFieldComponent c = components[k];
                string sample = overrideSamples != null ? overrideSamples[k] : c.SampleValue;
                sb.Append(c.Prefix);
                sb.Append(sample);
                sb.Append(c.Suffix);
                sb.Append(c.Separator);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Parse Revit ScheduleField blocks (both non-combined and combinedCount &gt; 0) inside a ViewSchedule body
        /// using the verified 62-byte structural footer anchored by 2x (FF FF FF FF [52 0F | EC 0F | E8 10])
        /// and trailing ParamElementId (u32 in R2022, u64 in R2024+).
        /// </summary>
        private static List<ScheduleFieldSlot> ExtractScheduleFields(
            byte[] buf,
            int bodyStart,
            int bodyLen,
            byte[] sectionMarker,
            ScheduleFieldLayout layout,
            ulong scheduleEid,
            SecondaryCacheCounters counters)
        {
            var results = new List<ScheduleFieldSlot>();
            int bodyEnd = bodyStart + bodyLen;
            int marker1Rel = layout.Marker1Rel;
            int ff4Rel = layout.Ff4Rel;
            int marker2Rel = layout.Marker2Rel;
            int paramEidRel = layout.ParamEidRel;
            int zerosLen = layout.ZerosLen;
            int footerTotalLen = layout.FooterTotalLen;
            bool is32Bit = layout.Is32Bit;

            for (int markerPos = bodyStart + marker1Rel; markerPos + (footerTotalLen - marker1Rel) <= bodyEnd; markerPos++)
            {
                if (!MatchesAt(buf, markerPos, sectionMarker))
                {
                    continue;
                }
                int fieldFooterStart = markerPos - marker1Rel;
                if (fieldFooterStart + footerTotalLen > bodyEnd)
                {
                    continue;
                }
                bool hasZeros = true;
                for (int z = 0; z < zerosLen; z++)
                {
                    if (buf[fieldFooterStart + 4 + z] != 0)
                    {
                        hasZeros = false;
                        break;
                    }
                }
                if (!hasZeros)
                {
                    continue;
                }
                if (buf[fieldFooterStart + ff4Rel] != 0xFF || buf[fieldFooterStart + ff4Rel + 1] != 0xFF ||
                    buf[fieldFooterStart + ff4Rel + 2] != 0xFF || buf[fieldFooterStart + ff4Rel + 3] != 0xFF)
                {
                    continue;
                }
                if (!MatchesAt(buf, fieldFooterStart + marker2Rel, sectionMarker))
                {
                    continue;
                }

                long signedParamEid = is32Bit
                    ? unchecked((int)RvtParamBinaryInspector.ReadUInt32LE(buf, fieldFooterStart + paramEidRel))
                    : RvtParamBinaryInspector.ReadInt64LE(buf, fieldFooterStart + paramEidRel);
                uint rawLeadingU32 = RvtParamBinaryInspector.ReadUInt32LE(buf, fieldFooterStart);

                if (signedParamEid == -1L)
                {
                    if (TryExtractCombinedScheduleField(
                            buf,
                            bodyStart,
                            fieldFooterStart + 4,
                            is32Bit,
                            layout.CombinedComponentHasParamName,
                            out var combinedSlot) &&
                        combinedSlot != null)
                    {
                        results.Add(combinedSlot);
                        continue;
                    }

                    if (rawLeadingU32 != 0)
                    {
                        // Fail-closed: combined-field footer detected but component layout did not match verified format
                        counters.Warnings.Add(
                            $"ViewSchedule eid={scheduleEid}: skipped unrecognized combined ScheduleField at body+0x{fieldFooterStart - bodyStart:X}.");
                        continue;
                    }
                }

                if (rawLeadingU32 != 0)
                {
                    continue;
                }

                // Non-combined ScheduleField: walk backward from fieldFooterStart to locate [uint32 headingCharLen] [UTF-16LE heading]
                if (!TryFindPrecedingUtf16String(buf, bodyStart, fieldFooterStart, out int lenOff, out int byteLen, out string heading))
                {
                    continue;
                }

                ulong paramEid = signedParamEid > 0 ? (ulong)signedParamEid : 0UL;
                results.Add(new ScheduleFieldSlot
                {
                    LenOffset = lenOff,
                    ByteLen = byteLen,
                    Heading = heading,
                    ParamElementId = paramEid,
                    IsCombined = false
                });
            }

            return results;
        }

        private static bool TryExtractCombinedScheduleField(
            byte[] buf,
            int bodyStart,
            int componentsEnd,
            bool is32Bit,
            bool hasParamName,
            out ScheduleFieldSlot? slot)
        {
            slot = null;
            int tailSize = is32Bit ? 8 : 16;
            int minCompBytes = (hasParamName ? 20 : 16) + tailSize;
            int minOffset = Math.Max(bodyStart, componentsEnd - 8192);

            for (int candCountOff = componentsEnd - minCompBytes; candCountOff >= minOffset + 4; candCountOff--)
            {
                uint candCount = RvtParamBinaryInspector.ReadUInt32LE(buf, candCountOff);
                if (candCount < 1 || candCount > 64)
                {
                    continue;
                }

                var components = new List<CombinedFieldComponent>((int)candCount);
                if (!TryParseCombinedComponents(buf, candCountOff + 4, 0, (int)candCount, componentsEnd, is32Bit, hasParamName, components))
                {
                    continue;
                }

                if (!TryFindPrecedingUtf16String(buf, bodyStart, candCountOff, out int lenOff, out int byteLen, out string heading, allowEmpty: true))
                {
                    continue;
                }

                var combined = new ScheduleFieldSlot
                {
                    LenOffset = lenOff,
                    ByteLen = byteLen,
                    Heading = heading,
                    ParamElementId = 0UL,
                    IsCombined = true
                };
                combined.CombinedComponents.AddRange(components);
                slot = combined;
                return true;
            }

            return false;
        }

        private static bool TryParseCombinedComponents(
            byte[] buf,
            int pos,
            int startIndex,
            int count,
            int componentsEnd,
            bool is32Bit,
            bool hasParamName,
            List<CombinedFieldComponent> components)
        {
            int tailSize = is32Bit ? 8 : 16;

            for (int i = startIndex; i < count; i++)
            {
                int pNameLenOff = 0;
                int pNameByteLen = 0;
                string pName = string.Empty;
                if (hasParamName)
                {
                    if (!TryReadU32Utf16Forward(buf, pos, componentsEnd, out pNameLenOff, out pNameByteLen, out pName, out pos) ||
                        string.IsNullOrEmpty(pName))
                    {
                        return false;
                    }
                }

                if (!TryReadU32Utf16Forward(buf, pos, componentsEnd, out _, out _, out string prefix, out pos))
                {
                    return false;
                }
                if (!TryReadU32Utf16Forward(buf, pos, componentsEnd, out int sampleLenOff, out int sampleByteLen, out string sampleValue, out pos))
                {
                    return false;
                }
                if (!hasParamName && string.IsNullOrEmpty(sampleValue))
                {
                    return false;
                }
                if (!TryReadU32Utf16Forward(buf, pos, componentsEnd, out _, out _, out string separator, out pos))
                {
                    return false;
                }
                if (!TryReadU32Utf16Forward(buf, pos, componentsEnd, out _, out _, out string suffix, out pos))
                {
                    return false;
                }

                // In Revit 2020/2021 (!hasParamName), component[0] consistently carries 2 zero bytes before CategoryFlag.
                if (!hasParamName && i == 0 && pos + 2 + tailSize <= componentsEnd && buf[pos] == 0 && buf[pos + 1] == 0)
                {
                    int savedCount = components.Count;
                    if (TryReadCombinedComponentTail(buf, pos, componentsEnd, is32Bit, out long cat0, out long eid0, out int next0))
                    {
                        components.Add(BuildCombinedComponent(pNameLenOff, pNameByteLen, pName, prefix, sampleLenOff, sampleByteLen, sampleValue, separator, suffix, cat0, eid0));
                        if (TryParseCombinedComponents(buf, next0, i + 1, count, componentsEnd, is32Bit, hasParamName, components))
                        {
                            return true;
                        }
                        components.RemoveRange(savedCount, components.Count - savedCount);
                    }

                    if (TryReadCombinedComponentTail(buf, pos + 2, componentsEnd, is32Bit, out long cat2, out long eid2, out int next2) &&
                        cat2 < 0 && cat2 >= -500)
                    {
                        components.Add(BuildCombinedComponent(pNameLenOff, pNameByteLen, pName, prefix, sampleLenOff, sampleByteLen, sampleValue, separator, suffix, cat2, eid2));
                        pos = next2;
                        continue;
                    }
                    return false;
                }

                if (!TryReadCombinedComponentTail(buf, pos, componentsEnd, is32Bit, out long catFlag, out long paramEid, out pos))
                {
                    return false;
                }

                components.Add(BuildCombinedComponent(pNameLenOff, pNameByteLen, pName, prefix, sampleLenOff, sampleByteLen, sampleValue, separator, suffix, catFlag, paramEid));
            }

            return pos == componentsEnd;
        }

        private static bool TryReadCombinedComponentTail(
            byte[] buf,
            int pos,
            int componentsEnd,
            bool is32Bit,
            out long catFlag,
            out long paramEid,
            out int nextPos)
        {
            int tailSize = is32Bit ? 8 : 16;
            catFlag = 0;
            paramEid = 0;
            nextPos = pos;
            if (pos + tailSize > componentsEnd)
            {
                return false;
            }

            catFlag = is32Bit
                ? unchecked((int)RvtParamBinaryInspector.ReadUInt32LE(buf, pos))
                : RvtParamBinaryInspector.ReadInt64LE(buf, pos);
            paramEid = is32Bit
                ? unchecked((int)RvtParamBinaryInspector.ReadUInt32LE(buf, pos + 4))
                : RvtParamBinaryInspector.ReadInt64LE(buf, pos + 8);
            nextPos = pos + tailSize;
            return true;
        }

        private static CombinedFieldComponent BuildCombinedComponent(
            int pNameLenOff,
            int pNameByteLen,
            string pName,
            string prefix,
            int sampleLenOff,
            int sampleByteLen,
            string sampleValue,
            string separator,
            string suffix,
            long catFlag,
            long paramEid) =>
            new CombinedFieldComponent
            {
                ParamNameLenOffset = pNameLenOff,
                ParamNameByteLen = pNameByteLen,
                ParamName = pName,
                Prefix = prefix,
                SampleLenOffset = sampleLenOff,
                SampleByteLen = sampleByteLen,
                SampleValue = sampleValue,
                Separator = separator,
                Suffix = suffix,
                CategoryFlag = catFlag,
                ParamElementId = paramEid
            };

        private static bool TryReadU32Utf16Forward(
            byte[] buf,
            int pos,
            int limitEnd,
            out int lenOffset,
            out int byteLen,
            out string text,
            out int nextPos)
        {
            lenOffset = pos;
            byteLen = 0;
            text = string.Empty;
            nextPos = pos;

            if (pos + 4 > limitEnd)
            {
                return false;
            }
            uint charsU = RvtParamBinaryInspector.ReadUInt32LE(buf, pos);
            if (charsU > 512)
            {
                return false;
            }
            int chars = (int)charsU;
            int bLen = chars * 2;
            if (pos + 4 + bLen > limitEnd)
            {
                return false;
            }

            if (chars > 0)
            {
                try
                {
                    text = Encoding.Unicode.GetString(buf, pos + 4, bLen);
                }
                catch
                {
                    return false;
                }
                if (text.Length != chars || text.Any(c => char.IsControl(c) || c == '\uFFFD'))
                {
                    return false;
                }
            }

            byteLen = bLen;
            nextPos = pos + 4 + bLen;
            return true;
        }

        private static bool TryFindPrecedingUtf16String(
            byte[] buf,
            int minOffset,
            int strEnd,
            out int lenOffset,
            out int byteLen,
            out string text,
            bool allowEmpty = false)
        {
            lenOffset = 0;
            byteLen = 0;
            text = string.Empty;

            int maxChars = Math.Min(512, (strEnd - minOffset - 4) / 2);
            for (int chars = 1; chars <= maxChars; chars++)
            {
                int candLenOff = strEnd - 4 - chars * 2;
                if (candLenOff < minOffset)
                {
                    break;
                }
                if (RvtParamBinaryInspector.ReadUInt32LE(buf, candLenOff) == (uint)chars)
                {
                    // Guard: confirm bytes right before candLenOff are not continuing UTF-16 or look plausible
                    string candidate;
                    try
                    {
                        candidate = Encoding.Unicode.GetString(buf, candLenOff + 4, chars * 2);
                    }
                    catch
                    {
                        continue;
                    }

                    bool plausible = candidate.Length == chars && !candidate.Any(c => char.IsControl(c) || c == '\uFFFD');
                    if (plausible)
                    {
                        lenOffset = candLenOff;
                        byteLen = chars * 2;
                        text = candidate;
                        return true;
                    }
                }
            }

            if (allowEmpty && strEnd - 4 >= minOffset && RvtParamBinaryInspector.ReadUInt32LE(buf, strEnd - 4) == 0u)
            {
                lenOffset = strEnd - 4;
                byteLen = 0;
                text = string.Empty;
                return true;
            }

            return false;
        }

        private static List<ScheduleHeaderCellSlot> ExtractScheduleHeaderCells(
            byte[] buf,
            int bodyStart,
            int bodyLen,
            byte[] sectionMarker,
            bool hasForgeUnits,
            int trailingFfBytes)
        {
            return hasForgeUnits
                ? ExtractForgeScheduleHeaderCells(buf, bodyStart, bodyLen, sectionMarker, trailingFfBytes)
                : ExtractPreForgeScheduleHeaderCells(buf, bodyStart, bodyLen, sectionMarker, trailingFfBytes);
        }

        private static List<ScheduleHeaderCellSlot> ExtractForgeScheduleHeaderCells(
            byte[] buf,
            int bodyStart,
            int bodyLen,
            byte[] sectionMarker,
            int trailingFfBytes)
        {
            var cells = new List<ScheduleHeaderCellSlot>();
            int bodyEnd = bodyStart + bodyLen;

            // Forge TableSectionData cell layout (Revit 2021+):
            // [FF FF FF FF (d8 0e | 52 0f | ...)] [8 bytes 0] [u32 unitLen] ["autodesk.unit.unit:..."] [8 bytes 1.0 double]
            // [7 zero bytes] [01 00 00] [u32 textLen] [text UTF-16LE] [4 bytes 0xFF in R2021–R2023 / 16 bytes 0xFF in R2024+]
            int pos = bodyStart;
            while (pos < bodyEnd)
            {
                int unitIdx = IndexOfBytes(buf, pos, bodyEnd, UnitPrefixUtf16);
                if (unitIdx == -1)
                {
                    break;
                }
                pos = unitIdx + 2;

                if (unitIdx < 18)
                {
                    continue;
                }
                int unitLenOff = unitIdx - 4;
                uint unitLenU = RvtParamBinaryInspector.ReadUInt32LE(buf, unitLenOff);
                if (unitLenU < 12 || unitLenU > 96)
                {
                    continue;
                }
                int unitEnd = unitIdx + (int)unitLenU * 2;
                if (unitEnd + 22 > bodyEnd)
                {
                    continue;
                }

                // Check FF FF FF FF <marker> before unitLenOff (at unitLenOff - 14)
                int markerOff = unitLenOff - 14;
                if (markerOff < bodyStart || !MatchesAt(buf, markerOff, sectionMarker))
                {
                    continue;
                }

                // Check [01 00 00] right before textLen (unitEnd + 15..unitEnd + 18)
                int flagOff = unitEnd + 15;
                if (buf[flagOff] != 0x01 || buf[flagOff + 1] != 0x00 || buf[flagOff + 2] != 0x00)
                {
                    continue;
                }

                if (TryBuildHeaderCellSlot(buf, unitEnd + 18, bodyEnd, trailingFfBytes, out var cell) && cell != null)
                {
                    cells.Add(cell);
                }
            }

            return cells;
        }

        private static List<ScheduleHeaderCellSlot> ExtractPreForgeScheduleHeaderCells(
            byte[] buf,
            int bodyStart,
            int bodyLen,
            byte[] sectionMarker,
            int trailingFfBytes)
        {
            var cells = new List<ScheduleHeaderCellSlot>();
            int bodyEnd = bodyStart + bodyLen;

            // Pre-Forge TableSectionData cell layout (Revit 2020):
            // [FF FF FF FF d6 0e (6B)] [4B zeros] [8B double 1.0: 00*6 F0 3F] [15B zeros] [01 00 00] [u32 textLen] [text UTF-16LE] [FF * 4]
            int pos = bodyStart;
            while (pos < bodyEnd)
            {
                int markerOff = IndexOfBytes(buf, pos, bodyEnd, sectionMarker);
                if (markerOff == -1)
                {
                    break;
                }
                pos = markerOff + 2;

                if (markerOff + 40 + trailingFfBytes > bodyEnd)
                {
                    continue;
                }

                bool validPrefix = true;
                for (int k = 6; k < 16; k++)
                {
                    if (buf[markerOff + k] != 0)
                    {
                        validPrefix = false;
                        break;
                    }
                }
                if (!validPrefix || buf[markerOff + 16] != 0xF0 || buf[markerOff + 17] != 0x3F)
                {
                    continue;
                }
                for (int k = 18; k < 33; k++)
                {
                    if (buf[markerOff + k] != 0)
                    {
                        validPrefix = false;
                        break;
                    }
                }
                if (!validPrefix || buf[markerOff + 33] != 0x01 || buf[markerOff + 34] != 0x00 || buf[markerOff + 35] != 0x00)
                {
                    continue;
                }

                if (TryBuildHeaderCellSlot(buf, markerOff + 36, bodyEnd, trailingFfBytes, out var cell) && cell != null)
                {
                    cells.Add(cell);
                }
            }

            return cells;
        }

        private static bool TryBuildHeaderCellSlot(
            byte[] buf,
            int textLenOff,
            int bodyEnd,
            int trailingFfBytes,
            out ScheduleHeaderCellSlot? cell)
        {
            cell = null;
            if (textLenOff + 4 > bodyEnd)
            {
                return false;
            }
            uint textLenU = RvtParamBinaryInspector.ReadUInt32LE(buf, textLenOff);
            if (textLenU == 0 || textLenU > 512)
            {
                return false;
            }
            int textByteLen = (int)textLenU * 2;
            int afterText = textLenOff + 4 + textByteLen;
            if (afterText + trailingFfBytes > bodyEnd)
            {
                return false;
            }

            for (int k = 0; k < trailingFfBytes; k++)
            {
                if (buf[afterText + k] != 0xFF)
                {
                    return false;
                }
            }

            string text;
            try
            {
                text = Encoding.Unicode.GetString(buf, textLenOff + 4, textByteLen);
            }
            catch
            {
                return false;
            }

            if (text.Length != (int)textLenU || text.Any(c => char.IsControl(c) || c == '\uFFFD'))
            {
                return false;
            }

            cell = new ScheduleHeaderCellSlot
            {
                LenOffset = textLenOff,
                ByteLen = textByteLen,
                Text = text
            };
            return true;
        }

        private static Dictionary<int, int>? AlignHeaderCellsToFields(
            List<ScheduleFieldSlot> fields,
            List<ScheduleHeaderCellSlot> cells,
            Dictionary<int, (string ExpectedOldHeading, string ExpectedNewHeading, SecondaryCacheTarget Target)> patchedHeadings,
            ulong scheduleEid,
            SecondaryCacheCounters counters)
        {
            var map = new Dictionary<int, int>();

            // Case 1: exact 1-to-1 field/header count and matching headings
            if (fields.Count == cells.Count)
            {
                bool allMatch = true;
                for (int i = 0; i < fields.Count; i++)
                {
                    if (!string.Equals(fields[i].Heading, cells[i].Text, StringComparison.Ordinal))
                    {
                        allMatch = false;
                        break;
                    }
                }
                if (allMatch)
                {
                    for (int i = 0; i < fields.Count; i++)
                    {
                        map[i] = i;
                    }
                    return map;
                }
            }

            // Case 2: unique ordered subsequence alignment across all cells (handles schedules with hidden fields)
            var alignments = new List<int[]>();
            FindUniqueSubsequenceAlignments(fields, cells, 0, 0, new int[cells.Count], alignments, maxSolutions: 2);
            if (alignments.Count == 1)
            {
                int[] sol = alignments[0];
                for (int c = 0; c < sol.Length; c++)
                {
                    map[c] = sol[c];
                }
                return map;
            }

            // Case 3: filtered ordered subsequence alignment ignoring Title / Group Header / data rows
            // whose cell text does not appear in fields[*].Heading.
            var fieldHeadingSet = new HashSet<string>(fields.Select(f => f.Heading), StringComparer.Ordinal);
            var matchingCellIndices = new List<int>();
            var matchingCells = new List<ScheduleHeaderCellSlot>();
            for (int c = 0; c < cells.Count; c++)
            {
                if (fieldHeadingSet.Contains(cells[c].Text))
                {
                    matchingCellIndices.Add(c);
                    matchingCells.Add(cells[c]);
                }
            }

            if (matchingCells.Count > 0 && matchingCells.Count < cells.Count)
            {
                var filteredAlignments = new List<int[]>();
                FindUniqueSubsequenceAlignments(
                    fields,
                    matchingCells,
                    0,
                    0,
                    new int[matchingCells.Count],
                    filteredAlignments,
                    maxSolutions: 2);
                if (filteredAlignments.Count == 1)
                {
                    int[] sol = filteredAlignments[0];
                    for (int i = 0; i < sol.Length; i++)
                    {
                        map[matchingCellIndices[i]] = sol[i];
                    }
                    return map;
                }
            }

            // Case 4: per-heading uniqueness check only over targeted patchedHeadings.
            // If an ExpectedOldHeading does not appear in TableSectionData (hidden field, manual GOST override,
            // or Show Headers = OFF), skip cleanly without a false ambiguity warning.
            var fieldsByText = fields
                .Select((f, idx) => (f, idx))
                .GroupBy(x => x.f.Heading, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(x => x.idx).ToList(), StringComparer.Ordinal);
            var cellsByText = cells
                .Select((c, idx) => (c, idx))
                .GroupBy(x => x.c.Text, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(x => x.idx).ToList(), StringComparer.Ordinal);

            var unmappedTargetedOldHeadings = new List<string>();
            foreach (var kvp in patchedHeadings)
            {
                int fieldIdx = kvp.Key;
                string targetOldHeading = kvp.Value.ExpectedOldHeading;

                if (!cellsByText.TryGetValue(targetOldHeading, out var matchingCellsForHeading) ||
                    matchingCellsForHeading.Count == 0)
                {
                    continue;
                }

                if (matchingCellsForHeading.Count == 1 &&
                    fieldsByText.TryGetValue(targetOldHeading, out var matchingFieldsForHeading) &&
                    matchingFieldsForHeading.Count == 1 &&
                    matchingFieldsForHeading[0] == fieldIdx)
                {
                    map[matchingCellsForHeading[0]] = fieldIdx;
                }
                else
                {
                    unmappedTargetedOldHeadings.Add(targetOldHeading);
                }
            }

            if (unmappedTargetedOldHeadings.Count > 0)
            {
                counters.Warnings.Add(
                    $"ViewSchedule eid={scheduleEid}: ambiguous TableSectionData column header alignment " +
                    $"for [{string.Join(", ", unmappedTargetedOldHeadings.Distinct(StringComparer.Ordinal))}]; " +
                    "updated ScheduleField.ColumnHeading only and left TableSectionData cell untouched.");
            }
            return map;
        }

        private static void FindUniqueSubsequenceAlignments(
            List<ScheduleFieldSlot> fields,
            List<ScheduleHeaderCellSlot> cells,
            int cellIdx,
            int fieldStartIdx,
            int[] current,
            List<int[]> solutions,
            int maxSolutions)
        {
            if (solutions.Count >= maxSolutions)
            {
                return;
            }
            if (cellIdx == cells.Count)
            {
                solutions.Add((int[])current.Clone());
                return;
            }

            string targetText = cells[cellIdx].Text;
            int remainingCells = cells.Count - cellIdx - 1;
            for (int f = fieldStartIdx; f <= fields.Count - 1 - remainingCells; f++)
            {
                if (string.Equals(fields[f].Heading, targetText, StringComparison.Ordinal))
                {
                    current[cellIdx] = f;
                    FindUniqueSubsequenceAlignments(fields, cells, cellIdx + 1, f + 1, current, solutions, maxSolutions);
                    if (solutions.Count >= maxSolutions)
                    {
                        return;
                    }
                }
            }
        }

        private static void CollectTagLabelEdits(
            byte[] buf,
            ElementEnvelope env,
            int bodyStart,
            int bodyLen,
            Dictionary<ulong, SecondaryCacheTarget> targetByEid,
            List<BufferEdit> editsOut,
            SecondaryCacheCounters counters,
            byte[] bridgeMarker,
            bool is32Bit)
        {
            int bodyEnd = bodyStart + bodyLen;
            int eidLen = is32Bit ? 4 : 8;

            // 1. Locate bound LabelParameter entries:
            //    [u32 len] [UTF-16LE text] [bridgeMarker (16B 2020-2023 | 12B 2024+)] [paramElementId (u32 | u64)]
            var matchedTargets = new List<SecondaryCacheTarget>();

            int pos = bodyStart;
            while (pos < bodyEnd)
            {
                int bridgeIdx = IndexOfBytes(buf, pos, bodyEnd, bridgeMarker);
                if (bridgeIdx == -1)
                {
                    break;
                }
                pos = bridgeIdx + 4;

                int eidOff = bridgeIdx + bridgeMarker.Length;
                if (eidOff + eidLen > bodyEnd)
                {
                    break;
                }
                ulong paramEid = is32Bit
                    ? RvtParamBinaryInspector.ReadUInt32LE(buf, eidOff)
                    : (ulong)RvtParamBinaryInspector.ReadInt64LE(buf, eidOff);
                if (!targetByEid.TryGetValue(paramEid, out var target))
                {
                    continue;
                }

                if (!TryFindPrecedingUtf16String(buf, bodyStart, bridgeIdx, out int lenOff, out int byteLen, out string boundText))
                {
                    continue;
                }

                if (!string.Equals(boundText, target.OldName, StringComparison.Ordinal))
                {
                    counters.SkippedManualOverride++;
                    continue;
                }

                byte[] newU16 = Encoding.Unicode.GetBytes(target.NewName);
                editsOut.Add(BuildU32LengthPrefixedEdit(
                    buf,
                    lenOff,
                    byteLen,
                    newU16,
                    RepTagLabelParam,
                    target));
                counters.TagLabelParamSlotsUpdated++;
                matchedTargets.Add(target);
            }

            if (matchedTargets.Count == 0)
            {
                return;
            }

            // Only update single-parameter display text & RTF when unambiguously matching a single matched target
            // (or when old_name matches exactly as full text).
            if (matchedTargets.Count == 1)
            {
                SecondaryCacheTarget target = matchedTargets[0];
                TryCollectTagDisplaySlotEdit(buf, bodyStart, bodyEnd, target, editsOut, counters);
                TryCollectTagRtfEdit(buf, env.ElementId, bodyStart, bodyEnd, target, editsOut, counters);
            }
            else
            {
                counters.Warnings.Add(
                    $"Tag label eid={env.ElementId} binds multiple matched parameters in one element; " +
                    "updated bound LabelParameter slots and safely skipped combined RTF preview.");
            }
        }

        private static void TryCollectTagDisplaySlotEdit(
            byte[] buf,
            int bodyStart,
            int bodyEnd,
            SecondaryCacheTarget target,
            List<BufferEdit> editsOut,
            SecondaryCacheCounters counters)
        {
            // Pattern in Model_B eid=7342 (0x0068):
            // [01 00 00 00] [u32 charLen] [UTF-16LE text] [u32 charLen]
            byte[] oldU16 = Encoding.Unicode.GetBytes(target.OldName);
            uint oldChars = (uint)(oldU16.Length / 2);
            byte[] newU16 = Encoding.Unicode.GetBytes(target.NewName);
            uint newChars = (uint)(newU16.Length / 2);

            int needed = 12 + oldU16.Length;
            for (int off = bodyStart; off + needed <= bodyEnd; off++)
            {
                if (RvtParamBinaryInspector.ReadUInt32LE(buf, off) != 1u) continue;
                int len1Off = off + 4;
                if (RvtParamBinaryInspector.ReadUInt32LE(buf, len1Off) != oldChars) continue;
                int textOff = len1Off + 4;
                if (!MatchesAt(buf, textOff, oldU16)) continue;
                int len2Off = textOff + oldU16.Length;
                if (RvtParamBinaryInspector.ReadUInt32LE(buf, len2Off) != oldChars) continue;

                byte[] oldSpan = new byte[4 + oldU16.Length + 4];
                Buffer.BlockCopy(buf, len1Off, oldSpan, 0, oldSpan.Length);

                byte[] newSpan = new byte[4 + newU16.Length + 4];
                WriteUInt32LE(newSpan, 0, newChars);
                Buffer.BlockCopy(newU16, 0, newSpan, 4, newU16.Length);
                WriteUInt32LE(newSpan, 4 + newU16.Length, newChars);

                editsOut.Add(new BufferEdit
                {
                    Start = len1Off,
                    End = len2Off + 4,
                    OldBytes = oldSpan,
                    NewBytes = newSpan,
                    Representation = RepTagLabelDisplay,
                    OldGuid = target.OldGuid,
                    NewGuid = target.NewGuid,
                    ElementId = (long)target.ElementId
                });
                counters.TagLabelDisplaySlotsUpdated++;
                return;
            }
        }

        private static void TryCollectTagRtfEdit(
            byte[] buf,
            ulong containerEid,
            int bodyStart,
            int bodyEnd,
            SecondaryCacheTarget target,
            List<BufferEdit> editsOut,
            SecondaryCacheCounters counters)
        {
            int rtfOff = IndexOfBytes(buf, bodyStart, bodyEnd, RtfHeaderBytes);
            if (rtfOff == -1 || rtfOff < bodyStart + 4)
            {
                return;
            }

            int rtfLenOff = rtfOff - 4;
            uint rtfByteLenU = RvtParamBinaryInspector.ReadUInt32LE(buf, rtfLenOff);
            if (rtfByteLenU < 8 || rtfByteLenU > 1048576 || rtfOff + (int)rtfByteLenU > bodyEnd)
            {
                counters.Warnings.Add($"Tag label eid={containerEid}: unexpected RTF length prefix ({rtfByteLenU}); RTF preview skipped.");
                return;
            }

            int rtfByteLen = (int)rtfByteLenU;
            byte[] rtfSlice = new byte[rtfByteLen];
            Buffer.BlockCopy(buf, rtfOff, rtfSlice, 0, rtfByteLen);

            if (!TryPatchRtfBytes(rtfSlice, target.OldName, target.NewName, out byte[]? newRtfSlice, out string? skipReason))
            {
                if (skipReason == "MANUAL_OVERRIDE")
                {
                    counters.SkippedManualOverride++;
                }
                else
                {
                    counters.Warnings.Add($"Tag label eid={containerEid}: {skipReason}; RTF preview skipped safely.");
                }
                return;
            }

            byte[] oldBlock = new byte[4 + rtfSlice.Length];
            Buffer.BlockCopy(buf, rtfLenOff, oldBlock, 0, oldBlock.Length);

            byte[] newBlock = new byte[4 + newRtfSlice!.Length];
            WriteUInt32LE(newBlock, 0, checked((uint)newRtfSlice.Length));
            Buffer.BlockCopy(newRtfSlice, 0, newBlock, 4, newRtfSlice.Length);

            editsOut.Add(new BufferEdit
            {
                Start = rtfLenOff,
                End = rtfOff + rtfByteLen,
                OldBytes = oldBlock,
                NewBytes = newBlock,
                Representation = RepTagLabelRtf,
                OldGuid = target.OldGuid,
                NewGuid = target.NewGuid,
                ElementId = (long)target.ElementId
            });
            counters.TagLabelRtfPreviewsUpdated++;
        }

        /// <summary>
        /// Fail-safe RTF visible text matcher and encoder.
        /// Supports plain ASCII, UTF-8, \ansicpg1251 \'hh hex escapes, and \uN? Unicode escapes.
        /// Replaces only when the visible RTF text uniquely matches <paramref name="oldName"/>.
        /// </summary>
        public static bool TryPatchRtfBytes(
            byte[] rtfBytes,
            string oldName,
            string newName,
            out byte[]? updatedRtfBytes,
            out string? skipReason)
        {
            updatedRtfBytes = null;
            skipReason = null;

            if (rtfBytes == null || rtfBytes.Length < 8)
            {
                skipReason = "RTF buffer too short";
                return false;
            }

            if (!MatchesAt(rtfBytes, 0, RtfHeaderBytes))
            {
                skipReason = "Missing {\\rtf header";
                return false;
            }

            // Detect trailing NUL byte (Revit stores C-string NUL inside byteLen)
            int contentLen = rtfBytes.Length;
            while (contentLen > 0 && rtfBytes[contentLen - 1] == 0) contentLen--;
            int trimmedEnd = contentLen;
            while (trimmedEnd > 0 && (rtfBytes[trimmedEnd - 1] == '\r' || rtfBytes[trimmedEnd - 1] == '\n')) trimmedEnd--;
            if (trimmedEnd == 0 || rtfBytes[trimmedEnd - 1] != '}')
            {
                skipReason = "Malformed RTF terminator";
                return false;
            }

            if (!TryExtractVisibleRtfSpans(rtfBytes, contentLen, out var spans, out int ucCount))
            {
                skipReason = "Unsupported or malformed RTF control structure";
                return false;
            }

            var sb = new StringBuilder(spans.Count);
            foreach (var sp in spans)
            {
                sb.Append(sp.Ch);
            }
            string visibleText = sb.ToString().TrimEnd('\r', '\n');
            if (!string.Equals(visibleText, oldName, StringComparison.Ordinal))
            {
                skipReason = "MANUAL_OVERRIDE";
                return false;
            }

            int matchLen = oldName.Length;
            if (matchLen == 0 || spans.Count < matchLen)
            {
                skipReason = "Empty visible RTF text";
                return false;
            }

            int spanStartByte = spans[0].ByteStart;
            int spanEndByte = spans[matchLen - 1].ByteEnd;
            if (spanStartByte < 0 || spanEndByte > rtfBytes.Length || spanEndByte <= spanStartByte)
            {
                skipReason = "Invalid RTF byte span";
                return false;
            }

            byte[] encodedNew = EncodeRtfVisibleText(newName, Math.Max(1, ucCount));
            int newLen = rtfBytes.Length - (spanEndByte - spanStartByte) + encodedNew.Length;
            byte[] outRtf = new byte[newLen];
            Buffer.BlockCopy(rtfBytes, 0, outRtf, 0, spanStartByte);
            Buffer.BlockCopy(encodedNew, 0, outRtf, spanStartByte, encodedNew.Length);
            Buffer.BlockCopy(rtfBytes, spanEndByte, outRtf, spanStartByte + encodedNew.Length, rtfBytes.Length - spanEndByte);

            updatedRtfBytes = outRtf;
            return true;
        }

        public static byte[] EncodeRtfVisibleText(string text, int ucReplacementCount = 1)
        {
            var sb = new StringBuilder(text.Length * 4);
            string replacement = new string('?', Math.Max(0, ucReplacementCount));
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\\' || ch == '{' || ch == '}')
                {
                    sb.Append('\\').Append(ch);
                }
                else if (ch >= 0x20 && ch <= 0x7E)
                {
                    sb.Append(ch);
                }
                else if (ch == '\r' || ch == '\n')
                {
                    sb.Append("\\line ");
                }
                else if (ch == '\t')
                {
                    sb.Append("\\tab ");
                }
                else
                {
                    short signedCodeUnit = unchecked((short)ch);
                    sb.Append("\\u").Append(signedCodeUnit.ToString(CultureInfo.InvariantCulture)).Append(replacement);
                }
            }
            return Encoding.ASCII.GetBytes(sb.ToString());
        }

        private readonly struct RtfCharSpan
        {
            public char Ch { get; }
            public int ByteStart { get; }
            public int ByteEnd { get; }

            public RtfCharSpan(char ch, int byteStart, int byteEnd)
            {
                Ch = ch;
                ByteStart = byteStart;
                ByteEnd = byteEnd;
            }
        }

        private sealed class RtfState
        {
            public int Uc = 1;
            public bool SkipGroup;
            public RtfState Clone() => new RtfState { Uc = Uc, SkipGroup = SkipGroup };
        }

        private static bool TryExtractVisibleRtfSpans(
            byte[] rtf,
            int length,
            out List<RtfCharSpan> spans,
            out int activeUc)
        {
            spans = new List<RtfCharSpan>();
            activeUc = 1;

            int codepage = 1251;
            var stack = new Stack<RtfState>();
            var state = new RtfState();
            int skipChars = 0;
            int i = 0;

            while (i < length)
            {
                byte b = rtf[i];
                if (b == '{')
                {
                    stack.Push(state.Clone());
                    i++;
                    continue;
                }
                if (b == '}')
                {
                    if (stack.Count == 0)
                    {
                        return false;
                    }
                    state = stack.Pop();
                    skipChars = 0;
                    i++;
                    continue;
                }
                if (b == '\r' || b == '\n')
                {
                    i++;
                    continue;
                }

                if (b == '\\')
                {
                    if (i + 1 >= length) return false;
                    byte nxt = rtf[i + 1];

                    // Ignorable destination group \*
                    if (nxt == '*')
                    {
                        state.SkipGroup = true;
                        i += 2;
                        continue;
                    }

                    // Escaped literal \, {, }
                    if (nxt == '\\' || nxt == '{' || nxt == '}')
                    {
                        if (!state.SkipGroup)
                        {
                            if (skipChars > 0)
                            {
                                skipChars--;
                            }
                            else
                            {
                                spans.Add(new RtfCharSpan((char)nxt, i, i + 2));
                            }
                        }
                        i += 2;
                        continue;
                    }

                    // Hex-encoded character \'hh
                    if (nxt == '\'')
                    {
                        if (i + 3 >= length) return false;
                        if (!TryParseHexByte(rtf[i + 2], rtf[i + 3], out byte hexVal)) return false;
                        int start = i;
                        i += 4;
                        if (!state.SkipGroup)
                        {
                            if (skipChars > 0)
                            {
                                skipChars--;
                            }
                            else
                            {
                                Encoding enc = GetSafeEncoding(codepage);
                                string decoded = enc.GetString(new[] { hexVal });
                                if (decoded.Length > 0)
                                {
                                    spans.Add(new RtfCharSpan(decoded[0], start, i));
                                }
                            }
                        }
                        continue;
                    }

                    // Other non-alpha control symbols (\~, \-, \_, etc.)
                    if (!IsAsciiLetter(nxt))
                    {
                        i += 2;
                        continue;
                    }

                    // Control word
                    int cwStart = i;
                    int p = i + 1;
                    while (p < length && IsAsciiLetter(rtf[p])) p++;
                    string word = Encoding.ASCII.GetString(rtf, i + 1, p - (i + 1));

                    bool hasParam = false;
                    int param = 0;
                    if (p < length && (rtf[p] == '-' || (rtf[p] >= '0' && rtf[p] <= '9')))
                    {
                        hasParam = true;
                        int sign = 1;
                        if (rtf[p] == '-')
                        {
                            sign = -1;
                            p++;
                        }
                        int dStart = p;
                        while (p < length && rtf[p] >= '0' && rtf[p] <= '9') p++;
                        if (p == dStart) return false;
                        if (!int.TryParse(Encoding.ASCII.GetString(rtf, dStart, p - dStart), NumberStyles.Integer, CultureInfo.InvariantCulture, out int absVal))
                        {
                            return false;
                        }
                        param = sign * absVal;
                    }

                    if (p < length && rtf[p] == ' ')
                    {
                        p++;
                    }
                    i = p;

                    if (word == "fonttbl" || word == "colortbl" || word == "stylesheet" || word == "info" ||
                        word == "pict" || word == "object" || word == "fldinst" || word == "generator")
                    {
                        state.SkipGroup = true;
                    }
                    else if (word == "ansicpg" && hasParam && param > 0)
                    {
                        codepage = param;
                    }
                    else if (word == "uc" && hasParam && param >= 0)
                    {
                        state.Uc = param;
                        activeUc = param;
                    }
                    else if (word == "u" && hasParam && !state.SkipGroup)
                    {
                        if (skipChars > 0)
                        {
                            skipChars--;
                        }
                        else
                        {
                            char unicodeChar = unchecked((char)(short)param);
                            // Include trailing replacement token(s) in the byte span when state.Uc > 0
                            // (either plain '?' or hex escape \'hh / escaped symbol)
                            int spanEnd = i;
                            int remSkip = state.Uc;
                            while (remSkip > 0 && spanEnd < length && rtf[spanEnd] != '{' && rtf[spanEnd] != '}')
                            {
                                if (rtf[spanEnd] == '\\')
                                {
                                    if (spanEnd + 3 < length && rtf[spanEnd + 1] == '\'' &&
                                        TryParseHexByte(rtf[spanEnd + 2], rtf[spanEnd + 3], out _))
                                    {
                                        spanEnd += 4;
                                        remSkip--;
                                        continue;
                                    }
                                    if (spanEnd + 1 < length && (rtf[spanEnd + 1] == '\\' || rtf[spanEnd + 1] == '{' || rtf[spanEnd + 1] == '}'))
                                    {
                                        spanEnd += 2;
                                        remSkip--;
                                        continue;
                                    }
                                    break;
                                }
                                spanEnd++;
                                remSkip--;
                            }
                            spans.Add(new RtfCharSpan(unicodeChar, cwStart, spanEnd));
                            i = spanEnd;
                            skipChars = remSkip;
                        }
                    }
                    else if ((word == "par" || word == "line") && !state.SkipGroup)
                    {
                        spans.Add(new RtfCharSpan('\n', cwStart, i));
                    }
                    else if (word == "tab" && !state.SkipGroup)
                    {
                        spans.Add(new RtfCharSpan('\t', cwStart, i));
                    }
                    continue;
                }

                // Plain byte (ASCII or UTF-8 multi-byte sequence)
                if ((b & 0x80) == 0)
                {
                    if (!state.SkipGroup)
                    {
                        if (skipChars > 0)
                        {
                            skipChars--;
                        }
                        else
                        {
                            spans.Add(new RtfCharSpan((char)b, i, i + 1));
                        }
                    }
                    i++;
                }
                else
                {
                    int seqLen = (b & 0xE0) == 0xC0 ? 2 :
                                 (b & 0xF0) == 0xE0 ? 3 :
                                 (b & 0xF8) == 0xF0 ? 4 : 1;
                    if (i + seqLen > length) seqLen = length - i;
                    if (!state.SkipGroup)
                    {
                        if (skipChars > 0)
                        {
                            skipChars--;
                        }
                        else
                        {
                            string u8Str = Encoding.UTF8.GetString(rtf, i, seqLen);
                            foreach (char uc in u8Str)
                            {
                                spans.Add(new RtfCharSpan(uc, i, i + seqLen));
                            }
                        }
                    }
                    i += seqLen;
                }
            }

            return stack.Count == 0;
        }

        private static Encoding GetSafeEncoding(int codepage)
        {
            try
            {
                return Encoding.GetEncoding(codepage);
            }
            catch
            {
                return Encoding.GetEncoding(1251);
            }
        }

        private static bool IsAsciiLetter(byte b) =>
            (b >= 'a' && b <= 'z') || (b >= 'A' && b <= 'Z');

        private static bool TryParseHexByte(byte h1, byte h2, out byte value)
        {
            int n1 = HexNibble(h1);
            int n2 = HexNibble(h2);
            if (n1 < 0 || n2 < 0)
            {
                value = 0;
                return false;
            }
            value = (byte)((n1 << 4) | n2);
            return true;
        }

        private static int HexNibble(byte b)
        {
            if (b >= '0' && b <= '9') return b - '0';
            if (b >= 'a' && b <= 'f') return b - 'a' + 10;
            if (b >= 'A' && b <= 'F') return b - 'A' + 10;
            return -1;
        }

        private static BufferEdit BuildU32LengthPrefixedEdit(
            byte[] buf,
            int lenOffset,
            int oldByteLen,
            byte[] newU16,
            string representation,
            SecondaryCacheTarget target)
        {
            byte[] oldSpan = new byte[4 + oldByteLen];
            Buffer.BlockCopy(buf, lenOffset, oldSpan, 0, oldSpan.Length);

            byte[] newSpan = new byte[4 + newU16.Length];
            WriteUInt32LE(newSpan, 0, checked((uint)(newU16.Length / 2)));
            Buffer.BlockCopy(newU16, 0, newSpan, 4, newU16.Length);

            return new BufferEdit
            {
                Start = lenOffset,
                End = lenOffset + 4 + oldByteLen,
                OldBytes = oldSpan,
                NewBytes = newSpan,
                Representation = representation,
                OldGuid = target.OldGuid,
                NewGuid = target.NewGuid,
                ElementId = (long)target.ElementId
            };
        }

        private static bool ContainsUInt32LE(byte[] buf, int start, int length, uint value)
        {
            byte[] pat = new byte[4];
            WriteUInt32LE(pat, 0, value);
            return ContainsBytes(buf, start, length, pat);
        }

        private static bool ContainsUInt64LE(byte[] buf, int start, int length, ulong value)
        {
            byte[] pat = new byte[8];
            uint lo = (uint)(value & 0xFFFFFFFFUL);
            uint hi = (uint)(value >> 32);
            WriteUInt32LE(pat, 0, lo);
            WriteUInt32LE(pat, 4, hi);
            return ContainsBytes(buf, start, length, pat);
        }

        private static bool ContainsBytes(byte[] buf, int start, int length, byte[] pattern)
        {
            return IndexOfBytes(buf, start, start + length, pattern) != -1;
        }

        private static int IndexOfBytes(byte[] haystack, int start, int end, byte[] needle)
        {
            if (needle.Length == 0 || end - start < needle.Length) return -1;
            int rel = haystack.AsSpan(start, end - start).IndexOf(needle.AsSpan());
            return rel == -1 ? -1 : start + rel;
        }

        private static bool MatchesAt(byte[] buf, int offset, byte[] expected)
        {
            if (offset < 0 || offset + expected.Length > buf.Length) return false;
            for (int i = 0; i < expected.Length; i++)
            {
                if (buf[offset + i] != expected[i]) return false;
            }
            return true;
        }

        private static void WriteUInt32LE(byte[] buf, int off, uint val)
        {
            buf[off] = (byte)(val & 0xFF);
            buf[off + 1] = (byte)((val >> 8) & 0xFF);
            buf[off + 2] = (byte)((val >> 16) & 0xFF);
            buf[off + 3] = (byte)((val >> 24) & 0xFF);
        }
    }
}
