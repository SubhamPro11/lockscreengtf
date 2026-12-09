using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Platform.Linux.Abstractions;
using LockscreenGif.Platform.Linux.Services;

var testsRun = 0;

void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException($"FAIL: {message}");
    }
}

void RunTest(string name, Action body)
{
    body();
    testsRun++;
    Console.WriteLine($"PASS {name}");
}

async Task RunTestAsync(string name, Func<Task> body)
{
    await body();
    testsRun++;
    Console.WriteLine($"PASS {name}");
}

// 1. Table-driven LinuxDesktopEnvironmentDetector tests
RunTest(
    "LinuxDesktopEnvironmentDetector classifies all target desktop environments",
    () =>
    {
        var cases = new (
            string Name,
            Dictionary<string, string?> Env,
            string[] Tools,
            DesktopSupportLevel ExpectedLevel,
            LinuxBackendKind ExpectedBackend
        )[]
        {
            (
                "GNOME Wayland",
                new()
                {
                    ["XDG_SESSION_TYPE"] = "wayland",
                    ["XDG_CURRENT_DESKTOP"] = "ubuntu:GNOME",
                    ["WAYLAND_DISPLAY"] = "wayland-0",
                },
                ["mpv", "mpvpaper"],
                DesktopSupportLevel.Unsupported,
                LinuxBackendKind.GnomeWaylandUnsupported
            ),
            (
                "GNOME X11",
                new()
                {
                    ["XDG_SESSION_TYPE"] = "x11",
                    ["XDG_CURRENT_DESKTOP"] = "GNOME",
                    ["DISPLAY"] = ":0",
                },
                ["mpv", "xwinwrap"],
                DesktopSupportLevel.Supported,
                LinuxBackendKind.X11Xwinwrap
            ),
            (
                "KDE Plasma 6 Wayland",
                new()
                {
                    ["XDG_SESSION_TYPE"] = "wayland",
                    ["XDG_CURRENT_DESKTOP"] = "KDE",
                    ["WAYLAND_DISPLAY"] = "wayland-0",
                },
                ["mpv", "mpvpaper"],
                DesktopSupportLevel.Experimental,
                LinuxBackendKind.WlrootsMpvpaper
            ),
            (
                "KDE X11",
                new()
                {
                    ["XDG_SESSION_TYPE"] = "x11",
                    ["XDG_CURRENT_DESKTOP"] = "KDE",
                    ["DISPLAY"] = ":0",
                },
                ["mpv", "xwinwrap"],
                DesktopSupportLevel.Supported,
                LinuxBackendKind.X11Xwinwrap
            ),
            (
                "Hyprland",
                new()
                {
                    ["XDG_SESSION_TYPE"] = "wayland",
                    ["XDG_CURRENT_DESKTOP"] = "Hyprland",
                    ["HYPRLAND_INSTANCE_SIGNATURE"] = "abc",
                },
                ["mpv", "mpvpaper"],
                DesktopSupportLevel.Supported,
                LinuxBackendKind.WlrootsMpvpaper
            ),
            (
                "Sway",
                new()
                {
                    ["XDG_SESSION_TYPE"] = "wayland",
                    ["XDG_CURRENT_DESKTOP"] = "sway",
                    ["SWAYSOCK"] = "/run/user/1000/sway.sock",
                },
                ["mpv", "mpvpaper"],
                DesktopSupportLevel.Supported,
                LinuxBackendKind.WlrootsMpvpaper
            ),
            (
                "niri",
                new()
                {
                    ["XDG_SESSION_TYPE"] = "wayland",
                    ["XDG_CURRENT_DESKTOP"] = "niri",
                    ["WAYLAND_DISPLAY"] = "wayland-1",
                },
                ["mpv", "mpvpaper"],
                DesktopSupportLevel.Supported,
                LinuxBackendKind.WlrootsMpvpaper
            ),
            (
                "XFCE X11",
                new()
                {
                    ["XDG_SESSION_TYPE"] = "x11",
                    ["XDG_CURRENT_DESKTOP"] = "XFCE",
                    ["DISPLAY"] = ":0",
                },
                ["mpv", "xwinwrap"],
                DesktopSupportLevel.Supported,
                LinuxBackendKind.X11Xwinwrap
            ),
            (
                "XFCE X11 missing xwinwrap",
                new()
                {
                    ["XDG_SESSION_TYPE"] = "x11",
                    ["XDG_CURRENT_DESKTOP"] = "XFCE",
                    ["DISPLAY"] = ":0",
                },
                ["mpv"],
                DesktopSupportLevel.Unsupported,
                LinuxBackendKind.X11Xwinwrap
            ),
            ("Unknown", new() { }, ["mpv"], DesktopSupportLevel.Unsupported, LinuxBackendKind.Unsupported),
        };

        foreach (var c in cases)
        {
            var env = new FakeEnvironment("/home/tester", c.Env, c.Tools);
            var result = new LinuxDesktopEnvironmentDetector(env).DetectDetailed();
            Assert(
                result.Info.SupportLevel == c.ExpectedLevel,
                $"{c.Name}: expected {c.ExpectedLevel}, got {result.Info.SupportLevel} ({result.Info.Reason})"
            );
            Assert(result.Backend == c.ExpectedBackend, $"{c.Name}: expected {c.ExpectedBackend}, got {result.Backend}");
        }
    }
);

// 2. LinuxAppPathsStore XDG paths & cache cleanup
RunTest(
    "LinuxAppPathsStore resolves XDG fallbacks, overrides, and cleans stale cache",
    () =>
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lg-linux-paths-{Guid.NewGuid():N}");
        try
        {
            var fakeHome = Path.Combine(tempRoot, "home");
            var defaultStore = new LinuxAppPathsStore(new FakeEnvironment(fakeHome, new(), []));
            Assert(
                defaultStore.SettingsFilePath == Path.Combine(fakeHome, ".config", "lockscreengif", "wallpaper-settings.json"),
                "Config fallback mismatch"
            );
            Assert(
                defaultStore.WallpaperCacheDirectory == Path.Combine(fakeHome, ".cache", "lockscreengif", "wallpaper-cache"),
                "Cache fallback mismatch"
            );
            Assert(
                defaultStore.LogDirectory == Path.Combine(fakeHome, ".local", "state", "lockscreengif", "logs"),
                "State fallback mismatch"
            );

            var customCfg = Path.Combine(tempRoot, "cfg");
            var customCache = Path.Combine(tempRoot, "cache");
            var customState = Path.Combine(tempRoot, "state");
            var customStore = new LinuxAppPathsStore(
                new FakeEnvironment(
                    fakeHome,
                    new()
                    {
                        ["XDG_CONFIG_HOME"] = customCfg,
                        ["XDG_CACHE_HOME"] = customCache,
                        ["XDG_STATE_HOME"] = customState,
                    },
                    []
                )
            );
            Assert(
                customStore.SettingsFilePath == Path.Combine(customCfg, "lockscreengif", "wallpaper-settings.json"),
                "XDG_CONFIG_HOME mismatch"
            );
            Assert(
                customStore.WallpaperCacheDirectory == Path.Combine(customCache, "lockscreengif", "wallpaper-cache"),
                "XDG_CACHE_HOME mismatch"
            );
            Assert(customStore.LogDirectory == Path.Combine(customState, "lockscreengif", "logs"), "XDG_STATE_HOME mismatch");

            customStore.SaveSettings(new WallpaperPersistentSettings { LastActiveWallpaperId = "wp-linux" });
            var loaded = customStore.LoadSettings();
            Assert(loaded.LastActiveWallpaperId == "wp-linux", "Settings round-trip failed");

            Directory.CreateDirectory(customStore.WallpaperCacheDirectory);
            var oldJobDir = Path.Combine(customStore.WallpaperCacheDirectory, "job-old");
            Directory.CreateDirectory(oldJobDir);
            Directory.SetLastWriteTimeUtc(oldJobDir, DateTime.UtcNow.AddDays(-10));

            var freshFile = Path.Combine(customStore.WallpaperCacheDirectory, "fresh.mp4");
            File.WriteAllText(freshFile, "ok");

            customStore.CleanupStaleCache(TimeSpan.FromDays(3));
            Assert(!Directory.Exists(oldJobDir), "Stale job directory should be deleted");
            Assert(File.Exists(freshFile), "Fresh cache file should be kept");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
);

// 3. MpvArgumentBuilder exact array verification
RunTest(
    "MpvArgumentBuilder emits expected option arrays and socket path",
    () =>
    {
        var sock = MpvArgumentBuilder.BuildIpcSocketPath("/run/user/1000/", "42");
        Assert(sock == "/run/user/1000/lockscreengif-42.sock", $"Unexpected socket path: {sock}");
        Assert(MpvArgumentBuilder.BuildIpcSocketPath(null, "42") == "/tmp/lockscreengif-42.sock", "Fallback /tmp socket path mismatch");

        var actual = MpvArgumentBuilder.BuildDirectMpvCommand(
            sourcePathOrUrl: "/home/user/wall.mp4",
            loop: true,
            isMuted: true,
            volume: 80,
            fitMode: WallpaperFitMode.Fill,
            socketPath: sock,
            wid: "%WID"
        );

        string[] expected =
        [
            "--no-config",
            "--wid=%WID",
            "--input-ipc-server=/run/user/1000/lockscreengif-42.sock",
            "--loop-file=inf",
            "--keep-open=yes",
            "--hwdec=auto-safe",
            "--profile=fast",
            "--media-controls=no",
            "--load-scripts=no",
            "--ytdl=no",
            "--sid=no",
            "--demuxer-max-bytes=64MiB",
            "--demuxer-max-back-bytes=16MiB",
            "--no-terminal",
            "--really-quiet",
            "--no-osc",
            "--no-osd-bar",
            "--osd-level=0",
            "--no-input-default-bindings",
            "--input-vo-keyboard=no",
            "--input-cursor=no",
            "--cursor-autohide=no",
            "--panscan=1.0",
            "--no-audio",
            "--aid=no",
            "--",
            "/home/user/wall.mp4",
        ];

        Assert(
            actual.SequenceEqual(expected),
            $"Argument mismatch.\nExpected: {string.Join(" ", expected)}\nActual:   {string.Join(" ", actual)}"
        );
    }
);

// 4. MpvIpcClient over Unix domain socket
await RunTestAsync(
    "MpvIpcClient sends pause/resume/quit/get_property hwdec-current and matches request_id",
    async () =>
    {
        var sockPath = Path.Combine(Path.GetTempPath(), $"lg-mpv-{Guid.NewGuid():N}.sock");
        if (File.Exists(sockPath))
        {
            File.Delete(sockPath);
        }

        using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        server.Bind(new UnixDomainSocketEndPoint(sockPath));
        server.Listen(8);

        var receivedCommands = new List<string>();
        using var serverCts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                Socket client;
                try
                {
                    client = await server.AcceptAsync(serverCts.Token);
                }
                catch
                {
                    break;
                }

                using (client)
                using (var stream = new NetworkStream(client, ownsSocket: false))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    var line = await reader.ReadLineAsync();
                    if (line == null)
                    {
                        continue;
                    }

                    using var doc = JsonDocument.Parse(line);
                    var reqId = doc.RootElement.GetProperty("request_id").GetInt32();
                    var cmd = doc.RootElement.GetProperty("command");
                    var cmdName = cmd[0].GetString()!;
                    receivedCommands.Add(cmdName);

                    // Emit an async event first to verify request_id matching skips unrelated events
                    var noise = Encoding.UTF8.GetBytes("{\"event\":\"property-change\"}\n");
                    await stream.WriteAsync(noise);

                    object? data = cmdName == "get_property" ? "vaapi" : null;
                    var reply =
                        JsonSerializer.Serialize(
                            new
                            {
                                request_id = reqId,
                                error = "success",
                                data,
                            }
                        ) + "\n";
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(reply));
                    await stream.FlushAsync();
                }
            }
        });

        try
        {
            var client = new MpvIpcClient(sockPath, TimeSpan.FromSeconds(3));
            await client.PauseAsync();
            await client.ResumeAsync();
            var hwdec = await client.GetHwdecCurrentAsync();
            await client.QuitAsync();

            Assert(hwdec == "vaapi", $"Expected hwdec 'vaapi', got '{hwdec}'");
            Assert(receivedCommands.Count == 4, $"Expected 4 commands, got {receivedCommands.Count}");
        }
        finally
        {
            serverCts.Cancel();
            server.Dispose();
            await Task.WhenAny(serverTask, Task.Delay(500));
            if (File.Exists(sockPath))
            {
                File.Delete(sockPath);
            }
        }
    }
);

// 5 & 6. MpvPaperBackend & XwinwrapBackend + Process lifetime command construction
await RunTestAsync(
    "MpvPaperBackend and XwinwrapBackend launch per output and stop cleanly",
    async () =>
    {
        var waylandEnv = new FakeEnvironment(
            "/home/tester",
            new()
            {
                ["XDG_SESSION_TYPE"] = "wayland",
                ["XDG_CURRENT_DESKTOP"] = "Hyprland",
                ["XDG_RUNTIME_DIR"] = "/run/user/1000",
            },
            ["mpv", "mpvpaper"]
        );
        var runner = new FakeProcessRunner();
        var mpvPaper = new MpvPaperBackend(runner, waylandEnv);
        mpvPaper.SetSelectedOutputs(["DP-1", "HDMI-A-1"]);

        var item = new WallpaperItem
        {
            Id = "w1",
            Title = "Test",
            SourcePathOrUrl = "/home/tester/video.mp4",
            Type = WallpaperType.Video,
            FitMode = WallpaperFitMode.Fill,
            Volume = 0.5,
            IsMuted = false,
            PlaybackSpeed = 1.0,
            Loop = true,
        };
        await mpvPaper.StartAsync(item);
        Assert(mpvPaper.Status == WallpaperEngineStatus.Running, "MpvPaperBackend should be Running");
        Assert(runner.Started.Count == 2, $"Expected 2 mpvpaper instances, got {runner.Started.Count}");
        Assert(runner.Started[0].Info.FileName == "mpvpaper" && runner.Started[0].Info.Arguments[0] == "-o", "Unexpected mpvpaper args");
        Assert(runner.Started[0].Info.Arguments[2] == "DP-1", "First output should be DP-1");
        Assert(runner.Started[1].Info.Arguments[2] == "HDMI-A-1", "Second output should be HDMI-A-1");

        await mpvPaper.StopAsync();
        Assert(mpvPaper.Status == WallpaperEngineStatus.Stopped, "MpvPaperBackend should be Stopped");
        Assert(runner.Started.All(p => p.Killed), "All mpvpaper processes should be killed on StopAsync");

        var x11Env = new FakeEnvironment(
            "/home/tester",
            new()
            {
                ["XDG_SESSION_TYPE"] = "x11",
                ["XDG_CURRENT_DESKTOP"] = "XFCE",
                ["DISPLAY"] = ":0",
                ["XDG_RUNTIME_DIR"] = "/run/user/1000",
            },
            ["mpv", "xwinwrap"]
        );
        var x11Runner = new FakeProcessRunner();
        var xwinwrap = new XwinwrapBackend(x11Runner, x11Env);
        await xwinwrap.StartAsync(item);
        Assert(xwinwrap.Status == WallpaperEngineStatus.Running, "XwinwrapBackend should be Running");
        Assert(x11Runner.Started.Count == 1 && x11Runner.Started[0].Info.FileName == "xwinwrap", "Expected xwinwrap process");
        Assert(x11Runner.Started[0].Info.Arguments.Contains("--wid=%WID"), "Expected --wid=%WID in xwinwrap args");
        await xwinwrap.StopAsync();
        Assert(x11Runner.Started[0].Killed, "xwinwrap should be killed on StopAsync");

        // Process lifetime wrapper command check
        var wrapped = LinuxProcessLifetime.BuildLaunchCommand(
            new LinuxProcessStartInfo("mpvpaper", ["-o", "--no-config", "ALL", "v.mp4"], true, true)
        );
        Assert(
            wrapped.FileName == "setsid" && wrapped.Arguments[0] == "--wait" && wrapped.Arguments[1] == "mpvpaper",
            "Process group wrapper mismatch"
        );
    }
);

// 7. LinuxProcessStatsProvider with fake /proc directory
RunTest(
    "LinuxProcessStatsProvider walks /proc child tree and computes CPU deltas and VmRSS",
    () =>
    {
        var procRoot = Path.Combine(Path.GetTempPath(), $"lg-proc-{Guid.NewGuid():N}");
        try
        {
            void WriteProc(int pid, string comm, int ppid, ulong utime, ulong stime, long rssKb)
            {
                var dir = Path.Combine(procRoot, pid.ToString());
                Directory.CreateDirectory(dir);
                // fields: pid (comm) state ppid pgrp session tty_nr tpgid flags minflt cminflt majflt cmajflt utime stime ...
                var stat = $"{pid} ({comm}) S {ppid} 1 1 0 -1 4194304 0 0 0 0 {utime} {stime} 0 0 20 0 1 0 0 0 0";
                File.WriteAllText(Path.Combine(dir, "stat"), stat);
                File.WriteAllText(Path.Combine(dir, "status"), $"Name:\t{comm}\nPPid:\t{ppid}\nVmRSS:\t{rssKb} kB\n");
            }

            var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            WriteProc(100, "mpvpaper", 1, 100, 50, 20480); // 20 MB
            WriteProc(101, "mpv video", 100, 200, 100, 81920); // 80 MB (child with space in comm)
            WriteProc(999, "unrelated", 1, 5000, 5000, 102400);

            var reader = new ProcFsReader(procRoot, processorCount: 4);
            var stats = new LinuxProcessStatsProvider(reader, () => now);

            var first = stats.Sample(100);
            Assert(first.MemoryMegabytes == 100, $"Expected 100 MB, got {first.MemoryMegabytes}");
            Assert(first.CpuPercent == 0, $"First sample CPU should be 0, got {first.CpuPercent}");

            // Advance 2.0 seconds; add 400 ticks (= 4.0s CPU across 4 cores -> 50.0% CPU)
            now = now.AddSeconds(2);
            WriteProc(100, "mpvpaper", 1, 150, 50, 20480); // +50 ticks = 0.5s
            WriteProc(101, "mpv video", 100, 450, 200, 81920); // +350 ticks = 3.5s

            var second = stats.Sample(100);
            Assert(second.MemoryMegabytes == 100, $"Expected 100 MB, got {second.MemoryMegabytes}");
            Assert(Math.Abs(second.CpuPercent - 50.0) < 0.01, $"Expected 50.0% CPU, got {second.CpuPercent}");
        }
        finally
        {
            if (Directory.Exists(procRoot))
            {
                Directory.Delete(procRoot, recursive: true);
            }
        }
    }
);

Console.WriteLine($"All {testsRun} Linux platform tests passed.");

file sealed class FakeEnvironment(string home, Dictionary<string, string?> vars, string[] tools) : IEnvironment
{
    private readonly HashSet<string> _tools = new(tools, StringComparer.Ordinal);
    public string HomeDirectory => home;

    public string? GetEnvironmentVariable(string name) => vars.TryGetValue(name, out var val) ? val : null;

    public string? FindExecutableOnPath(string executableName) => _tools.Contains(executableName) ? $"/usr/bin/{executableName}" : null;
}

file sealed class FakeProcessRunner : IProcessRunner
{
    public List<FakeLinuxProcess> Started { get; } = [];
    private int _nextPid = 1000;

    public ILinuxProcess Start(LinuxProcessStartInfo startInfo)
    {
        var proc = new FakeLinuxProcess(_nextPid++, startInfo);
        Started.Add(proc);
        return proc;
    }
}

file sealed class FakeLinuxProcess(int id, LinuxProcessStartInfo info) : ILinuxProcess
{
    public int Id => id;
    public LinuxProcessStartInfo Info => info;
    public bool HasExited { get; private set; }
    public bool Killed { get; private set; }

    public void Kill(bool entireProcessTree = true)
    {
        Killed = true;
        HasExited = true;
    }

    public bool WaitForExit(int milliseconds) => HasExited;

    public Task WaitForExitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void Dispose() { }
}
