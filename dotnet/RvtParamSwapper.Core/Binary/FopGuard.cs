using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;

namespace RvtParamSwapper.Core.Binary
{
    public sealed class FopGuardException : Exception
    {
        public GuardResult? Result { get; }

        public FopGuardException(string message, GuardResult? result = null)
            : base(message)
        {
            Result = result;
        }
    }

    public sealed class GuardIssue
    {
        [JsonPropertyName("severity")]
        public string Severity { get; set; } = "ERROR";

        [JsonPropertyName("code")]
        public string Code { get; set; } = string.Empty;

        [JsonPropertyName("old_guid")]
        public string OldGuid { get; set; } = string.Empty;

        [JsonPropertyName("new_guid")]
        public string NewGuid { get; set; } = string.Empty;

        [JsonPropertyName("old_name")]
        public string OldName { get; set; } = string.Empty;

        [JsonPropertyName("new_name")]
        public string NewName { get; set; } = string.Empty;

        [JsonPropertyName("rvt_type")]
        public string RvtType { get; set; } = string.Empty;

        [JsonPropertyName("fop_type")]
        public string FopType { get; set; } = string.Empty;

        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;
    }

    public sealed class GuardResult
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        [JsonPropertyName("is_ok")]
        public bool IsOk => Errors.Count == 0;

        [JsonPropertyName("valid_count")]
        public int ValidCount => ValidMappings.Count;

        [JsonPropertyName("skipped_missing_count")]
        public int SkippedMissingCount => SkippedMissing.Count;

        [JsonPropertyName("skipped_incompatible_count")]
        public int SkippedIncompatibleCount => SkippedIncompatible.Count;

        [JsonPropertyName("error_count")]
        public int ErrorCount => Errors.Count;

        [JsonPropertyName("warning_count")]
        public int WarningCount => Warnings.Count;

        [JsonPropertyName("info_count")]
        public int InfoCount => Info.Count;

        [JsonPropertyName("valid_mappings")]
        public List<MappingEntry> ValidMappings { get; } = new List<MappingEntry>();

        [JsonPropertyName("skipped_missing")]
        public List<MappingEntry> SkippedMissing { get; } = new List<MappingEntry>();

        [JsonPropertyName("skipped_incompatible")]
        public List<GuardIssue> SkippedIncompatible { get; } = new List<GuardIssue>();

        [JsonPropertyName("errors")]
        public List<GuardIssue> Errors { get; } = new List<GuardIssue>();

        [JsonPropertyName("warnings")]
        public List<GuardIssue> Warnings { get; } = new List<GuardIssue>();

        [JsonPropertyName("info")]
        public List<GuardIssue> Info { get; } = new List<GuardIssue>();

        [JsonPropertyName("inventory_summary")]
        public Dictionary<string, object?> InventorySummary { get; } = new Dictionary<string, object?>();

        public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
    }

    /// <summary>
    /// Independent pre-flight FOP Guard auditing mappings against real binary RVT truth and target FOP (.txt).
    /// Zero trust in mapping.json / CSV metadata.
    /// </summary>
    public static class FopGuard
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static GuardResult ValidateMappingAgainstRvtAndFop(
            string rvtPath,
            MappingSpec mapping,
            string? fopPath,
            bool skipMissing = false,
            bool skipIncompatible = false,
            bool allowHistoricalCollision = false,
            bool allowVariableLengthNames = false,
            BinaryParamInventory? inventory = null,
            Action<string>? progressCb = null,
            bool updateDescriptions = false,
            bool overwriteEmptyDescriptions = false)
        {
            if (string.IsNullOrWhiteSpace(rvtPath)) throw new ArgumentException("RVT path must not be empty.", nameof(rvtPath));
            if (mapping == null) throw new ArgumentNullException(nameof(mapping));

            MappingSpec spec = mapping.ValidateAndNormalize();
            var result = new GuardResult();

            var (fopDoc, resolvedFopPath) = ResolveFopDocument(spec, fopPath, result.Warnings);
            if (fopDoc != null)
            {
                foreach (var fw in fopDoc.Warnings)
                {
                    result.Warnings.Add(new GuardIssue
                    {
                        Severity = "WARNING",
                        Code = "FOP_PARSE_WARNING",
                        Message = fw
                    });
                }
            }

            BinaryParamInventory inv = inventory ?? RvtParamBinaryInspector.ExtractFromRvt(rvtPath, progressCb);
            foreach (var iw in inv.Warnings)
            {
                result.Warnings.Add(new GuardIssue
                {
                    Severity = "WARNING",
                    Code = "INVENTORY_WARNING",
                    Message = iw
                });
            }

            var oldGuidSet = new HashSet<string>(spec.Mappings.Select(e => e.OldGuid), StringComparer.Ordinal);

            foreach (var entry in spec.Mappings)
            {
                string oldG = entry.OldGuid;
                string newG = entry.NewGuid;
                bool isRenameOnly = string.Equals(oldG, newG, StringComparison.Ordinal);

                inv.ByGuid.TryGetValue(oldG, out var oldRecords);
                BinarySharedParamRecord? rvtRec = oldRecords != null && oldRecords.Count > 0
                    ? SelectRepresentativeRecord(oldRecords)
                    : null;

                FopParameter? fopParam = null;
                if (fopDoc != null)
                {
                    fopDoc.ByGuid.TryGetValue(newG, out fopParam);
                }

                string effOldName = (!string.IsNullOrEmpty(rvtRec?.Name) ? rvtRec!.Name : entry.OldName) ?? string.Empty;
                string effNewName = (fopParam != null ? fopParam.Name : entry.NewName) ?? string.Empty;
                string rvtTypeDesc = rvtRec != null
                    ? $"{rvtRec.FopDataType} ({rvtRec.StorageType})"
                    : "NOT_IN_RVT";
                string fopTypeDesc = fopParam != null
                    ? $"{fopParam.DataType} ({FopDataTypeCatalog.ResolveFopStorageType(fopParam.DataType)})"
                    : (fopDoc != null ? "NOT_IN_FOP" : (entry.DataType ?? "NO_FOP"));

                // 1. Check new_guid exists in target FOP
                if (fopDoc != null && fopParam == null)
                {
                    result.Errors.Add(new GuardIssue
                    {
                        Severity = "ERROR",
                        Code = "NEW_GUID_NOT_IN_FOP",
                        OldGuid = oldG,
                        NewGuid = newG,
                        OldName = effOldName,
                        NewName = entry.NewName ?? string.Empty,
                        RvtType = rvtTypeDesc,
                        FopType = "NOT_IN_FOP",
                        Message = $"Target new_guid {newG} ({entry.NewName ?? "unnamed"}) not found in Shared Parameter File '{resolvedFopPath}'."
                    });
                    continue;
                }

                // 2. Check old_guid exists in .rvt
                if (rvtRec == null)
                {
                    string fileName = Path.GetFileName(rvtPath);
                    if (skipMissing)
                    {
                        result.SkippedMissing.Add(entry);
                        result.Warnings.Add(new GuardIssue
                        {
                            Severity = "WARNING",
                            Code = "OLD_GUID_NOT_IN_RVT",
                            OldGuid = oldG,
                            NewGuid = newG,
                            OldName = effOldName,
                            NewName = effNewName,
                            RvtType = "NOT_IN_RVT",
                            FopType = fopTypeDesc,
                            Message = $"old_guid {oldG} ({(string.IsNullOrEmpty(effOldName) ? "unnamed" : effOldName)}) not found in {fileName}; skipped (--skip-missing)."
                        });
                    }
                    else
                    {
                        result.Errors.Add(new GuardIssue
                        {
                            Severity = "ERROR",
                            Code = "OLD_GUID_NOT_IN_RVT",
                            OldGuid = oldG,
                            NewGuid = newG,
                            OldName = effOldName,
                            NewName = effNewName,
                            RvtType = "NOT_IN_RVT",
                            FopType = fopTypeDesc,
                            Message = $"old_guid {oldG} ({(string.IsNullOrEmpty(effOldName) ? "unnamed" : effOldName)}) not found in {fileName}."
                        });
                    }
                    continue;
                }

                // 3. Check collision of new_guid in .rvt (unless rename-only or cyclic swap)
                if (!isRenameOnly && !oldGuidSet.Contains(newG) && inv.ByGuid.TryGetValue(newG, out var collRecs))
                {
                    var activeColl = collRecs.Where(r => r.IsActiveInGlobalLatest).ToList();
                    if (activeColl.Count > 0)
                    {
                        string loc = string.Join(", ", activeColl.Select(r => $"{r.StreamPath}[ch={r.ChunkIndex}@0x{r.Offset:x}]"));
                        result.Errors.Add(new GuardIssue
                        {
                            Severity = "ERROR",
                            Code = "GUID_COLLISION_ACTIVE",
                            OldGuid = oldG,
                            NewGuid = newG,
                            OldName = effOldName,
                            NewName = effNewName,
                            RvtType = rvtTypeDesc,
                            FopType = fopTypeDesc,
                            Message = $"Active collision: new_guid {newG} already exists in Global/Latest and {loc}."
                        });
                        continue;
                    }

                    string histLoc = string.Join(", ", collRecs.Select(r => $"{r.StreamPath}[ch={r.ChunkIndex}@0x{r.Offset:x}]"));
                    var histIssue = new GuardIssue
                    {
                        Severity = allowHistoricalCollision ? "WARNING" : "ERROR",
                        Code = "GUID_COLLISION_HISTORICAL",
                        OldGuid = oldG,
                        NewGuid = newG,
                        OldName = effOldName,
                        NewName = effNewName,
                        RvtType = rvtTypeDesc,
                        FopType = fopTypeDesc,
                        Message = $"Historical partition collision: new_guid {newG} exists in inactive stream(s) {histLoc} (not in Global/Latest)."
                    };
                    if (allowHistoricalCollision)
                    {
                        result.Warnings.Add(histIssue);
                    }
                    else
                    {
                        result.Errors.Add(histIssue);
                        continue;
                    }
                }

                // 4. Check RVT binary type is known and compatible with FOP
                if (rvtRec.FopDataType.StartsWith("UNKNOWN:", StringComparison.Ordinal) ||
                    string.Equals(rvtRec.StorageType, "Unknown", StringComparison.OrdinalIgnoreCase))
                {
                    var unkIssue = new GuardIssue
                    {
                        Severity = skipIncompatible ? "WARNING" : "ERROR",
                        Code = "UNKNOWN_RVT_DATA_TYPE",
                        OldGuid = oldG,
                        NewGuid = newG,
                        OldName = effOldName,
                        NewName = effNewName,
                        RvtType = rvtTypeDesc,
                        FopType = fopTypeDesc,
                        Message = $"Parameter '{effOldName}' ({oldG}) has unmapped binary type {rvtRec.SpecForgeId}; cannot guarantee Shared Parameter File type compatibility."
                    };
                    if (skipIncompatible)
                    {
                        result.SkippedIncompatible.Add(unkIssue);
                        result.Warnings.Add(unkIssue);
                    }
                    else
                    {
                        result.Errors.Add(unkIssue);
                    }
                    continue;
                }

                if (!string.IsNullOrEmpty(entry.DataType) &&
                    !string.Equals(entry.DataType!.Trim().ToUpperInvariant(), rvtRec.FopDataType, StringComparison.Ordinal))
                {
                    result.Warnings.Add(new GuardIssue
                    {
                        Severity = "WARNING",
                        Code = "MAPPING_DATA_TYPE_OVERRIDDEN_BY_RVT",
                        OldGuid = oldG,
                        NewGuid = newG,
                        OldName = effOldName,
                        NewName = effNewName,
                        RvtType = rvtTypeDesc,
                        FopType = fopTypeDesc,
                        Message = $"Mapping declared data_type='{entry.DataType}' for '{effOldName}' ({oldG}), but .rvt binary contains {rvtTypeDesc}; using .rvt truth."
                    });
                }

                if (fopParam != null)
                {
                    string fopSt = FopDataTypeCatalog.ResolveFopStorageType(fopParam.DataType);
                    string fopDtUpper = fopParam.DataType.Trim().ToUpperInvariant();
                    var (mismatchCode, mismatchReason) = CheckTypeCompatibility(
                        rvtRec,
                        fopParam,
                        effOldName,
                        oldG,
                        newG,
                        rvtTypeDesc,
                        fopTypeDesc,
                        fopSt,
                        fopDtUpper);

                    if (mismatchCode != null)
                    {
                        var incompat = new GuardIssue
                        {
                            Severity = skipIncompatible ? "WARNING" : "ERROR",
                            Code = mismatchCode,
                            OldGuid = oldG,
                            NewGuid = newG,
                            OldName = effOldName,
                            NewName = effNewName,
                            RvtType = rvtTypeDesc,
                            FopType = fopTypeDesc,
                            Message = mismatchReason
                        };
                        if (skipIncompatible)
                        {
                            result.SkippedIncompatible.Add(incompat);
                            result.Warnings.Add(incompat);
                        }
                        else
                        {
                            result.Errors.Add(incompat);
                        }
                        continue;
                    }

                    if (!string.IsNullOrEmpty(entry.NewName) && !string.Equals(entry.NewName, fopParam.Name, StringComparison.Ordinal))
                    {
                        result.Warnings.Add(new GuardIssue
                        {
                            Severity = "WARNING",
                            Code = "NAME_MISMATCH_WITH_FOP",
                            OldGuid = oldG,
                            NewGuid = newG,
                            OldName = effOldName,
                            NewName = fopParam.Name,
                            RvtType = rvtTypeDesc,
                            FopType = fopTypeDesc,
                            Message = $"Mapping new_name '{entry.NewName}' differs from Shared Parameter File name '{fopParam.Name}' for {newG}; Shared Parameter File name is authoritative."
                        });
                    }
                }

                // 5. Rename-only, UpdateDescriptionOnly, and UTF-16LE name length availability checks
                bool effectivePatchName = entry.PatchName;
                if (isRenameOnly)
                {
                    if (string.IsNullOrEmpty(effNewName) ||
                        (!string.IsNullOrEmpty(effOldName) && string.Equals(effOldName, effNewName, StringComparison.Ordinal)))
                    {
                        bool canUpdateDesc = updateDescriptions &&
                                             fopParam != null &&
                                             MappingValidator.NeedsDescriptionUpdate(
                                                 rvtRec.Description,
                                                 fopParam.Description,
                                                 updateDescriptions: true,
                                                 overwriteEmptyDescriptions: overwriteEmptyDescriptions);
                        if (canUpdateDesc && fopParam != null)
                        {
                            result.Info.Add(new GuardIssue
                            {
                                Severity = "INFO",
                                Code = "DESCRIPTION_ONLY_MATCH",
                                OldGuid = oldG,
                                NewGuid = newG,
                                OldName = effOldName,
                                NewName = effNewName,
                                RvtType = rvtTypeDesc,
                                FopType = fopTypeDesc,
                                Message = $"Description-only update ready (GUID & Name preserved {oldG}): '{rvtRec.Description}' -> '{fopParam.Description}'."
                            });
                            effectivePatchName = false;
                        }
                        else
                        {
                            result.Info.Add(new GuardIssue
                            {
                                Severity = "INFO",
                                Code = "NO_OP_ALREADY_MATCHES",
                                OldGuid = oldG,
                                NewGuid = newG,
                                OldName = effOldName,
                                NewName = effNewName,
                                RvtType = rvtTypeDesc,
                                FopType = fopTypeDesc,
                                Message = $"Rename-only mapping already matches RVT name '{effOldName}'; skipped as no-op."
                            });
                            continue;
                        }
                    }
                    else
                    {
                        int oldU16Len = !string.IsNullOrEmpty(effOldName) ? Encoding.Unicode.GetByteCount(effOldName) : 0;
                        int newU16Len = Encoding.Unicode.GetByteCount(effNewName);
                        int deltaBytes = newU16Len - oldU16Len;
                        if (deltaBytes != 0 && !allowVariableLengthNames)
                        {
                            result.Errors.Add(new GuardIssue
                            {
                                Severity = "ERROR",
                                Code = "VARIABLE_LENGTH_NAME_REQUIRED",
                                OldGuid = oldG,
                                NewGuid = newG,
                                OldName = effOldName,
                                NewName = effNewName,
                                RvtType = rvtTypeDesc,
                                FopType = fopTypeDesc,
                                Message = $"Rename-only mapping changes name length ('{effOldName}' -> '{effNewName}', delta_bytes={deltaBytes:+#;-#;0}); pass --patch-names."
                            });
                            continue;
                        }

                        result.Info.Add(new GuardIssue
                        {
                            Severity = "INFO",
                            Code = "RENAME_ONLY_MATCH",
                            OldGuid = oldG,
                            NewGuid = newG,
                            OldName = effOldName,
                            NewName = effNewName,
                            RvtType = rvtTypeDesc,
                            FopType = fopTypeDesc,
                            Message = $"Rename-only swap ready (GUID preserved {oldG}): '{effOldName}' -> '{effNewName}'."
                        });
                        result.Info.Add(new GuardIssue
                        {
                            Severity = "INFO",
                            Code = deltaBytes == 0 ? "SAME_LENGTH_NAME_AVAILABLE" : "VARIABLE_LENGTH_NAME_READY",
                            OldGuid = oldG,
                            NewGuid = newG,
                            OldName = effOldName,
                            NewName = effNewName,
                            RvtType = rvtTypeDesc,
                            FopType = fopTypeDesc,
                            Message = deltaBytes == 0
                                ? $"In-place same-length name swap available: '{effOldName}' -> '{effNewName}'."
                                : $"Variable-length name swap ready ('{effOldName}' -> '{effNewName}', delta_bytes={deltaBytes:+#;-#;0})."
                        });
                        effectivePatchName = true;
                    }
                }
                else if (!string.IsNullOrEmpty(effOldName) &&
                         !string.IsNullOrEmpty(effNewName) &&
                         !string.Equals(effOldName, effNewName, StringComparison.Ordinal))
                {
                    int oldU16Len = Encoding.Unicode.GetByteCount(effOldName);
                    int newU16Len = Encoding.Unicode.GetByteCount(effNewName);
                    int deltaBytes = newU16Len - oldU16Len;
                    if (deltaBytes == 0)
                    {
                        result.Info.Add(new GuardIssue
                        {
                            Severity = "INFO",
                            Code = "SAME_LENGTH_NAME_AVAILABLE",
                            OldGuid = oldG,
                            NewGuid = newG,
                            OldName = effOldName,
                            NewName = effNewName,
                            RvtType = rvtTypeDesc,
                            FopType = fopTypeDesc,
                            Message = $"In-place same-length name swap available: '{effOldName}' -> '{effNewName}'."
                        });
                    }
                    else if (allowVariableLengthNames)
                    {
                        result.Info.Add(new GuardIssue
                        {
                            Severity = "INFO",
                            Code = "VARIABLE_LENGTH_NAME_READY",
                            OldGuid = oldG,
                            NewGuid = newG,
                            OldName = effOldName,
                            NewName = effNewName,
                            RvtType = rvtTypeDesc,
                            FopType = fopTypeDesc,
                            Message = $"Variable-length name swap ready ('{effOldName}' -> '{effNewName}', delta_bytes={deltaBytes:+#;-#;0})."
                        });
                    }
                    else
                    {
                        result.Warnings.Add(new GuardIssue
                        {
                            Severity = "WARNING",
                            Code = "DIFF_LENGTH_NAME_WARNING",
                            OldGuid = oldG,
                            NewGuid = newG,
                            OldName = effOldName,
                            NewName = effNewName,
                            RvtType = rvtTypeDesc,
                            FopType = fopTypeDesc,
                            Message = $"Name lengths differ ({effOldName.Length} vs {effNewName.Length} chars): '{effOldName}' -> '{effNewName}'; only GUID will be replaced."
                        });
                    }
                }

                result.ValidMappings.Add(new MappingEntry
                {
                    OldGuid = entry.OldGuid,
                    NewGuid = entry.NewGuid,
                    OldName = string.IsNullOrEmpty(effOldName) ? entry.OldName : effOldName,
                    NewName = string.IsNullOrEmpty(effNewName) ? entry.NewName : effNewName,
                    DataType = rvtRec.FopDataType,
                    ElementId = rvtRec.ElementId ?? entry.ElementId,
                    PatchName = effectivePatchName
                });
            }

            result.InventorySummary["file_path"] = rvtPath;
            result.InventorySummary["revit_version"] = inv.RevitVersion;
            result.InventorySummary["is_workshared"] = inv.IsWorkshared;
            result.InventorySummary["total_rvt_shared_params"] = inv.Records.Count;
            result.InventorySummary["active_rvt_shared_params"] = inv.Records.Count(r => r.IsActiveInGlobalLatest);
            result.InventorySummary["fop_path"] = resolvedFopPath;
            result.InventorySummary["fop_params_count"] = fopDoc?.Parameters.Count;
            result.InventorySummary["mapping_entries_total"] = spec.Mappings.Count;
            result.InventorySummary["valid_count"] = result.ValidMappings.Count;
            result.InventorySummary["skipped_missing_count"] = result.SkippedMissing.Count;
            result.InventorySummary["skipped_incompatible_count"] = result.SkippedIncompatible.Count;

            return result;
        }

        public static string FormatGuardReportMarkdown(
            GuardResult result,
            string rvtPath,
            string? mappingPath = null,
            string? fopPath = null)
        {
            var s = result.InventorySummary;
            var lines = new List<string>
            {
                "# Shared Parameter Guard Validation Report",
                "",
                $"- **RVT File:** `{rvtPath}`",
                $"- **Revit Version:** `{s["revit_version"]}` | **Workshared:** `{s["is_workshared"]}`",
                $"- **Mapping:** `{mappingPath ?? "-"}`",
                $"- **Target Shared Parameter File:** `{fopPath ?? (s["fop_path"]?.ToString()) ?? "-"}`",
                $"- **Status:** `{(result.IsOk ? "PASS" : "FAIL")}`",
                "",
                "## Summary",
                "",
                $"- Total mapping rows: `{s["mapping_entries_total"]}`",
                $"- Valid mappings ready to patch: `{result.ValidMappings.Count}`",
                $"- Skipped (not present in RVT): `{result.SkippedMissing.Count}`",
                $"- Quarantined (incompatible types): `{result.SkippedIncompatible.Count}`",
                $"- Errors: `{result.Errors.Count}`",
                $"- Warnings: `{result.Warnings.Count}`",
                ""
            };

            if (result.Errors.Count > 0)
            {
                lines.Add("## Errors (Blocking)");
                lines.Add("");
                foreach (var err in result.Errors)
                {
                    lines.Add($"- **[{err.Code}]** `{(string.IsNullOrEmpty(err.OldName) ? err.OldGuid : err.OldName)}` (`{err.OldGuid}` -> `{err.NewGuid}`): RVT=`{err.RvtType}`, SP=`{err.FopType}` — {err.Message}");
                }
                lines.Add("");
            }

            if (result.SkippedIncompatible.Count > 0)
            {
                lines.Add("## Quarantined Parameters (Manual Revit API / Dynamo Migration Required)");
                lines.Add("");
                lines.Add("| Old Name | Old GUID | New Name | New GUID | RVT Binary Type | Target SP Type | Reason |");
                lines.Add("| :--- | :--- | :--- | :--- | :--- | :--- | :--- |");
                foreach (var item in result.SkippedIncompatible)
                {
                    lines.Add($"| `{item.OldName}` | `{item.OldGuid}` | `{item.NewName}` | `{item.NewGuid}` | `{item.RvtType}` | `{item.FopType}` | `{item.Code}` |");
                }
                lines.Add("");
            }

            return string.Join(Environment.NewLine, lines);
        }

        public static string WriteManualMigrationReport(IReadOnlyList<GuardIssue> issues, string outPath)
        {
            if (string.IsNullOrWhiteSpace(outPath)) throw new ArgumentException("Output path must not be empty.", nameof(outPath));
            string? dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            if (string.Equals(Path.GetExtension(outPath), ".json", StringComparison.OrdinalIgnoreCase))
            {
                var payload = new
                {
                    manual_migration_required_count = issues.Count,
                    items = issues
                };
                File.WriteAllText(outPath, JsonSerializer.Serialize(payload, JsonOptions), new UTF8Encoding(false));
                return outPath;
            }

            var lines = new List<string>
            {
                "# Parameters Requiring Manual Revit API / Dynamo Migration",
                "",
                $"Total incompatible parameters quarantined: **{issues.Count}**",
                ""
            };
            if (issues.Count == 0)
            {
                lines.Add("None — all matched parameters are 100% type-compatible.");
            }
            else
            {
                lines.Add("| Code | Old Name | Old GUID | New Name | New GUID | RVT Type | SP Type | Guidance |");
                lines.Add("| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |");
                foreach (var item in issues)
                {
                    lines.Add($"| `{item.Code}` | `{item.OldName}` | `{item.OldGuid}` | `{item.NewName}` | `{item.NewGuid}` | `{item.RvtType}` | `{item.FopType}` | {item.Message} |");
                }
            }
            File.WriteAllText(outPath, string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
            return outPath;
        }

        private static BinarySharedParamRecord SelectRepresentativeRecord(List<BinarySharedParamRecord> records)
        {
            for (int i = 0; i < records.Count; i++)
            {
                if (records[i].IsActiveInGlobalLatest)
                {
                    return records[i];
                }
            }
            return records[0];
        }

        internal static (string? Code, string Reason) CheckTypeCompatibility(
            BinarySharedParamRecord rvtRec,
            FopParameter fopParam,
            string effOldName,
            string oldG,
            string newG,
            string rvtTypeDesc,
            string fopTypeDesc,
            string fopSt,
            string fopDtUpper)
        {
            if (rvtRec.FopDataType.StartsWith("UNKNOWN:", StringComparison.Ordinal) ||
                string.Equals(rvtRec.StorageType, "Unknown", StringComparison.OrdinalIgnoreCase))
            {
                return ("UNKNOWN_RVT_DATA_TYPE",
                    $"Parameter '{effOldName}' ({oldG}) has unmapped binary type {rvtRec.SpecForgeId}; cannot guarantee compatibility.");
            }
            if (!string.Equals(rvtRec.StorageType, fopSt, StringComparison.Ordinal))
            {
                return ("STORAGE_TYPE_MISMATCH",
                    $"StorageType mismatch for '{effOldName}' ({oldG} -> {newG}): " +
                    $"RVT binary is {rvtTypeDesc}, target Shared Parameter '{fopParam.Name}' is {fopTypeDesc}. " +
                    "Requires Revit API / Dynamo migration with type conversion.");
            }
            string canonicalRvtDt = FopDataTypeCatalog.NormalizeFopDataType(rvtRec.FopDataType);
            string canonicalFopDt = FopDataTypeCatalog.NormalizeFopDataType(fopDtUpper);
            if (!string.Equals(canonicalRvtDt, canonicalFopDt, StringComparison.Ordinal))
            {
                return ("DATA_TYPE_MISMATCH",
                    $"DataType mismatch for '{effOldName}' ({oldG} -> {newG}): " +
                    $"RVT binary is {rvtTypeDesc}, target Shared Parameter '{fopParam.Name}' is {fopTypeDesc}.");
            }
            if (string.Equals(rvtRec.FopDataType, "FAMILYTYPE", StringComparison.Ordinal) &&
                !string.IsNullOrEmpty(rvtRec.DataCategory) &&
                !string.IsNullOrEmpty(fopParam.DataCategory) &&
                !string.Equals(rvtRec.DataCategory, fopParam.DataCategory, StringComparison.Ordinal))
            {
                return ("DATA_TYPE_MISMATCH",
                    $"FAMILYTYPE category mismatch for '{effOldName}' ({oldG} -> {newG}): " +
                    $"RVT DATACATEGORY={rvtRec.DataCategory}, Shared Parameter DATACATEGORY={fopParam.DataCategory}.");
            }
            return (null, string.Empty);
        }

        internal static (FopDocument? Doc, string? ResolvedPath) ResolveFopDocument(
            MappingSpec spec,
            string? fopPath,
            List<GuardIssue> warnings)
        {
            if (!string.IsNullOrWhiteSpace(fopPath))
            {
                return (FopParser.ParseFile(fopPath!), fopPath);
            }
            if (!string.IsNullOrWhiteSpace(spec.TargetFopPath))
            {
                string candidate = spec.TargetFopPath!;
                if (File.Exists(candidate))
                {
                    return (FopParser.ParseFile(candidate), candidate);
                }
                warnings.Add(new GuardIssue
                {
                    Severity = "WARNING",
                    Code = "TARGET_FOP_NOT_FOUND",
                    Message = $"mapping.target_fop_path does not exist locally: {candidate}"
                });
            }
            return (null, null);
        }
    }
}
