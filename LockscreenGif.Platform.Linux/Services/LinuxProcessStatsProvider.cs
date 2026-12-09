using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Platform.Linux.Abstractions;

namespace LockscreenGif.Platform.Linux.Services;

public sealed class ProcFsReader : IProcFs
{
    private const int _SC_CLK_TCK = 2;

    [DllImport("libc")]
    private static extern long sysconf(int name);

    public string ProcRoot { get; }
    public int ProcessorCount { get; }
    public long ClockTicksPerSecond { get; }

    public ProcFsReader(string procRoot = "/proc", int? processorCount = null, long? clockTicksPerSecond = null)
    {
        ProcRoot = procRoot;
        ProcessorCount = processorCount ?? Environment.ProcessorCount;
        ClockTicksPerSecond = clockTicksPerSecond ?? DetectClockTicksPerSecond();
    }

    private static long DetectClockTicksPerSecond()
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                var ticks = sysconf(_SC_CLK_TCK);
                if (ticks > 0)
                {
                    return ticks;
                }
            }
            catch { }
        }

        return 100;
    }

    public IEnumerable<int> EnumeratePids()
    {
        if (!Directory.Exists(ProcRoot))
        {
            yield break;
        }

        foreach (var dir in Directory.EnumerateDirectories(ProcRoot))
        {
            var name = Path.GetFileName(dir);
            if (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) && pid > 0)
            {
                yield return pid;
            }
        }
    }

    public string? ReadStat(int pid)
    {
        var path = Path.Combine(ProcRoot, pid.ToString(CultureInfo.InvariantCulture), "stat");
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public string? ReadStatus(int pid)
    {
        var path = Path.Combine(ProcRoot, pid.ToString(CultureInfo.InvariantCulture), "status");
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public string? ReadComm(int pid)
    {
        var path = Path.Combine(ProcRoot, pid.ToString(CultureInfo.InvariantCulture), "comm");
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }

    public string? ReadCmdline(int pid)
    {
        var path = Path.Combine(ProcRoot, pid.ToString(CultureInfo.InvariantCulture), "cmdline");
        return File.Exists(path) ? File.ReadAllText(path).Replace('\0', ' ').Trim() : null;
    }
}

public sealed class LinuxProcessStatsProvider : IProcessStatsProvider
{
    private readonly IProcFs _procFs;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<int, double> _prevCpuSeconds = [];
    private DateTimeOffset _prevSampleTime = DateTimeOffset.MinValue;
    private readonly object _lock = new();

    public LinuxProcessStatsProvider(IProcFs procFs, Func<DateTimeOffset>? clock = null)
    {
        _procFs = procFs;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public WallpaperResourceUsage Sample(int rootPid)
    {
        if (rootPid <= 0)
        {
            return new WallpaperResourceUsage(0, 0, "Linux /proc", GpuPercent: null);
        }

        var ticksPerSecond = _procFs.ClockTicksPerSecond > 0 ? (double)_procFs.ClockTicksPerSecond : 100.0;
        var treePids = CollectProcessTree(rootPid);
        var now = _clock();

        lock (_lock)
        {
            var elapsedSec = _prevSampleTime == DateTimeOffset.MinValue ? 0.0 : (now - _prevSampleTime).TotalSeconds;
            var nextCpuSeconds = new Dictionary<int, double>();
            double totalCpuDeltaSec = 0;
            long totalRssKb = 0;

            foreach (var pid in treePids)
            {
                var stat = _procFs.ReadStat(pid);
                if (stat != null && TryParseStat(stat, ticksPerSecond, out _, out var cpuSeconds))
                {
                    nextCpuSeconds[pid] = cpuSeconds;
                    if (_prevCpuSeconds.TryGetValue(pid, out var prevCpu) && elapsedSec > 0.05)
                    {
                        var delta = cpuSeconds - prevCpu;
                        if (delta > 0)
                        {
                            totalCpuDeltaSec += delta;
                        }
                    }
                }

                var status = _procFs.ReadStatus(pid);
                if (status != null)
                {
                    totalRssKb += ParseVmRssKb(status);
                }
            }

            _prevCpuSeconds.Clear();
            foreach (var kv in nextCpuSeconds)
            {
                _prevCpuSeconds[kv.Key] = kv.Value;
            }
            _prevSampleTime = now;

            double cpuPercent = 0;
            if (elapsedSec > 0.05)
            {
                var cores = Math.Max(1, _procFs.ProcessorCount);
                cpuPercent = Math.Clamp((totalCpuDeltaSec / (elapsedSec * cores)) * 100.0, 0.0, 100.0);
            }

            return new WallpaperResourceUsage(Math.Round(cpuPercent, 1), totalRssKb / 1024, "Linux /proc", GpuPercent: null);
        }
    }

    private HashSet<int> CollectProcessTree(int rootPid)
    {
        var childrenByParent = new Dictionary<int, List<int>>();
        var ticksPerSecond = _procFs.ClockTicksPerSecond > 0 ? (double)_procFs.ClockTicksPerSecond : 100.0;
        foreach (var pid in _procFs.EnumeratePids())
        {
            var stat = _procFs.ReadStat(pid);
            if (stat != null && TryParseStat(stat, ticksPerSecond, out var ppid, out _))
            {
                if (!childrenByParent.TryGetValue(ppid, out var list))
                {
                    list = [];
                    childrenByParent[ppid] = list;
                }
                list.Add(pid);
            }
        }

        var result = new HashSet<int> { rootPid };
        var queue = new Queue<int>();
        queue.Enqueue(rootPid);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (childrenByParent.TryGetValue(current, out var children))
            {
                foreach (var child in children)
                {
                    if (result.Add(child))
                    {
                        queue.Enqueue(child);
                    }
                }
            }
        }

        return result;
    }

    internal static bool TryParseStat(string statLine, double clockTicksPerSecond, out int ppid, out double cpuSeconds)
    {
        ppid = 0;
        cpuSeconds = 0;

        var rparen = statLine.LastIndexOf(')');
        if (rparen < 0 || rparen + 2 >= statLine.Length)
        {
            return false;
        }

        var tail = statLine[(rparen + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tail.Length < 13)
        {
            return false;
        }

        if (!int.TryParse(tail[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ppid))
        {
            return false;
        }

        if (
            !ulong.TryParse(tail[11], NumberStyles.Integer, CultureInfo.InvariantCulture, out var utime)
            || !ulong.TryParse(tail[12], NumberStyles.Integer, CultureInfo.InvariantCulture, out var stime)
        )
        {
            return false;
        }

        cpuSeconds = (utime + stime) / clockTicksPerSecond;
        return true;
    }

    internal static long ParseVmRssKb(string statusText)
    {
        using var reader = new StringReader(statusText);
        while (reader.ReadLine() is string line)
        {
            if (line.StartsWith("VmRSS:", StringComparison.Ordinal))
            {
                var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb))
                {
                    return kb;
                }
            }
        }

        return 0;
    }
}
