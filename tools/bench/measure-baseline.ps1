#requires -Version 5.1
param(
    [string]$AppDir = (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'artifacts\app')
)

$ErrorActionPreference = 'Stop'
$exe = Join-Path $AppDir 'LockscreenGif.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    throw "Published app not found at $exe. Run dotnet publish first."
}

Write-Output "=== 1. Component Sizes ($AppDir) ==="
$items = @(
    'LockscreenGif.exe',
    'LockscreenGif.dll',
    'LockscreenGif.Core.dll',
    'LockscreenGif.Platform.Windows.dll',
    'LockscreenGif.Privileged.Helper.exe',
    'LockscreenGif.Privileged.Contracts.dll',
    'Logger.dll',
    'Vendor\FFMPEG\ffmpeg.exe',
    'Vendor\gifski\gifski.dll',
    'WebView2Loader.dll'
)
foreach ($rel in $items) {
    $p = Join-Path $AppDir $rel
    if (Test-Path -LiteralPath $p) {
        $kb = [math]::Round((Get-Item -LiteralPath $p).Length / 1KB, 1)
        Write-Output ("{0,-42} {1,10} KB" -f $rel, $kb)
    }
}
$totalMb = [math]::Round(((Get-ChildItem -Path $AppDir -Recurse -File | Measure-Object -Property Length -Sum).Sum) / 1MB, 2)
Write-Output "Total publish directory size: $totalMb MB"

Write-Output "`n=== 2. Cold Start & Idle RAM (LockscreenGif.exe) ==="
Stop-Process -Name LockscreenGif -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$proc = Start-Process -FilePath $exe -PassThru
$hwnd = [IntPtr]::Zero
for ($i = 0; $i -lt 50; $i++) {
    Start-Sleep -Milliseconds 100
    $p = Get-Process -Id $proc.Id -ErrorAction SilentlyContinue
    if ($null -eq $p) { throw "App exited early" }
    if ($p.MainWindowHandle -ne [IntPtr]::Zero) { $hwnd = $p.MainWindowHandle; break }
}
$sw.Stop()
Start-Sleep -Seconds 2
$pAfter = Get-Process -Id $proc.Id
$idleRamMb = [math]::Round($pAfter.WorkingSet64 / 1MB, 1)
$cpuSec = [math]::Round($pAfter.CPU, 2)
Write-Output "Cold start to MainWindowHandle: $($sw.ElapsedMilliseconds) ms | Idle RAM: $idleRamMb MB | CPU: $cpuSec s"
Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue

Write-Output "`n=== 3. .NET Wallpaper Player Process Baseline (--wallpaper-player) ==="
$ffmpeg = Join-Path $AppDir 'Vendor\FFMPEG\ffmpeg.exe'
$tempClip = Join-Path $env:TEMP 'lsg-bench-1080p.mp4'
if (Test-Path -LiteralPath $ffmpeg) {
    & $ffmpeg -y -loglevel error -f lavfi -i "testsrc=size=1920x1080:rate=30:duration=2" -c:v libx264 -pix_fmt yuv420p $tempClip
    $swFrame = [System.Diagnostics.Stopwatch]::StartNew()
    $pInfo = New-Object System.Diagnostics.ProcessStartInfo
    $pInfo.FileName = $exe
    $pInfo.Arguments = "--wallpaper-player --path `"$tempClip`" --muted true"
    $pInfo.UseShellExecute = $false
    $pInfo.RedirectStandardOutput = $true
    $pInfo.RedirectStandardError = $true
    $pInfo.CreateNoWindow = $true
    $wp = [System.Diagnostics.Process]::Start($pInfo)
    $readyLine = $null
    while (-not $wp.StandardOutput.EndOfStream) {
        $line = $wp.StandardOutput.ReadLine()
        if ($line -eq 'READY' -or $line -like 'ERROR*') { $readyLine = $line; break }
        if ($swFrame.ElapsedMilliseconds -gt 15000) { break }
    }
    $swFrame.Stop()
    Start-Sleep -Seconds 1
    $wpStat = Get-Process -Id $wp.Id -ErrorAction SilentlyContinue
    if ($wpStat) {
        $wpRam = [math]::Round($wpStat.WorkingSet64 / 1MB, 1)
        $wpCpu = [math]::Round($wpStat.CPU, 2)
        Write-Output "Player ($readyLine): start-to-READY=$($swFrame.ElapsedMilliseconds) ms | RAM=$wpRam MB | CPU=$wpCpu s"
        Stop-Process -Id $wp.Id -Force -ErrorAction SilentlyContinue
    }
    else {
        Write-Output "Player exited early ($readyLine)"
    }
    Remove-Item -LiteralPath $tempClip -Force -ErrorAction SilentlyContinue
}
