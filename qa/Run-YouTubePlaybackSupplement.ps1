[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256,
    [ValidatePattern('^[A-Za-z0-9_-]{11}$')][string]$VideoId = 'SkVqJ1SGeL0',
    [string]$BaselineEvidence
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Application).ProviderPath
$output = [IO.Path]::GetFullPath($Evidence)
if (Test-Path -LiteralPath $output) { throw 'Use a fresh YouTube evidence directory.' }
if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $ExpectedSha256) { throw 'Candidate hash mismatch.' }
$baseline = $null
if ($BaselineEvidence) {
    $baseline = (Resolve-Path -LiteralPath $BaselineEvidence).ProviderPath
    $record = Get-Content -Raw -LiteralPath $baseline | ConvertFrom-Json
    if ($record.passed -ne $true -or $record.actualNetwork -ne $true -or
        $record.source -ne "https://www.youtube.com/watch?v=$VideoId" -or
        $record.applicationSha256 -notmatch '^[A-Fa-f0-9]{64}$' -or
        $record.resultMs -le 0 -or $record.playingMs -le 0) {
        throw 'Use a passing same-sample actual Windows baseline report.'
    }
}
$dir = [IO.Path]::GetDirectoryName($app)
$runner = Join-Path $dir ('YouTubePlaybackSupplement-' + [Guid]::NewGuid().ToString('N') + '.exe')
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$manifest = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\app.manifest'
New-Item -ItemType Directory -Path $output | Out-Null
try {
    & $csc /nologo /target:exe /platform:x64 /utf8output /codepage:65001 ("/win32manifest:$manifest") /r:System.Windows.Forms.dll /r:System.Core.dll /r:System.Web.Extensions.dll ("/r:$app") ("/out:$runner") (Join-Path $PSScriptRoot 'YouTubePlaybackSupplement.cs')
    if ($LASTEXITCODE -ne 0) { throw 'YouTube test harness compilation failed.' }
    Copy-Item -LiteralPath ($app + '.config') -Destination ($runner + '.config')
    $runnerArgs = @($output, $VideoId)
    if ($baseline) { $runnerArgs += $baseline }
    & $runner @runnerArgs
    $result = $LASTEXITCODE
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $ExpectedSha256) { throw 'Application changed during test.' }
    if ($result -ne 0) { throw 'YouTube supplemental acceptance did not pass. See its saved report.' }
}
finally {
    if (Test-Path -LiteralPath $runner -PathType Leaf) { Remove-Item -LiteralPath $runner }
    if (Test-Path -LiteralPath ($runner + '.config') -PathType Leaf) { Remove-Item -LiteralPath ($runner + '.config') }
}
