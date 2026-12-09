using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using LockscreenGif.Features.DesktopWallpaper.Models;

namespace LockscreenGif.Platform.Linux.Services;

public static class MpvArgumentBuilder
{
    public const int MaxSocketPathBytes = 99;

    public static string BuildIpcMarker(string? xdgRuntimeDir, uint uid = 1000)
    {
        var baseDir = string.IsNullOrWhiteSpace(xdgRuntimeDir) ? $"/tmp/lockscreengif-{uid}" : xdgRuntimeDir.TrimEnd('/');
        return $"--input-ipc-server={baseDir}/lockscreengif-";
    }

    public static string BuildIpcSocketPath(string? xdgRuntimeDir, string instanceId, uint uid = 1000, bool createDirectory = false)
    {
        var baseDir = string.IsNullOrWhiteSpace(xdgRuntimeDir) ? $"/tmp/lockscreengif-{uid}" : xdgRuntimeDir.TrimEnd('/');
        var candidate = $"{baseDir}/lockscreengif-{instanceId}.sock".Replace('\\', '/');

        if (Encoding.UTF8.GetByteCount(candidate) > MaxSocketPathBytes)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(candidate)))[..12].ToLowerInvariant();
            var shortBase = Encoding.UTF8.GetByteCount(baseDir) <= 70 ? baseDir : $"/tmp/lg-{uid}";
            candidate = $"{shortBase}/lg-{hash}.sock".Replace('\\', '/');
        }

        if (createDirectory)
        {
            var dir = Path.GetDirectoryName(candidate)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(dir))
            {
                EnsurePrivateDirectory(dir);
            }
        }

        return candidate;
    }

    public static void EnsurePrivateDirectory(string directoryPath)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            if (!Directory.Exists(directoryPath))
            {
                Directory.CreateDirectory(directoryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            try
            {
                File.SetUnixFileMode(directoryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch { }
        }
        else
        {
            Directory.CreateDirectory(directoryPath);
        }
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
        var args = new List<string>(26) { "--no-config" };

        if (!string.IsNullOrWhiteSpace(wid))
        {
            args.Add($"--wid={wid}");
        }

        args.Add($"--input-ipc-server={socketPath}");
        args.Add(loop ? "--loop-file=inf" : "--loop-file=no");
        args.Add("--keep-open=yes");
        args.Add("--hwdec=auto-safe");
        args.Add("--profile=fast");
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
        var args = new List<string>(BuildOptions(loop, isMuted, volume, fitMode, socketPath, wid)) { "--", sourcePathOrUrl };
        return args;
    }
}
