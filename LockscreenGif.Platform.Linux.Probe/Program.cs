using System.Diagnostics;
using System.Text.Json;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Platform.Linux.Abstractions;
using LockscreenGif.Platform.Linux.Services;

var env = new SystemEnvironment();
var paths = new LinuxAppPathsStore(env);
var detector = new LinuxDesktopEnvironmentDetector(env);
var procFs = new ProcFsReader();
var probeStateFile = Path.Combine(Path.GetDirectoryName(paths.LogDirectory)!, "probe-state.json");
var marker = MpvArgumentBuilder.BuildIpcMarker(env.GetEnvironmentVariable("XDG_RUNTIME_DIR"), env.UserId);

if (args.Length == 0)
{
    PrintUsage();
    return 1;
}

var command = args[0].ToLowerInvariant();
switch (command)
{
    case "detect":
        return RunDetect();
    case "args":
        return RunArgs(args[1..]);
    case "play":
        return await RunPlayAsync(args[1..]);
    case "pause":
        return await RunIpcOnSavedStateAsync(c => c.PauseAsync(), "Paused.");
    case "resume":
        return await RunIpcOnSavedStateAsync(c => c.ResumeAsync(), "Resumed.");
    case "hwdec":
        return await RunHwdecAsync();
    case "stats":
        return RunStats();
    case "stop":
        return await RunStopAsync();
    case "lifetime-test":
        return await RunLifetimeTestAsync(args[1..]);
    default:
        PrintUsage();
        return 1;
}

int RunDetect()
{
    var detail = detector.DetectDetailed();
    Console.WriteLine($"Session:    {detail.Info.SessionType}");
    Console.WriteLine($"Desktop:    {detail.Info.DesktopName}");
    Console.WriteLine(
        $"Tools:      mpv={detail.Tools.HasMpv}, mpvpaper={detail.Tools.HasMpvpaper}, xwinwrap={detail.Tools.HasXwinwrap}, ffmpeg={detail.Tools.HasFfmpeg}"
    );
    Console.WriteLine($"Protection: {LinuxProcessLifetime.DescribeProtection(env)}");
    Console.WriteLine("Backends:");
    foreach (var b in detector.DetectAllBackends())
    {
        Console.WriteLine($"  - {b.BackendName}: {b.SupportLevel} ({b.Reason})");
    }
    return 0;
}

int RunArgs(string[] rest)
{
    if (!TryParsePlayArgs(rest, out var file, out var output, out var muted, out var fill))
    {
        return 1;
    }

    var item = BuildItem(file, muted, fill);
    var detail = detector.DetectDetailed();
    var sock = MpvArgumentBuilder.BuildIpcSocketPath(
        env.GetEnvironmentVariable("XDG_RUNTIME_DIR"),
        $"{Environment.ProcessId}-{output}",
        env.UserId
    );
    var hasSetpriv = env.FindExecutableOnPath("setpriv") != null;
    var hasSetsid = env.FindExecutableOnPath("setsid") != null;

    Console.WriteLine($"Protection: {LinuxProcessLifetime.DescribeProtection(env)}");

    if (detail.Backend == LinuxBackendKind.WlrootsMpvpaper)
    {
        var cmdArgs = MpvPaperBackend.BuildMpvpaperArguments(output, item, sock);
        var (exe, launchArgs) = LinuxProcessLifetime.BuildLaunchCommand(
            new LinuxProcessStartInfo("mpvpaper", cmdArgs, true, true),
            useSetpriv: hasSetpriv,
            useSetsid: hasSetsid
        );
        Console.WriteLine($"Backend cmd: mpvpaper {FormatArgs(cmdArgs)}");
        Console.WriteLine($"Launch argv: {exe} {FormatArgs(launchArgs)}");
        return 0;
    }

    if (detail.Backend == LinuxBackendKind.X11Xwinwrap)
    {
        var cmdArgs = XwinwrapBackend.BuildXwinwrapArguments(item, sock, wrapChildMpvWithSetpriv: hasSetpriv);
        var (exe, launchArgs) = LinuxProcessLifetime.BuildLaunchCommand(
            new LinuxProcessStartInfo("xwinwrap", cmdArgs, true, true),
            useSetpriv: hasSetpriv,
            useSetsid: hasSetsid
        );
        Console.WriteLine($"Backend cmd: xwinwrap {FormatArgs(cmdArgs)}");
        Console.WriteLine($"Launch argv: {exe} {FormatArgs(launchArgs)}");
        return 0;
    }

    Console.Error.WriteLine($"Unsupported session: {detail.Info.Reason}");
    return 2;
}

async Task<int> RunPlayAsync(string[] rest)
{
    if (!TryParsePlayArgs(rest, out var file, out var output, out var muted, out var fill))
    {
        return 1;
    }

    var cleaned = LinuxProcessLifetime.CleanupStaleProcesses(paths.StatePidsDirectory, procFs, marker);
    if (cleaned > 0)
    {
        Console.WriteLine($"Cleaned up {cleaned} stale wallpaper process(es).");
    }

    var detail = detector.DetectDetailed();
    if (detail.Info.SupportLevel == DesktopSupportLevel.Unsupported)
    {
        Console.Error.WriteLine($"Unsupported: {detail.Info.Reason}");
        return 2;
    }

    using var runner = new LinuxProcessRunner(env);
    var item = BuildItem(file, muted, fill);

    IWallpaperBackend backend;
    IReadOnlyList<int> pids;
    IReadOnlyList<string> sockets;

    if (detail.Backend == LinuxBackendKind.WlrootsMpvpaper)
    {
        var mpvPaper = new MpvPaperBackend(runner, env, detector, paths.StatePidsDirectory);
        mpvPaper.SetSelectedOutputs([output]);
        await mpvPaper.StartAsync(item);
        backend = mpvPaper;
        pids = mpvPaper.ActivePids;
        sockets = mpvPaper.ActiveSocketPaths;
    }
    else if (detail.Backend == LinuxBackendKind.X11Xwinwrap)
    {
        var xwinwrap = new XwinwrapBackend(runner, env, detector, paths.StatePidsDirectory);
        await xwinwrap.StartAsync(item);
        backend = xwinwrap;
        pids = xwinwrap.ActivePid is int p ? [p] : [];
        sockets = xwinwrap.ActiveSocketPath is string s ? [s] : [];
    }
    else
    {
        Console.Error.WriteLine($"Unsupported: {detail.Info.Reason}");
        return 2;
    }

    SaveProbeState(new ProbeState(pids.ToArray(), sockets.ToArray()));
    Console.WriteLine($"Playing via {detail.Backend}. Protection: {LinuxProcessLifetime.DescribeProtection(env)}");
    Console.WriteLine($"PIDs=[{string.Join(",", pids)}] Sockets=[{string.Join(",", sockets)}]");
    Console.WriteLine("Press Ctrl+C or run 'probe stop' from another terminal to stop.");

    using var stopCts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        stopCts.Cancel();
    };

    try
    {
        while (!stopCts.IsCancellationRequested && File.Exists(probeStateFile))
        {
            await Task.Delay(500, stopCts.Token);
        }
    }
    catch (OperationCanceledException) { }

    await backend.StopAsync();
    TryDeleteProbeState();
    Console.WriteLine("Stopped.");
    return 0;
}

async Task<int> RunIpcOnSavedStateAsync(Func<MpvIpcClient, Task> action, string successMessage)
{
    var state = LoadProbeState();
    if (state == null || state.SocketPaths.Length == 0)
    {
        Console.Error.WriteLine("No active probe session found.");
        return 1;
    }

    foreach (var sock in state.SocketPaths)
    {
        await action(new MpvIpcClient(sock));
    }
    Console.WriteLine(successMessage);
    return 0;
}

async Task<int> RunHwdecAsync()
{
    var state = LoadProbeState();
    if (state == null || state.SocketPaths.Length == 0)
    {
        Console.Error.WriteLine("No active probe session found.");
        return 1;
    }

    foreach (var sock in state.SocketPaths)
    {
        var hwdec = await new MpvIpcClient(sock).GetHwdecCurrentAsync();
        Console.WriteLine($"{sock}: hwdec-current={hwdec ?? "<none>"}");
    }
    return 0;
}

int RunStats()
{
    var state = LoadProbeState();
    if (state == null || state.Pids.Length == 0)
    {
        Console.Error.WriteLine("No active probe session found.");
        return 1;
    }

    var provider = new LinuxProcessStatsProvider(procFs);
    foreach (var pid in state.Pids)
    {
        _ = provider.Sample(pid);
        Thread.Sleep(250);
        var usage = provider.Sample(pid);
        Console.WriteLine($"PID {pid}: CPU={usage.CpuPercent:0.0}% RAM={usage.MemoryMegabytes} MB");
    }
    return 0;
}

async Task<int> RunStopAsync()
{
    var state = LoadProbeState();
    if (state != null)
    {
        foreach (var sock in state.SocketPaths)
        {
            try
            {
                await new MpvIpcClient(sock, TimeSpan.FromMilliseconds(500)).QuitAsync();
            }
            catch { }
        }
        TryDeleteProbeState();
    }

    var cleaned = LinuxProcessLifetime.CleanupStaleProcesses(paths.StatePidsDirectory, procFs, marker);
    Console.WriteLine(
        state != null ? $"Stop signal sent. Cleanup removed {cleaned} process(es)." : $"Cleanup removed {cleaned} stale process(es)."
    );
    return 0;
}

async Task<int> RunLifetimeTestAsync(string[] rest)
{
    if (!TryParsePlayArgs(rest, out _, out _, out _, out _))
    {
        return 1;
    }

    var selfExe = Environment.ProcessPath;
    if (string.IsNullOrEmpty(selfExe))
    {
        Console.Error.WriteLine("Cannot determine probe executable path.");
        return 1;
    }

    TryDeleteProbeState();
    var psi = new ProcessStartInfo { FileName = selfExe, UseShellExecute = false };
    psi.ArgumentList.Add("play");
    foreach (var a in rest)
    {
        psi.ArgumentList.Add(a);
    }

    using var childProbe = Process.Start(psi);
    if (childProbe == null)
    {
        Console.Error.WriteLine("Failed to spawn probe play process.");
        return 1;
    }

    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (DateTime.UtcNow < deadline && !File.Exists(probeStateFile))
    {
        await Task.Delay(100);
    }

    if (!File.Exists(probeStateFile))
    {
        Console.Error.WriteLine("Probe play did not become ready within 5s.");
        try
        {
            childProbe.Kill();
        }
        catch { }
        return 2;
    }

    Console.WriteLine($"Sending SIGKILL to probe PID {childProbe.Id}...");
    childProbe.Kill();
    await childProbe.WaitForExitAsync();

    Console.WriteLine("Waiting 3 seconds...");
    await Task.Delay(3000);

    var remaining = LinuxProcessLifetime.FindRunningMarkedProcesses(procFs, marker);
    Console.WriteLine($"Marked processes still running after SIGKILL + 3s: {remaining.Count}");
    foreach (var (pid, comm) in remaining)
    {
        Console.WriteLine($"  - PID {pid} ({comm})");
    }

    var removed = LinuxProcessLifetime.CleanupStaleProcesses(paths.StatePidsDirectory, procFs, marker);
    TryDeleteProbeState();
    Console.WriteLine($"Next-startup cleanup removed: {removed} process(es).");
    return remaining.Count == 0 ? 0 : 3;
}

static bool TryParsePlayArgs(string[] rest, out string file, out string output, out bool muted, out bool fill)
{
    file = string.Empty;
    output = "ALL";
    muted = false;
    fill = false;

    for (var i = 0; i < rest.Length; i++)
    {
        var arg = rest[i];
        switch (arg)
        {
            case "--output" when i + 1 < rest.Length:
                output = rest[++i];
                break;
            case "--monitor" when i + 1 < rest.Length:
                _ = rest[++i];
                break;
            case "--muted":
                muted = true;
                break;
            case "--fill":
                fill = true;
                break;
            default:
                if (!arg.StartsWith("--", StringComparison.Ordinal) && string.IsNullOrEmpty(file))
                {
                    file = arg;
                }
                break;
        }
    }

    if (string.IsNullOrEmpty(file))
    {
        Console.Error.WriteLine("Missing <file> argument.");
        return false;
    }
    return true;
}

static WallpaperItem BuildItem(string file, bool muted, bool fill) =>
    new()
    {
        Title = Path.GetFileName(file),
        SourcePathOrUrl = file,
        Type = WallpaperType.Video,
        FitMode = fill ? WallpaperFitMode.Fill : WallpaperFitMode.Fit,
        IsMuted = muted,
        Volume = muted ? 0.0 : 0.5,
        Loop = true,
    };

static string FormatArgs(IReadOnlyList<string> cmdArgs) => string.Join(" ", cmdArgs.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));

void SaveProbeState(ProbeState state)
{
    Directory.CreateDirectory(Path.GetDirectoryName(probeStateFile)!);
    File.WriteAllText(probeStateFile, JsonSerializer.Serialize(state));
}

ProbeState? LoadProbeState() =>
    File.Exists(probeStateFile) ? JsonSerializer.Deserialize<ProbeState>(File.ReadAllText(probeStateFile)) : null;

void TryDeleteProbeState()
{
    try
    {
        if (File.Exists(probeStateFile))
        {
            File.Delete(probeStateFile);
        }
    }
    catch { }
}

static void PrintUsage()
{
    Console.WriteLine("Usage: LockscreenGif.Platform.Linux.Probe <command>");
    Console.WriteLine("  detect");
    Console.WriteLine("  args <file> [--output NAME] [--monitor N] [--muted] [--fill]");
    Console.WriteLine("  play <file> [--output NAME] [--monitor N] [--muted] [--fill]");
    Console.WriteLine("  lifetime-test <file> [--output NAME] [--muted] [--fill]");
    Console.WriteLine("  pause | resume | stop | hwdec | stats");
}

internal sealed record ProbeState(int[] Pids, string[] SocketPaths);
