param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Application).ProviderPath
$output = [IO.Path]::GetFullPath($Evidence)
if (Test-Path -LiteralPath $output) { throw 'Choose a new local media evidence directory.' }
$hash = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
if ($ExpectedSha256 -and $hash -ne $ExpectedSha256) { throw 'Application SHA-256 mismatch.' }
$runtime = Split-Path -Parent $app
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$manifest = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\app.manifest'
$harness = Join-Path $runtime ('LocalMediaDetailsAcceptance-' + [Guid]::NewGuid().ToString('N') + '.exe')
$null = New-Item -ItemType Directory -Path $output
try {
    & $compiler /nologo /target:exe /platform:x64 /utf8output /codepage:65001 ("/win32manifest:$manifest") /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:System.Web.Extensions.dll ("/r:$app") ("/out:$harness") (Join-Path $PSScriptRoot 'LocalMediaDetailsAcceptance.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Local media acceptance harness build failed.' }
    Copy-Item -LiteralPath ($app + '.config') -Destination ($harness + '.config')
    & $harness $output
    $result = $LASTEXITCODE
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $hash) { throw 'Application changed during acceptance.' }
    if ($result -ne 0) { throw 'Local media acceptance failed. See LocalMediaDetailsAcceptance.json.' }
}
finally {
    if (Test-Path -LiteralPath $harness -PathType Leaf) { Remove-Item -LiteralPath $harness }
    if (Test-Path -LiteralPath ($harness + '.config') -PathType Leaf) { Remove-Item -LiteralPath ($harness + '.config') }
}
