using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Platform.Linux.Abstractions;

namespace LockscreenGif.Platform.Linux.Services;

public sealed class MpvPaperBackend : IWallpaperBackend
{
    private readonly IProcessRunner _processRunner;
    private readonly IEnvironment _env;
    private readonly LinuxDesktopEnvironmentDetector _detector;
    private readonly List<ILinuxProcess> _processes = [];
    private readonly List<string> _socketPaths = [];
    private readonly object _lock = new();
    private IReadOnlyList<string> _outputs = ["ALL"];

    private readonly string? _pidsDirectory;

    public MpvPaperBackend(
        IProcessRunner processRunner,
        IEnvironment env,
        LinuxDesktopEnvironmentDetector? detector = null,
        string? pidsDirectory = null
    )
    {
        _processRunner = processRunner;
        _env = env;
        _detector = detector ?? new LinuxDesktopEnvironmentDetector(env);
        _pidsDirectory = pidsDirectory;
    }

    public WallpaperEngineStatus Status { get; private set; } = WallpaperEngineStatus.Stopped;
    public event EventHandler<WallpaperEngineStatus>? StatusChanged;

    public DesktopEnvironmentInfo SupportStatus => _detector.Detect();

    public IReadOnlyList<int> ActivePids
    {
        get
        {
            lock (_lock)
            {
                return [.. _processes.Select(p => p.Id)];
            }
        }
    }

    public IReadOnlyList<string> ActiveSocketPaths
    {
        get
        {
            lock (_lock)
            {
                return [.. _socketPaths];
            }
        }
    }

    public void SetSelectedOutputs(IReadOnlyList<string> outputs)
    {
        _outputs = outputs.Count > 0 ? outputs : ["ALL"];
    }

    public static IReadOnlyList<string> BuildMpvpaperArguments(string outputName, WallpaperItem item, string socketPath)
    {
        var mpvOpts = MpvArgumentBuilder.BuildOptions(
            loop: item.Loop,
            isMuted: item.IsMuted,
            volume: (int)Math.Round(item.Volume * 100),
            fitMode: item.FitMode,
            socketPath: socketPath
        );

        return ["-o", string.Join(" ", mpvOpts), outputName, item.SourcePathOrUrl];
    }

    public async Task StartAsync(WallpaperItem item, CancellationToken cancellationToken = default)
    {
        var detection = _detector.DetectDetailed();
        if (detection.Info.SupportLevel == DesktopSupportLevel.Unsupported)
        {
            SetStatus(WallpaperEngineStatus.Error);
            throw new InvalidOperationException(detection.Info.Reason ?? "mpvpaper backend is unsupported in this session.");
        }

        await StopAsync().ConfigureAwait(false);
        SetStatus(WallpaperEngineStatus.Starting);

        var runtimeDir = _env.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        lock (_lock)
        {
            foreach (var output in _outputs)
            {
                var safeOutput = string.Concat(output.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
                var socketPath = MpvArgumentBuilder.BuildIpcSocketPath(
                    runtimeDir,
                    $"{Environment.ProcessId}-{safeOutput}",
                    _env.UserId,
                    createDirectory: true
                );
                var args = BuildMpvpaperArguments(output, item, socketPath);
                var proc = _processRunner.Start(
                    new LinuxProcessStartInfo("mpvpaper", args, CreateProcessGroup: true, KillOnParentDeath: true)
                );
                _processes.Add(proc);
                _socketPaths.Add(socketPath);
                if (!string.IsNullOrEmpty(_pidsDirectory))
                {
                    LinuxProcessLifetime.WritePidFile(_pidsDirectory, proc.Id, "mpvpaper");
                }
            }
        }

        SetStatus(WallpaperEngineStatus.Running);
    }

    public async Task PauseAsync()
    {
        List<string> sockets;
        lock (_lock)
        {
            sockets = [.. _socketPaths];
        }

        foreach (var socket in sockets)
        {
            try
            {
                await new MpvIpcClient(socket).PauseAsync().ConfigureAwait(false);
            }
            catch { }
        }

        if (Status == WallpaperEngineStatus.Running)
        {
            SetStatus(WallpaperEngineStatus.Paused);
        }
    }

    public async Task ResumeAsync()
    {
        List<string> sockets;
        lock (_lock)
        {
            sockets = [.. _socketPaths];
        }

        foreach (var socket in sockets)
        {
            try
            {
                await new MpvIpcClient(socket).ResumeAsync().ConfigureAwait(false);
            }
            catch { }
        }

        if (Status == WallpaperEngineStatus.Paused)
        {
            SetStatus(WallpaperEngineStatus.Running);
        }
    }

    public async Task StopAsync()
    {
        List<ILinuxProcess> procs;
        List<string> sockets;
        lock (_lock)
        {
            procs = [.. _processes];
            sockets = [.. _socketPaths];
            _processes.Clear();
            _socketPaths.Clear();
        }

        foreach (var socket in sockets)
        {
            try
            {
                await new MpvIpcClient(socket, TimeSpan.FromMilliseconds(500)).QuitAsync().ConfigureAwait(false);
            }
            catch { }
        }

        foreach (var proc in procs)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(1500);
                }
            }
            catch { }
            finally
            {
                if (!string.IsNullOrEmpty(_pidsDirectory))
                {
                    LinuxProcessLifetime.RemovePidFile(_pidsDirectory, proc.Id);
                }
                proc.Dispose();
            }
        }

        SetStatus(WallpaperEngineStatus.Stopped);
    }

    private void SetStatus(WallpaperEngineStatus status)
    {
        if (Status != status)
        {
            Status = status;
            StatusChanged?.Invoke(this, status);
        }
    }
}
