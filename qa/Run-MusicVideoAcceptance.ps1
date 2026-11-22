param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Application).ProviderPath
$output = [IO.Path]::GetFullPath($Evidence)
if (Test-Path -LiteralPath $output) { throw 'Choose a fresh MV acceptance evidence directory.' }
$hash = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
if ($ExpectedSha256 -and $hash -ne $ExpectedSha256) { throw 'Application SHA-256 mismatch.' }
$runtime = Join-Path $output 'Runtime'
$fixtureApp = Join-Path $runtime ([IO.Path]::GetFileName($app))
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$manifest = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\app.manifest'
$harness = Join-Path $runtime 'MusicVideoAcceptance.exe'
$null = New-Item -ItemType Directory -Path $runtime
# Leave the browser runtime out of this UI and URL policy check. Live playback has a separate test.
Copy-Item -LiteralPath $app,($app + '.config') -Destination $runtime
if ((Get-FileHash -LiteralPath $fixtureApp -Algorithm SHA256).Hash -ne $hash) { throw 'The acceptance copy does not match the candidate.' }
try {
    & $compiler /nologo /target:exe /platform:x64 /utf8output /codepage:65001 ("/win32manifest:$manifest") /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:System.Web.Extensions.dll ("/r:$fixtureApp") ("/out:$harness") (Join-Path $PSScriptRoot 'MusicVideoAcceptance.cs')
    if ($LASTEXITCODE -ne 0) { throw 'MV acceptance harness build failed.' }
    Copy-Item -LiteralPath ($app + '.config') -Destination ($harness + '.config')
    & $harness $output $hash $app
    $result = $LASTEXITCODE
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $hash) { throw 'Application changed during acceptance.' }
    if ($result -ne 0) { throw 'MV acceptance failed. See MusicVideoAcceptance.json.' }
}
finally {
    if (Test-Path -LiteralPath $harness -PathType Leaf) { Remove-Item -LiteralPath $harness }
    if (Test-Path -LiteralPath ($harness + '.config') -PathType Leaf) { Remove-Item -LiteralPath ($harness + '.config') }
}
