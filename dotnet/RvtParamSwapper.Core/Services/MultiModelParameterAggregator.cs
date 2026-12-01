using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;

namespace RvtParamSwapper.Core.Services
{
    public sealed class MultiModelFileSummary
    {
        public string FilePath { get; set; } = string.Empty;
        public string FileName => Path.GetFileName(FilePath);
        public string RevitVersion { get; set; } = string.Empty;
        public int? RevitYear { get; set; }
        public string ProfileSource { get; set; } = RevitProfileSource.BuiltIn.ToString();
        public bool IsWorkshared { get; set; }
        public string WorksharingStatus { get; set; } = "Unknown";
        public long FileSizeBytes { get; set; }
        public int TotalRecords { get; set; }
        public int ActiveRecordsCount { get; set; }
        public int HistoricalRecordsCount => Math.Max(0, TotalRecords - ActiveRecordsCount);
        public List<string> Warnings { get; set; } = new List<string>();

        public string FileSizeDisplay
        {
            get
            {
                if (FileSizeBytes >= 1024L * 1024L)
                {
                    return $"{FileSizeBytes / (1024.0 * 1024.0):F1} MB";
                }
                if (FileSizeBytes >= 1024L)
                {
                    return $"{FileSizeBytes / 1024.0:F0} KB";
                }
                return $"{FileSizeBytes} B";
            }
        }
    }

    public sealed class MultiModelAggregationResult
    {
        public ProjectSnapshot Snapshot { get; set; } = new ProjectSnapshot();
        public List<MultiModelFileSummary> Files { get; set; } = new List<MultiModelFileSummary>();
        public Dictionary<string, BinaryParamInventory> InventoriesByFile { get; set; } =
            new Dictionary<string, BinaryParamInventory>(StringComparer.OrdinalIgnoreCase);
        public List<string> Warnings { get; set; } = new List<string>();
        public int CrossFileConflictsCount { get; set; }
    }

    /// <summary>
    /// Aggregates SharedParameterElements extracted offline from 1..N closed .rvt / .rte / .rfa files
    /// into a single ProjectSnapshot with FoundInFilesCount and cross-file type/name conflict detection.
    /// </summary>
    public static class MultiModelParameterAggregator
    {
        private static readonly Regex ForgeGroupVersionRegex = new Regex(@"-\d+(?:\.\d+)*$", RegexOptions.Compiled);
        private static readonly Regex CamelSplitRegex = new Regex(@"(?<=[a-z0-9])(?=[A-Z])", RegexOptions.Compiled);

        public static MultiModelAggregationResult AggregateFiles(
            IReadOnlyList<string> rvtPaths,
            bool includeHistorical = false,
            IProgress<(int Current, int Total, string Message)>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (rvtPaths == null) throw new ArgumentNullException(nameof(rvtPaths));

            var uniquePaths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in rvtPaths)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string full = Path.GetFullPath(raw);
                if (seen.Add(full))
                {
                    uniquePaths.Add(full);
                }
            }

            var inventories = new List<BinaryParamInventory>(uniquePaths.Count);
            for (int i = 0; i < uniquePaths.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string file = uniquePaths[i];
                string fileName = Path.GetFileName(file);
                progress?.Report((i + 1, uniquePaths.Count, $"[{i + 1}/{uniquePaths.Count}] Scanning {fileName}..."));

                BinaryParamInventory inv = RvtParamBinaryInspector.ExtractFromRvt(
                    file,
                    msg =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        progress?.Report((i + 1, uniquePaths.Count, $"[{i + 1}/{uniquePaths.Count}] {fileName}: {msg}"));
                    });
                inventories.Add(inv);
            }

            return AggregateInventories(inventories, includeHistorical);
        }

        public static MultiModelAggregationResult AggregateInventories(
            IReadOnlyList<BinaryParamInventory> inventories,
            bool includeHistorical = false)
        {
            if (inventories == null) throw new ArgumentNullException(nameof(inventories));

            var result = new MultiModelAggregationResult();
            if (inventories.Count == 0)
            {
                result.Snapshot = new ProjectSnapshot
                {
                    ProjectName = "No models loaded",
                    TotalFilesCount = 0
                };
                return result;
            }

            var perGuidOccurrences = new Dictionary<string, List<(BinaryParamInventory Inventory, BinarySharedParamRecord Record, bool AnyActiveInFile)>>(StringComparer.Ordinal);
            var revitVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool anyWorkshared = false;

            foreach (var inv in inventories)
            {
                string filePath = inv.FilePath ?? string.Empty;
                long fileSize = 0;
                try
                {
                    if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
                    {
                        fileSize = new FileInfo(filePath).Length;
                    }
                }
                catch
                {
                    // Ignore IO probe error on synthetic in-memory inventories
                }

                if (!string.IsNullOrWhiteSpace(inv.RevitVersion))
                {
                    revitVersions.Add(inv.RevitVersion!.Trim());
                }
                if (inv.IsWorkshared == true)
                {
                    anyWorkshared = true;
                }

                result.Files.Add(new MultiModelFileSummary
                {
                    FilePath = filePath,
                    RevitVersion = inv.RevitVersion ?? "Unknown",
                    RevitYear = inv.RevitYear,
                    ProfileSource = inv.ProfileSource ?? RevitProfileSource.BuiltIn.ToString(),
                    IsWorkshared = inv.IsWorkshared == true,
                    WorksharingStatus = inv.WorksharingStatus ?? (inv.IsWorkshared == true ? "Enabled" : "Not enabled"),
                    FileSizeBytes = fileSize,
                    TotalRecords = inv.Records.Count,
                    ActiveRecordsCount = inv.ActiveRecordsCount,
                    Warnings = new List<string>(inv.Warnings)
                });

                if (!string.IsNullOrWhiteSpace(filePath) && !result.InventoriesByFile.ContainsKey(filePath))
                {
                    result.InventoriesByFile[filePath] = inv;
                }

                foreach (var w in inv.Warnings)
                {
                    result.Warnings.Add($"[{Path.GetFileName(filePath)}] {w}");
                }

                var byGuidInFile = new Dictionary<string, List<BinarySharedParamRecord>>(StringComparer.Ordinal);
                foreach (var rec in inv.Records)
                {
                    string normGuid = GuidNormalizer.TryNormalize(rec.Guid, out var ng)
                        ? ng
                        : (rec.Guid ?? string.Empty).Trim().ToLowerInvariant();
                    if (string.IsNullOrEmpty(normGuid))
                    {
                        continue;
                    }
                    if (!byGuidInFile.TryGetValue(normGuid, out var list))
                    {
                        list = new List<BinarySharedParamRecord>();
                        byGuidInFile[normGuid] = list;
                    }
                    list.Add(rec);
                }

                foreach (var kvp in byGuidInFile)
                {
                    bool hasActive = kvp.Value.Any(r => r.IsActiveInGlobalLatest);
                    if (!includeHistorical && !hasActive)
                    {
                        continue;
                    }

                    BinarySharedParamRecord rep = kvp.Value.FirstOrDefault(r => r.IsActiveInGlobalLatest) ?? kvp.Value[0];
                    if (!perGuidOccurrences.TryGetValue(kvp.Key, out var aggList))
                    {
                        aggList = new List<(BinaryParamInventory, BinarySharedParamRecord, bool)>();
                        perGuidOccurrences[kvp.Key] = aggList;
                    }
                    aggList.Add((inv, rep, hasActive));
                }
            }

            var aggregatedParams = new List<ProjectSharedParameter>(perGuidOccurrences.Count);
            int conflictsCount = 0;

            foreach (var kvp in perGuidOccurrences)
            {
                string normGuid = kvp.Key;
                var occs = kvp.Value;

                var repOcc = occs.FirstOrDefault(o => o.AnyActiveInFile);
                if (repOcc.Record == null)
                {
                    repOcc = occs[0];
                }
                BinarySharedParamRecord rep = repOcc.Record;

                // Detect cross-file type conflicts (FopDataType / StorageType / FAMILYTYPE DataCategory)
                var distinctTypes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                var distinctNames = new Dictionary<string, List<string>>(StringComparer.Ordinal);

                var sourceFiles = new List<string>(occs.Count);
                var elementIdsByFile = new List<string>(occs.Count);

                foreach (var (inv, rec, isActiveInFile) in occs)
                {
                    string fPath = inv.FilePath ?? string.Empty;
                    string fName = string.IsNullOrEmpty(fPath) ? "<memory>" : Path.GetFileName(fPath);
                    sourceFiles.Add(fPath);

                    string eidText = rec.ElementId.HasValue
                        ? rec.ElementId.Value.ToString(CultureInfo.InvariantCulture)
                        : "-";
                    string stateTag = isActiveInFile ? string.Empty : " [Historical]";
                    elementIdsByFile.Add($"{fName}: ElementId={eidText}, Name='{rec.Name}', Type={rec.FopDataType} ({rec.StorageType}){stateTag}");

                    string typeKey = string.Equals(rec.FopDataType, "FAMILYTYPE", StringComparison.OrdinalIgnoreCase)
                        ? $"{rec.FopDataType.ToUpperInvariant()}|{rec.StorageType}|{rec.DataCategory}"
                        : $"{rec.FopDataType.ToUpperInvariant()}|{rec.StorageType}";
                    string typeLabel = string.IsNullOrWhiteSpace(rec.DataCategory)
                        ? $"{rec.FopDataType} ({rec.StorageType})"
                        : $"{rec.FopDataType} [{rec.DataCategory}] ({rec.StorageType})";

                    if (!distinctTypes.TryGetValue(typeKey, out var typeFiles))
                    {
                        typeFiles = new List<string>();
                        distinctTypes[typeKey] = typeFiles;
                    }
                    typeFiles.Add($"{fName} = {typeLabel}");

                    string pName = rec.Name ?? string.Empty;
                    if (!distinctNames.TryGetValue(pName, out var nameFiles))
                    {
                        nameFiles = new List<string>();
                        distinctNames[pName] = nameFiles;
                    }
                    nameFiles.Add(fName);
                }

                bool hasTypeConflict = distinctTypes.Count > 1;
                string conflictReason = string.Empty;
                if (hasTypeConflict)
                {
                    conflictsCount++;
                    string details = string.Join("; ", distinctTypes.Values.Select(v => v[0]));
                    conflictReason =
                        $"Cross-File Type Conflict for '{rep.Name}' ({normGuid}): models disagree on parameter type ({details}). " +
                        "Auto-Match is blocked for this row until the conflicting file is excluded or aligned.";
                    result.Warnings.Add(conflictReason);
                }

                bool hasNameVariance = distinctNames.Count > 1;
                string nameVarianceSummary = string.Empty;
                if (hasNameVariance)
                {
                    nameVarianceSummary = string.Join("; ", distinctNames.Select(dn => $"'{dn.Key}' in [{string.Join(", ", dn.Value)}]"));
                    result.Warnings.Add($"Cross-File Name Variance for {normGuid}: {nameVarianceSummary}");
                }

                bool isActiveAnywhere = occs.Any(o => o.AnyActiveInFile);

                aggregatedParams.Add(new ProjectSharedParameter
                {
                    ElementId = rep.ElementId ?? 0,
                    Guid = normGuid,
                    Name = rep.Name,
                    FopDataType = rep.FopDataType,
                    StorageType = rep.StorageType,
                    DataCategory = rep.DataCategory,
                    ForgeSpecId = rep.SpecForgeId,
                    BindingKind = ParameterBindingKinds.FamilyOrUnbound,
                    GroupName = FormatGroupForgeId(rep.GroupForgeId),
                    Visible = true,
                    FoundInFilesCount = occs.Count,
                    TotalFilesCount = inventories.Count,
                    SourceFiles = sourceFiles,
                    ElementIdsByFile = elementIdsByFile,
                    IsActive = isActiveAnywhere,
                    HasCrossFileConflict = hasTypeConflict,
                    CrossFileConflictReason = conflictReason,
                    HasCrossFileNameVariance = hasNameVariance,
                    CrossFileNameSummary = nameVarianceSummary,
                    Description = rep.Description,
                    StreamPath = rep.StreamPath
                });
            }

            aggregatedParams = aggregatedParams
                .OrderByDescending(p => p.IsActive)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.Guid, StringComparer.Ordinal)
                .ToList();

            string revitVersionDisplay = revitVersions.Count switch
            {
                0 => "Unknown",
                1 => revitVersions.First(),
                _ => "Mixed (" + string.Join(", ", revitVersions.OrderBy(v => v, StringComparer.Ordinal)) + ")"
            };

            string projectName = inventories.Count == 1
                ? Path.GetFileNameWithoutExtension(inventories[0].FilePath ?? "Model")
                : $"{inventories.Count} Revit Models";

            string projectPath = inventories.Count == 1
                ? (inventories[0].FilePath ?? string.Empty)
                : string.Join("; ", inventories.Select(i => Path.GetFileName(i.FilePath)));

            result.CrossFileConflictsCount = conflictsCount;
            result.Snapshot = new ProjectSnapshot
            {
                ProjectName = projectName,
                ProjectPath = projectPath,
                RevitVersion = revitVersionDisplay,
                IsWorkshared = anyWorkshared,
                IsFamilyDocument = inventories.Count == 1 &&
                                   string.Equals(Path.GetExtension(inventories[0].FilePath), ".rfa", StringComparison.OrdinalIgnoreCase),
                SourceFiles = inventories.Select(i => i.FilePath ?? string.Empty).ToList(),
                TotalFilesCount = inventories.Count,
                Parameters = aggregatedParams
            };

            return result;
        }

        public static string FormatGroupForgeId(string? groupForgeId)
        {
            if (string.IsNullOrWhiteSpace(groupForgeId))
            {
                return string.Empty;
            }

            string raw = groupForgeId!.Trim();
            int colonIdx = raw.LastIndexOf(':');
            string tail = colonIdx >= 0 && colonIdx + 1 < raw.Length
                ? raw.Substring(colonIdx + 1)
                : raw;

            tail = ForgeGroupVersionRegex.Replace(tail, string.Empty);
            if (string.IsNullOrWhiteSpace(tail))
            {
                return raw;
            }

            string spaced = CamelSplitRegex.Replace(tail.Replace('_', ' '), " ");
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(spaced.Trim());
        }
    }
}
