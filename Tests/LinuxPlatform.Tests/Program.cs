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

// 1. Table-driven LinuxDesktopEnvironmentDetector tests (including XWayland / DISPLAY-only cases)
RunTest(
    "LinuxDesktopEnvironmentDetector classifies all target desktop environments and ignores DISPLAY alone",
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
                "GNOME Wayland with XWayland DISPLAY",
                new()
                {
                    ["XDG_SESSION_TYPE"] = "wayland",
                    ["XDG_CURRENT_DESKTOP"] = "ubuntu:GNOME",
                    ["WAYLAND_DISPLAY"] = "wayland-0",
                    ["DISPLAY"] = ":0",
                },
                ["mpv", "mpvpaper", "xwinwrap"],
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
                "KDE Plasma 6 Wayland with XWayland DISPLAY",
                new()
                {
                    ["XDG_SESSION_TYPE"] = "wayland",
                    ["XDG_CURRENT_DESKTOP"] = "KDE",
                    ["WAYLAND_DISPLAY"] = "wayland-0",
                    ["DISPLAY"] = ":0",
                },
                ["mpv", "mpvpaper", "xwinwrap"],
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
                "DISPLAY alone without XDG_SESSION_TYPE",
                new() { ["DISPLAY"] = ":0", ["XDG_CURRENT_DESKTOP"] = "XFCE" },
                ["mpv", "xwinwrap"],
                DesktopSupportLevel.Unsupported,
                LinuxBackendKind.Unsupported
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

            customStore.SaveSettingsAsync(new WallpaperPersistentSettings { LastActiveWallpaperId = "wp-linux" }).GetAwaiter().GetResult();
            var loaded = customStore.LoadSettingsAsync().GetAwaiter().GetResult();
            Assert(loaded.LastActiveWallpaperId == "wp-linux", "Settings round-trip failed");
            Assert(!File.Exists(customStore.SettingsFilePath + ".tmp"), "Atomic save should not leave .tmp file behind");

            // Simulate interrupted mid-write .tmp file: original settings must remain intact
            File.WriteAllText(customStore.SettingsFilePath + ".tmp", "{truncated");
            var stillIntact = customStore.LoadSettingsAsync().GetAwaiter().GetResult();
            Assert(stillIntact.LastActiveWallpaperId == "wp-linux", "Original settings must remain intact if .tmp is incomplete");

            // Corrupt settings file: LoadSettingsAsync must return defaults without throwing
            File.WriteAllText(customStore.SettingsFilePath, "{corrupt json!!!");
            var corruptFallback = customStore.LoadSettingsAsync().GetAwaiter().GetResult();
            Assert(corruptFallback.LastActiveWallpaperId == null, "Corrupt settings should fall back to defaults");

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

// 3. MpvArgumentBuilder allowlist, Windows-only exclusion, and < 100-byte socket path
RunTest(
    "MpvArgumentBuilder emits allowlisted Linux options and <100-byte socket paths",
    () =>
    {
        var sock = MpvArgumentBuilder.BuildIpcSocketPath("/run/user/1000/", "42", uid: 1000);
        Assert(sock == "/run/user/1000/lockscreengif-42.sock", $"Unexpected socket path: {sock}");

        var fallbackSock = MpvArgumentBuilder.BuildIpcSocketPath(null, "42", uid: 1001);
        Assert(fallbackSock == "/tmp/lockscreengif-1001/lockscreengif-42.sock", $"Unexpected fallback socket path: {fallbackSock}");

        var longRuntimeDir = "/run/user/1000/" + new string('a', 120);
        var shortenedSock = MpvArgumentBuilder.BuildIpcSocketPath(longRuntimeDir, "very-long-instance-id", uid: 1000);
        Assert(
            Encoding.UTF8.GetByteCount(shortenedSock) <= MpvArgumentBuilder.MaxSocketPathBytes,
            $"Socket path exceeded 99 bytes: {shortenedSock}"
        );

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
            "--aid=no",
            "--",
            "/home/user/wall.mp4",
        ];

        Assert(
            actual.SequenceEqual(expected),
            $"Argument mismatch.\nExpected: {string.Join(" ", expected)}\nActual:   {string.Join(" ", actual)}"
        );

        string[] allowlistedPrefixes =
        [
            "--no-config",
            "--wid=",
            "--input-ipc-server=",
            "--loop-file=",
            "--keep-open=yes",
            "--hwdec=auto-safe",
            "--profile=fast",
            "--load-scripts=no",
            "--ytdl=no",
            "--sid=no",
            "--demuxer-max-bytes=",
            "--demuxer-max-back-bytes=",
            "--no-terminal",
            "--really-quiet",
            "--no-osc",
            "--no-osd-bar",
            "--osd-level=0",
            "--no-input-default-bindings",
            "--input-vo-keyboard=no",
            "--input-cursor=no",
            "--cursor-autohide=no",
            "--panscan=",
            "--aid=no",
            "--volume=",
            "--",
        ];

        foreach (var opt in MpvArgumentBuilder.BuildOptions(true, true, 50, WallpaperFitMode.Fill, sock, "%WID"))
        {
            Assert(allowlistedPrefixes.Any(p => opt.StartsWith(p, StringComparison.Ordinal)), $"Non-allowlisted mpv option emitted: {opt}");
            Assert(!opt.Contains("media-controls", StringComparison.Ordinal), $"Windows-only option slipped in: {opt}");
            Assert(!opt.Contains("d3d11", StringComparison.Ordinal), $"Windows-only option slipped in: {opt}");
            Assert(!opt.Contains("gpu-api", StringComparison.Ordinal), $"Windows-only option slipped in: {opt}");
            Assert(!opt.Contains("no-audio", StringComparison.Ordinal), $"--no-audio should not be used: {opt}");
        }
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

// 5 & 6. MpvPaperBackend, XwinwrapBackend, setpriv --pdeathsig wrapper, pidfile & stale cleanup
await RunTestAsync(
    "MpvPaperBackend, XwinwrapBackend, setpriv wrapper, and pidfile stale cleanup work cleanly",
    async () =>
    {
        var fakeRuntimeDir = Path.Combine(Path.GetTempPath(), $"lg-runtime-{Guid.NewGuid():N}");
        try
        {
            var waylandEnv = new FakeEnvironment(
                "/home/tester",
                new()
                {
                    ["XDG_SESSION_TYPE"] = "wayland",
                    ["XDG_CURRENT_DESKTOP"] = "Hyprland",
                    ["XDG_RUNTIME_DIR"] = fakeRuntimeDir,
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
            Assert(
                runner.Started[0].Info.FileName == "mpvpaper" && runner.Started[0].Info.Arguments[0] == "-o",
                "Unexpected mpvpaper args"
            );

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
                    ["XDG_RUNTIME_DIR"] = fakeRuntimeDir,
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
        }
        finally
        {
            if (Directory.Exists(fakeRuntimeDir))
            {
                Directory.Delete(fakeRuntimeDir, recursive: true);
            }
        }

        // Process lifetime wrapper command check (setpriv outside AND inside setsid --wait)
        var wrapped = LinuxProcessLifetime.BuildLaunchCommand(
            new LinuxProcessStartInfo("mpvpaper", ["-o", "--no-config", "ALL", "v.mp4"], true, true),
            useSetpriv: true,
            useSetsid: true
        );
        string[] expectedWrapped =
        [
            "setpriv",
            "--pdeathsig",
            "TERM",
            "setsid",
            "--wait",
            "setpriv",
            "--pdeathsig",
            "TERM",
            "mpvpaper",
            "-o",
            "--no-config",
            "ALL",
            "v.mp4",
        ];
        string[] actualWrapped = [wrapped.FileName, .. wrapped.Arguments];
        Assert(actualWrapped.SequenceEqual(expectedWrapped), $"Unexpected setpriv wrapper: {string.Join(" ", actualWrapped)}");

        // Fallback when setpriv is missing
        var fallbackWrapped = LinuxProcessLifetime.BuildLaunchCommand(
            new LinuxProcessStartInfo("mpvpaper", ["ALL", "v.mp4"], true, true),
            useSetpriv: false,
            useSetsid: true
        );
        Assert(
            fallbackWrapped.FileName == "setsid" && fallbackWrapped.Arguments.SequenceEqual(["--wait", "mpvpaper", "ALL", "v.mp4"]),
            "Fallback without setpriv should still use setsid --wait"
        );

        // Pidfile + /proc cmdline marker stale cleanup check against fake /proc
        var tempDir = Path.Combine(Path.GetTempPath(), $"lg-pids-{Guid.NewGuid():N}");
        var pidsDir = Path.Combine(tempDir, "pids");
        var procRoot = Path.Combine(tempDir, "proc");
        try
        {
            Directory.CreateDirectory(Path.Combine(procRoot, "501"));
            File.WriteAllText(Path.Combine(procRoot, "501", "comm"), "mpvpaper\n");
            Directory.CreateDirectory(Path.Combine(procRoot, "502"));
            File.WriteAllText(Path.Combine(procRoot, "502", "comm"), "bash\n");
            File.WriteAllText(Path.Combine(procRoot, "502", "cmdline"), "bash\0-i\0");

            // Matching mpv with our marker (no pidfile!)
            Directory.CreateDirectory(Path.Combine(procRoot, "601"));
            File.WriteAllText(Path.Combine(procRoot, "601", "comm"), "mpv\n");
            File.WriteAllText(
                Path.Combine(procRoot, "601", "cmdline"),
                "mpv\0--no-config\0--input-ipc-server=/run/user/1000/lockscreengif-42.sock\0"
            );

            // Unrelated mpv without our marker (must NOT be killed)
            Directory.CreateDirectory(Path.Combine(procRoot, "602"));
            File.WriteAllText(Path.Combine(procRoot, "602", "comm"), "mpv\n");
            File.WriteAllText(Path.Combine(procRoot, "602", "cmdline"), "mpv\0/home/user/movie.mp4\0");

            LinuxProcessLifetime.WritePidFile(pidsDir, 501, "mpvpaper");
            LinuxProcessLifetime.WritePidFile(pidsDir, 502, "mpvpaper"); // PID reused by bash
            LinuxProcessLifetime.WritePidFile(pidsDir, 503, "xwinwrap"); // already dead

            var termPids = new List<int>();
            var forcePids = new List<int>();
            var cleaned = LinuxProcessLifetime.CleanupStaleProcesses(
                pidsDir,
                new ProcFsReader(procRoot),
                runtimeMarker: "--input-ipc-server=/run/user/1000/lockscreengif-",
                terminateProcess: pid =>
                {
                    termPids.Add(pid);
                    // Simulate PID 501 exiting on SIGTERM, while PID 601 ignores SIGTERM and needs SIGKILL
                    if (pid == 501)
                    {
                        Directory.Delete(Path.Combine(procRoot, "501"), recursive: true);
                    }
                },
                forceKillProcess: pid => forcePids.Add(pid),
                sigkillGrace: TimeSpan.FromMilliseconds(100)
            );

            Assert(
                cleaned == 2 && termPids.OrderBy(x => x).SequenceEqual([501, 601]),
                $"Expected SIGTERM on [501, 601] (not 502/602), got [{string.Join(",", termPids)}]"
            );
            Assert(forcePids.SequenceEqual([601]), $"Expected SIGKILL fallback on 601, got [{string.Join(",", forcePids)}]");
            Assert(Directory.GetFiles(pidsDir, "*.pid").Length == 0, "All stale pidfiles should be removed");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
);

// 7. LinuxProcessStatsProvider with fake /proc and non-default _SC_CLK_TCK (250)
RunTest(
    "LinuxProcessStatsProvider walks /proc child tree and uses injected ClockTicksPerSecond (250)",
    () =>
    {
        var procRoot = Path.Combine(Path.GetTempPath(), $"lg-proc-{Guid.NewGuid():N}");
        try
        {
            void WriteProc(int pid, string comm, int ppid, ulong utime, ulong stime, long rssKb)
            {
                var dir = Path.Combine(procRoot, pid.ToString());
                Directory.CreateDirectory(dir);
                var stat = $"{pid} ({comm}) S {ppid} 1 1 0 -1 4194304 0 0 0 0 {utime} {stime} 0 0 20 0 1 0 0 0 0";
                File.WriteAllText(Path.Combine(dir, "stat"), stat);
                File.WriteAllText(Path.Combine(dir, "status"), $"Name:\t{comm}\nPPid:\t{ppid}\nVmRSS:\t{rssKb} kB\n");
            }

            var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            WriteProc(100, "mpvpaper", 1, 100, 50, 20480); // 20 MB
            WriteProc(101, "mpv video", 100, 200, 100, 81920); // 80 MB
            WriteProc(999, "unrelated", 1, 5000, 5000, 102400);

            // Non-default tick rate: 250 ticks/sec
            var reader = new ProcFsReader(procRoot, processorCount: 4, clockTicksPerSecond: 250);
            var stats = new LinuxProcessStatsProvider(reader, () => now);

            var first = stats.Sample(100);
            Assert(first.MemoryMegabytes == 100, $"Expected 100 MB, got {first.MemoryMegabytes}");
            Assert(first.CpuPercent == 0, $"First sample CPU should be 0, got {first.CpuPercent}");

            // Advance 2.0 seconds; add 500 ticks (= 2.0s CPU at 250 Hz across 4 cores -> 25.0% CPU)
            now = now.AddSeconds(2);
            WriteProc(100, "mpvpaper", 1, 200, 50, 20480); // +100 ticks
            WriteProc(101, "mpv video", 100, 500, 200, 81920); // +400 ticks

            var second = stats.Sample(100);
            Assert(second.MemoryMegabytes == 100, $"Expected 100 MB, got {second.MemoryMegabytes}");
            Assert(Math.Abs(second.CpuPercent - 25.0) < 0.01, $"Expected 25.0% CPU at 250Hz, got {second.CpuPercent}");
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

// 8. LinuxCoverageDetector & GitHubUpdateCheckerService version comparison
RunTest(
    "LinuxCoverageDetector reports support per compositor and GitHubUpdateCheckerService compares versions",
    () =>
    {
        var hyprEnv = new FakeEnvironment(
            "/home/tester",
            new() { ["XDG_SESSION_TYPE"] = "wayland", ["XDG_CURRENT_DESKTOP"] = "Hyprland" },
            ["mpv", "mpvpaper", "hyprctl"]
        );
        Assert(new LinuxCoverageDetector(hyprEnv).IsSupported, "Hyprland with hyprctl should support coverage");

        var niriEnv = new FakeEnvironment(
            "/home/tester",
            new() { ["XDG_SESSION_TYPE"] = "wayland", ["XDG_CURRENT_DESKTOP"] = "niri" },
            ["mpv", "mpvpaper"]
        );
        Assert(!new LinuxCoverageDetector(niriEnv).IsSupported, "niri should report coverage off/unsupported");

        Assert(GitHubUpdateCheckerService.IsNewerVersion("3.0.58", "v3.0.59"), "3.0.59 should be newer than 3.0.58");
        Assert(!GitHubUpdateCheckerService.IsNewerVersion("3.0.58", "v3.0.58"), "3.0.58 should not be newer than 3.0.58");
        Assert(!GitHubUpdateCheckerService.IsNewerVersion("3.0.58", "v3.0.57"), "3.0.57 should not be newer than 3.0.58");
    }
);

Console.WriteLine($"All {testsRun} Linux platform tests passed.");

file sealed class FakeEnvironment(string home, Dictionary<string, string?> vars, string[] tools) : IEnvironment
{
    private readonly HashSet<string> _tools = new(tools, StringComparer.Ordinal);
    public uint UserId => 1000;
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
