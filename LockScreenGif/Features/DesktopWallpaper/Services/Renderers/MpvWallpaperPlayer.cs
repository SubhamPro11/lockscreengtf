using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Features.DesktopWallpaper.Models;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Renderers;

/// <summary>
/// Optional second wallpaper engine for files WebView2 cannot play well (AVI, WMV, FLV, exotic MKV).
/// Runs a separate, unmodified mpv.exe that renders into the existing wallpaper host window (--wid) and is
/// controlled over mpv's JSON IPC named pipe. Original code, no Lively source.
/// Desktop Wallpaper only. Never touches the lockscreen system.
/// </summary>
public sealed class MpvWallpaperPlayer : IWallpaperRenderer
{
    private readonly string _mpvExe;
    private readonly string _pipeName = "lsgif-mpv-" + Guid.NewGuid().ToString("N");
    private Process? _process;
    private bool _stopping;
    private nint _hostHwnd;
    private bool _isPlaying;

    /// <summary>Raised if mpv exits on its own (crash, killed). Not raised for a requested stop.</summary>
    public event Action? Exited;

    public MpvWallpaperPlayer(string? mpvExePath = null) => _mpvExe = mpvExePath ?? ResolveDefaultPath();

    public static string BundledPath { get; } = Path.Combine(AppContext.BaseDirectory, "Wallpaper", "mpv", "mpv.exe");

    public static string DefaultPath => ResolveDefaultPath();

    public static string ResolveDefaultPath() =>
        File.Exists(MpvRuntimeDownloader.LocalMpvExePath) ? MpvRuntimeDownloader.LocalMpvExePath : BundledPath;

    public static bool IsAvailable(string? mpvExePath = null) => File.Exists(mpvExePath ?? ResolveDefaultPath());

    public bool HasExited => _process is null || _process.HasExited;
    public bool IsPlaying => _isPlaying && !HasExited;
    public nint ContentHwnd => _hostHwnd;
    public int? ProcessId => _process is { HasExited: false } p ? p.Id : null;

    public Task InitializeAsync(nint hostHwnd, int left, int top, int width, int height)
    {
        _hostHwnd = hostHwnd;
        return Task.CompletedTask;
    }

    public async Task LoadAsync(WallpaperItem item)
    {
        if (_hostHwnd == 0)
        {
            throw new InvalidOperationException("Host window handle is not initialized.");
        }

        await StartAsync(
            item.SourcePathOrUrl,
            _hostHwnd,
            fill: item.FitMode == WallpaperFitMode.Fill,
            audio: !item.IsMuted,
            volume: (int)Math.Round(item.Volume * 100),
            loop: item.Loop,
            maxFps: 30
        );
        await SetPlaybackRateAsync(item.PlaybackSpeed);
        if (!item.Appearance.IsNeutral)
        {
            await SetAppearanceAsync(item.Appearance);
        }
    }

    public Task SetBoundsAsync(int left, int top, int width, int height) => Task.CompletedTask;

    public static IReadOnlyList<string> BuildMpvArguments(
        string file,
        nint hostHwnd,
        string pipeName,
        bool fill,
        bool audio,
        int volume = 50,
        bool loop = true,
        int maxFps = 30
    )
    {
        var args = new List<string>();
        var cappedFps = Math.Clamp(maxFps > 0 ? maxFps : 30, 15, 30);

        args.Add("--no-config"); // ignore any user mpv.conf
        args.Add("--profile=fast"); // low-overhead GPU output profile
        args.Add($"--wid={hostHwnd.ToInt64()}"); // render inside our wallpaper window
        args.Add(@"--input-ipc-server=\\.\pipe\" + pipeName);
        args.Add(loop ? "--loop-file=inf" : "--loop-file=no");
        args.Add("--keep-open=yes");
        // Zero-copy D3D11VA hardware decode + D3D11 GPU output; avoid --vf=fps which forces CPU frame copies.
        args.Add("--hwdec=d3d11va,auto-safe");
        args.Add("--vd-lavc-dr=yes");
        args.Add("--vo=gpu");
        args.Add("--gpu-api=d3d11");
        args.Add("--gpu-context=d3d11");
        args.Add("--d3d11-sync-interval=1");
        args.Add("--scale=bilinear");
        args.Add("--dscale=bilinear");
        args.Add("--cscale=bilinear");
        args.Add("--interpolation=no");
        args.Add("--deband=no");
        args.Add("--video-sync=audio");
        args.Add("--framedrop=vo");
        args.Add($"--override-display-fps={cappedFps}");
        args.Add("--no-terminal");
        args.Add("--really-quiet");
        args.Add("--no-osc");
        args.Add("--no-osd-bar");
        args.Add("--osd-level=0");
        args.Add("--no-input-default-bindings");
        args.Add("--input-vo-keyboard=no");
        args.Add("--input-cursor=no");
        args.Add("--cursor-autohide=no");
        args.Add("--media-controls=no");
        args.Add("--stop-screensaver=no");

        if (fill)
        {
            args.Add("--panscan=1.0"); // crop to fill instead of letterbox
        }

        if (audio)
        {
            args.Add($"--volume={Math.Clamp(volume, 0, 100)}");
        }
        else
        {
            args.Add("--no-audio");
            args.Add("--aid=no");
        }

        args.Add("--");
        args.Add(file);
        return args;
    }

    /// <summary>Starts playback inside <paramref name="hostHwnd"/> (your already-attached wallpaper host window).</summary>
    public async Task StartAsync(
        string file,
        nint hostHwnd,
        bool fill,
        bool audio,
        int volume = 50,
        bool loop = true,
        int maxFps = 30,
        CancellationToken ct = default
    )
    {
        if (_process is not null)
        {
            throw new InvalidOperationException("Player already started.");
        }
        if (!File.Exists(_mpvExe))
        {
            throw new FileNotFoundException("mpv.exe was not found.", _mpvExe);
        }
        if (!File.Exists(file))
        {
            throw new FileNotFoundException("The wallpaper file was not found.", file);
        }

        _hostHwnd = hostHwnd;
        _stopping = false;

        var psi = new ProcessStartInfo(_mpvExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(_mpvExe)!,
        };

        foreach (var arg in BuildMpvArguments(file, hostHwnd, _pipeName, fill, audio, volume, loop, maxFps))
        {
            psi.ArgumentList.Add(arg);
        }

        Services.Native.DesktopAttachHelper.LogAttach($"mpv command line: \"{_mpvExe}\" {string.Join(" ", psi.ArgumentList)}");

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.Exited += (_, _) =>
        {
            _isPlaying = false;
            if (!_stopping)
            {
                Exited?.Invoke();
            }
        };

        process.Start();
        _process = process;

        // If this app's wallpaper process dies, Windows kills mpv too (no orphan mpv.exe left running).
        KillOnCloseJob.Add(process);

        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch
        {
            /* ignore */
        }

        await WaitUntilReadyAsync(ct);
        _isPlaying = true;
    }

    public async Task PauseAsync()
    {
        _isPlaying = false;
        await SendAsync("{\"command\":[\"set_property\",\"pause\",true]}");
    }

    public async Task ResumeAsync()
    {
        await SendAsync("{\"command\":[\"set_property\",\"pause\",false]}");
        _isPlaying = !HasExited;
    }

    public Task SetVolumeAsync(double volume) =>
        SendAsync(
            $"{{\"command\":[\"set_property\",\"volume\",{Math.Clamp((int)Math.Round(volume * 100), 0, 100).ToString(CultureInfo.InvariantCulture)}]}}"
        );

    public Task SetMutedAsync(bool muted) =>
        SendAsync(muted ? "{\"command\":[\"set_property\",\"aid\",\"no\"]}" : "{\"command\":[\"set_property\",\"aid\",\"auto\"]}");

    public Task SetPlaybackRateAsync(double rate) =>
        SendAsync(
            $"{{\"command\":[\"set_property\",\"speed\",{Math.Clamp(rate, 0.25, 4.0).ToString("F2", CultureInfo.InvariantCulture)}]}}"
        );

    public Task SetMaxFpsAsync(int maxFps) =>
        SendAsync($"{{\"command\":[\"set_property\",\"override-display-fps\",{Math.Clamp(maxFps, 15, 144)}]}}");

    public Task SetFitModeAsync(WallpaperFitMode fitMode) =>
        SendAsync($"{{\"command\":[\"set_property\",\"panscan\",{(fitMode == WallpaperFitMode.Fill ? "1.0" : "0.0")}]}}");

    public async Task SetAppearanceAsync(WallpaperAppearance appearance)
    {
        var a = (appearance ?? WallpaperAppearance.Default).Clamped();
        await SendAsync(
            $"{{\"command\":[\"set_property\",\"brightness\",{a.ToMpvBrightness().ToString("F1", CultureInfo.InvariantCulture)}]}}"
        );
        await SendAsync(
            $"{{\"command\":[\"set_property\",\"saturation\",{a.ToMpvSaturation().ToString("F1", CultureInfo.InvariantCulture)}]}}"
        );
        await SendAsync($"{{\"command\":[\"set_property\",\"speed\",{a.Speed.ToString("F2", CultureInfo.InvariantCulture)}]}}");
        await SendAsync($"{{\"command\":[\"set_property\",\"video-pan-x\",{a.ToMpvPanX().ToString("F3", CultureInfo.InvariantCulture)}]}}");
        await SendAsync($"{{\"command\":[\"set_property\",\"video-pan-y\",{a.ToMpvPanY().ToString("F3", CultureInfo.InvariantCulture)}]}}");
    }

    public Task PostWebMessageAsJsonAsync(string json) => Task.CompletedTask;

    public async Task StopAsync()
    {
        var process = _process;
        if (process is null)
        {
            return;
        }

        _stopping = true;
        _isPlaying = false;
        _process = null;

        try
        {
            if (!process.HasExited)
            {
                try
                {
                    await SendInternalAsync(process, "{\"command\":[\"quit\"]}", CancellationToken.None);
                }
                catch
                {
                    /* pipe gone */
                }

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await process.WaitForExitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
        }
        catch (InvalidOperationException)
        {
            /* already exited */
        }
        finally
        {
            try
            {
                process.Dispose();
            }
            catch
            {
                /* ignore */
            }
        }
    }

    public Task CloseAsync() => StopAsync();

    public async ValueTask DisposeAsync() => await StopAsync();

    // ---------------------------------------------------------------- internals

    private async Task WaitUntilReadyAsync(CancellationToken ct)
    {
        // mpv opens its IPC pipe once it has started. Wait for it, but fail fast if mpv dies.
        var deadline = DateTime.UtcNow.AddSeconds(8);

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            if (_process is null || _process.HasExited)
            {
                throw new InvalidOperationException("mpv exited during startup. The file may be unsupported.");
            }

            try
            {
                await using var probe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await probe.ConnectAsync(250, ct);
                return;
            }
            catch (TimeoutException)
            {
                /* not ready yet */
            }
            catch (IOException)
            {
                /* not ready yet */
            }
        }

        await StopAsync();
        throw new TimeoutException("Timed out waiting for mpv to start.");
    }

    public Task<string?> GetHwdecAsync(CancellationToken ct = default) => QueryPropertyAsync("hwdec-current", ct);

    /// <summary>
    /// Verifies that the installed mpv binary meets the minimum version (0.37+) required for --media-controls=no.
    /// </summary>
    public static async Task<(bool Supported, Version? Version, string? Message)> CheckMpvVersionAsync(
        string? mpvExePath = null,
        CancellationToken ct = default
    )
    {
        var path = mpvExePath ?? ResolveDefaultPath();
        if (!File.Exists(path))
        {
            return (false, null, "mpv runtime is not installed. Using WebView2 fallback.");
        }

        try
        {
            var psi = new ProcessStartInfo(path, "--version")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return (false, null, "Could not start mpv.exe to verify version. Using WebView2 fallback.");
            }

            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            var m = global::System.Text.RegularExpressions.Regex.Match(output, @"mpv\s+v?(\d+)\.(\d+)(?:\.(\d+))?");
            if (m.Success && int.TryParse(m.Groups[1].Value, out var major) && int.TryParse(m.Groups[2].Value, out var minor))
            {
                var patch = m.Groups[3].Success && int.TryParse(m.Groups[3].Value, out var p) ? p : 0;
                var ver = new Version(major, minor, patch);
                var minVer = new Version(0, 37, 0);
                if (ver < minVer)
                {
                    return (
                        false,
                        ver,
                        $"mpv {ver.Major}.{ver.Minor} is older than required 0.37 (needed for --media-controls=no). Using WebView2 fallback."
                    );
                }
                return (true, ver, null);
            }

            // Dev builds or custom builds that don't match numeric semver still run if exit 0
            return (true, null, null);
        }
        catch (Exception ex)
        {
            return (false, null, $"mpv version check failed ({ex.Message}). Using WebView2 fallback.");
        }
    }

    public async Task<string> GetDiagnosticsSummaryAsync(CancellationToken ct = default)
    {
        var hwdec = await QueryPropertyAsync("hwdec-current", ct) ?? "unknown";
        var fps = await QueryPropertyAsync("estimated-vf-fps", ct) ?? "?";
        var dropped = await QueryPropertyAsync("dropped-frames", ct) ?? "0";
        return $"hwdec={hwdec}, fps={fps}, dropped={dropped}";
    }

    private async Task<string?> QueryPropertyAsync(string property, CancellationToken ct)
    {
        var process = _process;
        if (process is null || process.HasExited)
        {
            return null;
        }

        try
        {
            await using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(500, ct);
            var cmd = $"{{\"command\":[\"get_property\",\"{property}\"]}}\n";
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(cmd), ct);
            await pipe.FlushAsync(ct);

            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readCts.CancelAfter(500);
            var line = await reader.ReadLineAsync(readCts.Token);
            if (string.IsNullOrWhiteSpace(line))
            {
                return null;
            }

            using var doc = global::System.Text.Json.JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("data", out var data))
            {
                return data.ValueKind switch
                {
                    global::System.Text.Json.JsonValueKind.String => data.GetString(),
                    global::System.Text.Json.JsonValueKind.Number => data.GetDouble().ToString("F1", CultureInfo.InvariantCulture),
                    _ => data.ToString(),
                };
            }
        }
        catch { }

        return null;
    }

    private Task SendAsync(string json, CancellationToken ct = default)
    {
        var process = _process;
        if (process is null || process.HasExited)
        {
            return Task.CompletedTask;
        }
        return SendInternalAsync(process, json, ct);
    }

    private async Task SendInternalAsync(Process process, string json, CancellationToken ct)
    {
        if (process.HasExited)
        {
            return;
        }

        await using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(1000, ct);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(json + "\n"), ct);
        await pipe.FlushAsync(ct);
    }
}

/// <summary>Windows job object with KILL_ON_JOB_CLOSE: child processes die when this process dies.</summary>
internal static class KillOnCloseJob
{
    private static readonly nint Job = Create();

    public static void Add(Process process)
    {
        if (Job != 0)
        {
            AssignProcessToJobObject(Job, process.Handle);
        }
    }

    private static nint Create()
    {
        var job = CreateJobObject(0, null);
        if (job == 0)
        {
            return 0;
        }

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE

        var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            SetInformationJobObject(
                job,
                9 /* JobObjectExtendedLimitInformation */
                ,
                ptr,
                (uint)size
            );
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }

        return job; // handle stays open for the life of the process
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateJobObject(nint attributes, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(nint job, int infoClass, nint info, uint size);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(nint job, nint process);
}

/// <summary>Picks which engine plays a file. mpv is the default for video files; WebView2 handles HTML/web wallpapers.</summary>
public static class WallpaperEngineSelector
{
    private static readonly HashSet<string> MpvOnlyExtensions = new(StringComparer.OrdinalIgnoreCase) { ".avi", ".wmv", ".flv" };
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4",
        ".mkv",
        ".webm",
        ".mov",
        ".gif",
        ".avi",
        ".wmv",
        ".flv",
    };

    public static bool ShouldUseMpv(string file, bool preferMpv, bool webViewFailed, string? mpvExePath = null)
    {
        if (!MpvWallpaperPlayer.IsAvailable(mpvExePath))
        {
            return false; // mpv not installed: keep WebView2 fallback
        }

        if (
            file.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        )
        {
            return false;
        }

        var ext = Path.GetExtension(file);
        if (ext.Equals(".html", StringComparison.OrdinalIgnoreCase) || ext.Equals(".htm", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (MpvOnlyExtensions.Contains(ext))
        {
            return true;
        }

        return VideoExtensions.Contains(ext) && (preferMpv || webViewFailed);
    }
}
