using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FuzzySharp;
using RvtParamSwapper.Core.Models;

namespace RvtParamSwapper.Core.Services
{
    public enum MappingScenario
    {
        Unassigned,
        AlreadyMatchesFop,
        UpdateDescriptionOnly,
        GuidOnly,
        RenameOnly,
        GuidAndName,
        Error
    }

    public enum AutoMatchKind
    {
        GuidMatch,
        ExactName,
        NormalizedCoreMatch,
        FuzzyMatch
    }

    public enum AutoMatchMode
    {
        All,
        ByName,
        ByGuid
    }

    public sealed class AutoMatchResult
    {
        public List<AutoMatchSuggestion> Suggestions { get; } = new List<AutoMatchSuggestion>();
        public int SkippedAlreadyMatchingCount { get; set; }
        public int SkippedTypeMismatchCount { get; set; }
    }

    public sealed class AutoMatchSuggestion
    {
        public ProjectSharedParameter ProjectParam { get; set; } = new ProjectSharedParameter();
        public FopParameter TargetFop { get; set; } = new FopParameter();
        public AutoMatchKind MatchKind { get; set; }
        public int Score { get; set; }
        public bool IsRecommendedChecked { get; set; }
        public string MatchMethodLabel { get; set; } = string.Empty;
        public string ScenarioLabel { get; set; } = string.Empty;
        public string DetailText { get; set; } = string.Empty;
    }

    public sealed class CandidateAvailability
    {
        public FopParameter Parameter { get; set; } = new FopParameter();
        public bool IsSelectable { get; set; }
        public string StatusTag { get; set; } = string.Empty;
        public string DisabledReason { get; set; } = string.Empty;
        public string DisplayText { get; set; } = string.Empty;
    }

    public sealed class MappingRowEvaluation
    {
        public MappingScenario Scenario { get; set; } = MappingScenario.Unassigned;
        public bool PatchName { get; set; }
        public bool IsExportable { get; set; }
        public bool HasError => Scenario == MappingScenario.Error;
        public bool HasWarning { get; set; }
        public string StatusLabel { get; set; } = "Unassigned";
        public string DetailMessage { get; set; } = string.Empty;
    }

    public sealed class ValidationIssue
    {
        public string Code { get; set; } = string.Empty;
        public string OldGuid { get; set; } = string.Empty;
        public string NewGuid { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
    }

    public sealed class MappingValidationReport
    {
        public bool IsValid => Errors.Count == 0;
        public List<ValidationIssue> Errors { get; } = new List<ValidationIssue>();
        public List<ValidationIssue> Warnings { get; } = new List<ValidationIssue>();
        public List<MappingEntry> ValidEntries { get; } = new List<MappingEntry>();
    }

    /// <summary>
    /// Strict validation, collision detection, type compatibility, and FuzzySharp-powered auto-matching rules.
    /// </summary>
    public static class MappingValidator
    {
        private static readonly string[] KnownPrefixes =
        {
            "ADSK_", "GP_", "BIM_", "ORG_", "UZB_", "UZ_", "REVIT_", "RVT_",
            "ARCH_", "STR_", "MEP_", "KZH_", "EOM_", "AR_", "KR_", "OV_", "VK_"
        };

        private static readonly Regex PrefixPlusGroupRegex = new Regex(
            @"^[A-Za-zА-Яа-яЁё0-9]{1,8}_\d+[_.\-\s]+",
            RegexOptions.Compiled);

        private static readonly Regex LeadingGroupDigitsRegex = new Regex(
            @"^\d+[_.\-\s]+",
            RegexOptions.Compiled);

        private static readonly Regex SeparatorCollapseRegex = new Regex(
            @"[_\-.\s]+",
            RegexOptions.Compiled);

        private static readonly Regex CamelBoundaryRegex = new Regex(
            @"(?<=[a-zа-яё0-9])(?=[A-ZА-ЯЁ])",
            RegexOptions.Compiled);

        public static bool IsTypeCompatible(
            ProjectSharedParameter projectParam,
            FopParameter fopParam,
            out string? mismatchReason)
        {
            if (projectParam == null) throw new ArgumentNullException(nameof(projectParam));
            if (fopParam == null) throw new ArgumentNullException(nameof(fopParam));

            var projDataType = FopDataTypeCatalog.NormalizeFopDataType(projectParam.FopDataType);
            var projStorage = (projectParam.StorageType ?? "Unknown").Trim();
            var fopDataType = FopDataTypeCatalog.NormalizeFopDataType(fopParam.DataType);
            var fopStorage = FopDataTypeCatalog.ResolveFopStorageType(fopDataType);

            if (projDataType.StartsWith("UNKNOWN:", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(projStorage, "Unknown", StringComparison.OrdinalIgnoreCase))
            {
                mismatchReason = $"Project parameter '{projectParam.Name}' has an unrecognized type ({projectParam.ForgeSpecId}).";
                return false;
            }

            if (string.Equals(fopStorage, "Unknown", StringComparison.OrdinalIgnoreCase))
            {
                mismatchReason = $"Unknown DATATYPE in Shared Parameter File: '{fopParam.DataType}'.";
                return false;
            }

            if (!string.Equals(projStorage, fopStorage, StringComparison.OrdinalIgnoreCase))
            {
                mismatchReason =
                    $"StorageType mismatch: project has {projDataType} ({projStorage}), target '{fopParam.Name}' has {fopDataType} ({fopStorage}).";
                return false;
            }

            if (!string.Equals(projDataType, fopDataType, StringComparison.OrdinalIgnoreCase))
            {
                mismatchReason =
                    $"DATATYPE mismatch: project has {projDataType} ({projStorage}), target '{fopParam.Name}' has {fopDataType} ({fopStorage}).";
                return false;
            }

            if (string.Equals(projDataType, "FAMILYTYPE", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(projectParam.DataCategory) &&
                !string.IsNullOrWhiteSpace(fopParam.DataCategory) &&
                !string.Equals(projectParam.DataCategory.Trim(), fopParam.DataCategory.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                mismatchReason =
                    $"FAMILYTYPE category mismatch: project={projectParam.DataCategory}, target={fopParam.DataCategory}.";
                return false;
            }

            mismatchReason = null;
            return true;
        }

        public static bool NeedsDescriptionUpdate(
            string? currentDescription,
            string? fopDescription,
            bool updateDescriptions,
            bool overwriteEmptyDescriptions)
        {
            if (!updateDescriptions)
            {
                return false;
            }
            string curDesc = (currentDescription ?? string.Empty).Trim();
            string newDesc = (fopDescription ?? string.Empty).Trim();
            if (newDesc.Length == 0 && curDesc.Length > 0 && !overwriteEmptyDescriptions)
            {
                return false;
            }
            return !string.Equals(curDesc, newDesc, StringComparison.Ordinal);
        }

        public static CandidateAvailability EvaluateCandidate(
            ProjectSharedParameter projectParam,
            FopParameter candidate,
            IReadOnlyDictionary<string, ProjectSharedParameter> projectByGuid,
            IReadOnlyDictionary<string, string>? assignedNewGuidToOldGuid = null,
            bool updateDescriptions = true,
            bool overwriteEmptyDescriptions = false)
        {
            var projGuid = GuidNormalizer.TryNormalize(projectParam.Guid, out var pNorm) ? pNorm : projectParam.Guid;
            var candGuid = GuidNormalizer.TryNormalize(candidate.Guid, out var cNorm) ? cNorm : candidate.Guid;

            // Rule 1: GUID owned by ANOTHER project parameter -> hard block
            if (!string.Equals(candGuid, projGuid, StringComparison.Ordinal) &&
                projectByGuid.TryGetValue(candGuid, out var occupant))
            {
                var reason = $"Occupied by another project param: {occupant.Name}";
                return new CandidateAvailability
                {
                    Parameter = candidate,
                    IsSelectable = false,
                    StatusTag = $"[{reason}]",
                    DisabledReason = reason,
                    DisplayText = $"{candidate.Name} [{reason}]"
                };
            }

            // Rule 2: Target already assigned to another row -> hard block (2 -> 1 forbidden)
            if (assignedNewGuidToOldGuid != null &&
                assignedNewGuidToOldGuid.TryGetValue(candGuid, out var ownerOldGuid) &&
                !string.Equals(ownerOldGuid, projGuid, StringComparison.Ordinal))
            {
                var ownerName = projectByGuid.TryGetValue(ownerOldGuid, out var ownerParam)
                    ? ownerParam.Name
                    : ownerOldGuid;
                var reason = $"Already assigned to {ownerName}";
                return new CandidateAvailability
                {
                    Parameter = candidate,
                    IsSelectable = false,
                    StatusTag = $"[{reason}]",
                    DisabledReason = reason,
                    DisplayText = $"{candidate.Name} [{reason}]"
                };
            }

            // Rule 3: Own GUID -> Scenario 2 (Rename-only), UpdateDescriptionOnly, or AlreadyMatchesFop
            if (string.Equals(candGuid, projGuid, StringComparison.Ordinal))
            {
                if (string.Equals(projectParam.Name, candidate.Name, StringComparison.Ordinal))
                {
                    if (NeedsDescriptionUpdate(projectParam.Description, candidate.Description, updateDescriptions, overwriteEmptyDescriptions))
                    {
                        const string descTag = "[Update description]";
                        return new CandidateAvailability
                        {
                            Parameter = candidate,
                            IsSelectable = true,
                            StatusTag = descTag,
                            DisplayText = $"{candidate.Name} {descTag}"
                        };
                    }

                    const string tag = "[Already matches file]";
                    return new CandidateAvailability
                    {
                        Parameter = candidate,
                        IsSelectable = true,
                        StatusTag = tag,
                        DisplayText = $"{candidate.Name} {tag}"
                    };
                }

                const string renameTag = "[Rename by GUID]";
                return new CandidateAvailability
                {
                    Parameter = candidate,
                    IsSelectable = true,
                    StatusTag = renameTag,
                    DisplayText = $"{candidate.Name} {renameTag}"
                };
            }

            return new CandidateAvailability
            {
                Parameter = candidate,
                IsSelectable = true,
                DisplayText = $"{candidate.Name} ({candGuid})"
            };
        }

        public static MappingRowEvaluation EvaluateAssignment(
            ProjectSharedParameter projectParam,
            FopParameter? targetFop,
            IReadOnlyDictionary<string, ProjectSharedParameter> projectByGuid,
            IReadOnlyDictionary<string, int>? targetUsageCounts = null,
            bool updateDescriptions = true,
            bool overwriteEmptyDescriptions = false)
        {
            if (targetFop == null)
            {
                if (projectParam.HasCrossFileConflict)
                {
                    return new MappingRowEvaluation
                    {
                        Scenario = MappingScenario.Unassigned,
                        PatchName = false,
                        IsExportable = false,
                        HasWarning = true,
                        StatusLabel = "Cross-File Conflict",
                        DetailMessage = string.IsNullOrWhiteSpace(projectParam.CrossFileConflictReason)
                            ? "Cross-File Type Conflict: this GUID has differing DataType/StorageType across loaded models. Auto-Match is blocked until resolved."
                            : projectParam.CrossFileConflictReason
                    };
                }

                return new MappingRowEvaluation
                {
                    Scenario = MappingScenario.Unassigned,
                    PatchName = false,
                    IsExportable = false,
                    StatusLabel = "Unassigned",
                    DetailMessage = "Select a target parameter from the Shared Parameter File or use Auto-Match."
                };
            }

            if (!IsTypeCompatible(projectParam, targetFop, out var mismatchReason))
            {
                return new MappingRowEvaluation
                {
                    Scenario = MappingScenario.Error,
                    PatchName = false,
                    IsExportable = false,
                    StatusLabel = "Type Error",
                    DetailMessage = mismatchReason ?? "Incompatible data type."
                };
            }

            string conflictPrefix = projectParam.HasCrossFileConflict && !string.IsNullOrWhiteSpace(projectParam.CrossFileConflictReason)
                ? $"⚠ {projectParam.CrossFileConflictReason}\n\n"
                : string.Empty;
            bool hasWarning = projectParam.HasCrossFileConflict;

            var oldGuid = GuidNormalizer.TryNormalize(projectParam.Guid, out var og) ? og : projectParam.Guid;
            var newGuid = GuidNormalizer.TryNormalize(targetFop.Guid, out var ng) ? ng : targetFop.Guid;

            if (targetUsageCounts != null &&
                targetUsageCounts.TryGetValue(newGuid, out var count) &&
                count > 1)
            {
                return new MappingRowEvaluation
                {
                    Scenario = MappingScenario.Error,
                    PatchName = false,
                    IsExportable = false,
                    StatusLabel = "Duplicate Target",
                    DetailMessage = $"Target parameter '{targetFop.Name}' ({newGuid}) is mapped to more than 1 project parameter (2 -> 1 is not allowed)."
                };
            }

            bool sameGuid = string.Equals(oldGuid, newGuid, StringComparison.Ordinal);
            if (!sameGuid && projectByGuid.TryGetValue(newGuid, out var occupant))
            {
                return new MappingRowEvaluation
                {
                    Scenario = MappingScenario.Error,
                    PatchName = false,
                    IsExportable = false,
                    StatusLabel = "GUID Collision",
                    DetailMessage = $"GUID {newGuid} is already used by project parameter '{occupant.Name}' ({occupant.Guid})."
                };
            }

            bool sameName = string.Equals(projectParam.Name, targetFop.Name, StringComparison.Ordinal);

            if (sameGuid && sameName)
            {
                if (NeedsDescriptionUpdate(projectParam.Description, targetFop.Description, updateDescriptions, overwriteEmptyDescriptions))
                {
                    string curDisp = string.IsNullOrWhiteSpace(projectParam.Description)
                        ? "<empty>"
                        : $"'{projectParam.Description.Trim()}'";
                    string newDisp = string.IsNullOrWhiteSpace(targetFop.Description)
                        ? "<empty>"
                        : $"'{targetFop.Description.Trim()}'";

                    return new MappingRowEvaluation
                    {
                        Scenario = MappingScenario.UpdateDescriptionOnly,
                        PatchName = false,
                        IsExportable = true,
                        HasWarning = hasWarning,
                        StatusLabel = "Update Description",
                        DetailMessage = conflictPrefix + $"Description update only (GUID & Name preserved): {curDisp} -> {newDisp}."
                    };
                }

                return new MappingRowEvaluation
                {
                    Scenario = MappingScenario.AlreadyMatchesFop,
                    PatchName = false,
                    IsExportable = false,
                    HasWarning = hasWarning,
                    StatusLabel = "Already Matches",
                    DetailMessage = conflictPrefix + "GUID, Name, and Description already match the Shared Parameter File — excluded from export."
                };
            }

            if (sameGuid)
            {
                return new MappingRowEvaluation
                {
                    Scenario = MappingScenario.RenameOnly,
                    PatchName = true,
                    IsExportable = true,
                    HasWarning = hasWarning,
                    StatusLabel = "Rename Only",
                    DetailMessage = conflictPrefix + $"Scenario 2 (Rename-only): GUID preserved, name changes '{projectParam.Name}' -> '{targetFop.Name}'."
                };
            }

            if (sameName)
            {
                return new MappingRowEvaluation
                {
                    Scenario = MappingScenario.GuidOnly,
                    PatchName = false,
                    IsExportable = true,
                    HasWarning = hasWarning,
                    StatusLabel = "GUID Swap",
                    DetailMessage = conflictPrefix + $"Scenario 1: GUID swap ({oldGuid} -> {newGuid}), name unchanged."
                };
            }

            return new MappingRowEvaluation
            {
                Scenario = MappingScenario.GuidAndName,
                PatchName = true,
                IsExportable = true,
                HasWarning = hasWarning,
                StatusLabel = "GUID + Name",
                DetailMessage = conflictPrefix + $"Scenario 3: GUID swap and rename '{projectParam.Name}' -> '{targetFop.Name}'."
            };
        }

        /// <summary>
        /// Generate ranked 1-to-1 candidate matches using GUID, exact name, prefix+group core normalization,
        /// and FuzzySharp similarity scoring for review in the Auto-Match preview window.
        /// </summary>
        public static List<AutoMatchSuggestion> SuggestMatches(
            IReadOnlyList<ProjectSharedParameter> projectParams,
            FopDocument fopDoc,
            IReadOnlyCollection<string>? alreadyAssignedProjectGuids = null,
            IReadOnlyCollection<string>? alreadyClaimedFopGuids = null,
            int minFuzzyScore = 55,
            bool updateDescriptions = true,
            bool overwriteEmptyDescriptions = false,
            AutoMatchMode mode = AutoMatchMode.All)
        {
            return SuggestMatchesDetailed(
                projectParams,
                fopDoc,
                alreadyAssignedProjectGuids,
                alreadyClaimedFopGuids,
                minFuzzyScore,
                updateDescriptions,
                overwriteEmptyDescriptions,
                mode).Suggestions;
        }

        /// <summary>
        /// Generate ranked 1-to-1 candidate matches along with counters of already-matching
        /// and type-mismatched parameters skipped for the requested <see cref="AutoMatchMode"/>.
        /// </summary>
        public static AutoMatchResult SuggestMatchesDetailed(
            IReadOnlyList<ProjectSharedParameter> projectParams,
            FopDocument fopDoc,
            IReadOnlyCollection<string>? alreadyAssignedProjectGuids = null,
            IReadOnlyCollection<string>? alreadyClaimedFopGuids = null,
            int minFuzzyScore = 55,
            bool updateDescriptions = true,
            bool overwriteEmptyDescriptions = false,
            AutoMatchMode mode = AutoMatchMode.All)
        {
            if (projectParams == null) throw new ArgumentNullException(nameof(projectParams));
            if (fopDoc == null) throw new ArgumentNullException(nameof(fopDoc));

            var skipProjectGuids = new HashSet<string>(StringComparer.Ordinal);
            if (alreadyAssignedProjectGuids != null)
            {
                foreach (var raw in alreadyAssignedProjectGuids)
                {
                    skipProjectGuids.Add(GuidNormalizer.TryNormalize(raw, out var norm) ? norm : raw);
                }
            }

            var claimedFopGuids = new HashSet<string>(StringComparer.Ordinal);
            if (alreadyClaimedFopGuids != null)
            {
                foreach (var raw in alreadyClaimedFopGuids)
                {
                    claimedFopGuids.Add(GuidNormalizer.TryNormalize(raw, out var norm) ? norm : raw);
                }
            }

            var projectByGuid = new Dictionary<string, ProjectSharedParameter>(StringComparer.Ordinal);
            foreach (var p in projectParams)
            {
                if (GuidNormalizer.TryNormalize(p.Guid, out var g) && !projectByGuid.ContainsKey(g))
                {
                    projectByGuid[g] = p;
                }
            }

            bool CanUseCandidate(ProjectSharedParameter proj, string projGuid, FopParameter fop, string fopGuid)
            {
                if (proj.HasCrossFileConflict)
                {
                    return false;
                }
                if (claimedFopGuids.Contains(fopGuid))
                {
                    return false;
                }
                if (!IsTypeCompatible(proj, fop, out _))
                {
                    return false;
                }
                if (!string.Equals(fopGuid, projGuid, StringComparison.Ordinal) &&
                    projectByGuid.ContainsKey(fopGuid))
                {
                    return false;
                }
                return true;
            }

            var result = new AutoMatchResult();
            var matchedProjectGuids = new HashSet<string>(StringComparer.Ordinal);

            // Pass 1: GUID matches (100% deterministic: RenameOnly or UpdateDescriptionOnly; skip AlreadyMatchesFop)
            if (mode == AutoMatchMode.All || mode == AutoMatchMode.ByGuid)
            {
                foreach (var proj in projectParams)
                {
                    if (proj.HasCrossFileConflict ||
                        !GuidNormalizer.TryNormalize(proj.Guid, out var projGuid) ||
                        skipProjectGuids.Contains(projGuid))
                    {
                        continue;
                    }

                    if (!fopDoc.ByGuid.TryGetValue(projGuid, out var fop))
                    {
                        continue;
                    }

                    string fopGuid = GuidNormalizer.TryNormalize(fop.Guid, out var fg) ? fg : fop.Guid;
                    if (claimedFopGuids.Contains(fopGuid))
                    {
                        continue;
                    }

                    if (!IsTypeCompatible(proj, fop, out _))
                    {
                        result.SkippedTypeMismatchCount++;
                        continue;
                    }

                    var eval = EvaluateAssignment(proj, fop, projectByGuid, null, updateDescriptions, overwriteEmptyDescriptions);
                    matchedProjectGuids.Add(projGuid);
                    claimedFopGuids.Add(fopGuid);

                    if (eval.Scenario == MappingScenario.AlreadyMatchesFop)
                    {
                        result.SkippedAlreadyMatchingCount++;
                        continue;
                    }

                    result.Suggestions.Add(new AutoMatchSuggestion
                    {
                        ProjectParam = proj,
                        TargetFop = fop,
                        MatchKind = AutoMatchKind.GuidMatch,
                        Score = 100,
                        IsRecommendedChecked = true,
                        MatchMethodLabel = "GUID Match",
                        ScenarioLabel = eval.StatusLabel,
                        DetailText = eval.DetailMessage
                    });
                }
            }

            // Pass 2+: Evaluate all remaining compatible pairs (Exact, Normalized Core, FuzzySharp)
            if (mode == AutoMatchMode.All || mode == AutoMatchMode.ByName)
            {
                var scoredPairs = new List<(ProjectSharedParameter Proj, string ProjGuid, FopParameter Fop, string FopGuid, AutoMatchKind Kind, int Score, string MethodLabel)>();

                foreach (var proj in projectParams)
                {
                    if (proj.HasCrossFileConflict ||
                        !GuidNormalizer.TryNormalize(proj.Guid, out var projGuid) ||
                        skipProjectGuids.Contains(projGuid) ||
                        matchedProjectGuids.Contains(projGuid))
                    {
                        continue;
                    }

                    foreach (var fop in fopDoc.Parameters)
                    {
                        string fopGuid = GuidNormalizer.TryNormalize(fop.Guid, out var fg) ? fg : fop.Guid;
                        if (!CanUseCandidate(proj, projGuid, fop, fopGuid))
                        {
                            continue;
                        }

                        var (kind, score, label) = ScoreNameMatch(proj.Name, fop.Name);
                        if (score >= minFuzzyScore)
                        {
                            scoredPairs.Add((proj, projGuid, fop, fopGuid, kind, score, label));
                        }
                    }
                }

                // Greedy 1-to-1 assignment by highest score, then deterministic name tie-breaking
                foreach (var pair in scoredPairs
                    .OrderByDescending(p => p.Score)
                    .ThenBy(p => p.Kind)
                    .ThenBy(p => p.Proj.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(p => p.Fop.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (matchedProjectGuids.Contains(pair.ProjGuid) || claimedFopGuids.Contains(pair.FopGuid))
                    {
                        continue;
                    }

                    matchedProjectGuids.Add(pair.ProjGuid);
                    claimedFopGuids.Add(pair.FopGuid);

                    var eval = EvaluateAssignment(pair.Proj, pair.Fop, projectByGuid, null, updateDescriptions, overwriteEmptyDescriptions);
                    if (eval.Scenario == MappingScenario.AlreadyMatchesFop)
                    {
                        result.SkippedAlreadyMatchingCount++;
                        continue;
                    }

                    result.Suggestions.Add(new AutoMatchSuggestion
                    {
                        ProjectParam = pair.Proj,
                        TargetFop = pair.Fop,
                        MatchKind = pair.Kind,
                        Score = pair.Score,
                        IsRecommendedChecked = pair.Score >= 85,
                        MatchMethodLabel = pair.MethodLabel,
                        ScenarioLabel = eval.StatusLabel,
                        DetailText = $"Core: '{ExtractCoreName(pair.Proj.Name)}' ↔ '{ExtractCoreName(pair.Fop.Name)}'. {eval.DetailMessage}"
                    });
                }
            }

            var sorted = result.Suggestions
                .OrderByDescending(s => s.Score)
                .ThenBy(s => s.ProjectParam.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            result.Suggestions.Clear();
            result.Suggestions.AddRange(sorted);
            return result;
        }

        /// <summary>
        /// High-confidence automatic mapping helper (score >= 85) preserving direct dictionary API.
        /// </summary>
        public static Dictionary<string, FopParameter> AutoSuggest(
            IReadOnlyList<ProjectSharedParameter> projectParams,
            FopDocument fopDoc)
        {
            var matches = SuggestMatches(projectParams, fopDoc, minFuzzyScore: 85);
            var result = new Dictionary<string, FopParameter>(StringComparer.Ordinal);
            foreach (var m in matches)
            {
                if (m.IsRecommendedChecked && GuidNormalizer.TryNormalize(m.ProjectParam.Guid, out var g))
                {
                    result[g] = m.TargetFop;
                }
            }
            return result;
        }

        public static (AutoMatchKind Kind, int Score, string MethodLabel) ScoreNameMatch(string sourceName, string targetName)
        {
            var src = (sourceName ?? string.Empty).Trim();
            var dst = (targetName ?? string.Empty).Trim();

            if (string.Equals(src, dst, StringComparison.Ordinal))
            {
                return (AutoMatchKind.ExactName, 100, "Exact Name");
            }
            if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
            {
                return (AutoMatchKind.ExactName, 99, "Exact Name (case-insensitive)");
            }

            var coreSrc = ExtractCoreName(src);
            var coreDst = ExtractCoreName(dst);

            if (!string.IsNullOrEmpty(coreSrc) &&
                string.Equals(coreSrc, coreDst, StringComparison.OrdinalIgnoreCase))
            {
                return (AutoMatchKind.NormalizedCoreMatch, 95, "Core Match (Prefix/Group)");
            }

            var tokenSrc = TokenizeForFuzzy(coreSrc);
            var tokenDst = TokenizeForFuzzy(coreDst);
            if (string.IsNullOrEmpty(tokenSrc) || string.IsNullOrEmpty(tokenDst))
            {
                return (AutoMatchKind.FuzzyMatch, 0, "Fuzzy Match");
            }

            int tokenSort = Fuzz.TokenSortRatio(tokenSrc, tokenDst);
            int weighted = Fuzz.WeightedRatio(tokenSrc, tokenDst);
            int partial = Fuzz.PartialRatio(tokenSrc, tokenDst);

            // Blend scores conservatively so short substrings do not dominate unrelated names
            int score = Math.Max(tokenSort, (weighted * 3 + partial) / 4);

            // Penalize explicit instance/type suffix mismatch (e.g. _Экз vs _Тип)
            var srcBindingHint = DetectInstanceTypeSuffix(src);
            var dstBindingHint = DetectInstanceTypeSuffix(dst);
            if (srcBindingHint != null && dstBindingHint != null && srcBindingHint != dstBindingHint)
            {
                score = Math.Max(0, score - 25);
            }

            score = Math.Min(score, 93);
            return (AutoMatchKind.FuzzyMatch, score, $"Fuzzy Match ({score}%)");
        }

        /// <summary>
        /// Strip standard prefix + optional numeric group code (e.g. ORG_01_Floor -> Floor, STD_08_Floor -> Floor).
        /// </summary>
        public static string ExtractCoreName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }

            var current = name.Trim();

            // 1. Strip "<ANY_PREFIX>_<DIGITS>_" if present (handles organization prefixes like STD_08_...)
            if (PrefixPlusGroupRegex.IsMatch(current))
            {
                current = PrefixPlusGroupRegex.Replace(current, string.Empty, 1);
            }
            else
            {
                // 2. Otherwise strip known standard prefix (ADSK_, BIM_, ORG_, etc.)
                current = StripKnownPrefix(current);
                // 3. And strip leading numeric group code if one followed the known prefix (e.g. BIM_01_Floor)
                current = LeadingGroupDigitsRegex.Replace(current, string.Empty, 1);
            }

            return current.Trim();
        }

        public static string StripKnownPrefix(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }
            var trimmed = name.Trim();
            foreach (var prefix in KnownPrefixes)
            {
                if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return trimmed.Substring(prefix.Length);
                }
            }
            return trimmed;
        }

        private static string TokenizeForFuzzy(string core)
        {
            if (string.IsNullOrWhiteSpace(core))
            {
                return string.Empty;
            }
            var splitCamel = CamelBoundaryRegex.Replace(core.Trim(), " ");
            var normalized = SeparatorCollapseRegex.Replace(splitCamel, " ").Trim().ToLowerInvariant();
            return normalized;
        }

        private static string? DetectInstanceTypeSuffix(string name)
        {
            var low = name.Trim().ToLowerInvariant();
            if (low.EndsWith("_экз", StringComparison.Ordinal) ||
                low.EndsWith("_inst", StringComparison.Ordinal) ||
                low.EndsWith("_instance", StringComparison.Ordinal))
            {
                return "INSTANCE";
            }
            if (low.EndsWith("_тип", StringComparison.Ordinal) ||
                low.EndsWith("_type", StringComparison.Ordinal))
            {
                return "TYPE";
            }
            return null;
        }

        public static MappingValidationReport ValidateMappingSpec(
            MappingSpec spec,
            IReadOnlyList<ProjectSharedParameter> projectParams,
            FopDocument? fopDoc,
            bool overwriteEmptyDescriptions = false)
        {
            var report = new MappingValidationReport();
            if (spec == null)
            {
                report.Errors.Add(new ValidationIssue
                {
                    Code = "NULL_SPEC",
                    Message = "MappingSpec is null."
                });
                return report;
            }

            MappingSpec normalized;
            try
            {
                normalized = spec.ValidateAndNormalize();
            }
            catch (MappingContractException ex)
            {
                report.Errors.Add(new ValidationIssue
                {
                    Code = "CONTRACT_ERROR",
                    Message = ex.Message
                });
                return report;
            }

            var projectByGuid = new Dictionary<string, ProjectSharedParameter>(StringComparer.Ordinal);
            foreach (var p in projectParams)
            {
                if (GuidNormalizer.TryNormalize(p.Guid, out var g) && !projectByGuid.ContainsKey(g))
                {
                    projectByGuid[g] = p;
                }
            }

            var participatingOldGuids = new HashSet<string>(
                normalized.Mappings.Select(m => m.OldGuid),
                StringComparer.Ordinal);

            foreach (var entry in normalized.Mappings)
            {
                projectByGuid.TryGetValue(entry.OldGuid, out var projParam);
                FopParameter? fopParam = null;
                if (fopDoc != null)
                {
                    fopDoc.ByGuid.TryGetValue(entry.NewGuid, out fopParam);
                }

                if (fopDoc != null && fopParam == null)
                {
                    report.Errors.Add(new ValidationIssue
                    {
                        Code = "NEW_GUID_NOT_IN_FOP",
                        OldGuid = entry.OldGuid,
                        NewGuid = entry.NewGuid,
                        Message = $"Target new_guid {entry.NewGuid} was not found in Shared Parameter File '{fopDoc.SourcePath}'."
                    });
                    continue;
                }

                if (projParam == null)
                {
                    report.Errors.Add(new ValidationIssue
                    {
                        Code = "OLD_GUID_NOT_IN_RVT",
                        OldGuid = entry.OldGuid,
                        NewGuid = entry.NewGuid,
                        Message = $"Project parameter old_guid {entry.OldGuid} does not exist in the active Revit document."
                    });
                    continue;
                }

                bool isRenameOnly = string.Equals(entry.OldGuid, entry.NewGuid, StringComparison.Ordinal);
                if (!isRenameOnly &&
                    !participatingOldGuids.Contains(entry.NewGuid) &&
                    projectByGuid.TryGetValue(entry.NewGuid, out var occupant))
                {
                    report.Errors.Add(new ValidationIssue
                    {
                        Code = "GUID_COLLISION_ACTIVE",
                        OldGuid = entry.OldGuid,
                        NewGuid = entry.NewGuid,
                        Message = $"GUID collision: target new_guid {entry.NewGuid} is already occupied by project parameter '{occupant.Name}'."
                    });
                    continue;
                }

                if (fopParam != null && !IsTypeCompatible(projParam, fopParam, out var typeReason))
                {
                    report.Errors.Add(new ValidationIssue
                    {
                        Code = "DATA_TYPE_MISMATCH",
                        OldGuid = entry.OldGuid,
                        NewGuid = entry.NewGuid,
                        Message = typeReason ?? "Incompatible parameter data type."
                    });
                    continue;
                }

                var effNewName = fopParam?.Name ?? entry.NewName ?? string.Empty;
                bool sameName = string.Equals(projParam.Name, effNewName, StringComparison.Ordinal);
                if (isRenameOnly && sameName)
                {
                    bool allowDescOnly = normalized.Options.UpdateDescriptions &&
                                         fopParam != null &&
                                         NeedsDescriptionUpdate(
                                             projParam.Description,
                                             fopParam.Description,
                                             updateDescriptions: true,
                                             overwriteEmptyDescriptions: overwriteEmptyDescriptions);
                    if (!allowDescOnly)
                    {
                        report.Errors.Add(new ValidationIssue
                        {
                            Code = "NO_OP_ALREADY_MATCHES",
                            OldGuid = entry.OldGuid,
                            NewGuid = entry.NewGuid,
                            Message = $"Parameter '{projParam.Name}' ({entry.OldGuid}) already matches the Shared Parameter File."
                        });
                        continue;
                    }
                }

                bool nameDiffers = !string.IsNullOrEmpty(effNewName) && !sameName;
                report.ValidEntries.Add(new MappingEntry
                {
                    OldGuid = entry.OldGuid,
                    NewGuid = entry.NewGuid,
                    OldName = projParam.Name,
                    NewName = string.IsNullOrEmpty(effNewName) ? entry.NewName : effNewName,
                    DataType = projParam.FopDataType,
                    ElementId = projParam.ElementId,
                    PatchName = nameDiffers
                });
            }

            return report;
        }
    }
}
