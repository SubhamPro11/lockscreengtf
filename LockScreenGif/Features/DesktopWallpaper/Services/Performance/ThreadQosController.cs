using System;
using System.Runtime.InteropServices;
using LockscreenGif.Features.DesktopWallpaper.Services.Native;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Performance;

// Ported from Lite Wallpaper (github.com/HM-dev3/lite-wallpaper) by Hasib (@HM-dev3)
// Source: crates/litewall-win/src/qos.rs
internal enum ThreadQosMode
{
    Managed,
    Eco,
    Deadline,
}

/// <summary>
/// Optional Windows 11 (build 22000+) thread power-throttling hint (EcoQoS).
/// Does not modify process priority, timer resolution, or working set.
/// Permanently disables itself if the OS rejects the hint.
/// </summary>
internal sealed class ThreadQosController
{
    private readonly bool _capable;
    private readonly string _ownerName;
    private bool _failed;
    private bool _initialized;
    private ThreadQosMode _applied = ThreadQosMode.Managed;

    public ThreadQosController(string ownerName)
    {
        _ownerName = ownerName;
        _capable = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    }

    public bool IsSupported => _capable && !_failed;

    public bool SetCurrentThread(ThreadQosMode mode) =>
        SetThread(DesktopNativeMethods.GetCurrentThread(), mode);

    public bool SetThreadById(uint threadId, ThreadQosMode mode)
    {
        if (!_capable || _failed || threadId == 0 || (_initialized && mode == _applied))
        {
            return false;
        }

        var hThread = DesktopNativeMethods.OpenThread(DesktopNativeMethods.THREAD_SET_INFORMATION, false, threadId);
        if (hThread == 0)
        {
            return false;
        }

        try
        {
            return SetThread(hThread, mode);
        }
        finally
        {
            DesktopNativeMethods.CloseHandle(hThread);
        }
    }

    private bool SetThread(nint threadHandle, ThreadQosMode mode)
    {
        if (!_capable || _failed || (_initialized && mode == _applied))
        {
            return false;
        }

        var state = new DesktopNativeMethods.THREAD_POWER_THROTTLING_STATE
        {
            Version = DesktopNativeMethods.THREAD_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = mode == ThreadQosMode.Managed ? 0u : DesktopNativeMethods.THREAD_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask = mode == ThreadQosMode.Eco ? DesktopNativeMethods.THREAD_POWER_THROTTLING_EXECUTION_SPEED : 0u,
        };

        var ok = DesktopNativeMethods.SetThreadInformation(
            threadHandle,
            DesktopNativeMethods.ThreadPowerThrottling,
            ref state,
            (uint)Marshal.SizeOf<DesktopNativeMethods.THREAD_POWER_THROTTLING_STATE>()
        );

        if (!ok)
        {
            var err = Marshal.GetLastWin32Error();
            _failed = true;
            DesktopAttachHelper.LogAttach($"QoS mode failed for {_ownerName}: err=0x{err:X8}; disabling EcoQoS hint");
            return false;
        }

        _applied = mode;
        _initialized = true;
        DesktopAttachHelper.LogAttach($"QoS mode: {mode} (owner={_ownerName})");
        return true;
    }
}
