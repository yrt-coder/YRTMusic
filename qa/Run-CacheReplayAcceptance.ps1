[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$LiveEvidence,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Application).ProviderPath
$output = [IO.Path]::GetFullPath($Evidence)
if (Test-Path -LiteralPath $output) { throw 'Use a fresh cache replay evidence directory.' }
$before = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
if ($before -ne $ExpectedSha256 -or [IO.Path]::GetFileName($app) -ne 'YRTMusic.exe') { throw 'Candidate identity mismatch.' }
$live = (Resolve-Path -LiteralPath $LiveEvidence).ProviderPath
$sourceReport = Join-Path $live 'LivePlaybackAcceptance.json'
$verified = Get-Content -Raw -LiteralPath $sourceReport | ConvertFrom-Json
$reportHash = (Get-FileHash -LiteralPath $sourceReport -Algorithm SHA256).Hash
if ($verified.passed -ne $true -or $verified.actualNetwork -ne $true -or $verified.applicationSha256 -ne $before -or
    $verified.source -ne 'https://www.gequhai.com/play/478' -or $verified.observation.transportComplete -ne $true) {
    throw 'Use the verified live evidence for the same application and song.'
}
$catalog = Join-Path $live 'Cache\catalog.json'
$entries = @((Get-Content -Raw -LiteralPath $catalog | ConvertFrom-Json).Entries)
if ($entries.Count -ne 1) { throw 'The source cache must contain exactly one committed entry.' }
$entry = $entries[0]
if ($entry.ProviderId -ne 'gequhai' -or $entry.TrackId -ne '478' -or $entry.VariantId -ne 'preview-mp3' -or
    $entry.MimeType -ne 'audio/mpeg' -or $entry.FileId -notmatch '^[A-Fa-f0-9]{64}$' -or
    $entry.ContentSha256 -ne $verified.observation.committedSha256 -or $entry.Length -ne $verified.observation.committedBytes) {
    throw 'The cache catalog does not describe the verified complete song.'
}
$audioFileName = $entry.FileId + '.mp3'
$audio = Join-Path $live ('Cache\objects\' + $audioFileName)
if ((Get-Item -LiteralPath $audio).Length -ne $entry.Length -or
    (Get-FileHash -LiteralPath $audio -Algorithm SHA256).Hash -ne $entry.ContentSha256) {
    throw 'The source cache object no longer matches the live acceptance report.'
}
$runtime = Join-Path $output 'Runtime'
$cacheRoot = Join-Path $output 'Cache'
$cacheObjects = Join-Path $cacheRoot 'objects'
New-Item -ItemType Directory -Path $runtime, $cacheObjects | Out-Null
$appCopy = Join-Path $runtime 'YRTMusic.exe'
$harness = Join-Path $runtime 'CacheReplayAcceptance.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$manifest = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\app.manifest'
try {
    Copy-Item -LiteralPath $app -Destination $appCopy
    Copy-Item -LiteralPath ($app + '.config') -Destination ($appCopy + '.config')
    if ((Get-FileHash -LiteralPath $appCopy -Algorithm SHA256).Hash -ne $before) { throw 'Isolated application copy mismatch.' }
    Copy-Item -LiteralPath $catalog -Destination (Join-Path $cacheRoot 'catalog.json')
    Copy-Item -LiteralPath $audio -Destination (Join-Path $cacheObjects $audioFileName)
    & $compiler /nologo /target:exe /platform:x64 /utf8output /codepage:65001 ("/win32manifest:$manifest") /r:System.Windows.Forms.dll /r:System.Core.dll /r:System.Web.Extensions.dll ("/r:$appCopy") ("/out:$harness") (Join-Path $PSScriptRoot 'CacheReplayAcceptance.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Cache replay acceptance harness did not compile.' }
    Copy-Item -LiteralPath ($appCopy + '.config') -Destination ($harness + '.config')
    & $harness $output $reportHash
    $result = $LASTEXITCODE
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $before) { throw 'Candidate changed during cache replay.' }
    if ($result -ne 0) { throw 'Offline cache replay was not verified. See the preserved report.' }
}
finally {
    foreach ($temporary in @($harness, ($harness + '.config'), $appCopy, ($appCopy + '.config'))) {
        if (Test-Path -LiteralPath $temporary -PathType Leaf) { Remove-Item -LiteralPath $temporary }
    }
}
