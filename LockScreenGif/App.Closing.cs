using LockscreenGif.Contracts.Services;
using LockscreenGif.Features.DesktopWallpaper.Services;
using LockscreenGif.Features.DesktopWallpaper.Services.System;
using LockscreenGif.Services.Analytics;
using LockscreenGif.Services.Diagnostics;
using LockscreenGif.Services.Lockscreen;
using LockscreenGif.Views;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LockscreenGif;

public partial class App
{
    internal static bool IsSystemSessionEnding { get; set; }
    private bool _closePending;
    private bool _forceExit;

    internal void RequestFullExit()
    {
        _forceExit = true;
        if (_closePending)
        {
            return;
        }

        _closePending = true;
        if (!MainWindow.DispatcherQueue.TryEnqueue(async () => await CloseWindowAsync()))
        {
            DisposeTrayService();
            StopAnalytics();
            Exit();
        }
    }

    private void MainWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_forceExit && !IsSystemSessionEnding && WallpaperTrayService.GetCloseToTray())
        {
            try
            {
                var tray = GetService<WallpaperTrayService>();
                if (tray.EnsureTrayIcon())
                {
                    args.Cancel = true;
                    MainWindow.AppWindow.Hide();
                    Logger.Info("Tray: hidden to tray");
                    tray.ShowMinimizeBalloonOnce();
                    return;
                }
                Logger.Warn("Tray icon creation failed; falling back to normal exit.");
            }
            catch (Exception ex)
            {
                Logger.Warn($"Tray hide failed; falling back to normal exit: {ex.Message}");
            }
        }

        args.Cancel = true;
        if (_closePending)
        {
            return;
        }

        _closePending = true;
        // Always leave the native Closing callback before removing message hooks
        // or calling Close, even when every shutdown task completes synchronously.
        if (!MainWindow.DispatcherQueue.TryEnqueue(async () => await CloseWindowAsync()))
        {
            // A dispatcher that is already shutting down cannot run deferred work.
            DisposeTrayService();
            StopAnalytics();
            args.Cancel = false;
        }
    }

    private async Task CloseWindowAsync()
    {
        var diagnostics = GetService<DiagnosticsSessionService>();
        var lockscreen = GetService<ILockscreenService>();
        var verification = GetService<LockscreenVerificationService>();
        (MainWindow.Content as ShellPage)?.StopLockscreenFeedback();
        if (MainWindow.Content is Control control)
        {
            control.IsEnabled = false;
        }
        else if (MainWindow.Content is UIElement content)
        {
            content.IsHitTestVisible = false;
        }

        try
        {
            await verification.CloseAsync();
            if (diagnostics.IsRunning)
            {
                await diagnostics.CloseAsync("The app closed before the diagnostic test completed.");
            }
        }
        catch (Exception ex)
        {
            try
            {
                GetService<IErrorReporter>().CaptureException(ex, AnalyticsErrorContext.AppShutdown, AnalyticsWorkflow.Diagnostics);
            }
            catch { }
            Logger.Error("Could not finish the diagnostic session while closing", ex);
            diagnostics.Interrupt("The app closed while diagnostic shutdown encountered an error.");
        }

        try
        {
            // Ordinary Lockscreen-page applies also finish their native operations first, with a 10s timeout prompt.
            var featureService = GetService<WindowsImageFeatureService>();
            while (true)
            {
                var idleTask = Task.WhenAll(lockscreen.WaitForIdleAsync(), featureService.WaitForIdleAsync());
                var completed = await Task.WhenAny(idleTask, Task.Delay(TimeSpan.FromSeconds(10)));
                if (completed == idleTask)
                {
                    await idleTask;
                    break;
                }

                WallpaperTrayService.RestoreMainWindow();
                var xamlRoot = MainWindow.Content?.XamlRoot;
                if (xamlRoot == null)
                {
                    Logger.Warn("Tray: lockscreen operation timed out during shutdown with no XamlRoot; exiting anyway.");
                    break;
                }

                var prompt = new ContentDialog
                {
                    XamlRoot = xamlRoot,
                    Title = "Lockscreen operation in progress",
                    Content = "A lockscreen operation is still running. Wait or exit anyway?",
                    PrimaryButtonText = "Wait",
                    SecondaryButtonText = "Exit anyway",
                    DefaultButton = ContentDialogButton.Primary,
                };
                var result = await prompt.ShowAsync();
                if (result != ContentDialogResult.Primary)
                {
                    Logger.Warn("Tray: user chose to exit while lockscreen operation was still running.");
                    break;
                }
            }

            try
            {
                var engineService = GetService<IWallpaperEngineService>();
                if (!engineService.PerformanceMonitor.Rules.KeepRunningOnAppClose)
                {
                    await engineService.StopAsync();
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Error stopping wallpaper engine during shutdown: {ex.Message}");
            }
        }
        finally
        {
            DisposeTrayService();
            StopAnalytics();
            GetService<WindowsSessionMonitor>().Dispose();
            Logger.Info("Tray: exit completed");
            MainWindow.AppWindow.Closing -= MainWindow_Closing;
            MainWindow.Close();
        }
    }

    private static void DisposeTrayService()
    {
        try
        {
            GetService<WallpaperTrayService>().Dispose();
        }
        catch { }
    }
}
