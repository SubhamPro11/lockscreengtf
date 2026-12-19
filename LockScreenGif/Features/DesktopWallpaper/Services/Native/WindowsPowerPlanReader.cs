using System;
using System.Runtime.InteropServices;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Native;

/// <summary>
/// Reads the active Windows power plan's display and sleep timeouts (AC/DC)
/// and user input idle time without elevation.
/// </summary>
public static class WindowsPowerPlanReader
{
    private static readonly Guid GUID_VIDEO_SUBGROUP = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid GUID_VIDEO_POWERDOWN_TIMEOUT = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
    private static readonly Guid GUID_SLEEP_SUBGROUP = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid GUID_STANDBY_TIMEOUT = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint userRootPowerKey, out nint activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(
        nint rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        out uint acValueIndex
    );

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(
        nint rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        out uint dcValueIndex
    );

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);

    public static (uint DisplayTimeoutSeconds, uint SleepTimeoutSeconds) ReadActiveTimeouts(bool isOnBattery)
    {
        nint schemePtr = 0;
        try
        {
            if (PowerGetActiveScheme(0, out schemePtr) != 0 || schemePtr == 0)
            {
                return (0, 0);
            }

            var schemeGuid = Marshal.PtrToStructure<Guid>(schemePtr);
            var videoSub = GUID_VIDEO_SUBGROUP;
            var videoTimeout = GUID_VIDEO_POWERDOWN_TIMEOUT;
            var sleepSub = GUID_SLEEP_SUBGROUP;
            var sleepTimeout = GUID_STANDBY_TIMEOUT;

            uint displaySec = 0;
            uint sleepSec = 0;

            if (isOnBattery)
            {
                PowerReadDCValueIndex(0, ref schemeGuid, ref videoSub, ref videoTimeout, out displaySec);
                PowerReadDCValueIndex(0, ref schemeGuid, ref sleepSub, ref sleepTimeout, out sleepSec);
            }
            else
            {
                PowerReadACValueIndex(0, ref schemeGuid, ref videoSub, ref videoTimeout, out displaySec);
                PowerReadACValueIndex(0, ref schemeGuid, ref sleepSub, ref sleepTimeout, out sleepSec);
            }

            return (displaySec, sleepSec);
        }
        catch
        {
            return (0, 0);
        }
        finally
        {
            if (schemePtr != 0)
            {
                LocalFree(schemePtr);
            }
        }
    }
}
