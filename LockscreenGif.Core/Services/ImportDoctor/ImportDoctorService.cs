using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Core.Services.Encoding;

namespace LockscreenGif.Core.Services.ImportDoctor;

public sealed record ImportVideoIssues(
    bool IsHdr,
    int RotationDegrees,
    bool IsVariableFrameRate,
    double TargetCfrFps,
    string? ColorTransfer,
    string? ColorPrimaries,
    string? AvgFrameRate,
    string? RFrameRate
)
{
    public bool HasRotation => RotationDegrees != 0;
    public bool HasAnyIssue => IsHdr || HasRotation || IsVariableFrameRate;
}

public sealed record ImportDoctorResult(
    string OutputPath,
    bool WasModified,
    bool AppliedRotation,
    bool AppliedHdrToneMap,
    bool AppliedCfr,
    bool HdrToneMapUnavailable,
    string? UserNote
);

public interface IImportDoctorRunner
{
    Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken ct);
}

internal sealed class ProcessImportDoctorRunner : IImportDoctorRunner
{
    public async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken ct
    )
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start '{fileName}'.");
        using var reg = ct.Register(() =>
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

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return (proc.ExitCode, stdout, stderr);
    }
}

public static class ImportDoctorProbeParser
{
    public static ImportVideoIssues ParseFfprobeJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ImportVideoIssues(false, 0, false, 30.0, null, null, null, null);
        }

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array)
        {
            return new ImportVideoIssues(false, 0, false, 30.0, null, null, null, null);
        }

        JsonElement? videoStream = null;
        foreach (var stream in streams.EnumerateArray())
        {
            if (
                stream.TryGetProperty("codec_type", out var ct)
                && string.Equals(ct.GetString(), "video", StringComparison.OrdinalIgnoreCase)
            )
            {
                videoStream = stream;
                break;
            }
            videoStream ??= stream;
        }

        if (videoStream is null)
        {
            return new ImportVideoIssues(false, 0, false, 30.0, null, null, null, null);
        }

        var s = videoStream.Value;
        var colorTransfer = s.TryGetProperty("color_transfer", out var tr) ? tr.GetString() : null;
        var colorPrimaries = s.TryGetProperty("color_primaries", out var pr) ? pr.GetString() : null;
        var isHdr =
            string.Equals(colorTransfer, "smpte2084", StringComparison.OrdinalIgnoreCase)
            || string.Equals(colorTransfer, "arib-std-b67", StringComparison.OrdinalIgnoreCase)
            || string.Equals(colorPrimaries, "bt2020", StringComparison.OrdinalIgnoreCase);

        var rotation = ExtractRotation(s);

        var avgStr = s.TryGetProperty("avg_frame_rate", out var avgEl) ? avgEl.GetString() : null;
        var rStr = s.TryGetProperty("r_frame_rate", out var rEl) ? rEl.GetString() : null;
        var avgFps = ParseRate(avgStr);
        var rFps = ParseRate(rStr);
        var isVfr = avgFps > 0 && rFps > 0 && Math.Abs(avgFps - rFps) / Math.Max(avgFps, rFps) > 0.01;
        var targetCfr = rFps > 0 ? Math.Clamp(rFps, 15.0, 120.0) : (avgFps > 0 ? Math.Clamp(avgFps, 15.0, 120.0) : 30.0);

        return new ImportVideoIssues(isHdr, rotation, isVfr, targetCfr, colorTransfer, colorPrimaries, avgStr, rStr);
    }

    private static int ExtractRotation(JsonElement stream)
    {
        if (stream.TryGetProperty("side_data_list", out var sideData) && sideData.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in sideData.EnumerateArray())
            {
                if (item.TryGetProperty("rotation", out var rotEl))
                {
                    if (rotEl.ValueKind == JsonValueKind.Number && rotEl.TryGetDouble(out var d))
                    {
                        return NormalizeDegrees((int)Math.Round(d));
                    }
                    if (
                        rotEl.ValueKind == JsonValueKind.String
                        && double.TryParse(rotEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ds)
                    )
                    {
                        return NormalizeDegrees((int)Math.Round(ds));
                    }
                }
            }
        }

        if (stream.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in tags.EnumerateObject())
            {
                if (!string.Equals(prop.Name, "rotate", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var tagRot = prop.Value;
                if (
                    tagRot.ValueKind == JsonValueKind.String
                    && double.TryParse(tagRot.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ds)
                )
                {
                    return NormalizeDegrees((int)Math.Round(ds));
                }
                if (tagRot.ValueKind == JsonValueKind.Number && tagRot.TryGetDouble(out var d))
                {
                    return NormalizeDegrees((int)Math.Round(d));
                }
            }
        }

        return 0;
    }

    private static int NormalizeDegrees(int degrees)
    {
        var mod = ((degrees % 360) + 360) % 360;
        return mod;
    }

    private static double ParseRate(string? rate)
    {
        if (string.IsNullOrWhiteSpace(rate))
        {
            return 0;
        }

        var slash = rate.IndexOf('/');
        if (slash > 0)
        {
            if (
                double.TryParse(rate[..slash], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
                && double.TryParse(rate[(slash + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var den)
                && den > 0
            )
            {
                return num / den;
            }
            return 0;
        }

        return double.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) && val > 0 ? val : 0;
    }
}

public sealed class ImportDoctorService
{
    private readonly string _ffmpegPath;
    private readonly string? _ffprobePath;
    private readonly VideoResultCache _resultCache;
    private readonly HardwareEncoderDetector _encoderDetector;
    private readonly IImportDoctorRunner _runner;
    private readonly Action<string>? _log;
    private bool? _supportsHdrFilters;

    public ImportDoctorService(
        string ffmpegPath,
        string? ffprobePath = null,
        string? cacheDirectory = null,
        IImportDoctorRunner? runner = null,
        HardwareEncoderDetector? encoderDetector = null,
        VideoResultCache? resultCache = null,
        Action<string>? log = null
    )
    {
        _ffmpegPath = ffmpegPath;
        _ffprobePath = ffprobePath ?? ResolveFfprobePath(ffmpegPath);
        _runner = runner ?? new ProcessImportDoctorRunner();
        _log = log;
        _resultCache = resultCache ?? new VideoResultCache(cacheDirectory);
        _encoderDetector = encoderDetector ?? new HardwareEncoderDetector(ffmpegPath, runner: _runner);
    }

    public static string? ResolveFfprobePath(string ffmpegPath)
    {
        if (!string.IsNullOrWhiteSpace(ffmpegPath))
        {
            var dir = Path.GetDirectoryName(ffmpegPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var sibling = Path.Combine(dir, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
                if (File.Exists(sibling))
                {
                    return sibling;
                }
            }
        }

        var exeName = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim(), exeName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch { }
            }
        }

        return null;
    }

    public static bool SupportsZscaleAndTonemap(string ffmpegFiltersOutput)
    {
        if (string.IsNullOrWhiteSpace(ffmpegFiltersOutput))
        {
            return false;
        }

        var hasZscale = Regex.IsMatch(ffmpegFiltersOutput, @"\bzscale\b", RegexOptions.IgnoreCase);
        var hasTonemap = Regex.IsMatch(ffmpegFiltersOutput, @"\btonemap\b", RegexOptions.IgnoreCase);
        return hasZscale && hasTonemap;
    }

    public static IReadOnlyList<string> BuildFfmpegArguments(
        string inputPath,
        string outputPath,
        ImportVideoIssues issues,
        bool applyHdrToneMap
    ) => BuildFfmpegArguments(inputPath, outputPath, issues, applyHdrToneMap, HardwareEncoderDetector.SoftwareEncoder);

    public static IReadOnlyList<string> BuildFfmpegArguments(
        string inputPath,
        string outputPath,
        ImportVideoIssues issues,
        bool applyHdrToneMap,
        string videoEncoder
    )
    {
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-i", inputPath };

        var filters = new List<string>();
        if (applyHdrToneMap)
        {
            filters.Add(
                "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p"
            );
        }

        if (filters.Count > 0)
        {
            args.Add("-vf");
            args.Add(string.Join(",", filters));
        }
        else
        {
            args.Add("-pix_fmt");
            args.Add("yuv420p");
        }

        if (issues.HasRotation)
        {
            args.Add("-metadata:s:v:0");
            args.Add("rotate=0");
        }

        if (issues.IsVariableFrameRate)
        {
            args.Add("-fps_mode");
            args.Add("cfr");
            args.Add("-r");
            args.Add(issues.TargetCfrFps.ToString("0.###", CultureInfo.InvariantCulture));
        }

        args.Add("-map");
        args.Add("0:v:0");
        args.Add("-map");
        args.Add("0:a?");
        args.Add("-c:v");
        args.Add(string.IsNullOrWhiteSpace(videoEncoder) ? HardwareEncoderDetector.SoftwareEncoder : videoEncoder);
        args.Add("-b:v");
        args.Add("8M");
        args.Add("-maxrate");
        args.Add("12M");
        args.Add("-bufsize");
        args.Add("16M");
        args.Add("-pix_fmt");
        args.Add("yuv420p");
        args.Add("-c:a");
        args.Add("aac");
        args.Add("-movflags");
        args.Add("+faststart");
        args.Add(outputPath);
        return args;
    }

    public static string? BuildUserNote(bool appliedRotation, bool appliedHdr, bool appliedCfr, bool hdrUnavailable)
    {
        var fixes = new List<string>();
        if (appliedRotation)
        {
            fixes.Add("rotated");
        }
        if (appliedHdr)
        {
            fixes.Add("converted from HDR");
        }
        if (appliedCfr)
        {
            fixes.Add("fixed frame rate");
        }

        if (fixes.Count == 0 && !hdrUnavailable)
        {
            return null;
        }

        var parts = new List<string>();
        if (fixes.Count > 0)
        {
            parts.Add($"We adjusted this video: {string.Join(", ", fixes)}.");
        }
        if (hdrUnavailable)
        {
            parts.Add("HDR tone mapping is unavailable in this FFmpeg build.");
        }

        return string.Join(" ", parts);
    }

    public async Task<ImportDoctorResult> ProcessAsync(string inputPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath) || string.IsNullOrWhiteSpace(_ffprobePath))
        {
            return new ImportDoctorResult(inputPath, false, false, false, false, false, null);
        }

        var probeArgs = new[] { "-v", "quiet", "-print_format", "json", "-show_streams", "-select_streams", "v:0", inputPath };
        var probe = await _runner.RunAsync(_ffprobePath, probeArgs, ct).ConfigureAwait(false);
        if (probe.ExitCode != 0 || string.IsNullOrWhiteSpace(probe.StdOut))
        {
            return new ImportDoctorResult(inputPath, false, false, false, false, false, null);
        }

        var issues = ImportDoctorProbeParser.ParseFfprobeJson(probe.StdOut);
        if (!issues.HasAnyIssue)
        {
            return new ImportDoctorResult(inputPath, false, false, false, false, false, null);
        }

        var applyHdr = false;
        var hdrUnavailable = false;
        if (issues.IsHdr)
        {
            _supportsHdrFilters ??= await CheckHdrFilterSupportAsync(ct).ConfigureAwait(false);
            if (_supportsHdrFilters.Value)
            {
                applyHdr = true;
            }
            else
            {
                hdrUnavailable = true;
            }
        }

        var needTranscode = applyHdr || issues.HasRotation || issues.IsVariableFrameRate;
        if (!needTranscode)
        {
            var noteOnly = BuildUserNote(false, false, false, hdrUnavailable);
            return new ImportDoctorResult(inputPath, false, false, false, false, hdrUnavailable, noteOnly);
        }

        Directory.CreateDirectory(_resultCache.CacheDirectory);
        var ffVer = await _encoderDetector.GetFfmpegVersionAsync(ct).ConfigureAwait(false);
        var serializedSettings =
            $"rot={issues.RotationDegrees}|hdr={applyHdr}|vfr={issues.IsVariableFrameRate}|fps={issues.TargetCfrFps:0.###}";
        var cacheKey = await VideoResultCache.ComputeCacheKeyAsync(inputPath, serializedSettings, ffVer, ct).ConfigureAwait(false);
        if (!_resultCache.TryGet(cacheKey, out var finalPath))
        {
            var tempPath = Path.Combine(_resultCache.CacheDirectory, $"{cacheKey}.{Guid.NewGuid():N}.tmp.mp4");
            try
            {
                var encodeResult = await _encoderDetector
                    .EncodeWithFallbackAsync(encoder => BuildFfmpegArguments(inputPath, tempPath, issues, applyHdr, encoder), _log, ct)
                    .ConfigureAwait(false);
                if (!encodeResult.Success || !File.Exists(tempPath) || new FileInfo(tempPath).Length == 0)
                {
                    TryDelete(tempPath);
                    return new ImportDoctorResult(
                        inputPath,
                        false,
                        false,
                        false,
                        false,
                        hdrUnavailable,
                        BuildUserNote(false, false, false, hdrUnavailable)
                    );
                }

                finalPath = _resultCache.Put(cacheKey, tempPath);
            }
            catch
            {
                TryDelete(tempPath);
                throw;
            }
        }

        var note = BuildUserNote(issues.HasRotation, applyHdr, issues.IsVariableFrameRate, hdrUnavailable);
        return new ImportDoctorResult(
            finalPath,
            WasModified: true,
            AppliedRotation: issues.HasRotation,
            AppliedHdrToneMap: applyHdr,
            AppliedCfr: issues.IsVariableFrameRate,
            HdrToneMapUnavailable: hdrUnavailable,
            UserNote: note
        );
    }

    private async Task<bool> CheckHdrFilterSupportAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_ffmpegPath) || (_runner is ProcessImportDoctorRunner && !File.Exists(_ffmpegPath)))
        {
            return false;
        }

        try
        {
            var res = await _runner.RunAsync(_ffmpegPath, ["-hide_banner", "-filters"], ct).ConfigureAwait(false);
            return res.ExitCode == 0 && SupportsZscaleAndTonemap(res.StdOut);
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch { }
    }
}
