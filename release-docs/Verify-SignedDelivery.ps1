param([string]$OutputsDirectory,[string]$SigningSourceDirectory,[string]$ReportPath)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Security
if(-not ('YrtReleaseSigning.AuthenticodeVerifier' -as [type])){
    Add-Type -Path (Join-Path $SigningSourceDirectory 'AuthenticodeVerifier.cs') -ReferencedAssemblies System.dll,System.Core.dll,System.Security.dll
}
if(-not ('YrtReleaseSigning.TimestampVerifier' -as [type])){
    Add-Type -Path (Join-Path $SigningSourceDirectory 'TimestampVerifier.cs') -ReferencedAssemblies System.dll,System.Core.dll,System.Security.dll
}
$checks=@();$thumb='829F1791163A1EEEF649844EAC79A294CCB7B82A'
foreach($relative in @('YRTMusic_v1.4.0-x64\YRTMusic.exe','YRTMusic_v1.4.0-x64\Components\Browser\YrtBrowserHost.exe','Releases\v1.4.0\YRTMusic-Setup-v1.4.0-x64.exe')){
        $file=Join-Path $OutputsDirectory $relative
        $signature=[YrtReleaseSigning.AuthenticodeVerifier]::Verify($file,$thumb)
        $time=[YrtReleaseSigning.TimestampVerifier]::Inspect($file)
        $passed=$signature.CmsSignatureValid -and $signature.AuthenticodeFileDigestMatches -and $signature.SignerCommonName -eq 'YRT-GPT' -and $time.TimestampKind -eq 'None'
        $checks+=@([ordered]@{file=$relative.Replace('\','/');passed=$passed;sha256=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash;signer=$signature.SignerCommonName;cmsSignatureValid=$signature.CmsSignatureValid;peDigestMatches=$signature.AuthenticodeFileDigestMatches;trustedTimestampObtained=$false})
        if(-not $passed){throw ('Actual signed file verification failed: '+$relative)}
}
$report=[ordered]@{schemaVersion=1;editor='YRT-GPT';passed=$true;checkedAtUtc=[DateTimeOffset]::UtcNow.ToString('o');checks=$checks;scope='Independent CMS signature and complete PE digest of all own application, private browser host and Setup files. No signing, trust-store changes, timestamp requests or executable launch.'}
$report|ConvertTo-Json -Depth 8|Set-Content -LiteralPath $ReportPath -Encoding UTF8
Write-Output ('Verified signed files: '+$checks.Count)
