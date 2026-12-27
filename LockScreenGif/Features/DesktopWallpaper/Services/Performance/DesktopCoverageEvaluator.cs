using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using LockscreenGif.Features.DesktopWallpaper.Services.Native;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Performance;

// Ported from Lite Wallpaper (github.com/HM-dev3/lite-wallpaper) by Hasib (@HM-dev3)
// Sources: crates/litewall-core/src/coverage.rs, crates/litewall-core/src/host.rs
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
    string? DiagnosticSummary = null
);

internal static class DesktopCoverageEvaluator
{
    public const int RectangleLimit = 256;
    public const int CertificateAgeMs = 2000;

    private static DesktopNativeMethods.RECT Clip(DesktopNativeMethods.RECT a, DesktopNativeMethods.RECT b) =>
        new()
        {
            Left = Math.Max(a.Left, b.Left),
            Top = Math.Max(a.Top, b.Top),
            Right = Math.Min(a.Right, b.Right),
            Bottom = Math.Min(a.Bottom, b.Bottom),
        };

    private static ulong Area(DesktopNativeMethods.RECT rect)
    {
        if (rect.Right <= rect.Left || rect.Bottom <= rect.Top)
        {
            return 0;
        }
        return (ulong)(long)(rect.Right - rect.Left) * (ulong)(long)(rect.Bottom - rect.Top);
    }

    /// <summary>
    /// Windows 10 rejects DWMWA_SYSTEMBACKDROP_TYPE. Treat unsupported/missing attributes
    /// as "no system backdrop" rather than an unverifiable surface.
    /// </summary>
    public static bool IsBackdropUncertain(int hresult, uint backdropKind)
    {
        const int E_INVALIDARG = unchecked((int)0x80070057);
        const int E_NOTIMPL = unchecked((int)0x80004001);
        const int ERROR_INVALID_DATA = unchecked((int)0x8007000D);
        const int ERROR_NOT_FOUND = unchecked((int)0x80070490);

        if (hresult < 0)
        {
            return hresult != E_INVALIDARG && hresult != E_NOTIMPL && hresult != ERROR_INVALID_DATA && hresult != ERROR_NOT_FOUND;
        }

        // 0 = DWMSBT_AUTO, 1 = DWMSBT_NONE; other backdrop types (Mica/Acrylic/Tabbed) are translucent.
        return backdropKind > 1;
    }

    public static CoverageState Classify(IReadOnlyList<DesktopNativeMethods.RECT> input, DesktopNativeMethods.RECT target, bool uncertain)
    {
        var targetArea = Area(target);
        if (targetArea == 0 || input.Count > RectangleLimit)
        {
            return CoverageState.Unknown;
        }

        var rectangles = new List<DesktopNativeMethods.RECT>(input.Count);
        var edges = new List<int>(input.Count * 2);

        for (int i = 0; i < input.Count; i++)
        {
            var clipped = Clip(input[i], target);
            if (Area(clipped) == 0)
            {
                continue;
            }
            rectangles.Add(clipped);
            edges.Add(clipped.Left);
            edges.Add(clipped.Right);
        }

        if (rectangles.Count == 0)
        {
            return uncertain ? CoverageState.Unknown : CoverageState.Visible;
        }

        edges.Sort();
        var uniqueEdges = new List<int>(edges.Count);
        for (int i = 0; i < edges.Count; i++)
        {
            if (i == 0 || edges[i] != edges[i - 1])
            {
                uniqueEdges.Add(edges[i]);
            }
        }

        ulong coveredArea = 0;
        var intervals = new List<(int Top, int Bottom)>();

        for (int i = 1; i < uniqueEdges.Count; i++)
        {
            var left = uniqueEdges[i - 1];
            var right = uniqueEdges[i];
            intervals.Clear();

            for (int r = 0; r < rectangles.Count; r++)
            {
                var rect = rectangles[r];
                if (rect.Left <= left && rect.Right >= right)
                {
                    intervals.Add((rect.Top, rect.Bottom));
                }
            }

            intervals.Sort((a, b) => a.Top != b.Top ? a.Top.CompareTo(b.Top) : a.Bottom.CompareTo(b.Bottom));

            ulong height = 0;
            int end = target.Top;
            for (int j = 0; j < intervals.Count; j++)
            {
                var top = Math.Max(intervals[j].Top, end);
                if (intervals[j].Bottom > top)
                {
                    height += (ulong)(long)(intervals[j].Bottom - top);
                }
                end = Math.Max(end, intervals[j].Bottom);
            }

            coveredArea += height * (ulong)(long)(right - left);
        }

        if (coveredArea == targetArea)
        {
            return CoverageState.Covered;
        }
        if (coveredArea != 0)
        {
            return CoverageState.Partial;
        }
        return uncertain ? CoverageState.Unknown : CoverageState.Visible;
    }

    public static CoverageEvaluation Evaluate(int ownPid, Func<nint, bool> isExcludedWindow)
    {
        var monitors = new List<DesktopNativeMethods.RECT>();
        DesktopNativeMethods.EnumDisplayMonitors(
            0,
            0,
            (nint hMonitor, nint hdc, ref DesktopNativeMethods.RECT lprcMonitor, nint dwData) =>
            {
                var mi = new DesktopNativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<DesktopNativeMethods.MONITORINFOEX>() };
                if (DesktopNativeMethods.GetMonitorInfo(hMonitor, ref mi))
                {
                    monitors.Add(mi.rcMonitor);
                }
                else
                {
                    monitors.Add(lprcMonitor);
                }
                return true;
            },
            0
        );

        if (monitors.Count == 0)
        {
            return new CoverageEvaluation(CoverageState.Unknown, false, 0, 0);
        }

        var opaqueRects = new List<DesktopNativeMethods.RECT>();
        var candidateLogs = new List<string>();
        bool anyUncertain = false;

        DesktopNativeMethods.EnumWindows(
            (nint hwnd, nint lParam) =>
            {
                if (opaqueRects.Count >= RectangleLimit)
                {
                    anyUncertain = true;
                    return false;
                }

                if (!DesktopNativeMethods.IsWindowVisible(hwnd) || DesktopNativeMethods.IsIconic(hwnd))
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

                if (pid == (uint)ownPid)
                {
                    candidateLogs.Add($"{procName}/{className}:ignored(ownPid)");
                    return true;
                }

                if (isExcludedWindow(hwnd))
                {
                    candidateLogs.Add($"{procName}/{className}:ignored(shell)");
                    return true;
                }

                // Skip cloaked UWP/virtual-desktop windows
                if (
                    DesktopNativeMethods.DwmGetWindowAttribute(hwnd, DesktopNativeMethods.DWMWA_CLOAKED, out uint cloaked, sizeof(uint))
                        == 0
                    && cloaked != 0
                )
                {
                    candidateLogs.Add($"{procName}/{className}:ignored(cloaked={cloaked})");
                    return true;
                }

                if ((exStyle & DesktopNativeMethods.WS_EX_TRANSPARENT) != 0)
                {
                    candidateLogs.Add($"{procName}/{className}:ignored(transparent)");
                    return true;
                }

                // For layered windows, skip only if genuinely translucent (alpha < 255) or colorkeyed;
                // opaque layered windows (alpha == 255 or DWM-backed Edge/WinUI windows) cover the desktop.
                if (
                    (exStyle & DesktopNativeMethods.WS_EX_LAYERED) != 0
                    && DesktopNativeMethods.GetLayeredWindowAttributes(hwnd, out _, out var alpha, out var lwaFlags)
                    && (
                        ((lwaFlags & DesktopNativeMethods.LWA_ALPHA) != 0 && alpha < 255)
                        || (lwaFlags & DesktopNativeMethods.LWA_COLORKEY) != 0
                    )
                )
                {
                    candidateLogs.Add($"{procName}/{className}:ignored(alpha={alpha},flags=0x{lwaFlags:X})");
                    return true;
                }

                // Skip tiny/tool windows that don't represent real opaque desktop coverage
                if ((exStyle & DesktopNativeMethods.WS_EX_TOOLWINDOW) != 0)
                {
                    candidateLogs.Add($"{procName}/{className}:ignored(toolWindow)");
                    return true;
                }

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

                if (Area(frame) == 0)
                {
                    return true;
                }

                candidateLogs.Add(
                    $"{procName}/{className}[{frame.Left},{frame.Top},{frame.Right},{frame.Bottom} ex=0x{exStyle:X}]:counted"
                );
                opaqueRects.Add(frame);
                return true;
            },
            0
        );

        bool allCovered = true;
        bool anyPartial = false;
        bool anyUnknown = false;
        var monitorSummaries = new List<string>(monitors.Count);

        for (int i = 0; i < monitors.Count; i++)
        {
            var state = Classify(opaqueRects, monitors[i], anyUncertain);
            var frac = ComputeCoveredFraction(opaqueRects, monitors[i]);
            monitorSummaries.Add($"mon{i}:covered={(state == CoverageState.Covered)},frac={frac:P1}");
            if (state != CoverageState.Covered)
            {
                allCovered = false;
            }
            if (state == CoverageState.Partial)
            {
                anyPartial = true;
            }
            else if (state == CoverageState.Unknown)
            {
                anyUnknown = true;
            }
        }

        var overall = allCovered
            ? CoverageState.Covered
            : (anyPartial ? CoverageState.Partial : (anyUnknown ? CoverageState.Unknown : CoverageState.Visible));

        var summary = $"monitors=[{string.Join("; ", monitorSummaries)}] windows=[{string.Join("; ", candidateLogs)}]";
        return new CoverageEvaluation(overall, allCovered, monitors.Count, opaqueRects.Count, summary);
    }

    private static double ComputeCoveredFraction(IReadOnlyList<DesktopNativeMethods.RECT> input, DesktopNativeMethods.RECT target)
    {
        var targetArea = Area(target);
        if (targetArea == 0)
        {
            return 0;
        }

        var rects = new List<DesktopNativeMethods.RECT>(input.Count);
        var edges = new List<int>(input.Count * 2);
        for (int i = 0; i < input.Count; i++)
        {
            var clipped = Clip(input[i], target);
            if (Area(clipped) == 0)
            {
                continue;
            }
            rects.Add(clipped);
            edges.Add(clipped.Left);
            edges.Add(clipped.Right);
        }

        if (rects.Count == 0)
        {
            return 0;
        }

        edges.Sort();
        var uniqueEdges = new List<int>(edges.Count);
        for (int i = 0; i < edges.Count; i++)
        {
            if (i == 0 || edges[i] != edges[i - 1])
            {
                uniqueEdges.Add(edges[i]);
            }
        }

        ulong coveredArea = 0;
        var intervals = new List<(int Top, int Bottom)>();
        for (int i = 1; i < uniqueEdges.Count; i++)
        {
            var left = uniqueEdges[i - 1];
            var right = uniqueEdges[i];
            intervals.Clear();
            for (int r = 0; r < rects.Count; r++)
            {
                if (rects[r].Left <= left && rects[r].Right >= right)
                {
                    intervals.Add((rects[r].Top, rects[r].Bottom));
                }
            }
            intervals.Sort((a, b) => a.Top != b.Top ? a.Top.CompareTo(b.Top) : a.Bottom.CompareTo(b.Bottom));
            ulong height = 0;
            int end = target.Top;
            for (int j = 0; j < intervals.Count; j++)
            {
                var top = Math.Max(intervals[j].Top, end);
                if (intervals[j].Bottom > top)
                {
                    height += (ulong)(long)(intervals[j].Bottom - top);
                }
                end = Math.Max(end, intervals[j].Bottom);
            }
            coveredArea += height * (ulong)(long)(right - left);
        }

        return (double)coveredArea / targetArea;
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
