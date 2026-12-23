using System.ComponentModel;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Core.Features.Lockscreen;
using LockscreenGif.Features.DesktopWallpaper.Services;
using LockscreenGif.Services;
using LockscreenGif.Services.Analytics;
using LockscreenGif.Services.Diagnostics;
using LockscreenGif.Services.Lockscreen;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LockscreenGif.Views.Dialogs;

public static class RestoreLockscreenDialog
{
    private static readonly RestoreSequenceCoordinator Coordinator = new();

    public static async Task ShowAsync(XamlRoot xamlRoot)
    {
        if (Coordinator.IsRunning)
        {
            return;
        }

        var wallpaperService = App.GetService<IWallpaperEngineService>();
        var lockscreenService = App.GetService<ILockscreenService>();

        var stopWallpaperCheck = new CheckBox { Content = "Stop the live wallpaper", IsChecked = wallpaperService.IsRunning };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(stopWallpaperCheck, "Stop the live wallpaper");

        var restoreLockscreenCheck = new CheckBox { Content = "Restore the Windows lock screen", IsChecked = true };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(restoreLockscreenCheck, "Restore the Windows lock screen");

        var infoText = new TextBlock
        {
            Text = "Your video files and library are not deleted, and you can apply a lock screen or wallpaper again at any time.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextSecondaryBrush"],
        };

        var progressPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Visibility = Visibility.Collapsed,
        };
        var ring = new ProgressRing
        {
            Width = 18,
            Height = 18,
            IsActive = true,
        };
        var progressLabel = new TextBlock { Text = "Restoring…", VerticalAlignment = VerticalAlignment.Center };
        progressPanel.Children.Add(ring);
        progressPanel.Children.Add(progressLabel);

        var resultBar = new InfoBar { IsOpen = false, IsClosable = false };

        var panel = new StackPanel { Spacing = 12, MinWidth = 380 };
        panel.Children.Add(infoText);
        panel.Children.Add(stopWallpaperCheck);
        panel.Children.Add(restoreLockscreenCheck);
        panel.Children.Add(progressPanel);
        panel.Children.Add(resultBar);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = (xamlRoot.Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
            Title = "Restore Windows lock screen",
            Content = panel,
            PrimaryButtonText = "Restore",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        void UpdatePrimaryEnabled()
        {
            dialog.IsPrimaryButtonEnabled =
                !Coordinator.IsRunning && (stopWallpaperCheck.IsChecked == true || restoreLockscreenCheck.IsChecked == true);
        }

        stopWallpaperCheck.Checked += (_, _) => UpdatePrimaryEnabled();
        stopWallpaperCheck.Unchecked += (_, _) => UpdatePrimaryEnabled();
        restoreLockscreenCheck.Checked += (_, _) => UpdatePrimaryEnabled();
        restoreLockscreenCheck.Unchecked += (_, _) => UpdatePrimaryEnabled();
        UpdatePrimaryEnabled();

        using var cts = new CancellationTokenSource();
        dialog.Closing += (_, args) =>
        {
            if (Coordinator.IsRunning)
            {
                cts.Cancel();
                args.Cancel = true;
            }
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (Coordinator.IsRunning)
            {
                args.Cancel = true;
                return;
            }

            var deferral = args.GetDeferral();
            args.Cancel = true; // Keep dialog open to report exact results or Retry

            stopWallpaperCheck.IsEnabled = false;
            restoreLockscreenCheck.IsEnabled = false;
            dialog.IsPrimaryButtonEnabled = false;
            progressPanel.Visibility = Visibility.Visible;
            resultBar.IsOpen = false;

            try
            {
                var stopWp = stopWallpaperCheck.IsChecked == true;
                var restoreLs = restoreLockscreenCheck.IsChecked == true;

                var result = await Coordinator.RunAsync(
                    stopWp,
                    restoreLs,
                    async _ =>
                    {
                        await wallpaperService.StopAsync();
                        return (true, null);
                    },
                    async _ =>
                    {
                        if (
                            App.GetService<WindowsImageFeatureService>().IsBusy
                            || App.GetService<DiagnosticsSessionService>().IsRunning
                            || App.GetService<LockscreenVerificationService>().IsRunning
                            || lockscreenService.IsApplying
                        )
                        {
                            return (false, "Another lock screen task is currently running. Wait for it to finish and retry.");
                        }

                        try
                        {
                            var removed = await lockscreenService.RemoveAppliedGif();
                            if (removed is null)
                            {
                                return (false, "Could not restore the Windows lock screen. Check logs and try again.");
                            }
                            if (removed.FailedDeletions != 0)
                            {
                                return (
                                    false,
                                    $"Partially restored ({removed.SuccessfulDeletions} removed, {removed.FailedDeletions} remaining)."
                                );
                            }
                            PendingLockscreenDecisionStore.Clear();
                            return (true, null);
                        }
                        catch (OperationCanceledException)
                        {
                            return (false, "Administrator approval was declined or cancelled.");
                        }
                        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
                        {
                            return (false, "Administrator approval was declined.");
                        }
                        catch (UnauthorizedAccessException)
                        {
                            return (false, "Administrator approval is required to restore the Windows lock screen.");
                        }
                        catch (Exception ex)
                        {
                            App.GetService<AnalyticsService>().CaptureException(ex, AnalyticsErrorContext.LockscreenRemoval);
                            Logger.Error("Restore lockscreen dialog failed", ex);
                            return (false, HumanErrorTranslator.Translate(ex));
                        }
                    },
                    cts.Token
                );

                if (result is not null)
                {
                    var lines = new List<string>();
                    if (result.WallpaperAttempted)
                    {
                        lines.Add(result.WallpaperSucceeded ? "• Live wallpaper: stopped." : $"• Live wallpaper: {result.WallpaperError}");
                    }
                    if (result.LockscreenAttempted)
                    {
                        lines.Add(
                            result.LockscreenSucceeded
                                ? "• Windows lock screen: restored."
                                : $"• Windows lock screen: {result.LockscreenError}"
                        );
                    }

                    resultBar.Message = string.Join("\n", lines);
                    if (result.AllRequestedSucceeded)
                    {
                        resultBar.Title = "Restored";
                        resultBar.Severity = InfoBarSeverity.Success;
                        dialog.PrimaryButtonText = string.Empty;
                        dialog.CloseButtonText = "Done";
                    }
                    else
                    {
                        resultBar.Title = "Partially restored";
                        resultBar.Severity = InfoBarSeverity.Warning;
                        dialog.PrimaryButtonText = "Retry";
                    }
                    resultBar.IsOpen = true;
                }
            }
            finally
            {
                progressPanel.Visibility = Visibility.Collapsed;
                stopWallpaperCheck.IsEnabled = true;
                restoreLockscreenCheck.IsEnabled = true;
                UpdatePrimaryEnabled();
                deferral.Complete();
            }
        };

        await dialog.ShowAsync();
    }
}
