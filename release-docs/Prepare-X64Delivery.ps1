#requires -Version 5.1
# Editor: YRT-GPT. Prepare local x64 artifacts after actual review. Do not install or publish.
param(
    [Parameter(Mandatory=$true)][string]$SignedRuntimeDirectory,
    [Parameter(Mandatory=$true)][string]$HostSummaryPath,
    [Parameter(Mandatory=$true)][string]$ReviewApprovalPath,
    [Parameter(Mandatory=$true)][string]$CompilerPath,
    [Parameter(Mandatory=$true)][string]$OutputsDirectory,
    [Parameter(Mandatory=$true)][string]$EvidenceDirectory,
    [string]$SupportSourceDirectory
)
$ErrorActionPreference='Stop'
if($PSVersionTable.PSEdition -ne 'Desktop'){throw 'Use Windows PowerShell 5.1 in the approved signing context.'}
$project=Split-Path -Parent $PSScriptRoot
$runtime=(Resolve-Path -LiteralPath $SignedRuntimeDirectory).Path
$exe=Join-Path $runtime 'YRTMusic.exe'
$appHash=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
. (Join-Path $PSScriptRoot 'ReviewApproval.ps1')
[void](Read-X64ReviewApproval -ApprovalPath $ReviewApprovalPath -ApplicationSha256 $appHash)
$compiler=(Resolve-Path -LiteralPath $CompilerPath).Path
$signature=Get-AuthenticodeSignature -LiteralPath $compiler
if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike '*Pyrsys B.V.*'){
    throw 'Use the reviewed original signed Inno Setup compiler.'
}
$thumbprint='829F1791163A1EEEF649844EAC79A294CCB7B82A'
$signer=Get-Item -LiteralPath ('Cert:\CurrentUser\My\'+$thumbprint)
if($signer.Subject -ne 'CN=YRT-GPT' -or -not $signer.HasPrivateKey){
    throw 'The pinned YRT-GPT certificate must be visible with its private key in the approved signing context.'
}
$outputs=[IO.Path]::GetFullPath($OutputsDirectory).TrimEnd('\')
$evidence=[IO.Path]::GetFullPath($EvidenceDirectory).TrimEnd('\')
$destination=Join-Path $outputs 'YRTMusic_v1.4.0-x64'
$release=Join-Path $outputs 'Releases\v1.4.0'
$setup=Join-Path $release 'YRTMusic-Setup-v1.4.0-x64.exe'
if((Test-Path -LiteralPath $destination) -or (Test-Path -LiteralPath $evidence) -or
   (Test-Path -LiteralPath $setup) -or (Test-Path -LiteralPath ([IO.Path]::ChangeExtension($setup,'.build.json')))){
    throw 'Use fresh output and evidence paths. Inspect and retain any earlier attempt separately.'
}
$python=(Get-Command python.exe -ErrorAction Stop).Source
$projection=@{
    SignedRuntimeDirectory=$runtime
    ComponentsDirectory=(Join-Path $runtime 'Components')
    DestinationDirectory=$destination
    VerificationSummaryPath=$HostSummaryPath
    ReviewApprovalPath=$ReviewApprovalPath
}
if($SupportSourceDirectory){$projection.SupportSourceDirectory=$SupportSourceDirectory}
& (Join-Path $PSScriptRoot 'Prepare-ReleaseFolder.ps1') @projection
$sourceEvidence=Join-Path $evidence 'Source'
& $python (Join-Path $PSScriptRoot 'Audit-FinalFolder.py') --folder $destination --source $project --architecture x64 --evidence $sourceEvidence
if($LASTEXITCODE -ne 0){throw 'The projected source audit or independent build failed. Installer preparation stopped.'}
$inventory=Join-Path $evidence 'FolderInventory.json'
& (Join-Path $destination 'Info\Tests\Verify-Package.ps1') -AppDirectory $destination -ReportPath $inventory
if((Get-Content -LiteralPath $inventory -Raw -Encoding UTF8 | ConvertFrom-Json).passed -ne $true){
    throw 'The projected folder inventory failed. Installer preparation stopped.'
}
& (Join-Path $project 'installer\Build-Installer.ps1') -PayloadDirectory $destination -OutputDirectory $release -TargetArchitecture x64 -CompilerPath $compiler -CertificateThumbprint $thumbprint
$build=Get-Content -LiteralPath ([IO.Path]::ChangeExtension($setup,'.build.json')) -Raw -Encoding UTF8 | ConvertFrom-Json
if(-not $build.passed -or $build.applicationSha256 -ne $appHash -or
   $build.installerSha256 -ne (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash){
    throw 'The produced installer and build report must identify the reviewed application and exact Setup bytes.'
}
Write-Output ('Prepared x64 folder: '+$destination)
Write-Output ('Prepared x64 Setup: '+$setup)
Write-Output ('Pending: installer acceptance and final index. Private evidence: '+$evidence)
