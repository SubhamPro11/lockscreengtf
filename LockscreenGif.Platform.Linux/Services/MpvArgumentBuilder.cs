using System;
using System.Collections.Generic;
using System.IO;
using LockscreenGif.Features.DesktopWallpaper.Models;

namespace LockscreenGif.Platform.Linux.Services;

public static class MpvArgumentBuilder
{
    public static string BuildIpcSocketPath(string? xdgRuntimeDir, string instanceId)
    {
        var runtimeDir = string.IsNullOrWhiteSpace(xdgRuntimeDir) ? "/tmp" : xdgRuntimeDir.TrimEnd('/');
        return Path.Combine(runtimeDir, $"lockscreengif-{instanceId}.sock").Replace('\\', '/');
    }

    public static IReadOnlyList<string> BuildOptions(
        bool loop,
        bool isMuted,
        int volume,
        WallpaperFitMode fitMode,
        string socketPath,
        string? wid = null
    )
    {
        var args = new List<string>(28) { "--no-config" };

        if (!string.IsNullOrWhiteSpace(wid))
        {
            args.Add($"--wid={wid}");
        }

        args.Add($"--input-ipc-server={socketPath}");
        args.Add(loop ? "--loop-file=inf" : "--loop-file=no");
        args.Add("--keep-open=yes");
        args.Add("--hwdec=auto-safe");
        args.Add("--profile=fast");
        args.Add("--media-controls=no");
        args.Add("--load-scripts=no");
        args.Add("--ytdl=no");
        args.Add("--sid=no");
        args.Add("--demuxer-max-bytes=64MiB");
        args.Add("--demuxer-max-back-bytes=16MiB");
        args.Add("--no-terminal");
        args.Add("--really-quiet");
        args.Add("--no-osc");
        args.Add("--no-osd-bar");
        args.Add("--osd-level=0");
        args.Add("--no-input-default-bindings");
        args.Add("--input-vo-keyboard=no");
        args.Add("--input-cursor=no");
        args.Add("--cursor-autohide=no");
        args.Add(fitMode == WallpaperFitMode.Fill ? "--panscan=1.0" : "--panscan=0.0");

        if (isMuted)
        {
            args.Add("--no-audio");
            args.Add("--aid=no");
        }
        else
        {
            args.Add($"--volume={Math.Clamp(volume, 0, 100)}");
        }

        return args;
    }

    public static IReadOnlyList<string> BuildDirectMpvCommand(
        string sourcePathOrUrl,
        bool loop,
        bool isMuted,
        int volume,
        WallpaperFitMode fitMode,
        string socketPath,
        string? wid = null
    )
    {
        var args = new List<string>(BuildOptions(loop, isMuted, volume, fitMode, socketPath, wid));
        args.Add("--");
        args.Add(sourcePathOrUrl);
        return args;
    }
}
