using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;

namespace RvtParamSwapper.Core.Binary
{
    public class PatcherException : Exception
    {
        public PatcherException(string message) : base(message) { }
        public PatcherException(string message, Exception innerException) : base(message, innerException) { }
    }

    public sealed class WorksharedModelException : PatcherException
    {
        public WorksharedModelException(string message) : base(message) { }
    }

    public sealed class GuidCollisionException : PatcherException
    {
        public GuidCollisionException(string message) : base(message) { }
    }

    public sealed class MissingTargetGuidException : PatcherException
    {
        public MissingTargetGuidException(string message) : base(message) { }
    }

    public sealed class VerificationException : PatcherException
    {
        public VerificationException(string message) : base(message) { }
    }

    public sealed class PatchOptions
    {
        public bool DryRun { get; set; }
        public bool AllowWorkshared { get; set; }
        public bool PatchSameLengthNames { get; set; }
        public bool PatchVariableLengthNames { get; set; }
        /// <summary>
        /// Explicit override for ViewSchedule column heading updates.
        /// When null, defaults to <see cref="MappingOptions.UpdateScheduleHeaders"/> (false by default).
        /// </summary>
        public bool? UpdateScheduleHeaders { get; set; }
        /// <summary>
        /// Explicit override for Tag label preview / RTF updates.
        /// When null, defaults to <see cref="MappingOptions.UpdateTagLabelPreviews"/> (false by default).
        /// </summary>
        public bool? UpdateTagLabelPreviews { get; set; }
        /// <summary>
        /// Explicit override for SharedParameterElement DESCRIPTION synchronization from target FOP.
        /// When null, defaults to <see cref="MappingOptions.UpdateDescriptions"/> (false by default).
        /// </summary>
        public bool? UpdateDescriptions { get; set; }
        /// <summary>
        /// Guard against wiping an existing non-empty DESCRIPTION with an empty FOP description.
        /// Defaults to false (safe: keeps existing description in RVT unless explicitly enabled).
        /// </summary>
        public bool OverwriteEmptyDescriptions { get; set; }
        public string? FopPath { get; set; }
        public bool SkipMissing { get; set; }
        public bool SkipIncompatible { get; set; }
        public bool AllowHistoricalCollision { get; set; }
        public string? ManualMigrationOut { get; set; }
        public IReadOnlyList<string>? TargetStreams { get; set; }
    }

    public sealed class PatchProgress
    {
        public string Stage { get; set; } = string.Empty;
        public int CurrentStep { get; set; }
        public int TotalSteps { get; set; }
        public double FilePercent { get; set; }
        public string Message { get; set; } = string.Empty;
        public double PercentComplete => FilePercent > 0.0
            ? Math.Min(100.0, FilePercent)
            : (TotalSteps > 0 ? Math.Min(100.0, CurrentStep * 100.0 / TotalSteps) : 0.0);
    }

    public sealed class ReplacementRecord
    {
        [JsonPropertyName("stream_path")]
        public string StreamPath { get; set; } = string.Empty;

        [JsonPropertyName("chunk_index")]
        public int? ChunkIndex { get; set; }

        [JsonPropertyName("offset")]
        public int Offset { get; set; }

        [JsonPropertyName("representation")]
        public string Representation { get; set; } = string.Empty;

        [JsonPropertyName("old_guid")]
        public string OldGuid { get; set; } = string.Empty;

        [JsonPropertyName("new_guid")]
        public string NewGuid { get; set; } = string.Empty;

        [JsonPropertyName("length_bytes")]
        public int LengthBytes { get; set; }
    }

    public sealed class PatchReport
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        [JsonPropertyName("src_rvt")]
        public string SrcRvt { get; set; } = string.Empty;

        [JsonPropertyName("dst_rvt")]
        public string DstRvt { get; set; } = string.Empty;

        [JsonPropertyName("dry_run")]
        public bool DryRun { get; set; }

        [JsonPropertyName("allow_workshared")]
        public bool AllowWorkshared { get; set; }

        [JsonPropertyName("is_workshared")]
        public bool? IsWorkshared { get; set; }

        [JsonPropertyName("worksharing_status")]
        public string? WorksharingStatus { get; set; }

        [JsonPropertyName("revit_version")]
        public string? RevitVersion { get; set; }

        [JsonPropertyName("profile_source")]
        public string ProfileSource { get; set; } = RevitProfileSource.BuiltIn.ToString();

        [JsonPropertyName("warnings")]
        public List<string> Warnings { get; set; } = new List<string>();

        [JsonPropertyName("scanned_streams")]
        public int ScannedStreams { get; set; }

        [JsonPropertyName("modified_streams")]
        public List<string> ModifiedStreams { get; set; } = new List<string>();

        [JsonPropertyName("total_replacements")]
        public int TotalReplacements { get; set; }

        [JsonPropertyName("replacements")]
        public List<ReplacementRecord> Replacements { get; set; } = new List<ReplacementRecord>();

        [JsonPropertyName("counts_by_mapping")]
        public Dictionary<string, Dictionary<string, int>> CountsByMapping { get; set; } =
            new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);

        [JsonPropertyName("verified")]
        public bool Verified { get; set; }

        [JsonPropertyName("skipped_missing")]
        public List<MappingEntry> SkippedMissing { get; set; } = new List<MappingEntry>();

        [JsonPropertyName("skipped_incompatible")]
        public List<GuardIssue> SkippedIncompatible { get; set; } = new List<GuardIssue>();

        [JsonPropertyName("guard_used")]
        public bool GuardUsed { get; set; }

        [JsonPropertyName("fop_path")]
        public string? FopPath { get; set; }

        [JsonPropertyName("manual_migration_out")]
        public string? ManualMigrationOut { get; set; }

        [JsonPropertyName("envelopes_updated")]
        public int EnvelopesUpdated { get; set; }

        [JsonPropertyName("update_schedule_headers")]
        public bool UpdateScheduleHeaders { get; set; }

        [JsonPropertyName("update_tag_label_previews")]
        public bool UpdateTagLabelPreviews { get; set; }

        [JsonPropertyName("update_descriptions")]
        public bool UpdateDescriptions { get; set; }

        [JsonPropertyName("descriptions_updated")]
        public int DescriptionsUpdated { get; set; }

        [JsonPropertyName("descriptions_skipped_empty_guard")]
        public int DescriptionsSkippedEmptyGuard { get; set; }

        [JsonPropertyName("secondary_caches")]
        public SecondaryCacheCounters SecondaryCaches { get; set; } = new SecondaryCacheCounters();

        [JsonPropertyName("duration_ms")]
        public long DurationMs { get; set; }

        public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
    }

    public sealed class DescriptionSyncOptions
    {
        public bool DryRun { get; set; }
        public bool AllowWorkshared { get; set; }
        public bool OverwriteWithEmpty { get; set; }
        public IReadOnlyList<string>? TargetStreams { get; set; }
    }

    public sealed class DescriptionSyncItem
    {
        [JsonPropertyName("element_id")]
        public long? ElementId { get; set; }

        [JsonPropertyName("guid")]
        public string Guid { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("old_description")]
        public string OldDescription { get; set; } = string.Empty;

        [JsonPropertyName("new_description")]
        public string NewDescription { get; set; } = string.Empty;

        [JsonPropertyName("stream_path")]
        public string StreamPath { get; set; } = string.Empty;

        [JsonPropertyName("action")]
        public string Action { get; set; } = string.Empty;

        [JsonPropertyName("reason")]
        public string? Reason { get; set; }
    }

    public sealed class DescriptionSyncReport
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        [JsonPropertyName("status")]
        public string Status { get; set; } = "NO_CHANGES";

        [JsonPropertyName("src_rvt")]
        public string SrcRvt { get; set; } = string.Empty;

        [JsonPropertyName("dst_rvt")]
        public string DstRvt { get; set; } = string.Empty;

        [JsonPropertyName("fop_path")]
        public string FopPath { get; set; } = string.Empty;

        [JsonPropertyName("dry_run")]
        public bool DryRun { get; set; }

        [JsonPropertyName("allow_workshared")]
        public bool AllowWorkshared { get; set; }

        [JsonPropertyName("overwrite_with_empty")]
        public bool OverwriteWithEmpty { get; set; }

        [JsonPropertyName("is_workshared")]
        public bool? IsWorkshared { get; set; }

        [JsonPropertyName("revit_version")]
        public string? RevitVersion { get; set; }

        [JsonPropertyName("active_params_count")]
        public int ActiveParamsCount { get; set; }

        [JsonPropertyName("updated_count")]
        public int UpdatedCount { get; set; }

        [JsonPropertyName("no_change_count")]
        public int NoChangeCount { get; set; }

        [JsonPropertyName("skipped_empty_guard_count")]
        public int SkippedEmptyGuardCount { get; set; }

        [JsonPropertyName("skipped_incompatible_count")]
        public int SkippedIncompatibleCount { get; set; }

        [JsonPropertyName("not_in_fop_count")]
        public int NotInFopCount { get; set; }

        [JsonPropertyName("envelopes_updated")]
        public int EnvelopesUpdated { get; set; }

        [JsonPropertyName("modified_streams")]
        public List<string> ModifiedStreams { get; set; } = new List<string>();

        [JsonPropertyName("global_latest_sha256_before")]
        public string? GlobalLatestSha256Before { get; set; }

        [JsonPropertyName("global_latest_sha256_after")]
        public string? GlobalLatestSha256After { get; set; }

        [JsonPropertyName("verified")]
        public bool Verified { get; set; }

        [JsonPropertyName("duration_ms")]
        public long DurationMs { get; set; }

        [JsonPropertyName("warnings")]
        public List<string> Warnings { get; set; } = new List<string>();

        [JsonPropertyName("items")]
        public List<DescriptionSyncItem> Items { get; set; } = new List<DescriptionSyncItem>();

        public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
    }

    /// <summary>
    /// Orchestrates all 3 patching scenarios (GUID-only, Rename-only, GUID+Name of arbitrary length)
    /// plus optional double-guarded SecondaryCachePatcher updates, streaming RAM budget, and post-write verification.
    /// </summary>
    public static class RvtGuidPatcher
    {
        private const long MaxCachedPayloadBytes = 160L * 1024L * 1024L;

        private sealed class ScanHit
        {
            public string Guid { get; set; } = string.Empty;
            public string Representation { get; set; } = string.Empty;
            public string StreamPath { get; set; } = string.Empty;
            public int? ChunkIndex { get; set; }
            public int Offset { get; set; }
        }

        public static PatchReport Patch(
            string srcRvt,
            string dstRvt,
            MappingSpec mapping,
            PatchOptions? options = null,
            IProgress<PatchProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(srcRvt)) throw new ArgumentException("Source RVT path must not be empty.", nameof(srcRvt));
            if (mapping == null) throw new ArgumentNullException(nameof(mapping));

            var sw = Stopwatch.StartNew();
            options ??= new PatchOptions();
            MappingSpec spec = mapping.ValidateAndNormalize();

            string fullSrc = Path.GetFullPath(srcRvt);
            string fullDst = string.IsNullOrWhiteSpace(dstRvt) ? fullSrc + ".dryrun" : Path.GetFullPath(dstRvt);

            if (!File.Exists(fullSrc))
            {
                throw new FileNotFoundException($"Source RVT file not found: {fullSrc}", fullSrc);
            }
            if (!options.DryRun && string.Equals(fullSrc, fullDst, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Refusing in-place mutation: source and destination resolve to {fullSrc}");
            }

            // Effective secondary cache & description flags (CLI/UI overrides mapping.json options; default false)
            bool effUpdateSchedules = options.UpdateScheduleHeaders ?? spec.Options.UpdateScheduleHeaders;
            bool effUpdateTagPreviews = options.UpdateTagLabelPreviews ?? spec.Options.UpdateTagLabelPreviews;
            bool effUpdateDescriptions = options.UpdateDescriptions ?? spec.Options.UpdateDescriptions;

            progress?.Report(new PatchProgress
            {
                Stage = "Inspecting",
                CurrentStep = 0,
                TotalSteps = 1,
                FilePercent = 0.0,
                Message = $"Inspecting {Path.GetFileName(fullSrc)}..."
            });
            OleContainerSummary summary = OleStreamManager.InspectContainer(fullSrc);
            progress?.Report(new PatchProgress
            {
                Stage = "Inspecting",
                CurrentStep = 1,
                TotalSteps = 1,
                FilePercent = 5.0,
                Message = $"Inspected {Path.GetFileName(fullSrc)}."
            });
            bool? isWorkshared = summary.BasicFileInfo?.IsWorkshared;
            string? worksharingStatus = summary.BasicFileInfo?.WorksharingStatus;
            string? revitVersion = summary.BasicFileInfo?.RevitVersion;
            int? revitYear = RvtParamBinaryInspector.ParseRevitYear(revitVersion);
            RevitVersionProfileRegistry.EnsureSupportedOrThrow(revitYear);
            RevitVersionProfile? activeProfile = null;
            if (revitYear.HasValue)
            {
                RevitVersionProfileRegistry.TryGetProfile(revitYear.Value, out activeProfile);
            }
            var warnings = new List<string>();
            if (revitYear.HasValue && activeProfile == null && revitYear.Value > RevitVersionProfileRegistry.MaxBuiltInRevitYear)
            {
                warnings.Add(
                    $"Revit {revitYear.Value} has no calibrated profile yet; using structural fallback.");
            }

            // Step 1: Worksharing guard
            if (isWorkshared == true)
            {
                if (!options.AllowWorkshared)
                {
                    throw new WorksharedModelException(
                        $"Model '{srcRvt}' is workshared ({worksharingStatus ?? "Enabled"}). " +
                        "Detach from Central first or pass --allow-workshared to proceed.");
                }
                warnings.Add(
                    "Model is workshared (--allow-workshared enabled). Ensure you detached from Central before editing.");
            }

            var allPaths = summary.Streams.Select(s => s.Path).ToList();
            var streamSizeMap = summary.Streams.ToDictionary(s => s.Path, s => s.Size, StringComparer.Ordinal);

            List<string> scanPaths;
            if (options.TargetStreams != null)
            {
                var allSet = new HashSet<string>(allPaths, StringComparer.Ordinal);
                var missing = options.TargetStreams.Where(s => !allSet.Contains(s)).ToList();
                if (missing.Count > 0)
                {
                    throw new KeyNotFoundException($"Requested stream(s) not found in container: {string.Join(", ", missing)}");
                }
                scanPaths = options.TargetStreams.ToList();
            }
            else
            {
                scanPaths = allPaths;
            }

            bool useGuard = ShouldRunFopGuard(spec, options.FopPath);
            bool collectPartitionRecords = useGuard ||
                                           options.PatchSameLengthNames ||
                                           options.PatchVariableLengthNames ||
                                           effUpdateSchedules ||
                                           effUpdateTagPreviews ||
                                           effUpdateDescriptions ||
                                           spec.Mappings.Any(e => e.PatchName || e.IsRenameOnly);

            var (scanRls, scanExt) = ResolveUriScanFlags(revitYear);

            // Step 2: Streaming Single-Pass Scan
            var scanGuids = new HashSet<string>(StringComparer.Ordinal);
            var allOldGuids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in spec.Mappings)
            {
                allOldGuids.Add(e.OldGuid);
                scanGuids.Add(e.OldGuid);
                scanGuids.Add(e.NewGuid);
            }
            var scanScanner = new MultiPatternGuidScanner(scanGuids, scanRls, scanExt);

            var scanCounts = new Dictionary<(string Guid, string Rep), int>();
            var perStreamScanCounts = new Dictionary<string, Dictionary<(string Guid, string Rep), int>>(StringComparer.Ordinal);
            var scanHits = new List<ScanHit>();
            var srcRawSha256 = new Dictionary<string, string>(StringComparer.Ordinal);
            var srcHadEcc = new Dictionary<string, bool>(StringComparer.Ordinal);
            var srcHadChunks = new Dictionary<string, bool>(StringComparer.Ordinal);
            byte[] globalLatestPayload = Array.Empty<byte>();
            var partitionRecords = new List<BinarySharedParamRecord>();

            var cachedDecoded = new Dictionary<string, DecodedStream>(StringComparer.Ordinal);
            long cachedPayloadBytes = 0;

            long totalScanBytes = Math.Max(1L, scanPaths.Sum(p => Math.Max(1L, streamSizeMap.TryGetValue(p, out long sz) ? sz : 1L)));
            long processedScanBytes = 0;
            const long LargeStreamThresholdBytes = 2L * 1024L * 1024L;

            int scanIdx = 0;
            OleStreamManager.ForEachStreamReadOnly(fullSrc, scanPaths, (sp, rawBytes) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                scanIdx++;
                long spBytes = Math.Max(1L, streamSizeMap.TryGetValue(sp, out long sz) ? sz : rawBytes.Length);
                double mb = spBytes / (1024.0 * 1024.0);
                double streamStartPct = 5.0 + 40.0 * processedScanBytes / totalScanBytes;
                double streamSpanPct = 40.0 * spBytes / totalScanBytes;

                progress?.Report(new PatchProgress
                {
                    Stage = "Scanning",
                    CurrentStep = scanIdx,
                    TotalSteps = scanPaths.Count,
                    FilePercent = streamStartPct,
                    Message = $"[{scanIdx}/{scanPaths.Count}] Scanning {sp} ({mb:F1} MB)..."
                });

                srcRawSha256[sp] = RevitStreamCodec.ComputeSha256Hex(rawBytes);
                DecodedStream dec = RevitStreamCodec.DecodeStream(sp, rawBytes);

                srcHadEcc[sp] = dec.HadEcc;
                srcHadChunks[sp] = dec.Chunks.Count > 0;

                if (rawBytes.Length > LargeStreamThresholdBytes)
                {
                    progress?.Report(new PatchProgress
                    {
                        Stage = "Scanning",
                        CurrentStep = scanIdx,
                        TotalSteps = scanPaths.Count,
                        FilePercent = streamStartPct + streamSpanPct * 0.35,
                        Message = $"[{scanIdx}/{scanPaths.Count}] Decoded {sp} ({dec.Chunks.Count} chunks)..."
                    });
                }

                if (string.Equals(sp, "Global/Latest", StringComparison.Ordinal))
                {
                    globalLatestPayload = dec.GetConcatenatedPayload();
                }

                if (collectPartitionRecords && sp.StartsWith("Partitions/", StringComparison.Ordinal))
                {
                    if (dec.Chunks.Count > 0)
                    {
                        int chunkReportStep = Math.Max(1, dec.Chunks.Count / 10);
                        for (int c = 0; c < dec.Chunks.Count; c++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            partitionRecords.AddRange(RvtParamBinaryInspector.ExtractRecordsFromBuffer(
                                dec.Chunks[c].Payload, sp, dec.Chunks[c].Index, Array.Empty<byte>(), revitYear));
                            if (rawBytes.Length > LargeStreamThresholdBytes && ((c + 1) % chunkReportStep == 0 || c + 1 == dec.Chunks.Count))
                            {
                                double subPct = streamStartPct + streamSpanPct * (0.35 + 0.35 * (c + 1) / dec.Chunks.Count);
                                progress?.Report(new PatchProgress
                                {
                                    Stage = "Scanning",
                                    CurrentStep = scanIdx,
                                    TotalSteps = scanPaths.Count,
                                    FilePercent = subPct,
                                    Message = $"[{scanIdx}/{scanPaths.Count}] Scanning {sp} (chunk {c + 1}/{dec.Chunks.Count})..."
                                });
                            }
                        }
                    }
                    else
                    {
                        partitionRecords.AddRange(RvtParamBinaryInspector.ExtractRecordsFromBuffer(
                            dec.GetConcatenatedPayload(), sp, null, Array.Empty<byte>(), revitYear));
                    }
                }

                int beforeHits = scanHits.Count;
                ScanSingleDecodedStream(dec, scanScanner, scanCounts, scanHits);
                bool hasOldHit = false;
                if (scanHits.Count > beforeHits)
                {
                    var spCounts = new Dictionary<(string Guid, string Rep), int>();
                    for (int h = beforeHits; h < scanHits.Count; h++)
                    {
                        ScanHit hit = scanHits[h];
                        var key = (hit.Guid, hit.Representation);
                        spCounts[key] = spCounts.TryGetValue(key, out int prev) ? prev + 1 : 1;
                        if (allOldGuids.Contains(hit.Guid))
                        {
                            hasOldHit = true;
                        }
                    }
                    perStreamScanCounts[sp] = spCounts;
                }

                // When secondary caches are enabled, Partitions/* streams can reference target ElementId without containing GUID bytes
                bool mayNeedSecondaryCache = (effUpdateSchedules || effUpdateTagPreviews) &&
                                             sp.StartsWith("Partitions/", StringComparison.Ordinal) &&
                                             dec.Chunks.Count > 0;

                if (hasOldHit || mayNeedSecondaryCache)
                {
                    long payloadSz = dec.Chunks.Count > 0
                        ? dec.Chunks.Sum(c => (long)c.Payload.Length)
                        : dec.RawSize;
                    if (cachedPayloadBytes + payloadSz <= MaxCachedPayloadBytes)
                    {
                        cachedDecoded[sp] = dec;
                        cachedPayloadBytes += payloadSz;
                    }
                }

                processedScanBytes += spBytes;
                progress?.Report(new PatchProgress
                {
                    Stage = "Scanning",
                    CurrentStep = scanIdx,
                    TotalSteps = scanPaths.Count,
                    FilePercent = 5.0 + 40.0 * processedScanBytes / totalScanBytes,
                    Message = $"[{scanIdx}/{scanPaths.Count}] Scanned {sp}."
                });
            });

            if (collectPartitionRecords && partitionRecords.Count > 0 && globalLatestPayload.Length > 0)
            {
                foreach (var rec in partitionRecords)
                {
                    byte[] ble = GuidBinaryUtils.GuidToBytesLe(rec.Guid);
                    rec.IsActiveInGlobalLatest = RvtParamBinaryInspector.IndexOfBytes(globalLatestPayload, ble, 0) != -1;
                }
            }

            var invWarnings = new List<string>();
            if (useGuard && !scanPaths.Contains("Global/Latest", StringComparer.Ordinal))
            {
                invWarnings.Add("Global/Latest not in scan_paths; is_active_in_global_latest=False.");
            }

            var partByGuid = new Dictionary<string, List<BinarySharedParamRecord>>(StringComparer.Ordinal);
            foreach (var rec in partitionRecords)
            {
                if (!partByGuid.TryGetValue(rec.Guid, out var list))
                {
                    list = new List<BinarySharedParamRecord>();
                    partByGuid[rec.Guid] = list;
                }
                list.Add(rec);
            }

            List<MappingEntry> effectiveMappings;
            var skippedMissingList = new List<MappingEntry>();
            var skippedIncompatList = new List<GuardIssue>();
            string? resolvedFopStr = null;

            if (useGuard)
            {
                progress?.Report(new PatchProgress
                {
                    Stage = "Validation",
                    CurrentStep = 0,
                    TotalSteps = 1,
                    FilePercent = 45.0,
                    Message = "Running Shared Parameter Guard validation against RVT binary truth..."
                });
                var inventory = new BinaryParamInventory
                {
                    FilePath = fullSrc,
                    RevitVersion = revitVersion,
                    IsWorkshared = isWorkshared,
                    WorksharingStatus = worksharingStatus,
                    Records = partitionRecords,
                    ByGuid = partByGuid,
                    Warnings = invWarnings
                };

                GuardResult guardResult = FopGuard.ValidateMappingAgainstRvtAndFop(
                    fullSrc,
                    spec,
                    options.FopPath,
                    skipMissing: options.SkipMissing,
                    skipIncompatible: options.SkipIncompatible,
                    allowHistoricalCollision: options.AllowHistoricalCollision,
                    allowVariableLengthNames: options.PatchVariableLengthNames,
                    inventory: inventory,
                    updateDescriptions: effUpdateDescriptions,
                    overwriteEmptyDescriptions: options.OverwriteEmptyDescriptions);

                if (guardResult.InventorySummary.TryGetValue("fop_path", out var fpObj))
                {
                    resolvedFopStr = fpObj?.ToString();
                }

                foreach (var gw in guardResult.Warnings)
                {
                    warnings.Add($"[{gw.Code}] {gw.Message}");
                }

                if (!string.IsNullOrWhiteSpace(options.ManualMigrationOut))
                {
                    var incompatForReport = new List<GuardIssue>(guardResult.SkippedIncompatible);
                    foreach (var err in guardResult.Errors)
                    {
                        if (err.Code == "DATA_TYPE_MISMATCH" || err.Code == "STORAGE_TYPE_MISMATCH" || err.Code == "UNKNOWN_RVT_DATA_TYPE")
                        {
                            incompatForReport.Add(err);
                        }
                    }
                    if (incompatForReport.Count > 0)
                    {
                        FopGuard.WriteManualMigrationReport(incompatForReport, options.ManualMigrationOut!);
                    }
                }

                if (guardResult.Errors.Count > 0)
                {
                    string summaryLines = string.Join("; ", guardResult.Errors.Take(10).Select(e =>
                        $"[{e.Code}] {(string.IsNullOrEmpty(e.OldName) ? e.OldGuid : e.OldName)} ({e.OldGuid}): {e.Message}"));
                    string extra = guardResult.Errors.Count > 10 ? $" (+{guardResult.Errors.Count - 10} more)" : string.Empty;
                    throw new FopGuardException(
                        $"Shared Parameter Guard blocked patching ({guardResult.Errors.Count} error(s)): {summaryLines}{extra}",
                        guardResult);
                }

                effectiveMappings = new List<MappingEntry>(guardResult.ValidMappings);
                skippedMissingList.AddRange(guardResult.SkippedMissing);
                skippedIncompatList.AddRange(guardResult.SkippedIncompatible);
                progress?.Report(new PatchProgress
                {
                    Stage = "Validation",
                    CurrentStep = 1,
                    TotalSteps = 1,
                    FilePercent = 50.0,
                    Message = "Shared Parameter Guard passed."
                });
            }
            else
            {
                effectiveMappings = new List<MappingEntry>();
                foreach (var e in spec.Mappings)
                {
                    int totalForOld =
                        (scanCounts.TryGetValue((e.OldGuid, "bytes_le"), out var c1) ? c1 : 0) +
                        (scanCounts.TryGetValue((e.OldGuid, "revit_local_shared_utf16le"), out var c2) ? c2 : 0) +
                        (scanCounts.TryGetValue((e.OldGuid, "revit_external_utf16le"), out var c3) ? c3 : 0);

                    if (totalForOld == 0)
                    {
                        if (options.SkipMissing)
                        {
                            skippedMissingList.Add(e);
                            warnings.Add($"[OLD_GUID_NOT_IN_RVT] old_guid {e.OldGuid} not found in {Path.GetFileName(fullSrc)}; skipped.");
                            continue;
                        }
                        throw new MissingTargetGuidException(
                            $"Target old_guid {e.OldGuid} was not found in any scanned stream of {srcRvt}.");
                    }

                    partByGuid.TryGetValue(e.OldGuid, out var recsForOld);
                    BinarySharedParamRecord? activeRec = recsForOld != null && recsForOld.Count > 0
                        ? (recsForOld.FirstOrDefault(r => r.IsActiveInGlobalLatest) ?? recsForOld[0])
                        : null;

                    if (e.IsRenameOnly)
                    {
                        string effOld = (!string.IsNullOrEmpty(activeRec?.Name) ? activeRec!.Name : e.OldName) ?? string.Empty;
                        string effNew = e.NewName ?? string.Empty;
                        if (!string.IsNullOrEmpty(effOld) && string.Equals(effOld, effNew, StringComparison.Ordinal))
                        {
                            warnings.Add($"[NO_OP_ALREADY_MATCHES] Rename-only mapping for {e.OldGuid} already matches '{effOld}'; skipped.");
                            continue;
                        }
                        if (!string.IsNullOrEmpty(effOld) &&
                            !string.IsNullOrEmpty(effNew) &&
                            Encoding.Unicode.GetByteCount(effOld) != Encoding.Unicode.GetByteCount(effNew) &&
                            !options.PatchVariableLengthNames)
                        {
                            throw new PatcherException(
                                $"Rename-only mapping for {e.OldGuid} changes name length ('{effOld}' -> '{effNew}'); pass --patch-names.");
                        }
                    }

                    // Populate authoritative old_name & element_id from RVT binary truth when available
                    effectiveMappings.Add(new MappingEntry
                    {
                        OldGuid = e.OldGuid,
                        NewGuid = e.NewGuid,
                        OldName = (!string.IsNullOrEmpty(activeRec?.Name) ? activeRec!.Name : e.OldName),
                        NewName = e.NewName,
                        DataType = activeRec?.FopDataType ?? e.DataType,
                        ElementId = activeRec?.ElementId ?? e.ElementId,
                        PatchName = e.PatchName
                    });
                }
            }

            // Check non-cyclic collisions for effectiveMappings across ALL scanned buffers
            var effOldSet = new HashSet<string>(effectiveMappings.Select(e => e.OldGuid), StringComparer.Ordinal);
            var effNewSet = new HashSet<string>(effectiveMappings.Select(e => e.NewGuid), StringComparer.Ordinal);
            var nonCyclicNew = new HashSet<string>(effNewSet, StringComparer.Ordinal);
            nonCyclicNew.ExceptWith(effOldSet);

            if (nonCyclicNew.Count > 0)
            {
                var collHits = scanHits.Where(h => nonCyclicNew.Contains(h.Guid)).ToList();
                if (collHits.Count > 0)
                {
                    string details = string.Join("; ", collHits.Take(10).Select(h =>
                        $"{h.Guid} ({h.Representation}) in {h.StreamPath} chunk={h.ChunkIndex} @ 0x{h.Offset:x}"));
                    throw new GuidCollisionException(
                        $"Collision detected: target new_guid already exists in {srcRvt}: {details}");
                }
            }

            if (effectiveMappings.Count == 0)
            {
                warnings.Add("No active mappings matched in source RVT; no binary edits required.");
            }

            FopDocument? fopDescDoc = null;
            if (effUpdateDescriptions)
            {
                var descFopWarns = new List<GuardIssue>();
                var (resolvedDoc, descFopPath) = FopGuard.ResolveFopDocument(spec, options.FopPath, descFopWarns);
                fopDescDoc = resolvedDoc;
                if (!string.IsNullOrWhiteSpace(descFopPath) && string.IsNullOrWhiteSpace(resolvedFopStr))
                {
                    resolvedFopStr = descFopPath;
                }
                foreach (var dw in descFopWarns)
                {
                    warnings.Add($"[{dw.Code}] {dw.Message}");
                }
                if (fopDescDoc == null)
                {
                    warnings.Add("[DESCRIPTION_SYNC_SKIPPED_NO_FOP] update_descriptions is enabled, but no Shared Parameter File was provided or resolved; DESCRIPTION fields left unchanged.");
                }
            }

            // Build secondary cache targets (only for parameters whose name actually changes)
            var secondaryTargets = new List<SecondaryCacheTarget>();
            var secondaryOptions = new SecondaryCacheOptions
            {
                UpdateScheduleHeaders = effUpdateSchedules,
                UpdateTagLabelPreviews = effUpdateTagPreviews
            };
            if (secondaryOptions.IsEnabled)
            {
                foreach (var entry in effectiveMappings)
                {
                    bool allowNameEdit = !string.IsNullOrEmpty(entry.NewName) &&
                                         (options.PatchVariableLengthNames ||
                                          options.PatchSameLengthNames ||
                                          entry.PatchName ||
                                          entry.IsRenameOnly);
                    if (!allowNameEdit || !entry.ElementId.HasValue || entry.ElementId.Value <= 0 ||
                        string.IsNullOrEmpty(entry.OldName) || string.IsNullOrEmpty(entry.NewName) ||
                        string.Equals(entry.OldName, entry.NewName, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    secondaryTargets.Add(new SecondaryCacheTarget
                    {
                        ElementId = checked((ulong)entry.ElementId.Value),
                        OldGuid = entry.OldGuid,
                        NewGuid = entry.NewGuid,
                        OldName = entry.OldName!,
                        NewName = entry.NewName!
                    });
                }
            }

            // Determine streams that could be touched (GUID hits OR Partitions/* containing target ElementIds for secondary caches)
            var touchedStreamSet = new HashSet<string>(
                scanHits.Where(h => effOldSet.Contains(h.Guid)).Select(h => h.StreamPath),
                StringComparer.Ordinal);

            if (secondaryOptions.IsEnabled && secondaryTargets.Count > 0)
            {
                foreach (string sp in scanPaths)
                {
                    if (sp.StartsWith("Partitions/", StringComparison.Ordinal))
                    {
                        touchedStreamSet.Add(sp);
                    }
                }
            }

            var orderedTouchedStreams = scanPaths.Where(sp => touchedStreamSet.Contains(sp)).ToList();

            // Step 3: Collect and apply atomic replacements per touched stream
            var replacements = new List<ReplacementRecord>();
            var modifiedStreamNames = new List<string>();
            int envelopesUpdatedTotal = 0;
            var expectedChunkUncompSz = new Dictionary<(string StreamPath, int ChunkIdx), uint>();
            var modifiedChunksByStream = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
            var preExistingInvalidAdlerEids = new Dictionary<(string StreamPath, int GroupStartChunkIdx), HashSet<ulong>>();
            var secondaryCounters = new SecondaryCacheCounters();
            int descriptionsUpdatedTotal = 0;
            int descriptionsSkippedEmptyGuard = 0;
            var expectedDescByKey = new Dictionary<(string NewGuid, string StreamPath, int? ChunkIdx, long? Eid), string>();

            var countsByMapping = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            var effectiveByOldGuid = new Dictionary<string, MappingEntry>(StringComparer.Ordinal);
            var precomputedTargets = new Dictionary<string, (byte[] OldBle, byte[] NewBle, byte[] NewRls, byte[] NewHex32Utf16Le, bool AllowNameEdit)>(StringComparer.Ordinal);
            foreach (var e in effectiveMappings)
            {
                effectiveByOldGuid[e.OldGuid] = e;
                bool allowName = !string.IsNullOrEmpty(e.NewName) &&
                                 (options.PatchVariableLengthNames ||
                                  options.PatchSameLengthNames ||
                                  e.PatchName ||
                                  e.IsRenameOnly);
                string newHex32 = System.Guid.Parse(e.NewGuid).ToString("N").ToLowerInvariant();
                precomputedTargets[e.OldGuid] = (
                    GuidBinaryUtils.GuidToBytesLe(e.OldGuid),
                    GuidBinaryUtils.GuidToBytesLe(e.NewGuid),
                    GuidBinaryUtils.GuidToRevitLocalSharedUtf16Le(e.NewGuid),
                    Encoding.Unicode.GetBytes(newHex32),
                    allowName);

                countsByMapping[e.OldGuid] = new Dictionary<string, int>(StringComparer.Ordinal)
                {
                    ["bytes_le"] = 0,
                    ["revit_local_shared_utf16le"] = 0,
                    ["revit_external_utf16le"] = 0,
                    ["same_length_name_utf16le"] = 0,
                    ["variable_length_name_utf16le"] = 0,
                    [DescriptionPatcher.RepDescriptionUtf16] = 0,
                    [SecondaryCachePatcher.RepScheduleFieldHeading] = 0,
                    [SecondaryCachePatcher.RepScheduleCombinedSampleValue] = 0,
                    [SecondaryCachePatcher.RepScheduleCombinedParamName] = 0,
                    [SecondaryCachePatcher.RepScheduleTableCell] = 0,
                    [SecondaryCachePatcher.RepTagLabelParam] = 0,
                    [SecondaryCachePatcher.RepTagLabelDisplay] = 0,
                    [SecondaryCachePatcher.RepTagLabelRtf] = 0
                };
            }

            var oldScanner = new MultiPatternGuidScanner(effectiveMappings.Select(e => e.OldGuid), scanRls, scanExt);

            byte[]? ApplyAtomicToBuffer(
                string sp,
                int? chunkIdx,
                uint? chunkFlags,
                byte[] origBuf,
                ParsedChunkEnvelopes? preParsedEnvelopes = null)
            {
                var edits = new List<BufferEdit>();
                var envelopes = new Dictionary<int, ElementEnvelope>();

                List<GuidScanMatch> bufHits = oldScanner.ScanBuffer(origBuf);
                for (int hIdx = 0; hIdx < bufHits.Count; hIdx++)
                {
                    GuidScanMatch hit = bufHits[hIdx];
                    MappingEntry entry = effectiveByOldGuid[hit.Guid];
                    var pre = precomputedTargets[hit.Guid];
                    bool isRenameOnly = entry.IsRenameOnly;

                    if (hit.Representation == "bytes_le")
                    {
                        int off = hit.Offset;
                        if (!isRenameOnly)
                        {
                            edits.Add(new BufferEdit
                            {
                                Start = off,
                                End = off + pre.OldBle.Length,
                                OldBytes = pre.OldBle,
                                NewBytes = pre.NewBle,
                                Representation = "bytes_le",
                                OldGuid = entry.OldGuid,
                                NewGuid = entry.NewGuid
                            });
                        }

                        NameSlot? slot = NamePatcher.LocateSharedParamName(
                            origBuf,
                            off,
                            expectedOldName: entry.OldName,
                            guidNorm: entry.OldGuid,
                            revitYear: revitYear);
                        if (slot != null)
                        {
                            ElementEnvelope? env = ElementEnvelopeCodec.LocateEnclosingEnvelope(
                                origBuf, off, slot.AfterRlsOffset, revitYear: revitYear);
                            if (env != null)
                            {
                                envelopes[env.EnvStart] = env;
                            }
                            if (effUpdateDescriptions &&
                                fopDescDoc != null &&
                                env != null &&
                                fopDescDoc.ByGuid.TryGetValue(entry.NewGuid, out var fopDescParam))
                            {
                                string targetDesc = fopDescParam.Description ?? string.Empty;
                                DescriptionSlot? descSlot = DescriptionPatcher.LocateSharedParamDescription(origBuf, env, off, revitYear: revitYear);
                                if (descSlot == null)
                                {
                                    warnings.Add($"[DESCRIPTION_SLOT_NOT_FOUND] Could not structurally anchor DESCRIPTION slot for {entry.NewGuid} (eid={env.ElementId}) in {sp}; left unchanged.");
                                }
                                else if (!options.OverwriteEmptyDescriptions && targetDesc.Length == 0 && descSlot.CurrentDescription.Length > 0)
                                {
                                    descriptionsSkippedEmptyGuard++;
                                    warnings.Add($"[DESCRIPTION_EMPTY_GUARD] Kept existing description for '{entry.NewName ?? entry.OldName}' ({entry.NewGuid}) because Shared Parameter File DESCRIPTION is empty (pass --overwrite-empty-descriptions to wipe).");
                                }
                                else
                                {
                                    BufferEdit? descEdit = DescriptionPatcher.BuildDescriptionEdit(
                                        descSlot,
                                        targetDesc,
                                        entry.OldGuid,
                                        entry.NewGuid,
                                        overwriteWithEmpty: options.OverwriteEmptyDescriptions);
                                    if (descEdit != null)
                                    {
                                        edits.Add(descEdit);
                                        descriptionsUpdatedTotal++;
                                        expectedDescByKey[(entry.NewGuid, sp, chunkIdx, (long)env.ElementId)] = targetDesc;
                                    }
                                }
                            }
                            if (pre.AllowNameEdit && !string.IsNullOrEmpty(entry.NewName))
                            {
                                BufferEdit? nameEd = NamePatcher.BuildNameEdit(slot, entry.NewName!, entry.OldGuid, entry.NewGuid);
                                if (nameEd != null)
                                {
                                    if (nameEd.Representation == "variable_length_name_utf16le" &&
                                        !options.PatchVariableLengthNames)
                                    {
                                        continue;
                                    }
                                    edits.Add(nameEd);
                                }
                            }
                        }
                    }
                    else if (!isRenameOnly)
                    {
                        byte[] oldUri = new byte[hit.LengthBytes];
                        Buffer.BlockCopy(origBuf, hit.Offset, oldUri, 0, hit.LengthBytes);
                        byte[] newUri = hit.Representation == "revit_external_utf16le"
                            ? BuildExternalUriReplacement(oldUri, pre.NewHex32Utf16Le)
                            : pre.NewRls;
                        edits.Add(new BufferEdit
                        {
                            Start = hit.Offset,
                            End = hit.Offset + hit.LengthBytes,
                            OldBytes = oldUri,
                            NewBytes = newUri,
                            Representation = hit.Representation,
                            OldGuid = entry.OldGuid,
                            NewGuid = entry.NewGuid
                        });
                    }
                }

                // Secondary cache patching inside Partitions/* chunks
                if (secondaryOptions.IsEnabled &&
                    secondaryTargets.Count > 0 &&
                    sp.StartsWith("Partitions/", StringComparison.Ordinal) &&
                    chunkFlags == 0x66u)
                {
                    if (preParsedEnvelopes == null)
                    {
                        ElementEnvelopeCodec.TryParseChunk(origBuf, out preParsedEnvelopes, revitYear);
                    }
                    if (preParsedEnvelopes != null)
                    {
                        for (int eIdx = 0; eIdx < preParsedEnvelopes.Envelopes.Count; eIdx++)
                        {
                            ElementEnvelope env = preParsedEnvelopes.Envelopes[eIdx];
                            int beforeEnvEdits = edits.Count;
                            SecondaryCachePatcher.CollectEditsForEnvelope(
                                origBuf,
                                env,
                                secondaryTargets,
                                secondaryOptions,
                                edits,
                                secondaryCounters,
                                revitYear);
                            if (edits.Count > beforeEnvEdits)
                            {
                                envelopes[env.EnvStart] = env;
                            }
                        }
                    }
                }

                if (edits.Count == 0)
                {
                    return null;
                }

                // Register enclosing ElementEnvelope for EVERY edit inside a Partitions/* 0x66 buffer
                // (covers non-SharedParameterElement records, UTF-16LE URI edits, and multi-chunk elements).
                if (sp.StartsWith("Partitions/", StringComparison.Ordinal) && chunkFlags == 0x66u)
                {
                    if (preParsedEnvelopes == null)
                    {
                        ElementEnvelopeCodec.TryParseChunk(origBuf, out preParsedEnvelopes, revitYear);
                    }
                    if (preParsedEnvelopes == null)
                    {
                        throw new PatcherException(
                            $"Cannot safely update ElementEnvelope Adler-32 checksums in '{sp}' chunk={chunkIdx}: 0x66 envelope framing could not be parsed cleanly.");
                    }

                    for (int edIdx = 0; edIdx < edits.Count; edIdx++)
                    {
                        BufferEdit ed = edits[edIdx];
                        ElementEnvelope? env = ElementEnvelopeCodec.FindEnclosingEnvelope(
                            preParsedEnvelopes, ed.Start, ed.End, out bool crossesBoundary);
                        if (crossesBoundary)
                        {
                            throw new PatcherException(
                                $"BufferEdit [{ed.Start}..{ed.End}] ({ed.Representation}) in '{sp}' chunk={chunkIdx} intersects an ElementEnvelope header/footer or deleted stub.");
                        }
                        if (env == null)
                        {
                            throw new PatcherException(
                                $"BufferEdit [{ed.Start}..{ed.End}] ({ed.Representation}) in '{sp}' chunk={chunkIdx} lies outside all parsed 0x66 ElementEnvelopes.");
                        }
                        envelopes[env.EnvStart] = env;
                    }

                    if (chunkIdx.HasValue)
                    {
                        RecordPreExistingInvalidAdlerEids(preParsedEnvelopes, sp, chunkIdx.Value, preExistingInvalidAdlerEids);
                    }
                }

                BufferPatchResult patchRes;
                try
                {
                    patchRes = NamePatcher.ApplyEditsWithEnvelopes(origBuf, edits, envelopes);
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is InvalidDataException)
                {
                    throw new PatcherException($"Patch assembly error in '{sp}' chunk={chunkIdx}: {ex.Message}", ex);
                }

                if (!options.PatchVariableLengthNames &&
                    !secondaryOptions.IsEnabled &&
                    !effUpdateDescriptions &&
                    patchRes.Data.Length != origBuf.Length)
                {
                    throw new PatcherException($"Invariant violation: byte length changed in '{sp}' chunk={chunkIdx}");
                }

                envelopesUpdatedTotal += patchRes.EnvelopesUpdated;
                foreach (var ed in patchRes.AppliedEdits)
                {
                    replacements.Add(new ReplacementRecord
                    {
                        StreamPath = sp,
                        ChunkIndex = chunkIdx,
                        Offset = ed.Start,
                        Representation = ed.Representation,
                        OldGuid = ed.OldGuid,
                        NewGuid = ed.NewGuid,
                        LengthBytes = ed.NewBytes.Length
                    });
                    if (countsByMapping.TryGetValue(ed.OldGuid, out var repCounts))
                    {
                        repCounts[ed.Representation] = repCounts.TryGetValue(ed.Representation, out int cur) ? cur + 1 : 1;
                    }
                }

                return patchRes.Data;
            }

            var encodedModified = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            long totalPatchBytes = Math.Max(1L, orderedTouchedStreams.Sum(sp => Math.Max(1L, streamSizeMap.TryGetValue(sp, out long sz) ? sz : 1L)));
            long processedPatchBytes = 0;

            for (int idx = 0; idx < orderedTouchedStreams.Count; idx++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sp = orderedTouchedStreams[idx];
                long spBytes = Math.Max(1L, streamSizeMap.TryGetValue(sp, out long sz) ? sz : 1L);
                double patchStartPct = 50.0 + 28.0 * processedPatchBytes / totalPatchBytes;
                double patchSpanPct = 28.0 * spBytes / totalPatchBytes;

                if (!cachedDecoded.TryGetValue(sp, out var dec))
                {
                    progress?.Report(new PatchProgress
                    {
                        Stage = "Patching",
                        CurrentStep = idx + 1,
                        TotalSteps = orderedTouchedStreams.Count,
                        FilePercent = patchStartPct,
                        Message = $"[{idx + 1}/{orderedTouchedStreams.Count}] Re-decoding {sp} for patch..."
                    });
                    dec = RevitStreamCodec.DecodeStream(sp, OleStreamManager.ReadStream(fullSrc, sp));
                }
                else
                {
                    cachedDecoded.Remove(sp);
                }

                bool streamTouched = false;
                if (dec.Chunks.Count > 0)
                {
                    int chunkStep = Math.Max(1, dec.Chunks.Count / 10);
                    int nextReportBucket = 1;
                    int c = 0;
                    while (c < dec.Chunks.Count)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        StreamChunk chunk = dec.Chunks[c];

                        if (dec.Mode == "revit_partition" && chunk.Flags == 0x66u)
                        {
                            ElementEnvelopeCodec.TryRead0x66GroupAt(dec.Chunks, c, revitYear, out var group);
                            if (group.IsMultiChunk && group.ParsedCleanly)
                            {
                                byte[]? patched = ApplyAtomicToBuffer(sp, chunk.Index, 0x66u, group.CombinedPayload, group.Parsed);
                                if (patched != null)
                                {
                                    byte[][] slices = ElementEnvelopeCodec.SplitMultiChunkPayload(patched, group.OriginalChunkLengths);
                                    for (int k = 0; k < slices.Length; k++)
                                    {
                                        StreamChunk subChunk = dec.Chunks[c + k];
                                        dec.ReplaceChunkPayload(subChunk.Index, slices[k]);
                                        if (subChunk.UncompSz.HasValue)
                                        {
                                            long newU = (long)subChunk.UncompSz.Value + (slices[k].Length - subChunk.OrigPayloadLen);
                                            expectedChunkUncompSz[(sp, subChunk.Index)] = checked((uint)Math.Max(0L, newU));
                                        }
                                        MarkModifiedChunk(modifiedChunksByStream, sp, subChunk.Index);
                                    }
                                    streamTouched = true;
                                }
                                c = group.EndChunkListIndexInclusive + 1;
                            }
                            else
                            {
                                byte[]? patched = ApplyAtomicToBuffer(
                                    sp,
                                    chunk.Index,
                                    chunk.Flags,
                                    chunk.Payload,
                                    group.ParsedCleanly ? group.Parsed : null);
                                if (patched != null)
                                {
                                    dec.ReplaceChunkPayload(chunk.Index, patched);
                                    if (chunk.UncompSz.HasValue)
                                    {
                                        long newU = (long)chunk.UncompSz.Value + (patched.Length - chunk.OrigPayloadLen);
                                        expectedChunkUncompSz[(sp, chunk.Index)] = checked((uint)Math.Max(0L, newU));
                                    }
                                    MarkModifiedChunk(modifiedChunksByStream, sp, chunk.Index);
                                    streamTouched = true;
                                }
                                c++;
                            }
                        }
                        else
                        {
                            byte[]? patched = ApplyAtomicToBuffer(sp, chunk.Index, chunk.Flags, chunk.Payload);
                            if (patched != null)
                            {
                                dec.ReplaceChunkPayload(chunk.Index, patched);
                                if (dec.Mode == "revit_partition" && chunk.UncompSz.HasValue)
                                {
                                    long newU = (long)chunk.UncompSz.Value + (patched.Length - chunk.OrigPayloadLen);
                                    expectedChunkUncompSz[(sp, chunk.Index)] = checked((uint)Math.Max(0L, newU));
                                }
                                MarkModifiedChunk(modifiedChunksByStream, sp, chunk.Index);
                                streamTouched = true;
                            }
                            c++;
                        }

                        if (spBytes > LargeStreamThresholdBytes && (c >= nextReportBucket * chunkStep || c >= dec.Chunks.Count))
                        {
                            while (nextReportBucket * chunkStep <= c) nextReportBucket++;
                            progress?.Report(new PatchProgress
                            {
                                Stage = "Patching",
                                CurrentStep = idx + 1,
                                TotalSteps = orderedTouchedStreams.Count,
                                FilePercent = patchStartPct + patchSpanPct * (0.5 * c / dec.Chunks.Count),
                                Message = $"[{idx + 1}/{orderedTouchedStreams.Count}] Patching {sp} (chunk {c}/{dec.Chunks.Count})..."
                            });
                        }
                    }
                }
                else
                {
                    byte[]? patched = ApplyAtomicToBuffer(sp, null, null, dec.GetConcatenatedPayload());
                    if (patched != null)
                    {
                        dec.ReplaceRawPayload(patched);
                        streamTouched = true;
                    }
                }

                if (streamTouched)
                {
                    modifiedStreamNames.Add(sp);
                    if (!options.DryRun)
                    {
                        progress?.Report(new PatchProgress
                        {
                            Stage = "Patching",
                            CurrentStep = idx + 1,
                            TotalSteps = orderedTouchedStreams.Count,
                            FilePercent = patchStartPct + patchSpanPct * 0.55,
                            Message = $"Encoding & recomputing CRCIO ECC for {sp}..."
                        });
                        encodedModified[sp] = RevitStreamCodec.EncodeStream(dec, recompressAll: false);
                    }
                }

                processedPatchBytes += spBytes;
                progress?.Report(new PatchProgress
                {
                    Stage = "Patching",
                    CurrentStep = idx + 1,
                    TotalSteps = orderedTouchedStreams.Count,
                    FilePercent = 50.0 + 28.0 * processedPatchBytes / totalPatchBytes,
                    Message = $"[{idx + 1}/{orderedTouchedStreams.Count}] Patched {sp}."
                });
            }
            cachedDecoded.Clear();

            foreach (var secWarn in secondaryCounters.Warnings)
            {
                warnings.Add($"[SECONDARY_CACHE] {secWarn}");
            }

            // Step 4: Write modified streams atomically to .tmp + Step 5: Post-write verification before commit
            if (!options.DryRun)
            {
                string tempDst = BuildTempOutputPath(fullDst);
                try
                {
                    progress?.Report(new PatchProgress
                    {
                        Stage = "Writing",
                        CurrentStep = 0,
                        TotalSteps = 1,
                        FilePercent = 78.0,
                        Message = $"Writing {encodedModified.Count} modified stream(s) to {Path.GetFileName(fullDst)}..."
                    });
                    OleStreamManager.RewriteStreamsToCopy(fullSrc, tempDst, encodedModified);
                    encodedModified.Clear();
                    progress?.Report(new PatchProgress
                    {
                        Stage = "Writing",
                        CurrentStep = 1,
                        TotalSteps = 1,
                        FilePercent = 85.0,
                        Message = $"Written staged copy for {Path.GetFileName(fullDst)}."
                    });

                    VerifyPatchedOutput(
                        tempDst,
                        scanPaths,
                        modifiedStreamNames,
                        srcRawSha256,
                        srcHadEcc,
                        srcHadChunks,
                        expectedChunkUncompSz,
                        modifiedChunksByStream,
                        preExistingInvalidAdlerEids,
                        perStreamScanCounts,
                        scanCounts,
                        effectiveMappings,
                        countsByMapping,
                        partitionRecords,
                        expectedDescByKey,
                        revitYear,
                        progress,
                        cancellationToken);

                    CommitTempFileAtomically(tempDst, fullDst);
                }
                catch
                {
                    TryDeleteFileQuietly(tempDst);
                    throw;
                }
            }
            else
            {
                progress?.Report(new PatchProgress
                {
                    Stage = "Verifying",
                    CurrentStep = 1,
                    TotalSteps = 1,
                    FilePercent = 100.0,
                    Message = $"Dry-run completed for {Path.GetFileName(fullSrc)}."
                });
            }

            sw.Stop();
            return new PatchReport
            {
                SrcRvt = srcRvt,
                DstRvt = options.DryRun ? fullDst : dstRvt,
                DryRun = options.DryRun,
                AllowWorkshared = options.AllowWorkshared,
                IsWorkshared = isWorkshared,
                WorksharingStatus = worksharingStatus,
                RevitVersion = revitVersion,
                ProfileSource = activeProfile != null
                    ? activeProfile.Source.ToString()
                    : (revitYear.HasValue && revitYear.Value > RevitVersionProfileRegistry.MaxBuiltInRevitYear
                        ? "Uncalibrated"
                        : RevitProfileSource.BuiltIn.ToString()),
                Warnings = warnings,
                ScannedStreams = scanPaths.Count,
                ModifiedStreams = modifiedStreamNames,
                TotalReplacements = replacements.Count,
                Replacements = replacements,
                CountsByMapping = countsByMapping,
                Verified = !options.DryRun,
                SkippedMissing = skippedMissingList,
                SkippedIncompatible = skippedIncompatList,
                GuardUsed = useGuard,
                FopPath = resolvedFopStr,
                ManualMigrationOut = options.ManualMigrationOut,
                EnvelopesUpdated = envelopesUpdatedTotal,
                UpdateScheduleHeaders = effUpdateSchedules,
                UpdateTagLabelPreviews = effUpdateTagPreviews,
                UpdateDescriptions = effUpdateDescriptions,
                DescriptionsUpdated = descriptionsUpdatedTotal,
                DescriptionsSkippedEmptyGuard = descriptionsSkippedEmptyGuard,
                SecondaryCaches = secondaryCounters,
                DurationMs = sw.ElapsedMilliseconds
            };
        }

        /// <summary>
        /// Scenario 4: Synchronize SharedParameterElement DESCRIPTION fields directly from a target FOP (.txt)
        /// without requiring a mapping.json file. Matches strictly by active GUID, verifies type compatibility,
        /// leaves Global/Latest bit-for-bit untouched, and performs full post-write verification.
        /// </summary>
        public static DescriptionSyncReport SyncDescriptionsFromFop(
            string srcRvt,
            string dstRvt,
            string fopPath,
            DescriptionSyncOptions? options = null,
            IProgress<PatchProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(srcRvt)) throw new ArgumentException("Source RVT path must not be empty.", nameof(srcRvt));
            if (string.IsNullOrWhiteSpace(fopPath)) throw new ArgumentException("Shared Parameter File path must not be empty.", nameof(fopPath));

            var sw = Stopwatch.StartNew();
            options ??= new DescriptionSyncOptions();

            string fullSrc = Path.GetFullPath(srcRvt);
            string fullFop = Path.GetFullPath(fopPath);
            string fullDst = string.IsNullOrWhiteSpace(dstRvt) ? fullSrc + ".dryrun" : Path.GetFullPath(dstRvt);

            if (!File.Exists(fullSrc)) throw new FileNotFoundException($"Source RVT file not found: {fullSrc}", fullSrc);
            if (!File.Exists(fullFop)) throw new FileNotFoundException($"Shared Parameter File not found: {fullFop}", fullFop);
            if (!options.DryRun && string.Equals(fullSrc, fullDst, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Refusing in-place mutation: source and destination resolve to {fullSrc}");
            }

            progress?.Report(new PatchProgress { Stage = "Inspecting", CurrentStep = 0, TotalSteps = 1, FilePercent = 0.0, Message = $"Inspecting {Path.GetFileName(fullSrc)} & Shared Parameter File..." });
            FopDocument fopDoc = FopParser.ParseFile(fullFop);
            OleContainerSummary summary = OleStreamManager.InspectContainer(fullSrc);
            progress?.Report(new PatchProgress { Stage = "Inspecting", CurrentStep = 1, TotalSteps = 1, FilePercent = 5.0, Message = $"Inspected {Path.GetFileName(fullSrc)}." });
            bool? isWorkshared = summary.BasicFileInfo?.IsWorkshared;
            string? worksharingStatus = summary.BasicFileInfo?.WorksharingStatus;
            string? revitVersion = summary.BasicFileInfo?.RevitVersion;
            int? revitYear = RvtParamBinaryInspector.ParseRevitYear(revitVersion);
            RevitVersionProfileRegistry.EnsureSupportedOrThrow(revitYear);

            var warnings = new List<string>(fopDoc.Warnings);
            if (isWorkshared == true)
            {
                if (!options.AllowWorkshared)
                {
                    throw new WorksharedModelException(
                        $"Model '{srcRvt}' is workshared ({worksharingStatus ?? "Enabled"}). " +
                        "Detach from Central first or pass --allow-workshared to proceed.");
                }
                warnings.Add("Model is workshared (--allow-workshared enabled). Ensure you detached from Central before editing.");
            }

            var allStreams = summary.Streams.Select(s => s.Path).ToList();
            var targetStreamFilter = options.TargetStreams != null
                ? new HashSet<string>(options.TargetStreams, StringComparer.Ordinal)
                : null;

            string? glShaBefore = null;
            byte[] globalLatestPayload = Array.Empty<byte>();
            var srcPartitionSha = new Dictionary<string, string>(StringComparer.Ordinal);
            var srcHadEcc = new Dictionary<string, bool>(StringComparer.Ordinal);
            var cachedPartitions = new Dictionary<string, DecodedStream>(StringComparer.Ordinal);
            long cachedBytes = 0;

            var activeRecords = new List<BinarySharedParamRecord>();

            if (allStreams.Contains("Global/Latest", StringComparer.Ordinal))
            {
                byte[] glRaw = OleStreamManager.ReadStream(fullSrc, "Global/Latest");
                glShaBefore = RevitStreamCodec.ComputeSha256Hex(glRaw);
                globalLatestPayload = RevitStreamCodec.DecodeStream("Global/Latest", glRaw).GetConcatenatedPayload();
            }
            else
            {
                warnings.Add("Global/Latest stream not present; cannot confirm active parameter status.");
            }

            var partPaths = allStreams
                .Where(sp => sp.StartsWith("Partitions/", StringComparison.Ordinal) &&
                             (targetStreamFilter == null || targetStreamFilter.Contains(sp)))
                .ToList();

            var partSizeMap = summary.Streams.ToDictionary(s => s.Path, s => s.Size, StringComparer.Ordinal);
            long totalPartBytes = Math.Max(1L, partPaths.Sum(p => Math.Max(1L, partSizeMap.TryGetValue(p, out long sz) ? sz : 1L)));
            long processedPartBytes = 0;

            int pIdx = 0;
            OleStreamManager.ForEachStreamReadOnly(fullSrc, partPaths, (sp, rawBytes) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                pIdx++;
                long spBytes = Math.Max(1L, partSizeMap.TryGetValue(sp, out long sz) ? sz : rawBytes.Length);
                progress?.Report(new PatchProgress
                {
                    Stage = "Scanning",
                    CurrentStep = pIdx,
                    TotalSteps = partPaths.Count,
                    FilePercent = 5.0 + 50.0 * processedPartBytes / totalPartBytes,
                    Message = $"[{pIdx}/{partPaths.Count}] Scanning {sp} for SharedParameterElement descriptions..."
                });

                srcPartitionSha[sp] = RevitStreamCodec.ComputeSha256Hex(rawBytes);
                DecodedStream dec = RevitStreamCodec.DecodeStream(sp, rawBytes);
                srcHadEcc[sp] = dec.HadEcc;

                var streamRecs = new List<BinarySharedParamRecord>();
                if (dec.Chunks.Count > 0)
                {
                    for (int c = 0; c < dec.Chunks.Count; c++)
                    {
                        streamRecs.AddRange(RvtParamBinaryInspector.ExtractRecordsFromBuffer(
                            dec.Chunks[c].Payload, sp, dec.Chunks[c].Index, globalLatestPayload, revitYear));
                    }
                }
                else
                {
                    streamRecs.AddRange(RvtParamBinaryInspector.ExtractRecordsFromBuffer(
                        dec.GetConcatenatedPayload(), sp, null, globalLatestPayload, revitYear));
                }

                bool hasActive = false;
                foreach (var rec in streamRecs)
                {
                    if (rec.IsActiveInGlobalLatest)
                    {
                        activeRecords.Add(rec);
                        hasActive = true;
                    }
                }

                if (hasActive)
                {
                    long payloadSz = dec.Chunks.Count > 0 ? dec.Chunks.Sum(c => (long)c.Payload.Length) : dec.RawSize;
                    if (cachedBytes + payloadSz <= MaxCachedPayloadBytes)
                    {
                        cachedPartitions[sp] = dec;
                        cachedBytes += payloadSz;
                    }
                }
                processedPartBytes += spBytes;
                progress?.Report(new PatchProgress
                {
                    Stage = "Scanning",
                    CurrentStep = pIdx,
                    TotalSteps = partPaths.Count,
                    FilePercent = 5.0 + 50.0 * processedPartBytes / totalPartBytes,
                    Message = $"[{pIdx}/{partPaths.Count}] Scanned {sp}."
                });
            });

            var items = new List<DescriptionSyncItem>();
            var targetsByStream = new Dictionary<string, List<(BinarySharedParamRecord Rec, string TargetDesc)>>(StringComparer.Ordinal);
            int noChangeCount = 0;
            int skippedEmptyGuard = 0;
            int skippedIncompatible = 0;
            int notInFopCount = 0;

            foreach (var rec in activeRecords)
            {
                if (!fopDoc.ByGuid.TryGetValue(rec.Guid, out var fopParam))
                {
                    notInFopCount++;
                    items.Add(new DescriptionSyncItem
                    {
                        ElementId = rec.ElementId,
                        Guid = rec.Guid,
                        Name = rec.Name,
                        OldDescription = rec.Description,
                        NewDescription = rec.Description,
                        StreamPath = rec.StreamPath,
                        Action = "NOT_IN_FOP"
                    });
                    continue;
                }

                string fopSt = FopDataTypeCatalog.ResolveFopStorageType(fopParam.DataType);
                string fopDtUpper = fopParam.DataType.Trim().ToUpperInvariant();
                var (code, reason) = FopGuard.CheckTypeCompatibility(
                    rec,
                    fopParam,
                    rec.Name,
                    rec.Guid,
                    rec.Guid,
                    $"{rec.FopDataType} ({rec.StorageType})",
                    $"{fopParam.DataType} ({fopSt})",
                    fopSt,
                    fopDtUpper);

                if (code != null)
                {
                    skippedIncompatible++;
                    warnings.Add($"[{code}] Skipped '{rec.Name}' ({rec.Guid}): {reason}");
                    items.Add(new DescriptionSyncItem
                    {
                        ElementId = rec.ElementId,
                        Guid = rec.Guid,
                        Name = rec.Name,
                        OldDescription = rec.Description,
                        NewDescription = rec.Description,
                        StreamPath = rec.StreamPath,
                        Action = "SKIPPED_INCOMPATIBLE",
                        Reason = reason
                    });
                    continue;
                }

                string targetDesc = fopParam.Description ?? string.Empty;
                if (string.Equals(rec.Description, targetDesc, StringComparison.Ordinal))
                {
                    noChangeCount++;
                    items.Add(new DescriptionSyncItem
                    {
                        ElementId = rec.ElementId,
                        Guid = rec.Guid,
                        Name = rec.Name,
                        OldDescription = rec.Description,
                        NewDescription = targetDesc,
                        StreamPath = rec.StreamPath,
                        Action = "NO_CHANGE"
                    });
                    continue;
                }

                if (targetDesc.Length == 0 && rec.Description.Length > 0 && !options.OverwriteWithEmpty)
                {
                    skippedEmptyGuard++;
                    string msg = $"Kept non-empty RVT description for '{rec.Name}' ({rec.Guid}) because target Shared Parameter File DESCRIPTION is empty (use --overwrite-empty-descriptions to wipe).";
                    warnings.Add($"[DESCRIPTION_EMPTY_GUARD] {msg}");
                    items.Add(new DescriptionSyncItem
                    {
                        ElementId = rec.ElementId,
                        Guid = rec.Guid,
                        Name = rec.Name,
                        OldDescription = rec.Description,
                        NewDescription = rec.Description,
                        StreamPath = rec.StreamPath,
                        Action = "SKIPPED_EMPTY_GUARD",
                        Reason = msg
                    });
                    continue;
                }

                if (!targetsByStream.TryGetValue(rec.StreamPath, out var list))
                {
                    list = new List<(BinarySharedParamRecord, string)>();
                    targetsByStream[rec.StreamPath] = list;
                }
                list.Add((rec, targetDesc));
            }

            if (targetsByStream.Count == 0)
            {
                cachedPartitions.Clear();
                if (!options.DryRun)
                {
                    string tempDst = BuildTempOutputPath(fullDst);
                    try
                    {
                        File.Copy(fullSrc, tempDst, overwrite: true);
                        CommitTempFileAtomically(tempDst, fullDst);
                    }
                    catch
                    {
                        TryDeleteFileQuietly(tempDst);
                        throw;
                    }
                }
                sw.Stop();
                return new DescriptionSyncReport
                {
                    Status = "NO_CHANGES",
                    SrcRvt = srcRvt,
                    DstRvt = options.DryRun ? fullDst : dstRvt,
                    FopPath = fopPath,
                    DryRun = options.DryRun,
                    AllowWorkshared = options.AllowWorkshared,
                    OverwriteWithEmpty = options.OverwriteWithEmpty,
                    IsWorkshared = isWorkshared,
                    RevitVersion = revitVersion,
                    ActiveParamsCount = activeRecords.Count,
                    UpdatedCount = 0,
                    NoChangeCount = noChangeCount,
                    SkippedEmptyGuardCount = skippedEmptyGuard,
                    SkippedIncompatibleCount = skippedIncompatible,
                    NotInFopCount = notInFopCount,
                    EnvelopesUpdated = 0,
                    ModifiedStreams = new List<string>(),
                    GlobalLatestSha256Before = glShaBefore,
                    GlobalLatestSha256After = glShaBefore,
                    Verified = !options.DryRun,
                    DurationMs = sw.ElapsedMilliseconds,
                    Warnings = warnings,
                    Items = items
                };
            }

            int updatedCount = 0;
            int envelopesUpdated = 0;
            var modifiedStreams = new List<string>();
            var encodedModified = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var expectedChunkUncompSz = new Dictionary<(string StreamPath, int ChunkIdx), uint>();
            var modifiedChunksByStream = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
            var preExistingInvalidAdlerEids = new Dictionary<(string StreamPath, int GroupStartChunkIdx), HashSet<ulong>>();
            var expectedPostTargets = new List<(BinarySharedParamRecord Rec, string TargetDesc)>();

            var orderedTargetStreams = partPaths.Where(sp => targetsByStream.ContainsKey(sp)).ToList();
            long totalDescPatchBytes = Math.Max(1L, orderedTargetStreams.Sum(sp => Math.Max(1L, partSizeMap.TryGetValue(sp, out long sz) ? sz : 1L)));
            long processedDescPatchBytes = 0;

            for (int i = 0; i < orderedTargetStreams.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sp = orderedTargetStreams[i];
                long spBytes = Math.Max(1L, partSizeMap.TryGetValue(sp, out long sz) ? sz : 1L);
                if (!cachedPartitions.TryGetValue(sp, out var dec))
                {
                    dec = RevitStreamCodec.DecodeStream(sp, OleStreamManager.ReadStream(fullSrc, sp));
                }
                else
                {
                    cachedPartitions.Remove(sp);
                }

                var streamTargets = targetsByStream[sp];
                bool streamTouched = false;

                var byChunk = streamTargets.GroupBy(t => t.Rec.ChunkIndex);
                foreach (var grp in byChunk)
                {
                    byte[] origBuf = grp.Key.HasValue
                        ? dec.Chunks[grp.Key.Value].Payload
                        : dec.GetConcatenatedPayload();

                    var edits = new List<BufferEdit>();
                    var envs = new Dictionary<int, ElementEnvelope>();

                    var grpScanner = new MultiPatternGuidScanner(grp.Select(t => t.Rec.Guid), scanRls: false, scanExt: false);
                    var hitsByGuid = grpScanner.ScanBuffer(origBuf)
                        .GroupBy(h => h.Guid, StringComparer.Ordinal)
                        .ToDictionary(g => g.Key, g => g.Select(h => h.Offset).ToList(), StringComparer.Ordinal);

                    foreach (var (rec, targetDesc) in grp)
                    {
                        bool matchedHere = false;
                        if (hitsByGuid.TryGetValue(rec.Guid, out var guidOffsets))
                        {
                            foreach (int guidOff in guidOffsets)
                            {
                                NameSlot? nameSlot = NamePatcher.LocateSharedParamName(origBuf, guidOff, guidNorm: rec.Guid, revitYear: revitYear);
                                if (nameSlot == null) continue;
                                ElementEnvelope? env = ElementEnvelopeCodec.LocateEnclosingEnvelope(
                                    origBuf, guidOff, nameSlot.AfterRlsOffset, revitYear: revitYear);
                            if (env == null) continue;
                            if (rec.ElementId.HasValue && (long)env.ElementId != rec.ElementId.Value) continue;

                            DescriptionSlot? descSlot = DescriptionPatcher.LocateSharedParamDescription(origBuf, env, guidOff, rec.ClassTag, revitYear);
                            if (descSlot == null)
                            {
                                throw new PatcherException(
                                    $"Could not anchor DESCRIPTION slot for '{rec.Name}' ({rec.Guid}, eid={rec.ElementId}) in {sp} ch={grp.Key}.");
                            }

                            BufferEdit? ed = DescriptionPatcher.BuildDescriptionEdit(
                                descSlot,
                                targetDesc,
                                rec.Guid,
                                rec.Guid,
                                overwriteWithEmpty: options.OverwriteWithEmpty);
                            if (ed != null)
                            {
                                edits.Add(ed);
                                envs[env.EnvStart] = env;
                                updatedCount++;
                                expectedPostTargets.Add((rec, targetDesc));
                                items.Add(new DescriptionSyncItem
                                {
                                    ElementId = rec.ElementId,
                                    Guid = rec.Guid,
                                    Name = rec.Name,
                                    OldDescription = rec.Description,
                                    NewDescription = targetDesc,
                                    StreamPath = sp,
                                    Action = "UPDATED"
                                });
                                matchedHere = true;
                            }
                            break;
                            }
                        }

                        if (!matchedHere)
                        {
                            throw new PatcherException(
                                $"Active SharedParameterElement '{rec.Name}' ({rec.Guid}) could not be localized for DESCRIPTION sync in {sp} ch={grp.Key}.");
                        }
                    }

                    if (edits.Count > 0)
                    {
                        if (grp.Key.HasValue)
                        {
                            StreamChunk preChunk = dec.Chunks[grp.Key.Value];
                            if (dec.Mode == "revit_partition" &&
                                preChunk.Flags == 0x66u &&
                                ElementEnvelopeCodec.TryParseChunk(origBuf, out var parsedPre, revitYear))
                            {
                                RecordPreExistingInvalidAdlerEids(parsedPre, sp, preChunk.Index, preExistingInvalidAdlerEids);
                            }
                        }

                        BufferPatchResult patchRes = NamePatcher.ApplyEditsWithEnvelopes(origBuf, edits, envs);
                        envelopesUpdated += patchRes.EnvelopesUpdated;
                        if (grp.Key.HasValue)
                        {
                            StreamChunk chunk = dec.Chunks[grp.Key.Value];
                            dec.ReplaceChunkPayload(chunk.Index, patchRes.Data);
                            if (dec.Mode == "revit_partition" && chunk.UncompSz.HasValue)
                            {
                                long newU = (long)chunk.UncompSz.Value + (patchRes.Data.Length - chunk.OrigPayloadLen);
                                expectedChunkUncompSz[(sp, chunk.Index)] = checked((uint)Math.Max(0L, newU));
                            }
                            MarkModifiedChunk(modifiedChunksByStream, sp, chunk.Index);
                        }
                        else
                        {
                            dec.ReplaceRawPayload(patchRes.Data);
                        }
                        streamTouched = true;
                    }
                }

                if (streamTouched)
                {
                    modifiedStreams.Add(sp);
                    if (!options.DryRun)
                    {
                        progress?.Report(new PatchProgress
                        {
                            Stage = "Patching",
                            CurrentStep = i + 1,
                            TotalSteps = orderedTargetStreams.Count,
                            FilePercent = 55.0 + 23.0 * (processedDescPatchBytes + spBytes * 0.5) / totalDescPatchBytes,
                            Message = $"Encoding & recomputing CRCIO ECC for {sp}..."
                        });
                        encodedModified[sp] = RevitStreamCodec.EncodeStream(dec, recompressAll: false);
                    }
                }

                processedDescPatchBytes += spBytes;
                progress?.Report(new PatchProgress
                {
                    Stage = "Patching",
                    CurrentStep = i + 1,
                    TotalSteps = orderedTargetStreams.Count,
                    FilePercent = 55.0 + 23.0 * processedDescPatchBytes / totalDescPatchBytes,
                    Message = $"[{i + 1}/{orderedTargetStreams.Count}] Patched {sp}."
                });
            }
            cachedPartitions.Clear();

            string? glShaAfter = glShaBefore;
            if (!options.DryRun)
            {
                string tempDst = BuildTempOutputPath(fullDst);
                try
                {
                    progress?.Report(new PatchProgress
                    {
                        Stage = "Writing",
                        CurrentStep = 0,
                        TotalSteps = 1,
                        FilePercent = 78.0,
                        Message = $"Writing {encodedModified.Count} modified partition(s) to {Path.GetFileName(fullDst)}..."
                    });
                    OleStreamManager.RewriteStreamsToCopy(fullSrc, tempDst, encodedModified);
                    encodedModified.Clear();

                    // Strict post-write verification against staged tempDst before atomic commit
                    progress?.Report(new PatchProgress
                    {
                        Stage = "Verifying",
                        CurrentStep = 0,
                        TotalSteps = 1,
                        FilePercent = 85.0,
                        Message = "Verifying Global/Latest immutability, ECC, Adler32, uncomp_sz and extracted DESCRIPTION values..."
                    });

                    if (glShaBefore != null)
                    {
                        byte[] dstGlRaw = OleStreamManager.ReadStream(tempDst, "Global/Latest");
                        glShaAfter = RevitStreamCodec.ComputeSha256Hex(dstGlRaw);
                        if (!string.Equals(glShaBefore, glShaAfter, StringComparison.Ordinal))
                        {
                            throw new VerificationException(
                                $"Global/Latest SHA-256 changed during SyncDescriptionsFromFop ({glShaBefore} -> {glShaAfter})!");
                        }
                    }

                    var modifiedSet = new HashSet<string>(modifiedStreams, StringComparer.Ordinal);
                    var postByKey = new Dictionary<(string Guid, string Stream, int? Chunk, long? Eid), BinarySharedParamRecord>();

                    OleStreamManager.ForEachStreamReadOnly(tempDst, partPaths, (sp, dstRaw) =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!modifiedSet.Contains(sp))
                        {
                            if (!string.Equals(RevitStreamCodec.ComputeSha256Hex(dstRaw), srcPartitionSha[sp], StringComparison.Ordinal))
                            {
                                throw new VerificationException($"Untouched partition '{sp}' raw SHA-256 mismatch in {tempDst}.");
                            }
                            return;
                        }

                        DecodedStream decOut = RevitStreamCodec.DecodeStream(sp, dstRaw);
                        if (srcHadEcc[sp] && !decOut.HadEcc)
                        {
                            throw new VerificationException($"Post-write ECC check failed on '{sp}'.");
                        }
                        if (decOut.Mode == "revit_partition")
                        {
                            foreach (var chOut in decOut.Chunks)
                            {
                                if (expectedChunkUncompSz.TryGetValue((sp, chOut.Index), out uint expU) && chOut.UncompSz != expU)
                                {
                                    throw new VerificationException($"Post-write uncomp_sz mismatch on '{sp}' ch={chOut.Index}: expected {expU}, got {chOut.UncompSz}");
                                }
                                foreach (var r in RvtParamBinaryInspector.ExtractRecordsFromBuffer(chOut.Payload, sp, chOut.Index, Array.Empty<byte>(), revitYear))
                                {
                                    postByKey[(r.Guid, sp, chOut.Index, r.ElementId)] = r;
                                }
                            }
                            modifiedChunksByStream.TryGetValue(sp, out var modChunks);
                            VerifyModified0x66Envelopes(sp, decOut, modChunks, preExistingInvalidAdlerEids, revitYear);
                        }
                        else
                        {
                            foreach (var r in RvtParamBinaryInspector.ExtractRecordsFromBuffer(decOut.GetConcatenatedPayload(), sp, null, Array.Empty<byte>(), revitYear))
                            {
                                postByKey[(r.Guid, sp, null, r.ElementId)] = r;
                            }
                        }
                    });

                    foreach (var (preRec, expDesc) in expectedPostTargets)
                    {
                        if (!postByKey.TryGetValue((preRec.Guid, preRec.StreamPath, preRec.ChunkIndex, preRec.ElementId), out var postRec))
                        {
                            throw new VerificationException(
                                $"Post-write verification missing parameter {preRec.Guid} (eid={preRec.ElementId}) in {preRec.StreamPath}.");
                        }
                        if (!string.Equals(postRec.Description, expDesc, StringComparison.Ordinal))
                        {
                            throw new VerificationException(
                                $"Post-write DESCRIPTION mismatch for {preRec.Guid}: expected '{expDesc}', got '{postRec.Description}'.");
                        }
                        if (!string.Equals(postRec.Name, preRec.Name, StringComparison.Ordinal) ||
                            !string.Equals(postRec.SpecForgeId, preRec.SpecForgeId, StringComparison.Ordinal))
                        {
                            throw new VerificationException(
                                $"Post-write integrity violation for {preRec.Guid}: Name or SpecForgeId changed unexpectedly.");
                        }
                    }

                    CommitTempFileAtomically(tempDst, fullDst);
                }
                catch
                {
                    TryDeleteFileQuietly(tempDst);
                    throw;
                }
            }

            progress?.Report(new PatchProgress
            {
                Stage = "Verifying",
                CurrentStep = 1,
                TotalSteps = 1,
                FilePercent = 100.0,
                Message = $"Completed description sync for {Path.GetFileName(fullSrc)}."
            });

            sw.Stop();
            return new DescriptionSyncReport
            {
                Status = options.DryRun ? "DRY_RUN_READY" : "UPDATED",
                SrcRvt = srcRvt,
                DstRvt = options.DryRun ? fullDst : dstRvt,
                FopPath = fopPath,
                DryRun = options.DryRun,
                AllowWorkshared = options.AllowWorkshared,
                OverwriteWithEmpty = options.OverwriteWithEmpty,
                IsWorkshared = isWorkshared,
                RevitVersion = revitVersion,
                ActiveParamsCount = activeRecords.Count,
                UpdatedCount = updatedCount,
                NoChangeCount = noChangeCount,
                SkippedEmptyGuardCount = skippedEmptyGuard,
                SkippedIncompatibleCount = skippedIncompatible,
                NotInFopCount = notInFopCount,
                EnvelopesUpdated = envelopesUpdated,
                ModifiedStreams = modifiedStreams,
                GlobalLatestSha256Before = glShaBefore,
                GlobalLatestSha256After = glShaAfter,
                Verified = !options.DryRun,
                DurationMs = sw.ElapsedMilliseconds,
                Warnings = warnings,
                Items = items
            };
        }

        public static void Roundtrip(string srcRvt, string dstRvt, IReadOnlyList<string>? targetStreams = null)
        {
            if (string.IsNullOrWhiteSpace(srcRvt)) throw new ArgumentException("Source RVT path must not be empty.", nameof(srcRvt));
            if (string.IsNullOrWhiteSpace(dstRvt)) throw new ArgumentException("Destination RVT path must not be empty.", nameof(dstRvt));

            string fullSrc = Path.GetFullPath(srcRvt);
            string fullDst = Path.GetFullPath(dstRvt);
            if (!File.Exists(fullSrc)) throw new FileNotFoundException($"Source RVT file not found: {fullSrc}", fullSrc);
            if (string.Equals(fullSrc, fullDst, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Refusing in-place mutation: {fullSrc}");
            }

            OleContainerSummary summary = OleStreamManager.InspectContainer(fullSrc);
            var decodedMap = new Dictionary<string, DecodedStream>(StringComparer.Ordinal);
            var expectedSha = new Dictionary<string, string>(StringComparer.Ordinal);
            var hadEccMap = new Dictionary<string, bool>(StringComparer.Ordinal);

            OleStreamManager.ForEachStreamReadOnly(fullSrc, summary.Streams.Select(s => s.Path), (sp, raw) =>
            {
                decodedMap[sp] = RevitStreamCodec.DecodeStream(sp, raw);
            });

            List<string> selected;
            if (targetStreams != null)
            {
                foreach (var ts in targetStreams)
                {
                    if (!decodedMap.ContainsKey(ts)) throw new KeyNotFoundException($"Stream not found: {ts}");
                }
                selected = targetStreams.ToList();
            }
            else
            {
                selected = summary.Streams
                    .Select(s => s.Path)
                    .Where(sp => (sp.StartsWith("Partitions/", StringComparison.Ordinal) || sp.StartsWith("Global/", StringComparison.Ordinal)) &&
                                 decodedMap[sp].Chunks.Count > 0)
                    .ToList();
            }

            var modified = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (string sp in selected)
            {
                DecodedStream dec = decodedMap[sp];
                string beforeSha = RevitStreamCodec.ComputeSha256Hex(dec.GetConcatenatedPayload());
                byte[] repacked = RevitStreamCodec.EncodeStream(dec, recompressAll: true);
                DecodedStream check = RevitStreamCodec.DecodeStream(sp, repacked);
                string afterSha = RevitStreamCodec.ComputeSha256Hex(check.GetConcatenatedPayload());
                if (!string.Equals(beforeSha, afterSha, StringComparison.Ordinal))
                {
                    throw new VerificationException($"In-memory round-trip SHA-256 mismatch for '{sp}'.");
                }
                expectedSha[sp] = beforeSha;
                hadEccMap[sp] = dec.HadEcc;
                modified[sp] = repacked;
            }

            string tempDst = BuildTempOutputPath(fullDst);
            try
            {
                OleStreamManager.RewriteStreamsToCopy(fullSrc, tempDst, modified);

                OleStreamManager.ForEachStreamReadOnly(tempDst, selected, (sp, dstRaw) =>
                {
                    DecodedStream dstDec = RevitStreamCodec.DecodeStream(sp, dstRaw);
                    if (hadEccMap[sp] && !dstDec.HadEcc)
                    {
                        throw new VerificationException($"Post-write ECC verification failed on '{sp}'.");
                    }
                    string dstSha = RevitStreamCodec.ComputeSha256Hex(dstDec.GetConcatenatedPayload());
                    if (!string.Equals(dstSha, expectedSha[sp], StringComparison.Ordinal))
                    {
                        throw new VerificationException($"Post-write SHA-256 mismatch on '{sp}'.");
                    }
                });

                CommitTempFileAtomically(tempDst, fullDst);
            }
            catch
            {
                TryDeleteFileQuietly(tempDst);
                throw;
            }
        }

        private static void VerifyPatchedOutput(
            string dstPath,
            List<string> scanPaths,
            List<string> modifiedStreamNames,
            Dictionary<string, string> srcRawSha256,
            Dictionary<string, bool> srcHadEcc,
            Dictionary<string, bool> srcHadChunks,
            Dictionary<(string StreamPath, int ChunkIdx), uint> expectedChunkUncompSz,
            Dictionary<string, HashSet<int>> modifiedChunksByStream,
            Dictionary<(string StreamPath, int GroupStartChunkIdx), HashSet<ulong>> preExistingInvalidAdlerEids,
            Dictionary<string, Dictionary<(string Guid, string Rep), int>> perStreamScanCounts,
            Dictionary<(string Guid, string Rep), int> scanCounts,
            List<MappingEntry> effectiveMappings,
            Dictionary<string, Dictionary<string, int>> countsByMapping,
            List<BinarySharedParamRecord> prePartitionRecords,
            Dictionary<(string NewGuid, string StreamPath, int? ChunkIdx, long? Eid), string> expectedDescByKey,
            int? revitYear,
            IProgress<PatchProgress>? progress,
            CancellationToken cancellationToken)
        {
            OleContainerSummary dstSummary = OleStreamManager.InspectContainer(dstPath);
            var dstStreamSet = new HashSet<string>(dstSummary.Streams.Select(s => s.Path), StringComparer.Ordinal);
            foreach (var sp in scanPaths)
            {
                if (!dstStreamSet.Contains(sp))
                {
                    throw new VerificationException($"Stream '{sp}' missing in output file {dstPath}.");
                }
            }

            var modifiedSet = new HashSet<string>(modifiedStreamNames, StringComparer.Ordinal);
            var effOldSet = new HashSet<string>(effectiveMappings.Select(e => e.OldGuid), StringComparer.Ordinal);
            var effNewSet = new HashSet<string>(effectiveMappings.Select(e => e.NewGuid), StringComparer.Ordinal);
            var checkGuids = new HashSet<string>(effOldSet, StringComparer.Ordinal);
            checkGuids.UnionWith(effNewSet);
            var (scanRls, scanExt) = ResolveUriScanFlags(revitYear);
            var checkScanner = new MultiPatternGuidScanner(checkGuids, scanRls, scanExt);

            var dstCounts = new Dictionary<(string Guid, string Rep), int>();
            var dstHits = new List<ScanHit>();
            var postPartitionRecords = new List<BinarySharedParamRecord>();

            var preByKey = new Dictionary<(string Guid, string Stream, int? Chunk, long? Eid), BinarySharedParamRecord>();
            foreach (var pr in prePartitionRecords)
            {
                preByKey[(pr.Guid, pr.StreamPath, pr.ChunkIndex, pr.ElementId)] = pr;
            }

            var dstSizeMap = dstSummary.Streams.ToDictionary(s => s.Path, s => s.Size, StringComparer.Ordinal);
            long totalVerifyBytes = Math.Max(1L, scanPaths.Sum(p => Math.Max(1L, dstSizeMap.TryGetValue(p, out long sz) ? sz : 1L)));
            long processedVerifyBytes = 0;

            int vIdx = 0;
            OleStreamManager.ForEachStreamReadOnly(dstPath, scanPaths, (sp, dstRaw) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                vIdx++;
                long spBytes = Math.Max(1L, dstSizeMap.TryGetValue(sp, out long sz) ? sz : dstRaw.Length);

                if (!modifiedSet.Contains(sp))
                {
                    if (!string.Equals(RevitStreamCodec.ComputeSha256Hex(dstRaw), srcRawSha256[sp], StringComparison.Ordinal))
                    {
                        throw new VerificationException($"Untouched stream '{sp}' raw SHA-256 mismatch in {dstPath}.");
                    }
                    if (perStreamScanCounts.TryGetValue(sp, out var prevCounts))
                    {
                        foreach (var kvp in prevCounts)
                        {
                            dstCounts[kvp.Key] = dstCounts.TryGetValue(kvp.Key, out int cur) ? cur + kvp.Value : kvp.Value;
                        }
                    }
                    processedVerifyBytes += spBytes;
                    progress?.Report(new PatchProgress
                    {
                        Stage = "Verifying",
                        CurrentStep = vIdx,
                        TotalSteps = scanPaths.Count,
                        FilePercent = 85.0 + 14.0 * processedVerifyBytes / totalVerifyBytes,
                        Message = $"Verified untouched stream {sp}."
                    });
                    return;
                }

                progress?.Report(new PatchProgress
                {
                    Stage = "Verifying",
                    CurrentStep = vIdx,
                    TotalSteps = scanPaths.Count,
                    FilePercent = 85.0 + 14.0 * processedVerifyBytes / totalVerifyBytes,
                    Message = $"Verifying modified stream {sp} (CRCIO ECC + Gzip + Adler32 + GUIDs + Names)..."
                });

                DecodedStream decOut = RevitStreamCodec.DecodeStream(sp, dstRaw);
                if (srcHadEcc[sp] && !decOut.HadEcc)
                {
                    throw new VerificationException($"Post-write ECC verification failed on '{sp}' in {dstPath}.");
                }
                if (srcHadChunks[sp] && decOut.Chunks.Count == 0)
                {
                    throw new VerificationException($"Post-write decompression failed on '{sp}' in {dstPath}.");
                }

                if (decOut.Mode == "revit_partition")
                {
                    foreach (var chOut in decOut.Chunks)
                    {
                        if (expectedChunkUncompSz.TryGetValue((sp, chOut.Index), out uint expU) &&
                            chOut.UncompSz != expU)
                        {
                            throw new VerificationException(
                                $"Post-write uncomp_sz mismatch in '{sp}' ch={chOut.Index}: expected {expU}, got {chOut.UncompSz}");
                        }
                    }

                    modifiedChunksByStream.TryGetValue(sp, out var modChunks);
                    VerifyModified0x66Envelopes(sp, decOut, modChunks, preExistingInvalidAdlerEids, revitYear);
                }

                ScanSingleDecodedStream(decOut, checkScanner, dstCounts, dstHits);
                if (sp.StartsWith("Partitions/", StringComparison.Ordinal))
                {
                    if (decOut.Chunks.Count > 0)
                    {
                        foreach (var chOut in decOut.Chunks)
                        {
                            postPartitionRecords.AddRange(RvtParamBinaryInspector.ExtractRecordsFromBuffer(
                                chOut.Payload, sp, chOut.Index, Array.Empty<byte>(), revitYear));
                        }
                    }
                    else
                    {
                        postPartitionRecords.AddRange(RvtParamBinaryInspector.ExtractRecordsFromBuffer(
                            decOut.GetConcatenatedPayload(), sp, null, Array.Empty<byte>(), revitYear));
                    }
                }

                processedVerifyBytes += spBytes;
                progress?.Report(new PatchProgress
                {
                    Stage = "Verifying",
                    CurrentStep = vIdx,
                    TotalSteps = scanPaths.Count,
                    FilePercent = 85.0 + 14.0 * processedVerifyBytes / totalVerifyBytes,
                    Message = $"Verified modified stream {sp}."
                });
            });

            var expectedCounts = new Dictionary<(string Guid, string Rep), int>();
            foreach (string g in effOldSet)
            {
                if (!effNewSet.Contains(g))
                {
                    expectedCounts[(g, "bytes_le")] = 0;
                    expectedCounts[(g, "revit_local_shared_utf16le")] = 0;
                    expectedCounts[(g, "revit_external_utf16le")] = 0;
                }
            }
            foreach (var e in effectiveMappings)
            {
                foreach (var repName in new[] { "bytes_le", "revit_local_shared_utf16le", "revit_external_utf16le" })
                {
                    int origCnt = scanCounts.TryGetValue((e.OldGuid, repName), out int c) ? c : 0;
                    expectedCounts[(e.NewGuid, repName)] = origCnt;
                }
            }

            foreach (var kvp in expectedCounts)
            {
                int actualCnt = dstCounts.TryGetValue(kvp.Key, out int a) ? a : 0;
                if (actualCnt != kvp.Value)
                {
                    throw new VerificationException(
                        $"Post-write verification failed for {kvp.Key.Guid} ({kvp.Key.Rep}): expected {kvp.Value}, found {actualCnt}.");
                }
            }

            // Verify SharedParameterElement Name, ElementId, and SpecForgeId integrity
            foreach (var e in effectiveMappings)
            {
                var counts = countsByMapping[e.OldGuid];
                int renamedCnt = counts["same_length_name_utf16le"] + counts["variable_length_name_utf16le"];
                if (renamedCnt == 0 || string.IsNullOrEmpty(e.NewName))
                {
                    continue;
                }

                var matchedPost = postPartitionRecords
                    .Where(r => string.Equals(r.Guid, e.NewGuid, StringComparison.Ordinal) && modifiedSet.Contains(r.StreamPath))
                    .ToList();
                if (matchedPost.Count == 0)
                {
                    throw new VerificationException(
                        $"Post-write name verification failed: no SharedParameterElement record extracted for {e.NewGuid}.");
                }

                foreach (var postRec in matchedPost)
                {
                    if (!string.Equals(postRec.Name, e.NewName, StringComparison.Ordinal))
                    {
                        throw new VerificationException(
                            $"Post-write name mismatch for {e.NewGuid} ({postRec.StreamPath}): expected '{e.NewName}', got '{postRec.Name}'.");
                    }
                    if (preByKey.TryGetValue((e.OldGuid, postRec.StreamPath, postRec.ChunkIndex, postRec.ElementId), out var preRec))
                    {
                        if (postRec.ElementId != preRec.ElementId)
                        {
                            throw new VerificationException(
                                $"Post-write element_id corrupted for {e.NewGuid}: {preRec.ElementId} -> {postRec.ElementId}");
                        }
                        if (!string.Equals(postRec.SpecForgeId, preRec.SpecForgeId, StringComparison.Ordinal))
                        {
                            throw new VerificationException(
                                $"Post-write spec_forge_id corrupted for {e.NewGuid}: '{preRec.SpecForgeId}' -> '{postRec.SpecForgeId}'");
                        }
                    }
                    if (expectedDescByKey.TryGetValue((e.NewGuid, postRec.StreamPath, postRec.ChunkIndex, postRec.ElementId), out string? expDesc) &&
                        !string.Equals(postRec.Description, expDesc, StringComparison.Ordinal))
                    {
                        throw new VerificationException(
                            $"Post-write DESCRIPTION mismatch for {e.NewGuid} ({postRec.StreamPath}): expected '{expDesc}', got '{postRec.Description}'.");
                    }
                }
            }

            // Also verify descriptions updated even when Name did not change (renameCnt == 0)
            if (expectedDescByKey.Count > 0)
            {
                foreach (var kvp in expectedDescByKey)
                {
                    var postMatch = postPartitionRecords.FirstOrDefault(r =>
                        string.Equals(r.Guid, kvp.Key.NewGuid, StringComparison.Ordinal) &&
                        string.Equals(r.StreamPath, kvp.Key.StreamPath, StringComparison.Ordinal) &&
                        r.ChunkIndex == kvp.Key.ChunkIdx &&
                        r.ElementId == kvp.Key.Eid);
                    if (postMatch == null || !string.Equals(postMatch.Description, kvp.Value, StringComparison.Ordinal))
                    {
                        throw new VerificationException(
                            $"Post-write DESCRIPTION verification failed for {kvp.Key.NewGuid} in {kvp.Key.StreamPath}: expected '{kvp.Value}'.");
                    }
                }
            }

            progress?.Report(new PatchProgress
            {
                Stage = "Verifying",
                CurrentStep = scanPaths.Count,
                TotalSteps = scanPaths.Count,
                FilePercent = 100.0,
                Message = $"Verified {Path.GetFileName(dstPath)}."
            });
        }

        private static bool ShouldRunFopGuard(MappingSpec spec, string? fopPath)
        {
            if (!string.IsNullOrWhiteSpace(fopPath)) return true;
            return !string.IsNullOrWhiteSpace(spec.TargetFopPath) && File.Exists(spec.TargetFopPath);
        }

        private static (bool ScanRls, bool ScanExt) ResolveUriScanFlags(int? revitYear)
        {
            bool supportsForgeUris = !revitYear.HasValue || revitYear.Value >= 2022;
            return (supportsForgeUris, supportsForgeUris);
        }

        private static byte[] BuildExternalUriReplacement(byte[] oldUri, byte[] newHex32Utf16Le)
        {
            const int suffix100ByteLen = 12; // "-1.0.0" in UTF-16LE
            const int hex32ByteLen = 64;
            int hexOff = oldUri.Length - suffix100ByteLen - hex32ByteLen;
            if (hexOff < 0 || newHex32Utf16Le.Length != hex32ByteLen)
            {
                throw new InvalidDataException($"Invalid external URI length {oldUri.Length} for GUID replacement.");
            }
            var newUri = new byte[oldUri.Length];
            Buffer.BlockCopy(oldUri, 0, newUri, 0, oldUri.Length);
            Buffer.BlockCopy(newHex32Utf16Le, 0, newUri, hexOff, hex32ByteLen);
            return newUri;
        }

        private static void MarkModifiedChunk(Dictionary<string, HashSet<int>> map, string streamPath, int chunkIndex)
        {
            if (!map.TryGetValue(streamPath, out var set))
            {
                set = new HashSet<int>();
                map[streamPath] = set;
            }
            set.Add(chunkIndex);
        }

        private static void RecordPreExistingInvalidAdlerEids(
            ParsedChunkEnvelopes parsed,
            string streamPath,
            int groupStartChunkIndex,
            Dictionary<(string StreamPath, int GroupStartChunkIdx), HashSet<ulong>> preExistingInvalidAdlerEids)
        {
            for (int i = 0; i < parsed.Envelopes.Count; i++)
            {
                ElementEnvelope env = parsed.Envelopes[i];
                if (!env.IsStub && !env.HasValidAdler32)
                {
                    var key = (streamPath, groupStartChunkIndex);
                    if (!preExistingInvalidAdlerEids.TryGetValue(key, out var eids))
                    {
                        eids = new HashSet<ulong>();
                        preExistingInvalidAdlerEids[key] = eids;
                    }
                    eids.Add(env.ElementId);
                }
            }
        }

        private static void VerifyModified0x66Envelopes(
            string streamPath,
            DecodedStream decOut,
            HashSet<int>? modifiedChunks,
            Dictionary<(string StreamPath, int GroupStartChunkIdx), HashSet<ulong>> preExistingInvalidAdlerEids,
            int? revitYear)
        {
            if (modifiedChunks == null || modifiedChunks.Count == 0)
            {
                return;
            }

            int c = 0;
            while (c < decOut.Chunks.Count)
            {
                if (decOut.Chunks[c].Flags != 0x66u)
                {
                    c++;
                    continue;
                }

                ElementEnvelopeCodec.TryRead0x66GroupAt(decOut.Chunks, c, revitYear, out var group);
                bool groupModified = false;
                for (int k = group.StartChunkListIndex; k <= group.EndChunkListIndexInclusive; k++)
                {
                    if (modifiedChunks.Contains(decOut.Chunks[k].Index))
                    {
                        groupModified = true;
                        break;
                    }
                }

                int groupStartIdx = decOut.Chunks[c].Index;
                if (groupModified)
                {
                    if (!group.ParsedCleanly || group.Parsed == null)
                    {
                        throw new VerificationException(
                            $"Post-write ElementEnvelope framing check failed in '{streamPath}' ch={groupStartIdx}.");
                    }

                    preExistingInvalidAdlerEids.TryGetValue((streamPath, groupStartIdx), out var preInvalidEids);
                    for (int e = 0; e < group.Parsed.Envelopes.Count; e++)
                    {
                        ElementEnvelope env = group.Parsed.Envelopes[e];
                        if (!env.IsStub &&
                            !env.HasValidAdler32 &&
                            (preInvalidEids == null || !preInvalidEids.Contains(env.ElementId)))
                        {
                            throw new VerificationException(
                                $"Post-write ElementEnvelope Adler-32 check failed in '{streamPath}' ch={groupStartIdx} eid={env.ElementId}.");
                        }
                    }
                }

                c = group.EndChunkListIndexInclusive + 1;
            }
        }

        private static string BuildTempOutputPath(string finalPath)
        {
            string dstDir = Path.GetDirectoryName(finalPath) ?? Directory.GetCurrentDirectory();
            Directory.CreateDirectory(dstDir);
            return Path.Combine(dstDir, $".{Path.GetFileName(finalPath)}.{Guid.NewGuid():N}.tmp");
        }

        private static void CommitTempFileAtomically(string tempPath, string finalPath)
        {
            if (File.Exists(finalPath))
            {
                try
                {
                    File.Replace(tempPath, finalPath, destinationBackupFileName: null);
                    return;
                }
                catch
                {
                    File.Delete(finalPath);
                }
            }
            File.Move(tempPath, finalPath);
        }

        private static void TryDeleteFileQuietly(string path)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best-effort cleanup
            }
        }

        public readonly struct GuidScanMatch
        {
            public readonly int Offset;
            public readonly string Guid;
            public readonly string Representation;
            public readonly int LengthBytes;

            public GuidScanMatch(int offset, string guid, string representation, int lengthBytes)
            {
                Offset = offset;
                Guid = guid;
                Representation = representation;
                LengthBytes = lengthBytes;
            }
        }

        /// <summary>
        /// Single-pass O(buffer_bytes) multi-GUID scanner replacing O(N * buffer_bytes) linear IndexOfBytes loops:
        /// - 16-byte bytes_le: 2-byte bloom filter (64 KB) + uint32 prefix bucket lookup.
        /// - UTF-16LE external URIs (revit.local.shared: and autodesk.parameter.aec.revit.external.-1:):
        ///   single Span.IndexOf signature scan + O(1) 32-hex dictionary lookup.
        /// </summary>
        public sealed class MultiPatternGuidScanner
        {
            private static readonly byte[] Suffix100Utf16Le = Encoding.Unicode.GetBytes("-1.0.0");

            private readonly bool[] _firstByteMask = new bool[256];
            private readonly bool[] _firstTwoMask = new bool[65536];
            private readonly Dictionary<uint, List<(string Guid, byte[] Pattern)>> _bleByPrefix4 =
                new Dictionary<uint, List<(string, byte[])>>();
            private readonly Dictionary<string, string> _hex32ToGuid =
                new Dictionary<string, string>(StringComparer.Ordinal);
            private readonly bool _hasGuids;
            private readonly bool _scanRls;
            private readonly bool _scanExt;

            public MultiPatternGuidScanner(IEnumerable<string> guids, bool scanRls = true, bool scanExt = true)
            {
                _scanRls = scanRls;
                _scanExt = scanExt;

                foreach (string g in guids.OrderBy(x => x, StringComparer.Ordinal))
                {
                    string norm = GuidNormalizer.Normalize(g);
                    string hex32 = System.Guid.Parse(norm).ToString("N").ToLowerInvariant();
                    if (_hex32ToGuid.ContainsKey(hex32)) continue;

                    byte[] ble = GuidBinaryUtils.GuidToBytesLe(norm);
                    _firstByteMask[ble[0]] = true;
                    _firstTwoMask[ble[0] | (ble[1] << 8)] = true;
                    uint p4 = (uint)(ble[0] | (ble[1] << 8) | (ble[2] << 16) | (ble[3] << 24));
                    if (!_bleByPrefix4.TryGetValue(p4, out var list))
                    {
                        list = new List<(string, byte[])>(1);
                        _bleByPrefix4[p4] = list;
                    }
                    list.Add((norm, ble));

                    _hex32ToGuid[hex32] = norm;
                    _hasGuids = true;
                }
            }

            public List<GuidScanMatch> ScanBuffer(byte[] buf)
            {
                var hits = new List<GuidScanMatch>();
                if (!_hasGuids || buf == null || buf.Length < 16)
                {
                    return hits;
                }

                // 1. Single-pass 16-byte bytes_le scan (handles overlapping matches identically to FindAllOffsets)
                int limit = buf.Length - 16;
                for (int i = 0; i <= limit; i++)
                {
                    byte b0 = buf[i];
                    if (!_firstByteMask[b0]) continue;
                    int pair = b0 | (buf[i + 1] << 8);
                    if (!_firstTwoMask[pair]) continue;

                    uint p4 = (uint)(pair | (buf[i + 2] << 16) | (buf[i + 3] << 24));
                    if (!_bleByPrefix4.TryGetValue(p4, out var cands)) continue;

                    for (int c = 0; c < cands.Count; c++)
                    {
                        byte[] pat = cands[c].Pattern;
                        bool match = true;
                        for (int j = 4; j < 16; j++)
                        {
                            if (buf[i + j] != pat[j])
                            {
                                match = false;
                                break;
                            }
                        }
                        if (match)
                        {
                            hits.Add(new GuidScanMatch(i, cands[c].Guid, "bytes_le", 16));
                        }
                    }
                }

                // 2. Single-pass revit.local.shared:<32hex>-1.0.0 UTF-16LE scan (114 bytes)
                if (_scanRls && buf.Length >= 114)
                {
                    byte[] rlsSig = RvtParamBinaryInspector.RlsSignatureUtf16Le;
                    int pos = 0;
                    while (pos <= buf.Length - 114)
                    {
                        int rel = buf.AsSpan(pos).IndexOf(rlsSig.AsSpan());
                        if (rel == -1) break;
                        int sigPos = pos + rel;
                        pos = sigPos + 2;

                        if (sigPos + 114 > buf.Length) break;
                        int hexOff = sigPos + rlsSig.Length;
                        int sufOff = hexOff + 64;
                        if (!MatchesUtf16Suffix100(buf, sufOff)) continue;
                        if (TryReadLowerHex32Utf16(buf, hexOff, out string hex32) &&
                            _hex32ToGuid.TryGetValue(hex32, out string? guid))
                        {
                            hits.Add(new GuidScanMatch(sigPos, guid, "revit_local_shared_utf16le", 114));
                        }
                    }
                }

                // 3. Single-pass autodesk.parameter.aec.revit.external.-1:<32hex>-1.0.0 UTF-16LE scan (158 bytes)
                if (_scanExt && buf.Length >= 158)
                {
                    byte[] extSig = RvtParamBinaryInspector.ExtSignatureUtf16Le;
                    int pos = 0;
                    while (pos <= buf.Length - 158)
                    {
                        int rel = buf.AsSpan(pos).IndexOf(extSig.AsSpan());
                        if (rel == -1) break;
                        int sigPos = pos + rel;
                        pos = sigPos + 2;

                        int cur = sigPos + extSig.Length;
                        // Match optional '-' and 1..6 digits then ':'
                        if (cur + 4 > buf.Length) break;
                        if (buf[cur] == (byte)'-' && buf[cur + 1] == 0)
                        {
                            cur += 2;
                        }
                        int digitCount = 0;
                        while (cur + 2 <= buf.Length && digitCount < 6 &&
                               buf[cur] >= (byte)'0' && buf[cur] <= (byte)'9' && buf[cur + 1] == 0)
                        {
                            cur += 2;
                            digitCount++;
                        }
                        if (digitCount == 0 || cur + 2 > buf.Length || buf[cur] != (byte)':' || buf[cur + 1] != 0)
                        {
                            continue;
                        }
                        int hexOff = cur + 2;
                        int sufOff = hexOff + 64;
                        int totalBytes = sufOff + Suffix100Utf16Le.Length - sigPos;
                        if (sigPos + totalBytes > buf.Length) continue;
                        if (!MatchesUtf16Suffix100(buf, sufOff)) continue;
                        if (TryReadLowerHex32Utf16(buf, hexOff, out string hex32) &&
                            _hex32ToGuid.TryGetValue(hex32, out string? guid))
                        {
                            hits.Add(new GuidScanMatch(sigPos, guid, "revit_external_utf16le", totalBytes));
                        }
                    }
                }

                return hits;
            }

            private static bool MatchesUtf16Suffix100(byte[] buf, int offset)
            {
                byte[] suf = Suffix100Utf16Le;
                for (int i = 0; i < suf.Length; i++)
                {
                    if (buf[offset + i] != suf[i]) return false;
                }
                return true;
            }

            private static bool TryReadLowerHex32Utf16(byte[] buf, int offset, out string hex32)
            {
                char[] chars = new char[32];
                for (int i = 0; i < 32; i++)
                {
                    byte lo = buf[offset + i * 2];
                    byte hi = buf[offset + i * 2 + 1];
                    if (hi != 0)
                    {
                        hex32 = string.Empty;
                        return false;
                    }
                    if (lo >= (byte)'0' && lo <= (byte)'9')
                    {
                        chars[i] = (char)lo;
                    }
                    else if (lo >= (byte)'a' && lo <= (byte)'f')
                    {
                        chars[i] = (char)lo;
                    }
                    else if (lo >= (byte)'A' && lo <= (byte)'F')
                    {
                        chars[i] = (char)(lo + 32);
                    }
                    else
                    {
                        hex32 = string.Empty;
                        return false;
                    }
                }
                hex32 = new string(chars);
                return true;
            }
        }

        private static void ScanSingleDecodedStream(
            DecodedStream dec,
            MultiPatternGuidScanner scanner,
            Dictionary<(string Guid, string Rep), int> counts,
            List<ScanHit> hits)
        {
            string sp = dec.StreamPath;
            if (dec.Chunks.Count > 0)
            {
                foreach (var c in dec.Chunks)
                {
                    foreach (var m in scanner.ScanBuffer(c.Payload))
                    {
                        var k = (m.Guid, m.Representation);
                        counts[k] = counts.TryGetValue(k, out int cur) ? cur + 1 : 1;
                        hits.Add(new ScanHit { Guid = m.Guid, Representation = m.Representation, StreamPath = sp, ChunkIndex = c.Index, Offset = m.Offset });
                    }
                }
                foreach (var seg in dec.Segments)
                {
                    if (seg.Kind == "gap" && seg.RawBytes.Length > 0)
                    {
                        foreach (var m in scanner.ScanBuffer(seg.RawBytes))
                        {
                            var k = (m.Guid, m.Representation);
                            counts[k] = counts.TryGetValue(k, out int cur) ? cur + 1 : 1;
                            hits.Add(new ScanHit { Guid = m.Guid, Representation = m.Representation, StreamPath = sp, ChunkIndex = null, Offset = m.Offset });
                        }
                    }
                }
            }
            else
            {
                byte[] rawBuf = dec.GetConcatenatedPayload();
                foreach (var m in scanner.ScanBuffer(rawBuf))
                {
                    var k = (m.Guid, m.Representation);
                    counts[k] = counts.TryGetValue(k, out int cur) ? cur + 1 : 1;
                    hits.Add(new ScanHit { Guid = m.Guid, Representation = m.Representation, StreamPath = sp, ChunkIndex = null, Offset = m.Offset });
                }
            }
        }

        public static List<int> FindAllOffsets(byte[] buf, byte[] pattern)
        {
            var offsets = new List<int>();
            if (pattern.Length == 0 || buf.Length < pattern.Length)
            {
                return offsets;
            }
            int pos = 0;
            while (pos <= buf.Length - pattern.Length)
            {
                int idx = RvtParamBinaryInspector.IndexOfBytes(buf, pattern, pos);
                if (idx == -1) break;
                offsets.Add(idx);
                pos = idx + 1;
            }
            return offsets;
        }
    }
}
