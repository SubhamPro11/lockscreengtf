using System.Diagnostics;
using System.Runtime.InteropServices;
using LockscreenGif.Activation;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Helpers;
using LockscreenGif.Models;
using LockscreenGif.Notifications;
using LockscreenGif.Services;
using LockscreenGif.Services.Analytics;
using LockscreenGif.Services.Diagnostics;
using LockscreenGif.Services.Lockscreen;
using LockscreenGif.ViewModels;
using LockscreenGif.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace LockscreenGif;

// To learn more about WinUI 3, see https://docs.microsoft.com/windows/apps/winui/winui3/.
public partial class App : Application
{
    // The .NET Generic Host provides dependency injection, configuration, logging, and other services.
    // https://docs.microsoft.com/dotnet/core/extensions/generic-host
    // https://docs.microsoft.com/dotnet/core/extensions/dependency-injection
    // https://docs.microsoft.com/dotnet/core/extensions/configuration
    // https://docs.microsoft.com/dotnet/core/extensions/logging
    public IHost Host { get; }

    public static T GetService<T>()
        where T : class
    {
        if ((App.Current as App)!.Host.Services.GetService(typeof(T)) is not T service)
        {
            throw new ArgumentException($"{typeof(T)} needs to be registered in ConfigureServices within App.xaml.cs.");
        }

        return service;
    }

    public static WindowEx MainWindow { get; } = new MainWindow();

    public static UIElement? AppTitlebar { get; set; }

    public App()
    {
        InitializeComponent();

        Host = Microsoft
            .Extensions.Hosting.Host.CreateDefaultBuilder()
            .UseContentRoot(AppContext.BaseDirectory)
            .ConfigureServices(
                (context, services) =>
                {
                    // Default Activation Handler
                    services.AddTransient<ActivationHandler<LaunchActivatedEventArgs>, DefaultActivationHandler>();

                    // Other Activation Handlers
                    services.AddTransient<IActivationHandler, AppNotificationActivationHandler>();

                    // Services
                    services.AddSingleton(_ => new AnalyticsService(
                        AnalyticsOptions.ForBuild(
                            BuildInfo.IsGitHubActionsBuild,
                            context.Configuration["Analytics:ProductionProjectToken"] ?? string.Empty,
                            context.Configuration["Analytics:DevelopmentProjectToken"] ?? string.Empty,
                            context.Configuration["Analytics:Host"] ?? string.Empty
                        ),
                        Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "LockscreenGif",
                            "analytics.json"
                        ),
                        BuildInfo.Version,
                        Environment.OSVersion.Version.ToString()
                    ));
                    services.AddSingleton<IAppNotificationService, AppNotificationService>();
                    services.AddSingleton<RecentFilesService>();
                    services.AddSingleton<IErrorReporter>(sp => sp.GetRequiredService<AnalyticsService>());
                    services.AddSingleton<IThemeSelectorService, ThemeSelectorService>();
                    services.AddSingleton<IActivationService, ActivationService>();
                    services.AddSingleton<IPageService, PageService>();
                    services.AddSingleton<INavigationService, NavigationService>();
                    services.AddSingleton(_ => new LockscreenPreferences(
                        Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "LockscreenGif",
                            "lockscreen.json"
                        )
                    ));
                    services.AddSingleton<ILockscreenService, LockscreenService>();
                    services.AddSingleton<WindowsSessionMonitor>();
                    services.AddSingleton<PrivilegedSessionFactory>();
                    services.AddSingleton<LockscreenVerificationService>();
                    services.AddSingleton<WindowsImageFeatureService>();
                    services.AddSingleton(sp => new DiagnosticsSessionService(
                        sp.GetRequiredService<ILockscreenService>(),
                        sp.GetRequiredService<WindowsSessionMonitor>(),
                        sp.GetRequiredService<PrivilegedSessionFactory>(),
                        sp.GetRequiredService<LockscreenVerificationService>(),
                        sp.GetRequiredService<IErrorReporter>(),
                        () => sp.GetRequiredService<WindowsImageFeatureService>().IsBusy
                    ));
                    services.AddTransient<DiagnosticsViewModel>();
                    services.AddTransient<DiagnosticsPage>();

                    // Desktop Wallpaper Feature
                    services.AddSingleton<
                        LockscreenGif.Features.DesktopWallpaper.Services.IWallpaperEngineService,
                        LockscreenGif.Features.DesktopWallpaper.Services.WallpaperEngineService
                    >();
                    services.AddSingleton<
                        LockscreenGif.Features.DesktopWallpaper.Services.Library.IWallpaperLibraryService,
                        LockscreenGif.Features.DesktopWallpaper.Services.Library.WallpaperLibraryService
                    >();
                    services.AddSingleton<LockscreenGif.Features.DesktopWallpaper.Services.System.WallpaperTrayService>();
                    services.AddSingleton<
                        LockscreenGif.Core.Abstractions.IAppPathsAndSettingsStore,
                        LockscreenGif.Platform.Windows.WindowsAppPathsAndSettingsStore
                    >();
                    services.AddSingleton<
                        LockscreenGif.Core.Abstractions.IDesktopEnvironmentDetector,
                        LockscreenGif.Platform.Windows.WindowsDesktopEnvironmentDetector
                    >();
                    services.AddSingleton<
                        LockscreenGif.Core.Abstractions.IPowerAndSessionProvider,
                        LockscreenGif.Platform.Windows.WindowsPowerAndSessionProvider
                    >();
                    services.AddTransient<LockscreenGif.Features.DesktopWallpaper.ViewModels.DesktopWallpaperViewModel>();
                    services.AddTransient<LockscreenGif.Features.DesktopWallpaper.Views.DesktopWallpaperPage>();
                    services.AddSingleton<LockscreenGif.Features.Reporting.ProblemReportService>();
                    services.AddSingleton<LockscreenGif.Features.LockscreenReliability.LockscreenSetupCheckService>();
                    services.AddSingleton<LockscreenGif.Features.LockscreenReliability.LockscreenLibraryStore>();
                    services.AddSingleton<LockscreenGif.Features.LockscreenReliability.LockscreenHealthService>();

                    // Cloud Gallery Feature (no network calls at startup)
                    services.AddSingleton<LockscreenGif.Core.Features.CloudGallery.CloudSettingsStore>();
                    services.AddSingleton<LockscreenGif.Core.Features.CloudGallery.ICloudCatalogSource>(sp =>
                    {
                        var settings = sp.GetRequiredService<LockscreenGif.Core.Features.CloudGallery.CloudSettingsStore>().Load();
                        return new LockscreenGif.Core.Features.CloudGallery.HttpCloudCatalogSource(
                            appVersion: LockscreenGif.Helpers.BuildInfo.ShortVersion,
                            baseUrlOverride: settings.CatalogBaseUrlOverride,
                            maxCacheBytes: settings.MaxCacheBytes
                        );
                    });
                    services.AddTransient<LockscreenGif.Features.CloudGallery.ViewModels.CloudGalleryViewModel>();
                    services.AddTransient<LockscreenGif.Features.CloudGallery.Views.CloudGalleryPage>();

                    // Views and ViewModels
                    services.AddTransient<HomeViewModel>();
                    services.AddTransient<HomePage>();
                    services.AddTransient<MainViewModel>();
                    services.AddTransient<MainPage>();
                    services.AddTransient<SettingsViewModel>();
                    services.AddTransient<SettingsPage>();

                    // Configuration
                    services.Configure<LocalSettingsOptions>(context.Configuration.GetSection(nameof(LocalSettingsOptions)));
                }
            )
            .Build();

        App.GetService<IAppNotificationService>().Initialize();
        Logger.SetLogDirectoryProvider(() => App.GetService<LockscreenGif.Core.Abstractions.IAppPathsAndSettingsStore>().LogDirectory);
        Logger.CleanupOldLogFiles();
        UnhandledException += App_UnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;

        Logger.Info($"App starting up. Version {BuildInfo.Version}. Windows {Environment.OSVersion}.");
        FfmpegService.CleanupTempDirectories();
        GifSkiService.CleanupTempDirectories();
    }

    private void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        HandleCrash(e.Exception, handledOnUIThread: true);
        e.Handled = true;
    }

    private void CurrentDomain_UnhandledException(object s, System.UnhandledExceptionEventArgs e)
    {
        HandleCrash((Exception)e.ExceptionObject, handledOnUIThread: false);
    }

    private void TaskScheduler_UnobservedTaskException(object? s, UnobservedTaskExceptionEventArgs e)
    {
        Logger.Error("Unobserved background task exception", e.Exception);
        e.SetObserved();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        base.OnLaunched(args);

        await App.GetService<IActivationService>().ActivateAsync(args);
        GetService<WindowsSessionMonitor>().Start(WindowNative.GetWindowHandle(MainWindow));
        MainWindow.AppWindow.Closing += MainWindow_Closing;
        if (MainWindow.Content is ShellPage shell)
        {
            shell.InitializeAnalytics();
        }
        if (!_closePending)
        {
            GetService<AnalyticsService>().Track(AnalyticsEvent.AppOpened);
            (MainWindow.Content as ShellPage)?.StartPageAnalytics();
        }

        try
        {
            var trayService = GetService<LockscreenGif.Features.DesktopWallpaper.Services.System.WallpaperTrayService>();
            var trayReady = trayService.EnsureTrayIcon();

            TryHideToTrayHandler = () =>
            {
                if (!LockscreenGif.Features.DesktopWallpaper.Services.System.WallpaperTrayService.GetCloseToTray())
                {
                    return false;
                }
                if (trayService.EnsureTrayIcon())
                {
                    MainWindow.AppWindow.Hide();
                    Logger.Info("Tray: hidden to tray");
                    trayService.ShowMinimizeBalloonOnce();
                    return true;
                }
                Logger.Warn("Tray icon creation failed; falling back to normal exit.");
                return false;
            };

            PromptWaitOnLockscreenBusyHandler = async () =>
            {
                LockscreenGif.Features.DesktopWallpaper.Services.System.WallpaperTrayService.RestoreMainWindow();
                var xamlRoot = MainWindow.Content?.XamlRoot;
                if (xamlRoot == null)
                {
                    return false;
                }

                var prompt = new Microsoft.UI.Xaml.Controls.ContentDialog
                {
                    XamlRoot = xamlRoot,
                    Title = "Lockscreen operation in progress",
                    Content = "A lockscreen operation is still running. Wait or exit anyway?",
                    PrimaryButtonText = "Wait",
                    SecondaryButtonText = "Exit anyway",
                    DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Primary,
                };
                var result = await prompt.ShowAsync();
                return result == Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary;
            };

            StopWallpaperOnExitHandler = async () =>
            {
                var engineService = GetService<LockscreenGif.Features.DesktopWallpaper.Services.IWallpaperEngineService>();
                if (!engineService.PerformanceMonitor.Rules.KeepRunningOnAppClose)
                {
                    await engineService.StopAsync();
                }
            };

            DisposeTrayHandler = () => trayService.Dispose();
            LogTrayInfoHandler = msg => Logger.Info(msg);

            LockscreenGif.Features.DesktopWallpaper.Services.System.WallpaperStartupService.RepairStartupIfEnabled();

            var isAutostart = Environment
                .GetCommandLineArgs()
                .Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase));
            if (isAutostart)
            {
                if (trayReady)
                {
                    MainWindow.AppWindow.Hide();
                    Logger.Info("Tray: hidden to tray (--autostart)");
                }
                else
                {
                    Logger.Warn("Tray icon creation failed during --autostart; keeping window visible.");
                }
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    if (isAutostart)
                    {
                        var cmdArgs = Environment.GetCommandLineArgs();
                        var delayIdx = Array.FindIndex(cmdArgs, a => string.Equals(a, "--delay", StringComparison.OrdinalIgnoreCase));
                        var delaySeconds = 0;
                        if (delayIdx >= 0 && delayIdx + 1 < cmdArgs.Length && int.TryParse(cmdArgs[delayIdx + 1], out var parsedDelay))
                        {
                            delaySeconds = parsedDelay;
                        }
                        else
                        {
                            delaySeconds =
                                LockscreenGif.Features.DesktopWallpaper.Services.System.WallpaperStartupService.GetStartupDelaySeconds();
                        }

                        if (delaySeconds > 0)
                        {
                            await Task.Delay(delaySeconds * 1000);
                        }
                    }

                    var libService = GetService<LockscreenGif.Features.DesktopWallpaper.Services.Library.IWallpaperLibraryService>();
                    var engineService = GetService<LockscreenGif.Features.DesktopWallpaper.Services.IWallpaperEngineService>();
                    await libService.InitializeAsync();
                    var savedSettings = libService.Settings;

                    var targetPath = savedSettings.LastActiveWallpaperPath;
                    string? targetTitle = null;
                    if (string.IsNullOrWhiteSpace(targetPath))
                    {
                        var lastEntry =
                            libService.Items.FirstOrDefault(e => e.Id == savedSettings.LastActiveWallpaperId)
                            ?? libService.Items.FirstOrDefault();
                        if (lastEntry != null)
                        {
                            targetPath = lastEntry.SourcePathOrUrl;
                            targetTitle = lastEntry.Title;
                        }
                    }

                    if (string.IsNullOrWhiteSpace(targetPath))
                    {
                        return;
                    }

                    var isWebUrl =
                        targetPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        || targetPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                    if (!isWebUrl && !File.Exists(targetPath))
                    {
                        Logger.Warn($"Saved wallpaper file not found on startup; skipping restore: '{targetPath}'");
                        await libService.ClearActiveWallpaperAsync();
                        return;
                    }

                    engineService.LayoutMode = savedSettings.SavedLayoutMode;
                    var item = LockscreenGif.Features.DesktopWallpaper.Models.WallpaperItem.FromPathOrUrl(targetPath, targetTitle);
                    item.FitMode = savedSettings.SavedFitMode;
                    item.Volume = Math.Clamp(savedSettings.SavedVolume, 0.0, 1.0);
                    item.IsMuted = savedSettings.SavedIsMuted;
                    item.PlaybackSpeed = savedSettings.SavedPlaybackSpeed > 0 ? savedSettings.SavedPlaybackSpeed : 1.0;
                    item.Loop = savedSettings.SavedLoop;

                    // Wait for Windows shell (Progman / WorkerW) up to 30 s (Fast Startup / autostart readiness)
                    var shellReady = false;
                    for (var attempt = 0; attempt < 60; attempt++)
                    {
                        if (LockscreenGif.Features.DesktopWallpaper.Services.Native.DesktopAttachHelper.FindDesktopHost() != null)
                        {
                            shellReady = true;
                            break;
                        }
                        await Task.Delay(500);
                    }
                    LockscreenGif.Features.DesktopWallpaper.Services.Performance.WallpaperPowerTimelineLog.Write(
                        "SHELL",
                        $"startup_shell_ready={shellReady}"
                    );

                    if (!await engineService.ApplyWallpaperAsync(item))
                    {
                        Logger.Warn($"Failed to restore saved wallpaper '{targetPath}': {engineService.CurrentErrorMessage}");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Failed to restore desktop wallpaper on startup: {ex.Message}");
                }
            });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to initialize wallpaper tray or autostart: {ex.Message}");
        }
    }

    private static void CreateDump(Exception exception)
    {
        var dumpFilePath = Path.Combine(Logger.GetLogPath(), "CrashDump.dmp");

        using var fs = new FileStream(dumpFilePath, FileMode.Create);
        var process = Process.GetCurrentProcess();
        DumpCreator.MiniDumpWriteDump(
            process.Handle,
            (uint)process.Id,
            fs.SafeFileHandle,
            DumpCreator.Typ.MiniDumpNormal,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero
        );
    }

    private void HandleCrash(Exception ex, bool handledOnUIThread)
    {
        try
        {
            GetService<AnalyticsService>().TrackFailure(AnalyticsEvent.AppError, ex, handled: false);
        }
        catch
        {
            // Analytics must never interfere with crash handling.
        }
        try
        {
            GetService<DiagnosticsSessionService>().Interrupt($"App error: {ex.GetType().Name} (0x{ex.HResult:X8}): {ex.Message}");
        }
        catch (Exception recordingError)
        {
            Logger.Error("Could not checkpoint diagnostics during crash", recordingError);
        }
        try
        {
            CreateDump(ex);
        }
        catch (Exception dumpError)
        {
            Logger.Error("Could not create crash dump", dumpError);
        }
        Logger.Fatal("App encountered a fatal exception", ex);

        // Stop active wallpaper player and child processes before terminating
        StopWallpaperOnCrash();

        if (handledOnUIThread)
        {
            ShowDialog(ex);
        }
        else if (MainWindow?.DispatcherQueue is { } dq)
        {
            using var shown = new System.Threading.ManualResetEventSlim(false);
            if (
                dq.TryEnqueue(() =>
                {
                    try
                    {
                        ShowDialog(ex);
                    }
                    finally
                    {
                        shown.Set();
                    }
                })
            )
            {
                shown.Wait(TimeSpan.FromSeconds(15));
            }
        }

        StopAnalytics();
        Environment.Exit(1);
    }

    private static void StopWallpaperOnCrash()
    {
        try
        {
            var engine = GetService<LockscreenGif.Features.DesktopWallpaper.Services.IWallpaperEngineService>();
            engine.StopAsync().Wait(TimeSpan.FromSeconds(2));
        }
        catch { }
    }

    private static void StopAnalytics()
    {
        try
        {
            GetService<AnalyticsService>().Stop();
        }
        catch
        {
            // Closing the app must never wait for analytics delivery or cleanup.
        }
    }

    private static string BuildRedactedDiagnosticInfo(Exception ex)
    {
        var redactor = new DiagnosticRedactor(new Models.Diagnostics.DiagnosticSession());
        var raw =
            $"LockscreenGif v{BuildInfo.Version}\n"
            + $"OS: {Environment.OSVersion}\n"
            + $"Exception: {ex.GetType().Name} (0x{ex.HResult:X8})\n"
            + $"Message: {ex.Message}\n"
            + $"Stack:\n{ex.StackTrace}";
        return redactor.Redact(raw) ?? $"Exception: {ex.GetType().Name} (0x{ex.HResult:X8})";
    }

    private static void ShowDialog(Exception ex)
    {
        if (MainWindow?.Content?.XamlRoot is { } xamlRoot)
        {
            try
            {
                var redactedInfo = BuildRedactedDiagnosticInfo(ex);
                var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog
                {
                    XamlRoot = xamlRoot,
                    Title = "LockscreenGif encountered an unexpected problem",
                    Content =
                        "LockscreenGif ran into an unexpected error and needs to close.\n\nNo personal paths, user names, or media names are included when copying diagnostic info.",
                    PrimaryButtonText = "Copy diagnostic info",
                    CloseButtonText = "Close",
                    DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Close,
                };
                dialog.PrimaryButtonClick += (_, _) =>
                {
                    try
                    {
                        var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
                        pkg.SetText(redactedInfo);
                        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
                    }
                    catch { }
                };
                dialog.ShowAsync().AsTask().GetAwaiter().GetResult();
                return;
            }
            catch { }
        }

        const uint MB_ICONERROR = 0x00000010u;
        const uint MB_OK = 0x00000000u;

        var hwnd = MainWindow != null ? WindowNative.GetWindowHandle(MainWindow) : IntPtr.Zero;
        _ = MessageBox(
            hwnd,
            $"LockscreenGif encountered an unexpected error ({ex.GetType().Name}) and needs to close.\n\nDiagnostic details have been saved to your LockscreenGif logs folder.",
            "LockscreenGif — Unexpected Error",
            MB_ICONERROR | MB_OK
        );
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);
}
