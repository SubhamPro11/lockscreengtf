using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Platform.Linux.Abstractions;

namespace LockscreenGif.Platform.Linux.Services;

public sealed class XwinwrapBackend : IWallpaperBackend
{
    private readonly IProcessRunner _processRunner;
    private readonly IEnvironment _env;
    private readonly LinuxDesktopEnvironmentDetector _detector;
    private readonly object _lock = new();
    private readonly string? _pidsDirectory;
    private ILinuxProcess? _process;
    private string? _socketPath;

    public XwinwrapBackend(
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

    public int? ActivePid
    {
        get
        {
            lock (_lock)
            {
                return _process?.Id;
            }
        }
    }

    public string? ActiveSocketPath
    {
        get
        {
            lock (_lock)
            {
                return _socketPath;
            }
        }
    }

    public static IReadOnlyList<string> BuildXwinwrapArguments(WallpaperItem item, string socketPath, bool wrapChildMpvWithSetpriv = true)
    {
        var args = new List<string> { "-ov", "-ni", "-nf", "-un", "-b", "-s", "-st", "-sp", "-fdt", "--" };
        if (wrapChildMpvWithSetpriv)
        {
            args.Add("setpriv");
            args.Add("--pdeathsig");
            args.Add("TERM");
        }
        args.Add("mpv");
        args.AddRange(
            MpvArgumentBuilder.BuildDirectMpvCommand(
                sourcePathOrUrl: item.SourcePathOrUrl,
                loop: item.Loop,
                isMuted: item.IsMuted,
                volume: (int)Math.Round(item.Volume * 100),
                fitMode: item.FitMode,
                socketPath: socketPath,
                wid: "%WID"
            )
        );
        return args;
    }

    public async Task StartAsync(WallpaperItem item, CancellationToken cancellationToken = default)
    {
        var detection = _detector.DetectDetailed();
        if (detection.Info.SupportLevel == DesktopSupportLevel.Unsupported)
        {
            SetStatus(WallpaperEngineStatus.Error);
            throw new InvalidOperationException(detection.Info.Reason ?? "xwinwrap backend is unsupported in this session.");
        }

        await StopAsync().ConfigureAwait(false);
        SetStatus(WallpaperEngineStatus.Starting);

        var socketPath = MpvArgumentBuilder.BuildIpcSocketPath(
            _env.GetEnvironmentVariable("XDG_RUNTIME_DIR"),
            $"{Environment.ProcessId}-x11",
            _env.UserId,
            createDirectory: true
        );
        var hasSetpriv = _env.FindExecutableOnPath("setpriv") != null;
        var args = BuildXwinwrapArguments(item, socketPath, wrapChildMpvWithSetpriv: hasSetpriv);
        var proc = _processRunner.Start(new LinuxProcessStartInfo("xwinwrap", args, CreateProcessGroup: true, KillOnParentDeath: true));
        if (!string.IsNullOrEmpty(_pidsDirectory))
        {
            LinuxProcessLifetime.WritePidFile(_pidsDirectory, proc.Id, "xwinwrap");
        }

        lock (_lock)
        {
            _process = proc;
            _socketPath = socketPath;
        }

        SetStatus(WallpaperEngineStatus.Running);
    }

    public async Task PauseAsync()
    {
        string? socket;
        lock (_lock)
        {
            socket = _socketPath;
        }

        if (!string.IsNullOrEmpty(socket))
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
        string? socket;
        lock (_lock)
        {
            socket = _socketPath;
        }

        if (!string.IsNullOrEmpty(socket))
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
        ILinuxProcess? proc;
        string? socket;
        lock (_lock)
        {
            proc = _process;
            socket = _socketPath;
            _process = null;
            _socketPath = null;
        }

        if (!string.IsNullOrEmpty(socket))
        {
            try
            {
                await new MpvIpcClient(socket, TimeSpan.FromMilliseconds(500)).QuitAsync().ConfigureAwait(false);
            }
            catch { }
        }

        if (proc != null)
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
