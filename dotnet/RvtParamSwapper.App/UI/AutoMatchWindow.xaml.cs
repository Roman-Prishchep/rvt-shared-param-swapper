using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;

namespace RvtParamSwapper.App.UI
{
    /// <summary>
    /// Preview dialog letting the user inspect, filter, and selectively check auto-matched parameters (including fuzzy matches).
    /// </summary>
    public partial class AutoMatchWindow : Window
    {
        private static readonly Dictionary<string, (string Title, string Body)> HelpTopics =
            new Dictionary<string, (string Title, string Body)>(StringComparer.Ordinal)
            {
                ["PreviewHelp"] = (
                    "How Auto-Match Modes & Scoring Work",
                    "Matches are searched only among type-compatible, collision-free parameters from your Shared Parameter File (rows with Cross-File Type Conflicts are excluded):\n\n" +
                    "• By GUID — matches strictly by existing GUID (100%) to rename parameters or sync descriptions without changing GUIDs.\n" +
                    "• By Name — matches by Exact Name (99–100%), Core Match stripping prefixes and group numbers (95%, e.g. ORG_01_Floor ↔ STD_08_Floor), and FuzzySharp similarity (55–93%).\n" +
                    "• All (GUID + Name) — runs GUID matching first, then name/fuzzy matching on remaining parameters.\n\n" +
                    "Parameters that already match the Shared Parameter File are skipped automatically. Matches ≥85% are checked by default."),
                ["SelectAll"] = (
                    "Select All",
                    "Checks all currently suggested matches in the preview list (including lower-confidence fuzzy matches) so they will all be applied when you click Apply Selected."),
                ["SelectHighConfidence"] = (
                    "High Confidence (≥85%)",
                    "Checks only reliable matches (GUID Match, Exact Name, and Prefix+Group Core matches ≥85%) and unchecks uncertain fuzzy guesses below 85%."),
                ["UnselectAll"] = (
                    "Unselect All",
                    "Unchecks every row in this preview list so you can manually check only specific rows you trust."),
                ["MinScore"] = (
                    "Minimum Fuzzy Score Threshold",
                    "Controls how broad or strict fuzzy candidate generation is:\n\n" +
                    "• 55% (Broad) — surfaces more distant fuzzy matches for manual review.\n" +
                    "• 70% (Balanced) — hides weak guesses while keeping clear partial matches.\n" +
                    "• 85% (Strict) — shows only GUID, Exact Name, and Prefix+Group Core matches.")
            };

        private readonly IReadOnlyList<ProjectSharedParameter> _projectParams;
        private readonly FopDocument _fopDoc;
        private readonly IReadOnlyCollection<string> _alreadyAssignedProjectGuids;
        private readonly IReadOnlyCollection<string> _alreadyClaimedFopGuids;
        private readonly bool _updateDescriptions;
        private readonly bool _overwriteEmptyDescriptions;
        private readonly ObservableCollection<AutoMatchRowViewModel> _items = new ObservableCollection<AutoMatchRowViewModel>();
        private readonly ICollectionView _itemsView;
        private AutoMatchMode _currentMode;
        private int _lastSkippedAlreadyMatching;
        private int _lastSkippedTypeMismatch;
        private bool _isSuppressingNotifications;
        private bool _isSuppressingModeSelection;

        public List<AutoMatchSuggestion> SelectedSuggestions { get; private set; } = new List<AutoMatchSuggestion>();

        public AutoMatchWindow(
            IReadOnlyList<ProjectSharedParameter> projectParams,
            FopDocument fopDoc,
            IReadOnlyCollection<string> alreadyAssignedProjectGuids,
            IReadOnlyCollection<string> alreadyClaimedFopGuids,
            bool updateDescriptions = true,
            bool overwriteEmptyDescriptions = false,
            AutoMatchMode initialMode = AutoMatchMode.All)
        {
            InitializeComponent();
            _projectParams = projectParams ?? throw new ArgumentNullException(nameof(projectParams));
            _fopDoc = fopDoc ?? throw new ArgumentNullException(nameof(fopDoc));
            _alreadyAssignedProjectGuids = alreadyAssignedProjectGuids ?? Array.Empty<string>();
            _alreadyClaimedFopGuids = alreadyClaimedFopGuids ?? Array.Empty<string>();
            _updateDescriptions = updateDescriptions;
            _overwriteEmptyDescriptions = overwriteEmptyDescriptions;
            _currentMode = initialMode;

            _itemsView = CollectionViewSource.GetDefaultView(_items);
            _itemsView.Filter = FilterRow;
            GridSuggestions.ItemsSource = _itemsView;

            _isSuppressingModeSelection = true;
            try
            {
                CmbMatchMode.SelectedIndex = initialMode switch
                {
                    AutoMatchMode.ByName => 0,
                    AutoMatchMode.ByGuid => 1,
                    _ => 2
                };
            }
            finally
            {
                _isSuppressingModeSelection = false;
            }

            ApplyModeUiState();
            LoadSuggestions(GetSelectedMinScore());
        }

        private void ApplyModeUiState()
        {
            bool isByGuid = _currentMode == AutoMatchMode.ByGuid;
            CmbMinScore.IsEnabled = !isByGuid;
            CmbMinScore.Opacity = isByGuid ? 0.5 : 1.0;
            LblMinScore.Opacity = isByGuid ? 0.5 : 1.0;

            if (isByGuid &&
                CmbFilter.SelectedItem is ComboBoxItem filterItem &&
                string.Equals(filterItem.Tag as string, "Fuzzy", StringComparison.Ordinal))
            {
                CmbFilter.SelectedIndex = 0;
            }

            switch (_currentMode)
            {
                case AutoMatchMode.ByGuid:
                    Title = "Auto-Match Preview — By GUID";
                    TxtHeaderTitle.Text = "Auto-Match Candidates Preview — By GUID";
                    TxtHeaderSubtitle.Text = "Matches strictly by existing GUID to rename parameters or sync descriptions without changing GUIDs. Parameters already matching the file are skipped.";
                    break;
                case AutoMatchMode.ByName:
                    Title = "Auto-Match Preview — By Name";
                    TxtHeaderTitle.Text = "Auto-Match Candidates Preview — By Name";
                    TxtHeaderSubtitle.Text = "Matches parameters by exact name, prefix/group core normalization (e.g. ORG_01_Floor ↔ STD_08_Floor), and fuzzy similarity. Only checked rows will be applied.";
                    break;
                default:
                    Title = "Auto-Match Preview — Review Proposed Matches";
                    TxtHeaderTitle.Text = "Auto-Match Candidates Preview";
                    TxtHeaderSubtitle.Text = "Review proposed matches found by GUID, exact name, prefix/group core normalization (e.g. ORG_01_Floor ↔ STD_08_Floor), and fuzzy similarity. Only checked rows will be applied.";
                    break;
            }
        }

        private int GetSelectedMinScore()
        {
            if (CmbMinScore.SelectedItem is ComboBoxItem item &&
                item.Tag is string tagStr &&
                int.TryParse(tagStr, out int minScore))
            {
                return minScore;
            }
            return 55;
        }

        private void LoadSuggestions(int minFuzzyScore)
        {
            _isSuppressingNotifications = true;
            try
            {
                _items.Clear();
                var result = MappingValidator.SuggestMatchesDetailed(
                    _projectParams,
                    _fopDoc,
                    _alreadyAssignedProjectGuids,
                    _alreadyClaimedFopGuids,
                    minFuzzyScore,
                    _updateDescriptions,
                    _overwriteEmptyDescriptions,
                    _currentMode);

                _lastSkippedAlreadyMatching = result.SkippedAlreadyMatchingCount;
                _lastSkippedTypeMismatch = result.SkippedTypeMismatchCount;

                foreach (var s in result.Suggestions)
                {
                    _items.Add(new AutoMatchRowViewModel(s, OnRowCheckedChanged));
                }
            }
            finally
            {
                _isSuppressingNotifications = false;
            }

            UpdateSummary();
            _itemsView.Refresh();
        }

        private void OnRowCheckedChanged()
        {
            if (_isSuppressingNotifications)
            {
                return;
            }
            UpdateSummary();
        }

        private void UpdateSummary()
        {
            int total = _items.Count;
            int checkedCount = _items.Count(i => i.IsSelected);
            int highCount = _items.Count(i => i.Suggestion.Score >= 85);

            if (_currentMode == AutoMatchMode.ByGuid)
            {
                if (total == 0)
                {
                    string baseMsg = _lastSkippedAlreadyMatching > 0
                        ? $"No differences found by GUID ({_lastSkippedAlreadyMatching} already match file)"
                        : "No matching GUIDs found in Shared Parameter File";
                    if (_lastSkippedTypeMismatch > 0)
                    {
                        baseMsg += $" | {_lastSkippedTypeMismatch} type mismatch blocked";
                    }
                    TxtSummary.Text = baseMsg;
                }
                else
                {
                    string msg = $"Found: {total} GUID match(es) | Checked: {checkedCount}";
                    if (_lastSkippedAlreadyMatching > 0)
                    {
                        msg += $" | Up to date (skipped): {_lastSkippedAlreadyMatching}";
                    }
                    if (_lastSkippedTypeMismatch > 0)
                    {
                        msg += $" | Type mismatch (blocked): {_lastSkippedTypeMismatch}";
                    }
                    TxtSummary.Text = msg;
                }
            }
            else
            {
                string msg = $"Found: {total} candidate(s) ({highCount} high confidence ≥85%) | Checked to apply: {checkedCount}";
                if (_lastSkippedAlreadyMatching > 0)
                {
                    msg += $" | Up to date (skipped): {_lastSkippedAlreadyMatching}";
                }
                TxtSummary.Text = msg;
            }

            BtnApply.Content = $"Apply Selected ({checkedCount})";
            BtnApply.IsEnabled = checkedCount > 0;
        }

        private bool FilterRow(object obj)
        {
            if (!(obj is AutoMatchRowViewModel row))
            {
                return false;
            }

            var modeTag = (CmbFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "All";
            bool modeOk = modeTag switch
            {
                "Checked" => row.IsSelected,
                "High" => row.Suggestion.Score >= 85,
                "Fuzzy" => row.Suggestion.Score < 85,
                _ => true
            };
            if (!modeOk)
            {
                return false;
            }

            var search = (TxtSearch.Text ?? string.Empty).Trim();
            if (search.Length == 0)
            {
                return true;
            }

            return row.Suggestion.ProjectParam.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   row.Suggestion.ProjectParam.Guid.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   row.Suggestion.TargetFop.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   row.Suggestion.TargetFop.Guid.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   row.Suggestion.MatchMethodLabel.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void BtnSelectAll_Click(object sender, RoutedEventArgs e)
        {
            _isSuppressingNotifications = true;
            try
            {
                foreach (var item in _items)
                {
                    item.IsSelected = true;
                }
            }
            finally
            {
                _isSuppressingNotifications = false;
            }
            UpdateSummary();
        }

        private void BtnSelectHighConfidence_Click(object sender, RoutedEventArgs e)
        {
            _isSuppressingNotifications = true;
            try
            {
                foreach (var item in _items)
                {
                    item.IsSelected = item.Suggestion.Score >= 85;
                }
            }
            finally
            {
                _isSuppressingNotifications = false;
            }
            UpdateSummary();
        }

        private void BtnUnselectAll_Click(object sender, RoutedEventArgs e)
        {
            _isSuppressingNotifications = true;
            try
            {
                foreach (var item in _items)
                {
                    item.IsSelected = false;
                }
            }
            finally
            {
                _isSuppressingNotifications = false;
            }
            UpdateSummary();
        }

        private void CmbMatchMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || _isSuppressingModeSelection)
            {
                return;
            }
            if (CmbMatchMode.SelectedItem is ComboBoxItem item && item.Tag is string tagStr)
            {
                _currentMode = tagStr switch
                {
                    "ByName" => AutoMatchMode.ByName,
                    "ByGuid" => AutoMatchMode.ByGuid,
                    _ => AutoMatchMode.All
                };
                ApplyModeUiState();
                LoadSuggestions(GetSelectedMinScore());
            }
        }

        private void CmbMinScore_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded)
            {
                return;
            }
            if (CmbMinScore.SelectedItem is ComboBoxItem item &&
                item.Tag is string tagStr &&
                int.TryParse(tagStr, out int minScore))
            {
                LoadSuggestions(minScore);
            }
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            _itemsView?.Refresh();
        }

        private void FilterChanged(object sender, SelectionChangedEventArgs e)
        {
            _itemsView?.Refresh();
        }

        private void BtnApply_Click(object sender, RoutedEventArgs e)
        {
            SelectedSuggestions = _items
                .Where(i => i.IsSelected)
                .Select(i => i.Suggestion)
                .ToList();
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            SelectedSuggestions = new List<AutoMatchSuggestion>();
            DialogResult = false;
            Close();
        }

        private void BtnHelp_Click(object sender, RoutedEventArgs e)
        {
            HelpPopupHelper.ShowByKey(sender, HelpTopics);
        }
    }

    public sealed class AutoMatchRowViewModel : INotifyPropertyChanged
    {
        private readonly Action _onCheckedChanged;
        private bool _isSelected;

        public AutoMatchRowViewModel(AutoMatchSuggestion suggestion, Action onCheckedChanged)
        {
            Suggestion = suggestion;
            _onCheckedChanged = onCheckedChanged;
            _isSelected = suggestion.IsRecommendedChecked;

            ScoreText = $"{suggestion.Score}%";
            if (suggestion.Score >= 90)
            {
                ScoreBackground = new SolidColorBrush(Color.FromRgb(220, 252, 231));
                ScoreForeground = new SolidColorBrush(Color.FromRgb(22, 101, 52));
            }
            else if (suggestion.Score >= 75)
            {
                ScoreBackground = new SolidColorBrush(Color.FromRgb(254, 243, 199));
                ScoreForeground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
            }
            else
            {
                ScoreBackground = new SolidColorBrush(Color.FromRgb(241, 245, 249));
                ScoreForeground = new SolidColorBrush(Color.FromRgb(71, 85, 105));
            }
        }

        public AutoMatchSuggestion Suggestion { get; }
        public string ScoreText { get; }
        public Brush ScoreBackground { get; }
        public Brush ScoreForeground { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnPropertyChanged();
                    _onCheckedChanged();
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
        }
    }
}
