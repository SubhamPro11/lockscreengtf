using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LockscreenGif.Platform.Linux.Abstractions;

public sealed record LinuxProcessStartInfo(
    string FileName,
    IReadOnlyList<string> Arguments,
    bool CreateProcessGroup = true,
    bool KillOnParentDeath = true
);

public interface ILinuxProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    void Kill(bool entireProcessTree = true);
    bool WaitForExit(int milliseconds);
    Task WaitForExitAsync(CancellationToken cancellationToken = default);
}

public interface IProcessRunner
{
    ILinuxProcess Start(LinuxProcessStartInfo startInfo);
}

public interface IEnvironment
{
    string? GetEnvironmentVariable(string name);
    string HomeDirectory { get; }
    string? FindExecutableOnPath(string executableName);
}

public interface IProcFs
{
    string ProcRoot { get; }
    int ProcessorCount { get; }
    IEnumerable<int> EnumeratePids();
    string? ReadStat(int pid);
    string? ReadStatus(int pid);
}
