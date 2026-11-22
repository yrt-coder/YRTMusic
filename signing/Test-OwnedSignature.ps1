#requires -Version 5.1
# YRT-GPT. Pinned cryptographic integrity is separate from machine certificate trust.
function Test-YrtOwnedSignature {
    param([Parameter(Mandatory=$true)][string]$FilePath,[string]$ExpectedThumbprint='829F1791163A1EEEF649844EAC79A294CCB7B82A')
    Add-Type -AssemblyName System.Security
    if(-not ('YrtReleaseSigning.AuthenticodeVerifier' -as [type])){Add-Type -Path (Join-Path $PSScriptRoot 'AuthenticodeVerifier.cs') -ReferencedAssemblies System.dll,System.Core.dll,System.Security.dll}
    if(-not ('YrtReleaseSigning.TimestampVerifier' -as [type])){Add-Type -Path (Join-Path $PSScriptRoot 'TimestampVerifier.cs') -ReferencedAssemblies System.dll,System.Core.dll,System.Security.dll}
    $file=[IO.Path]::GetFullPath($FilePath)
    $windows=Get-AuthenticodeSignature -LiteralPath $file
    $integrity=[YrtReleaseSigning.AuthenticodeVerifier]::Verify($file,$ExpectedThumbprint)
    $timestamp=[YrtReleaseSigning.TimestampVerifier]::Inspect($file)
    $certificate=$windows.SignerCertificate
    $now=[DateTime]::UtcNow
    $blockedStatus=@('HashMismatch','NotSigned','NotSupportedFileFormat','Incompatible') -contains [string]$windows.Status
    $passed=-not $blockedStatus -and $certificate -and $certificate.Thumbprint -eq $ExpectedThumbprint -and $certificate.Subject -eq 'CN=YRT-GPT' -and $now -ge $certificate.NotBefore.ToUniversalTime() -and $now -le $certificate.NotAfter.ToUniversalTime() -and $integrity.CmsSignatureValid -and $integrity.AuthenticodeFileDigestMatches -and $integrity.SignerCommonName -eq 'YRT-GPT' -and $timestamp.TimestampKind -eq 'None'
    return [pscustomobject]@{passed=[bool]$passed;windowsSignatureStatus=[string]$windows.Status;windowsStatusMessage=[string]$windows.StatusMessage;windowsTrustEstablished=($windows.Status -eq 'Valid');signerThumbprint=$integrity.SignerThumbprint;cmsSignatureValid=$integrity.CmsSignatureValid;peDigestMatches=$integrity.AuthenticodeFileDigestMatches;trustedTimestampObtained=$false;trustStoreChanged=$false;sha256=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash}
}
