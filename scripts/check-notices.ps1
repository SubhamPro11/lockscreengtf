#requires -Version 5.1
param(
    [string]$PublishDir = ""
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($PublishDir)) {
    $artifactsApp = Join-Path $repoRoot 'artifacts\app'
    if (Test-Path -LiteralPath (Join-Path $artifactsApp 'THIRD_PARTY.json')) {
        $PublishDir = $artifactsApp
    }
    else {
        $PublishDir = Join-Path $repoRoot 'LockScreenGif'
    }
}

$manifestPath = Join-Path $PublishDir 'THIRD_PARTY.json'
if (-not (Test-Path -LiteralPath $manifestPath)) {
    Write-Error "THIRD_PARTY.json not found at $manifestPath"
    exit 1
}

$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($null -eq $manifest.components -or $manifest.components.Count -eq 0) {
    Write-Error "THIRD_PARTY.json contains no components."
    exit 1
}

$errors = @()
$warnings = @()

foreach ($c in $manifest.components) {
    $relBin = $c.binaryPath -replace '/', '\'
    $binPath = Join-Path $PublishDir $relBin

    # If running against source folder before publish, allow NuGet DLLs from bin/Release
    if (-not (Test-Path -LiteralPath $binPath) -and $PublishDir -eq (Join-Path $repoRoot 'LockScreenGif')) {
        $leaf = Split-Path -Leaf $relBin
        $foundInBin = Get-ChildItem -Path (Join-Path $PublishDir 'bin') -Recurse -Filter $leaf -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($foundInBin) {
            $binPath = $foundInBin.FullName
        }
    }

    if (-not (Test-Path -LiteralPath $binPath)) {
        $errors += "$($c.name): bundled binary missing at '$binPath'"
        continue
    }

    switch ($c.versionProbe) {
        'ffmpeg-cli' {
            $lines = @(& $binPath -version 2>&1)
            $out = ($lines | Select-Object -First 1) -as [string]
            if ($LASTEXITCODE -ne 0 -or -not ($out -match 'ffmpeg version\s+(\S+)')) {
                $errors += "$($c.name): failed to parse version from '$binPath -version' (output: $out)"
            }
            else {
                $actual = $Matches[1]
                if ($actual -ne $c.version) {
                    $errors += "$($c.name): version mismatch (binary='$actual', THIRD_PARTY.json='$($c.version)')"
                }
            }
        }
        'pe-fileversion' {
            $actual = (Get-Item -LiteralPath $binPath).VersionInfo.FileVersion
            if ([string]::IsNullOrWhiteSpace($actual)) {
                $errors += "$($c.name): PE FileVersion is empty at '$binPath'"
            }
            elseif ($actual -ne $c.version) {
                $errors += "$($c.name): FileVersion mismatch (binary='$actual', THIRD_PARTY.json='$($c.version)')"
            }
        }
        'pe-optional' {
            $actual = (Get-Item -LiteralPath $binPath).VersionInfo.FileVersion
            if (-not [string]::IsNullOrWhiteSpace($actual) -and $c.version -ne 'TO VERIFY' -and $actual -ne $c.version) {
                $errors += "$($c.name): FileVersion mismatch (binary='$actual', THIRD_PARTY.json='$($c.version)')"
            }
            elseif ($c.version -eq 'TO VERIFY') {
                $warnings += "$($c.name): version marked 'TO VERIFY' (no PE FileVersion embedded)."
            }
        }
        default {
            if ($c.version -eq 'TO VERIFY') {
                $warnings += "$($c.name): version marked 'TO VERIFY'."
            }
        }
    }

    if ([string]::IsNullOrWhiteSpace($c.licenseFile)) {
        $errors += "$($c.name): licenseFile is missing in THIRD_PARTY.json"
    }
    else {
        $licPath = Join-Path $PublishDir ($c.licenseFile -replace '/', '\')
        if (-not (Test-Path -LiteralPath $licPath) -or (Get-Item -LiteralPath $licPath).Length -eq 0) {
            $errors += "$($c.name): license file missing or empty at '$licPath'"
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($c.sourceOfferFile)) {
        $offerPath = Join-Path $PublishDir ($c.sourceOfferFile -replace '/', '\')
        if (-not (Test-Path -LiteralPath $offerPath) -or (Get-Item -LiteralPath $offerPath).Length -eq 0) {
            $errors += "$($c.name): sourceOfferFile missing or empty at '$offerPath'"
        }
    }
}

foreach ($w in $warnings) {
    Write-Host "WARN: $w" -ForegroundColor Yellow
}

if ($errors.Count -gt 0) {
    Write-Host "FAIL: Third-party notice check failed with $($errors.Count) error(s):" -ForegroundColor Red
    foreach ($e in $errors) {
        Write-Host "  - $e" -ForegroundColor Red
    }
    exit 1
}

Write-Host "PASS: Verified $($manifest.components.Count) components and all bundled license/source-offer files in '$PublishDir'." -ForegroundColor Green
exit 0
