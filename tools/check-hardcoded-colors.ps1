#requires -Version 5.1
param(
    [string]$Root = (Join-Path (Split-Path -Parent $PSScriptRoot) 'LockScreenGif')
)

$ErrorActionPreference = 'Stop'

# Token dictionaries and explicit brand/preview artwork allowlist
$tokenFiles = @(
    'Styles\DesignTokens.xaml',
    'Styles\InstrumentTheme.xaml'
)

$artworkAllowlist = @(
    'Views\MainPage.xaml',                          # Lockscreen clock preview artwork + modal scrim
    'Features\DesktopWallpaper\Views\DesktopWallpaperPage.xaml', # Simulated desktop preview artwork
    'Views\ShellPage.xaml',                         # Ambient backdrop gradient stops
    'CustomControls\VideoTimeline.xaml',            # Video frame trim shade overlay
    'Features\DesktopWallpaper\Services\Renderers\WebView2WallpaperRenderer.cs' # Protected service
)

$violations = @()
$files = Get-ChildItem -Path $Root -Recurse -Include *.xaml,*.cs |
    Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' }

foreach ($file in $files) {
    $rel = $file.FullName.Substring($Root.Length).TrimStart('\', '/')
    if ($rel -in $tokenFiles -or $rel -in $artworkAllowlist) {
        continue
    }

    $lines = Get-Content -LiteralPath $file.FullName
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line -match '^\s*(//|<!--)') {
            continue
        }
        if ($line -cmatch '#(?:[0-9A-Fa-f]{8}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{3})\b' -or $line -cmatch '\bColors\.') {
            $violations += "$rel`:$($i + 1): $($line.Trim())"
        }
    }
}

if ($violations.Count -gt 0) {
    Write-Host "FAIL: Found $($violations.Count) hardcoded color(s) outside token dictionaries:"
    $violations | ForEach-Object { Write-Host "  $_" }
    exit 1
}

Write-Host "PASS: Zero unallowlisted hardcoded colors outside token dictionaries."
