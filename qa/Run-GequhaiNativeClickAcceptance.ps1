[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256,
    [switch]$RequireMove
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Application).ProviderPath
$output = [IO.Path]::GetFullPath($Evidence)
if (Test-Path -LiteralPath $output) { throw 'Use a new native click evidence directory.' }
$before = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
if ($before -ne $ExpectedSha256) { throw 'Native click application hash mismatch.' }
$runtime = [IO.Path]::GetDirectoryName($app)
if (-not (Test-Path -LiteralPath (Join-Path $runtime 'Components\Browser\YrtBrowserHost.exe'))) {
    throw 'Use the reviewed x64 application runtime with its bundled browser.'
}
$harness = Join-Path $runtime ('GequhaiNativeClickAcceptance-' + [Guid]::NewGuid().ToString('N') + '.exe')
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Path $output | Out-Null
try {
    & $compiler /nologo /target:exe /platform:x64 /utf8output /codepage:65001 /r:System.Web.Extensions.dll ("/r:$app") ("/out:$harness") (Join-Path $PSScriptRoot 'GequhaiNativeClickAcceptance.cs')
    if ($LASTEXITCODE -ne 0) { throw 'The native click acceptance harness did not compile.' }
    Copy-Item -LiteralPath ($app + '.config') -Destination ($harness + '.config')
    if ($RequireMove) { & $harness $output '--require-move' } else { & $harness $output }
    $result = $LASTEXITCODE
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $before) { throw 'Application changed during native click acceptance.' }
    if ($result -ne 0) { throw 'Native click acceptance failed. See the preserved report.' }
}
finally {
    if (Test-Path -LiteralPath $harness -PathType Leaf) { Remove-Item -LiteralPath $harness }
    if (Test-Path -LiteralPath ($harness + '.config') -PathType Leaf) { Remove-Item -LiteralPath ($harness + '.config') }
}

