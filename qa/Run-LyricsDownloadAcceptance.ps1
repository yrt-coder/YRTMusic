param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [switch]$BackendOnly
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Application).Path
$output = [IO.Path]::GetFullPath($Evidence)
if (Test-Path -LiteralPath $output) { throw 'Use a fresh lyrics evidence directory.' }
New-Item -ItemType Directory -Path $output | Out-Null
$before = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
$runner = Join-Path (Split-Path -Parent $app) ('LyricsDownloadAcceptance-' + [Guid]::NewGuid().ToString('N') + '.exe')
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
try {
    & $compiler /nologo /target:exe /platform:x64 /utf8output /codepage:65001 /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll ("/r:$app") ("/out:$runner") (Join-Path $PSScriptRoot 'LyricsDownloadAcceptance.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Lyrics acceptance harness could not compile.' }
    Copy-Item -LiteralPath ($app + '.config') -Destination ($runner + '.config')
    if ($BackendOnly) { & $runner $output backend-only } else { & $runner $output }
    $result = $LASTEXITCODE
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $before) { throw 'The application changed during testing.' }
    if ($result -ne 0) { throw 'Lyrics acceptance did not pass. See its report.' }
}
finally {
    foreach ($artifact in @($runner, ($runner + '.config'))) {
        if (Test-Path -LiteralPath $artifact -PathType Leaf) { Remove-Item -LiteralPath $artifact }
    }
}
