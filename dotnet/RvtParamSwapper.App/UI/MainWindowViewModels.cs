using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;

namespace RvtParamSwapper.App.UI
{
    public sealed class LoadedModelRowViewModel
    {
        public LoadedModelRowViewModel(MultiModelFileSummary summary)
        {
            Summary = summary ?? throw new ArgumentNullException(nameof(summary));
            WorksharingLabel = summary.IsWorkshared ? "Workshared" : "Not enabled";
            WorksharingBackground = new SolidColorBrush(
                summary.IsWorkshared ? Color.FromRgb(254, 243, 199) : Color.FromRgb(220, 252, 231));
            WorksharingForeground = new SolidColorBrush(
                summary.IsWorkshared ? Color.FromRgb(180, 83, 9) : Color.FromRgb(22, 101, 52));
        }

        public MultiModelFileSummary Summary { get; }
        public string FilePath => Summary.FilePath;
        public string FileName => Summary.FileName;
        public string RevitVersion => Summary.RevitVersion;
        public int ActiveRecordsCount => Summary.ActiveRecordsCount;
        public int HistoricalRecordsCount => Summary.HistoricalRecordsCount;
        public string FileSizeDisplay => Summary.FileSizeDisplay;
        public string WorksharingLabel { get; }
        public Brush WorksharingBackground { get; }
        public Brush WorksharingForeground { get; }
    }

    public sealed class CandidateOption : INotifyPropertyChanged
    {
        private bool _isSelectable = true;
        private string _displayText = string.Empty;
        private string _disabledReason = string.Empty;

        public CandidateOption(FopParameter? parameter)
        {
            Parameter = parameter;
            DisplayText = parameter == null ? "— Not selected —" : $"{parameter.Name} ({parameter.Guid})";
        }

        public FopParameter? Parameter { get; }
        public bool IsImportedErrorEntry { get; private set; }
        public string ImportErrorBadgeLabel { get; private set; } = "Import Error";

        public bool IsSelectable
        {
            get => _isSelectable;
            set
            {
                if (_isSelectable != value)
                {
                    _isSelectable = value;
                    OnPropertyChanged();
                }
            }
        }

        public string DisplayText
        {
            get => _displayText;
            set
            {
                if (_displayText != value)
                {
                    _displayText = value;
                    OnPropertyChanged();
                }
            }
        }

        public string DisabledReason
        {
            get => _disabledReason;
            set
            {
                if (_disabledReason != value)
                {
                    _disabledReason = value;
                    OnPropertyChanged();
                }
            }
        }

        public static CandidateOption CreateUnselectedPlaceholder() => new CandidateOption(null);

        public static CandidateOption CreateImportedError(MappingEntry entry, string badgeLabel, string errorReason)
        {
            var label = string.IsNullOrWhiteSpace(entry.NewName) ? entry.NewGuid : $"{entry.NewName} ({entry.NewGuid})";
            return new CandidateOption(new FopParameter
            {
                Guid = entry.NewGuid,
                Name = entry.NewName ?? entry.NewGuid,
                DataType = entry.DataType ?? "UNKNOWN"
            })
            {
                IsImportedErrorEntry = true,
                ImportErrorBadgeLabel = badgeLabel,
                IsSelectable = false,
                DisabledReason = errorReason,
                DisplayText = $"⚠ {label} [{badgeLabel}]"
            };
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
        }
    }

    public sealed class MappingRowViewModel : INotifyPropertyChanged
    {
        private readonly Action<MappingRowViewModel> _onChanged;
        private CandidateOption? _selectedCandidate;
        private bool _hasFopLoaded;
        private MappingRowEvaluation _evaluation = new MappingRowEvaluation();
        private string _statusLabel = "Unassigned";
        private string _statusDetail = string.Empty;
        private Brush _statusBackground = new SolidColorBrush(Color.FromRgb(241, 245, 249));
        private Brush _statusForeground = new SolidColorBrush(Color.FromRgb(71, 85, 105));

        public MappingRowViewModel(ProjectSharedParameter projectParam, Action<MappingRowViewModel> onChanged)
        {
            ProjectParam = projectParam ?? throw new ArgumentNullException(nameof(projectParam));
            _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
            Candidates = new ObservableCollection<CandidateOption>
            {
                CandidateOption.CreateUnselectedPlaceholder()
            };
            _selectedCandidate = Candidates[0];
        }

        public ProjectSharedParameter ProjectParam { get; }
        public ObservableCollection<CandidateOption> Candidates { get; }
        public MappingEntry? PendingImportedEntry { get; set; }

        public bool IsProcessedInSession { get; private set; }
        public string? ProcessedTooltip { get; private set; }
        public string TargetGuid => SelectedCandidate?.Parameter?.Guid ?? string.Empty;

        public void SetProcessedMarker(ProcessedParameterInfo? info)
        {
            IsProcessedInSession = info != null;
            ProcessedTooltip = info?.TooltipText;
            OnPropertyChanged(nameof(IsProcessedInSession));
            OnPropertyChanged(nameof(ProcessedTooltip));
        }

        public string GuidAndGroupDisplay
        {
            get
            {
                var parts = new List<string> { ProjectParam.Guid };
                if (!string.IsNullOrWhiteSpace(ProjectParam.GroupName))
                {
                    parts.Add(ProjectParam.GroupName);
                }
                if (!ProjectParam.IsActive)
                {
                    parts.Add("Historical");
                }
                return string.Join("  •  ", parts);
            }
        }

        public bool HasDescription => !string.IsNullOrWhiteSpace(ProjectParam.Description);

        public string? DescriptionTooltip => string.IsNullOrWhiteSpace(ProjectParam.Description)
            ? null
            : $"Description: {ProjectParam.Description}";

        public string TargetSortKey =>
            SelectedCandidate?.Parameter == null
                ? string.Empty
                : (SelectedCandidate.Parameter.Name ?? string.Empty);

        public string StatusSortKey => _evaluation.Scenario switch
        {
            MappingScenario.Error => "0_" + _statusLabel,
            MappingScenario.Unassigned when _evaluation.HasWarning => "05_" + _statusLabel,
            MappingScenario.Unassigned => "1_Unassigned",
            MappingScenario.RenameOnly => "2_RenameOnly",
            MappingScenario.UpdateDescriptionOnly => "25_UpdateDescription",
            MappingScenario.GuidOnly => "3_GuidOnly",
            MappingScenario.GuidAndName => "4_GuidAndName",
            MappingScenario.AlreadyMatchesFop => "5_AlreadyMatches",
            _ => "9_" + _statusLabel
        };

        public string StatusTooltip =>
            string.IsNullOrWhiteSpace(_statusDetail)
                ? "Click badge for details"
                : $"{_statusDetail}\n\n(Click badge to pin details)";

        public bool HasFopLoaded
        {
            get => _hasFopLoaded;
            set
            {
                if (_hasFopLoaded != value)
                {
                    _hasFopLoaded = value;
                    OnPropertyChanged();
                }
            }
        }

        public CandidateOption? SelectedCandidate
        {
            get => _selectedCandidate;
            set
            {
                if (!ReferenceEquals(_selectedCandidate, value))
                {
                    _selectedCandidate = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(TargetSortKey));
                    OnPropertyChanged(nameof(TargetGuid));
                    _onChanged(this);
                }
            }
        }

        public void SetSelectedCandidateSilent(CandidateOption? value)
        {
            _selectedCandidate = value;
            OnPropertyChanged(nameof(SelectedCandidate));
            OnPropertyChanged(nameof(TargetSortKey));
            OnPropertyChanged(nameof(TargetGuid));
        }

        public MappingRowEvaluation Evaluation => _evaluation;
        public MappingScenario Scenario => _evaluation.Scenario;
        public bool IsExportable => _evaluation.IsExportable;
        public bool HasError => _evaluation.HasError;

        public string StatusLabel
        {
            get => _statusLabel;
            private set { _statusLabel = value; OnPropertyChanged(); }
        }

        public string StatusDetail
        {
            get => _statusDetail;
            private set { _statusDetail = value; OnPropertyChanged(); }
        }

        public Brush StatusBackground
        {
            get => _statusBackground;
            private set { _statusBackground = value; OnPropertyChanged(); }
        }

        public Brush StatusForeground
        {
            get => _statusForeground;
            private set { _statusForeground = value; OnPropertyChanged(); }
        }

        public void ApplyEvaluation(MappingRowEvaluation eval)
        {
            _evaluation = eval;
            StatusLabel = eval.StatusLabel;
            StatusDetail = eval.DetailMessage;
            OnPropertyChanged(nameof(StatusSortKey));
            OnPropertyChanged(nameof(StatusTooltip));

            if (eval.Scenario == MappingScenario.Error)
            {
                StatusBackground = new SolidColorBrush(Color.FromRgb(254, 226, 226));
                StatusForeground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            }
            else if (eval.HasWarning && eval.Scenario == MappingScenario.Unassigned)
            {
                StatusBackground = new SolidColorBrush(Color.FromRgb(254, 243, 199));
                StatusForeground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
            }
            else
            {
                switch (eval.Scenario)
                {
                    case MappingScenario.AlreadyMatchesFop:
                        StatusBackground = new SolidColorBrush(Color.FromRgb(220, 252, 231));
                        StatusForeground = new SolidColorBrush(Color.FromRgb(22, 101, 52));
                        break;
                    case MappingScenario.UpdateDescriptionOnly:
                        StatusBackground = new SolidColorBrush(Color.FromRgb(204, 251, 241));
                        StatusForeground = new SolidColorBrush(Color.FromRgb(15, 118, 110));
                        break;
                    case MappingScenario.GuidOnly:
                        StatusBackground = new SolidColorBrush(Color.FromRgb(219, 234, 254));
                        StatusForeground = new SolidColorBrush(Color.FromRgb(29, 78, 216));
                        break;
                    case MappingScenario.RenameOnly:
                        StatusBackground = new SolidColorBrush(Color.FromRgb(254, 243, 199));
                        StatusForeground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
                        break;
                    case MappingScenario.GuidAndName:
                        StatusBackground = new SolidColorBrush(Color.FromRgb(237, 233, 254));
                        StatusForeground = new SolidColorBrush(Color.FromRgb(109, 40, 217));
                        break;
                    default:
                        StatusBackground = new SolidColorBrush(Color.FromRgb(241, 245, 249));
                        StatusForeground = new SolidColorBrush(Color.FromRgb(71, 85, 105));
                        break;
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
        }
    }

    public sealed class BatchItemRowViewModel
    {
        public BatchItemRowViewModel(BatchItemResult item)
        {
            Item = item ?? throw new ArgumentNullException(nameof(item));
            FileName = Path.GetFileName(item.SourceFile);
            OutputFileName = string.IsNullOrWhiteSpace(item.OutputFile) ? string.Empty : Path.GetFileName(item.OutputFile);
            bool renamedOutput = !string.IsNullOrWhiteSpace(OutputFileName) &&
                                 !string.Equals(FileName, OutputFileName, StringComparison.OrdinalIgnoreCase) &&
                                 (item.StatusKind == BatchFileStatus.Patched || item.StatusKind == BatchFileStatus.DryRunPassed);
            FileDisplay = renamedOutput ? $"{FileName} -> {OutputFileName}" : FileName;
            GuidReplacementsCount = Math.Max(
                0,
                item.TotalReplacements - item.RenamedCount - item.SecondaryCachesUpdated - item.DescriptionsUpdated);

            VerifiedDisplay = item.StatusKind switch
            {
                BatchFileStatus.Patched => "✓ Verified",
                BatchFileStatus.DryRunPassed => "Dry-Run OK",
                _ => "-"
            };

            DurationDisplay = $"{item.DurationMs} ms";
            TooltipText = $"Source: {item.SourceFile}\nOutput: {item.OutputFile}" +
                          (string.IsNullOrWhiteSpace(item.ErrorMessage) ? string.Empty : $"\nNote: {item.ErrorMessage}");

            (StatusBackground, StatusForeground) = item.StatusKind switch
            {
                BatchFileStatus.Patched => (new SolidColorBrush(Color.FromRgb(220, 252, 231)), new SolidColorBrush(Color.FromRgb(22, 101, 52))),
                BatchFileStatus.DryRunPassed => (new SolidColorBrush(Color.FromRgb(219, 234, 254)), new SolidColorBrush(Color.FromRgb(29, 78, 216))),
                BatchFileStatus.SkippedWorkshared or BatchFileStatus.SkippedCollision or BatchFileStatus.SkippedIncompatible
                    => (new SolidColorBrush(Color.FromRgb(254, 243, 199)), new SolidColorBrush(Color.FromRgb(180, 83, 9))),
                BatchFileStatus.Error => (new SolidColorBrush(Color.FromRgb(254, 226, 226)), new SolidColorBrush(Color.FromRgb(185, 28, 28))),
                _ => (new SolidColorBrush(Color.FromRgb(241, 245, 249)), new SolidColorBrush(Color.FromRgb(71, 85, 105)))
            };

            var details = new List<string>
            {
                $"Source: {item.SourceFile}",
                $"Output: {item.OutputFile}",
                $"Matched Parameters: {item.MatchedCount}",
                $"GUID Replacements: {GuidReplacementsCount}",
                $"Renamed Parameters: {item.RenamedCount}",
                $"Schedules/Tags Updated: {item.SecondaryCachesUpdated}",
                $"Descriptions Updated: {item.DescriptionsUpdated}",
                $"Quarantined (Incompatible): {item.QuarantinedCount}",
                $"Skipped (Missing in File): {item.SkippedMissingCount}",
                $"Duration: {item.DurationMs} ms"
            };
            if (!string.IsNullOrWhiteSpace(item.ErrorMessage))
            {
                details.Add($"\nMessage:\n{item.ErrorMessage}");
            }
            if (item.Warnings.Count > 0)
            {
                details.Add($"\nWarnings ({item.Warnings.Count}):\n• " + string.Join("\n• ", item.Warnings.Take(10)));
            }
            if (!string.IsNullOrWhiteSpace(item.ManualMigrationReport))
            {
                details.Add($"\nQuarantine Report:\n{item.ManualMigrationReport}");
            }
            PopupDetail = string.Join("\n", details);
        }

        public BatchItemResult Item { get; }
        public string FileName { get; }
        public string OutputFileName { get; }
        public string FileDisplay { get; }
        public string Status => Item.Status;
        public int GuidReplacementsCount { get; }
        public int RenamedCount => Item.RenamedCount;
        public int SecondaryCachesUpdated => Item.SecondaryCachesUpdated;
        public int DescriptionsUpdated => Item.DescriptionsUpdated;
        public int QuarantinedCount => Item.QuarantinedCount;
        public string VerifiedDisplay { get; }
        public string DurationDisplay { get; }
        public string TooltipText { get; }
        public string PopupDetail { get; }
        public Brush StatusBackground { get; }
        public Brush StatusForeground { get; }
    }
}
