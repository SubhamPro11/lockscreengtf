#requires -Version 5.1
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$vectorsDir = Join-Path $repoRoot 'testvectors'
$csLoader = Get-Content -LiteralPath (Join-Path $repoRoot 'Tests\TestVectors.Tests\Program.cs') -Raw
$rsLoader = Get-Content -LiteralPath (Join-Path $repoRoot 'rust\crates\lsg-core\tests\vectors.rs') -Raw

$vectors = Get-ChildItem -LiteralPath $vectorsDir -Filter *.json | Sort-Object Name
if ($vectors.Count -eq 0) {
    throw "No test vector JSON files found in $vectorsDir"
}

$missing = @()
foreach ($v in $vectors) {
    $inCs = $csLoader.Contains($v.Name)
    $inRs = $rsLoader.Contains($v.Name)
    if (-not $inCs -or -not $inRs) {
        $missing += "$($v.Name) (C#=$inCs, Rust=$inRs)"
    }
}

if ($missing.Count -gt 0) {
    throw ("Shared test vector parity violation (used on only one side): " + ($missing -join ', '))
}

Write-Host "PASS: All $($vectors.Count) testvectors/*.json files are loaded by both C# and Rust test suites."
