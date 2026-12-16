using System;
using System.Threading.Tasks;
using LockscreenGif.Features.Reporting;
using LockscreenGif.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace LockscreenGif.Features.LockscreenReliability;

public static class ReportProblemLauncher
{
    public static async Task ShowAsync(
        XamlRoot xamlRoot,
        LockscreenSetupCheckService setupService,
        ProblemReportService reportService,
        string? friendlyError = null,
        string? errorKind = null
    )
    {
        SetupCheckSummary? setup = null;
        try
        {
            setup = await setupService.RunAllChecksAsync();
        }
        catch { }

        var setupText = setup != null ? LockscreenSetupCheckService.FormatRedactedReport(setup) : null;
        var osBuild = Environment.OSVersion.Version.ToString();
        var summary = GitHubIssueBuilder.BuildDiagnosticSummary(BuildInfo.ShortVersion, osBuild, friendlyError, errorKind, setupText);
        var issueUrl = GitHubIssueBuilder.BuildIssueUrl(BuildInfo.ShortVersion, osBuild, friendlyError, errorKind, setupText);

        var dialog = new ContentDialog
        {
            Title = "Report a problem",
            CloseButtonText = "Close",
            XamlRoot = xamlRoot,
        };
        if (Application.Current.Resources.TryGetValue("GlassDialogStyle", out var dialogStyle) && dialogStyle is Style s)
        {
            dialog.Style = s;
        }

        var panel = new StackPanel { Spacing = 12, MinWidth = 420 };
        panel.Children.Add(
            new TextBlock
            {
                Text =
                    "Open a prefilled GitHub issue (usernames, SIDs, and personal file paths are removed). Attach the sanitized Diagnostics ZIP from the button below if needed.",
                TextWrapping = TextWrapping.Wrap,
            }
        );

        var githubBtn = new Button { Content = "Open GitHub Issue" };
        githubBtn.Click += async (_, _) =>
        {
            if (Uri.TryCreate(issueUrl, UriKind.Absolute, out var uri))
            {
                await Launcher.LaunchUriAsync(uri);
            }
        };

        var copyBtn = new Button { Content = "Copy diagnostic summary" };
        copyBtn.Click += (_, _) =>
        {
            var pkg = new DataPackage();
            pkg.SetText(summary);
            Clipboard.SetContent(pkg);
            copyBtn.Content = "Copied";
        };

        var exportZipBtn = new Button { Content = "Export Diagnostics ZIP" };
        exportZipBtn.Click += async (_, _) =>
        {
            dialog.Hide();
            var reportDialog = new ReportProblemDialog(reportService) { XamlRoot = xamlRoot };
            await reportDialog.ShowAsync();
        };

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(githubBtn);
        actions.Children.Add(copyBtn);
        actions.Children.Add(exportZipBtn);
        panel.Children.Add(actions);

        dialog.Content = panel;
        await dialog.ShowAsync();
    }
}
