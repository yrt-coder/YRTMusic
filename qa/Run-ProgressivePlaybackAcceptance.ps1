param(
    [Parameter(Mandatory=$true)][string]$AppExecutable,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256,
    [switch]$NativeAudioOnly,
    [switch]$GequhaiAuditionOnly
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $AppExecutable).ProviderPath
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Choose a new evidence directory.' }
$sha = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
if ($ExpectedSha256 -and $sha -ne $ExpectedSha256) { throw 'Application SHA-256 mismatch.' }
$runtime = Split-Path -Parent $app
if (-not (Test-Path -LiteralPath (Join-Path $runtime 'Components\Browser\YrtBrowserHost.exe'))) {
    throw 'Use the reviewed x64 application runtime with the bundled browser component.'
}
$manifest = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\app.manifest'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$harness = Join-Path $runtime ('ProgressivePlaybackAcceptance-' + [Guid]::NewGuid().ToString('N') + '.exe')
New-Item -ItemType Directory -Path $output | Out-Null
try {
    & $compiler /nologo /target:exe /platform:x64 /utf8output /codepage:65001 ("/win32manifest:$manifest") /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:System.Web.Extensions.dll ("/r:$app") ("/out:$harness") (Join-Path $PSScriptRoot 'ProgressivePlaybackAcceptance.cs') (Join-Path $PSScriptRoot 'GequhaiAuditionAcceptance.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Progressive playback harness build failed.' }
    Copy-Item -LiteralPath ($app + '.config') -Destination ($harness + '.config')
    $arguments = @($output)
    if ($NativeAudioOnly) { $arguments += '--native-audio-only' }
    if ($GequhaiAuditionOnly) { $arguments += '--gequhai-audition-only' }
    & $harness @arguments
    $exitCode = $LASTEXITCODE
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $sha) { throw 'Application changed during the fixture.' }
    if ($exitCode -ne 0) { throw 'Progressive playback acceptance failed. See the preserved report.' }
}
finally {
    if (Test-Path -LiteralPath $harness -PathType Leaf) { Remove-Item -LiteralPath $harness }
    if (Test-Path -LiteralPath ($harness + '.config') -PathType Leaf) { Remove-Item -LiteralPath ($harness + '.config') }
}
