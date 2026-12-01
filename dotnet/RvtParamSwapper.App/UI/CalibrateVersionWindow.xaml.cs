using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using RvtParamSwapper.Core.Binary;

namespace RvtParamSwapper.App.UI
{
    public partial class CalibrateVersionWindow : Window
    {
        private RevitVersionProfile? _workingProfile;
        private CalibrationProbeResult? _lastProbe;
        private CalibrationPairResult? _lastPair;

        public RevitVersionProfile? SavedProfile { get; private set; }

        public CalibrateVersionWindow(string? initialModelPath = null, string? initialSharedParamPath = null)
        {
            InitializeComponent();

            if (!string.IsNullOrWhiteSpace(initialModelPath) && File.Exists(initialModelPath))
            {
                TxtModelPath.Text = initialModelPath;
            }
            if (!string.IsNullOrWhiteSpace(initialSharedParamPath) && File.Exists(initialSharedParamPath))
            {
                TxtSharedParamPath.Text = initialSharedParamPath;
            }

            Loaded += async (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(TxtModelPath.Text))
                {
                    await RunProbeAsync();
                }
            };
        }

        private async void BtnBrowseModel_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Autodesk Revit Model (.rvt / .rte / .rfa)",
                Filter = "Revit Files (*.rvt;*.rte;*.rfa)|*.rvt;*.rte;*.rfa|All Files (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) == true)
            {
                TxtModelPath.Text = dlg.FileName;
                await RunProbeAsync();
            }
        }

        private async void BtnProbeStructure_Click(object sender, RoutedEventArgs e)
        {
            await RunProbeAsync();
        }

        private async Task RunProbeAsync()
        {
            string modelPath = (TxtModelPath.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
            {
                MessageBox.Show(this, "Please select an existing Revit model first.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SetBusyState(true);
            TxtProbeStatus.Foreground = new SolidColorBrush(Color.FromRgb(29, 78, 216));
            TxtProbeStatus.Text = $"Probing {Path.GetFileName(modelPath)}...";

            try
            {
                CalibrationProbeResult probe = await Task.Run(() => RevitVersionCalibrator.ProbeStructure(modelPath));
                _lastProbe = probe;

                RevitVersionProfile? existingUser = null;
                if (probe.Year > RevitVersionProfileRegistry.MaxBuiltInRevitYear &&
                    RevitVersionProfileRegistry.TryGetProfile(probe.Year, out var loaded))
                {
                    existingUser = loaded;
                }

                _workingProfile = existingUser != null ? MergeProbeWithExisting(probe.Profile, existingUser) : probe.Profile;
                TxtHeaderTitle.Text = $"Calibrate Support for Autodesk Revit {probe.Year}";
                TxtProbeStatus.Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52));
                TxtProbeStatus.Text =
                    $"Revit {probe.Year} probed cleanly: Partition 0x{probe.PartitionMagic:X4}/0x{probe.PartitionChainTag:X4}, " +
                    $"{(probe.Is32BitElementId ? "32-bit" : "64-bit")} ElementIds, " +
                    $"{probe.Total0x66Chunks} chunks validated ({probe.ValidatedRecords} records, AdlerBad={probe.AdlerBadCount}).";

                RefreshProfilePreview();
            }
            catch (UnsupportedRevitVersionException ex)
            {
                _workingProfile = null;
                TxtProbeStatus.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                TxtProbeStatus.Text = ex.Message;
            }
            catch (Exception ex)
            {
                TxtProbeStatus.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                TxtProbeStatus.Text = $"Structure probe failed: {ex.Message}";
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private void BtnBrowseTxt_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Shared Parameter File (.txt)",
                Filter = "Shared Parameter Files (*.txt)|*.txt|All Files (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) == true)
            {
                TxtSharedParamPath.Text = dlg.FileName;
            }
        }

        private void BtnGenerateTemplate_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Title = "Save Calibration Shared Parameter Template (.txt)",
                Filter = "Shared Parameter Files (*.txt)|*.txt",
                FileName = "Revit_Calibration_SharedParams.txt",
                DefaultExt = ".txt"
            };
            if (dlg.ShowDialog(this) == true)
            {
                try
                {
                    string outPath = RevitVersionCalibrator.GenerateCalibrationSharedParamFile(dlg.FileName);
                    TxtSharedParamPath.Text = outPath;
                    MessageBox.Show(
                        this,
                        $"Calibration Shared Parameter File saved to:\n{outPath}\n\n" +
                        "Next steps:\n" +
                        "1. Open a blank project in Autodesk Revit (target version).\n" +
                        "2. Add the 13 calibration shared parameters and save the .rvt file.\n" +
                        "3. Select that saved .rvt file above and click 'Learn Class Tags'.",
                        Title,
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Failed to create calibration file:\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private async void BtnLearnClassTags_Click(object sender, RoutedEventArgs e)
        {
            string modelPath = (TxtModelPath.Text ?? string.Empty).Trim();
            string txtPath = (TxtSharedParamPath.Text ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
            {
                MessageBox.Show(this, "Please select an existing Revit model first.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrWhiteSpace(txtPath) || !File.Exists(txtPath))
            {
                MessageBox.Show(this, "Please select a matching Shared Parameter File (.txt) first.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SetBusyState(true);
            TxtLearnStatus.Foreground = new SolidColorBrush(Color.FromRgb(29, 78, 216));
            TxtLearnStatus.Text = "Matching GUIDs against Shared Parameter File and learning binary class tags...";

            try
            {
                RevitVersionProfile? seed = _workingProfile;
                CalibrationPairResult pair = await Task.Run(
                    () => RevitVersionCalibrator.CalibrateFromPair(modelPath, txtPath, seed));

                _lastProbe = pair.Probe;
                _lastPair = pair;
                _workingProfile = pair.Profile;

                TxtLearnStatus.Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52));
                TxtLearnStatus.Text =
                    $"Matched {pair.MatchedGuidCount} parameter GUID(s): ForgeBaseClassTag=0x{pair.LearnedForgeBaseClassTag:X4}, " +
                    $"Total learned non-Forge ClassTags={pair.TotalClassTagsCount} (+{pair.NewlyLearnedClassTagsCount} new).";

                RefreshProfilePreview();
            }
            catch (Exception ex)
            {
                TxtLearnStatus.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                TxtLearnStatus.Text = $"Calibration error: {ex.Message}";
                MessageBox.Show(this, $"Calibration failed:\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private void BtnSaveProfile_Click(object sender, RoutedEventArgs e)
        {
            if (_workingProfile == null)
            {
                return;
            }

            if (_workingProfile.Year <= RevitVersionProfileRegistry.MaxBuiltInRevitYear)
            {
                MessageBox.Show(
                    this,
                    $"Revit {_workingProfile.Year} already uses a built-in verified profile and does not need saving.",
                    Title,
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            try
            {
                string savedPath = RevitVersionProfileRegistry.SaveUserProfile(_workingProfile);
                SavedProfile = _workingProfile;
                MessageBox.Show(
                    this,
                    $"Saved calibrated profile for Revit {_workingProfile.Year} to:\n{savedPath}\n\n" +
                    "Loaded models will now be rescanned automatically.",
                    Title,
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not save user profile:\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnExportJson_Click(object sender, RoutedEventArgs e)
        {
            if (_workingProfile == null) return;
            var dlg = new SaveFileDialog
            {
                Title = "Export Calibrated Version Profile JSON",
                Filter = "JSON Files (*.json)|*.json",
                FileName = $"revit_{_workingProfile.Year}.json",
                DefaultExt = ".json"
            };
            if (dlg.ShowDialog(this) == true)
            {
                try
                {
                    File.WriteAllText(dlg.FileName, _workingProfile.ToJson(), new UTF8Encoding(false));
                    MessageBox.Show(
                        this,
                        $"Exported profile JSON to:\n{dlg.FileName}\n\nYou can attach this file to a GitHub issue to add built-in support.",
                        Title,
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Export failed:\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private static RevitVersionProfile MergeProbeWithExisting(RevitVersionProfile probed, RevitVersionProfile existing)
        {
            var merged = probed.Clone();
            if (merged.ScheduleSectionMarker == 0) merged.ScheduleSectionMarker = existing.ScheduleSectionMarker;
            if (merged.SharedParamBodyMagic == 0) merged.SharedParamBodyMagic = existing.SharedParamBodyMagic;
            if (merged.ForgeBaseClassTag == 0) merged.ForgeBaseClassTag = existing.ForgeBaseClassTag;
            merged.SetClassTagMap(existing.BuildClassTagMap());
            return merged;
        }

        private void SetBusyState(bool busy)
        {
            BtnBrowseModel.IsEnabled = !busy;
            BtnProbeStructure.IsEnabled = !busy;
            BtnBrowseTxt.IsEnabled = !busy;
            BtnGenerateTemplate.IsEnabled = !busy;
            BtnLearnClassTags.IsEnabled = !busy;
            BtnExportJson.IsEnabled = !busy && _workingProfile != null;
            BtnSaveProfile.IsEnabled = !busy && _workingProfile != null && _workingProfile.Year > RevitVersionProfileRegistry.MaxBuiltInRevitYear;
        }

        private void RefreshProfilePreview()
        {
            if (_workingProfile == null)
            {
                TxtProfileDetails.Text = string.Empty;
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine($"Revit Year:              {_workingProfile.Year}");
            sb.AppendLine($"Binary Era:              {_workingProfile.Era}");
            sb.AppendLine($"Partition Magic / Chain: 0x{_workingProfile.PartitionMagic:X4} / 0x{_workingProfile.PartitionChainTag:X4}");
            sb.AppendLine($"ElementId Width:         {(_workingProfile.Is32BitElementId ? "32-bit" : "64-bit")}");
            sb.AppendLine($"SharedParam Body Magic:  0x{_workingProfile.SharedParamBodyMagic:X4}");
            sb.AppendLine($"Description Len RelOff:  0x{_workingProfile.DescriptionLenRelativeOffset:X2}");
            sb.AppendLine($"External URI Kind:       {_workingProfile.ExternalUriKind}");
            sb.AppendLine($"Schedule Section Marker: 0x{_workingProfile.ScheduleSectionMarker:X4}");
            sb.AppendLine($"Tag Bridge Len:          {_workingProfile.TagBridgeLen} B");
            sb.AppendLine($"Forge Base ClassTag:     0x{_workingProfile.ForgeBaseClassTag:X4}");
            sb.AppendLine();

            var map = _workingProfile.BuildClassTagMap();
            sb.AppendLine($"Learned Non-Forge ClassTags ({map.Count}):");
            foreach (var kvp in map.OrderBy(k => k.Key))
            {
                sb.AppendLine($"  0x{kvp.Key:X4}  ->  {kvp.Value}");
            }

            if (_lastProbe != null && _lastProbe.Notes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Probe Notes:");
                foreach (string note in _lastProbe.Notes)
                {
                    sb.AppendLine($"  - {note}");
                }
            }

            if (_lastPair != null && _lastPair.MatchedFopDataTypes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Matched Parameter Types ({_lastPair.MatchedFopDataTypes.Count}): {string.Join(", ", _lastPair.MatchedFopDataTypes)}");
            }

            TxtProfileDetails.Text = sb.ToString();
            BtnExportJson.IsEnabled = true;
            BtnSaveProfile.IsEnabled = _workingProfile.Year > RevitVersionProfileRegistry.MaxBuiltInRevitYear;
        }
    }
}
