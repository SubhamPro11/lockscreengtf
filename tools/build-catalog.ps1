<#
.SYNOPSIS
    Builds a LockscreenGif Cloud Gallery catalog.json (Schema v1) from a directory of media items.
.EXAMPLE
    pwsh -File ./tools/build-catalog.ps1 -SourceDir ./catalog-source -BaseUrl https://lockscreen-gtf-web.morbius.workers.dev -OutputPath ./catalog-dist/catalog.json
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$SourceDir,

    [Parameter(Mandatory = $true)]
    [string]$BaseUrl,

    [Parameter(Mandatory = $false)]
    [string]$OutputPath = (Join-Path $SourceDir "catalog.json"),

    [Parameter(Mandatory = $false)]
    [string]$MinAppVersion = "4.27.0",

    [Parameter(Mandatory = $false)]
    [bool]$FeatureEnabled = $true,

    [Parameter(Mandatory = $false)]
    [string]$ReportUrl = "mailto:crygenesis11@gmail.com"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$cleanBase = $BaseUrl.Trim().TrimEnd('/')
if (-not $cleanBase.StartsWith("https://", [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "BaseUrl must start with https:// (got '$BaseUrl')."
}

$maxDownloadBytes = 150MB
$allowedFormats = @("gif", "mp4", "webm", "mkv")
$idPattern = '^[a-z0-9-]{1,64}$'

$items = [System.Collections.Generic.List[object]]::new()

$itemDirs = Get-ChildItem -Path $SourceDir -Directory | Sort-Object Name
foreach ($dir in $itemDirs) {
    $metaPath = Join-Path $dir.FullName "item.json"
    if (-not (Test-Path $metaPath)) {
        Write-Warning "Skipping '$($dir.Name)': missing item.json."
        continue
    }

    $meta = Get-Content -Path $metaPath -Raw | ConvertFrom-Json
    $id = if ($meta.PSObject.Properties["id"] -and $meta.id) { [string]$meta.id } else { $dir.Name }
    if ($id -notmatch $idPattern) {
        throw "Invalid item id '$id' in '$metaPath'. Must match $idPattern."
    }

    $thumbObj = $null
    if ($meta.PSObject.Properties["thumbnail"] -and $meta.thumbnail) {
        $thumbFile = Join-Path $dir.FullName ([string]$meta.thumbnail)
        if (-not (Test-Path $thumbFile)) {
            throw "Thumbnail file '$thumbFile' not found for item '$id'."
        }
        $thumbHash = (Get-FileHash -Path $thumbFile -Algorithm SHA256).Hash.ToLowerInvariant()
        $thumbRel = "items/$id/$([System.IO.Path]::GetFileName($thumbFile))"
        $thumbObj = [ordered]@{
            url    = "$cleanBase/$thumbRel"
            sha256 = $thumbHash
        }
    }

    $variants = [System.Collections.Generic.List[object]]::new()
    foreach ($v in $meta.variants) {
        $filePath = Join-Path $dir.FullName ([string]$v.file)
        if (-not (Test-Path $filePath)) {
            throw "Variant file '$filePath' not found for item '$id'."
        }

        $ext = [System.IO.Path]::GetExtension($filePath).TrimStart('.').ToLowerInvariant()
        if ($allowedFormats -notcontains $ext) {
            throw "Unsupported media format '$ext' in '$filePath'."
        }

        $info = Get-Item -Path $filePath
        if ($info.Length -le 0 -or $info.Length -gt $maxDownloadBytes) {
            throw "File '$filePath' size ($($info.Length) bytes) exceeds 1 B - 150 MB limit."
        }

        $sha256 = (Get-FileHash -Path $filePath -Algorithm SHA256).Hash.ToLowerInvariant()
        $relUrl = "items/$id/$([System.IO.Path]::GetFileName($filePath))"

        $variants.Add([ordered]@{
            label     = [string]$v.label
            width     = [int]$v.width
            height    = [int]$v.height
            format    = $ext
            sizeBytes = [long]$info.Length
            sha256    = $sha256
            url       = "$cleanBase/$relUrl"
        })
    }

    if ($variants.Count -eq 0) {
        throw "Item '$id' has no variants."
    }

    $addedValue = if ($meta.PSObject.Properties["added"] -and $meta.added) {
        [string]$meta.added
    } else {
        [DateTimeOffset]::UtcNow.ToString("o")
    }

    $itemObj = [ordered]@{
        id              = $id
        title           = [string]$meta.title
        author          = [string]$meta.author
        license         = [string]$meta.license
        licenseUrl      = if ($meta.PSObject.Properties["licenseUrl"]) { $meta.licenseUrl } else { $null }
        sourceUrl       = if ($meta.PSObject.Properties["sourceUrl"]) { $meta.sourceUrl } else { $null }
        reportUrl       = if ($meta.PSObject.Properties["reportUrl"] -and $meta.reportUrl) { $meta.reportUrl } else { $ReportUrl }
        category        = if ($meta.PSObject.Properties["category"] -and $meta.category) { [string]$meta.category } else { "General" }
        tags            = if ($meta.PSObject.Properties["tags"] -and $meta.tags) { @($meta.tags) } else { @() }
        durationSeconds = if ($meta.PSObject.Properties["durationSeconds"]) { [double]$meta.durationSeconds } else { 0.0 }
        fps             = if ($meta.PSObject.Properties["fps"]) { [double]$meta.fps } else { 0.0 }
        aspect          = if ($meta.PSObject.Properties["aspect"]) { [string]$meta.aspect } else { "" }
        added           = $addedValue
        thumbnail       = $thumbObj
        variants        = $variants
    }
    $items.Add($itemObj)
}

$manifest = [ordered]@{
    schemaVersion  = 1
    generatedAt    = [DateTimeOffset]::UtcNow.ToString("o")
    minAppVersion  = $MinAppVersion
    featureEnabled = $FeatureEnabled
    reportUrl      = $ReportUrl
    items          = $items
}

$outDir = Split-Path -Path $OutputPath -Parent
if ($outDir -and -not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

$json = $manifest | ConvertTo-Json -Depth 10
[System.IO.File]::WriteAllText($OutputPath, $json, [System.Text.UTF8Encoding]::new($false))
Write-Host "Wrote catalog with $($items.Count) item(s) to $OutputPath"
