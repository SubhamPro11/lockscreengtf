#requires -Version 5.1
param(
    [string]$Root = (Join-Path (Split-Path -Parent $PSScriptRoot) 'LockScreenGif')
)

$ErrorActionPreference = 'Stop'

# 1. Run hardcoded color check
pwsh -NoProfile -File (Join-Path $PSScriptRoot 'check-hardcoded-colors.ps1') -Root $Root
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

# 2. Fail on any CornerRadius >= 100
$violations = @()
$files = Get-ChildItem -Path $Root -Recurse -Include *.xaml,*.cs |
    Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' }

foreach ($file in $files) {
    $rel = $file.FullName.Substring($Root.Length).TrimStart('\', '/')
    $lines = Get-Content -LiteralPath $file.FullName
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line -match '^\s*(//|<!--)') {
            continue
        }
        if ($line -match 'CornerRadius="?\s*[1-9]\d{2,}|CornerRadius\([1-9]\d{2,}|<CornerRadius\b[^>]*>\s*[1-9]\d{2,}\s*</CornerRadius>') {
            $violations += "$rel`:$($i + 1): CornerRadius >= 100 is disallowed -> $($line.Trim())"
        }
        if ($file.Extension -eq '.xaml' -and $line -match 'Content="Open"|Text="Open"') {
            $violations += "$rel`:$($i + 1): Ambiguous 'Open' button label is disallowed -> $($line.Trim())"
        }
    }
}

# 4. Fail on literal Markdown markup in Resources/*.json
$resourceJsonFiles = Get-ChildItem -Path (Join-Path $Root 'Resources') -Filter *.json -ErrorAction SilentlyContinue
foreach ($rf in $resourceJsonFiles) {
    $raw = Get-Content -LiteralPath $rf.FullName -Raw
    if ($raw -match '\*\*' -or $raw -match '`' -or $raw -match '(?m)^\s*#') {
        $violations += "Resources\$($rf.Name): Literal Markdown markup is disallowed in resource strings."
    }
}

# 3. Fail on fixed Height on text-bearing styles in Styles/InstrumentTheme.xaml
$themePath = Join-Path $Root 'Styles\InstrumentTheme.xaml'
$themeLines = Get-Content -LiteralPath $themePath
$inTargetStyle = $false
for ($i = 0; $i -lt $themeLines.Count; $i++) {
    $line = $themeLines[$i]
    if ($line -match 'x:Key="(MaterialFilledButton|MaterialTonalButton|MaterialOutlinedButton|MaterialTextButton|StepperButton|GlassRepeatButton|GlassCapsuleNavItem|GlassCapsuleNavTray)') {
        $inTargetStyle = $true
    }
    elseif ($inTargetStyle -and $line -match '</Style>') {
        $inTargetStyle = $false
    }
    elseif ($inTargetStyle -and $line -match 'Property="Height"\s+Value=') {
        $violations += "Styles\InstrumentTheme.xaml:$($i + 1): Fixed Height on text-bearing style is disallowed (use MinHeight) -> $($line.Trim())"
    }
}

# 5. Fail on raw numeric Margin/Padding in shell layout files (must use tokens)
$shellFiles = @(
    (Join-Path $Root 'Views\ShellPage.xaml'),
    (Join-Path $Root 'CustomControls\PageHeader.xaml'),
    (Join-Path $Root 'CustomControls\PageContainer.xaml')
)
foreach ($sf in $shellFiles) {
    if (-not (Test-Path -LiteralPath $sf)) { continue }
    $rel = $sf.Substring($Root.Length).TrimStart('\', '/')
    $sLines = Get-Content -LiteralPath $sf
    for ($i = 0; $i -lt $sLines.Count; $i++) {
        $line = $sLines[$i]
        if ($line -match '^\s*<!--') { continue }
        if ($line -match '\b(Margin|Padding)="[0-9,\s]+"') {
            $violations += "$rel`:$($i + 1): Raw Margin/Padding in shell file is disallowed (use DesignTokens) -> $($line.Trim())"
        }
    }
}

if ($violations.Count -gt 0) {
    Write-Host "FAIL: UI rules guard found $($violations.Count) violation(s):"
    $violations | ForEach-Object { Write-Host "  $_" }
    exit 1
}

Write-Host "PASS: Zero CornerRadius >= 100 and zero fixed Height violations in guarded styles."
