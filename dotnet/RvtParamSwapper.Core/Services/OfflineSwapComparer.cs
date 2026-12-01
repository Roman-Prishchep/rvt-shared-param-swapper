using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;

namespace RvtParamSwapper.Core.Services
{
    public sealed class OfflineCompareRow
    {
        [JsonPropertyName("element_id_before")]
        public long? ElementIdBefore { get; set; }

        [JsonPropertyName("element_id_after")]
        public long? ElementIdAfter { get; set; }

        [JsonPropertyName("old_guid")]
        public string OldGuid { get; set; } = string.Empty;

        [JsonPropertyName("expected_new_guid")]
        public string ExpectedNewGuid { get; set; } = string.Empty;

        [JsonPropertyName("actual_new_guid")]
        public string ActualNewGuid { get; set; } = string.Empty;

        [JsonPropertyName("old_name")]
        public string OldName { get; set; } = string.Empty;

        [JsonPropertyName("expected_new_name")]
        public string ExpectedNewName { get; set; } = string.Empty;

        [JsonPropertyName("actual_new_name")]
        public string ActualNewName { get; set; } = string.Empty;

        [JsonPropertyName("data_type_before")]
        public string DataTypeBefore { get; set; } = string.Empty;

        [JsonPropertyName("data_type_after")]
        public string DataTypeAfter { get; set; } = string.Empty;

        [JsonPropertyName("storage_type_before")]
        public string StorageTypeBefore { get; set; } = string.Empty;

        [JsonPropertyName("storage_type_after")]
        public string StorageTypeAfter { get; set; } = string.Empty;

        [JsonPropertyName("old_guid_removed_from_global_latest")]
        public bool? OldGuidRemovedFromGlobalLatest { get; set; }

        [JsonPropertyName("status")]
        public string Status { get; set; } = "PASS";

        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;

        [JsonIgnore]
        public string ElementIdDisplay =>
            ElementIdBefore == ElementIdAfter
                ? (ElementIdBefore?.ToString() ?? "-")
                : $"{ElementIdBefore?.ToString() ?? "-"} -> {ElementIdAfter?.ToString() ?? "-"}";

        [JsonIgnore]
        public string NameDisplay =>
            string.Equals(OldName, ActualNewName, StringComparison.Ordinal)
                ? OldName
                : $"{OldName} -> {ActualNewName}";

        [JsonIgnore]
        public string GuidDisplay =>
            string.Equals(OldGuid, ActualNewGuid, StringComparison.Ordinal)
                ? OldGuid
                : $"{OldGuid} -> {ActualNewGuid}";

        [JsonIgnore]
        public string TypeDisplay =>
            string.Equals(DataTypeBefore, DataTypeAfter, StringComparison.Ordinal) &&
            string.Equals(StorageTypeBefore, StorageTypeAfter, StringComparison.Ordinal)
                ? $"{DataTypeBefore} ({StorageTypeBefore})"
                : $"{DataTypeBefore} ({StorageTypeBefore}) -> {DataTypeAfter} ({StorageTypeAfter})";
    }

    public sealed class OfflineCompareReport
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        [JsonPropertyName("schema_version")]
        public string SchemaVersion { get; set; } = "1.0";

        [JsonPropertyName("compared_at_utc")]
        public string ComparedAtUtc { get; set; } = DateTime.UtcNow.ToString("O");

        [JsonPropertyName("status")]
        public string Status { get; set; } = "FAIL";

        [JsonPropertyName("passed")]
        public bool Passed { get; set; }

        [JsonPropertyName("original_file")]
        public string OriginalFile { get; set; } = string.Empty;

        [JsonPropertyName("patched_file")]
        public string PatchedFile { get; set; } = string.Empty;

        [JsonPropertyName("mapping_file")]
        public string? MappingFile { get; set; }

        [JsonPropertyName("original_revit_version")]
        public string? OriginalRevitVersion { get; set; }

        [JsonPropertyName("patched_revit_version")]
        public string? PatchedRevitVersion { get; set; }

        [JsonPropertyName("original_active_count")]
        public int OriginalActiveCount { get; set; }

        [JsonPropertyName("patched_active_count")]
        public int PatchedActiveCount { get; set; }

        [JsonPropertyName("checked_count")]
        public int CheckedCount { get; set; }

        [JsonPropertyName("passed_count")]
        public int PassedCount { get; set; }

        [JsonPropertyName("failed_count")]
        public int FailedCount { get; set; }

        [JsonPropertyName("skipped_count")]
        public int SkippedCount { get; set; }

        [JsonPropertyName("warnings")]
        public List<string> Warnings { get; set; } = new List<string>();

        [JsonPropertyName("errors")]
        public List<string> Errors { get; set; } = new List<string>();

        [JsonPropertyName("items")]
        public List<OfflineCompareRow> Items { get; set; } = new List<OfflineCompareRow>();

        public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

        public void SaveJson(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Report output path must not be empty.", nameof(path));
            }
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(path, ToJson(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
    }

    /// <summary>
    /// Offline post-patch verification comparing Original .rvt vs Patched .rvt via RvtParamBinaryInspector:
    /// ElementId 1:1 preservation, expected new_guid/new_name, DataType/StorageType immutability,
    /// and disappearance of old active GUIDs from Global/Latest.
    /// </summary>
    public static class OfflineSwapComparer
    {
        public static OfflineCompareReport Compare(
            string originalRvtPath,
            string patchedRvtPath,
            string? mappingPath = null,
            bool skipMissing = false,
            Action<string>? progressCb = null)
        {
            MappingSpec? mapping = null;
            if (!string.IsNullOrWhiteSpace(mappingPath))
            {
                mapping = MappingSpec.LoadFromFile(mappingPath!);
            }

            var report = Compare(originalRvtPath, patchedRvtPath, mapping, skipMissing, progressCb);
            report.MappingFile = string.IsNullOrWhiteSpace(mappingPath) ? null : mappingPath;
            return report;
        }

        public static OfflineCompareReport Compare(
            string originalRvtPath,
            string patchedRvtPath,
            MappingSpec? mapping,
            bool skipMissing = false,
            Action<string>? progressCb = null)
        {
            if (string.IsNullOrWhiteSpace(originalRvtPath))
            {
                throw new ArgumentException("Original RVT path must not be empty.", nameof(originalRvtPath));
            }
            if (string.IsNullOrWhiteSpace(patchedRvtPath))
            {
                throw new ArgumentException("Patched RVT path must not be empty.", nameof(patchedRvtPath));
            }

            progressCb?.Invoke($"Scanning original file: {Path.GetFileName(originalRvtPath)}...");
            BinaryParamInventory origInv = RvtParamBinaryInspector.ExtractFromRvt(originalRvtPath, progressCb);

            progressCb?.Invoke($"Scanning patched file: {Path.GetFileName(patchedRvtPath)}...");
            BinaryParamInventory patchedInv = RvtParamBinaryInspector.ExtractFromRvt(patchedRvtPath, progressCb);

            return CompareInventories(origInv, patchedInv, mapping, skipMissing);
        }

        public static OfflineCompareReport CompareInventories(
            BinaryParamInventory originalInv,
            BinaryParamInventory patchedInv,
            MappingSpec? mapping = null,
            bool skipMissing = false)
        {
            if (originalInv == null) throw new ArgumentNullException(nameof(originalInv));
            if (patchedInv == null) throw new ArgumentNullException(nameof(patchedInv));

            MappingSpec? normalizedMapping = mapping?.ValidateAndNormalize();

            var origActive = originalInv.ActiveRecords();
            var patchedActive = patchedInv.ActiveRecords();

            var report = new OfflineCompareReport
            {
                OriginalFile = originalInv.FilePath,
                PatchedFile = patchedInv.FilePath,
                OriginalRevitVersion = originalInv.RevitVersion,
                PatchedRevitVersion = patchedInv.RevitVersion,
                OriginalActiveCount = origActive.Count,
                PatchedActiveCount = patchedActive.Count
            };

            foreach (var w in originalInv.Warnings)
            {
                report.Warnings.Add($"[Original] {w}");
            }
            foreach (var w in patchedInv.Warnings)
            {
                report.Warnings.Add($"[Patched] {w}");
            }

            var origActiveByGuid = IndexActiveByGuid(origActive);
            var patchedActiveByGuid = IndexActiveByGuid(patchedActive);
            var (patchedActiveByEid, duplicatePatchedEids) = IndexActiveByElementId(patchedActive);

            if (duplicatePatchedEids.Count > 0)
            {
                foreach (long dupEid in duplicatePatchedEids)
                {
                    report.Errors.Add($"Patched model has duplicate active SharedParameterElement ElementId={dupEid}.");
                }
            }

            if (normalizedMapping == null)
            {
                CompareWithoutMapping(origActive, patchedActive, patchedActiveByEid, patchedActiveByGuid, report);
            }
            else
            {
                CompareWithMapping(
                    normalizedMapping,
                    origActive,
                    origActiveByGuid,
                    patchedActiveByEid,
                    patchedActiveByGuid,
                    skipMissing,
                    report);
            }

            report.CheckedCount = report.Items.Count(r => r.Status != "SKIPPED");
            report.PassedCount = report.Items.Count(r => r.Status == "PASS" || r.Status == "UNCHANGED");
            report.FailedCount = report.Items.Count(r => r.Status == "FAIL");
            report.SkippedCount = report.Items.Count(r => r.Status == "SKIPPED");
            report.Passed = report.FailedCount == 0 && report.Errors.Count == 0;
            report.Status = report.Passed ? "PASS" : "FAIL";
            return report;
        }

        private static void CompareWithMapping(
            MappingSpec mapping,
            List<BinarySharedParamRecord> origActive,
            Dictionary<string, List<BinarySharedParamRecord>> origActiveByGuid,
            Dictionary<long, BinarySharedParamRecord> patchedActiveByEid,
            Dictionary<string, List<BinarySharedParamRecord>> patchedActiveByGuid,
            bool skipMissing,
            OfflineCompareReport report)
        {
            var expectedSurvivingOldGuids = new HashSet<string>(
                mapping.Mappings.Select(m => m.NewGuid),
                StringComparer.Ordinal);

            var checkedOrigEids = new HashSet<long>();

            foreach (var entry in mapping.Mappings)
            {
                origActiveByGuid.TryGetValue(entry.OldGuid, out var origMatches);
                BinarySharedParamRecord? origRec = SelectOrigMatch(origMatches, entry.ElementId);

                if (origRec == null)
                {
                    if (skipMissing)
                    {
                        report.Items.Add(new OfflineCompareRow
                        {
                            ElementIdBefore = entry.ElementId,
                            OldGuid = entry.OldGuid,
                            ExpectedNewGuid = entry.NewGuid,
                            OldName = entry.OldName ?? string.Empty,
                            ExpectedNewName = entry.NewName ?? string.Empty,
                            DataTypeBefore = entry.DataType ?? string.Empty,
                            Status = "SKIPPED",
                            Message = $"old_guid {entry.OldGuid} not active in original model; skipped."
                        });
                        report.Warnings.Add($"Skipped missing mapping entry {entry.OldGuid} ({entry.OldName ?? "unnamed"}).");
                    }
                    else
                    {
                        string msg = $"Mapped old_guid {entry.OldGuid} ({entry.OldName ?? "unnamed"}) was not found among active parameters in original file.";
                        report.Items.Add(new OfflineCompareRow
                        {
                            ElementIdBefore = entry.ElementId,
                            OldGuid = entry.OldGuid,
                            ExpectedNewGuid = entry.NewGuid,
                            OldName = entry.OldName ?? string.Empty,
                            ExpectedNewName = entry.NewName ?? string.Empty,
                            DataTypeBefore = entry.DataType ?? string.Empty,
                            Status = "FAIL",
                            Message = msg
                        });
                        report.Errors.Add(msg);
                    }
                    continue;
                }

                if (origRec.ElementId.HasValue)
                {
                    checkedOrigEids.Add(origRec.ElementId.Value);
                }

                BinarySharedParamRecord? byEid = origRec.ElementId.HasValue &&
                                                 patchedActiveByEid.TryGetValue(origRec.ElementId.Value, out var eidHit)
                    ? eidHit
                    : null;

                BinarySharedParamRecord? byNewGuid = patchedActiveByGuid.TryGetValue(entry.NewGuid, out var guidHits) &&
                                                     guidHits.Count > 0
                    ? guidHits[0]
                    : null;

                BinarySharedParamRecord? patchedRec = byEid ?? byNewGuid;
                var issues = new List<string>();

                if (patchedRec == null)
                {
                    issues.Add($"Element missing in patched Global/Latest (expected ElementId={origRec.ElementId}, new_guid={entry.NewGuid}).");
                }
                else
                {
                    // 1. ElementId 1:1
                    if (!origRec.ElementId.HasValue || !patchedRec.ElementId.HasValue || origRec.ElementId.Value != patchedRec.ElementId.Value)
                    {
                        issues.Add($"ElementId mismatch: expected {origRec.ElementId?.ToString() ?? "null"}, got {patchedRec.ElementId?.ToString() ?? "null"}.");
                    }

                    // 2. Expected GUID
                    if (!string.Equals(patchedRec.Guid, entry.NewGuid, StringComparison.Ordinal))
                    {
                        issues.Add($"GUID mismatch: expected {entry.NewGuid}, got {patchedRec.Guid}.");
                    }

                    // 3. Expected Name (strict when PatchName == true or RenameOnly)
                    bool requireNewName = (entry.PatchName || entry.IsRenameOnly) && !string.IsNullOrEmpty(entry.NewName);
                    if (requireNewName && !string.Equals(patchedRec.Name, entry.NewName, StringComparison.Ordinal))
                    {
                        issues.Add($"Name mismatch: expected '{entry.NewName}', got '{patchedRec.Name}'.");
                    }

                    // 4. DataType & StorageType immutability
                    if (!string.Equals(origRec.FopDataType, patchedRec.FopDataType, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(origRec.StorageType, patchedRec.StorageType, StringComparison.OrdinalIgnoreCase) ||
                        (string.Equals(origRec.FopDataType, "FAMILYTYPE", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(origRec.DataCategory, patchedRec.DataCategory, StringComparison.OrdinalIgnoreCase)))
                    {
                        issues.Add(
                            $"Type changed unexpectedly: {origRec.FopDataType} ({origRec.StorageType}) -> {patchedRec.FopDataType} ({patchedRec.StorageType}).");
                    }
                }

                // 5. Old active GUID disappeared from Global/Latest (unless rename-only or cyclic swap target)
                bool? oldGuidRemoved = null;
                if (!entry.IsRenameOnly && !expectedSurvivingOldGuids.Contains(entry.OldGuid))
                {
                    bool stillActive = patchedActiveByGuid.ContainsKey(entry.OldGuid);
                    oldGuidRemoved = !stillActive;
                    if (stillActive)
                    {
                        issues.Add($"Old active GUID {entry.OldGuid} is still present in patched Global/Latest.");
                    }
                }
                else
                {
                    oldGuidRemoved = true;
                }

                bool rowPassed = issues.Count == 0;
                string message = rowPassed
                    ? (entry.IsRenameOnly
                        ? $"Rename verified (ElementId={origRec.ElementId}, GUID preserved)."
                        : $"Swap verified 1:1 (ElementId={origRec.ElementId}, DataType={origRec.FopDataType}).")
                    : string.Join(" ", issues);

                if (!rowPassed)
                {
                    report.Errors.Add($"[{origRec.Name}] {message}");
                }

                report.Items.Add(new OfflineCompareRow
                {
                    ElementIdBefore = origRec.ElementId,
                    ElementIdAfter = patchedRec?.ElementId,
                    OldGuid = origRec.Guid,
                    ExpectedNewGuid = entry.NewGuid,
                    ActualNewGuid = patchedRec?.Guid ?? string.Empty,
                    OldName = origRec.Name,
                    ExpectedNewName = (entry.PatchName || entry.IsRenameOnly) ? (entry.NewName ?? origRec.Name) : (entry.NewName ?? origRec.Name),
                    ActualNewName = patchedRec?.Name ?? string.Empty,
                    DataTypeBefore = origRec.FopDataType,
                    DataTypeAfter = patchedRec?.FopDataType ?? string.Empty,
                    StorageTypeBefore = origRec.StorageType,
                    StorageTypeAfter = patchedRec?.StorageType ?? string.Empty,
                    OldGuidRemovedFromGlobalLatest = oldGuidRemoved,
                    Status = rowPassed ? "PASS" : "FAIL",
                    Message = message
                });
            }

            // Ensure untouched active parameters in original model also survived intact
            foreach (var origRec in origActive)
            {
                if (origRec.ElementId.HasValue && checkedOrigEids.Contains(origRec.ElementId.Value))
                {
                    continue;
                }

                BinarySharedParamRecord? patchedRec = origRec.ElementId.HasValue &&
                                                      patchedActiveByEid.TryGetValue(origRec.ElementId.Value, out var hit)
                    ? hit
                    : null;

                if (patchedRec == null)
                {
                    string msg = $"Unmapped active parameter '{origRec.Name}' (ElementId={origRec.ElementId}, GUID={origRec.Guid}) disappeared in patched file.";
                    report.Errors.Add(msg);
                    report.Items.Add(new OfflineCompareRow
                    {
                        ElementIdBefore = origRec.ElementId,
                        OldGuid = origRec.Guid,
                        ExpectedNewGuid = origRec.Guid,
                        OldName = origRec.Name,
                        ExpectedNewName = origRec.Name,
                        DataTypeBefore = origRec.FopDataType,
                        StorageTypeBefore = origRec.StorageType,
                        Status = "FAIL",
                        Message = msg
                    });
                }
                else if (!string.Equals(origRec.Guid, patchedRec.Guid, StringComparison.Ordinal) ||
                         !string.Equals(origRec.FopDataType, patchedRec.FopDataType, StringComparison.OrdinalIgnoreCase) ||
                         !string.Equals(origRec.StorageType, patchedRec.StorageType, StringComparison.OrdinalIgnoreCase))
                {
                    string msg = $"Unmapped parameter '{origRec.Name}' (ElementId={origRec.ElementId}) mutated unexpectedly.";
                    report.Errors.Add(msg);
                    report.Items.Add(new OfflineCompareRow
                    {
                        ElementIdBefore = origRec.ElementId,
                        ElementIdAfter = patchedRec.ElementId,
                        OldGuid = origRec.Guid,
                        ExpectedNewGuid = origRec.Guid,
                        ActualNewGuid = patchedRec.Guid,
                        OldName = origRec.Name,
                        ExpectedNewName = origRec.Name,
                        ActualNewName = patchedRec.Name,
                        DataTypeBefore = origRec.FopDataType,
                        DataTypeAfter = patchedRec.FopDataType,
                        StorageTypeBefore = origRec.StorageType,
                        StorageTypeAfter = patchedRec.StorageType,
                        Status = "FAIL",
                        Message = msg
                    });
                }
            }
        }

        private static void CompareWithoutMapping(
            List<BinarySharedParamRecord> origActive,
            List<BinarySharedParamRecord> patchedActive,
            Dictionary<long, BinarySharedParamRecord> patchedActiveByEid,
            Dictionary<string, List<BinarySharedParamRecord>> patchedActiveByGuid,
            OfflineCompareReport report)
        {
            if (origActive.Count != patchedActive.Count)
            {
                report.Errors.Add($"Active SharedParameterElement count changed: original={origActive.Count}, patched={patchedActive.Count}.");
            }

            foreach (var origRec in origActive)
            {
                BinarySharedParamRecord? patchedRec = origRec.ElementId.HasValue &&
                                                      patchedActiveByEid.TryGetValue(origRec.ElementId.Value, out var hit)
                    ? hit
                    : null;

                if (patchedRec == null)
                {
                    string msg = $"ElementId={origRec.ElementId} ({origRec.Name}, {origRec.Guid}) missing in patched Global/Latest.";
                    report.Errors.Add(msg);
                    report.Items.Add(new OfflineCompareRow
                    {
                        ElementIdBefore = origRec.ElementId,
                        OldGuid = origRec.Guid,
                        OldName = origRec.Name,
                        DataTypeBefore = origRec.FopDataType,
                        StorageTypeBefore = origRec.StorageType,
                        Status = "FAIL",
                        Message = msg
                    });
                    continue;
                }

                bool typeOk = string.Equals(origRec.FopDataType, patchedRec.FopDataType, StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(origRec.StorageType, patchedRec.StorageType, StringComparison.OrdinalIgnoreCase);

                bool guidChanged = !string.Equals(origRec.Guid, patchedRec.Guid, StringComparison.Ordinal);
                bool nameChanged = !string.Equals(origRec.Name, patchedRec.Name, StringComparison.Ordinal);
                bool oldGuidRemoved = !guidChanged || !patchedActiveByGuid.ContainsKey(origRec.Guid);

                if (!typeOk || !oldGuidRemoved)
                {
                    string msg = !typeOk
                        ? $"Type mismatch for ElementId={origRec.ElementId}: {origRec.FopDataType} -> {patchedRec.FopDataType}."
                        : $"Old active GUID {origRec.Guid} remained in patched Global/Latest.";
                    report.Errors.Add(msg);
                    report.Items.Add(new OfflineCompareRow
                    {
                        ElementIdBefore = origRec.ElementId,
                        ElementIdAfter = patchedRec.ElementId,
                        OldGuid = origRec.Guid,
                        ExpectedNewGuid = patchedRec.Guid,
                        ActualNewGuid = patchedRec.Guid,
                        OldName = origRec.Name,
                        ExpectedNewName = patchedRec.Name,
                        ActualNewName = patchedRec.Name,
                        DataTypeBefore = origRec.FopDataType,
                        DataTypeAfter = patchedRec.FopDataType,
                        StorageTypeBefore = origRec.StorageType,
                        StorageTypeAfter = patchedRec.StorageType,
                        OldGuidRemovedFromGlobalLatest = oldGuidRemoved,
                        Status = "FAIL",
                        Message = msg
                    });
                    continue;
                }

                report.Items.Add(new OfflineCompareRow
                {
                    ElementIdBefore = origRec.ElementId,
                    ElementIdAfter = patchedRec.ElementId,
                    OldGuid = origRec.Guid,
                    ExpectedNewGuid = patchedRec.Guid,
                    ActualNewGuid = patchedRec.Guid,
                    OldName = origRec.Name,
                    ExpectedNewName = patchedRec.Name,
                    ActualNewName = patchedRec.Name,
                    DataTypeBefore = origRec.FopDataType,
                    DataTypeAfter = patchedRec.FopDataType,
                    StorageTypeBefore = origRec.StorageType,
                    StorageTypeAfter = patchedRec.StorageType,
                    OldGuidRemovedFromGlobalLatest = oldGuidRemoved,
                    Status = (guidChanged || nameChanged) ? "PASS" : "UNCHANGED",
                    Message = (guidChanged || nameChanged)
                        ? $"1:1 swap verified (ElementId={origRec.ElementId}, DataType={origRec.FopDataType})."
                        : "Unchanged parameter preserved 1:1."
                });
            }
        }

        private static BinarySharedParamRecord? SelectOrigMatch(List<BinarySharedParamRecord>? matches, long? preferredElementId)
        {
            if (matches == null || matches.Count == 0)
            {
                return null;
            }
            if (preferredElementId.HasValue)
            {
                var exact = matches.FirstOrDefault(m => m.ElementId == preferredElementId.Value);
                if (exact != null) return exact;
            }
            return matches[0];
        }

        private static Dictionary<string, List<BinarySharedParamRecord>> IndexActiveByGuid(IReadOnlyList<BinarySharedParamRecord> active)
        {
            var map = new Dictionary<string, List<BinarySharedParamRecord>>(StringComparer.Ordinal);
            foreach (var r in active)
            {
                string g = GuidNormalizer.TryNormalize(r.Guid, out var norm) ? norm : r.Guid.ToLowerInvariant();
                if (!map.TryGetValue(g, out var list))
                {
                    list = new List<BinarySharedParamRecord>();
                    map[g] = list;
                }
                list.Add(r);
            }
            return map;
        }

        private static (Dictionary<long, BinarySharedParamRecord> ByEid, List<long> Duplicates) IndexActiveByElementId(
            IReadOnlyList<BinarySharedParamRecord> active)
        {
            var map = new Dictionary<long, BinarySharedParamRecord>();
            var dups = new List<long>();
            foreach (var r in active)
            {
                if (!r.ElementId.HasValue) continue;
                long eid = r.ElementId.Value;
                if (map.ContainsKey(eid))
                {
                    dups.Add(eid);
                }
                else
                {
                    map[eid] = r;
                }
            }
            return (map, dups);
        }
    }
}
