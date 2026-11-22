[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Components,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [ValidateSet('x64','x86')][string]$Architecture = 'x64'
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Application).ProviderPath
$tools = (Resolve-Path -LiteralPath $Components).ProviderPath
$output = [IO.Path]::GetFullPath($Evidence)
New-Item -ItemType Directory -Path $output | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$appCopy = Join-Path $output 'YRTMusic.exe'
$runner = Join-Path $output 'Mp3EncodingAcceptance.exe'
$stagedTools = Join-Path $output 'Components\YouTube'
New-Item -ItemType Directory -Path $stagedTools | Out-Null
foreach ($name in 'component-manifest.json','ffmpeg.exe','ffprobe.exe') {
    Copy-Item -LiteralPath (Join-Path $tools $name) -Destination $stagedTools
}
Copy-Item -LiteralPath $app -Destination $appCopy
Copy-Item -LiteralPath ($app + '.config') -Destination ($runner + '.config')
& $compiler /nologo /target:exe ("/platform:$Architecture") /utf8output /codepage:65001 /r:System.Drawing.dll ("/r:$appCopy") ("/out:$runner") (Join-Path $PSScriptRoot 'Mp3EncodingAcceptance.cs')
if ($LASTEXITCODE -ne 0) { throw 'MP3 acceptance harness compilation failed.' }
& $runner $output (Join-Path $tools 'ffmpeg.exe') (Join-Path $tools 'ffprobe.exe')
if ($LASTEXITCODE -ne 0) { throw 'MP3 encoding acceptance failed.' }
