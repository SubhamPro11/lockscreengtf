using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Performance;

internal readonly record struct ProcessTreeSnapshot(double CpuPercent, long MemoryMegabytes, double? GpuPercent);

/// <summary>
/// Samples CPU %, Working Set (MB), and Windows "GPU Engine" Utilization Percentage
/// across a root PID and all its descendant child processes (e.g. WallpaperPlayer -> mpv.exe / WebView2).
/// </summary>
internal sealed class ProcessTreeMonitor : IDisposable
{
    private readonly object _lock = new();
    private readonly Dictionary<int, TimeSpan> _lastCpuTimes = new();
    private int _rootPid;
    private long _lastTimestamp;
    private nint _pdhQuery;
    private bool _pdhFailed;
    private bool _disposed;
    private readonly List<nint> _cachedCounters = [];
    private HashSet<int> _cachedPids = [];
    private DateTime _lastExpandUtc = DateTime.MinValue;
    private bool _hasPrimedQuery;

    public ProcessTreeMonitor(int rootPid = 0)
    {
        _rootPid = rootPid;
        _lastTimestamp = Stopwatch.GetTimestamp();
    }

    public void SetRootPid(int rootPid)
    {
        lock (_lock)
        {
            if (_rootPid != rootPid)
            {
                _rootPid = rootPid;
                _lastCpuTimes.Clear();
                _lastTimestamp = Stopwatch.GetTimestamp();
            }
        }
    }

    public ProcessTreeSnapshot Sample()
    {
        lock (_lock)
        {
            if (_disposed || _rootPid <= 0)
            {
                return new ProcessTreeSnapshot(0, 0, null);
            }

            var pids = GetProcessTreePids(_rootPid);
            if (pids.Count == 0)
            {
                _lastCpuTimes.Clear();
                return new ProcessTreeSnapshot(0, 0, null);
            }

            var nowTs = Stopwatch.GetTimestamp();
            var elapsedSec = (double)(nowTs - _lastTimestamp) / Stopwatch.Frequency;
            _lastTimestamp = nowTs;

            long totalWorkingSet = 0;
            double totalCpuDeltaSec = 0;
            var nextCpuTimes = new Dictionary<int, TimeSpan>(pids.Count);

            foreach (var pid in pids)
            {
                try
                {
                    using var proc = Process.GetProcessById(pid);
                    totalWorkingSet += proc.WorkingSet64;
                    var cpuTime = proc.TotalProcessorTime;
                    nextCpuTimes[pid] = cpuTime;

                    if (_lastCpuTimes.TryGetValue(pid, out var prevCpu))
                    {
                        var delta = (cpuTime - prevCpu).TotalSeconds;
                        if (delta > 0)
                        {
                            totalCpuDeltaSec += delta;
                        }
                    }
                }
                catch { }
            }

            _lastCpuTimes.Clear();
            foreach (var kvp in nextCpuTimes)
            {
                _lastCpuTimes[kvp.Key] = kvp.Value;
            }

            double cpuPercent = 0;
            if (elapsedSec > 0.05)
            {
                cpuPercent = Math.Clamp((totalCpuDeltaSec / (elapsedSec * Environment.ProcessorCount)) * 100.0, 0.0, 100.0);
            }

            var memMb = totalWorkingSet / (1024 * 1024);
            var gpuPercent = SampleGpuUtilization(pids);
            return new ProcessTreeSnapshot(Math.Round(cpuPercent, 1), memMb, gpuPercent);
        }
    }

    private double? SampleGpuUtilization(HashSet<int> pids)
    {
        if (_pdhFailed || pids.Count == 0)
        {
            return null;
        }

        try
        {
            if (_pdhQuery == 0 && PdhOpenQuery(null, 0, out _pdhQuery) != 0)
            {
                _pdhFailed = true;
                return null;
            }

            var pidsChanged = !_cachedPids.SetEquals(pids);
            var stale = (DateTime.UtcNow - _lastExpandUtc).TotalSeconds >= 30.0;
            if (pidsChanged || stale)
            {
                ClearCachedCounters();
                _cachedPids = [.. pids];
                _lastExpandUtc = DateTime.UtcNow;
                _hasPrimedQuery = false;

                uint bufLen = 0;
                var status = PdhExpandWildCardPathW(null, @"\GPU Engine(*)\Utilization Percentage", null, ref bufLen, 0);
                if (
                    bufLen > 0
                    && (
                        status == 0 || unchecked((uint)status) == 0x800007D2 /* PDH_MORE_DATA */
                    )
                )
                {
                    var buf = new char[bufLen];
                    if (PdhExpandWildCardPathW(null, @"\GPU Engine(*)\Utilization Percentage", buf, ref bufLen, 0) == 0)
                    {
                        var paths = new string(buf, 0, (int)bufLen).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                        foreach (var counterPath in paths)
                        {
                            bool matchesTree = false;
                            foreach (var pid in pids)
                            {
                                if (counterPath.Contains($"pid_{pid}_", StringComparison.OrdinalIgnoreCase))
                                {
                                    matchesTree = true;
                                    break;
                                }
                            }

                            if (matchesTree && PdhAddEnglishCounterW(_pdhQuery, counterPath, 0, out var hCounter) == 0)
                            {
                                _cachedCounters.Add(hCounter);
                            }
                        }
                    }
                }
            }

            if (_cachedCounters.Count == 0)
            {
                return null;
            }

            if (PdhCollectQueryData(_pdhQuery) != 0)
            {
                return null;
            }

            if (!_hasPrimedQuery)
            {
                _hasPrimedQuery = true;
                return null;
            }

            double sum = 0;
            int valid = 0;
            foreach (var hCounter in _cachedCounters)
            {
                if (PdhGetFormattedCounterValue(hCounter, PDH_FMT_DOUBLE, out _, out var val) == 0 && val.CStatus == 0)
                {
                    sum += val.doubleValue;
                    valid++;
                }
            }

            return valid > 0 ? Math.Round(Math.Clamp(sum, 0.0, 100.0), 1) : null;
        }
        catch
        {
            _pdhFailed = true;
            return null;
        }
    }

    private void ClearCachedCounters()
    {
        foreach (var hCounter in _cachedCounters)
        {
            PdhRemoveCounter(hCounter);
        }
        _cachedCounters.Clear();
    }

    private static HashSet<int> GetProcessTreePids(int rootPid)
    {
        var result = new HashSet<int>();
        var childrenByParent = new Dictionary<int, List<int>>();

        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == -1 || snap == 0)
        {
            result.Add(rootPid);
            return result;
        }

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snap, ref entry))
            {
                do
                {
                    var pid = (int)entry.th32ProcessID;
                    var ppid = (int)entry.th32ParentProcessID;
                    if (!childrenByParent.TryGetValue(ppid, out var list))
                    {
                        list = [];
                        childrenByParent[ppid] = list;
                    }
                    list.Add(pid);
                } while (Process32Next(snap, ref entry));
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        var queue = new Queue<int>();
        queue.Enqueue(rootPid);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!result.Add(current))
            {
                continue;
            }

            if (childrenByParent.TryGetValue(current, out var kids))
            {
                foreach (var kid in kids)
                {
                    queue.Enqueue(kid);
                }
            }
        }

        return result;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            ClearCachedCounters();
            if (_pdhQuery != 0)
            {
                PdhCloseQuery(_pdhQuery);
                _pdhQuery = 0;
            }
        }
    }

    #region Native Toolhelp32 & PDH

    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PDH_FMT_DOUBLE = 0x00000200;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)]
        public uint CStatus;

        [FieldOffset(8)]
        public double doubleValue;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(nint hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(nint hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQuery(string? szDataSource, nint dwUserData, out nint phQuery);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(nint hQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhExpandWildCardPathW(
        string? szDataSource,
        string szWildCardPath,
        char[]? mszExpandedPathList,
        ref uint pcchPathListLength,
        uint dwFlags
    );

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(nint hQuery, string szFullCounterPath, nint dwUserData, out nint phCounter);

    [DllImport("pdh.dll")]
    private static extern int PdhRemoveCounter(nint hCounter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(nint hQuery);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(nint hCounter, uint dwFormat, out uint lpdwType, out PDH_FMT_COUNTERVALUE pValue);

    #endregion
}
