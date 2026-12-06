using System;
using System.IO;
using System.Runtime.InteropServices;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Audio;

// Ported from Lite Wallpaper (github.com/HM-dev3/lite-wallpaper) by Hasib (@HM-dev3)
// Source: crates/litewall-media/src/audio.rs (other_app_audio_active)
/// <summary>
/// Checks whether another process currently has an active WASAPI render audio session.
/// Completely inert when not called (no background thread, no persistent COM client).
/// </summary>
internal static class WallpaperAudioSessionMonitor
{
    private const int ERender = 0;
    private const int EConsole = 0;
    private const int ClsCtxAll = 23;
    private const int AudioSessionStateActive = 1;

    public static bool IsOtherAppAudioActive()
    {
        var ownPid = (uint)Environment.ProcessId;
        var playerPid = TryReadPlayerPid();

        object? enumeratorObj = null;
        IMMDevice? device = null;
        object? mgrObj = null;
        IAudioSessionEnumerator? sessionList = null;

        try
        {
            enumeratorObj = new MMDeviceEnumerator();
            var enumerator = (IMMDeviceEnumerator)enumeratorObj;
            if (enumerator.GetDefaultAudioEndpoint(ERender, EConsole, out device) != 0 || device == null)
            {
                return false;
            }

            var iidMgr = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iidMgr, ClsCtxAll, IntPtr.Zero, out mgrObj) != 0 || mgrObj is not IAudioSessionManager2 mgr)
            {
                return false;
            }

            if (mgr.GetSessionEnumerator(out sessionList) != 0 || sessionList == null)
            {
                return false;
            }

            if (sessionList.GetCount(out var count) != 0)
            {
                return false;
            }

            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (sessionList.GetSession(i, out ctrl) != 0 || ctrl == null)
                    {
                        continue;
                    }

                    if (ctrl is not IAudioSessionControl2 ctrl2)
                    {
                        continue;
                    }

                    // S_OK (0) means system sounds session -> ignore
                    if (ctrl2.IsSystemSoundsSession() == 0)
                    {
                        continue;
                    }

                    if (ctrl2.GetProcessId(out var pid) != 0 || pid == 0 || pid == ownPid || (playerPid != 0 && pid == playerPid))
                    {
                        continue;
                    }

                    if (ctrl.GetState(out var state) == 0 && state == AudioSessionStateActive)
                    {
                        return true;
                    }
                }
                finally
                {
                    ReleaseCom(ctrl);
                }
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseCom(sessionList);
            ReleaseCom(mgrObj);
            ReleaseCom(device);
            ReleaseCom(enumeratorObj);
        }

        return false;
    }

    private static uint TryReadPlayerPid()
    {
        try
        {
            var pidPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LockscreenGif",
                "wallpaper_player.pid"
            );
            if (File.Exists(pidPath) && uint.TryParse(File.ReadAllText(pidPath).Trim(), out var pid))
            {
                return pid;
            }
        }
        catch { }
        return 0;
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
        {
            try
            {
                Marshal.ReleaseComObject(obj);
            }
            catch { }
        }
    }

    #region WASAPI Session COM Declarations

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);

        [PreserveSig]
        int GetDevice(string id, out IMMDevice? device);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(IntPtr client);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid id, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? interfacePointer);

        [PreserveSig]
        int OpenPropertyStore(int stgmAccess, out IntPtr properties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);

        [PreserveSig]
        int GetState(out int state);
    }

    [ComImport]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig]
        int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IntPtr sessionControl);

        [PreserveSig]
        int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out IntPtr audioVolume);

        [PreserveSig]
        int GetSessionEnumerator(out IAudioSessionEnumerator? sessionEnum);

        [PreserveSig]
        int RegisterSessionNotification(IntPtr sessionNotification);

        [PreserveSig]
        int UnregisterSessionNotification(IntPtr sessionNotification);

        [PreserveSig]
        int RegisterDuckNotification(string sessionId, IntPtr duckNotification);

        [PreserveSig]
        int UnregisterDuckNotification(IntPtr duckNotification);
    }

    [ComImport]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig]
        int GetCount(out int sessionCount);

        [PreserveSig]
        int GetSession(int sessionIndex, out IAudioSessionControl? session);
    }

    [ComImport]
    [Guid("F4B1A599-7266-4319-A2CA-E70A75208F6E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig]
        int GetState(out int retVal);

        [PreserveSig]
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string retVal);

        [PreserveSig]
        int SetDisplayName(string value, Guid eventContext);

        [PreserveSig]
        int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string retVal);

        [PreserveSig]
        int SetIconPath(string value, Guid eventContext);

        [PreserveSig]
        int GetGroupingParam(out Guid retVal);

        [PreserveSig]
        int SetGroupingParam(Guid overrideValue, Guid eventContext);

        [PreserveSig]
        int RegisterAudioSessionNotification(IntPtr newNotifications);

        [PreserveSig]
        int UnregisterAudioSessionNotification(IntPtr newNotifications);
    }

    [ComImport]
    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl methods (vtable inheritance)
        [PreserveSig]
        int GetState(out int retVal);

        [PreserveSig]
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string retVal);

        [PreserveSig]
        int SetDisplayName(string value, Guid eventContext);

        [PreserveSig]
        int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string retVal);

        [PreserveSig]
        int SetIconPath(string value, Guid eventContext);

        [PreserveSig]
        int GetGroupingParam(out Guid retVal);

        [PreserveSig]
        int SetGroupingParam(Guid overrideValue, Guid eventContext);

        [PreserveSig]
        int RegisterAudioSessionNotification(IntPtr newNotifications);

        [PreserveSig]
        int UnregisterAudioSessionNotification(IntPtr newNotifications);

        // IAudioSessionControl2 methods
        [PreserveSig]
        int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string retVal);

        [PreserveSig]
        int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string retVal);

        [PreserveSig]
        int GetProcessId(out uint retVal);

        [PreserveSig]
        int IsSystemSoundsSession();

        [PreserveSig]
        int SetDuckingPreference(bool optOut);
    }

    #endregion
}
