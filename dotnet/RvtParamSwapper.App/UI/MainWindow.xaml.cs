using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using RvtParamSwapper.App.Services;
using RvtParamSwapper.Core.Binary;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;
using WinForms = System.Windows.Forms;

namespace RvtParamSwapper.App.UI
{
    public partial class MainWindow : Window
    {
        private static readonly HashSet<string> SupportedModelExtensions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".rvt", ".rte", ".rfa" };

        private static readonly string AppVersion = ResolveAppVersion();

        private static readonly Dictionary<string, (string Title, string Body)> HelpTopics =
            new Dictionary<string, (string Title, string Body)>(StringComparer.Ordinal)
            {
                ["AppOverview"] = (
                    $"About RVT Shared Parameter Swapper v{AppVersion}",
                    "Safe offline binary swapper for SharedParameterElement GUIDs, names, descriptions, schedules, and tag labels in closed .rvt, .rte, and .rfa files.\n\n" +
                    "• Supports Autodesk Revit 2020–2027 out of the box, plus built-in offline calibration for Revit 2028+.\n" +
                    "• Source files are NEVER modified in-place; patched outputs are always written to separate copies in the Output Folder.\n" +
                    "• Always open patched copies in Autodesk Revit with 'Audit' checked before releasing to production.\n" +
                    "• Source code & updates: " + AppLinks.RepositoryUrl),
                ["AddFiles"] = (
                    "Add Closed Files",
                    "Select one or more closed Revit files (.rvt, .rte, or .rfa) to scan offline without starting Revit."),
                ["AddFolder"] = (
                    "Add Folder (Recursive)",
                    "Scans the chosen folder and all its subfolders recursively for .rvt, .rte, and .rfa files.\n\n" +
                    "Revit auto-backup files (*.0001.rvt, *.0002.rfa, etc.) are automatically ignored."),
                ["FopFile"] = (
                    "Target Shared Parameter File (.txt)",
                    "Your standard Autodesk Revit Shared Parameter (.txt) file defining the target GUIDs, names, data types, and descriptions."),
                ["AutoMatch"] = (
                    "Auto-Match Modes (By Name / By GUID)",
                    "Choose the matching strategy from the Auto-Match dropdown:\n\n" +
                    "• By Name... — matches parameters by exact name, prefix/group normalization, and fuzzy similarity to migrate models onto a new Shared Parameter File.\n" +
                    "• By GUID... — matches strictly by existing GUID to rename parameters or sync descriptions without changing GUIDs (already up-to-date parameters are skipped automatically).\n\n" +
                    "You can switch modes and review or adjust checkboxes inside the preview dialog before applying."),
                ["ImportMapping"] = (
                    "Import Mapping (.json / .csv)",
                    "Loads an existing mapping file into the grid. Parameters not present in the loaded files remain unaffected."),
                ["ExportMapping"] = (
                    "Export Mapping (.json / .csv)",
                    "Saves the currently ready parameter assignments to a reusable JSON or CSV mapping spec."),
                ["KeepExistingDescriptionIfEmpty"] = (
                    "Keep Existing Description if Empty in Shared Parameter File",
                    "By default, your Shared Parameter File (.txt) is treated as the single source of truth: if a parameter's DESCRIPTION in the .txt file is empty, any existing tooltip in the model will be cleared.\n\n" +
                    "Check this option to preserve existing descriptions inside your Revit models whenever the Shared Parameter File entry is empty.\n\n" +
                    "(Schedule column headers, tag label previews, and non-empty Shared Parameter File descriptions are always updated automatically.)"),
                ["OutputFolder"] = (
                    "Output Folder (Copy-Only Safety)",
                    "Folder where each run writes patched copies (preserving original filenames) and batch reports into a fresh sequential subfolder (Pass_01, Pass_02, ...). Original files remain untouched.")
            };

        private static string ResolveAppVersion()
        {
            var attr = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            if (attr != null && !string.IsNullOrWhiteSpace(attr.InformationalVersion))
            {
                int plusIdx = attr.InformationalVersion.IndexOf('+');
                return plusIdx > 0
                    ? attr.InformationalVersion.Substring(0, plusIdx)
                    : attr.InformationalVersion;
            }
            var ver = typeof(MainWindow).Assembly.GetName().Version;
            return ver != null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "1.0.3";
        }

        private AppSettings _settings;
        private bool _isInitializingUi = true;
        private bool _isSuppressingRowChanges;
        private bool _isScanning;
        private bool _isBatchRunning;
        private bool _hasUnsupportedVersionError;
        private int? _calibrationTargetYear;
        private string? _calibrationTargetModelPath;

        private readonly IterativePassSession _session = new IterativePassSession();
        private readonly ObservableCollection<LoadedModelRowViewModel> _loadedFiles = new ObservableCollection<LoadedModelRowViewModel>();

        private ProjectSnapshot? _currentSnapshot;
        private int _crossFileConflictsCount;
        private FopDocument? _fopDocument;
        private string? _currentFopPath;

        private readonly ObservableCollection<MappingRowViewModel> _rows = new ObservableCollection<MappingRowViewModel>();
        private readonly ICollectionView _rowsView;
        private Dictionary<string, ProjectSharedParameter> _projectByGuid =
            new Dictionary<string, ProjectSharedParameter>(StringComparer.Ordinal);

        private CancellationTokenSource? _scanCts;
        private CancellationTokenSource? _batchCts;

        public MainWindow()
        {
            InitializeComponent();
            TxtAppVersion.Text = $"v{AppVersion}";
            _settings = AppSettings.Load();

            LstLoadedFilesPopup.ItemsSource = _loadedFiles;

            _rowsView = CollectionViewSource.GetDefaultView(_rows);
            _rowsView.Filter = FilterMappingRow;
            GridMapping.ItemsSource = _rowsView;

            ApplySettingsToUi();
            _isInitializingUi = false;

            AutoDetectAndLoadInitialFop();
            UpdateActionButtonsState();
        }

        private void ApplySettingsToUi()
        {
            ChkKeepExistingDescriptionIfEmpty.IsChecked = _settings.KeepExistingDescriptionIfEmpty;

            if (!string.IsNullOrWhiteSpace(_settings.LastOutputDirectory))
            {
                TxtOutputFolder.Text = _settings.LastOutputDirectory;
            }
            else
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                TxtOutputFolder.Text = Path.Combine(docs, "RvtParamSwapper_Output");
            }
        }

        private void AutoDetectAndLoadInitialFop()
        {
            string? candidate = null;
            if (!string.IsNullOrWhiteSpace(_settings.LastFopPath) && File.Exists(_settings.LastFopPath))
            {
                candidate = _settings.LastFopPath;
            }
            else
            {
                candidate = RevitIniLocator.FindSharedParametersFile();
            }

            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                LoadFopFile(candidate!, silentOnError: true);
            }
        }

        private void PersistSettings()
        {
            if (_isInitializingUi) return;
            _settings.SettingsVersion = AppSettings.CurrentSettingsVersion;
            _settings.LastFopPath = _currentFopPath;
            _settings.LastOutputDirectory = (TxtOutputFolder.Text ?? string.Empty).Trim();
            _settings.KeepExistingDescriptionIfEmpty = ChkKeepExistingDescriptionIfEmpty.IsChecked == true;
            _settings.Save();
        }

        #region Header & Navigation

        private void BtnGitHub_Click(object sender, RoutedEventArgs e)
        {
            Process.Start(new ProcessStartInfo(AppLinks.RepositoryUrl) { UseShellExecute = true });
        }

        private void HelpButton_Click(object sender, RoutedEventArgs e)
        {
            HelpPopupHelper.ShowByKey(sender, HelpTopics);
        }

        private void BtnWorksharedBadge_Click(object sender, RoutedEventArgs e)
        {
            var win = new WorksharedNoticeWindow(requireConfirmation: false) { Owner = this };
            win.ShowDialog();
        }

        private void BtnFilesSummary_Click(object sender, RoutedEventArgs e)
        {
            FilesListPopup.IsOpen = !FilesListPopup.IsOpen;
        }

        #endregion

        #region File Loading & Scanning

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && e.Key == Key.F)
            {
                TxtMappingSearch.Focus();
                TxtMappingSearch.SelectAll();
                e.Handled = true;
            }
        }

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private async void Window_Drop(object sender, DragEventArgs e)
        {
            if (_isBatchRunning) return;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped || dropped.Length == 0) return;

            var fopDrop = dropped.FirstOrDefault(p =>
                File.Exists(p) && string.Equals(Path.GetExtension(p), ".txt", StringComparison.OrdinalIgnoreCase));

            var discoveredModels = new List<string>();
            foreach (string entry in dropped)
            {
                if (Directory.Exists(entry))
                {
                    discoveredModels.AddRange(BatchRunner.DiscoverFiles(entry, recursive: true));
                }
                else if (File.Exists(entry) && SupportedModelExtensions.Contains(Path.GetExtension(entry)))
                {
                    discoveredModels.Add(Path.GetFullPath(entry));
                }
            }

            if (fopDrop != null)
            {
                LoadFopFile(fopDrop, silentOnError: false);
            }

            if (discoveredModels.Count > 0)
            {
                await AddAndScanPathsAsync(discoveredModels);
            }
        }

        private async void BtnAddFiles_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Closed Revit Files (.rvt / .rte / .rfa)",
                Filter = "Revit Files (*.rvt;*.rte;*.rfa)|*.rvt;*.rte;*.rfa|Projects (*.rvt)|*.rvt|Templates (*.rte)|*.rte|Families (*.rfa)|*.rfa|All Files (*.*)|*.*",
                Multiselect = true,
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
            {
                await AddAndScanPathsAsync(dlg.FileNames);
            }
        }

        private async void BtnAddFolder_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new WinForms.FolderBrowserDialog
            {
                Description = "Select a folder containing .rvt / .rte / .rfa files (scanned recursively)",
                ShowNewFolderButton = false
            };
            if (dlg.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
            {
                var found = BatchRunner.DiscoverFiles(dlg.SelectedPath, recursive: true);
                if (found.Count == 0)
                {
                    MessageBox.Show(this, "No .rvt, .rte, or .rfa files were found in the selected folder.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                await AddAndScanPathsAsync(found);
            }
        }

        private async void BtnRemoveLoadedFile_Click(object sender, RoutedEventArgs e)
        {
            if (_isScanning || _isBatchRunning) return;
            if (sender is Button btn && btn.Tag is string pathToRemove)
            {
                _session.RemoveOriginal(pathToRemove);
                FilesListPopup.IsOpen = false;
                await RescanLoadedPathsAsync();
            }
        }

        private void BtnClearFiles_Click(object sender, RoutedEventArgs e)
        {
            if (_isScanning || _isBatchRunning) return;
            _scanCts?.Cancel();
            _session.Clear();
            _loadedFiles.Clear();
            _currentSnapshot = null;
            _crossFileConflictsCount = 0;
            _projectByGuid.Clear();
            _rows.Clear();
            TxtMappingSearch.Clear();

            EmptyDropZonePanel.Visibility = Visibility.Visible;
            LoadedSummaryPanel.Visibility = Visibility.Collapsed;
            BtnWorksharedBadge.Visibility = Visibility.Collapsed;
            BannerModelWarnings.Visibility = Visibility.Collapsed;
            BannerVersionNotice.Visibility = Visibility.Collapsed;
            BtnCalibrateVersion.Visibility = Visibility.Collapsed;
            _hasUnsupportedVersionError = false;
            _calibrationTargetYear = null;
            _calibrationTargetModelPath = null;
            ColMappingFiles.Visibility = Visibility.Collapsed;
            RefreshMappingSummaryText();
            UpdateActionButtonsState();
        }

        private async Task AddAndScanPathsAsync(IEnumerable<string> newPaths)
        {
            bool anyAdded = false;
            foreach (string raw in newPaths)
            {
                if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw)) continue;
                string full = Path.GetFullPath(raw);
                if (!SupportedModelExtensions.Contains(Path.GetExtension(full))) continue;
                if (_session.AddOriginal(full))
                {
                    anyAdded = true;
                }
            }

            if (anyAdded || _loadedFiles.Count != _session.OriginalPaths.Count)
            {
                await RescanLoadedPathsAsync();
            }
        }

        private async Task RescanLoadedPathsAsync(bool preserveSelections = true)
        {
            if (_session.OriginalPaths.Count == 0)
            {
                BtnClearFiles_Click(this, new RoutedEventArgs());
                return;
            }

            _scanCts?.Cancel();
            _scanCts = new CancellationTokenSource();
            var ct = _scanCts.Token;

            _isScanning = true;
            _hasUnsupportedVersionError = false;
            _calibrationTargetYear = null;
            _calibrationTargetModelPath = null;
            BannerVersionNotice.Visibility = Visibility.Collapsed;
            BtnCalibrateVersion.Visibility = Visibility.Collapsed;
            EmptyDropZonePanel.Visibility = Visibility.Collapsed;
            LoadedSummaryPanel.Visibility = Visibility.Visible;
            TxtScanStatus.Text = $"Scanning {_session.OriginalPaths.Count} file(s)...";
            UpdateActionButtonsState();

            var pairs = _session.GetEffectiveFilePairs();
            var effectivePaths = pairs.Select(p => p.EffectivePath).ToList();
            var progress = new Progress<(int Current, int Total, string Message)>(p =>
            {
                TxtScanStatus.Text = p.Message;
            });

            try
            {
                var aggResult = await Task.Run(
                    () => MultiModelParameterAggregator.AggregateFiles(effectivePaths, includeHistorical: false, progress, ct),
                    ct);

                var origByEffective = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in pairs)
                {
                    origByEffective[Path.GetFullPath(pair.EffectivePath)] = pair.OriginalPath;
                }
                for (int i = 0; i < aggResult.Files.Count; i++)
                {
                    var summary = aggResult.Files[i];
                    string fullSummaryPath = Path.GetFullPath(summary.FilePath);
                    if (origByEffective.TryGetValue(fullSummaryPath, out var origPath))
                    {
                        summary.FilePath = origPath;
                    }
                    else if (i < pairs.Count)
                    {
                        summary.FilePath = pairs[i].OriginalPath;
                    }
                }

                _currentSnapshot = aggResult.Snapshot;
                _crossFileConflictsCount = aggResult.CrossFileConflictsCount;

                _loadedFiles.Clear();
                foreach (var f in aggResult.Files)
                {
                    _loadedFiles.Add(new LoadedModelRowViewModel(f));
                }

                UpdateLoadedFilesSummaryDisplay(aggResult);
                RebuildMappingRowsFromSnapshot(aggResult.Snapshot, preserveSelections);

                if (aggResult.Warnings.Count > 0 || aggResult.CrossFileConflictsCount > 0)
                {
                    var warnLines = new List<string>();
                    if (aggResult.CrossFileConflictsCount > 0)
                    {
                        warnLines.Add($"{aggResult.CrossFileConflictsCount} GUID(s) have cross-file type conflicts (flagged in grid; Auto-Match skips them).");
                    }
                    warnLines.AddRange(aggResult.Warnings.Take(3));
                    TxtModelWarnings.Text = string.Join("  •  ", warnLines);
                    BannerModelWarnings.Visibility = Visibility.Visible;
                }
                else
                {
                    BannerModelWarnings.Visibility = Visibility.Collapsed;
                }

                UpdateContextualVersionBanner(aggResult);

                // Suggest sensible default Output Folder if current folder hasn't been customized yet or still doesn't exist
                if (string.IsNullOrWhiteSpace(TxtOutputFolder.Text) && _session.OriginalPaths.Count > 0 && string.IsNullOrWhiteSpace(_settings.LastOutputDirectory))
                {
                    string? baseDir = Path.GetDirectoryName(_session.OriginalPaths[0]);
                    if (!string.IsNullOrWhiteSpace(baseDir))
                    {
                        TxtOutputFolder.Text = Path.Combine(baseDir!, "_patched_output");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                TxtScanStatus.Text = "Scan cancelled";
            }
            catch (UnsupportedRevitVersionException ex)
            {
                _hasUnsupportedVersionError = true;
                _currentSnapshot = null;
                _crossFileConflictsCount = 0;
                _projectByGuid.Clear();
                _rows.Clear();
                TxtFilesSummary.Text = $"{_session.OriginalPaths.Count} file(s) — Unsupported Revit version ▾";
                BannerModelWarnings.Visibility = Visibility.Collapsed;
                BannerVersionNotice.Background = new SolidColorBrush(Color.FromRgb(254, 242, 242));
                BannerVersionNotice.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 165, 165));
                TxtVersionNotice.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                TxtVersionNotice.Text = ex.Message;
                BtnCalibrateVersion.Visibility = Visibility.Collapsed;
                BannerVersionNotice.Visibility = Visibility.Visible;
                RefreshMappingSummaryText();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to scan files:\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isScanning = false;
                if (!_isScanning)
                {
                    TxtScanStatus.Text = string.Empty;
                }
                UpdateActionButtonsState();
            }
        }

        private void UpdateLoadedFilesSummaryDisplay(MultiModelAggregationResult agg)
        {
            int fileCount = agg.Files.Count;
            int totalActive = agg.Snapshot.Parameters.Count;
            var versions = agg.Files.Select(f => f.RevitVersion).Where(v => !string.IsNullOrWhiteSpace(v) && v != "Unknown").Distinct().ToList();
            string verPart = versions.Count > 0 ? $"Revit {string.Join("/", versions)}" : "Revit ?";

            if (fileCount == 1)
            {
                var single = agg.Files[0];
                TxtFilesSummary.Text = $"{single.FileName}  —  {verPart} • {single.FileSizeDisplay} • {totalActive} active param(s) ▾";
            }
            else
            {
                TxtFilesSummary.Text = $"{fileCount} files loaded  —  {verPart} • {totalActive} unique active param(s) ▾";
            }

            ColMappingFiles.Visibility = fileCount > 1 ? Visibility.Visible : Visibility.Collapsed;
            BtnWorksharedBadge.Visibility = agg.Snapshot.IsWorkshared ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateContextualVersionBanner(MultiModelAggregationResult agg)
        {
            var uncalibratedFile = agg.Files.FirstOrDefault(f =>
                string.Equals(f.ProfileSource, "Uncalibrated", StringComparison.OrdinalIgnoreCase) ||
                (f.RevitYear.HasValue && f.RevitYear.Value > RevitVersionProfileRegistry.MaxBuiltInRevitYear &&
                 !RevitVersionProfileRegistry.TryGetProfile(f.RevitYear.Value, out _)));

            var unknownParam = agg.Snapshot.Parameters.FirstOrDefault(p =>
                !string.IsNullOrEmpty(p.FopDataType) &&
                p.FopDataType.StartsWith("UNKNOWN:", StringComparison.OrdinalIgnoreCase));

            if (uncalibratedFile == null && unknownParam == null)
            {
                BannerVersionNotice.Visibility = Visibility.Collapsed;
                BtnCalibrateVersion.Visibility = Visibility.Collapsed;
                _calibrationTargetYear = null;
                _calibrationTargetModelPath = null;
                return;
            }

            var targetFile = uncalibratedFile ?? agg.Files.FirstOrDefault(f =>
                f.RevitYear.HasValue && f.RevitYear.Value > RevitVersionProfileRegistry.MaxBuiltInRevitYear) ?? agg.Files.FirstOrDefault();

            _calibrationTargetYear = targetFile?.RevitYear;
            _calibrationTargetModelPath = targetFile?.FilePath;

            if (_calibrationTargetYear.HasValue && _calibrationTargetYear.Value <= RevitVersionProfileRegistry.MaxBuiltInRevitYear && uncalibratedFile == null)
            {
                // Built-in 2020-2027 model cleanly calibrated; only surface if truly unknown types remain
                BannerVersionNotice.Visibility = Visibility.Collapsed;
                BtnCalibrateVersion.Visibility = Visibility.Collapsed;
                return;
            }

            string yearLabel = _calibrationTargetYear.HasValue ? _calibrationTargetYear.Value.ToString() : "New";
            BannerVersionNotice.Background = new SolidColorBrush(Color.FromRgb(255, 251, 235));
            BannerVersionNotice.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 211, 77));
            TxtVersionNotice.Foreground = new SolidColorBrush(Color.FromRgb(146, 64, 14));
            TxtVersionNotice.Text = unknownParam != null
                ? $"Autodesk Revit {yearLabel} reported unrecognized parameter type(s). Run offline calibration with the matching Shared Parameter File (.txt) to learn its binary class tags."
                : $"Autodesk Revit {yearLabel} has no calibrated binary profile yet. Calibrate it once using a closed model and its Shared Parameter File (.txt).";

            BtnCalibrateVersion.Content = $"Calibrate Revit {yearLabel}...";
            BtnCalibrateVersion.Visibility = Visibility.Visible;
            BannerVersionNotice.Visibility = Visibility.Visible;
        }

        private async void BtnCalibrateVersion_Click(object sender, RoutedEventArgs e)
        {
            var win = new CalibrateVersionWindow(_calibrationTargetModelPath, _currentFopPath)
            {
                Owner = this
            };
            if (win.ShowDialog() == true && _session.OriginalPaths.Count > 0)
            {
                await RescanLoadedPathsAsync();
            }
        }

        #endregion

        #region Shared Parameter File Loading

        private void BtnBrowseFop_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Revit Shared Parameter File (.txt)",
                Filter = "Shared Parameter Files (*.txt)|*.txt|All Files (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) == true)
            {
                LoadFopFile(dlg.FileName, silentOnError: false);
            }
        }

        private void LoadFopFile(string path, bool silentOnError)
        {
            try
            {
                var doc = FopParser.ParseFile(path);
                _fopDocument = doc;
                _currentFopPath = Path.GetFullPath(path);
                TxtFopPath.Text = _currentFopPath;

                FopStatusBadge.Background = new SolidColorBrush(Color.FromRgb(220, 252, 231));
                FopStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(134, 239, 172));
                TxtFopStatus.Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52));
                TxtFopStatus.Text = $"{doc.Parameters.Count} params loaded";

                PersistSettings();
                PopulateCandidatesOnAllRows();
                ReevaluateAllRows();
            }
            catch (Exception ex)
            {
                _fopDocument = null;
                FopStatusBadge.Background = new SolidColorBrush(Color.FromRgb(254, 226, 226));
                FopStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 165, 165));
                TxtFopStatus.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                TxtFopStatus.Text = "SP File parse error";

                if (!silentOnError)
                {
                    MessageBox.Show(this, $"Could not parse Shared Parameter File:\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            UpdateActionButtonsState();
        }

        #endregion

        #region Mapping Grid & Evaluation

        private void RebuildMappingRowsFromSnapshot(ProjectSnapshot snapshot, bool preserveSelections = true)
        {
            var previousSelections = preserveSelections
                ? _rows
                    .Where(r => r.SelectedCandidate?.Parameter != null && GuidNormalizer.TryNormalize(r.ProjectParam.Guid, out _))
                    .ToDictionary(
                        r => GuidNormalizer.Normalize(r.ProjectParam.Guid),
                        r => r.SelectedCandidate!.Parameter!.Guid,
                        StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);

            _isSuppressingRowChanges = true;
            try
            {
                _rows.Clear();
                _projectByGuid = new Dictionary<string, ProjectSharedParameter>(StringComparer.Ordinal);

                foreach (var p in snapshot.Parameters.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (GuidNormalizer.TryNormalize(p.Guid, out var norm) && !_projectByGuid.ContainsKey(norm))
                    {
                        _projectByGuid[norm] = p;
                    }
                    var row = new MappingRowViewModel(p, OnRowSelectionChanged);
                    if (_session.TryGetProcessedInfo(p.Guid, out var procInfo))
                    {
                        row.SetProcessedMarker(procInfo);
                    }
                    _rows.Add(row);
                }

                PopulateCandidatesOnAllRows();

                if (preserveSelections && _fopDocument != null && previousSelections.Count > 0)
                {
                    foreach (var row in _rows)
                    {
                        if (GuidNormalizer.TryNormalize(row.ProjectParam.Guid, out var pNorm) &&
                            previousSelections.TryGetValue(pNorm, out var targetGuid))
                        {
                            var match = row.Candidates.FirstOrDefault(c =>
                                c.Parameter != null &&
                                string.Equals(c.Parameter.Guid, targetGuid, StringComparison.OrdinalIgnoreCase) &&
                                c.IsSelectable);
                            if (match != null)
                            {
                                row.SelectedCandidate = match;
                            }
                        }
                    }
                }
            }
            finally
            {
                _isSuppressingRowChanges = false;
            }

            ReevaluateAllRows();
        }

        private void PopulateCandidatesOnAllRows()
        {
            _isSuppressingRowChanges = true;
            try
            {
                foreach (var row in _rows)
                {
                    row.HasFopLoaded = _fopDocument != null;
                    string? prevTargetGuid = row.SelectedCandidate?.Parameter?.Guid;

                    row.Candidates.Clear();
                    row.Candidates.Add(CandidateOption.CreateUnselectedPlaceholder());

                    if (_fopDocument != null)
                    {
                        foreach (var fopParam in _fopDocument.Parameters)
                        {
                            if (MappingValidator.IsTypeCompatible(row.ProjectParam, fopParam, out _))
                            {
                                row.Candidates.Add(new CandidateOption(fopParam));
                            }
                        }
                    }

                    CandidateOption? restored = null;
                    if (!string.IsNullOrWhiteSpace(prevTargetGuid))
                    {
                        restored = row.Candidates.FirstOrDefault(c =>
                            c.Parameter != null &&
                            string.Equals(c.Parameter.Guid, prevTargetGuid, StringComparison.OrdinalIgnoreCase));
                    }
                    row.SelectedCandidate = restored ?? row.Candidates[0];
                }
            }
            finally
            {
                _isSuppressingRowChanges = false;
            }
        }

        private void OnRowSelectionChanged(MappingRowViewModel changedRow)
        {
            if (_isSuppressingRowChanges) return;
            ReevaluateAllRows();
        }

        private void ReevaluateAllRows()
        {
            if (_rows.Count == 0)
            {
                RefreshMappingSummaryText();
                UpdateActionButtonsState();
                return;
            }

            const bool updateDescriptions = true;
            bool overwriteEmpty = ChkKeepExistingDescriptionIfEmpty.IsChecked != true;

            var assignedNewToOld = new Dictionary<string, string>(StringComparer.Ordinal);
            var targetUsageCounts = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var row in _rows)
            {
                var target = row.SelectedCandidate?.Parameter;
                if (target != null && GuidNormalizer.TryNormalize(target.Guid, out var tNorm) &&
                    GuidNormalizer.TryNormalize(row.ProjectParam.Guid, out var pNorm))
                {
                    if (!assignedNewToOld.ContainsKey(tNorm))
                    {
                        assignedNewToOld[tNorm] = pNorm;
                    }
                    targetUsageCounts[tNorm] = targetUsageCounts.TryGetValue(tNorm, out int cnt) ? cnt + 1 : 1;
                }
            }

            _isSuppressingRowChanges = true;
            try
            {
                foreach (var row in _rows)
                {
                    row.HasFopLoaded = _fopDocument != null;

                    // Refresh candidate option availability text/enablement
                    if (_fopDocument != null)
                    {
                        foreach (var opt in row.Candidates)
                        {
                            if (opt.Parameter == null || opt.IsImportedErrorEntry) continue;
                            var avail = MappingValidator.EvaluateCandidate(
                                row.ProjectParam,
                                opt.Parameter,
                                _projectByGuid,
                                assignedNewToOld,
                                updateDescriptions,
                                overwriteEmpty);
                            opt.IsSelectable = avail.IsSelectable;
                            opt.DisabledReason = avail.DisabledReason;
                            opt.DisplayText = avail.DisplayText;
                        }
                    }

                    FopParameter? selectedTarget = row.SelectedCandidate?.Parameter;
                    if (row.SelectedCandidate != null && row.SelectedCandidate.IsImportedErrorEntry)
                    {
                        var importErr = new MappingRowEvaluation
                        {
                            Scenario = MappingScenario.Error,
                            PatchName = false,
                            IsExportable = false,
                            StatusLabel = row.SelectedCandidate.ImportErrorBadgeLabel,
                            DetailMessage = row.SelectedCandidate.DisabledReason
                        };
                        row.ApplyEvaluation(importErr);
                    }
                    else
                    {
                        var eval = MappingValidator.EvaluateAssignment(
                            row.ProjectParam,
                            selectedTarget,
                            _projectByGuid,
                            targetUsageCounts,
                            updateDescriptions,
                            overwriteEmpty);
                        row.ApplyEvaluation(eval);
                    }
                }
            }
            finally
            {
                _isSuppressingRowChanges = false;
            }

            _rowsView.Refresh();
            RefreshMappingSummaryText();
            UpdateActionButtonsState();
        }

        private bool FilterMappingRow(object obj)
        {
            if (obj is not MappingRowViewModel row) return false;

            string filterMode = (CmbMappingFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All";
            bool modeMatch = filterMode switch
            {
                "Ready" => row.IsExportable,
                "Unassigned" => row.Scenario == MappingScenario.Unassigned,
                "Matched" => row.IsExportable || row.Scenario == MappingScenario.AlreadyMatchesFop,
                "Issues" => row.HasError || row.Evaluation.HasWarning,
                _ => true
            };
            if (!modeMatch) return false;

            string search = (TxtMappingSearch.Text ?? string.Empty).Trim();
            return ParameterSearchMatcher.Matches(
                search,
                row.ProjectParam.Name,
                row.ProjectParam.Guid,
                row.ProjectParam.TypeDisplay,
                row.ProjectParam.GroupName,
                row.TargetSortKey,
                row.TargetGuid,
                row.StatusLabel);
        }

        private void MappingFilter_Changed(object sender, EventArgs e)
        {
            if (_rowsView != null)
            {
                _rowsView.Refresh();
                RefreshMappingSummaryText();
            }
        }

        private void BtnClearMappingSearch_Click(object sender, RoutedEventArgs e)
        {
            TxtMappingSearch.Clear();
            TxtMappingSearch.Focus();
        }

        private void TxtMappingSearch_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(TxtMappingSearch.Text))
            {
                TxtMappingSearch.Clear();
                e.Handled = true;
            }
        }

        private void BtnMappingStatus_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is MappingRowViewModel row)
            {
                HelpPopupHelper.ShowInfo(btn, row.ProjectParam.Name, row.StatusDetail);
            }
        }

        private void RefreshMappingSummaryText()
        {
            if (_rows.Count == 0)
            {
                TxtMappingSummary.Text = "Add closed .rvt / .rte / .rfa files and select a Shared Parameter File (.txt) to configure parameter mapping.";
                return;
            }

            int total = _rows.Count;
            int visibleCount = _rowsView != null ? _rowsView.Cast<object>().Count() : total;
            string filterMode = (CmbMappingFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All";
            bool isFiltered = !string.IsNullOrWhiteSpace(TxtMappingSearch.Text) ||
                              !string.Equals(filterMode, "All", StringComparison.Ordinal);
            string prefix = isFiltered ? $"Showing {visibleCount} of {total}   |   " : string.Empty;

            int ready = _rows.Count(r => r.IsExportable);
            int guidSwap = _rows.Count(r => r.IsExportable && r.Scenario == MappingScenario.GuidOnly);
            int renameOnly = _rows.Count(r => r.IsExportable && r.Scenario == MappingScenario.RenameOnly);
            int guidAndName = _rows.Count(r => r.IsExportable && r.Scenario == MappingScenario.GuidAndName);
            int descOnly = _rows.Count(r => r.IsExportable && r.Scenario == MappingScenario.UpdateDescriptionOnly);
            int already = _rows.Count(r => r.Scenario == MappingScenario.AlreadyMatchesFop);
            int unassigned = _rows.Count(r => r.Scenario == MappingScenario.Unassigned);
            int errors = _rows.Count(r => r.HasError);

            TxtMappingSummary.Text =
                $"{prefix}Total: {total}   |   Ready: {ready} (GUID: {guidSwap}, Rename: {renameOnly}, GUID+Name: {guidAndName}, Desc: {descOnly})   |   " +
                $"Already Matches: {already}   |   Unassigned: {unassigned}   |   Errors: {errors}";
        }

        #endregion

        #region Auto-Match, Import, Export, Clear

        private void BtnAutoMatch_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSnapshot == null || _fopDocument == null) return;
            if (BtnAutoMatch.ContextMenu != null)
            {
                BtnAutoMatch.ContextMenu.PlacementTarget = BtnAutoMatch;
                BtnAutoMatch.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                BtnAutoMatch.ContextMenu.IsOpen = true;
            }
        }

        private void MenuAutoMatchByName_Click(object sender, RoutedEventArgs e)
        {
            OpenAutoMatchDialog(AutoMatchMode.ByName);
        }

        private void MenuAutoMatchByGuid_Click(object sender, RoutedEventArgs e)
        {
            OpenAutoMatchDialog(AutoMatchMode.ByGuid);
        }

        private void OpenAutoMatchDialog(AutoMatchMode initialMode)
        {
            if (_currentSnapshot == null || _fopDocument == null) return;

            var alreadyAssignedProj = new HashSet<string>(StringComparer.Ordinal);
            var alreadyClaimedFop = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in _rows)
            {
                if (row.SelectedCandidate?.Parameter != null &&
                    !row.SelectedCandidate.IsImportedErrorEntry &&
                    GuidNormalizer.TryNormalize(row.ProjectParam.Guid, out var pGuid) &&
                    GuidNormalizer.TryNormalize(row.SelectedCandidate.Parameter.Guid, out var fGuid))
                {
                    alreadyAssignedProj.Add(pGuid);
                    alreadyClaimedFop.Add(fGuid);
                }
            }

            const bool updateDesc = true;
            bool overwriteEmpty = ChkKeepExistingDescriptionIfEmpty.IsChecked != true;

            var win = new AutoMatchWindow(
                _currentSnapshot.Parameters,
                _fopDocument,
                alreadyAssignedProj,
                alreadyClaimedFop,
                updateDesc,
                overwriteEmpty,
                initialMode)
            {
                Owner = this
            };

            if (win.ShowDialog() == true && win.SelectedSuggestions.Count > 0)
            {
                var byProjGuid = win.SelectedSuggestions
                    .Where(s => GuidNormalizer.TryNormalize(s.ProjectParam.Guid, out _))
                    .ToDictionary(s => GuidNormalizer.Normalize(s.ProjectParam.Guid), s => s.TargetFop.Guid, StringComparer.Ordinal);

                _isSuppressingRowChanges = true;
                try
                {
                    foreach (var row in _rows)
                    {
                        if (GuidNormalizer.TryNormalize(row.ProjectParam.Guid, out var pGuid) &&
                            byProjGuid.TryGetValue(pGuid, out var targetGuid))
                        {
                            var opt = row.Candidates.FirstOrDefault(c =>
                                c.Parameter != null &&
                                string.Equals(c.Parameter.Guid, targetGuid, StringComparison.OrdinalIgnoreCase));
                            if (opt != null)
                            {
                                row.SelectedCandidate = opt;
                            }
                        }
                    }
                }
                finally
                {
                    _isSuppressingRowChanges = false;
                }

                ReevaluateAllRows();
            }
        }

        private void BtnImportMapping_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Import Mapping (.json / .csv)",
                Filter = "Mapping Files (*.json;*.csv)|*.json;*.csv|JSON (*.json)|*.json|CSV (*.csv)|*.csv",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                var spec = MappingSpec.LoadFromFile(dlg.FileName);

                // If Shared Parameter File wasn't loaded yet, try target_fop_path from mapping
                if (_fopDocument == null && !string.IsNullOrWhiteSpace(spec.TargetFopPath) && File.Exists(spec.TargetFopPath))
                {
                    LoadFopFile(spec.TargetFopPath!, silentOnError: true);
                }

                if (_rows.Count == 0)
                {
                    MessageBox.Show(this, "Mapping file parsed cleanly. Add closed .rvt / .rte / .rfa files first to apply entries in the grid.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var byOldGuid = spec.Mappings
                    .Where(m => GuidNormalizer.TryNormalize(m.OldGuid, out _))
                    .ToDictionary(m => GuidNormalizer.Normalize(m.OldGuid), m => m, StringComparer.Ordinal);

                int applied = 0;
                int errors = 0;

                _isSuppressingRowChanges = true;
                try
                {
                    foreach (var row in _rows)
                    {
                        if (!GuidNormalizer.TryNormalize(row.ProjectParam.Guid, out var pNorm) ||
                            !byOldGuid.TryGetValue(pNorm, out var entry))
                        {
                            continue;
                        }

                        // Remove prior synthetic import error entries
                        for (int i = row.Candidates.Count - 1; i >= 0; i--)
                        {
                            if (row.Candidates[i].IsImportedErrorEntry)
                            {
                                row.Candidates.RemoveAt(i);
                            }
                        }

                        var match = _fopDocument != null
                            ? row.Candidates.FirstOrDefault(c =>
                                c.Parameter != null &&
                                GuidNormalizer.TryNormalize(c.Parameter.Guid, out var cg) &&
                                GuidNormalizer.TryNormalize(entry.NewGuid, out var ng) &&
                                string.Equals(cg, ng, StringComparison.Ordinal))
                            : null;

                        if (match != null)
                        {
                            row.SelectedCandidate = match;
                            applied++;
                        }
                        else if (_fopDocument != null &&
                                 GuidNormalizer.TryNormalize(entry.NewGuid, out var ng2) &&
                                 _fopDocument.ByGuid.TryGetValue(ng2, out var incompatFop))
                        {
                            var errOpt = CandidateOption.CreateImportedError(
                                entry,
                                "Type Error",
                                $"Target '{incompatFop.Name}' has incompatible DATATYPE ({incompatFop.DataType}) for project param '{row.ProjectParam.FopDataType}'.");
                            row.Candidates.Add(errOpt);
                            row.SelectedCandidate = errOpt;
                            errors++;
                        }
                        else
                        {
                            string badge = _fopDocument == null ? "No SP File Loaded" : "Missing in SP File";
                            var errOpt = CandidateOption.CreateImportedError(
                                entry,
                                badge,
                                _fopDocument == null
                                    ? "Load a Shared Parameter File (.txt) to validate this imported target GUID."
                                    : $"Target GUID {entry.NewGuid} was not found in loaded Shared Parameter File '{_currentFopPath}'.");
                            row.Candidates.Add(errOpt);
                            row.SelectedCandidate = errOpt;
                            errors++;
                        }
                    }
                }
                finally
                {
                    _isSuppressingRowChanges = false;
                }

                ReevaluateAllRows();
                MessageBox.Show(this, $"Imported mapping: {applied} matched in grid, {errors} unresolved/flagged.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to import mapping:\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnExportMapping_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var spec = BuildMappingSpec(includeOnlyReady: true);
                if (spec.Mappings.Count == 0)
                {
                    MessageBox.Show(this, "No ready parameter mappings to export.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var dlg = new SaveFileDialog
                {
                    Title = "Export Mapping Spec (.json / .csv)",
                    Filter = "JSON Files (*.json)|*.json|CSV Files (*.csv)|*.csv",
                    FileName = "mapping.json"
                };
                if (dlg.ShowDialog(this) == true)
                {
                    if (string.Equals(Path.GetExtension(dlg.FileName), ".csv", StringComparison.OrdinalIgnoreCase))
                    {
                        spec.SaveCsv(dlg.FileName);
                    }
                    else
                    {
                        spec.SaveJson(dlg.FileName);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not export mapping:\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnClearMappings_Click(object sender, RoutedEventArgs e)
        {
            _isSuppressingRowChanges = true;
            try
            {
                foreach (var row in _rows)
                {
                    for (int i = row.Candidates.Count - 1; i >= 0; i--)
                    {
                        if (row.Candidates[i].IsImportedErrorEntry)
                        {
                            row.Candidates.RemoveAt(i);
                        }
                    }
                    row.SelectedCandidate = row.Candidates[0];
                }
            }
            finally
            {
                _isSuppressingRowChanges = false;
            }
            ReevaluateAllRows();
        }

        private MappingSpec BuildMappingSpec(bool includeOnlyReady)
        {
            var spec = new MappingSpec
            {
                SchemaVersion = "1.0",
                SourceProject = _session.OriginalPaths.Count == 1 ? Path.GetFileName(_session.OriginalPaths[0]) : $"{_session.OriginalPaths.Count} files",
                RevitVersion = _currentSnapshot?.RevitVersion,
                TargetFopPath = _currentFopPath,
                Options = new MappingOptions
                {
                    UpdateScheduleHeaders = true,
                    UpdateTagLabelPreviews = true,
                    UpdateDescriptions = true
                }
            };

            foreach (var row in _rows)
            {
                if (includeOnlyReady && !row.IsExportable) continue;
                var target = row.SelectedCandidate?.Parameter;
                if (target == null) continue;

                spec.Mappings.Add(new MappingEntry
                {
                    OldGuid = GuidNormalizer.Normalize(row.ProjectParam.Guid),
                    NewGuid = GuidNormalizer.Normalize(target.Guid),
                    OldName = row.ProjectParam.Name,
                    NewName = target.Name,
                    DataType = row.ProjectParam.FopDataType,
                    ElementId = _session.OriginalPaths.Count <= 1 ? row.ProjectParam.ElementId : (long?)null,
                    PatchName = row.Evaluation.PatchName
                });
            }

            return spec.ValidateAndNormalize();
        }

        #endregion

        #region Output, Options & Execution

        private void KeepExistingDescriptionIfEmpty_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializingUi) return;
            PersistSettings();
            ReevaluateAllRows();
        }

        private void TxtOutputFolder_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isInitializingUi) return;
            PersistSettings();
            UpdateActionButtonsState();
        }

        private void BtnBrowseOutput_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new WinForms.FolderBrowserDialog
            {
                Description = "Select Output Folder for Patched Copies",
                ShowNewFolderButton = true,
                SelectedPath = TxtOutputFolder.Text
            };
            if (dlg.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
            {
                TxtOutputFolder.Text = dlg.SelectedPath;
            }
        }

        private void UpdateActionButtonsState()
        {
            bool busy = _isScanning || _isBatchRunning;
            int fileCount = _session.OriginalPaths.Count;
            bool hasModels = fileCount > 0;
            bool hasFop = _fopDocument != null;

            int readyCount = _rows.Count(r => r.IsExportable);
            int errorCount = _rows.Count(r => r.HasError);
            bool hasSelection = _rows.Any(r => r.SelectedCandidate?.Parameter != null);
            bool hasOutputDir = !string.IsNullOrWhiteSpace(TxtOutputFolder.Text);

            BtnAddFilesEmpty.IsEnabled = !busy;
            BtnAddFolderEmpty.IsEnabled = !busy;
            BtnAddFilesCompact.IsEnabled = !busy;
            BtnAddFolderCompact.IsEnabled = !busy;
            BtnClearFiles.IsEnabled = !busy && hasModels;
            BtnBrowseFop.IsEnabled = !busy;
            BtnBrowseOutput.IsEnabled = !busy;

            BtnAutoMatch.IsEnabled = !busy && hasModels && hasFop;
            BtnImportMapping.IsEnabled = !busy;
            BtnExportMapping.IsEnabled = !busy && readyCount > 0 && errorCount == 0;
            BtnClearMappings.IsEnabled = !busy && hasSelection;

            string copyNoun = fileCount == 1 ? "Copy" : "Copies";
            string paramNoun = readyCount == 1 ? "param" : "params";
            BtnPatchCopies.Content = hasModels
                ? $"Patch {fileCount} {copyNoun} ({readyCount} {paramNoun})"
                : "Patch Copies";

            bool canRun = !busy && !_hasUnsupportedVersionError && hasModels && readyCount > 0 && errorCount == 0 && hasOutputDir;
            BtnPatchCopies.IsEnabled = canRun;

            if (busy)
            {
                BtnPatchCopies.ToolTip = "Operation in progress...";
            }
            else if (_hasUnsupportedVersionError)
            {
                BtnPatchCopies.ToolTip = "Remove unsupported Revit (< 2020) file(s) before patching.";
            }
            else if (!hasModels)
            {
                BtnPatchCopies.ToolTip = "Add at least one closed .rvt, .rte, or .rfa file first.";
            }
            else if (errorCount > 0)
            {
                BtnPatchCopies.ToolTip = $"Resolve {errorCount} row error(s) before patching.";
            }
            else if (readyCount == 0)
            {
                BtnPatchCopies.ToolTip = "Assign at least one ready parameter mapping (GUID swap, Rename, GUID+Name, or Update Description).";
            }
            else if (!hasOutputDir)
            {
                BtnPatchCopies.ToolTip = "Choose an Output Folder for the patched copies.";
            }
            else
            {
                BtnPatchCopies.ToolTip = $"Creates patched copies of all {fileCount} file(s) in '{TxtOutputFolder.Text}'. Original files remain untouched.";
            }
        }

        private async void BtnPatchCopies_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSnapshot?.IsWorkshared == true)
            {
                var notice = new WorksharedNoticeWindow(requireConfirmation: true) { Owner = this };
                if (notice.ShowDialog() != true)
                {
                    return;
                }
            }

            await RunBatchAsync();
        }

        private void BtnCancelBatch_Click(object sender, RoutedEventArgs e)
        {
            _batchCts?.Cancel();
            BtnCancelBatch.IsEnabled = false;
            TxtBatchProgress.Text = "Cancelling...";
        }

        private async Task RunBatchAsync()
        {
            string outDir = (TxtOutputFolder.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(outDir))
            {
                MessageBox.Show(this, "Please choose an Output Folder first.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            MappingSpec spec;
            try
            {
                spec = BuildMappingSpec(includeOnlyReady: true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Invalid mapping specification:\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (spec.Mappings.Count == 0)
            {
                MessageBox.Show(this, "No ready parameter mappings to run.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var files = _session.OriginalPaths.ToList();
            string? commonRoot = ComputeCommonDirectory(files);
            var (passNumber, passOutDir) = BatchRunner.AllocateNextPassDirectory(outDir);
            var batchInputs = _session.BuildBatchInputs(passOutDir, commonRoot, out var missingWorkingFiles);

            if (missingWorkingFiles.Count > 0)
            {
                string sampleMissing = string.Join("\n", missingWorkingFiles.Take(3).Select(p => $"• {p}"));
                if (missingWorkingFiles.Count > 3)
                {
                    sampleMissing += $"\n• ... (+{missingWorkingFiles.Count - 3} more)";
                }

                MessageBox.Show(
                    this,
                    "A working copy from a previous pass was deleted or moved:\n\n" +
                    $"{sampleMissing}\n\n" +
                    "Please remove and re-add the affected original model file(s) to start a fresh pass.",
                    Title,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var options = new PatchOptions
            {
                DryRun = false,
                AllowWorkshared = true,
                PatchSameLengthNames = true,
                PatchVariableLengthNames = true,
                UpdateScheduleHeaders = true,
                UpdateTagLabelPreviews = true,
                UpdateDescriptions = true,
                OverwriteEmptyDescriptions = ChkKeepExistingDescriptionIfEmpty.IsChecked != true,
                FopPath = _currentFopPath,
                SkipMissing = true,
                SkipIncompatible = true
            };

            _batchCts?.Cancel();
            _batchCts = new CancellationTokenSource();
            var ct = _batchCts.Token;

            _isBatchRunning = true;
            BatchProgressPanel.Visibility = Visibility.Visible;
            BtnCancelBatch.IsEnabled = true;
            PbarBatch.Value = 0;
            TxtBatchProgress.Text = $"Patching Pass {passNumber}...";
            TxtBatchProgress.ToolTip = TxtBatchProgress.Text;
            UpdateActionButtonsState();

            var progress = new Progress<BatchProgress>(p =>
            {
                PbarBatch.Value = p.OverallPercent;
                TxtBatchProgress.Text = p.Message;
                TxtBatchProgress.ToolTip = p.Message;
            });

            try
            {
                var report = await Task.Run(() =>
                {
                    var rep = BatchRunner.Run(batchInputs, passOutDir, spec, options, progress, ct);
                    rep.SaveReports(passOutDir);
                    return rep;
                }, ct);

                bool anyPatched = _session.RecordPassResults(report, spec, passNumber);
                if (anyPatched)
                {
                    TxtBatchProgress.Text = $"Refreshing parameters after Pass {passNumber}...";
                    TxtBatchProgress.ToolTip = TxtBatchProgress.Text;
                    PbarBatch.Value = 98;
                    await RescanLoadedPathsAsync(preserveSelections: false);
                }

                string? quarantinePath = FindFirstQuarantineReportPath(report, passOutDir);

                var summaryWin = new PatchSummaryWindow(report, quarantinePath)
                {
                    Owner = this
                };
                summaryWin.ShowDialog();
            }
            catch (OperationCanceledException)
            {
                MessageBox.Show(this, "Operation cancelled.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Batch operation failed:\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isBatchRunning = false;
                BatchProgressPanel.Visibility = Visibility.Collapsed;
                UpdateActionButtonsState();
            }
        }

        private static string? FindFirstQuarantineReportPath(BatchReport report, string outDir)
        {
            if (report.DryRun || !Directory.Exists(outDir)) return null;
            if (!report.Items.Any(i => i.QuarantinedCount > 0)) return null;
            return Directory.EnumerateFiles(outDir, "*_manual_migration_required.md", SearchOption.AllDirectories)
                .FirstOrDefault();
        }

        private static string? ComputeCommonDirectory(IReadOnlyList<string> filePaths)
        {
            if (filePaths.Count <= 1) return null;
            var dirs = filePaths
                .Select(p => Path.GetDirectoryName(Path.GetFullPath(p)))
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Select(d => d!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (dirs.Count <= 1) return null;

            string[][] parts = dirs.Select(d => d.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).ToArray();
            int minLen = parts.Min(p => p.Length);
            var common = new List<string>();

            for (int i = 0; i < minLen; i++)
            {
                string segment = parts[0][i];
                if (parts.All(p => string.Equals(p[i], segment, StringComparison.OrdinalIgnoreCase)))
                {
                    common.Add(segment);
                }
                else
                {
                    break;
                }
            }

            if (common.Count <= 1) return null; // drive root only
            return string.Join(Path.DirectorySeparatorChar.ToString(), common);
        }

        private void Window_Closing(object? sender, CancelEventArgs e)
        {
            PersistSettings();
            _scanCts?.Cancel();
            _batchCts?.Cancel();
        }

        #endregion
    }
}
