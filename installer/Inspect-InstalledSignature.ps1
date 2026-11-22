#requires -Version 5.1
# Editor: YRT-GPT. Reads an installed test executable's signature without changing trust.
param([Parameter(Mandatory=$true)][string]$FilePath,[string]$ExpectedThumbprint='829F1791163A1EEEF649844EAC79A294CCB7B82A')
$ErrorActionPreference='Stop'
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'signing\Test-OwnedSignature.ps1')
$signature=Get-AuthenticodeSignature -LiteralPath $FilePath
$integrity=Test-YrtOwnedSignature -FilePath $FilePath -ExpectedThumbprint $ExpectedThumbprint
$passed=$integrity.passed
[ordered]@{passed=[bool]$passed;status=[string]$signature.Status;subject=if($signature.SignerCertificate){$signature.SignerCertificate.Subject}else{$null};thumbprint=if($signature.SignerCertificate){$signature.SignerCertificate.Thumbprint}else{$null};sha256=(Get-FileHash -LiteralPath $FilePath -Algorithm SHA256).Hash;version=[Diagnostics.FileVersionInfo]::GetVersionInfo($FilePath).FileVersion;cmsSignatureValid=$integrity.cmsSignatureValid;peDigestMatches=$integrity.peDigestMatches;trustedTimestampObtained=$false;trustChanged=$false}|ConvertTo-Json
if(-not $passed){exit 1}
