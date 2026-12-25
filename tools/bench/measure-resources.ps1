#requires -Version 5.1
<#
.SYNOPSIS
    Measures CPU, RAM, Handles, Threads, I/O bytes/sec, and GPU engine/memory usage
    for the LockscreenGif process tree (LockScreenGif.exe, msedgewebview2.exe, mpv.exe, ffmpeg.exe).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $false)]
    [string]$Scenario = "baseline",

    [Parameter(Mandatory = $false)]
    [int]$DurationSeconds = 60,

    [Parameter(Mandatory = $false)]
    [int]$IntervalSeconds = 2,

    [Parameter(Mandatory = $false)]
    [string]$OutputDir = ""
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "docs\perf"
}
if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class LsgIoCounters {
    [StructLayout(LayoutKind.Sequential)]
    public struct IO_COUNTERS {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS lpIoCounters);
}
"@ -ErrorAction SilentlyContinue

function Get-LockscreenGifProcessTree {
    $all = Get-CimInstance Win32_Process -ErrorAction SilentlyContinue
    if (-not $all) { return @() }
    $roots = @($all | Where-Object { $_.Name -ieq 'LockScreenGif.exe' })
    if ($roots.Count -eq 0) { return @() }

    $treeIds = New-Object 'System.Collections.Generic.HashSet[int]'
    foreach ($r in $roots) { [void]$treeIds.Add([int]$r.ProcessId) }

    $changed = $true
    while ($changed) {
        $changed = $false
        foreach ($p in $all) {
            if ($treeIds.Contains([int]$p.ParentProcessId) -and -not $treeIds.Contains([int]$p.ProcessId)) {
                if ($p.Name -match '^(LockScreenGif|msedgewebview2|mpv|ffmpeg)\.exe$') {
                    [void]$treeIds.Add([int]$p.ProcessId)
                    $changed = $true
                }
            }
        }
    }

    return @($all | Where-Object { $treeIds.Contains([int]$_.ProcessId) })
}

function Get-FilteredGpuCounters([int[]]$Pids) {
    $result = @{ EnginePaths = @(); MemPaths = @() }
    if (-not $Pids -or $Pids.Count -eq 0) { return $result }
    $pidRegex = 'pid_(' + (($Pids | ForEach-Object { [string]$_ }) -join '|') + ')_'

    try {
        $engSet = Get-Counter -ListSet 'GPU Engine' -ErrorAction SilentlyContinue
        if ($engSet) {
            $result.EnginePaths = @($engSet.PathsWithInstances | Where-Object { $_ -match $pidRegex -and $_ -like '*\Utilization Percentage' })
        }
    } catch {}

    try {
        $memSet = Get-Counter -ListSet 'GPU Process Memory' -ErrorAction SilentlyContinue
        if ($memSet) {
            $result.MemPaths = @($memSet.PathsWithInstances | Where-Object { $_ -match $pidRegex -and $_ -like '*\Dedicated Usage' })
        }
    } catch {}

    return $result
}

$safeScenario = ($Scenario -replace '[^a-zA-Z0-9_-]', '_')
$csvPath = Join-Path $OutputDir "$safeScenario.csv"
$rows = New-Object 'System.Collections.Generic.List[object]'

$prevProcCpu = @{}
$prevProcIo = @{}
$lastTreePids = @()
$gpuCounters = @{ EnginePaths = @(); MemPaths = @() }
$lastCounterRefresh = [DateTime]::MinValue
$cpuCores = [Environment]::ProcessorCount

$endAt = (Get-Date).AddSeconds($DurationSeconds)
while ((Get-Date) -lt $endAt) {
    $now = Get-Date
    $tree = Get-LockscreenGifProcessTree
    $pids = @($tree | ForEach-Object { [int]$_.ProcessId } | Sort-Object)

    if ($pids.Count -gt 0 -and ((($pids -join ',') -ne ($lastTreePids -join ',')) -or (($now - $lastCounterRefresh).TotalSeconds -ge 30))) {
        $gpuCounters = Get-FilteredGpuCounters -Pids $pids
        $lastTreePids = $pids
        $lastCounterRefresh = $now
    }

    $gpu3D = 0.0; $gpuDecode = 0.0; $gpuProc = 0.0; $gpuCopy = 0.0; $gpuDedMb = 0.0
    $perPidGpu = @{}
    if ($pids.Count -gt 0) {
        try {
            $pidSet = New-Object 'System.Collections.Generic.HashSet[int]'
            foreach ($id in $pids) { [void]$pidSet.Add($id) }
            $samples = (Get-Counter -Counter '\GPU Engine(*)\Utilization Percentage' -ErrorAction SilentlyContinue).CounterSamples
            foreach ($s in $samples) {
                if ($s.InstanceName -match 'pid_(\d+)_.*engtype_([^_]+)') {
                    $pId = [int]$Matches[1]
                    if (-not $pidSet.Contains($pId)) { continue }
                    $val = [double]$s.CookedValue
                    $eng = $Matches[2]
                    if (-not $perPidGpu.ContainsKey($pId)) { $perPidGpu[$pId] = 0.0 }
                    if ($val -gt $perPidGpu[$pId]) { $perPidGpu[$pId] = $val }
                    switch -Regex ($eng) {
                        '^3D' { if ($val -gt $gpu3D) { $gpu3D = $val } }
                        'VideoDecode' { if ($val -gt $gpuDecode) { $gpuDecode = $val } }
                        'VideoProcessing' { if ($val -gt $gpuProc) { $gpuProc = $val } }
                        'Copy' { if ($val -gt $gpuCopy) { $gpuCopy = $val } }
                    }
                }
            }
        } catch {}
    }

    if ($gpuCounters.MemPaths.Count -gt 0) {
        try {
            $memSamples = (Get-Counter -Counter '\GPU Process Memory(*)\Dedicated Usage' -ErrorAction SilentlyContinue).CounterSamples
            foreach ($s in $memSamples) {
                if ($s.InstanceName -match 'pid_(\d+)_' -and ($pids -contains [int]$Matches[1])) {
                    $gpuDedMb += ([double]$s.CookedValue / 1MB)
                }
            }
        } catch {}
    }

    $totCpu = 0.0; $totWsMb = 0.0; $totPrivMb = 0.0; $totHandles = 0; $totThreads = 0; $totIoKbps = 0.0; $totDiskWriteKbps = 0.0
    foreach ($p in $tree) {
        $procId = [int]$p.ProcessId
        $procObj = Get-Process -Id $procId -ErrorAction SilentlyContinue
        if (-not $procObj) { continue }

        $cpuPct = 0.0
        $curCpu = $procObj.TotalProcessorTime.TotalSeconds
        if ($prevProcCpu.ContainsKey($procId)) {
            $dt = ($now - $prevProcCpu[$procId].Time).TotalSeconds
            if ($dt -gt 0.1) {
                $cpuPct = (($curCpu - $prevProcCpu[$procId].Cpu) / ($dt * $cpuCores)) * 100.0
            }
        }
        $prevProcCpu[$procId] = @{ Cpu = $curCpu; Time = $now }

        $ioKbps = 0.0; $writeKbps = 0.0
        $io = New-Object LsgIoCounters+IO_COUNTERS
        try {
            if ([LsgIoCounters]::GetProcessIoCounters($procObj.Handle, [ref]$io)) {
                $totalBytes = [double]($io.ReadTransferCount + $io.WriteTransferCount + $io.OtherTransferCount)
                $writeBytes = [double]$io.WriteTransferCount
                if ($prevProcIo.ContainsKey($procId)) {
                    $dt = ($now - $prevProcIo[$procId].Time).TotalSeconds
                    if ($dt -gt 0.1) {
                        $ioKbps = (($totalBytes - $prevProcIo[$procId].Total) / 1KB) / $dt
                        $writeKbps = (($writeBytes - $prevProcIo[$procId].Write) / 1KB) / $dt
                    }
                }
                $prevProcIo[$procId] = @{ Total = $totalBytes; Write = $writeBytes; Time = $now }
            }
        } catch {}

        $wsMb = [math]::Round($procObj.WorkingSet64 / 1MB, 2)
        $privMb = [math]::Round($procObj.PrivateMemorySize64 / 1MB, 2)
        $totCpu += $cpuPct
        $totWsMb += $wsMb
        $totPrivMb += $privMb
        $totHandles += $procObj.HandleCount
        $totThreads += $procObj.Threads.Count
        $totIoKbps += $ioKbps
        $totDiskWriteKbps += $writeKbps

        $rows.Add([PSCustomObject]@{
            Timestamp = $now.ToString('o')
            Scenario = $Scenario
            ProcessName = $p.Name
            PID = $procId
            CpuPercent = [math]::Round($cpuPct, 2)
            WorkingSetMB = $wsMb
            PrivateMB = $privMb
            Handles = $procObj.HandleCount
            Threads = $procObj.Threads.Count
            IoKBps = [math]::Round($ioKbps, 2)
            WriteKBps = [math]::Round($writeKbps, 2)
            GpuMaxPercent = [math]::Round(($perPidGpu[$procId] -as [double]), 2)
            Gpu3D = [math]::Round($gpu3D, 2)
            GpuVideoDecode = [math]::Round($gpuDecode, 2)
            GpuVideoProc = [math]::Round($gpuProc, 2)
            GpuCopy = [math]::Round($gpuCopy, 2)
            TotalDedicatedGpuMB = [math]::Round($gpuDedMb, 2)
        })
    }

    if ($tree.Count -gt 0) {
        $rows.Add([PSCustomObject]@{
            Timestamp = $now.ToString('o')
            Scenario = $Scenario
            ProcessName = 'TOTAL'
            PID = $tree.Count
            CpuPercent = [math]::Round($totCpu, 2)
            WorkingSetMB = [math]::Round($totWsMb, 2)
            PrivateMB = [math]::Round($totPrivMb, 2)
            Handles = $totHandles
            Threads = $totThreads
            IoKBps = [math]::Round($totIoKbps, 2)
            WriteKBps = [math]::Round($totDiskWriteKbps, 2)
            GpuMaxPercent = [math]::Round(([math]::Max($gpu3D, [math]::Max($gpuDecode, $gpuProc))), 2)
            Gpu3D = [math]::Round($gpu3D, 2)
            GpuVideoDecode = [math]::Round($gpuDecode, 2)
            GpuVideoProc = [math]::Round($gpuProc, 2)
            GpuCopy = [math]::Round($gpuCopy, 2)
            TotalDedicatedGpuMB = [math]::Round($gpuDedMb, 2)
        })
    }

    Start-Sleep -Seconds $IntervalSeconds
}

$rows | Export-Csv -LiteralPath $csvPath -NoTypeInformation -Encoding UTF8

$totals = @($rows | Where-Object { $_.ProcessName -eq 'TOTAL' } | Select-Object -Skip 1)
if ($totals.Count -eq 0) { $totals = @($rows | Where-Object { $_.ProcessName -eq 'TOTAL' }) }
if ($totals.Count -gt 0) {
    $avgCpu = [math]::Round((($totals | Measure-Object -Property CpuPercent -Average).Average), 2)
    $avgWs = [math]::Round((($totals | Measure-Object -Property WorkingSetMB -Average).Average), 1)
    $avgPriv = [math]::Round((($totals | Measure-Object -Property PrivateMB -Average).Average), 1)
    $avgIo = [math]::Round((($totals | Measure-Object -Property IoKBps -Average).Average), 1)
    $avgGpu3D = [math]::Round((($totals | Measure-Object -Property Gpu3D -Average).Average), 1)
    $avgGpuDec = [math]::Round((($totals | Measure-Object -Property GpuVideoDecode -Average).Average), 1)
    $avgGpuMem = [math]::Round((($totals | Measure-Object -Property TotalDedicatedGpuMB -Average).Average), 1)
    $procs = [math]::Round((($totals | Measure-Object -Property PID -Average).Average), 0)
    Write-Output "SUMMARY [$Scenario]: Procs=$procs | CPU=$avgCpu% | WS=${avgWs}MB | Priv=${avgPriv}MB | IO=${avgIo}KB/s | GPU3D=$avgGpu3D% | GPUDec=$avgGpuDec% | GPUMem=${avgGpuMem}MB -> $csvPath"
} else {
    Write-Output "SUMMARY [$Scenario]: No LockScreenGif.exe processes found -> $csvPath"
}
