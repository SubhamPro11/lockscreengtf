using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Platform.Linux.Abstractions;

namespace LockscreenGif.Platform.Linux.Services;

public sealed class SystemEnvironment : IEnvironment
{
    [DllImport("libc")]
    private static extern uint geteuid();

    public uint UserId => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() ? geteuid() : 1000u;

    public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public string HomeDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string? FindExecutableOnPath(string executableName)
    {
        var pathEnv = GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, executableName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}

public static class LinuxProcessLifetime
{
    private const int SIGTERM = 15;
    private const int SIGKILL = 9;
    private static readonly HashSet<string> WallpaperComms = new(StringComparer.Ordinal) { "mpv", "mpvpaper", "xwinwrap" };

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    public static string DescribeProtection(IEnvironment env)
    {
        var hasSetpriv = env.FindExecutableOnPath("setpriv") != null;
        var hasSetsid = env.FindExecutableOnPath("setsid") != null;

        return (hasSetpriv, hasSetsid) switch
        {
            (true, true) => "Full (setpriv --pdeathsig TERM on wrapper + child, setsid process group, pidfile + /proc marker scan)",
            (false, true) => "Degraded (setsid process group + pidfile + /proc marker scan; setpriv not found)",
            (true, false) => "Partial (setpriv --pdeathsig TERM + pidfile + /proc marker scan; setsid not found)",
            (false, false) => "FallbackOnly (pidfile + /proc marker scan only; setpriv and setsid not found)",
        };
    }

    /// <summary>
    /// Builds the command and arguments used to launch a child process with process-group isolation
    /// and parent-death termination.
    /// Because fork() clears PR_SET_PDEATHSIG (man prctl) and `setsid --wait` forks (man setsid),
    /// `setpriv --pdeathsig TERM` is applied both outside `setsid --wait` (to protect setsid)
    /// and inside `setsid --wait` (to protect the real child after setsid's fork).
    /// </summary>
    public static (string FileName, IReadOnlyList<string> Arguments) BuildLaunchCommand(
        LinuxProcessStartInfo info,
        bool useSetpriv = true,
        bool useSetsid = true
    )
    {
        var cmd = info.FileName;
        var args = new List<string>(info.Arguments);

        if (info.KillOnParentDeath && useSetpriv)
        {
            args.Insert(0, cmd);
            args.Insert(0, "TERM");
            args.Insert(0, "--pdeathsig");
            cmd = "setpriv";
        }

        if (info.CreateProcessGroup && useSetsid)
        {
            args.Insert(0, cmd);
            args.Insert(0, "--wait");
            cmd = "setsid";

            if (info.KillOnParentDeath && useSetpriv)
            {
                args.Insert(0, cmd);
                args.Insert(0, "TERM");
                args.Insert(0, "--pdeathsig");
                cmd = "setpriv";
            }
        }

        return (cmd, args);
    }

    public static void WritePidFile(string pidsDirectory, int pid, string expectedComm)
    {
        Directory.CreateDirectory(pidsDirectory);
        var path = Path.Combine(pidsDirectory, $"{pid.ToString(CultureInfo.InvariantCulture)}.pid");
        File.WriteAllText(path, expectedComm.Trim());
    }

    public static void RemovePidFile(string pidsDirectory, int pid)
    {
        var path = Path.Combine(pidsDirectory, $"{pid.ToString(CultureInfo.InvariantCulture)}.pid");
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch { }
    }

    public static IReadOnlyList<(int Pid, string Comm)> FindRunningMarkedProcesses(IProcFs procFs, string runtimeMarker)
    {
        var matches = new List<(int Pid, string Comm)>();
        if (string.IsNullOrWhiteSpace(runtimeMarker))
        {
            return matches;
        }

        foreach (var pid in procFs.EnumeratePids())
        {
            var comm = procFs.ReadComm(pid)?.Trim();
            if (string.IsNullOrEmpty(comm) || !WallpaperComms.Contains(comm))
            {
                continue;
            }

            var cmdline = procFs.ReadCmdline(pid);
            if (cmdline != null && cmdline.Contains(runtimeMarker, StringComparison.Ordinal))
            {
                matches.Add((pid, comm));
            }
        }

        return matches;
    }

    public static int CleanupStaleProcesses(
        string pidsDirectory,
        IProcFs procFs,
        string? runtimeMarker = null,
        Action<int>? terminateProcess = null,
        Action<int>? forceKillProcess = null,
        TimeSpan? sigkillGrace = null
    )
    {
        var term = terminateProcess ?? DefaultTerminateByPid;
        var force = forceKillProcess ?? DefaultForceKillByPid;
        var grace = sigkillGrace ?? TimeSpan.FromSeconds(2);
        var terminatedPids = new HashSet<int>();

        if (Directory.Exists(pidsDirectory))
        {
            foreach (var file in Directory.EnumerateFiles(pidsDirectory, "*.pid"))
            {
                try
                {
                    var stem = Path.GetFileNameWithoutExtension(file);
                    if (int.TryParse(stem, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) && pid > 0)
                    {
                        var expectedComm = File.ReadAllText(file).Trim();
                        var actualComm = procFs.ReadComm(pid)?.Trim();
                        if (!string.IsNullOrEmpty(expectedComm) && string.Equals(expectedComm, actualComm, StringComparison.Ordinal))
                        {
                            term(pid);
                            terminatedPids.Add(pid);
                        }
                    }
                }
                catch { }
                finally
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch { }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(runtimeMarker))
        {
            foreach (var (pid, _) in FindRunningMarkedProcesses(procFs, runtimeMarker))
            {
                if (terminatedPids.Add(pid))
                {
                    try
                    {
                        term(pid);
                    }
                    catch { }
                }
            }
        }

        if (terminatedPids.Count > 0)
        {
            var deadline = DateTime.UtcNow + grace;
            while (DateTime.UtcNow < deadline)
            {
                var anyAlive = false;
                foreach (var pid in terminatedPids)
                {
                    if (procFs.ReadComm(pid) != null)
                    {
                        anyAlive = true;
                        break;
                    }
                }
                if (!anyAlive)
                {
                    break;
                }
                Thread.Sleep(50);
            }

            foreach (var pid in terminatedPids)
            {
                if (procFs.ReadComm(pid) != null)
                {
                    try
                    {
                        force(pid);
                    }
                    catch { }
                }
            }
        }

        return terminatedPids.Count;
    }

    private static void DefaultTerminateByPid(int pid)
    {
        if (OperatingSystem.IsLinux())
        {
            _ = kill(pid, SIGTERM);
            return;
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.Kill(entireProcessTree: true);
        }
        catch { }
    }

    private static void DefaultForceKillByPid(int pid)
    {
        if (OperatingSystem.IsLinux())
        {
            _ = kill(pid, SIGKILL);
            return;
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.Kill(entireProcessTree: true);
        }
        catch { }
    }
}

/// <summary>
/// Launches child processes from a single long-lived dedicated thread so kernel PR_SET_PDEATHSIG
/// (via setpriv --pdeathsig TERM) remains bound to a thread that outlives the launch call.
/// </summary>
public sealed class LinuxProcessRunner : IProcessRunner, IDisposable
{
    private readonly IEnvironment _env;
    private readonly BlockingCollection<(LinuxProcessStartInfo Info, TaskCompletionSource<ILinuxProcess> Tcs)> _queue = new();
    private readonly Thread _launcherThread;
    private bool _disposed;

    public LinuxProcessRunner(IEnvironment? env = null)
    {
        _env = env ?? new SystemEnvironment();
        _launcherThread = new Thread(LauncherLoop) { IsBackground = true, Name = "LockscreenGif.LinuxProcessLauncher" };
        _launcherThread.Start();
    }

    public ILinuxProcess Start(LinuxProcessStartInfo startInfo)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var tcs = new TaskCompletionSource<ILinuxProcess>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add((startInfo, tcs));
        return tcs.Task.GetAwaiter().GetResult();
    }

    private void LauncherLoop()
    {
        var hasSetpriv = _env.FindExecutableOnPath("setpriv") != null;
        var hasSetsid = _env.FindExecutableOnPath("setsid") != null;

        foreach (var (info, tcs) in _queue.GetConsumingEnumerable())
        {
            try
            {
                var (fileName, arguments) = LinuxProcessLifetime.BuildLaunchCommand(info, useSetpriv: hasSetpriv, useSetsid: hasSetsid);
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                foreach (var arg in arguments)
                {
                    psi.ArgumentList.Add(arg);
                }

                var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start process '{fileName}'.");
                tcs.SetResult(new ProcessAdapter(proc));
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _queue.CompleteAdding();
        }
    }

    private sealed class ProcessAdapter(Process process) : ILinuxProcess
    {
        public int Id => process.Id;
        public bool HasExited => process.HasExited;

        public void Kill(bool entireProcessTree = true) => process.Kill(entireProcessTree);

        public bool WaitForExit(int milliseconds) => process.WaitForExit(milliseconds);

        public Task WaitForExitAsync(CancellationToken cancellationToken = default) => process.WaitForExitAsync(cancellationToken);

        public void Dispose() => process.Dispose();
    }
}
