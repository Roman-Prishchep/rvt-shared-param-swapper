using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;

namespace RvtParamSwapper.Cli
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
#if NETFRAMEWORK
            RvtParamSwapper.App.Services.EmbeddedAssemblyLoader.Register();
#endif
            return RunCli(args);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunCli(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            if (args.Length == 0 || args[0] == "-h" || args[0] == "--help")
            {
                PrintUsage();
                return args.Length == 0 ? 1 : 0;
            }

            string cmd = args[0].Trim().ToLowerInvariant();
            string[] rest = args.Skip(1).ToArray();

            try
            {
                return cmd switch
                {
                    "inspect-params" => RunInspectParams(rest),
                    "validate-mapping" => RunValidateMapping(rest),
                    "patch" => RunPatch(rest),
                    "batch" => RunBatch(rest),
                    "sync-descriptions" => RunSyncDescriptions(rest),
                    _ => UnknownCommand(cmd)
                };
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 1;
            }
        }

        private static int UnknownCommand(string cmd)
        {
            Console.Error.WriteLine($"Unknown subcommand: '{cmd}'.");
            PrintUsage();
            return 1;
        }

        private static void PrintUsage()
        {
            Console.WriteLine("RvtParamSwapper.Cli — Pure C# binary inspector & shared parameter swapper");
            Console.WriteLine("Usage:");
            Console.WriteLine("  inspect-params <file.rvt> [--json <out.json>]");
            Console.WriteLine("  validate-mapping <file.rvt> --mapping <map.json|csv> [--sp-file <sp.txt>] [--skip-missing] [--skip-incompatible] [--allow-historical-collision] [--patch-names] [--out-json <path>] [--out-md <path>]");
            Console.WriteLine("  patch <input.rvt> --mapping <map.json|csv> [--output <out.rvt>] [--sp-file <sp.txt>] [--skip-missing] [--skip-incompatible] [--manual-migration-out <path>] [--dry-run] [--allow-workshared] [--patch-same-length-names] [--patch-names] [--update-schedule-headers] [--update-tag-previews] [--update-descriptions] [--overwrite-empty-descriptions] [--report <path>]");
            Console.WriteLine("  batch <input-file-or-dir> --mapping <map.json|csv> --output-dir <dir> [--recursive] [--sp-file <sp.txt>] [--skip-missing] [--skip-incompatible] [--dry-run] [--allow-workshared] [--patch-same-length-names] [--patch-names] [--update-schedule-headers] [--update-tag-previews] [--update-descriptions] [--overwrite-empty-descriptions]");
            Console.WriteLine("  sync-descriptions --input <rvt|dir> --sp-file <sp.txt> --output <out.rvt|dir> [--recursive] [--dry-run] [--allow-workshared] [--overwrite-empty-descriptions] [--report <path>]");
        }

        private static int RunInspectParams(string[] args)
        {
            string? rvtPath = null;
            string? jsonOut = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--json" && i + 1 < args.Length)
                {
                    jsonOut = args[++i];
                }
                else if (!a.StartsWith("-", StringComparison.Ordinal) && rvtPath == null)
                {
                    rvtPath = a;
                }
                else
                {
                    throw new ArgumentException($"Unexpected argument: '{a}'.");
                }
            }

            if (string.IsNullOrWhiteSpace(rvtPath))
            {
                throw new ArgumentException("Missing required <file.rvt> argument.");
            }

            BinaryParamInventory inv = RvtParamBinaryInspector.ExtractFromRvt(rvtPath!, msg => Console.Error.WriteLine(msg));
            Console.WriteLine(new string('=', 118));
            Console.WriteLine($"Binary SharedParameterElement Inventory: {inv.FilePath} | Revit={inv.RevitVersion} | Workshared={inv.IsWorkshared}");
            Console.WriteLine($"Total SharedParameterElements: {inv.TotalRecords} | Active in Global/Latest: {inv.ActiveRecordsCount}");
            foreach (var w in inv.Warnings) Console.WriteLine($"WARNING: {w}");
            Console.WriteLine(new string('-', 118));
            Console.WriteLine($"{"ElemId",8} {"Active",-6} {"GUID",-36} {"Name",-28} {"DataType",-14} {"Storage",-9} {"Stream",-12} {"Description",-24} ForgeSpec");
            Console.WriteLine(new string('-', 136));
            foreach (var r in inv.Records)
            {
                string eidS = r.ElementId?.ToString() ?? "-";
                string actS = r.IsActiveInGlobalLatest ? "True" : "False";
                string nameS = r.Name.Length > 28 ? r.Name.Substring(0, 26) + ".." : r.Name;
                string descFlat = (r.Description ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
                string descS = descFlat.Length > 24 ? descFlat.Substring(0, 22) + ".." : descFlat;
                Console.WriteLine($"{eidS,8} {actS,-6} {r.Guid,-36} {nameS,-28} {r.FopDataType,-14} {r.StorageType,-9} {r.StreamPath,-12} {descS,-24} {r.SpecForgeId}");
            }
            Console.WriteLine(new string('=', 118));

            if (!string.IsNullOrWhiteSpace(jsonOut))
            {
                WriteUtf8(jsonOut!, inv.ToJson());
                Console.WriteLine($"Inventory JSON written to: {jsonOut}");
            }

            return 0;
        }

        private static int RunValidateMapping(string[] args)
        {
            string? rvtPath = null;
            string? mappingPath = null;
            string? fopPath = null;
            string? outJson = null;
            string? outMd = null;
            bool skipMissing = false;
            bool skipIncompat = false;
            bool allowHist = false;
            bool patchNames = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--mapping" && i + 1 < args.Length) mappingPath = args[++i];
                else if ((a == "--sp-file" || a == "--fop") && i + 1 < args.Length) fopPath = args[++i];
                else if (a == "--out-json" && i + 1 < args.Length) outJson = args[++i];
                else if (a == "--out-md" && i + 1 < args.Length) outMd = args[++i];
                else if (a == "--skip-missing") skipMissing = true;
                else if (a == "--skip-incompatible") skipIncompat = true;
                else if (a == "--allow-historical-collision") allowHist = true;
                else if (a == "--patch-names" || a == "--patch-variable-length-names") patchNames = true;
                else if (!a.StartsWith("-", StringComparison.Ordinal) && rvtPath == null) rvtPath = a;
                else throw new ArgumentException($"Unexpected argument: '{a}'.");
            }

            if (string.IsNullOrWhiteSpace(rvtPath) || string.IsNullOrWhiteSpace(mappingPath))
            {
                throw new ArgumentException("Required arguments: <file.rvt> --mapping <map.json|csv>.");
            }

            MappingSpec mapping = MappingSpec.LoadFromFile(mappingPath!);
            GuardResult res = FopGuard.ValidateMappingAgainstRvtAndFop(
                rvtPath!,
                mapping,
                fopPath,
                skipMissing: skipMissing,
                skipIncompatible: skipIncompat,
                allowHistoricalCollision: allowHist,
                allowVariableLengthNames: patchNames,
                progressCb: msg => Console.Error.WriteLine(msg));

            var s = res.InventorySummary;
            Console.WriteLine(new string('=', 80));
            Console.WriteLine($"Shared Parameter Guard Pre-Flight Audit: {rvtPath}");
            Console.WriteLine($"Revit={s["revit_version"]} | Workshared={s["is_workshared"]} | RVT Params={s["total_rvt_shared_params"]} (active={s["active_rvt_shared_params"]})");
            Console.WriteLine($"SPFile={s["fop_path"] ?? "None"} | Valid={res.ValidMappings.Count} | SkippedMissing={res.SkippedMissing.Count} | Quarantined={res.SkippedIncompatible.Count} | Errors={res.Errors.Count} | Warnings={res.Warnings.Count}");
            Console.WriteLine(new string('-', 80));

            if (res.Errors.Count > 0)
            {
                Console.WriteLine("ERRORS:");
                foreach (var e in res.Errors)
                {
                    Console.WriteLine($"  [ERROR] {e.Code} | {(string.IsNullOrEmpty(e.OldName) ? e.OldGuid : e.OldName)} -> {(string.IsNullOrEmpty(e.NewName) ? e.NewGuid : e.NewName)}: {e.Message}");
                }
            }
            if (res.SkippedIncompatible.Count > 0)
            {
                Console.WriteLine("QUARANTINED (INCOMPATIBLE):");
                foreach (var inc in res.SkippedIncompatible)
                {
                    Console.WriteLine($"  [SKIP_INCOMPAT] {inc.Code} | {inc.OldName} ({inc.RvtType}) -> {inc.NewName} ({inc.FopType})");
                }
            }
            if (res.Warnings.Count > 0)
            {
                Console.WriteLine($"WARNINGS ({res.Warnings.Count} total):");
                foreach (var w in res.Warnings.Take(20))
                {
                    Console.WriteLine($"  [WARN] {w.Code}: {w.Message}");
                }
            }
            Console.WriteLine(new string('=', 80));
            Console.WriteLine($"RESULT: {(res.IsOk ? "PASS" : "FAIL")}");

            if (!string.IsNullOrWhiteSpace(outJson))
            {
                WriteUtf8(outJson!, res.ToJson());
                Console.WriteLine($"Validation JSON written to: {outJson}");
            }
            if (!string.IsNullOrWhiteSpace(outMd))
            {
                WriteUtf8(outMd!, FopGuard.FormatGuardReportMarkdown(res, rvtPath!, mappingPath, fopPath));
                Console.WriteLine($"Validation Markdown written to: {outMd}");
            }

            return res.IsOk ? 0 : 1;
        }

        private static int RunPatch(string[] args)
        {
            string? inputPath = null;
            string? mappingPath = null;
            string? outputPath = null;
            string? reportPath = null;
            var opts = new PatchOptions();

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--mapping" && i + 1 < args.Length) mappingPath = args[++i];
                else if (a == "--output" && i + 1 < args.Length) outputPath = args[++i];
                else if ((a == "--sp-file" || a == "--fop") && i + 1 < args.Length) opts.FopPath = args[++i];
                else if (a == "--manual-migration-out" && i + 1 < args.Length) opts.ManualMigrationOut = args[++i];
                else if (a == "--report" && i + 1 < args.Length) reportPath = args[++i];
                else if (a == "--skip-missing") opts.SkipMissing = true;
                else if (a == "--skip-incompatible") opts.SkipIncompatible = true;
                else if (a == "--allow-historical-collision") opts.AllowHistoricalCollision = true;
                else if (a == "--dry-run") opts.DryRun = true;
                else if (a == "--allow-workshared") opts.AllowWorkshared = true;
                else if (a == "--patch-same-length-names") opts.PatchSameLengthNames = true;
                else if (a == "--patch-names" || a == "--patch-variable-length-names") opts.PatchVariableLengthNames = true;
                else if (a == "--update-schedule-headers") opts.UpdateScheduleHeaders = true;
                else if (a == "--no-update-schedule-headers") opts.UpdateScheduleHeaders = false;
                else if (a == "--update-tag-previews") opts.UpdateTagLabelPreviews = true;
                else if (a == "--no-update-tag-previews") opts.UpdateTagLabelPreviews = false;
                else if (a == "--update-descriptions") opts.UpdateDescriptions = true;
                else if (a == "--no-update-descriptions") opts.UpdateDescriptions = false;
                else if (a == "--overwrite-empty-descriptions") opts.OverwriteEmptyDescriptions = true;
                else if (!a.StartsWith("-", StringComparison.Ordinal) && inputPath == null) inputPath = a;
                else throw new ArgumentException($"Unexpected argument: '{a}'.");
            }

            if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(mappingPath))
            {
                throw new ArgumentException("Required arguments: <input.rvt> --mapping <map.json|csv>.");
            }
            if (!opts.DryRun && string.IsNullOrWhiteSpace(outputPath))
            {
                throw new ArgumentException("--output is required unless --dry-run is specified.");
            }

            MappingSpec mapping = MappingSpec.LoadFromFile(mappingPath!);
            var progress = new SyncProgress<PatchProgress>(p => Console.Error.WriteLine(p.Message));
            PatchReport rep = RvtGuidPatcher.Patch(
                inputPath!,
                outputPath ?? $"{inputPath}.dryrun",
                mapping,
                opts,
                progress);

            Console.WriteLine(new string('=', 78));
            Console.WriteLine($"GUID Patch ({(rep.DryRun ? "DRY-RUN" : "APPLIED")}): {rep.SrcRvt} -> {rep.DstRvt}");
            Console.WriteLine($"Scanned streams: {rep.ScannedStreams} | Modified streams: {rep.ModifiedStreams.Count} | Total replacements: {rep.TotalReplacements} | Envelopes updated: {rep.EnvelopesUpdated} | Verified: {rep.Verified} | Duration: {rep.DurationMs} ms");
            Console.WriteLine($"Secondary caches: UpdateSchedules={rep.UpdateScheduleHeaders}, UpdateTags={rep.UpdateTagLabelPreviews} | ScheduleFields={rep.SecondaryCaches.ScheduleFieldsUpdated}, ScheduleCells={rep.SecondaryCaches.ScheduleHeaderCellsUpdated}, TagParamSlots={rep.SecondaryCaches.TagLabelParamSlotsUpdated}, TagDisplaySlots={rep.SecondaryCaches.TagLabelDisplaySlotsUpdated}, TagRtf={rep.SecondaryCaches.TagLabelRtfPreviewsUpdated}, SkippedManualOverride={rep.SecondaryCaches.SkippedManualOverride}");
            Console.WriteLine($"Descriptions: UpdateDescriptions={rep.UpdateDescriptions} | Updated={rep.DescriptionsUpdated}, SkippedEmptyGuard={rep.DescriptionsSkippedEmptyGuard}");
            foreach (var w in rep.Warnings.Take(20)) Console.WriteLine($"WARNING: {w}");
            Console.WriteLine(new string('-', 78));
            foreach (var kv in rep.CountsByMapping.Take(30))
            {
                var c = kv.Value;
                Console.WriteLine($"  {kv.Key}: bytes_le={c["bytes_le"]}, rls={c["revit_local_shared_utf16le"]}, same_name={c["same_length_name_utf16le"]}, var_name={c["variable_length_name_utf16le"]}, sched_field={c[SecondaryCachePatcher.RepScheduleFieldHeading]}, sched_cell={c[SecondaryCachePatcher.RepScheduleTableCell]}, tag_param={c[SecondaryCachePatcher.RepTagLabelParam]}, tag_disp={c[SecondaryCachePatcher.RepTagLabelDisplay]}, tag_rtf={c[SecondaryCachePatcher.RepTagLabelRtf]}");
            }
            if (rep.ModifiedStreams.Count > 0)
            {
                Console.WriteLine($"Modified streams: {string.Join(", ", rep.ModifiedStreams)}");
            }
            Console.WriteLine(new string('=', 78));

            if (!string.IsNullOrWhiteSpace(reportPath))
            {
                WriteUtf8(reportPath!, rep.ToJson());
                Console.WriteLine($"Patch report JSON written to: {reportPath}");
            }

            return 0;
        }

        private static int RunBatch(string[] args)
        {
            string? inputPath = null;
            string? mappingPath = null;
            string? outputDir = null;
            bool recursive = false;
            var opts = new PatchOptions();

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--mapping" && i + 1 < args.Length) mappingPath = args[++i];
                else if (a == "--output-dir" && i + 1 < args.Length) outputDir = args[++i];
                else if (a == "--recursive") recursive = true;
                else if ((a == "--sp-file" || a == "--fop") && i + 1 < args.Length) opts.FopPath = args[++i];
                else if (a == "--skip-missing") opts.SkipMissing = true;
                else if (a == "--skip-incompatible") opts.SkipIncompatible = true;
                else if (a == "--allow-historical-collision") opts.AllowHistoricalCollision = true;
                else if (a == "--dry-run") opts.DryRun = true;
                else if (a == "--allow-workshared") opts.AllowWorkshared = true;
                else if (a == "--patch-same-length-names") opts.PatchSameLengthNames = true;
                else if (a == "--patch-names" || a == "--patch-variable-length-names") opts.PatchVariableLengthNames = true;
                else if (a == "--update-schedule-headers") opts.UpdateScheduleHeaders = true;
                else if (a == "--no-update-schedule-headers") opts.UpdateScheduleHeaders = false;
                else if (a == "--update-tag-previews") opts.UpdateTagLabelPreviews = true;
                else if (a == "--no-update-tag-previews") opts.UpdateTagLabelPreviews = false;
                else if (a == "--update-descriptions") opts.UpdateDescriptions = true;
                else if (a == "--no-update-descriptions") opts.UpdateDescriptions = false;
                else if (a == "--overwrite-empty-descriptions") opts.OverwriteEmptyDescriptions = true;
                else if (!a.StartsWith("-", StringComparison.Ordinal) && inputPath == null) inputPath = a;
                else throw new ArgumentException($"Unexpected argument: '{a}'.");
            }

            if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(mappingPath) || string.IsNullOrWhiteSpace(outputDir))
            {
                throw new ArgumentException("Required arguments: <input-file-or-dir> --mapping <map.json|csv> --output-dir <dir>.");
            }

            List<string> files = BatchRunner.DiscoverFiles(inputPath!, recursive);
            if (files.Count == 0)
            {
                throw new InvalidOperationException($"No .rvt / .rte / .rfa files found in '{inputPath}'.");
            }

            MappingSpec mapping = MappingSpec.LoadFromFile(mappingPath!);
            string? commonRoot = Directory.Exists(inputPath) ? Path.GetFullPath(inputPath!) : null;
            var progress = new SyncProgress<BatchProgress>(p => Console.Error.WriteLine(p.Message));

            BatchReport report = BatchRunner.Run(files, outputDir!, mapping, opts, progress, commonRootDirectory: commonRoot);
            var (jsonPath, mdPath) = report.SaveReports(outputDir!);

            Console.WriteLine(new string('=', 80));
            Console.WriteLine($"Batch Complete ({(report.DryRun ? "DRY-RUN" : "PATCH")}): {report.TotalFiles} file(s), {report.DurationMs} ms");
            Console.WriteLine($"Patched={report.PatchedCount} | WorksharedSkipped={report.SkippedWorksharedCount} | CollisionSkipped={report.SkippedCollisionCount} | IncompatibleSkipped={report.SkippedIncompatibleCount} | NoMatches={report.NoMatchesCount} | Errors={report.ErrorCount}");
            foreach (var item in report.Items)
            {
                Console.WriteLine($"  [{item.Status}] {Path.GetFileName(item.SourceFile)}: repl={item.TotalReplacements}, renamed={item.RenamedCount}, sec={item.SecondaryCachesUpdated}, quar={item.QuarantinedCount}, {item.DurationMs} ms{(item.ErrorMessage != null ? " — " + item.ErrorMessage : string.Empty)}");
            }
            Console.WriteLine($"Batch JSON report: {jsonPath}");
            Console.WriteLine($"Batch MD report:   {mdPath}");
            Console.WriteLine(new string('=', 80));

            return report.ErrorCount > 0 ? 1 : 0;
        }

        private static int RunSyncDescriptions(string[] args)
        {
            string? inputPath = null;
            string? fopPath = null;
            string? outputPath = null;
            string? reportPath = null;
            bool recursive = false;
            var opts = new DescriptionSyncOptions();

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--input" && i + 1 < args.Length) inputPath = args[++i];
                else if ((a == "--sp-file" || a == "--fop") && i + 1 < args.Length) fopPath = args[++i];
                else if ((a == "--output" || a == "--output-dir") && i + 1 < args.Length) outputPath = args[++i];
                else if (a == "--report" && i + 1 < args.Length) reportPath = args[++i];
                else if (a == "--recursive") recursive = true;
                else if (a == "--dry-run") opts.DryRun = true;
                else if (a == "--allow-workshared") opts.AllowWorkshared = true;
                else if (a == "--overwrite-empty-descriptions") opts.OverwriteWithEmpty = true;
                else if (!a.StartsWith("-", StringComparison.Ordinal) && inputPath == null) inputPath = a;
                else throw new ArgumentException($"Unexpected argument: '{a}'.");
            }

            if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(fopPath))
            {
                throw new ArgumentException("Required arguments: --input <rvt|dir> --sp-file <sp.txt> [--output <out|dir>].");
            }
            if (!opts.DryRun && string.IsNullOrWhiteSpace(outputPath))
            {
                throw new ArgumentException("--output is required unless --dry-run is specified.");
            }

            bool isSingleFile = File.Exists(inputPath!);
            if (isSingleFile && (!string.IsNullOrWhiteSpace(outputPath) && !Directory.Exists(outputPath!) && Path.HasExtension(outputPath!) || opts.DryRun))
            {
                var progress = new SyncProgress<PatchProgress>(p => Console.Error.WriteLine(p.Message));
                DescriptionSyncReport rep = RvtGuidPatcher.SyncDescriptionsFromFop(
                    inputPath!,
                    outputPath ?? $"{inputPath}.dryrun",
                    fopPath!,
                    opts,
                    progress);

                Console.WriteLine(new string('=', 84));
                Console.WriteLine($"Sync Descriptions ({rep.Status}): {rep.SrcRvt} -> {rep.DstRvt}");
                Console.WriteLine($"Active params: {rep.ActiveParamsCount} | Updated: {rep.UpdatedCount} | NoChange: {rep.NoChangeCount} | SkippedEmptyGuard: {rep.SkippedEmptyGuardCount} | SkippedIncompatible: {rep.SkippedIncompatibleCount} | NotInSPFile: {rep.NotInFopCount}");
                Console.WriteLine($"Envelopes updated: {rep.EnvelopesUpdated} | Verified: {rep.Verified} | Global/Latest SHA-256 unchanged: {string.Equals(rep.GlobalLatestSha256Before, rep.GlobalLatestSha256After, StringComparison.Ordinal)} | Duration: {rep.DurationMs} ms");
                foreach (var w in rep.Warnings.Take(20)) Console.WriteLine($"WARNING: {w}");
                foreach (var item in rep.Items.Where(x => x.Action == "UPDATED").Take(30))
                {
                    Console.WriteLine($"  [UPDATED] eid={item.ElementId} {item.Name} ({item.Guid}): '{item.OldDescription}' -> '{item.NewDescription}'");
                }
                Console.WriteLine(new string('=', 84));

                if (!string.IsNullOrWhiteSpace(reportPath))
                {
                    WriteUtf8(reportPath!, rep.ToJson());
                    Console.WriteLine($"Description sync JSON report written to: {reportPath}");
                }
                return 0;
            }

            List<string> files = BatchRunner.DiscoverFiles(inputPath!, recursive);
            if (files.Count == 0)
            {
                throw new InvalidOperationException($"No .rvt / .rte / .rfa files found in '{inputPath}'.");
            }

            string outDir = outputPath ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(inputPath!)) ?? ".", "desc_synced_out");
            string? commonRoot = Directory.Exists(inputPath) ? Path.GetFullPath(inputPath!) : null;
            var batchProgress = new SyncProgress<BatchProgress>(p => Console.Error.WriteLine(p.Message));
            BatchReport batchReport = BatchRunner.RunSyncDescriptions(files, outDir, fopPath!, opts, batchProgress, commonRootDirectory: commonRoot);
            var (jsonPath, mdPath) = batchReport.SaveReports(outDir);

            Console.WriteLine(new string('=', 80));
            Console.WriteLine($"Batch Description Sync ({(batchReport.DryRun ? "DRY-RUN" : "APPLIED")}): {batchReport.TotalFiles} file(s), {batchReport.DurationMs} ms");
            foreach (var item in batchReport.Items)
            {
                Console.WriteLine($"  [{item.Status}] {Path.GetFileName(item.SourceFile)}: desc_updated={item.DescriptionsUpdated}, quar={item.QuarantinedCount}, {item.DurationMs} ms{(item.ErrorMessage != null ? " — " + item.ErrorMessage : string.Empty)}");
            }
            Console.WriteLine($"Batch JSON report: {jsonPath}");
            Console.WriteLine($"Batch MD report:   {mdPath}");
            Console.WriteLine(new string('=', 80));
            return batchReport.ErrorCount > 0 ? 1 : 0;
        }

        private static void WriteUtf8(string path, string content)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }

        private sealed class SyncProgress<T> : IProgress<T>
        {
            private readonly Action<T> _handler;
            public SyncProgress(Action<T> handler) => _handler = handler;
            public void Report(T value) => _handler(value);
        }
    }
}
