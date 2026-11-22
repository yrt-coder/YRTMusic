[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256,
    [ValidatePattern('^[1-9][0-9]{0,17}$')][string]$SongId = '478',
    [string]$SongTitle,
    [string]$SongArtist,
    [ValidateSet('Player','Audition','Unavailable')][string]$ExpectedRoute = 'Player',
    [switch]$PlaybackOnly
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Application).ProviderPath
$output = [IO.Path]::GetFullPath($Evidence)
if (Test-Path -LiteralPath $output) { throw 'Use a fresh live-source evidence directory.' }
$before = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
if ($before -ne $ExpectedSha256) { throw 'Candidate hash mismatch.' }
$appDirectory = [IO.Path]::GetDirectoryName($app)
foreach ($relativePath in @('Components\Browser\YrtBrowserHost.exe','Components\YouTube\ffprobe.exe')) {
    if (-not (Test-Path -LiteralPath (Join-Path $appDirectory $relativePath) -PathType Leaf)) {
        throw 'Use the review runtime with the bundled browser and audio verifier.'
    }
}
$harness = Join-Path $appDirectory ('LivePlaybackAcceptance-' + [Guid]::NewGuid().ToString('N') + '.exe')
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$source = Join-Path $PSScriptRoot 'LivePlaybackAcceptance.cs'
$manifest = Join-Path ([IO.Path]::GetDirectoryName($PSScriptRoot)) 'src\app.manifest'
New-Item -ItemType Directory -Path $output | Out-Null
try {
    & $compiler /nologo /target:exe /platform:x64 /utf8output /codepage:65001 ("/win32manifest:$manifest") /r:System.Windows.Forms.dll /r:System.Core.dll /r:System.Web.Extensions.dll ("/r:$app") ("/out:$harness") $source
    if ($LASTEXITCODE -ne 0) { throw 'Live playback acceptance harness build failed.' }
    Copy-Item -LiteralPath ($app + '.config') -Destination ($harness + '.config')
    $runnerArgs = @($output, $SongId, "--expected-route=$ExpectedRoute")
    if ($PlaybackOnly) { $runnerArgs += '--playback-only' }
    if ($PSBoundParameters.ContainsKey('SongTitle')) { $runnerArgs += "--track-title=$SongTitle" }
    if ($PSBoundParameters.ContainsKey('SongArtist')) { $runnerArgs += "--track-artist=$SongArtist" }
    & $harness @runnerArgs
    $result = $LASTEXITCODE
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $before) { throw 'Candidate changed during live-source acceptance.' }
    if ($result -ne 0) { throw "Live playback acceptance did not meet its requested checks. See $output\LivePlaybackAcceptance.json." }
}
finally {
    if (Test-Path -LiteralPath $harness -PathType Leaf) { Remove-Item -LiteralPath $harness }
    if (Test-Path -LiteralPath ($harness + '.config') -PathType Leaf) { Remove-Item -LiteralPath ($harness + '.config') }
}
