using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Features.DesktopWallpaper.Models;
using Windows.System.Power;

namespace LockscreenGif.Platform.Windows;

public sealed class WindowsAppPathsAndSettingsStore : IAppPathsAndSettingsStore
{
    public string LogDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif");

    public string WallpaperCacheDirectory => Path.Combine(LogDirectory, "wallpaper-cache");

    public string SettingsFilePath => Path.Combine(LogDirectory, "wallpaper-settings.json");

    public async Task<WallpaperPersistentSettings> LoadSettingsAsync()
    {
        if (!File.Exists(SettingsFilePath))
        {
            return new WallpaperPersistentSettings();
        }

        try
        {
            var json = await File.ReadAllTextAsync(SettingsFilePath).ConfigureAwait(false);
            return JsonSerializer.Deserialize<WallpaperPersistentSettings>(json) ?? new WallpaperPersistentSettings();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Failed to load settings from {SettingsFilePath}; returning defaults. {ex.Message}");
            return new WallpaperPersistentSettings();
        }
    }

    public async Task SaveSettingsAsync(WallpaperPersistentSettings settings)
    {
        Directory.CreateDirectory(LogDirectory);
        var json = JsonSerializer.Serialize(settings);
        var tmpPath = SettingsFilePath + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tmpPath, json).ConfigureAwait(false);
            File.Move(tmpPath, SettingsFilePath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
            catch
            {
                // Ignore cleanup failure.
            }
            throw;
        }
    }
}

public sealed class WindowsDesktopEnvironmentDetector : IDesktopEnvironmentDetector
{
    public DesktopEnvironmentInfo Detect() => new("Windows", "Win32", "Explorer", DesktopSupportLevel.Supported);
}

public sealed class WindowsPowerAndSessionProvider : IPowerAndSessionProvider, IDisposable
{
    private const int WtsCurrentSession = -1;
    private const int WtsSessionInfoEx = 24;
    private const int WtsActive = 0;
    private const int WtsSessionStateUnlock = 1;
    private const uint DesktopSwitchDesktop = 0x0100;
    private const uint WmWtsSessionChange = 0x02B1;
    private const int WtsSessionLock = 0x7;
    private const int WtsSessionUnlock = 0x8;
    private const int NotifyForThisSession = 0;
    private const uint WmDestroy = 0x0002;
    private const uint WmClose = 0x0010;
    private static readonly nint HwndMessage = new(-3);

    private readonly object _listenerLock = new();
    private EventHandler<bool>? _sessionLockStateChanged;
    private Thread? _listenerThread;
    private nint _messageHwnd;
    private WndProcDelegate? _wndProcDelegate;
    private bool _disposed;

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(
        nint hServer,
        int sessionId,
        int wtsInfoClass,
        out nint ppBuffer,
        out int pBytesReturned
    );

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(nint pMemory);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSRegisterSessionNotification(nint hWnd, int dwFlags);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSUnRegisterSessionNotification(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(nint hDesktop);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam
    );

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern nint DefWindowProc(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetMessageW")]
    private static extern int GetMessage(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern nint DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    public event EventHandler<bool>? SessionLockStateChanged
    {
        add
        {
            lock (_listenerLock)
            {
                if (_disposed)
                {
                    return;
                }

                _sessionLockStateChanged += value;
                if (_listenerThread == null && _sessionLockStateChanged != null)
                {
                    StartSessionListener();
                }
            }
        }
        remove
        {
            lock (_listenerLock)
            {
                _sessionLockStateChanged -= value;
                if (_sessionLockStateChanged == null)
                {
                    StopSessionListener();
                }
            }
        }
    }

    public PowerAndSessionSnapshot GetSnapshot()
    {
        var onBattery = false;
        var saverOn = false;
        try
        {
            saverOn = PowerManager.EnergySaverStatus == EnergySaverStatus.On;
            onBattery = PowerManager.PowerSupplyStatus != PowerSupplyStatus.Adequate;
        }
        catch
        {
            if (GetSystemPowerStatus(out var status))
            {
                onBattery = status.ACLineStatus == 0;
                saverOn = status.SystemStatusFlag == 1;
            }
        }

        var isRemote = GetSystemMetrics(0x1000) != 0;
        var isLocked = DetectWorkstationLocked();
        return new PowerAndSessionSnapshot(onBattery, saverOn, isLocked, isRemote);
    }

    internal static bool EvaluateWorkstationLock(bool infoValid, bool active, bool flagsUnlock, bool desktopAccessible)
    {
        if (!infoValid)
        {
            return !desktopAccessible;
        }

        if (!active)
        {
            return true;
        }

        if (flagsUnlock)
        {
            return false;
        }

        return !desktopAccessible;
    }

    private static bool DetectWorkstationLocked()
    {
        bool infoValid = false;
        bool active = false;
        bool flagsUnlock = false;

        if (WTSQuerySessionInformation(0, WtsCurrentSession, WtsSessionInfoEx, out var buffer, out var bytesReturned))
        {
            try
            {
                if (buffer != 0 && bytesReturned >= 16)
                {
                    var level = Marshal.ReadInt32(buffer, 0);
                    if (level == 1)
                    {
                        infoValid = true;
                        active = Marshal.ReadInt32(buffer, 8) == WtsActive;
                        flagsUnlock = Marshal.ReadInt32(buffer, 12) == WtsSessionStateUnlock;
                    }
                }
            }
            finally
            {
                if (buffer != 0)
                {
                    WTSFreeMemory(buffer);
                }
            }
        }

        bool desktopAccessible = false;
        try
        {
            var hInputDesktop = OpenInputDesktop(0, false, DesktopSwitchDesktop);
            if (hInputDesktop != 0)
            {
                desktopAccessible = true;
                CloseDesktop(hInputDesktop);
            }
        }
        catch
        {
            // Ignore desktop query failure and rely on WTS state.
        }

        return EvaluateWorkstationLock(infoValid, active, flagsUnlock, desktopAccessible);
    }

    private void StartSessionListener()
    {
        _listenerThread = new Thread(SessionListenerLoop) { IsBackground = true, Name = "LockscreenGif.SessionLockListener" };
        _listenerThread.Start();
    }

    private void StopSessionListener()
    {
        var hwnd = _messageHwnd;
        if (hwnd != 0)
        {
            PostMessage(hwnd, WmClose, 0, 0);
        }
        _listenerThread = null;
        _messageHwnd = 0;
    }

    private void SessionListenerLoop()
    {
        var hwnd = CreateWindowEx(0, "STATIC", "LockscreenGifSessionListener", 0, 0, 0, 0, 0, HwndMessage, 0, 0, 0);
        if (hwnd == 0)
        {
            return;
        }

        _wndProcDelegate = ListenerWndProc;
        SetWindowLongPtr(
            hwnd,
            -4 /* GWLP_WNDPROC */
            ,
            Marshal.GetFunctionPointerForDelegate(_wndProcDelegate)
        );
        _messageHwnd = hwnd;

        var registered = WTSRegisterSessionNotification(hwnd, NotifyForThisSession);
        try
        {
            while (GetMessage(out var msg, 0, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        finally
        {
            if (registered)
            {
                WTSUnRegisterSessionNotification(hwnd);
            }

            if (_messageHwnd == hwnd)
            {
                _messageHwnd = 0;
            }
            DestroyWindow(hwnd);
        }
    }

    private nint ListenerWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WmWtsSessionChange)
        {
            var reason = wParam.ToInt32();
            if (reason == WtsSessionLock)
            {
                _sessionLockStateChanged?.Invoke(this, true);
            }
            else if (reason == WtsSessionUnlock)
            {
                _sessionLockStateChanged?.Invoke(this, false);
            }
            return 0;
        }

        if (msg == WmClose)
        {
            DestroyWindow(hWnd);
            return 0;
        }

        if (msg == WmDestroy)
        {
            PostQuitMessage(0);
            return 0;
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        lock (_listenerLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _sessionLockStateChanged = null;
            StopSessionListener();
        }
    }
}
