#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Destination,
    [string]$ReuseYtDlp,
    [switch]$Offline,
    [switch]$VerifyRuntime,
    [switch]$FunctionsOnly
)

# This developer/build bootstrap never runs installers or self-updaters. It only
# downloads the reviewed, version-pinned files named in downloads.lock.json.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$componentRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$lockPath = Join-Path $PSScriptRoot 'downloads.lock.json'
$manifestPath = Join-Path $componentRoot 'component-manifest.json'
$packagePath = Join-Path $componentRoot 'package-files.json'
if (-not $FunctionsOnly) {
    $downloadLock = Get-Content -LiteralPath $lockPath -Raw | ConvertFrom-Json
    $componentManifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $packageManifest = Get-Content -LiteralPath $packagePath -Raw | ConvertFrom-Json
    if ($downloadLock.schemaVersion -ne 1 -or $componentManifest.schemaVersion -ne 1 -or $packageManifest.schemaVersion -ne 1) {
        throw 'Unsupported component manifest schema.'
    }
}
if ([string]::IsNullOrWhiteSpace($Destination)) {
    $Destination = Join-Path $componentRoot 'payload/Components/YouTube'
}
$destinationRoot = [IO.Path]::GetFullPath($Destination)
if ([IO.Path]::GetFileName($destinationRoot.TrimEnd('\', '/')) -ne 'YouTube' -or
    [IO.Path]::GetFileName([IO.Path]::GetDirectoryName($destinationRoot)) -ne 'Components') {
    throw 'Destination must be a dedicated Components\YouTube folder.'
}

function Assert-NoReparseAncestor([string]$Path) {
    $cursor = [IO.Path]::GetFullPath($Path)
    while (-not [string]::IsNullOrEmpty($cursor)) {
        if (Test-Path -LiteralPath $cursor) {
            $item = Get-Item -LiteralPath $cursor -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw ('Reparse point is not permitted in a managed path: ' + $cursor)
            }
        }
        $parent = [IO.Path]::GetDirectoryName($cursor)
        if ($parent -eq $cursor) { break }
        $cursor = $parent
    }
}

function Assert-Hash([string]$Path, [string]$Expected) {
    if ($Expected -notmatch '^[A-Fa-f0-9]{64}$') { throw 'Invalid pinned SHA-256.' }
    Assert-NoReparseAncestor $Path
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw ('Missing file: ' + $Path) }
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if (-not $actual.Equals($Expected, [StringComparison]::OrdinalIgnoreCase)) {
        throw ('SHA-256 mismatch; file will not be installed: ' + $Path)
    }
}

function Copy-WithoutOverwrite([string]$Source, [string]$Target, [string]$Expected) {
    Assert-Hash $Source $Expected
    Assert-NoReparseAncestor $Target
    if (Test-Path -LiteralPath $Target) {
        Assert-Hash $Target $Expected
        return
    }
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Target)) | Out-Null
    # FileMode.CreateNew preserves an existing file even if another process creates
    # it between the existence check and this copy.
    $inputStream = [IO.File]::Open($Source, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $outputStream = [IO.File]::Open($Target, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose() }
    } finally { $inputStream.Dispose() }
    Assert-Hash $Target $Expected
}

function Get-ReviewedAsset($Asset, [string]$CacheRoot) {
    if ($Asset.fileName -notmatch '^[A-Za-z0-9._-]+$') { throw 'Unsafe download filename.' }
    $uri = [Uri]$Asset.url
    if ($uri.Scheme -ne 'https' -or $uri.Host -ne 'github.com' -or
        $uri.AbsolutePath -notmatch '^/(yt-dlp/yt-dlp|denoland/deno|BtbN/FFmpeg-Builds)/releases/download/') {
        throw 'Asset URL is outside the reviewed official release repositories.'
    }
    $cachePath = Join-Path $CacheRoot $Asset.fileName
    if (Test-Path -LiteralPath $cachePath) {
        Assert-Hash $cachePath $Asset.sha256
        if ((Get-Item -LiteralPath $cachePath).Length -ne [long]$Asset.bytes) { throw 'Asset length mismatch.' }
        return $cachePath
    }
    if ($Asset.id -eq 'yt-dlp' -and -not [string]::IsNullOrWhiteSpace($ReuseYtDlp)) {
        Copy-WithoutOverwrite ([IO.Path]::GetFullPath($ReuseYtDlp)) $cachePath $Asset.sha256
        return $cachePath
    }
    if ($Offline) { throw ('Offline cache is missing: ' + $Asset.fileName) }
    $routes = @([pscustomobject]@{Url=$Asset.url; Api=$false})
    if ($null -ne $Asset.PSObject.Properties['fallbackUrl']) {
        $fallback = [Uri]$Asset.fallbackUrl
        if ($fallback.Scheme -ne 'https' -or $fallback.Host -ne 'api.github.com' -or
            $fallback.AbsolutePath -notmatch '^/repos/(yt-dlp/yt-dlp|denoland/deno|BtbN/FFmpeg-Builds)/releases/assets/[0-9]+$') {
            throw 'Fallback is outside the reviewed official release-asset API.'
        }
        $routes += [pscustomobject]@{Url=$Asset.fallbackUrl; Api=$true}
    }
    $lastError = $null
    foreach ($route in $routes) {
        $temporary = Join-Path $CacheRoot ($Asset.fileName + '.partial-' + [Guid]::NewGuid().ToString('N'))
        try {
            # Uses normal Windows proxy/TLS behavior. Never disable TLS checks or
            # alter machine/user proxy settings. At most two reviewed routes.
            $headers = @{'User-Agent'='YRTMusic-reviewed-component-bootstrap'}
            if ($route.Api) { $headers['Accept'] = 'application/octet-stream' }
            Invoke-WebRequest -Uri $route.Url -Headers $headers -OutFile $temporary -UseBasicParsing -TimeoutSec 120
            if ((Get-Item -LiteralPath $temporary).Length -ne [long]$Asset.bytes) { throw 'Downloaded asset length mismatch.' }
            Assert-Hash $temporary $Asset.sha256
            [IO.File]::Move($temporary, $cachePath)
            return $cachePath
        } catch { $lastError = $_ }
    }
    throw $lastError
}

function Expand-ReviewedZip([string]$Archive, [string]$ExtractionRoot) {
    Assert-NoReparseAncestor $ExtractionRoot
    if (Test-Path -LiteralPath $ExtractionRoot) { throw 'Extraction destination must be new.' }
    [IO.Directory]::CreateDirectory($ExtractionRoot) | Out-Null
    $prefix = [IO.Path]::GetFullPath($ExtractionRoot).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        if ($zip.Entries.Count -gt 25000) { throw 'Archive entry limit exceeded.' }
        $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        [long]$totalBytes = 0
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName.Replace('\', '/')
            if ([string]::IsNullOrEmpty($name) -or $name.StartsWith('/') -or $name.Contains(':') -or $name.Contains([char]0)) {
                throw 'Unsafe ZIP entry path.'
            }
            foreach ($part in $name.TrimEnd('/').Split('/')) {
                if ($part -eq '.' -or $part -eq '..' -or [string]::IsNullOrEmpty($part) -or
                    $part.EndsWith('.') -or $part.EndsWith(' ') -or
                    $part.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or
                    $part -match '^(?i:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?$') {
                    throw ('Unsafe ZIP path segment: ' + $name)
                }
            }
            # Do not materialize Unix symlinks or other special filesystem nodes.
            $unixKind = (($entry.ExternalAttributes -shr 16) -band 0xF000)
            if ($unixKind -ne 0 -and $unixKind -ne 0x8000 -and $unixKind -ne 0x4000) {
                throw ('Unsupported ZIP special entry: ' + $name)
            }
            $fullPath = [IO.Path]::GetFullPath((Join-Path $ExtractionRoot $name))
            if (-not $fullPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'ZIP traversal rejected.' }
            if (-not $seen.Add($fullPath)) { throw 'Duplicate ZIP path rejected.' }
            $totalBytes += $entry.Length
            if ($totalBytes -gt 2147483648 -or $entry.Length -gt 1073741824) { throw 'Archive expansion limit exceeded.' }
        }
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName.Replace('\', '/')
            $fullPath = [IO.Path]::GetFullPath((Join-Path $ExtractionRoot $name))
            if ($name.EndsWith('/')) {
                [IO.Directory]::CreateDirectory($fullPath) | Out-Null
            } else {
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($fullPath)) | Out-Null
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $fullPath, $false)
            }
        }
    } finally { $zip.Dispose() }
}

if ($FunctionsOnly) { return }
Assert-NoReparseAncestor $componentRoot
Assert-NoReparseAncestor $destinationRoot
Add-Type -AssemblyName System.IO.Compression.FileSystem
$cacheRoot = Join-Path $PSScriptRoot 'staging'
[IO.Directory]::CreateDirectory($cacheRoot) | Out-Null
$workRoot = Join-Path $cacheRoot ('extract-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($workRoot) | Out-Null
$preparedFiles = @{}
foreach ($asset in $downloadLock.assets) {
    $archive = Get-ReviewedAsset $asset $cacheRoot
    if ($asset.kind -eq 'exe') {
        $preparedFiles[$asset.outputs[0].name] = $archive
    } elseif ($asset.kind -eq 'zip') {
        $extractTo = Join-Path $workRoot $asset.id
        Expand-ReviewedZip $archive $extractTo
        foreach ($output in $asset.outputs) {
            $preparedFiles[$output.name] = Join-Path $extractTo $output.entry
        }
    } else { throw 'Unrecognized reviewed asset kind.' }
}
if ($componentManifest.files.Count -ne 4 -or $preparedFiles.Count -ne 4) { throw 'Expected exactly four tools.' }
$expectedNames = @('yt-dlp.exe', 'deno.exe', 'ffmpeg.exe', 'ffprobe.exe')
$manifestNames = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach ($file in $componentManifest.files) {
    if ($expectedNames -notcontains $file.name -or -not $preparedFiles.ContainsKey($file.name) -or -not $manifestNames.Add($file.name)) { throw 'Unexpected or duplicate manifest tool.' }
    Assert-Hash $preparedFiles[$file.name] $file.sha256
}
# Only the explicit vendor whitelist is copied. Never recurse through staging,
# downloaded API responses, unreviewed files, or a source checkout.
$payloadNames = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
$copyPlan = New-Object System.Collections.Generic.List[object]
foreach ($payload in $packageManifest.payloadFiles) {
    $relative = [string]$payload.path
    if (-not $payloadNames.Add($relative) -or $relative.Contains('\') -or $relative.Contains(':') -or
        $relative.StartsWith('/') -or $relative.Split('/') -contains '..' -or $relative.Split('/') -contains '.') {
        throw 'Unsafe or duplicate payload whitelist path.'
    }
    if ($expectedNames -contains $relative) {
        $sourcePath = $preparedFiles[$relative]
        $tool = @($componentManifest.files | Where-Object { $_.name -eq $relative })
        if ($tool.Count -ne 1 -or $tool[0].sha256 -ne $payload.sha256) { throw 'Tool and payload checksums differ.' }
    } elseif ($relative -eq 'README.txt' -or $relative -eq 'component-manifest.json' -or $relative -match '^(licenses|source)/[A-Za-z0-9_./-]+$') {
        $sourcePath = [IO.Path]::GetFullPath((Join-Path $componentRoot $relative))
    } else { throw ('Unreviewed vendor payload path: ' + $relative) }
    $targetPath = [IO.Path]::GetFullPath((Join-Path $destinationRoot $relative))
    if (-not $targetPath.StartsWith($destinationRoot.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Payload destination escapes the dedicated component directory.'
    }
    Assert-Hash $sourcePath $payload.sha256
    if ((Get-Item -LiteralPath $sourcePath).Length -ne [long]$payload.length) { throw 'Payload length mismatch.' }
    Assert-NoReparseAncestor $targetPath
    if (Test-Path -LiteralPath $targetPath) { Assert-Hash $targetPath $payload.sha256 }
    $copyPlan.Add([pscustomobject]@{Source=$sourcePath; Target=$targetPath; Hash=$payload.sha256})
}
foreach ($name in $expectedNames) {
    if (-not $payloadNames.Contains($name)) { throw ('Missing executable in payload whitelist: ' + $name) }
}
if (-not $payloadNames.Contains('component-manifest.json')) { throw 'Core manifest is missing from the packaging whitelist.' }
# Preflight completed for all source and destination files before this commit.
foreach ($copy in $copyPlan) { Copy-WithoutOverwrite $copy.Source $copy.Target $copy.Hash }
$manifestHash = (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash
$packageHash = (Get-FileHash -LiteralPath $packagePath -Algorithm SHA256).Hash
# The whitelist cannot include its own hash without a cycle. Its release hash is
# recorded by the outer application package, and it is copied explicitly here.
Copy-WithoutOverwrite $packagePath (Join-Path $destinationRoot 'package-files.json') $packageHash
if ($VerifyRuntime) {
    $checks = @(
        @{Name='yt-dlp.exe'; Arguments=@('--ignore-config', '--no-update', '--version')},
        @{Name='deno.exe'; Arguments=@('--version')},
        @{Name='ffmpeg.exe'; Arguments=@('-version')},
        @{Name='ffprobe.exe'; Arguments=@('-version')}
    )
    foreach ($check in $checks) {
        $executable = Join-Path $destinationRoot $check.Name
        $arguments = $check.Arguments
        & $executable @arguments
        if ($LASTEXITCODE -ne 0) { throw ('Tool verification failed: ' + $check.Name) }
    }
}
Write-Output ('Prepared four checksum-verified tools in ' + $destinationRoot)
Write-Output ('Manifest SHA-256: ' + $manifestHash)
