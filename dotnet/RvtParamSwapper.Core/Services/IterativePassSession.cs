using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;

namespace RvtParamSwapper.Core.Services
{
    public sealed class ProcessedParameterInfo
    {
        public int LastPassNumber { get; set; }
        public List<string> HistoryLines { get; } = new List<string>();
        public string TooltipText => string.Join("\n", HistoryLines);
    }

    /// <summary>
    /// Tracks original user-selected files, per-file effective working copies across sequential
    /// patching passes (Pass_01, Pass_02, ...), and processed parameter history markers.
    /// </summary>
    public sealed class IterativePassSession
    {
        private readonly List<string> _originalPaths = new List<string>();
        private readonly Dictionary<string, string> _workingPathsByOriginal =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ProcessedParameterInfo> _processedByGuid =
            new Dictionary<string, ProcessedParameterInfo>(StringComparer.Ordinal);

        public IReadOnlyList<string> OriginalPaths => _originalPaths;
        public int CompletedPassCount { get; private set; }

        public bool AddOriginal(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            string full = Path.GetFullPath(path);
            if (_originalPaths.Any(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            _originalPaths.Add(full);
            return true;
        }

        public bool RemoveOriginal(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            string full = Path.GetFullPath(path);
            int removed = _originalPaths.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
            _workingPathsByOriginal.Remove(full);

            if (_originalPaths.Count == 0)
            {
                _processedByGuid.Clear();
                CompletedPassCount = 0;
            }

            return removed > 0;
        }

        public void Clear()
        {
            _originalPaths.Clear();
            _workingPathsByOriginal.Clear();
            _processedByGuid.Clear();
            CompletedPassCount = 0;
        }

        public string GetEffectivePath(string originalPath)
        {
            if (string.IsNullOrWhiteSpace(originalPath))
            {
                return string.Empty;
            }

            string full = Path.GetFullPath(originalPath);
            return _workingPathsByOriginal.TryGetValue(full, out var working) ? working : full;
        }

        public IReadOnlyList<(string OriginalPath, string EffectivePath)> GetEffectiveFilePairs()
        {
            var pairs = new List<(string OriginalPath, string EffectivePath)>(_originalPaths.Count);
            foreach (string orig in _originalPaths)
            {
                pairs.Add((orig, GetEffectivePath(orig)));
            }
            return pairs;
        }

        public List<BatchFileInput> BuildBatchInputs(
            string passOutputDirectory,
            string? originalCommonRoot,
            out List<string> missingWorkingFiles)
        {
            if (string.IsNullOrWhiteSpace(passOutputDirectory))
            {
                throw new ArgumentException("Pass output directory must not be empty.", nameof(passOutputDirectory));
            }

            missingWorkingFiles = new List<string>();
            var inputs = new List<BatchFileInput>(_originalPaths.Count);

            foreach (string orig in _originalPaths)
            {
                string eff = GetEffectivePath(orig);
                if (_workingPathsByOriginal.ContainsKey(orig) && !File.Exists(eff))
                {
                    missingWorkingFiles.Add(eff);
                }

                string dst = BatchRunner.ResolveOutputPath(orig, passOutputDirectory, originalCommonRoot);
                inputs.Add(new BatchFileInput
                {
                    SourcePath = eff,
                    OutputPath = dst,
                    OriginalSourcePath = orig
                });
            }

            return inputs;
        }

        public bool RecordPassResults(BatchReport report, MappingSpec spec, int passNumber)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (spec == null) throw new ArgumentNullException(nameof(spec));

            bool anyPatched = false;
            var allAppliedNewGuids = new HashSet<string>(StringComparer.Ordinal);

            foreach (var item in report.Items)
            {
                if (item.StatusKind == BatchFileStatus.Patched &&
                    !string.IsNullOrWhiteSpace(item.OutputFile) &&
                    File.Exists(item.OutputFile))
                {
                    anyPatched = true;
                    string orig = Path.GetFullPath(
                        string.IsNullOrWhiteSpace(item.OriginalSourceFile) ? item.SourceFile : item.OriginalSourceFile!);
                    _workingPathsByOriginal[orig] = Path.GetFullPath(item.OutputFile);

                    foreach (string g in item.AppliedNewGuids)
                    {
                        allAppliedNewGuids.Add(g);
                    }
                }
            }

            if (!anyPatched)
            {
                return false;
            }

            CompletedPassCount++;

            foreach (var entry in spec.Mappings)
            {
                if (!GuidNormalizer.TryNormalize(entry.NewGuid, out var newNorm) ||
                    !allAppliedNewGuids.Contains(newNorm))
                {
                    continue;
                }

                bool hasOldNorm = GuidNormalizer.TryNormalize(entry.OldGuid, out var oldNorm);
                bool guidChanged = !hasOldNorm || !string.Equals(oldNorm, newNorm, StringComparison.Ordinal);

                string oldName = entry.OldName ?? string.Empty;
                string newName = entry.NewName ?? string.Empty;
                bool nameChanged = !string.Equals(oldName, newName, StringComparison.Ordinal);

                string historyLine;
                if (nameChanged && guidChanged)
                {
                    historyLine = $"Pass {passNumber}: {oldName} -> {newName} (GUID & Name)";
                }
                else if (nameChanged)
                {
                    historyLine = $"Pass {passNumber}: {oldName} -> {newName} (Renamed)";
                }
                else if (guidChanged)
                {
                    historyLine = $"Pass {passNumber}: {newName} (GUID swapped)";
                }
                else
                {
                    historyLine = $"Pass {passNumber}: {newName} (Description updated)";
                }

                ProcessedParameterInfo info;
                if (hasOldNorm &&
                    !string.Equals(oldNorm, newNorm, StringComparison.Ordinal) &&
                    _processedByGuid.TryGetValue(oldNorm, out var priorInfo))
                {
                    _processedByGuid.Remove(oldNorm);
                    if (_processedByGuid.TryGetValue(newNorm, out var existingNew))
                    {
                        existingNew.HistoryLines.AddRange(priorInfo.HistoryLines);
                        info = existingNew;
                    }
                    else
                    {
                        info = priorInfo;
                        _processedByGuid[newNorm] = info;
                    }
                }
                else if (!_processedByGuid.TryGetValue(newNorm, out info!))
                {
                    info = new ProcessedParameterInfo();
                    _processedByGuid[newNorm] = info;
                }

                info.LastPassNumber = passNumber;
                info.HistoryLines.Add(historyLine);
            }

            return true;
        }

        public bool TryGetProcessedInfo(string guid, out ProcessedParameterInfo? info)
        {
            info = null;
            if (string.IsNullOrWhiteSpace(guid) || !GuidNormalizer.TryNormalize(guid, out var norm))
            {
                return false;
            }

            return _processedByGuid.TryGetValue(norm, out info);
        }
    }
}
