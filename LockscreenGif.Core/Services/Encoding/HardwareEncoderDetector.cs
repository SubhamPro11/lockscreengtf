using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Core.Services.ImportDoctor;

namespace LockscreenGif.Core.Services.Encoding;

public sealed record EncoderProbeRecord(string AppVersion, string FfmpegVersion, string SelectedEncoder, DateTimeOffset ProbedAtUtc);

/// <summary>
/// Detects a working H.264 hardware encoder (NVENC, QSV, AMF) via a short test encode,
/// caches the result once per app version, and falls back to libx264 on any failure.
/// </summary>
public sealed class HardwareEncoderDetector
{
    public const string SoftwareEncoder = "libx264";
    public static readonly string[] CandidateEncoders = ["h264_nvenc", "h264_qsv", "h264_amf"];

    private readonly string _ffmpegPath;
    private readonly string _appVersion;
    private readonly string _probeCachePath;
    private readonly IImportDoctorRunner _runner;
    private string? _cachedFfmpegVersion;

    public HardwareEncoderDetector(
        string ffmpegPath,
        string? appVersion = null,
        string? probeCachePath = null,
        IImportDoctorRunner? runner = null
    )
    {
        _ffmpegPath = ffmpegPath;
        _appVersion = appVersion ?? typeof(HardwareEncoderDetector).Assembly.GetName().Version?.ToString() ?? "1.0.0";
        _probeCachePath =
            probeCachePath
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LockscreenGif",
                "encoder-probe.json"
            );
        _runner = runner ?? new ProcessImportDoctorRunner();
    }

    public async Task<string> GetFfmpegVersionAsync(CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(_cachedFfmpegVersion))
        {
            return _cachedFfmpegVersion;
        }

        if (string.IsNullOrWhiteSpace(_ffmpegPath))
        {
            return "unknown";
        }

        try
        {
            var res = await _runner.RunAsync(_ffmpegPath, ["-version"], ct).ConfigureAwait(false);
            if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.StdOut))
            {
                var firstLine = res.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                _cachedFfmpegVersion = firstLine;
                return firstLine;
            }
        }
        catch { }

        return "unknown";
    }

    public async Task<string> DetectEncoderAsync(CancellationToken ct = default)
    {
        var ffVer = await GetFfmpegVersionAsync(ct).ConfigureAwait(false);
        var cached = TryLoadCachedProbe(_appVersion, ffVer);
        if (!string.IsNullOrWhiteSpace(cached))
        {
            return cached;
        }

        var selected = SoftwareEncoder;
        foreach (var candidate in CandidateEncoders)
        {
            ct.ThrowIfCancellationRequested();
            if (await TestEncodeAsync(candidate, ct).ConfigureAwait(false))
            {
                selected = candidate;
                break;
            }
        }

        SaveCachedProbe(new EncoderProbeRecord(_appVersion, ffVer, selected, DateTimeOffset.UtcNow));
        return selected;
    }

    public async Task<(bool Success, string UsedEncoder, string? FallbackReason)> EncodeWithFallbackAsync(
        Func<string, IReadOnlyList<string>> buildArgsForEncoder,
        Action<string>? log = null,
        CancellationToken ct = default
    )
    {
        var encoder = await DetectEncoderAsync(ct).ConfigureAwait(false);
        if (!string.Equals(encoder, SoftwareEncoder, StringComparison.OrdinalIgnoreCase))
        {
            var hwArgs = buildArgsForEncoder(encoder);
            try
            {
                var hwRes = await _runner.RunAsync(_ffmpegPath, hwArgs, ct).ConfigureAwait(false);
                if (hwRes.ExitCode == 0)
                {
                    return (true, encoder, null);
                }

                var reason = $"Hardware encoder '{encoder}' failed (exit {hwRes.ExitCode}); falling back to {SoftwareEncoder}.";
                log?.Invoke(reason);
                var swArgs = buildArgsForEncoder(SoftwareEncoder);
                var swRes = await _runner.RunAsync(_ffmpegPath, swArgs, ct).ConfigureAwait(false);
                return (swRes.ExitCode == 0, SoftwareEncoder, reason);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var reason = $"Hardware encoder '{encoder}' threw {ex.GetType().Name}; falling back to {SoftwareEncoder}.";
                log?.Invoke(reason);
                var swArgs = buildArgsForEncoder(SoftwareEncoder);
                var swRes = await _runner.RunAsync(_ffmpegPath, swArgs, ct).ConfigureAwait(false);
                return (swRes.ExitCode == 0, SoftwareEncoder, reason);
            }
        }

        var args = buildArgsForEncoder(SoftwareEncoder);
        var res = await _runner.RunAsync(_ffmpegPath, args, ct).ConfigureAwait(false);
        return (res.ExitCode == 0, SoftwareEncoder, null);
    }

    private async Task<bool> TestEncodeAsync(string encoder, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_ffmpegPath))
        {
            return false;
        }

        try
        {
            var args = new[]
            {
                "-y",
                "-hide_banner",
                "-loglevel",
                "error",
                "-f",
                "lavfi",
                "-i",
                "color=c=black:s=256x256:d=0.1",
                "-frames:v",
                "1",
                "-pix_fmt",
                "yuv420p",
                "-c:v",
                encoder,
                "-f",
                "null",
                "-",
            };
            var res = await _runner.RunAsync(_ffmpegPath, args, ct).ConfigureAwait(false);
            return res.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private string? TryLoadCachedProbe(string appVersion, string ffVer)
    {
        try
        {
            if (!File.Exists(_probeCachePath))
            {
                return null;
            }

            var json = File.ReadAllText(_probeCachePath);
            var rec = JsonSerializer.Deserialize<EncoderProbeRecord>(json);
            if (
                rec is not null
                && string.Equals(rec.AppVersion, appVersion, StringComparison.Ordinal)
                && string.Equals(rec.FfmpegVersion, ffVer, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(rec.SelectedEncoder)
            )
            {
                return rec.SelectedEncoder;
            }
        }
        catch { }

        return null;
    }

    private void SaveCachedProbe(EncoderProbeRecord record)
    {
        try
        {
            var dir = Path.GetDirectoryName(_probeCachePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var tmp = _probeCachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(record));
            File.Move(tmp, _probeCachePath, overwrite: true);
        }
        catch { }
    }
}
