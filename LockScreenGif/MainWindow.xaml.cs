using System.Runtime.InteropServices;
using LockscreenGif.Features.DesktopWallpaper.Services.Native;
using LockscreenGif.Helpers;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace LockscreenGif;

public sealed partial class MainWindow : WindowEx
{
    private const uint WM_QUERYENDSESSION = 0x0011;
    private const uint WM_ENDSESSION = 0x0016;
    private const uint WM_DISPLAYCHANGE = 0x007E;

    private Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue;

    private UISettings settings;
    private nint _prevWndProc;
    private DesktopNativeMethods.WndProc? _wndProcDelegate;

    public MainWindow()
    {
        InitializeComponent();
        HookEndSessionWndProc();

        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        Content = null;
        Title = "AppDisplayName".GetLocalized();
        ExtendsContentIntoTitleBar = true;

        // Theme change code picked from https://github.com/microsoft/WinUI-Gallery/pull/1239
        dispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        settings = new UISettings();
        settings.ColorValuesChanged += Settings_ColorValuesChanged; // cannot use FrameworkElement.ActualThemeChanged event

        Activated += MainWindow_Activated;
        SizeChanged += (_, _) => ClampWindowToWorkArea();
        Closed += (_, _) =>
        {
            GlassFallbackManager.Shutdown();
        };
        GlassFallbackManager.Initialize(this);
        GlassFallbackManager.FallbackStateChanged += (_, _) => dispatcherQueue.TryEnqueue(RefreshBackdrop);
        RefreshBackdrop();
        ClampWindowToWorkArea();
    }

    internal void RefreshBackdrop()
    {
        try
        {
            var shouldUseMica =
                !GlassFallbackManager.IsFallbackActive && Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported();
            if (shouldUseMica)
            {
                if (SystemBackdrop is not MicaBackdrop)
                {
                    SystemBackdrop = new MicaBackdrop();
                }
            }
            else if (SystemBackdrop is not null)
            {
                SystemBackdrop = null;
            }
        }
        catch { }
    }

    internal void ClampWindowToWorkArea()
    {
        try
        {
            if (
                AppWindow.Presenter
                    is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Maximized }
                || AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen
            )
            {
                return;
            }

            var displayArea = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                AppWindow.Id,
                Microsoft.UI.Windowing.DisplayAreaFallback.Nearest
            );
            if (displayArea is null)
            {
                return;
            }

            var work = displayArea.WorkArea;
            var size = AppWindow.Size;
            var pos = AppWindow.Position;

            var newW = Math.Min(size.Width, work.Width);
            var newH = Math.Min(size.Height, work.Height);
            if (newW != size.Width || newH != size.Height)
            {
                AppWindow.Resize(new Windows.Graphics.SizeInt32(newW, newH));
            }

            var newX = Math.Clamp(pos.X, work.X, Math.Max(work.X, work.X + work.Width - newW));
            var newY = Math.Clamp(pos.Y, work.Y, Math.Max(work.Y, work.Y + work.Height - newH));
            if (newX != pos.X || newY != pos.Y)
            {
                AppWindow.Move(new Windows.Graphics.PointInt32(newX, newY));
            }
        }
        catch { }
    }

    private void MainWindow_Activated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        GlassFallbackManager.SetWindowActive(args.WindowActivationState != Microsoft.UI.Xaml.WindowActivationState.Deactivated);
    }

    // this handles updating the caption button colors correctly when indows system theme is changed
    // while the app is open
    private void Settings_ColorValuesChanged(UISettings sender, object args)
    {
        // This calls comes off-thread, hence we will need to dispatch it to current app's thread
        dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                var themeService = App.GetService<Contracts.Services.IThemeSelectorService>();
                await themeService.RefreshSystemThemeAsync();
            }
            catch
            {
                TitleBarHelper.ApplySystemThemeToCaptionButtons();
            }
        });
    }

    private void HookEndSessionWndProc()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        if (hwnd == 0)
        {
            return;
        }

        _wndProcDelegate = MainWindowWndProc;
        var newProcPtr = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);
        _prevWndProc = DesktopNativeMethods.SetWindowLongPtr(hwnd, DesktopNativeMethods.GWLP_WNDPROC, newProcPtr);
    }

    private nint MainWindowWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_DISPLAYCHANGE)
        {
            dispatcherQueue.TryEnqueue(ClampWindowToWorkArea);
        }
        else if (msg == WM_QUERYENDSESSION || (msg == WM_ENDSESSION && wParam != 0))
        {
            App.IsSystemSessionEnding = true;
            Logger.Info($"System session ending (msg=0x{msg:X}); allowing normal app exit.");
        }

        return _prevWndProc != 0
            ? DesktopNativeMethods.CallWindowProc(_prevWndProc, hWnd, msg, wParam, lParam)
            : DesktopNativeMethods.DefWindowProc(hWnd, msg, wParam, lParam);
    }
}
