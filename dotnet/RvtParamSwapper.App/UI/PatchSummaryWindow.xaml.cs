using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RvtParamSwapper.Core.Binary;

namespace RvtParamSwapper.App.UI
{
    public partial class PatchSummaryWindow : Window
    {
        private readonly BatchReport _report;
        private readonly string? _quarantineReportPath;
        private string? _batchReportPath;
        private string _copyDetailsPayload = string.Empty;

        public PatchSummaryWindow(
            BatchReport report,
            string? quarantineReportPath)
        {
            _report = report ?? throw new ArgumentNullException(nameof(report));
            _quarantineReportPath = quarantineReportPath;

            InitializeComponent();
            BindReport();
        }

        private void BindReport()
        {
            GridBatchResults.ItemsSource = _report.Items.Select(i => new BatchItemRowViewModel(i)).ToList();

            bool hasWarningsOrSkips =
                _report.SkippedCollisionCount > 0 ||
                _report.SkippedWorksharedCount > 0 ||
                _report.SkippedIncompatibleCount > 0 ||
                _report.CancelledCount > 0;

            if (_report.ErrorCount > 0)
            {
                SummaryBanner.Background = new SolidColorBrush(Color.FromRgb(254, 226, 226));
                SummaryBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 165, 165));
                TxtHeadline.Foreground = new SolidColorBrush(Color.FromRgb(153, 27, 27));
                TxtHeadline.Text =
                    $"Batch Failed — {_report.ErrorCount} error(s), {_report.PatchedCount}/{_report.TotalFiles} patched";
            }
            else if (hasWarningsOrSkips)
            {
                SummaryBanner.Background = new SolidColorBrush(Color.FromRgb(254, 243, 199));
                SummaryBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 211, 77));
                TxtHeadline.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));

                var reasons = new List<string>();
                if (_report.SkippedCollisionCount > 0) reasons.Add($"{_report.SkippedCollisionCount} collision");
                if (_report.SkippedWorksharedCount > 0) reasons.Add($"{_report.SkippedWorksharedCount} workshared");
                if (_report.SkippedIncompatibleCount > 0) reasons.Add($"{_report.SkippedIncompatibleCount} incompatible");
                if (_report.CancelledCount > 0) reasons.Add($"{_report.CancelledCount} cancelled");
                TxtHeadline.Text =
                    $"Batch Completed with Warnings — {_report.PatchedCount}/{_report.TotalFiles} patched ({string.Join(", ", reasons)})";
            }
            else if (_report.PatchedCount == 0)
            {
                SummaryBanner.Background = new SolidColorBrush(Color.FromRgb(254, 243, 199));
                SummaryBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 211, 77));
                TxtHeadline.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
                TxtHeadline.Text = $"No files modified — 0/{_report.TotalFiles} patched";
            }
            else
            {
                SummaryBanner.Background = new SolidColorBrush(Color.FromRgb(220, 252, 231));
                SummaryBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(134, 239, 172));
                TxtHeadline.Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52));
                TxtHeadline.Text = $"Done! {_report.PatchedCount}/{_report.TotalFiles} copies patched — Verified ✓";
            }

            var sublineParts = new List<string>
            {
                $"Duration: {_report.DurationMs} ms",
                $"Output: {_report.OutputDirectory}",
                $"No matches: {_report.NoMatchesCount}",
                $"Skipped incompatible: {_report.SkippedIncompatibleCount}"
            };
            if (_report.SkippedCollisionCount > 0) sublineParts.Add($"Collisions: {_report.SkippedCollisionCount}");
            if (_report.SkippedWorksharedCount > 0) sublineParts.Add($"Workshared: {_report.SkippedWorksharedCount}");
            if (_report.ErrorCount > 0) sublineParts.Add($"Errors: {_report.ErrorCount}");
            TxtSubline.Text = string.Join("   |   ", sublineParts);

            var issueItems = _report.Items
                .Where(i => i.StatusKind == BatchFileStatus.Error ||
                            i.StatusKind == BatchFileStatus.SkippedCollision ||
                            i.StatusKind == BatchFileStatus.SkippedWorkshared ||
                            i.StatusKind == BatchFileStatus.SkippedIncompatible ||
                            !string.IsNullOrWhiteSpace(i.ErrorMessage))
                .ToList();

            var issueLines = new List<string>();
            foreach (var item in issueItems)
            {
                string fileName = Path.GetFileName(item.SourceFile);
                string verTag = string.IsNullOrWhiteSpace(item.RevitVersion) ? string.Empty : $" (Revit {item.RevitVersion})";
                string detail = string.IsNullOrWhiteSpace(item.ErrorMessage) ? "No additional details." : item.ErrorMessage!;
                string collisionTag = string.Empty;
                if (item.StatusKind == BatchFileStatus.SkippedCollision)
                {
                    bool isHist = detail.IndexOf("GUID_COLLISION_HISTORICAL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  detail.IndexOf("historical", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isAct = detail.IndexOf("GUID_COLLISION_ACTIVE", StringComparison.OrdinalIgnoreCase) >= 0;
                    collisionTag = isHist && !isAct
                        ? " [Historical GUID collision]"
                        : " [Active GUID collision]";
                }
                issueLines.Add($"{fileName}{verTag} [{item.Status}]{collisionTag}: {detail}");
            }

            if (issueLines.Count > 0)
            {
                if (_report.ErrorCount > 0)
                {
                    ErrorDetailsPanel.Background = new SolidColorBrush(Color.FromRgb(254, 242, 242));
                    ErrorDetailsPanel.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 165, 165));
                    TxtErrorDetailsHeader.Foreground = new SolidColorBrush(Color.FromRgb(153, 27, 27));
                    TxtErrorDetails.Foreground = new SolidColorBrush(Color.FromRgb(127, 29, 29));
                }
                else
                {
                    ErrorDetailsPanel.Background = new SolidColorBrush(Color.FromRgb(255, 251, 235));
                    ErrorDetailsPanel.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 211, 77));
                    TxtErrorDetailsHeader.Foreground = new SolidColorBrush(Color.FromRgb(146, 64, 14));
                    TxtErrorDetails.Foreground = new SolidColorBrush(Color.FromRgb(120, 53, 15));
                }

                TxtErrorDetails.Text = string.Join(Environment.NewLine, issueLines);
                ErrorDetailsPanel.Visibility = Visibility.Visible;
            }

            bool hasAnyWarnings = _report.Items.Any(i => i.Warnings.Count > 0);
            if (issueLines.Count > 0 || hasAnyWarnings || hasWarningsOrSkips || _report.ErrorCount > 0)
            {
                _copyDetailsPayload = BuildCopyDetailsPayload(issueLines);
                BtnCopyDetails.Visibility = Visibility.Visible;
            }

            if (!string.IsNullOrWhiteSpace(_report.OutputDirectory) && Directory.Exists(_report.OutputDirectory))
            {
                string mdReport = Path.Combine(_report.OutputDirectory, "batch_report.md");
                string jsonReport = Path.Combine(_report.OutputDirectory, "batch_report.json");
                if (File.Exists(mdReport)) _batchReportPath = mdReport;
                else if (File.Exists(jsonReport)) _batchReportPath = jsonReport;
                if (!string.IsNullOrWhiteSpace(_batchReportPath))
                {
                    BtnOpenReport.Visibility = Visibility.Visible;
                }
            }

            bool anyUserCalibrated = _report.Items.Any(i =>
                string.Equals(i.ProfileSource, "UserCalibrated", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(i.ProfileSource, "Uncalibrated", StringComparison.OrdinalIgnoreCase));
            if (anyUserCalibrated)
            {
                AuditReminderBanner.Background = new SolidColorBrush(Color.FromRgb(255, 251, 235));
                AuditReminderBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 211, 77));
                TxtAuditReminder.Foreground = new SolidColorBrush(Color.FromRgb(146, 64, 14));
                TxtAuditReminder.Text =
                    "Calibrated version profile notice: One or more files used a user-calibrated (or uncalibrated) profile. Open the patched copies in Autodesk Revit with the 'Audit' checkbox enabled before releasing to production.";
            }

            BtnOpenOutputFolder.IsEnabled = !string.IsNullOrWhiteSpace(_report.OutputDirectory) && Directory.Exists(_report.OutputDirectory);

            if (!string.IsNullOrWhiteSpace(_quarantineReportPath) && File.Exists(_quarantineReportPath))
            {
                BtnOpenQuarantine.Visibility = Visibility.Visible;
            }
        }

        private string BuildCopyDetailsPayload(List<string> issueLines)
        {
            var sb = new StringBuilder();
            sb.AppendLine(TxtHeadline.Text);
            sb.AppendLine(TxtSubline.Text);
            var versions = _report.Items
                .Select(i => i.RevitVersion)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (versions.Count > 0)
            {
                sb.AppendLine($"Revit Version(s): {string.Join(", ", versions)}");
            }
            if (issueLines.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Details:");
                foreach (string line in issueLines)
                {
                    sb.AppendLine($"- {line}");
                }
            }
            foreach (var item in _report.Items.Where(i => i.Warnings.Count > 0))
            {
                sb.AppendLine();
                sb.AppendLine($"Warnings for {Path.GetFileName(item.SourceFile)}:");
                foreach (string w in item.Warnings)
                {
                    sb.AppendLine($"- {w}");
                }
            }
            return sb.ToString().TrimEnd();
        }

        private void BtnStatusDetail_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is BatchItemRowViewModel row)
            {
                HelpPopupHelper.ShowInfo(btn, row.FileName, row.PopupDetail);
            }
        }

        private void BtnOpenOutputFolder_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_report.OutputDirectory) && Directory.Exists(_report.OutputDirectory))
            {
                Process.Start(new ProcessStartInfo(_report.OutputDirectory) { UseShellExecute = true });
            }
        }

        private void BtnOpenReport_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_batchReportPath) && File.Exists(_batchReportPath))
            {
                Process.Start(new ProcessStartInfo(_batchReportPath) { UseShellExecute = true });
            }
        }

        private void BtnCopyDetails_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_copyDetailsPayload))
            {
                Clipboard.SetText(_copyDetailsPayload);
                BtnCopyDetails.Content = "Copied ✓";
            }
        }

        private void BtnOpenQuarantine_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_quarantineReportPath) && File.Exists(_quarantineReportPath))
            {
                Process.Start(new ProcessStartInfo(_quarantineReportPath) { UseShellExecute = true });
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
