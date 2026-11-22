[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256,
    [switch]$LayoutOnly,
    [switch]$DownloadFlow,
    [switch]$VolumePopup,
    [switch]$RowTypography
)
$ErrorActionPreference = 'Stop'
if ((@($LayoutOnly, $DownloadFlow, $VolumePopup, $RowTypography) | Where-Object { $_ }).Count -gt 1) { throw 'Choose only one acceptance mode.' }
$app = (Resolve-Path -LiteralPath $Application).ProviderPath
$output = [IO.Path]::GetFullPath($Evidence)
if (Test-Path -LiteralPath $output) { throw 'Use a fresh workspace evidence directory.' }
if (-not (Test-Path -LiteralPath ($app + '.config') -PathType Leaf)) {
    throw 'The candidate WinForms configuration is required.'
}
$before = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
if ($ExpectedSha256 -and $before -ne $ExpectedSha256) { throw 'Candidate hash mismatch.' }
$appDirectory = [IO.Path]::GetDirectoryName($app)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$harness = Join-Path $appDirectory ('WorkspaceAcceptance-' + [Guid]::NewGuid().ToString('N') + '.exe')
$source = Join-Path $PSScriptRoot 'WorkspaceAcceptance.cs'
$manifest = Join-Path ([IO.Path]::GetDirectoryName($PSScriptRoot)) 'src\app.manifest'
New-Item -ItemType Directory -Path $output | Out-Null
try {
    & $compiler /nologo /target:exe /platform:x64 /utf8output /codepage:65001 ("/win32manifest:$manifest") /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:System.Web.Extensions.dll ("/r:$app") ("/out:$harness") $source
    if ($LASTEXITCODE -ne 0) { throw 'Workspace acceptance harness build failed.' }
    Copy-Item -LiteralPath ($app + '.config') -Destination ($harness + '.config')
    if ($LayoutOnly) { & $harness $output '--layout-only' }
    elseif ($DownloadFlow) { & $harness $output '--download-flow' }
    elseif ($VolumePopup) { & $harness $output '--volume-popup' }
    elseif ($RowTypography) { & $harness $output '--row-typography' }
    else { & $harness $output }
    $result = $LASTEXITCODE
    $after = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
    if ($before -ne $after) { throw 'The candidate changed during acceptance.' }
    if ($result -ne 0) { throw 'Workspace acceptance failed. Review the preserved report.' }
}
finally {
    if (Test-Path -LiteralPath $harness -PathType Leaf) { Remove-Item -LiteralPath $harness }
    if (Test-Path -LiteralPath ($harness + '.config') -PathType Leaf) { Remove-Item -LiteralPath ($harness + '.config') }
}
