param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence
)
$ErrorActionPreference = 'Stop'
$appPath = (Resolve-Path -LiteralPath $Application).ProviderPath
if (Test-Path -LiteralPath $Evidence) { throw 'Use a fresh artwork evidence directory.' }
$output = [IO.Path]::GetFullPath($Evidence)
New-Item -ItemType Directory -Path $output | Out-Null
$appCopy = Join-Path $output 'YRTMusic.exe'
Copy-Item -LiteralPath $appPath -Destination $appCopy
$sha256 = (Get-FileHash -LiteralPath $appPath -Algorithm SHA256).Hash
if ((Get-FileHash -LiteralPath $appCopy -Algorithm SHA256).Hash -ne $sha256) { throw 'Fixture application copy hash mismatch.' }
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe = Join-Path $output 'ArtworkFixture.exe'
& $compiler /nologo /platform:x64 /target:exe /r:System.Drawing.dll /r:System.Web.Extensions.dll ("/r:$appCopy") ("/out:$exe") (Join-Path $PSScriptRoot 'ArtworkFixture.cs')
if ($LASTEXITCODE -ne 0) { throw 'Artwork fixture build failed.' }
& $exe $output
$result = $LASTEXITCODE
$reportPath = Join-Path $output 'ArtworkFixture.json'
if (Test-Path -LiteralPath $reportPath) {
    $report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
    $report | Add-Member -MemberType NoteProperty -Name applicationSha256 -Value $sha256
    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportPath -Encoding UTF8
}
if ($result -ne 0) { throw 'Artwork fixture failed. Review its evidence.' }
