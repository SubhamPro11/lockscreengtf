using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace LockscreenGif.Features.Reporting;

public sealed partial class ReportProblemDialog : ContentDialog
{
    private readonly ProblemReportService _reportService;
    private CancellationTokenSource? _cts;
    private ReportGenerationResult? _lastResult;

    public ReportProblemDialog(
        ProblemReportService reportService,
        ProblemArea initialArea = ProblemArea.Other,
        string? initialDescription = null
    )
    {
        _reportService = reportService;
        InitializeComponent();

        AreaComboBox.SelectedIndex = initialArea switch
        {
            ProblemArea.LockScreen => 0,
            ProblemArea.DesktopWallpaper => 1,
            ProblemArea.Update => 2,
            ProblemArea.Install => 3,
            ProblemArea.Crash => 4,
            _ => 5,
        };

        if (!string.IsNullOrWhiteSpace(initialDescription))
        {
            DescriptionBox.Text = initialDescription;
        }
    }

    private ReportOptions BuildOptions()
    {
        var area = AreaComboBox.SelectedIndex switch
        {
            0 => ProblemArea.LockScreen,
            1 => ProblemArea.DesktopWallpaper,
            2 => ProblemArea.Update,
            3 => ProblemArea.Install,
            4 => ProblemArea.Crash,
            _ => ProblemArea.Other,
        };

        return new ReportOptions
        {
            UserDescription = DescriptionBox.Text ?? string.Empty,
            Area = area,
            IncludeSystemInfo = ChkSystem.IsChecked == true,
            IncludeAppState = ChkAppState.IsChecked == true,
            IncludeWallpaperInfo = ChkWallpaper.IsChecked == true,
            IncludeLockscreenStatus = ChkLockscreen.IsChecked == true,
            IncludeLogs = ChkLogs.IsChecked == true,
            IncludeErrorsAndEvents = ChkErrors.IsChecked == true,
            IncludeCrashDump = ChkDump.IsChecked == true,
        };
    }

    private async void SaveReport_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        SetGeneratingState(true);
        ResultInfoBar.IsOpen = false;

        var progress = new Progress<(double Percent, string Status)>(p =>
        {
            ReportProgressBar.Value = p.Percent;
            ProgressStatusText.Text = p.Status;
        });

        try
        {
            var result = await _reportService.GenerateReportAsync(
                BuildOptions(),
                destinationZipPath: null,
                progress: progress,
                ct: _cts.Token
            );
            _lastResult = result;

            PreviewButton.IsEnabled = true;
            CopySummaryButton.IsEnabled = true;
            RevealButton.IsEnabled = true;
            SendEmailButton.IsEnabled = true;
            OpenGitHubButton.IsEnabled = true;

            var sizeMb = result.ZipSizeBytes / (1024.0 * 1024.0);
            var msg = $"Saved {Path.GetFileName(result.ZipPath)} ({sizeMb:F2} MB) in Documents\\{ReportingConstants.ReportsFolderName}.";
            if (result.UserTextContainedUsername)
            {
                msg += " Your description contained your username/profile name, which was redacted.";
            }
            if (result.CrashDumpSkippedDueToSize)
            {
                msg += " CrashDump.dmp exceeded the 20 MB ZIP limit and was excluded.";
            }
            if (result.RedactionFailedSections.Count > 0)
            {
                msg += $" Removed sections that failed redaction check: {string.Join(", ", result.RedactionFailedSections)}.";
            }

            ResultInfoBar.Severity =
                result.CrashDumpSkippedDueToSize || result.RedactionFailedSections.Count > 0 || result.UserTextContainedUsername
                    ? InfoBarSeverity.Warning
                    : InfoBarSeverity.Success;
            ResultInfoBar.Title = $"Report {result.ReportId} ready";
            ResultInfoBar.Message = msg;
            ResultInfoBar.IsOpen = true;
        }
        catch (OperationCanceledException)
        {
            ResultInfoBar.Severity = InfoBarSeverity.Informational;
            ResultInfoBar.Title = "Report cancelled";
            ResultInfoBar.Message = "Report generation was cancelled.";
            ResultInfoBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            ResultInfoBar.Severity = InfoBarSeverity.Error;
            ResultInfoBar.Title = "Could not generate report";
            ResultInfoBar.Message = ex.Message;
            ResultInfoBar.IsOpen = true;
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            SetGeneratingState(false);
        }
    }

    private void CancelBuild_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
    }

    private void SetGeneratingState(bool generating)
    {
        SaveReportButton.IsEnabled = !generating;
        ProgressPanel.Visibility = generating ? Visibility.Visible : Visibility.Collapsed;
        if (!generating)
        {
            ReportProgressBar.Value = 0;
        }
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (_lastResult == null || !File.Exists(_lastResult.SummaryPreviewPath))
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(_lastResult.SummaryPreviewPath) { UseShellExecute = true });
        }
        catch
        {
            await Launcher.LaunchUriAsync(new Uri(_lastResult.SummaryPreviewPath));
        }
    }

    private void CopySummary_Click(object sender, RoutedEventArgs e)
    {
        if (_lastResult == null)
        {
            return;
        }
        var pkg = new DataPackage();
        pkg.SetText(_lastResult.ClipboardSummaryText);
        Clipboard.SetContent(pkg);

        ResultInfoBar.Severity = InfoBarSeverity.Informational;
        ResultInfoBar.Title = "Summary copied";
        ResultInfoBar.Message = $"Copied summary for {_lastResult.ReportId} to clipboard.";
        ResultInfoBar.IsOpen = true;
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (_lastResult == null || !File.Exists(_lastResult.ZipPath))
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastResult.ZipPath}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private async void SendEmail_Click(object sender, RoutedEventArgs e)
    {
        if (_lastResult == null)
        {
            return;
        }
        ResultInfoBar.Severity = InfoBarSeverity.Informational;
        ResultInfoBar.Title = "Attach the saved report ZIP";
        ResultInfoBar.Message =
            $"Email apps cannot auto-attach via mailto. Please attach {Path.GetFileName(_lastResult.ZipPath)} to your email to {ReportingConstants.SupportEmail}.";
        ResultInfoBar.IsOpen = true;
        await Launcher.LaunchUriAsync(new Uri(_lastResult.MailtoUrl));
    }

    private async void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        if (_lastResult == null)
        {
            return;
        }
        await Launcher.LaunchUriAsync(new Uri(_lastResult.GitHubIssueUrl));
    }
}
