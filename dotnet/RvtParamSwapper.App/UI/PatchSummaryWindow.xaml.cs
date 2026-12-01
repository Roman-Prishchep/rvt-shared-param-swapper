using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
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

            if (_report.ErrorCount > 0 || _report.CancelledCount > 0)
            {
                SummaryBanner.Background = new SolidColorBrush(Color.FromRgb(254, 243, 199));
                SummaryBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 211, 77));
                TxtHeadline.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
                TxtHeadline.Text =
                    $"Batch Completed — {_report.PatchedCount}/{_report.TotalFiles} patched, {_report.ErrorCount} error(s)";
            }
            else
            {
                SummaryBanner.Background = new SolidColorBrush(Color.FromRgb(220, 252, 231));
                SummaryBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(134, 239, 172));
                TxtHeadline.Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52));
                TxtHeadline.Text = $"Done! {_report.PatchedCount}/{_report.TotalFiles} copies patched — Verified ✓";
            }

            TxtSubline.Text =
                $"Duration: {_report.DurationMs} ms   |   " +
                $"Output: {_report.OutputDirectory}   |   " +
                $"No matches: {_report.NoMatchesCount}   |   Skipped incompatible: {_report.SkippedIncompatibleCount}";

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
