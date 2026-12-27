using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using LockscreenGif.Features.DesktopWallpaper.Services.Native;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Performance;

internal enum CoverageState
{
    Visible,
    Partial,
    Covered,
    Unknown,
}

internal readonly record struct CoverageEvaluation(
    CoverageState OverallState,
    bool AllMonitorsCovered,
    int MonitorCount,
    int OpaqueWindowCount,
    string? DiagnosticSummary = null,
    IReadOnlyList<MonitorCoverageResult>? MonitorResults = null
);

internal static class DesktopCoverageEvaluator
{
    public const int RectangleLimit = 256;
    public const int CertificateAgeMs = 2000;

    [ComImport]
    [Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig]
        int IsWindowOnCurrentVirtualDesktop(nint topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);

        [PreserveSig]
        int GetWindowDesktopId(nint topLevelWindow, out Guid desktopId);

        [PreserveSig]
        int MoveWindowToDesktop(nint topLevelWindow, [In] ref Guid desktopId);
    }

    private static readonly Guid ClsidVirtualDesktopManager = new("aa509086-5ca9-4c25-8f95-589d3c07b48a");

    public static CoverageEvaluation Evaluate(
        int ownPid,
        Func<nint, bool> isExcludedWindow,
        CoverageSettings? settings = null,
        int wallpaperPlayerPid = 0
    )
    {
        var monitors = new List<CoverageMonitorInfo>();
        DesktopNativeMethods.EnumDisplayMonitors(
            0,
            0,
            (nint hMonitor, nint hdc, ref DesktopNativeMethods.RECT lprcMonitor, nint dwData) =>
            {
                var mi = new DesktopNativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<DesktopNativeMethods.MONITORINFOEX>() };
                if (DesktopNativeMethods.GetMonitorInfo(hMonitor, ref mi))
                {
                    var id = string.IsNullOrWhiteSpace(mi.szDevice) ? $"mon{monitors.Count}" : mi.szDevice.TrimEnd('\0');
                    monitors.Add(
                        new CoverageMonitorInfo(
                            id,
                            new CoverageRect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom),
                            new CoverageRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom)
                        )
                    );
                }
                else
                {
                    monitors.Add(
                        new CoverageMonitorInfo(
                            $"mon{monitors.Count}",
                            new CoverageRect(lprcMonitor.Left, lprcMonitor.Top, lprcMonitor.Right, lprcMonitor.Bottom),
                            new CoverageRect(lprcMonitor.Left, lprcMonitor.Top, lprcMonitor.Right, lprcMonitor.Bottom)
                        )
                    );
                }
                return true;
            },
            0
        );

        if (monitors.Count == 0)
        {
            return new CoverageEvaluation(CoverageState.Unknown, false, 0, 0);
        }

        IVirtualDesktopManager? vdm = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidVirtualDesktopManager);
            if (type != null)
            {
                vdm = Activator.CreateInstance(type) as IVirtualDesktopManager;
            }
        }
        catch
        {
            vdm = null;
        }

        var windows = new List<CoverageWindowInfo>(32);
        var candidateLogs = new List<string>();
        int zOrder = 0;

        try
        {
            DesktopNativeMethods.EnumWindows(
                (nint hwnd, nint lParam) =>
                {
                    if (windows.Count >= RectangleLimit)
                    {
                        return false;
                    }

                    var isVisible = DesktopNativeMethods.IsWindowVisible(hwnd);
                    var isMinimized = DesktopNativeMethods.IsIconic(hwnd);
                    if (!isVisible || isMinimized)
                    {
                        return true;
                    }

                    if (DesktopNativeMethods.GetAncestor(hwnd, DesktopNativeMethods.GA_ROOT) != hwnd)
                    {
                        return true;
                    }

                    DesktopNativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
                    var procName = TryGetProcessName(pid);
                    var className = TryGetClassName(hwnd);
                    var exStyle = (long)DesktopNativeMethods.GetWindowLongPtr(hwnd, DesktopNativeMethods.GWL_EXSTYLE);

                    bool isCloaked =
                        DesktopNativeMethods.DwmGetWindowAttribute(hwnd, DesktopNativeMethods.DWMWA_CLOAKED, out uint cloaked, sizeof(uint))
                            == 0
                        && cloaked != 0;

                    bool onCurrentVd = !isCloaked;
                    if (vdm != null && !isCloaked)
                    {
                        try
                        {
                            if (vdm.IsWindowOnCurrentVirtualDesktop(hwnd, out var onVd) == 0)
                            {
                                onCurrentVd = onVd;
                            }
                        }
                        catch
                        {
                            onCurrentVd = !isCloaked;
                        }
                    }

                    int layeredAlpha = 255;
                    bool hasColorKey = false;
                    if (
                        (exStyle & DesktopNativeMethods.WS_EX_LAYERED) != 0
                        && DesktopNativeMethods.GetLayeredWindowAttributes(hwnd, out _, out var alpha, out var lwaFlags)
                    )
                    {
                        if ((lwaFlags & DesktopNativeMethods.LWA_ALPHA) != 0)
                        {
                            layeredAlpha = alpha;
                        }
                        hasColorKey = (lwaFlags & DesktopNativeMethods.LWA_COLORKEY) != 0;
                    }

                    bool isDesktopOrShell = isExcludedWindow(hwnd);
                    bool isWallpaperWin =
                        className is "LockscreenGif_WallpaperHost" or "mpv" || (wallpaperPlayerPid > 0 && pid == (uint)wallpaperPlayerPid);
                    bool isOurMainWin = pid == (uint)ownPid && !isWallpaperWin;

                    DesktopNativeMethods.RECT frame;
                    if (
                        DesktopNativeMethods.DwmGetWindowAttribute(
                            hwnd,
                            DesktopNativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
                            out frame,
                            Marshal.SizeOf<DesktopNativeMethods.RECT>()
                        ) != 0
                    )
                    {
                        if (!DesktopNativeMethods.GetWindowRect(hwnd, out frame))
                        {
                            return true;
                        }
                    }

                    var info = new CoverageWindowInfo(
                        hwnd,
                        procName,
                        className,
                        new CoverageRect(frame.Left, frame.Top, frame.Right, frame.Bottom),
                        zOrder++,
                        isVisible,
                        isMinimized,
                        isCloaked,
                        onCurrentVd,
                        exStyle,
                        layeredAlpha,
                        hasColorKey,
                        isOurMainWin,
                        isWallpaperWin,
                        isDesktopOrShell
                    );

                    var counted = PureDesktopCoverageEvaluator.ShouldCountWindow(info, null, out var ignoreReason);
                    if (counted)
                    {
                        candidateLogs.Add(
                            $"{procName}/{className}[{frame.Left},{frame.Top},{frame.Right},{frame.Bottom} ex=0x{exStyle:X} main={isOurMainWin}]:counted"
                        );
                    }
                    else
                    {
                        candidateLogs.Add($"{procName}/{className}:ignored({ignoreReason})");
                    }

                    windows.Add(info);
                    return true;
                },
                0
            );
        }
        finally
        {
            if (vdm != null)
            {
                try
                {
                    Marshal.ReleaseComObject(vdm);
                }
                catch { }
            }
        }

        var pure = PureDesktopCoverageEvaluator.Evaluate(windows, monitors, settings);
        var monitorSummaries = new List<string>(pure.Monitors.Count);
        bool anyPartial = false;
        int countedWindows = 0;

        for (int i = 0; i < pure.Monitors.Count; i++)
        {
            var mr = pure.Monitors[i];
            monitorSummaries.Add($"mon{i}:covered={mr.Covered},frac={mr.CoveredFraction:P1}");
            if (!mr.Covered && mr.CoveredFraction > 0)
            {
                anyPartial = true;
            }
            countedWindows += mr.TopCoveringWindows.Count;
        }

        var overall = pure.AllMonitorsCovered ? CoverageState.Covered : (anyPartial ? CoverageState.Partial : CoverageState.Visible);
        var summary = $"monitors=[{string.Join("; ", monitorSummaries)}] windows=[{string.Join("; ", candidateLogs)}]";
        return new CoverageEvaluation(overall, pure.AllMonitorsCovered, monitors.Count, countedWindows, summary, pure.Monitors);
    }

    private static string TryGetProcessName(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch
        {
            return $"pid:{pid}";
        }
    }

    private static string TryGetClassName(nint hwnd)
    {
        var sb = new StringBuilder(64);
        DesktopNativeMethods.GetClassName(hwnd, sb, sb.Capacity);
        return sb.Length > 0 ? sb.ToString() : "?";
    }
}
