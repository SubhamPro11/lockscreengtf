using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services.Media;
using LockscreenGif.Platform.Linux.Abstractions;

namespace LockscreenGif.Platform.Linux.Services;

public sealed class LinuxMediaOptimizerService : IMediaOptimizerService
{
    private readonly IEnvironment _env;
    private readonly IAppPathsAndSettingsStore _paths;

    public LinuxMediaOptimizerService(IEnvironment env, IAppPathsAndSettingsStore paths)
    {
        _env = env;
        _paths = paths;
    }

    public async Task<string> OptimizeAsync(
        string sourcePath,
        bool keepAudio,
        WallpaperFitMode fitMode,
        bool useMonitorAwareMath,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Source media file was not found.", sourcePath);
        }

        var ffmpegPath = _env.FindExecutableOnPath("ffmpeg") ?? throw new InvalidOperationException("ffmpeg was not found on PATH.");

        var info = new FileInfo(sourcePath);
        var keyBytes = Encoding.UTF8.GetBytes($"{sourcePath}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{keepAudio}|{fitMode}");
        var hash = Convert.ToHexString(SHA256.HashData(keyBytes))[..16].ToLowerInvariant();
        var cacheDir = _paths.WallpaperCacheDirectory;
        Directory.CreateDirectory(cacheDir);

        var cachedPath = Path.Combine(cacheDir, $"opt1080p30_{(keepAudio ? "av" : "na")}_{hash}.mp4");
        if (File.Exists(cachedPath) && new FileInfo(cachedPath).Length > 0)
        {
            return cachedPath;
        }

        var jobDir = Path.Combine(cacheDir, $"job-{Guid.NewGuid():N}");
        Directory.CreateDirectory(jobDir);
        var tempOut = Path.Combine(jobDir, Path.GetFileName(cachedPath));

        try
        {
            var vfArgs = "-vf \"scale='min(1920,iw)':-2,fps=30\"";
            var ffmpegArgs = VideoOptimizerCalculator.BuildFfmpegOptimizeArguments(sourcePath, tempOut, vfArgs, "-crf 23", keepAudio);
            var hasNice = _env.FindExecutableOnPath("nice") != null;

            var psi = new ProcessStartInfo
            {
                FileName = hasNice ? "nice" : ffmpegPath,
                Arguments = hasNice ? $"-n 10 \"{ffmpegPath}\" {ffmpegArgs}" : ffmpegArgs,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start ffmpeg.");
            using var reg = cancellationToken.Register(() =>
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                }
                catch { }
            });

            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (proc.ExitCode != 0 || !File.Exists(tempOut) || new FileInfo(tempOut).Length == 0)
            {
                var stderr = await proc.StandardError.ReadToEndAsync(CancellationToken.None).ConfigureAwait(false);
                throw new InvalidOperationException($"ffmpeg failed (exit {proc.ExitCode}): {stderr}");
            }

            File.Move(tempOut, cachedPath, overwrite: true);
            return cachedPath;
        }
        finally
        {
            try
            {
                if (Directory.Exists(jobDir))
                {
                    Directory.Delete(jobDir, recursive: true);
                }
            }
            catch { }
        }
    }
}
