using System;
using System.Collections.Generic;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Platform.Linux.Abstractions;

namespace LockscreenGif.Platform.Linux.Services;

public enum LinuxBackendKind
{
    Unsupported,
    WlrootsMpvpaper,
    X11Xwinwrap,
    GnomeWaylandUnsupported,
}

public sealed record LinuxToolAvailability(bool HasMpv, bool HasMpvpaper, bool HasXwinwrap, bool HasFfmpeg)
{
    public IReadOnlyList<string> MissingForWayland => BuildMissing(HasMpv, HasMpvpaper, "mpvpaper");
    public IReadOnlyList<string> MissingForX11 => BuildMissing(HasMpv, HasXwinwrap, "xwinwrap");

    private static IReadOnlyList<string> BuildMissing(bool hasMpv, bool hasHostTool, string hostToolName)
    {
        var list = new List<string>(2);
        if (!hasMpv)
        {
            list.Add("mpv");
        }
        if (!hasHostTool)
        {
            list.Add(hostToolName);
        }
        return list;
    }
}

public sealed record LinuxBackendSupportReport(string BackendName, DesktopSupportLevel SupportLevel, string Reason);

public sealed record LinuxEnvironmentDetectionResult(DesktopEnvironmentInfo Info, LinuxBackendKind Backend, LinuxToolAvailability Tools);

public sealed class LinuxDesktopEnvironmentDetector : IDesktopEnvironmentDetector
{
    private readonly IEnvironment _env;

    public LinuxDesktopEnvironmentDetector(IEnvironment env)
    {
        _env = env;
    }

    public DesktopEnvironmentInfo Detect() => DetectDetailed().Info;

    public LinuxEnvironmentDetectionResult DetectDetailed()
    {
        var sessionRaw = _env.GetEnvironmentVariable("XDG_SESSION_TYPE")?.Trim() ?? string.Empty;
        var desktopRaw = _env.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")?.Trim() ?? string.Empty;
        var waylandDisplay = _env.GetEnvironmentVariable("WAYLAND_DISPLAY");
        var hyprSig = _env.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE");
        var swaySock = _env.GetEnvironmentVariable("SWAYSOCK");

        var tools = new LinuxToolAvailability(
            HasMpv: _env.FindExecutableOnPath("mpv") != null,
            HasMpvpaper: _env.FindExecutableOnPath("mpvpaper") != null,
            HasXwinwrap: _env.FindExecutableOnPath("xwinwrap") != null,
            HasFfmpeg: _env.FindExecutableOnPath("ffmpeg") != null
        );

        // XDG_SESSION_TYPE decides. DISPLAY alone (including XWayland) must never select X11.
        var isWayland =
            string.Equals(sessionRaw, "wayland", StringComparison.OrdinalIgnoreCase)
            || (
                string.IsNullOrEmpty(sessionRaw)
                && (!string.IsNullOrEmpty(waylandDisplay) || !string.IsNullOrEmpty(hyprSig) || !string.IsNullOrEmpty(swaySock))
            );

        var isX11 = string.Equals(sessionRaw, "x11", StringComparison.OrdinalIgnoreCase);

        var desktopName = string.IsNullOrWhiteSpace(desktopRaw)
            ? (!string.IsNullOrEmpty(hyprSig) ? "Hyprland" : (!string.IsNullOrEmpty(swaySock) ? "sway" : "Unknown"))
            : desktopRaw;

        if (isWayland)
        {
            var upperDesktop = desktopName.ToUpperInvariant();

            if (upperDesktop.Contains("GNOME", StringComparison.Ordinal))
            {
                return new LinuxEnvironmentDetectionResult(
                    new DesktopEnvironmentInfo(
                        "Linux",
                        "wayland",
                        desktopName,
                        DesktopSupportLevel.Unsupported,
                        "GNOME Wayland does not support wlr-layer-shell. Install Hidamari or Hanabi, or switch to an X11/wlroots session."
                    ),
                    LinuxBackendKind.GnomeWaylandUnsupported,
                    tools
                );
            }

            if (upperDesktop.Contains("HYPRLAND", StringComparison.Ordinal) || !string.IsNullOrEmpty(hyprSig))
            {
                return EvaluateWlroots("wayland", desktopName, DesktopSupportLevel.Supported, null, tools);
            }

            if (upperDesktop.Contains("SWAY", StringComparison.Ordinal) || !string.IsNullOrEmpty(swaySock))
            {
                return EvaluateWlroots("wayland", desktopName, DesktopSupportLevel.Supported, null, tools);
            }

            if (upperDesktop.Contains("NIRI", StringComparison.Ordinal))
            {
                return EvaluateWlroots("wayland", desktopName, DesktopSupportLevel.Supported, null, tools);
            }

            if (upperDesktop.Contains("KDE", StringComparison.Ordinal) || upperDesktop.Contains("PLASMA", StringComparison.Ordinal))
            {
                return EvaluateWlroots(
                    "wayland",
                    desktopName,
                    DesktopSupportLevel.Experimental,
                    "KDE Plasma Wayland support via mpvpaper is experimental.",
                    tools
                );
            }

            return new LinuxEnvironmentDetectionResult(
                new DesktopEnvironmentInfo(
                    "Linux",
                    "wayland",
                    desktopName,
                    DesktopSupportLevel.Unsupported,
                    $"Wayland compositor '{desktopName}' does not expose wlr-layer-shell support."
                ),
                LinuxBackendKind.Unsupported,
                tools
            );
        }

        if (isX11)
        {
            if (tools.MissingForX11.Count > 0)
            {
                var missing = string.Join(", ", tools.MissingForX11);
                return new LinuxEnvironmentDetectionResult(
                    new DesktopEnvironmentInfo(
                        "Linux",
                        "x11",
                        desktopName,
                        DesktopSupportLevel.Unsupported,
                        $"Missing required tool(s) for X11 backend: {missing}. Install via your package manager (e.g. sudo apt install {missing})."
                    ),
                    LinuxBackendKind.X11Xwinwrap,
                    tools
                );
            }

            return new LinuxEnvironmentDetectionResult(
                new DesktopEnvironmentInfo("Linux", "x11", desktopName, DesktopSupportLevel.Supported, "Supported via xwinwrap + mpv."),
                LinuxBackendKind.X11Xwinwrap,
                tools
            );
        }

        return new LinuxEnvironmentDetectionResult(
            new DesktopEnvironmentInfo(
                "Linux",
                string.IsNullOrWhiteSpace(sessionRaw) ? "unknown" : sessionRaw,
                desktopName,
                DesktopSupportLevel.Unsupported,
                "XDG_SESSION_TYPE is not set to 'wayland' or 'x11'. DISPLAY alone is not sufficient."
            ),
            LinuxBackendKind.Unsupported,
            tools
        );
    }

    public IReadOnlyList<LinuxBackendSupportReport> DetectAllBackends()
    {
        var detail = DetectDetailed();
        var isWayland = string.Equals(detail.Info.SessionType, "wayland", StringComparison.OrdinalIgnoreCase);
        var isX11 = string.Equals(detail.Info.SessionType, "x11", StringComparison.OrdinalIgnoreCase);

        var wlrootsReport =
            detail.Backend == LinuxBackendKind.WlrootsMpvpaper
                ? new LinuxBackendSupportReport("mpvpaper (wlroots Wayland)", detail.Info.SupportLevel, detail.Info.Reason ?? string.Empty)
                : new LinuxBackendSupportReport(
                    "mpvpaper (wlroots Wayland)",
                    DesktopSupportLevel.Unsupported,
                    isWayland ? (detail.Info.Reason ?? "Unsupported Wayland compositor.") : "Requires a wlroots/KDE Wayland session."
                );

        var x11Report = isX11
            ? new LinuxBackendSupportReport("xwinwrap (X11)", detail.Info.SupportLevel, detail.Info.Reason ?? string.Empty)
            : new LinuxBackendSupportReport("xwinwrap (X11)", DesktopSupportLevel.Unsupported, "Requires XDG_SESSION_TYPE=x11.");

        var gnomeReport = new LinuxBackendSupportReport(
            "GNOME Wayland",
            DesktopSupportLevel.Unsupported,
            "No wlr-layer-shell; use Hidamari/Hanabi or switch to GNOME on Xorg."
        );

        return [wlrootsReport, x11Report, gnomeReport];
    }

    private static LinuxEnvironmentDetectionResult EvaluateWlroots(
        string sessionType,
        string desktopName,
        DesktopSupportLevel baseLevel,
        string? baseReason,
        LinuxToolAvailability tools
    )
    {
        if (tools.MissingForWayland.Count > 0)
        {
            var missing = string.Join(", ", tools.MissingForWayland);
            return new LinuxEnvironmentDetectionResult(
                new DesktopEnvironmentInfo(
                    "Linux",
                    sessionType,
                    desktopName,
                    DesktopSupportLevel.Unsupported,
                    $"Missing required tool(s) for Wayland backend: {missing}. Install via your distro package manager."
                ),
                LinuxBackendKind.WlrootsMpvpaper,
                tools
            );
        }

        return new LinuxEnvironmentDetectionResult(
            new DesktopEnvironmentInfo(
                "Linux",
                sessionType,
                desktopName,
                baseLevel,
                baseReason ?? $"Supported via mpvpaper on {desktopName}."
            ),
            LinuxBackendKind.WlrootsMpvpaper,
            tools
        );
    }
}
