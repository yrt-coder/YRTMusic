#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Root = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent),
    [Parameter(Mandatory=$true)][string]$ExePath,
    [switch]$CheckGitHub
)
$ErrorActionPreference = 'Stop'
$meta = Get-Content -LiteralPath (Join-Path $Root 'release.json') -Encoding UTF8 -Raw | ConvertFrom-Json
$assemblyPath = (Resolve-Path -LiteralPath $ExePath).Path
if ($meta.tag -ne 'v1.4.0' -or $meta.status -ne 'Published' -or $meta.date_timezone -ne 'Asia/Shanghai') {
    throw 'Expected the formal v1.4.0 metadata.'
}
$published = [DateTimeOffset]::Parse($meta.published_at, [Globalization.CultureInfo]::InvariantCulture)
$officialDate = $published.ToOffset([TimeSpan]::FromHours(8)).ToString('yyyy-MM-dd')
if ($officialDate -ne $meta.release_date -or -not $meta.release_id) { throw 'Invalid formal publication record.' }

$assembly = [Reflection.Assembly]::LoadFile($assemblyPath)
if ($assembly.GetName().Version.ToString() -ne $meta.assembly_version) { throw 'Wrong executable version.' }
$resource = $assembly.GetManifestResourceStream('YrtMusic.ChangeLog')
if (-not $resource) { throw 'The executable is missing its change log resource.' }
$reader = [IO.StreamReader]::new($resource)
try { $history = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
$current = @($history.entries | Where-Object { $_.version -eq $meta.display_version })
if ($history.currentVersion -ne $meta.display_version -or $history.releaseDate -ne $officialDate -or
    $current.Count -ne 1 -or $current[0].date -ne $officialDate -or $current[0].status -ne 'published') {
    throw 'The embedded version history date differs from release.json.'
}

if ($CheckGitHub) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $url = 'https://api.github.com/repos/yrt-coder/YRTMusic/releases/tags/' + $meta.tag
    $release = Invoke-RestMethod -Uri $url -Headers @{Accept='application/vnd.github+json'; 'User-Agent'='YRTMusic-Release-Date-Verification'}
    $actual = [DateTimeOffset]::Parse($release.published_at, [Globalization.CultureInfo]::InvariantCulture)
    if ($release.id -ne $meta.release_id -or $release.tag_name -ne $meta.tag -or
        $release.html_url -ne $meta.release_url -or $release.draft -or $release.prerelease -or
        $actual -ne $published) { throw 'GitHub Release identity or publication time differs.' }
}
[pscustomobject]@{ passed=$true; tag=$meta.tag; releaseId=$meta.release_id; date=$officialDate;
    publishedAt=$meta.published_at; applicationSha256=(Get-FileHash -LiteralPath $assemblyPath -Algorithm SHA256).Hash;
    githubChecked=[bool]$CheckGitHub } | ConvertTo-Json -Compress
