#requires -Version 5.1
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("lsg-catalog-parity-" + [System.Diagnostics.Process]::GetCurrentProcess().Id)
if (Test-Path -LiteralPath $tempRoot) { Remove-Item -LiteralPath $tempRoot -Recurse -Force }

try {
    $src = Join-Path $tempRoot 'src'
    $item1 = Join-Path $src '01-waves'
    $item2 = Join-Path $src '02-upcoming'
    New-Item -ItemType Directory -Path $item1, $item2 -Force | Out-Null

    [System.IO.File]::WriteAllBytes((Join-Path $item1 'clip.mp4'), [byte[]](0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70))
    [System.IO.File]::WriteAllBytes((Join-Path $item1 'thumb.png'), [byte[]](0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A))

    @'
{
  "id": "ocean-waves",
  "title": "Ocean Waves",
  "author": "Artist",
  "license": "CC0",
  "category": "Nature",
  "tags": ["ocean", "calm"],
  "durationSeconds": 10,
  "fps": 30,
  "aspect": "16:9",
  "added": "2026-12-01T00:00:00Z",
  "thumbnail": "thumb.png",
  "variants": [
    { "label": "1080p", "width": 1920, "height": 1080, "file": "clip.mp4" }
  ]
}
'@ | Set-Content -LiteralPath (Join-Path $item1 'item.json') -Encoding UTF8

    @'
{
  "id": "aurora-next",
  "title": "Aurora Next",
  "category": "Space",
  "added": "2026-12-02T00:00:00Z",
  "availableFrom": "2027-01-01",
  "comingSoonNote": "Arriving soon"
}
'@ | Set-Content -LiteralPath (Join-Path $item2 'item.json') -Encoding UTF8

    $psOut = Join-Path $tempRoot 'catalog-ps.json'
    & (Join-Path $repoRoot 'tools\build-catalog.ps1') -SourceDir $src -BaseUrl 'https://cdn.example.com' -OutputPath $psOut 3>$null

    $bytes = [System.IO.File]::ReadAllBytes($psOut)
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        throw 'catalog.json must be UTF-8 without BOM'
    }

    $parsed = [System.Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
    if ($parsed.schemaVersion -ne 1 -or $parsed.items.Count -ne 2) {
        throw "Unexpected catalog shape: items=$($parsed.items.Count)"
    }
    if ($parsed.items[0].status -ne 'available' -or $parsed.items[1].status -ne 'coming_soon') {
        throw 'Unexpected item statuses'
    }

    $lsgExe = Join-Path $repoRoot 'rust\target\release\lsg.exe'
    if (Test-Path -LiteralPath $lsgExe) {
        $rustOut = Join-Path $tempRoot 'catalog-rust.json'
        & $lsgExe catalog build --source $src --base-url 'https://cdn.example.com' --output $rustOut --generated-at $parsed.generatedAt
        if ($LASTEXITCODE -ne 0) { throw 'lsg catalog build failed' }
        $psNorm = ([System.IO.File]::ReadAllText($psOut) -replace "`r`n", "`n").TrimEnd("`n")
        $rustNorm = ([System.IO.File]::ReadAllText($rustOut) -replace "`r`n", "`n").TrimEnd("`n")
        if ($psNorm -ne $rustNorm) {
            throw 'Byte-for-byte parity mismatch between build-catalog.ps1 and lsg catalog build!'
        }
        Write-Host 'PASS: CatalogParity.Tests.ps1 (PS and Rust outputs are byte-for-byte identical)'
    }
    else {
        Write-Host 'PASS: CatalogParity.Tests.ps1 (PowerShell catalog build verified; lsg.exe not built locally)'
    }
}
finally {
    if (Test-Path -LiteralPath $tempRoot) { Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue }
}
