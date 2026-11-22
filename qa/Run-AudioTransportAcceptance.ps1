[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256,
    [Parameter(Mandatory=$true)][string]$OwnedAacFixture,
    [Parameter(Mandatory=$true)][string]$OwnedM4aFixture,
    [Parameter(Mandatory=$true)][string]$OwnedWavFixture
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Application).ProviderPath
$audio = (Resolve-Path -LiteralPath $OwnedAacFixture).ProviderPath
$m4a = (Resolve-Path -LiteralPath $OwnedM4aFixture).ProviderPath
$wav = (Resolve-Path -LiteralPath $OwnedWavFixture).ProviderPath
$output = [IO.Path]::GetFullPath($Evidence)
if (Test-Path -LiteralPath $output) { throw 'Use a new audio transport evidence directory.' }
$before = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
if ($before -ne $ExpectedSha256) { throw 'Audio transport application hash mismatch.' }
$runtime = [IO.Path]::GetDirectoryName($app)
$harness = Join-Path $runtime ('AudioTransportAcceptance-' + [Guid]::NewGuid().ToString('N') + '.exe')
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Path $output | Out-Null
try {
    & $compiler /nologo /target:exe /platform:x64 /codepage:65001 /r:System.Web.Extensions.dll ("/r:$app") ("/out:$harness") (Join-Path $PSScriptRoot 'AudioTransportAcceptance.cs')
    if ($LASTEXITCODE -ne 0) { throw 'The audio transport acceptance harness did not compile.' }
    Copy-Item -LiteralPath ($app + '.config') -Destination ($harness + '.config')
    & $harness $output $audio $m4a $wav
    $result = $LASTEXITCODE
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $before) { throw 'Application changed during audio transport acceptance.' }
    if ($result -ne 0) { throw 'Audio transport acceptance failed. See the preserved report.' }
}
finally {
    if (Test-Path -LiteralPath $harness -PathType Leaf) { Remove-Item -LiteralPath $harness }
    if (Test-Path -LiteralPath ($harness + '.config') -PathType Leaf) { Remove-Item -LiteralPath ($harness + '.config') }
}

