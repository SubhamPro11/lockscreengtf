using System;
using System.Diagnostics;
using System.Text.Json;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Platform.Linux.Abstractions;

namespace LockscreenGif.Platform.Linux.Services;

/// <summary>
/// Evaluates whether the active window is fullscreen or covering the desktop on X11, Hyprland, or Sway.
/// Reports IsSupported = false on compositors without a reliable window-state query (GNOME, KDE, niri).
/// </summary>
public sealed class LinuxCoverageDetector : ICoverageDetector
{
    private readonly IEnvironment _env;
    private readonly LinuxDesktopEnvironmentDetector _detector;

    public LinuxCoverageDetector(IEnvironment env, LinuxDesktopEnvironmentDetector? detector = null)
    {
        _env = env;
        _detector = detector ?? new LinuxDesktopEnvironmentDetector(env);
    }

    public bool IsSupported
    {
        get
        {
            var detail = _detector.DetectDetailed();
            if (detail.Backend == LinuxBackendKind.X11Xwinwrap)
            {
                return _env.FindExecutableOnPath("xprop") != null;
            }

            if (detail.Backend == LinuxBackendKind.WlrootsMpvpaper)
            {
                var desktop = detail.Info.DesktopName.ToUpperInvariant();
                if (desktop.Contains("HYPRLAND", StringComparison.Ordinal))
                {
                    return _env.FindExecutableOnPath("hyprctl") != null;
                }
                if (desktop.Contains("SWAY", StringComparison.Ordinal))
                {
                    return _env.FindExecutableOnPath("swaymsg") != null;
                }
            }

            return false;
        }
    }

    public string StatusDescription =>
        IsSupported
            ? "Supported (active window occlusion check enabled)"
            : "Off (compositor does not expose reliable window coverage queries)";

    public CoverageSnapshot EvaluateCoverage()
    {
        if (!OperatingSystem.IsLinux())
        {
            return new CoverageSnapshot(false, false);
        }

        var detail = _detector.DetectDetailed();
        if (detail.Backend == LinuxBackendKind.X11Xwinwrap && _env.FindExecutableOnPath("xprop") != null)
        {
            return EvaluateX11();
        }

        if (detail.Backend == LinuxBackendKind.WlrootsMpvpaper)
        {
            var desktop = detail.Info.DesktopName.ToUpperInvariant();
            if (desktop.Contains("HYPRLAND", StringComparison.Ordinal) && _env.FindExecutableOnPath("hyprctl") != null)
            {
                return EvaluateHyprland();
            }
            if (desktop.Contains("SWAY", StringComparison.Ordinal) && _env.FindExecutableOnPath("swaymsg") != null)
            {
                return EvaluateSway();
            }
        }

        return new CoverageSnapshot(false, false);
    }

    private static CoverageSnapshot EvaluateX11()
    {
        var active = RunTool("xprop", "-root _NET_ACTIVE_WINDOW");
        if (string.IsNullOrEmpty(active))
        {
            return new CoverageSnapshot(false, false);
        }

        var idx = active.LastIndexOf("0x", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return new CoverageSnapshot(false, false);
        }

        var winId = active[idx..].Trim();
        if (winId == "0x0")
        {
            return new CoverageSnapshot(false, false);
        }

        var state = RunTool("xprop", $"-id {winId} _NET_WM_STATE");
        if (string.IsNullOrEmpty(state))
        {
            return new CoverageSnapshot(false, false);
        }

        var isFullscreen = state.Contains("_NET_WM_STATE_FULLSCREEN", StringComparison.Ordinal);
        var isMaximized =
            state.Contains("_NET_WM_STATE_MAXIMIZED_VERT", StringComparison.Ordinal)
            && state.Contains("_NET_WM_STATE_MAXIMIZED_HORZ", StringComparison.Ordinal);

        return new CoverageSnapshot(isFullscreen, isFullscreen || isMaximized);
    }

    private static CoverageSnapshot EvaluateHyprland()
    {
        var json = RunTool("hyprctl", "-j activewindow");
        if (string.IsNullOrWhiteSpace(json))
        {
            return new CoverageSnapshot(false, false);
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("fullscreen", out var fs) && fs.ValueKind == JsonValueKind.Number)
            {
                var mode = fs.GetInt32();
                return new CoverageSnapshot(mode > 0, mode > 0);
            }
        }
        catch { }

        return new CoverageSnapshot(false, false);
    }

    private static CoverageSnapshot EvaluateSway()
    {
        var json = RunTool("swaymsg", "-t get_tree");
        if (string.IsNullOrWhiteSpace(json))
        {
            return new CoverageSnapshot(false, false);
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (FindFocusedFullscreen(doc.RootElement))
            {
                return new CoverageSnapshot(true, true);
            }
        }
        catch { }

        return new CoverageSnapshot(false, false);
    }

    private static bool FindFocusedFullscreen(JsonElement node)
    {
        if (
            node.TryGetProperty("focused", out var focused)
            && focused.ValueKind == JsonValueKind.True
            && node.TryGetProperty("fullscreen_mode", out var fs)
            && fs.ValueKind == JsonValueKind.Number
            && fs.GetInt32() > 0
        )
        {
            return true;
        }

        foreach (var propName in new[] { "nodes", "floating_nodes" })
        {
            if (node.TryGetProperty(propName, out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in arr.EnumerateArray())
                {
                    if (FindFocusedFullscreen(child))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static string? RunTool(string fileName, string arguments)
    {
        try
        {
            using var proc = Process.Start(
                new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                }
            );
            if (proc == null)
            {
                return null;
            }
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(500);
            return output;
        }
        catch
        {
            return null;
        }
    }
}
