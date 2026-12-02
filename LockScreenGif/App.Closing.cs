using LockscreenGif.Contracts.Services;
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
    internal Func<bool>? TryHideToTrayHandler { get; set; }
    internal Func<Task<bool>>? PromptWaitOnLockscreenBusyHandler { get; set; }
    internal Func<Task>? StopWallpaperOnExitHandler { get; set; }
    internal Action? DisposeTrayHandler { get; set; }
    internal Action<string>? LogTrayInfoHandler { get; set; }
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
            MainWindow.Close();
        }
    }

    private void MainWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_forceExit && !IsSystemSessionEnding && TryHideToTrayHandler?.Invoke() == true)
        {
            args.Cancel = true;
            return;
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

                if (PromptWaitOnLockscreenBusyHandler == null)
                {
                    LogTrayInfoHandler?.Invoke("Tray: lockscreen operation timed out during shutdown; exiting anyway.");
                    break;
                }

                var shouldWait = await PromptWaitOnLockscreenBusyHandler();
                if (!shouldWait)
                {
                    LogTrayInfoHandler?.Invoke("Tray: user chose to exit while lockscreen operation was still running.");
                    break;
                }
            }

            try
            {
                if (StopWallpaperOnExitHandler != null)
                {
                    await StopWallpaperOnExitHandler();
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Error stopping wallpaper engine during shutdown", ex);
            }
        }
        finally
        {
            DisposeTrayService();
            StopAnalytics();
            GetService<WindowsSessionMonitor>().Dispose();
            LogTrayInfoHandler?.Invoke("Tray: exit completed");
            MainWindow.AppWindow.Closing -= MainWindow_Closing;
            MainWindow.Close();
        }
    }

    private void DisposeTrayService()
    {
        try
        {
            DisposeTrayHandler?.Invoke();
        }
        catch { }
    }
}
