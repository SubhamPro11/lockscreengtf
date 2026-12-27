using System;
using System.Collections.Generic;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Performance;

public enum CoverageSensitivity
{
    Early = 0, // 90%
    Balanced = 1, // 95%
    Strict = 2, // 98%
}

public readonly record struct CoverageRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right > Left ? Right - Left : 0;
    public int Height => Bottom > Top ? Bottom - Top : 0;
    public long Area => (long)Width * Height;
    public bool IsValid => Width > 0 && Height > 0;

    public CoverageRect Intersect(CoverageRect other)
    {
        var l = Math.Max(Left, other.Left);
        var t = Math.Max(Top, other.Top);
        var r = Math.Min(Right, other.Right);
        var b = Math.Min(Bottom, other.Bottom);
        return r > l && b > t ? new CoverageRect(l, t, r, b) : default;
    }
}

public sealed record CoverageWindowInfo(
    long HandleId,
    string ProcessName,
    string ClassName,
    CoverageRect Bounds,
    int ZOrderIndex,
    bool IsVisible,
    bool IsMinimized,
    bool IsCloaked,
    bool IsOnCurrentVirtualDesktop,
    long ExStyle,
    int LayeredAlpha,
    bool HasColorKey,
    bool IsOurMainWindow,
    bool IsOurWallpaperWindow,
    bool IsDesktopOrShell
);

public sealed record CoverageMonitorInfo(string Id, CoverageRect Bounds, CoverageRect WorkArea);

public sealed record CoverageSettings(
    CoverageSensitivity Sensitivity = CoverageSensitivity.Balanced,
    IReadOnlyCollection<string>? IgnoreProcessNames = null,
    bool SpanAllMonitors = true
)
{
    public double Threshold =>
        Sensitivity switch
        {
            CoverageSensitivity.Early => 0.90,
            CoverageSensitivity.Strict => 0.98,
            _ => 0.95,
        };
}

public sealed record MonitorCoverageResult(
    string MonitorId,
    bool Covered,
    double CoveredFraction,
    IReadOnlyList<CoverageWindowInfo> TopCoveringWindows,
    string Reason
);

public sealed record PureCoverageEvaluation(IReadOnlyList<MonitorCoverageResult> Monitors, bool AllMonitorsCovered, bool AnyMonitorCovered);

/// <summary>
/// Pure, Win32-free desktop coverage evaluator using exact rectangle-union sweep line.
/// </summary>
public static class PureDesktopCoverageEvaluator
{
    public const long WsExTransparent = 0x00000020L;
    public const long WsExToolWindow = 0x00000080L;
    public const long WsExNoActivate = 0x08000000L;
    public const long WsExLayered = 0x00080000L;

    public static PureCoverageEvaluation Evaluate(
        IReadOnlyList<CoverageWindowInfo> windows,
        IReadOnlyList<CoverageMonitorInfo> monitors,
        CoverageSettings? settings = null
    )
    {
        settings ??= new CoverageSettings();
        var threshold = settings.Threshold;
        var ignored = BuildIgnoreSet(settings.IgnoreProcessNames);

        // Pre-filter windows once across all monitors, preserving top-down Z-order.
        var eligible = new List<CoverageWindowInfo>(windows.Count);
        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (ShouldCountWindow(w, ignored, out _))
            {
                eligible.Add(w);
            }
        }
        if (eligible.Count > 1)
        {
            eligible.Sort((a, b) => a.ZOrderIndex.CompareTo(b.ZOrderIndex));
        }

        var results = new List<MonitorCoverageResult>(monitors.Count);
        bool allCovered = monitors.Count > 0;
        bool anyCovered = false;

        for (int m = 0; m < monitors.Count; m++)
        {
            var mon = monitors[m];
            var target = ResolveTargetRect(mon);
            if (!target.IsValid)
            {
                allCovered = false;
                results.Add(new MonitorCoverageResult(mon.Id, false, 0.0, [], "invalid-monitor-rect"));
                continue;
            }

            var targetArea = (double)target.Area;
            var clippedRects = new List<CoverageRect>();
            var covering = new List<CoverageWindowInfo>();
            bool singleWindowCovered = false;

            for (int i = 0; i < eligible.Count; i++)
            {
                var w = eligible[i];
                var clipped = w.Bounds.Intersect(target);
                if (!clipped.IsValid)
                {
                    continue;
                }

                clippedRects.Add(clipped);
                covering.Add(w);

                // Early exit when a single window already meets threshold
                var singleFrac = clipped.Area / targetArea;
                if (singleFrac >= threshold)
                {
                    singleWindowCovered = true;
                    allCovered &= true;
                    anyCovered = true;
                    results.Add(new MonitorCoverageResult(mon.Id, true, singleFrac, covering, "single-window"));
                    break;
                }
            }

            if (singleWindowCovered)
            {
                continue;
            }

            if (clippedRects.Count == 0)
            {
                allCovered = false;
                results.Add(new MonitorCoverageResult(mon.Id, false, 0.0, [], "visible"));
                continue;
            }

            var unionArea = ComputeUnionArea(clippedRects, target.Top);
            var fraction = unionArea / targetArea;
            var covered = fraction >= threshold;
            if (!covered)
            {
                allCovered = false;
            }
            else
            {
                anyCovered = true;
            }

            var reason = covered ? "union-covered" : "partial";
            results.Add(new MonitorCoverageResult(mon.Id, covered, fraction, covering, reason));
        }

        return new PureCoverageEvaluation(results, allCovered, anyCovered);
    }

    public static string FormatCoveragePauseReason(PureCoverageEvaluation eval)
    {
        for (int i = 0; i < eval.Monitors.Count; i++)
        {
            var m = eval.Monitors[i];
            if (!m.Covered || m.TopCoveringWindows.Count == 0)
            {
                continue;
            }

            if (m.TopCoveringWindows.Count == 1)
            {
                return $"Paused: covered by {FormatFriendlyAppName(m.TopCoveringWindows[0].ProcessName)}";
            }

            var top = m.TopCoveringWindows[0];
            if (m.CoveredFraction > 0 && top.Bounds.Area >= (long)(m.CoveredFraction * 0.5 * top.Bounds.Area))
            {
                // Check if top window alone is >= 50% of total covering windows area
                long totalArea = 0;
                for (int j = 0; j < m.TopCoveringWindows.Count; j++)
                {
                    totalArea += m.TopCoveringWindows[j].Bounds.Area;
                }
                if (totalArea > 0 && top.Bounds.Area * 2 >= totalArea)
                {
                    return $"Paused: covered by {FormatFriendlyAppName(top.ProcessName)}";
                }
            }

            return "Paused: covered by windows";
        }

        return "Paused: covered by windows";
    }

    public static string FormatCoverageDetails(PureCoverageEvaluation eval)
    {
        var lines = new List<string>();
        for (int i = 0; i < eval.Monitors.Count; i++)
        {
            var m = eval.Monitors[i];
            lines.Add($"Monitor {i + 1}: {(m.Covered ? "Covered" : "Visible")} ({m.CoveredFraction:P0})");
            for (int j = 0; j < m.TopCoveringWindows.Count && j < 5; j++)
            {
                var w = m.TopCoveringWindows[j];
                lines.Add($"  • {FormatFriendlyAppName(w.ProcessName)} ({w.Bounds.Width}×{w.Bounds.Height})");
            }
        }
        return lines.Count > 0 ? string.Join(Environment.NewLine, lines) : "No covering windows detected.";
    }

    private static string FormatFriendlyAppName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return "window";
        }

        var clean = NormalizeProcessName(processName);
        if (clean.Length == 0)
        {
            return "window";
        }

        return char.ToUpperInvariant(clean[0]) + clean[1..];
    }

    public static bool ShouldCountWindow(CoverageWindowInfo w, ISet<string>? ignoreSet, out string ignoreReason)
    {
        if (!w.IsVisible)
        {
            ignoreReason = "not-visible";
            return false;
        }
        if (w.IsMinimized)
        {
            ignoreReason = "minimized";
            return false;
        }
        if (w.IsCloaked)
        {
            ignoreReason = "cloaked";
            return false;
        }
        if (!w.IsOnCurrentVirtualDesktop)
        {
            ignoreReason = "other-virtual-desktop";
            return false;
        }
        if (w.IsDesktopOrShell)
        {
            ignoreReason = "shell-or-desktop";
            return false;
        }
        if (w.IsOurWallpaperWindow)
        {
            ignoreReason = "our-wallpaper-window";
            return false;
        }
        if ((w.ExStyle & WsExTransparent) != 0)
        {
            ignoreReason = "ws-ex-transparent";
            return false;
        }
        if ((w.ExStyle & WsExToolWindow) != 0)
        {
            ignoreReason = "ws-ex-toolwindow";
            return false;
        }
        if ((w.ExStyle & WsExLayered) != 0 && (w.LayeredAlpha < 255 || w.HasColorKey))
        {
            ignoreReason = "translucent-or-colorkey";
            return false;
        }
        if (!w.Bounds.IsValid)
        {
            ignoreReason = "empty-or-inverted-bounds";
            return false;
        }
        if (ignoreSet != null && ignoreSet.Count > 0 && !w.IsOurMainWindow)
        {
            var normalized = NormalizeProcessName(w.ProcessName);
            if (ignoreSet.Contains(normalized))
            {
                ignoreReason = "ignored-process";
                return false;
            }
        }

        ignoreReason = string.Empty;
        return true;
    }

    private static CoverageRect ResolveTargetRect(CoverageMonitorInfo mon)
    {
        if (mon.WorkArea.IsValid)
        {
            // WorkArea must be plausible (>= 25% of monitor bounds if bounds are valid)
            if (!mon.Bounds.IsValid || mon.WorkArea.Area * 4 >= mon.Bounds.Area)
            {
                return mon.WorkArea;
            }
        }
        return mon.Bounds;
    }

    private static HashSet<string>? BuildIgnoreSet(IReadOnlyCollection<string>? names)
    {
        if (names == null || names.Count == 0)
        {
            return null;
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in names)
        {
            var norm = NormalizeProcessName(n);
            if (!string.IsNullOrEmpty(norm))
            {
                set.Add(norm);
            }
        }
        return set;
    }

    private static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }
        var trimmed = name.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
    }

    private static ulong ComputeUnionArea(List<CoverageRect> rects, int minTop)
    {
        var xs = new List<int>(rects.Count * 2);
        for (int i = 0; i < rects.Count; i++)
        {
            xs.Add(rects[i].Left);
            xs.Add(rects[i].Right);
        }
        xs.Sort();

        var uniqueXs = new List<int>(xs.Count);
        for (int i = 0; i < xs.Count; i++)
        {
            if (i == 0 || xs[i] != xs[i - 1])
            {
                uniqueXs.Add(xs[i]);
            }
        }

        ulong area = 0;
        var yIntervals = new List<(int Top, int Bottom)>(rects.Count);

        for (int i = 1; i < uniqueXs.Count; i++)
        {
            var left = uniqueXs[i - 1];
            var right = uniqueXs[i];
            if (right <= left)
            {
                continue;
            }

            yIntervals.Clear();
            for (int r = 0; r < rects.Count; r++)
            {
                if (rects[r].Left <= left && rects[r].Right >= right)
                {
                    yIntervals.Add((rects[r].Top, rects[r].Bottom));
                }
            }

            if (yIntervals.Count == 0)
            {
                continue;
            }

            yIntervals.Sort((a, b) => a.Top != b.Top ? a.Top.CompareTo(b.Top) : a.Bottom.CompareTo(b.Bottom));

            ulong height = 0;
            int cursor = minTop;
            for (int j = 0; j < yIntervals.Count; j++)
            {
                var top = Math.Max(yIntervals[j].Top, cursor);
                if (yIntervals[j].Bottom > top)
                {
                    height += (ulong)(long)(yIntervals[j].Bottom - top);
                    cursor = yIntervals[j].Bottom;
                }
            }

            area += height * (ulong)(long)(right - left);
        }

        return area;
    }
}
