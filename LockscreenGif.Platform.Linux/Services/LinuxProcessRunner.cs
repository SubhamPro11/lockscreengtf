using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Platform.Linux.Abstractions;

namespace LockscreenGif.Platform.Linux.Services;

public sealed class SystemEnvironment : IEnvironment
{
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
    private const int PR_SET_PDEATHSIG = 1;
    private const int SIGTERM = 15;

    [DllImport("libc", SetLastError = true)]
    private static extern int prctl(int option, nint arg2, nint arg3, nint arg4, nint arg5);

    [DllImport("libc", SetLastError = true)]
    private static extern int setpgid(int pid, int pgid);

    /// <summary>
    /// Builds the command and arguments used to launch a child in its own process group.
    /// On Linux, setsid/setpgid isolates the child process group while PR_SET_PDEATHSIG(SIGTERM)
    /// and fallback Kill(entireProcessTree: true) ensure no orphan mpv/mpvpaper/xwinwrap processes remain.
    /// </summary>
    public static (string FileName, IReadOnlyList<string> Arguments) BuildLaunchCommand(LinuxProcessStartInfo info)
    {
        if (info.CreateProcessGroup)
        {
            var args = new List<string>(info.Arguments.Count + 2) { "--wait", info.FileName };
            args.AddRange(info.Arguments);
            return ("setsid", args);
        }

        return (info.FileName, info.Arguments);
    }

    public static void ConfigureCurrentChildProcessGroupAndParentDeathSignal()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            _ = setpgid(0, 0);
            _ = prctl(PR_SET_PDEATHSIG, SIGTERM, 0, 0, 0);
        }
        catch
        {
            // Fallback: parent tracks spawned PIDs and calls Process.Kill(entireProcessTree: true) on stop/exit.
        }
    }
}

public sealed class LinuxProcessRunner : IProcessRunner
{
    public ILinuxProcess Start(LinuxProcessStartInfo startInfo)
    {
        var (fileName, arguments) = LinuxProcessLifetime.BuildLaunchCommand(startInfo);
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
        return new ProcessAdapter(proc);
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
