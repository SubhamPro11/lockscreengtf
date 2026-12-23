<#
.SYNOPSIS
    Builds a LockscreenGif Cloud Gallery catalog.json (Schema v1) from a directory of media items.
    Compatible with both Windows PowerShell 5.1 and PowerShell 7+.
.EXAMPLE
    pwsh -File ./tools/build-catalog.ps1 -SourceDir ./catalog-source -BaseUrl https://lockscreengtf.morbius.workers.dev -OutputPath ./catalog-dist/catalog.json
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
    [string]$ReportUrl = "mailto:crygenesis11@gmail.com",

    [Parameter(Mandatory = $false)]
    [switch]$Verify
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Write-Warning "Deprecated: 'tools/build-catalog.ps1' will be replaced by 'lsg catalog build' after one full release."

$repoRoot = Split-Path -Parent $PSScriptRoot
$lsgExe = $null
$candidateBin = Join-Path $repoRoot 'rust\target\release\lsg.exe'
if (Test-Path -LiteralPath $candidateBin) {
    $lsgExe = $candidateBin
} else {
    $cmd = Get-Command lsg -ErrorAction SilentlyContinue
    if ($cmd) { $lsgExe = $cmd.Source }
}

if ($lsgExe) {
    $cliArgs = @(
        'catalog', 'build',
        '--source', $SourceDir,
        '--base-url', $BaseUrl,
        '--output', $OutputPath,
        '--min-app-version', $MinAppVersion,
        '--feature-enabled', ($FeatureEnabled.ToString().ToLowerInvariant()),
        '--report-url', $ReportUrl
    )
    if ($Verify) { $cliArgs += '--verify' }
    & $lsgExe @cliArgs
    if ($LASTEXITCODE -ne 0) { throw "lsg catalog build failed with exit code $LASTEXITCODE" }
    return
}

$cleanBase = $BaseUrl.Trim().TrimEnd('/')
if (-not $cleanBase.StartsWith("https://", [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "BaseUrl must start with https:// (got '$BaseUrl')."
}

$maxDownloadBytes = 150MB
$allowedFormats = @("gif", "mp4", "webm", "mkv")
$idPattern = '^[a-z0-9-]{1,64}$'

$items = [System.Collections.Generic.List[object]]::new()
$availableCount = 0
$comingSoonCount = 0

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

    if (-not ($meta.PSObject.Properties["title"] -and -not [string]::IsNullOrWhiteSpace([string]$meta.title))) {
        throw "Item '$id' in '$metaPath' is missing required 'title'."
    }
    if (-not ($meta.PSObject.Properties["category"] -and -not [string]::IsNullOrWhiteSpace([string]$meta.category))) {
        throw "Item '$id' in '$metaPath' is missing required 'category'."
    }

    $hasDeclaredVariants = $meta.PSObject.Properties["variants"] -and $null -ne $meta.variants -and @($meta.variants).Count -gt 0
    $explicitStatus = if ($meta.PSObject.Properties["status"] -and $meta.status) { ([string]$meta.status).Trim().ToLowerInvariant() } else { "" }

    if ($explicitStatus -eq "available" -and -not $hasDeclaredVariants) {
        throw "Item '$id' has status 'available' but declares no variants."
    }

    $status = if ($explicitStatus) {
        $explicitStatus
    } elseif (-not $hasDeclaredVariants) {
        "coming_soon"
    } else {
        "available"
    }

    if ($status -notin @("available", "coming_soon", "hidden")) {
        throw "Item '$id' has invalid status '$status'. Expected available, coming_soon, or hidden."
    }

    if ($status -eq "available") {
        if (-not ($meta.PSObject.Properties["author"] -and -not [string]::IsNullOrWhiteSpace([string]$meta.author))) {
            throw "Available item '$id' is missing required 'author'."
        }
        if (-not ($meta.PSObject.Properties["license"] -and -not [string]::IsNullOrWhiteSpace([string]$meta.license))) {
            throw "Available item '$id' is missing required 'license'."
        }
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
    if ($hasDeclaredVariants) {
        foreach ($v in @($meta.variants)) {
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
    }

    if ($status -eq "available" -and $variants.Count -eq 0) {
        throw "Available item '$id' produced zero valid variants."
    }

    $availableFrom = if ($meta.PSObject.Properties["availableFrom"] -and $meta.availableFrom) { [string]$meta.availableFrom } else { $null }
    $comingSoonNote = $null
    if ($meta.PSObject.Properties["comingSoonNote"] -and $meta.comingSoonNote) {
        $noteStr = ([string]$meta.comingSoonNote).Trim()
        $comingSoonNote = if ($noteStr.Length -le 80) { $noteStr } else { $noteStr.Substring(0, 80) }
    }

    $addedValue = if ($meta.PSObject.Properties["added"] -and $meta.added) {
        [string]$meta.added
    } else {
        [DateTimeOffset]::UtcNow.ToString("o")
    }

    $starter = $false
    if ($meta.PSObject.Properties["starter"] -and $null -ne $meta.starter) {
        $starter = [bool]$meta.starter
    }
    if ($starter) {
        if ($status -ne "available") {
            throw "Starter item '$id' must have status 'available'."
        }
        $hasSmallVariant = @($variants | Where-Object { $_.sizeBytes -le 5MB }).Count -gt 0
        if (-not $hasSmallVariant) {
            throw "Starter item '$id' must have at least one variant <= 5 MB."
        }
    }

    $itemObj = [ordered]@{
        id              = $id
        title           = [string]$meta.title
        author          = if ($meta.PSObject.Properties["author"] -and $meta.author) { [string]$meta.author } else { "" }
        license         = if ($meta.PSObject.Properties["license"] -and $meta.license) { [string]$meta.license } else { "" }
        licenseUrl      = if ($meta.PSObject.Properties["licenseUrl"]) { $meta.licenseUrl } else { $null }
        sourceUrl       = if ($meta.PSObject.Properties["sourceUrl"]) { $meta.sourceUrl } else { $null }
        reportUrl       = if ($meta.PSObject.Properties["reportUrl"] -and $meta.reportUrl) { $meta.reportUrl } else { $ReportUrl }
        category        = [string]$meta.category
        tags            = if ($meta.PSObject.Properties["tags"] -and $meta.tags) { @($meta.tags) } else { @() }
        durationSeconds = if ($meta.PSObject.Properties["durationSeconds"]) { [double]$meta.durationSeconds } else { 0.0 }
        fps             = if ($meta.PSObject.Properties["fps"]) { [double]$meta.fps } else { 0.0 }
        aspect          = if ($meta.PSObject.Properties["aspect"]) { [string]$meta.aspect } else { "" }
        added           = $addedValue
        status          = $status
        availableFrom   = $availableFrom
        comingSoonNote  = $comingSoonNote
        starter         = $starter
        thumbnail       = $thumbObj
        variants        = @($variants.ToArray())
    }
    $items.Add($itemObj)

    if ($status -eq "coming_soon") {
        $comingSoonCount++
    } elseif ($status -eq "available") {
        $availableCount++
    }
}

$manifest = [ordered]@{
    schemaVersion  = 1
    generatedAt    = [DateTimeOffset]::UtcNow.ToString("o")
    minAppVersion  = $MinAppVersion
    featureEnabled = $FeatureEnabled
    reportUrl      = $ReportUrl
    items          = @($items.ToArray())
}

$outDir = Split-Path -Path $OutputPath -Parent
if ($outDir -and -not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

$json = $manifest | ConvertTo-Json -Depth 10
$tmpPath = "$OutputPath.tmp-$([Guid]::NewGuid().ToString('N'))"
try {
    [System.IO.File]::WriteAllText($tmpPath, $json, [System.Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $tmpPath -Destination $OutputPath -Force
} finally {
    if (Test-Path $tmpPath) {
        Remove-Item -LiteralPath $tmpPath -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "Catalog summary: $availableCount available, $comingSoonCount coming soon ($($items.Count) total) -> $OutputPath"

if ($Verify) {
    $errors = [System.Collections.Generic.List[string]]::new()
    Add-Type -AssemblyName System.Net.Http
    $http = [System.Net.Http.HttpClient]::new()
    $http.Timeout = [TimeSpan]::FromSeconds(15)
    try {
        foreach ($it in $items) {
            if ($it.status -ne "available") { continue }
            foreach ($v in $it.variants) {
                $req = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, $v.url)
                $req.Headers.Range = [System.Net.Http.Headers.RangeHeaderValue]::new(0, 0)
                try {
                    $resp = $http.SendAsync($req, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
                    try {
                        $code = [int]$resp.StatusCode
                        if ($code -eq 429) {
                            throw "Verification stopped on HTTP 429 (Too Many Requests) for '$($it.id)' ($($v.url))."
                        }
                        if ($code -ne 200 -and $code -ne 206) {
                            $errors.Add("Publishing error: '$($it.id)' is marked available but $($v.url) returned HTTP $code.")
                        }
                    } finally {
                        $resp.Dispose()
                    }
                } finally {
                    $req.Dispose()
                }
                Start-Sleep -Milliseconds 150
            }
        }
    } finally {
        $http.Dispose()
    }

    if ($errors.Count -gt 0) {
        foreach ($err in $errors) { Write-Error $err }
        throw "Catalog verification failed with $($errors.Count) error(s)."
    }
    Write-Host "Verify passed: all available variant URLs responded with 200/206."
}
