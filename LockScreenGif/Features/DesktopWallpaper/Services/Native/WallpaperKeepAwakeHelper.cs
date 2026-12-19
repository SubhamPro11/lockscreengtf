using System;
using System.Runtime.InteropServices;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Native;

/// <summary>
/// Single, isolated helper permitted to call SetThreadExecutionState for the optional
/// "Keep the PC awake while the wallpaper plays" setting (OFF by default).
/// </summary>
public static class WallpaperKeepAwakeHelper
{
    [Flags]
    private enum ExecutionState : uint
    {
        EsAwaymodeRequired = 0x00000040,
        EsContinuous = 0x80000000,
        EsDisplayRequired = 0x00000002,
        EsSystemRequired = 0x00000001,
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern ExecutionState SetThreadExecutionState(ExecutionState esFlags);

    private static bool _isKeepingAwake;

    public static bool IsKeepingAwake => _isKeepingAwake;

    public static void SetKeepAwake(bool enable)
    {
        if (enable == _isKeepingAwake)
        {
            return;
        }

        try
        {
            if (enable)
            {
                SetThreadExecutionState(ExecutionState.EsContinuous | ExecutionState.EsSystemRequired | ExecutionState.EsDisplayRequired);
                _isKeepingAwake = true;
            }
            else
            {
                SetThreadExecutionState(ExecutionState.EsContinuous);
                _isKeepingAwake = false;
            }
        }
        catch
        {
            _isKeepingAwake = false;
        }
    }

    public static void Release() => SetKeepAwake(false);
}
