[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Application).ProviderPath
$output = [IO.Path]::GetFullPath($Evidence)
if (Test-Path -LiteralPath $output) { throw 'Choose a new loading mode evidence directory.' }
$hash = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
if ($ExpectedSha256 -and $hash -ne $ExpectedSha256) { throw 'Application SHA-256 mismatch.' }
$originalRuntime = Split-Path -Parent $app
$runtime = Join-Path $output 'FixtureRuntime'
$fixtureApp = Join-Path $runtime 'YRTMusic.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$manifest = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\app.manifest'
$harness = Join-Path $runtime 'LoadingModeAcceptance.exe'
New-Item -ItemType Directory -Path $runtime | Out-Null
try {
    Copy-Item -LiteralPath $app -Destination $fixtureApp
    Copy-Item -LiteralPath ($app + '.config') -Destination ($fixtureApp + '.config')
    Copy-Item -LiteralPath ($app + '.config') -Destination ($harness + '.config')
    if ((Get-FileHash -LiteralPath $fixtureApp -Algorithm SHA256).Hash -ne $hash) { throw 'Fixture binary copy hash mismatch.' }
    & python (Join-Path $PSScriptRoot 'Stage-ReviewComponents.py') (Join-Path $originalRuntime 'Components') (Join-Path $runtime 'Components')
    if ($LASTEXITCODE -ne 0) { throw 'Verified fixture components could not be staged.' }
    & $compiler /nologo /target:exe /platform:x64 /utf8output /codepage:65001 ("/win32manifest:$manifest") /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:System.Web.Extensions.dll ("/r:$fixtureApp") ("/out:$harness") (Join-Path $PSScriptRoot 'LoadingModeAcceptance.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Loading mode acceptance harness build failed.' }
    & $harness $output
    $result = $LASTEXITCODE
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $hash) { throw 'Original application changed during acceptance.' }
    if ($result -ne 0) { throw 'Loading mode acceptance failed. See LoadingModeAcceptance.json.' }
}
finally {
    if (Test-Path -LiteralPath $harness -PathType Leaf) { Remove-Item -LiteralPath $harness }
    if (Test-Path -LiteralPath ($harness + '.config') -PathType Leaf) { Remove-Item -LiteralPath ($harness + '.config') }
}

