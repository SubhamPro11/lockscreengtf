#requires -Version 5.1
param(
    [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'
$tokensPath = Join-Path $RepoRoot 'tokens\tokens.json'
$outDir = Join-Path $RepoRoot 'tokens\generated'
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

$spec = Get-Content -LiteralPath $tokensPath -Raw | ConvertFrom-Json

# 1. Generate CSS custom properties for website reuse
$css = New-Object System.Text.StringBuilder
[void]$css.AppendLine('/* Auto-generated from tokens/tokens.json via tools/generate-tokens.ps1 */')
[void]$css.AppendLine(':root {')
foreach ($sp in $spec.spacing.PSObject.Properties) {
    [void]$css.AppendLine("  --space-$($sp.Name): $($sp.Value)px;")
}
foreach ($rd in $spec.radius.PSObject.Properties) {
    [void]$css.AppendLine("  --radius-$($rd.Name): $($rd.Value)px;")
}
[void]$css.AppendLine('}')
foreach ($themeProp in $spec.themes.PSObject.Properties) {
    $themeName = $themeProp.Name
    [void]$css.AppendLine("[data-theme=`"$themeName`"] {")
    foreach ($tok in $themeProp.Value.PSObject.Properties) {
        $kebab = ($tok.Name -creplace '([a-z0-9])([A-Z])', '$1-$2').ToLowerInvariant()
        [void]$css.AppendLine("  --color-$kebab`: $($tok.Value);")
    }
    [void]$css.AppendLine('}')
}
[System.IO.File]::WriteAllText((Join-Path $outDir 'tokens.css'), $css.ToString(), [System.Text.UTF8Encoding]::new($false))

# 2. Generate WinUI ResourceDictionary snapshot
$xaml = New-Object System.Text.StringBuilder
[void]$xaml.AppendLine('<!-- Auto-generated from tokens/tokens.json via tools/generate-tokens.ps1 -->')
[void]$xaml.AppendLine('<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">')
foreach ($tok in $spec.themes.ember.PSObject.Properties) {
    [void]$xaml.AppendLine("    <SolidColorBrush x:Key=`"$($tok.Name)Brush`" Color=`"$($tok.Value)`" />")
}
[void]$xaml.AppendLine('</ResourceDictionary>')
[System.IO.File]::WriteAllText((Join-Path $outDir 'Tokens.xaml'), $xaml.ToString(), [System.Text.UTF8Encoding]::new($false))

Write-Host "Generated tokens.css and Tokens.xaml in $outDir"
