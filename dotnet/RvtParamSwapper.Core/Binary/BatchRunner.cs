using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using RvtParamSwapper.Core.Models;

namespace RvtParamSwapper.Core.Binary
{
    public enum BatchFileStatus
    {
        Patched,
        DryRunPassed,
        SkippedWorkshared,
        SkippedCollision,
        SkippedIncompatible,
        NoMatches,
        NoChanges,
        Cancelled,
        Error
    }

    public sealed class BatchFileInput
    {
        /// <summary>Actual file on disk to read (original on Pass 1, or previous pass output on Pass 2+).</summary>
        public string SourcePath { get; set; } = string.Empty;

        /// <summary>Exact destination path to write inside the current pass output directory.</summary>
        public string OutputPath { get; set; } = string.Empty;

        /// <summary>Original user-selected file path (for mapping back to session files).</summary>
        public string? OriginalSourcePath { get; set; }
    }

    public sealed class BatchItemResult
    {
        [JsonPropertyName("source_file")]
        public string SourceFile { get; set; } = string.Empty;

        [JsonPropertyName("output_file")]
        public string OutputFile { get; set; } = string.Empty;

        [JsonIgnore]
        public string? OriginalSourceFile { get; set; }

        [JsonIgnore]
        public HashSet<string> AppliedNewGuids { get; } = new HashSet<string>(StringComparer.Ordinal);

        [JsonPropertyName("status")]
        public string Status { get; set; } = string.Empty;

        [JsonIgnore]
        public BatchFileStatus StatusKind { get; set; }

        [JsonPropertyName("matched_count")]
        public int MatchedCount { get; set; }

        [JsonPropertyName("total_replacements")]
        public int TotalReplacements { get; set; }

        [JsonPropertyName("renamed_count")]
        public int RenamedCount { get; set; }

        [JsonPropertyName("secondary_caches_updated")]
        public int SecondaryCachesUpdated { get; set; }

        [JsonPropertyName("descriptions_updated")]
        public int DescriptionsUpdated { get; set; }

        [JsonPropertyName("quarantined_count")]
        public int QuarantinedCount { get; set; }

        [JsonPropertyName("skipped_missing_count")]
        public int SkippedMissingCount { get; set; }

        [JsonPropertyName("duration_ms")]
        public long DurationMs { get; set; }

        [JsonPropertyName("error_message")]
        public string? ErrorMessage { get; set; }

        [JsonPropertyName("warnings")]
        public List<string> Warnings { get; set; } = new List<string>();

        [JsonPropertyName("manual_migration_report")]
        public string? ManualMigrationReport { get; set; }

        [JsonPropertyName("revit_version")]
        public string? RevitVersion { get; set; }

        [JsonPropertyName("profile_source")]
        public string ProfileSource { get; set; } = RevitProfileSource.BuiltIn.ToString();
    }

    public sealed class BatchProgress
    {
        public int CurrentFileIndex { get; set; }
        public int TotalFiles { get; set; }
        public double FilePercent { get; set; }
        public string CurrentFilePath { get; set; } = string.Empty;
        public string Stage { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public double OverallPercent => TotalFiles > 0
            ? Math.Min(100.0, (((CurrentFileIndex - 1) + Math.Max(0.0, Math.Min(100.0, FilePercent)) / 100.0) * 100.0) / TotalFiles)
            : 0.0;
    }

    public sealed class BatchReport
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        [JsonPropertyName("started_at_utc")]
        public string StartedAtUtc { get; set; } = string.Empty;

        [JsonPropertyName("finished_at_utc")]
        public string FinishedAtUtc { get; set; } = string.Empty;

        [JsonPropertyName("output_directory")]
        public string OutputDirectory { get; set; } = string.Empty;

        [JsonPropertyName("dry_run")]
        public bool DryRun { get; set; }

        [JsonPropertyName("total_files")]
        public int TotalFiles => Items.Count;

        [JsonPropertyName("patched_count")]
        public int PatchedCount => Items.Count(i => i.StatusKind == BatchFileStatus.Patched || i.StatusKind == BatchFileStatus.DryRunPassed);

        [JsonPropertyName("skipped_workshared_count")]
        public int SkippedWorksharedCount => Items.Count(i => i.StatusKind == BatchFileStatus.SkippedWorkshared);

        [JsonPropertyName("skipped_collision_count")]
        public int SkippedCollisionCount => Items.Count(i => i.StatusKind == BatchFileStatus.SkippedCollision);

        [JsonPropertyName("skipped_incompatible_count")]
        public int SkippedIncompatibleCount => Items.Count(i => i.StatusKind == BatchFileStatus.SkippedIncompatible);

        [JsonPropertyName("no_matches_count")]
        public int NoMatchesCount => Items.Count(i => i.StatusKind == BatchFileStatus.NoMatches);

        [JsonPropertyName("cancelled_count")]
        public int CancelledCount => Items.Count(i => i.StatusKind == BatchFileStatus.Cancelled);

        [JsonPropertyName("error_count")]
        public int ErrorCount => Items.Count(i => i.StatusKind == BatchFileStatus.Error);

        [JsonPropertyName("duration_ms")]
        public long DurationMs { get; set; }

        [JsonPropertyName("items")]
        public List<BatchItemResult> Items { get; set; } = new List<BatchItemResult>();

        public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

        public string ToMarkdown()
        {
            var lines = new List<string>
            {
                "# Batch Shared Parameter Swap Report",
                "",
                $"- **Started (UTC):** `{StartedAtUtc}`",
                $"- **Finished (UTC):** `{FinishedAtUtc}`",
                $"- **Mode:** `{(DryRun ? "DRY-RUN" : "PATCH")}`",
                $"- **Output Folder:** `{OutputDirectory}`",
                $"- **Duration:** `{DurationMs} ms`",
                "",
                "## Summary",
                "",
                $"- Total files: `{TotalFiles}`",
                $"- Patched / Dry-Run OK: `{PatchedCount}`",
                $"- Skipped (Workshared): `{SkippedWorksharedCount}`",
                $"- Skipped (Collision): `{SkippedCollisionCount}`",
                $"- Skipped (Incompatible): `{SkippedIncompatibleCount}`",
                $"- No matches: `{NoMatchesCount}`",
                $"- Cancelled: `{CancelledCount}`",
                $"- Errors: `{ErrorCount}`",
                "",
                "## Per-File Results",
                "",
                "| File | Status | Replacements | Renamed | Secondary Caches | Descriptions | Quarantined | Duration (ms) | Notes |",
                "| :--- | :--- | :---: | :---: | :---: | :---: | :---: | :---: | :--- |"
            };

            foreach (var item in Items)
            {
                string note = item.ErrorMessage ?? (item.Warnings.Count > 0 ? item.Warnings[0] : "-");
                note = note.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
                lines.Add(
                    $"| `{Path.GetFileName(item.SourceFile)}` | `{item.Status}` | {item.TotalReplacements} | {item.RenamedCount} | {item.SecondaryCachesUpdated} | {item.DescriptionsUpdated} | {item.QuarantinedCount} | {item.DurationMs} | {note} |");
            }

            return string.Join(Environment.NewLine, lines);
        }

        public (string JsonPath, string MarkdownPath) SaveReports(string outputDirectory)
        {
            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                throw new ArgumentException("Output directory must not be empty.", nameof(outputDirectory));
            }
            Directory.CreateDirectory(outputDirectory);
            string jsonPath = Path.Combine(outputDirectory, "batch_report.json");
            string mdPath = Path.Combine(outputDirectory, "batch_report.md");
            var utf8NoBom = new UTF8Encoding(false);
            File.WriteAllText(jsonPath, ToJson(), utf8NoBom);
            File.WriteAllText(mdPath, ToMarkdown(), utf8NoBom);
            return (jsonPath, mdPath);
        }
    }

    /// <summary>
    /// Batch engine processing multiple .rvt / .rte / .rfa files or folders with per-file error isolation,
    /// progress callbacks, cancellation support, and JSON/Markdown summary reports.
    /// </summary>
    public static class BatchRunner
    {
        private static readonly HashSet<string> SupportedExtensions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".rvt", ".rte", ".rfa" };

        private static readonly Regex PassDirRegex =
            new Regex(@"^Pass_(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public static (int PassNumber, string PassDirectory) AllocateNextPassDirectory(string baseOutputDirectory)
        {
            if (string.IsNullOrWhiteSpace(baseOutputDirectory))
            {
                throw new ArgumentException("Base output directory must not be empty.", nameof(baseOutputDirectory));
            }

            string fullBase = Path.GetFullPath(baseOutputDirectory);
            int maxFound = 0;

            if (Directory.Exists(fullBase))
            {
                foreach (string dir in Directory.EnumerateDirectories(fullBase))
                {
                    string name = Path.GetFileName(dir);
                    Match m = PassDirRegex.Match(name);
                    if (m.Success && int.TryParse(m.Groups[1].Value, out int n) && n > maxFound)
                    {
                        maxFound = n;
                    }
                }
            }

            int nextNumber = maxFound + 1;
            string passDir = Path.Combine(fullBase, $"Pass_{nextNumber:D2}");
            return (nextNumber, passDir);
        }

        public static List<string> DiscoverFiles(string inputPath, bool recursive = false)
        {
            if (string.IsNullOrWhiteSpace(inputPath)) throw new ArgumentException("Input path must not be empty.", nameof(inputPath));

            if (File.Exists(inputPath))
            {
                return new List<string> { Path.GetFullPath(inputPath) };
            }
            if (!Directory.Exists(inputPath))
            {
                throw new DirectoryNotFoundException($"Input file or directory not found: {inputPath}");
            }

            SearchOption option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            return Directory.EnumerateFiles(inputPath, "*.*", option)
                .Where(f => SupportedExtensions.Contains(Path.GetExtension(f)))
                .Where(f => !IsRevitBackupFile(f))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static BatchReport Run(
            IReadOnlyList<string> inputFiles,
            string outputDirectory,
            MappingSpec mapping,
            PatchOptions? baseOptions = null,
            IProgress<BatchProgress>? progress = null,
            CancellationToken cancellationToken = default,
            string? commonRootDirectory = null)
        {
            if (inputFiles == null) throw new ArgumentNullException(nameof(inputFiles));
            if (string.IsNullOrWhiteSpace(outputDirectory)) throw new ArgumentException("Output directory must not be empty.", nameof(outputDirectory));
            if (mapping == null) throw new ArgumentNullException(nameof(mapping));

            string fullOutDir = Path.GetFullPath(outputDirectory);
            var batchInputs = new List<BatchFileInput>(inputFiles.Count);
            for (int i = 0; i < inputFiles.Count; i++)
            {
                string srcFile = Path.GetFullPath(inputFiles[i]);
                string dstFile = ResolveOutputPath(srcFile, fullOutDir, commonRootDirectory);
                batchInputs.Add(new BatchFileInput
                {
                    SourcePath = srcFile,
                    OutputPath = dstFile,
                    OriginalSourcePath = srcFile
                });
            }

            return Run(batchInputs, fullOutDir, mapping, baseOptions, progress, cancellationToken);
        }

        public static BatchReport Run(
            IReadOnlyList<BatchFileInput> inputs,
            string outputDirectory,
            MappingSpec mapping,
            PatchOptions? baseOptions = null,
            IProgress<BatchProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (inputs == null) throw new ArgumentNullException(nameof(inputs));
            if (string.IsNullOrWhiteSpace(outputDirectory)) throw new ArgumentException("Output directory must not be empty.", nameof(outputDirectory));
            if (mapping == null) throw new ArgumentNullException(nameof(mapping));

            baseOptions ??= new PatchOptions();
            string fullOutDir = Path.GetFullPath(outputDirectory);
            if (!baseOptions.DryRun)
            {
                Directory.CreateDirectory(fullOutDir);
            }

            var totalSw = Stopwatch.StartNew();
            var report = new BatchReport
            {
                StartedAtUtc = DateTime.UtcNow.ToString("O"),
                OutputDirectory = fullOutDir,
                DryRun = baseOptions.DryRun
            };

            for (int i = 0; i < inputs.Count; i++)
            {
                BatchFileInput input = inputs[i];
                string srcFile = Path.GetFullPath(input.SourcePath);
                string dstFile = Path.GetFullPath(input.OutputPath);
                string origFile = string.IsNullOrWhiteSpace(input.OriginalSourcePath)
                    ? srcFile
                    : Path.GetFullPath(input.OriginalSourcePath!);

                if (cancellationToken.IsCancellationRequested)
                {
                    report.Items.Add(new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        OriginalSourceFile = origFile,
                        StatusKind = BatchFileStatus.Cancelled,
                        Status = "CANCELLED",
                        ErrorMessage = "Cancelled by user before processing started."
                    });
                    continue;
                }

                progress?.Report(new BatchProgress
                {
                    CurrentFileIndex = i + 1,
                    TotalFiles = inputs.Count,
                    FilePercent = 0.0,
                    CurrentFilePath = srcFile,
                    Stage = "Starting",
                    Message = $"[{i + 1}/{inputs.Count}] Processing {Path.GetFileName(srcFile)}..."
                });

                var fileSw = Stopwatch.StartNew();
                string? migOut = null;
                if (!baseOptions.DryRun && baseOptions.SkipIncompatible)
                {
                    string stem = Path.GetFileNameWithoutExtension(dstFile);
                    string dstDir = Path.GetDirectoryName(dstFile) ?? fullOutDir;
                    migOut = Path.Combine(dstDir, $"{stem}_manual_migration_required.md");
                }

                var fileOpts = new PatchOptions
                {
                    DryRun = baseOptions.DryRun,
                    AllowWorkshared = baseOptions.AllowWorkshared,
                    PatchSameLengthNames = baseOptions.PatchSameLengthNames,
                    PatchVariableLengthNames = baseOptions.PatchVariableLengthNames,
                    UpdateScheduleHeaders = baseOptions.UpdateScheduleHeaders,
                    UpdateTagLabelPreviews = baseOptions.UpdateTagLabelPreviews,
                    UpdateDescriptions = baseOptions.UpdateDescriptions,
                    OverwriteEmptyDescriptions = baseOptions.OverwriteEmptyDescriptions,
                    FopPath = baseOptions.FopPath,
                    SkipMissing = baseOptions.SkipMissing,
                    SkipIncompatible = baseOptions.SkipIncompatible,
                    AllowHistoricalCollision = baseOptions.AllowHistoricalCollision,
                    ManualMigrationOut = migOut,
                    TargetStreams = baseOptions.TargetStreams
                };

                var fileProgress = progress != null
                    ? new DirectProgress<PatchProgress>(p => progress.Report(new BatchProgress
                    {
                        CurrentFileIndex = i + 1,
                        TotalFiles = inputs.Count,
                        FilePercent = p.FilePercent > 0.0 ? p.FilePercent : p.PercentComplete,
                        CurrentFilePath = srcFile,
                        Stage = p.Stage,
                        Message = p.Message
                    }))
                    : null;

                try
                {
                    PatchReport patchRep = RvtGuidPatcher.Patch(srcFile, dstFile, mapping, fileOpts, fileProgress, cancellationToken);
                    fileSw.Stop();

                    int renamedCount = patchRep.CountsByMapping.Values.Sum(c =>
                        (c.TryGetValue("same_length_name_utf16le", out var s1) ? s1 : 0) +
                        (c.TryGetValue("variable_length_name_utf16le", out var s2) ? s2 : 0));

                    int secCount =
                        patchRep.SecondaryCaches.ScheduleFieldsUpdated +
                        patchRep.SecondaryCaches.CombinedScheduleSampleValuesUpdated +
                        patchRep.SecondaryCaches.CombinedScheduleParamNamesUpdated +
                        patchRep.SecondaryCaches.ScheduleHeaderCellsUpdated +
                        patchRep.SecondaryCaches.TagLabelParamSlotsUpdated +
                        patchRep.SecondaryCaches.TagLabelDisplaySlotsUpdated +
                        patchRep.SecondaryCaches.TagLabelRtfPreviewsUpdated;

                    int matchedCount = patchRep.CountsByMapping.Count(kv => kv.Value.Values.Sum() > 0);
                    bool noMatches = patchRep.TotalReplacements == 0 && patchRep.DescriptionsUpdated == 0;

                    BatchFileStatus statusKind = noMatches
                        ? BatchFileStatus.NoMatches
                        : (baseOptions.DryRun ? BatchFileStatus.DryRunPassed : BatchFileStatus.Patched);

                    var itemResult = new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        OriginalSourceFile = origFile,
                        StatusKind = statusKind,
                        Status = ToStatusCode(statusKind),
                        MatchedCount = matchedCount,
                        TotalReplacements = patchRep.TotalReplacements,
                        RenamedCount = renamedCount,
                        SecondaryCachesUpdated = secCount,
                        DescriptionsUpdated = patchRep.DescriptionsUpdated,
                        QuarantinedCount = patchRep.SkippedIncompatible.Count,
                        SkippedMissingCount = patchRep.SkippedMissing.Count,
                        DurationMs = fileSw.ElapsedMilliseconds,
                        Warnings = patchRep.Warnings,
                        ManualMigrationReport = (patchRep.SkippedIncompatible.Count > 0 && migOut != null && File.Exists(migOut))
                            ? migOut
                            : null,
                        RevitVersion = patchRep.RevitVersion,
                        ProfileSource = patchRep.ProfileSource
                    };

                    if (statusKind == BatchFileStatus.Patched || statusKind == BatchFileStatus.DryRunPassed)
                    {
                        var skippedOldGuids = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var sm in patchRep.SkippedMissing)
                        {
                            if (GuidNormalizer.TryNormalize(sm.OldGuid, out var smNorm))
                            {
                                skippedOldGuids.Add(smNorm);
                            }
                        }
                        foreach (var si in patchRep.SkippedIncompatible)
                        {
                            if (GuidNormalizer.TryNormalize(si.OldGuid, out var siNorm))
                            {
                                skippedOldGuids.Add(siNorm);
                            }
                        }

                        foreach (var entry in mapping.Mappings)
                        {
                            if (!GuidNormalizer.TryNormalize(entry.OldGuid, out var oldNorm) ||
                                !GuidNormalizer.TryNormalize(entry.NewGuid, out var newNorm))
                            {
                                continue;
                            }

                            bool hasReplacements =
                                (patchRep.CountsByMapping.TryGetValue(oldNorm, out var counts) ||
                                 patchRep.CountsByMapping.TryGetValue(entry.OldGuid, out counts)) &&
                                counts.Values.Sum() > 0;

                            if (hasReplacements)
                            {
                                itemResult.AppliedNewGuids.Add(newNorm);
                            }
                            else if (patchRep.DescriptionsUpdated > 0 && !skippedOldGuids.Contains(oldNorm))
                            {
                                itemResult.AppliedNewGuids.Add(newNorm);
                            }
                        }
                    }

                    report.Items.Add(itemResult);

                    progress?.Report(new BatchProgress
                    {
                        CurrentFileIndex = i + 1,
                        TotalFiles = inputs.Count,
                        FilePercent = 100.0,
                        CurrentFilePath = srcFile,
                        Stage = "Completed",
                        Message = $"[{i + 1}/{inputs.Count}] Finished {Path.GetFileName(srcFile)}."
                    });
                }
                catch (OperationCanceledException)
                {
                    fileSw.Stop();
                    TryExtractBasicInfoSafe(srcFile, out var ver, out var profSrc);
                    report.Items.Add(new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        OriginalSourceFile = origFile,
                        StatusKind = BatchFileStatus.Cancelled,
                        Status = ToStatusCode(BatchFileStatus.Cancelled),
                        DurationMs = fileSw.ElapsedMilliseconds,
                        ErrorMessage = "Operation cancelled.",
                        RevitVersion = ver,
                        ProfileSource = profSrc
                    });
                }
                catch (WorksharedModelException ex)
                {
                    fileSw.Stop();
                    TryExtractBasicInfoSafe(srcFile, out var ver, out var profSrc);
                    report.Items.Add(new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        OriginalSourceFile = origFile,
                        StatusKind = BatchFileStatus.SkippedWorkshared,
                        Status = ToStatusCode(BatchFileStatus.SkippedWorkshared),
                        DurationMs = fileSw.ElapsedMilliseconds,
                        ErrorMessage = ex.Message,
                        RevitVersion = ver,
                        ProfileSource = profSrc
                    });
                }
                catch (GuidCollisionException ex)
                {
                    fileSw.Stop();
                    TryExtractBasicInfoSafe(srcFile, out var ver, out var profSrc);
                    report.Items.Add(new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        OriginalSourceFile = origFile,
                        StatusKind = BatchFileStatus.SkippedCollision,
                        Status = ToStatusCode(BatchFileStatus.SkippedCollision),
                        DurationMs = fileSw.ElapsedMilliseconds,
                        ErrorMessage = ex.Message,
                        RevitVersion = ver,
                        ProfileSource = profSrc
                    });
                }
                catch (FopGuardException ex)
                {
                    fileSw.Stop();
                    TryExtractBasicInfoSafe(srcFile, out var ver, out var profSrc);
                    BatchFileStatus kind = ClassifyGuardFailure(ex.Result);
                    report.Items.Add(new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        OriginalSourceFile = origFile,
                        StatusKind = kind,
                        Status = ToStatusCode(kind),
                        QuarantinedCount = ex.Result?.SkippedIncompatible.Count ?? 0,
                        SkippedMissingCount = ex.Result?.SkippedMissing.Count ?? 0,
                        DurationMs = fileSw.ElapsedMilliseconds,
                        ErrorMessage = ex.Message,
                        RevitVersion = ver,
                        ProfileSource = profSrc
                    });
                }
                catch (MissingTargetGuidException ex)
                {
                    fileSw.Stop();
                    TryExtractBasicInfoSafe(srcFile, out var ver, out var profSrc);
                    report.Items.Add(new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        OriginalSourceFile = origFile,
                        StatusKind = BatchFileStatus.NoMatches,
                        Status = ToStatusCode(BatchFileStatus.NoMatches),
                        DurationMs = fileSw.ElapsedMilliseconds,
                        ErrorMessage = ex.Message,
                        RevitVersion = ver,
                        ProfileSource = profSrc
                    });
                }
                catch (Exception ex)
                {
                    fileSw.Stop();
                    TryExtractBasicInfoSafe(srcFile, out var ver, out var profSrc);
                    report.Items.Add(new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        OriginalSourceFile = origFile,
                        StatusKind = BatchFileStatus.Error,
                        Status = ToStatusCode(BatchFileStatus.Error),
                        DurationMs = fileSw.ElapsedMilliseconds,
                        ErrorMessage = ex.Message,
                        RevitVersion = ver,
                        ProfileSource = profSrc
                    });
                }
            }

            totalSw.Stop();
            report.FinishedAtUtc = DateTime.UtcNow.ToString("O");
            report.DurationMs = totalSw.ElapsedMilliseconds;
            return report;
        }

        /// <summary>
        /// Batch Scenario 4: Synchronize DESCRIPTION fields across multiple .rvt / .rte / .rfa files from one target FOP.
        /// </summary>
        public static BatchReport RunSyncDescriptions(
            IReadOnlyList<string> inputFiles,
            string outputDirectory,
            string fopPath,
            DescriptionSyncOptions? baseOptions = null,
            IProgress<BatchProgress>? progress = null,
            CancellationToken cancellationToken = default,
            string? commonRootDirectory = null)
        {
            if (inputFiles == null) throw new ArgumentNullException(nameof(inputFiles));
            if (string.IsNullOrWhiteSpace(outputDirectory)) throw new ArgumentException("Output directory must not be empty.", nameof(outputDirectory));
            if (string.IsNullOrWhiteSpace(fopPath)) throw new ArgumentException("Shared Parameter File path must not be empty.", nameof(fopPath));

            baseOptions ??= new DescriptionSyncOptions();
            string fullOutDir = Path.GetFullPath(outputDirectory);
            if (!baseOptions.DryRun)
            {
                Directory.CreateDirectory(fullOutDir);
            }

            var totalSw = Stopwatch.StartNew();
            var report = new BatchReport
            {
                StartedAtUtc = DateTime.UtcNow.ToString("O"),
                OutputDirectory = fullOutDir,
                DryRun = baseOptions.DryRun
            };

            for (int i = 0; i < inputFiles.Count; i++)
            {
                string srcFile = Path.GetFullPath(inputFiles[i]);
                string dstFile = ResolveOutputPath(srcFile, fullOutDir, commonRootDirectory);

                if (cancellationToken.IsCancellationRequested)
                {
                    report.Items.Add(new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        StatusKind = BatchFileStatus.Cancelled,
                        Status = ToStatusCode(BatchFileStatus.Cancelled),
                        ErrorMessage = "Cancelled by user before processing started."
                    });
                    continue;
                }

                progress?.Report(new BatchProgress
                {
                    CurrentFileIndex = i + 1,
                    TotalFiles = inputFiles.Count,
                    FilePercent = 0.0,
                    CurrentFilePath = srcFile,
                    Stage = "SyncDescriptions",
                    Message = $"[{i + 1}/{inputFiles.Count}] Syncing descriptions in {Path.GetFileName(srcFile)}..."
                });

                var fileSw = Stopwatch.StartNew();
                var fileProgress = progress != null
                    ? new DirectProgress<PatchProgress>(p => progress.Report(new BatchProgress
                    {
                        CurrentFileIndex = i + 1,
                        TotalFiles = inputFiles.Count,
                        FilePercent = p.FilePercent > 0.0 ? p.FilePercent : p.PercentComplete,
                        CurrentFilePath = srcFile,
                        Stage = p.Stage,
                        Message = p.Message
                    }))
                    : null;

                try
                {
                    DescriptionSyncReport syncRep = RvtGuidPatcher.SyncDescriptionsFromFop(
                        srcFile,
                        dstFile,
                        fopPath,
                        baseOptions,
                        fileProgress,
                        cancellationToken);
                    fileSw.Stop();

                    BatchFileStatus statusKind = syncRep.UpdatedCount == 0
                        ? BatchFileStatus.NoChanges
                        : (baseOptions.DryRun ? BatchFileStatus.DryRunPassed : BatchFileStatus.Patched);

                    report.Items.Add(new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        StatusKind = statusKind,
                        Status = ToStatusCode(statusKind),
                        MatchedCount = syncRep.ActiveParamsCount,
                        TotalReplacements = syncRep.UpdatedCount,
                        DescriptionsUpdated = syncRep.UpdatedCount,
                        QuarantinedCount = syncRep.SkippedIncompatibleCount,
                        DurationMs = fileSw.ElapsedMilliseconds,
                        Warnings = syncRep.Warnings,
                        RevitVersion = syncRep.RevitVersion,
                        ProfileSource = ResolveProfileSource(syncRep.RevitVersion)
                    });

                    progress?.Report(new BatchProgress
                    {
                        CurrentFileIndex = i + 1,
                        TotalFiles = inputFiles.Count,
                        FilePercent = 100.0,
                        CurrentFilePath = srcFile,
                        Stage = "Completed",
                        Message = $"[{i + 1}/{inputFiles.Count}] Finished {Path.GetFileName(srcFile)}."
                    });
                }
                catch (OperationCanceledException)
                {
                    fileSw.Stop();
                    TryExtractBasicInfoSafe(srcFile, out var ver, out var profSrc);
                    report.Items.Add(new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        StatusKind = BatchFileStatus.Cancelled,
                        Status = ToStatusCode(BatchFileStatus.Cancelled),
                        DurationMs = fileSw.ElapsedMilliseconds,
                        ErrorMessage = "Operation cancelled.",
                        RevitVersion = ver,
                        ProfileSource = profSrc
                    });
                }
                catch (WorksharedModelException ex)
                {
                    fileSw.Stop();
                    TryExtractBasicInfoSafe(srcFile, out var ver, out var profSrc);
                    report.Items.Add(new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        StatusKind = BatchFileStatus.SkippedWorkshared,
                        Status = ToStatusCode(BatchFileStatus.SkippedWorkshared),
                        DurationMs = fileSw.ElapsedMilliseconds,
                        ErrorMessage = ex.Message,
                        RevitVersion = ver,
                        ProfileSource = profSrc
                    });
                }
                catch (Exception ex)
                {
                    fileSw.Stop();
                    TryExtractBasicInfoSafe(srcFile, out var ver, out var profSrc);
                    report.Items.Add(new BatchItemResult
                    {
                        SourceFile = srcFile,
                        OutputFile = dstFile,
                        StatusKind = BatchFileStatus.Error,
                        Status = ToStatusCode(BatchFileStatus.Error),
                        DurationMs = fileSw.ElapsedMilliseconds,
                        ErrorMessage = ex.Message,
                        RevitVersion = ver,
                        ProfileSource = profSrc
                    });
                }
            }

            totalSw.Stop();
            report.FinishedAtUtc = DateTime.UtcNow.ToString("O");
            report.DurationMs = totalSw.ElapsedMilliseconds;
            return report;
        }

        public static string ResolveOutputPath(string srcFile, string outputDirectory, string? commonRootDirectory = null)
        {
            string fullSrc = Path.GetFullPath(srcFile);
            string fullOutDir = Path.GetFullPath(outputDirectory);
            string fileName = Path.GetFileName(fullSrc);
            string candidate;

            if (!string.IsNullOrWhiteSpace(commonRootDirectory))
            {
                string fullRoot = Path.GetFullPath(commonRootDirectory);
                if (!fullRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                {
                    fullRoot += Path.DirectorySeparatorChar;
                }
                if (fullSrc.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                {
                    string rel = fullSrc.Substring(fullRoot.Length);
                    candidate = Path.Combine(fullOutDir, rel);
                }
                else
                {
                    candidate = Path.Combine(fullOutDir, fileName);
                }
            }
            else
            {
                candidate = Path.Combine(fullOutDir, fileName);
            }

            if (string.Equals(Path.GetFullPath(candidate), fullSrc, StringComparison.OrdinalIgnoreCase))
            {
                string dir = Path.GetDirectoryName(candidate) ?? fullOutDir;
                string stem = Path.GetFileNameWithoutExtension(candidate);
                string ext = Path.GetExtension(candidate);
                candidate = Path.Combine(dir, $"{stem}_swapped{ext}");
            }

            return candidate;
        }

        private static void TryExtractBasicInfoSafe(
            string srcFile,
            out string? revitVersion,
            out string profileSource)
        {
            revitVersion = null;
            profileSource = RevitProfileSource.BuiltIn.ToString();
            try
            {
                if (!File.Exists(srcFile))
                {
                    return;
                }
                OleContainerSummary summary = OleStreamManager.InspectContainer(srcFile);
                revitVersion = summary.BasicFileInfo?.RevitVersion;
                profileSource = ResolveProfileSource(revitVersion);
            }
            catch
            {
                // Best-effort metadata extraction on failure path
            }
        }

        private static string ResolveProfileSource(string? revitVersion)
        {
            int? revitYear = RvtParamBinaryInspector.ParseRevitYear(revitVersion);
            if (revitYear.HasValue)
            {
                if (RevitVersionProfileRegistry.TryGetProfile(revitYear.Value, out var prof) && prof != null)
                {
                    return prof.Source.ToString();
                }
                if (revitYear.Value > RevitVersionProfileRegistry.MaxBuiltInRevitYear)
                {
                    return "Uncalibrated";
                }
            }
            return RevitProfileSource.BuiltIn.ToString();
        }

        private static BatchFileStatus ClassifyGuardFailure(GuardResult? result)
        {
            if (result == null || result.Errors.Count == 0)
            {
                return BatchFileStatus.Error;
            }
            if (result.Errors.Any(e => e.Code == "GUID_COLLISION_ACTIVE" || e.Code == "GUID_COLLISION_HISTORICAL"))
            {
                return BatchFileStatus.SkippedCollision;
            }
            if (result.Errors.Any(e => e.Code == "STORAGE_TYPE_MISMATCH" || e.Code == "DATA_TYPE_MISMATCH" || e.Code == "UNKNOWN_RVT_DATA_TYPE"))
            {
                return BatchFileStatus.SkippedIncompatible;
            }
            if (result.Errors.All(e => e.Code == "OLD_GUID_NOT_IN_RVT"))
            {
                return BatchFileStatus.NoMatches;
            }
            return BatchFileStatus.Error;
        }

        private static string ToStatusCode(BatchFileStatus status) => status switch
        {
            BatchFileStatus.Patched => "PATCHED",
            BatchFileStatus.DryRunPassed => "DRY_RUN_PASSED",
            BatchFileStatus.SkippedWorkshared => "SKIPPED_WORKSHARED",
            BatchFileStatus.SkippedCollision => "SKIPPED_COLLISION",
            BatchFileStatus.SkippedIncompatible => "SKIPPED_INCOMPATIBLE",
            BatchFileStatus.NoMatches => "NO_MATCHES",
            BatchFileStatus.NoChanges => "NO_CHANGES",
            BatchFileStatus.Cancelled => "CANCELLED",
            _ => "ERROR"
        };

        private static bool IsRevitBackupFile(string path)
        {
            // Ignore Revit auto-backups like Model.0001.rvt
            string stem = Path.GetFileNameWithoutExtension(path);
            int dotIdx = stem.LastIndexOf('.');
            if (dotIdx > 0 && dotIdx == stem.Length - 5)
            {
                string suffix = stem.Substring(dotIdx + 1);
                return suffix.All(char.IsDigit);
            }
            return false;
        }

        private sealed class DirectProgress<T> : IProgress<T>
        {
            private readonly Action<T> _handler;
            public DirectProgress(Action<T> handler) => _handler = handler;
            public void Report(T value) => _handler(value);
        }
    }
}
