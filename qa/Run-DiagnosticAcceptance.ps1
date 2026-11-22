# YRT-GPT. Verify the exact compiled Windows diagnostic feature, without browser or network access.
param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Application).ProviderPath
$output = [IO.Path]::GetFullPath($Evidence)
if (Test-Path -LiteralPath $output) { throw 'Choose a fresh diagnostic evidence directory.' }
$before = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
if ($ExpectedSha256 -and $before -ne $ExpectedSha256) { throw 'Candidate SHA-256 mismatch.' }
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$manifest = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\app.manifest'
$runtime = Split-Path -Parent $app
$harness = Join-Path $runtime ('DiagnosticAcceptance-' + [Guid]::NewGuid().ToString('N') + '.exe')
New-Item -ItemType Directory -Path $output | Out-Null
try {
    & $compiler /nologo /target:exe /platform:x64 /utf8output /codepage:65001 ("/win32manifest:$manifest") /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll ("/r:$app") ("/out:$harness") (Join-Path $PSScriptRoot 'DiagnosticAcceptance.cs')
    if ($LASTEXITCODE -ne 0) { throw 'The diagnostic acceptance harness failed to compile.' }
    Copy-Item -LiteralPath ($app + '.config') -Destination ($harness + '.config')
    & $harness $output
    $result = $LASTEXITCODE
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $before) { throw 'Application changed during acceptance.' }
    if ($result -ne 0) { throw 'Local diagnostics acceptance failed. See DiagnosticAcceptance.json.' }
}
finally {
    foreach ($file in @($harness, ($harness + '.config'))) {
        if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
    }
}

