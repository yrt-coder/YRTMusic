param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [switch]$StoreOnly
)

$ErrorActionPreference = 'Stop'
$applicationPath = (Resolve-Path -LiteralPath $Application).ProviderPath
if (Test-Path -LiteralPath $Evidence) { throw 'Use a fresh playlist evidence directory.' }
$output = [IO.Path]::GetFullPath($Evidence)
New-Item -ItemType Directory -Path $output | Out-Null
$applicationCopy = Join-Path $output 'YRTMusic.exe'
$sha256 = (Get-FileHash -LiteralPath $applicationPath -Algorithm SHA256).Hash
Copy-Item -LiteralPath $applicationPath -Destination $applicationCopy
if ((Get-FileHash -LiteralPath $applicationCopy -Algorithm SHA256).Hash -ne $sha256) { throw 'Application copy hash mismatch.' }
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$storeTest = Join-Path $output 'PlaylistStoreAcceptance.exe'
$storeSource = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\PlaylistStore.cs'
$common = @('/nologo','/platform:x64','/target:exe','/codepage:65001','/r:System.Web.Extensions.dll',("/r:$applicationCopy"))
& $compiler @common /nowarn:0436 ("/out:$storeTest") $storeSource (Join-Path $PSScriptRoot 'PlaylistStoreAcceptance.cs')
if ($LASTEXITCODE -ne 0) { throw 'Playlist store fixture build failed.' }
$storeEvidence = Join-Path $output 'Store'
& $storeTest $storeEvidence
if ($LASTEXITCODE -ne 0) { throw 'Playlist store fixture failed.' }

if (!$StoreOnly) {
    $configuration = $applicationPath + '.config'
    if (!(Test-Path -LiteralPath $configuration -PathType Leaf)) { throw 'The candidate WinForms configuration is required.' }
    $components = Join-Path (Split-Path $applicationPath -Parent) 'Components'
    if (!(Test-Path -LiteralPath $components -PathType Container)) { throw 'The candidate playback components are required.' }
    Copy-Item -LiteralPath $components -Destination (Join-Path $output 'Components') -Recurse
    $workspaceTest = Join-Path $output 'PlaylistWorkspaceAcceptance.exe'
    $manifest = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\app.manifest'
    & $compiler @common '/r:System.Windows.Forms.dll' ("/win32manifest:$manifest") ("/out:$workspaceTest") (Join-Path $PSScriptRoot 'PlaylistWorkspaceAcceptance.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Playlist workspace fixture build failed.' }
    Copy-Item -LiteralPath $configuration -Destination ($workspaceTest + '.config')
    $workspaceEvidence = Join-Path $output 'Workspace'
    & $workspaceTest $workspaceEvidence
    $exitCode = $LASTEXITCODE
    $after = (Get-FileHash -LiteralPath $applicationPath -Algorithm SHA256).Hash
    $copyAfter = (Get-FileHash -LiteralPath $applicationCopy -Algorithm SHA256).Hash
    $reportPath = Join-Path $workspaceEvidence 'PlaylistWorkspaceAcceptance.json'
    if (Test-Path -LiteralPath $reportPath) {
        $report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
        $report | Add-Member -MemberType NoteProperty -Name applicationSha256 -Value $sha256
        $report | Add-Member -MemberType NoteProperty -Name applicationSha256After -Value $after
        $report | Add-Member -MemberType NoteProperty -Name executionScope -Value 'ActualWindowsHost'
        if ($after -ne $sha256 -or $copyAfter -ne $sha256) {
            $report.passed = $false
            $report.error = 'Candidate changed during playlist acceptance.'
        }
        $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    }
    if ($after -ne $sha256 -or $copyAfter -ne $sha256) { throw 'Candidate changed during playlist acceptance.' }
    if ($exitCode -ne 0) { throw 'Playlist workspace fixture failed.' }
}
