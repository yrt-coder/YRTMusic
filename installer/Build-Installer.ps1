#requires -Version 5.1
# Editor: YRT-GPT. Builds an installer locally; never publishes a GitHub release.
param(
    [Parameter(Mandatory=$true)][string]$PayloadDirectory,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [string]$CompilerPath,
    [ValidateSet("x64")][string]$TargetArchitecture="x64",
    [string]$SigningScript,
    [string]$CertificateThumbprint='829F1791163A1EEEF649844EAC79A294CCB7B82A',
    [switch]$NoSign,
    [switch]$AllowDevelopmentPayload,
    [string]$LocalTrialReport
)
$ErrorActionPreference='Stop'
if(-not $CompilerPath){
    $compilerCommand=Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if($compilerCommand){$CompilerPath=$compilerCommand.Source}else{throw 'Provide -CompilerPath for the reviewed original Inno Setup 6.7.4 compiler.'}
}
if(-not $SigningScript){$SigningScript=Join-Path $PSScriptRoot '..\signing\Sign-InstallerFile.ps1'}
$root=Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'tests\ComponentBundle.ps1')
. (Join-Path $PSScriptRoot 'Get-PeArchitecture.ps1')
. (Join-Path $root 'signing\Test-OwnedSignature.ps1')
. (Join-Path $root 'release-docs\ReviewApproval.ps1')
$payload=[IO.Path]::GetFullPath($PayloadDirectory).TrimEnd('\')
$output=[IO.Path]::GetFullPath($OutputDirectory).TrimEnd('\')
$compiler=[IO.Path]::GetFullPath($CompilerPath)
$history=Get-Content -LiteralPath (Join-Path $root 'assets\ChangeLog.json') -Raw -Encoding UTF8|ConvertFrom-Json
$version=[string]$history.currentVersion
$application=Join-Path $payload 'YRTMusic.exe'
. (Join-Path $root 'release-docs/Publication.ps1')
$publication=Read-YrtPublication $history
$localTrial = -not [string]::IsNullOrWhiteSpace($LocalTrialReport)
if($localTrial -and ($publication.published -or $NoSign -or $AllowDevelopmentPayload -or $output -match '[\\/]Releases[\\/]')){
    throw 'A local trial is an unpublished, signed build produced outside the Releases directory.'
}
foreach($required in @($application,(Join-Path $payload 'YRTMusic.exe.config'),(Join-Path $payload 'README.txt'),(Join-Path $payload 'Info'),(Join-Path $payload 'Components'),$compiler)){
    if(-not (Test-Path -LiteralPath $required)){throw ('Missing installer input: '+$required)}
}
if($output -eq $payload -or $output.StartsWith($payload+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'The installer output must be outside its own payload.'}
$metadata=[Diagnostics.FileVersionInfo]::GetVersionInfo($application)
$payloadVersion = [version]::Parse($metadata.FileVersion)
if(-not $AllowDevelopmentPayload -and ($payloadVersion.Revision -ne 0 -or $payloadVersion.ToString(3) -ne $version)){throw 'The payload version does not match the current changelog.'}
if($AllowDevelopmentPayload -and $output -match '[\\/]Releases[\\/]'){throw 'Development payloads cannot be placed in the Releases output tree.'}
[void](Test-PerMonitorV2Configuration (Join-Path $payload 'YRTMusic.exe.config'))
$components=Join-Path $payload 'Components'
$bundle=Test-ComponentBundle -ComponentsDirectory $components
$browserComponent=@($bundle.components|Where-Object{$_.id -eq 'Browser'})[0]
$browserMetadata=Get-Content -LiteralPath (Join-Path $components 'Browser\Component.json') -Raw -Encoding UTF8|ConvertFrom-Json
if([string]$browserMetadata.architecture -ne $TargetArchitecture){throw 'The selected installer architecture differs from its reviewed browser component.'}
$applicationArchitecture=Get-PeArchitecture $application
$hostArchitecture=Get-PeArchitecture (Join-Path $components 'Browser\YrtBrowserHost.exe')
foreach($managedInput in @($applicationArchitecture,$hostArchitecture)){
    if($managedInput.executionArchitecture -ne $TargetArchitecture){throw 'The application or private host PE/CLR execution architecture does not match the installer target.'}
}
$youtubeMetadata=Get-Content -LiteralPath (Join-Path $components 'YouTube\component-manifest.json') -Raw -Encoding UTF8|ConvertFrom-Json
$javascriptExecutable=if($youtubeMetadata.javaScriptRuntime){[string]$youtubeMetadata.javaScriptRuntime.executable}else{'deno.exe'}
$nativePaths=@('Browser\WebView2Loader.dll',([string]$browserMetadata.runtimeDirectory+'\msedgewebview2.exe'),'YouTube\yt-dlp.exe',('YouTube\'+$javascriptExecutable),'YouTube\ffmpeg.exe','YouTube\ffprobe.exe')
# runtimeDirectory is relative to Browser, while every other path is bundle-relative.
$nativePaths[1]='Browser\'+$nativePaths[1]
foreach($relative in $nativePaths){if((Get-PeArchitecture (Resolve-ComponentPath $components $relative)).nativeArchitecture -ne $TargetArchitecture){throw ('A native dependency does not match the installer target: '+$relative)}}

$browserTerms=Resolve-ComponentPath $components ([string]$browserComponent.installerTermsPath)
$excluded=@(Get-ChildItem -LiteralPath $payload -Recurse -File -Force|Where-Object{-not $_.FullName.StartsWith($components+'\',[StringComparison]::OrdinalIgnoreCase) -and ($_.Extension.ToLowerInvariant() -in @('.mp3','.wav','.aac','.m4a','.flac','.ogg','.pfx','.p12','.key','.zip','.yrtc','.yrti','.part') -or $_.FullName -match '[\\/](\.cache|data|chrome-profile|incoming)[\\/]')})
$excludedDirectories=@(Get-ChildItem -LiteralPath $payload -Recurse -Directory -Force|Where-Object{-not $_.FullName.StartsWith($components+'\',[StringComparison]::OrdinalIgnoreCase) -and $_.Name -in @('.cache','data','chrome-profile','incoming')})
if($excluded.Count -or $excludedDirectories.Count){throw 'The installer payload contains runtime cache, user data, test music, an archive or a private key. Prepare a fresh public folder without copying runtime directories.'}
$compilerSignature=Get-AuthenticodeSignature -LiteralPath $compiler
if($compilerSignature.Status -ne 'Valid' -or $compilerSignature.SignerCertificate.Subject -notlike '*Pyrsys B.V.*'){throw 'The Inno compiler publisher signature is not valid.'}
$hostRuntimeVerified=$false
$networkStatus='NotPerformed';$networkPerformed=$false;$networkComplete=$false
if(-not $NoSign){
    if(-not (Test-Path -LiteralPath $SigningScript -PathType Leaf)){throw 'The offline signing callback is missing.'}
    $applicationSignature=Get-AuthenticodeSignature -LiteralPath $application
    $applicationIntegrity=Test-YrtOwnedSignature -FilePath $application -ExpectedThumbprint $CertificateThumbprint
    if(-not $applicationIntegrity.passed){throw 'The payload must carry the pinned cryptographically valid YRT-GPT signature.'}
    if($localTrial){
        $trial = Get-Content -LiteralPath $LocalTrialReport -Raw -Encoding UTF8 | ConvertFrom-Json
        $appHash = (Get-FileHash -LiteralPath $application -Algorithm SHA256).Hash
        if($trial.passed -ne $true -or $trial.executionScope -ne 'ActualWindowsHost' -or
           $trial.applicationSha256 -ne $appHash -or $trial.applicationSha256After -ne $appHash){
            throw 'The local trial requires a passing actual-Windows report for its exact signed executable.'
        }
        $hostRuntimeVerified=$true
    }else{
    $projectionPath=Join-Path $payload 'Info\Verification\PublicProjection.json'
    if(-not (Test-Path -LiteralPath $projectionPath -PathType Leaf)){throw 'A signed release installer requires the reviewed public-folder projection record.'}
    $projection=Get-Content -LiteralPath $projectionPath -Raw -Encoding UTF8|ConvertFrom-Json
    $appHash=(Get-FileHash -LiteralPath $application -Algorithm SHA256).Hash
    if(-not $projection.passed -or [string]$projection.exeSha256 -ne $appHash -or [string]$projection.componentManifestSha256 -ne $bundle.manifestSha256 -or $projection.applicationVersion -ne $version -or $projection.targetArchitecture -ne 'x64' -or $projection.targetArchitectureRuntimeExecuted -ne $true){throw 'The public projection does not match this signed and tested x64 app and complete component bundle.'}
    $reviewPath=Join-Path $payload 'Info\Verification\ReviewApproval.json'
    [void](Read-X64ReviewApproval -ApprovalPath $reviewPath -ApplicationSha256 $appHash)
    if($projection.userReviewApprovalSha256 -ne (Get-FileHash -LiteralPath $reviewPath -Algorithm SHA256).Hash){throw 'The final user review record differs from the one used in the audited projection.'}
    $hostRuntimeVerified=$true
    $networkStatus=[string]$projection.networkAcceptanceStatus;$networkPerformed=$projection.networkAcceptancePerformed -eq $true;$networkComplete=$projection.requiredNetworkAcceptanceComplete -eq $true
    }
}
$base='YRTMusic-Setup-v'+$version+'-'+$TargetArchitecture
if($localTrial){$base+='-Trial'}
if($NoSign){$base+='-unsigned'}
if($AllowDevelopmentPayload){$base+='-development'}
$setup=Join-Path $output ($base+'.exe')
if((Test-Path -LiteralPath $setup) -or (Test-Path -LiteralPath ([IO.Path]::ChangeExtension($setup,'.build.json')))){
    throw 'Inspect and preserve an existing Setup or build record before producing another installer.'
}
New-Item -ItemType Directory -Path $output -Force|Out-Null
$job=Join-Path $PSScriptRoot ('build-tmp\'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $job -Force|Out-Null
$evidence=Join-Path $PSScriptRoot 'signing-evidence'
New-Item -ItemType Directory -Path $evidence -Force|Out-Null
$arguments=@('/Qp',('/DPayloadRoot='+$payload),('/DReleaseOutput='+$output),('/DAppVersion='+$version),('/DTargetArchitecture='+$TargetArchitecture),('/DOutputBase='+$base),('/DBrowserTermsPath='+$browserTerms),('/DBrowserRuntimeRelativePath=Components\Browser\'+[string]$browserMetadata.runtimeDirectory))
if(-not $NoSign){
    $powershell=Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $command='$q'+$powershell+'$q -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $q'+[IO.Path]::GetFullPath($SigningScript)+'$q -FilePath $f -CertificateThumbprint '+$CertificateThumbprint+' -BuildRoot $q'+$root+'$q -OutputRoot $q'+$output+'$q -ReportDirectory $q'+$evidence+'$q'
    $arguments+=@('/DSignedBuild=1',('/Syrtgpt='+$command))
}
$arguments+=(Join-Path $PSScriptRoot 'YRTMusic.iss')
function Quote-Native([string]$value){'"'+[Regex]::Replace([Regex]::Replace($value,'(\\*)"','$1$1\"'),'(\\+)$','$1$1')+'"'}
$start=New-Object Diagnostics.ProcessStartInfo
$start.FileName=$compiler
$start.Arguments=($arguments|ForEach-Object{Quote-Native $_}) -join ' '
$start.WorkingDirectory=$PSScriptRoot
$start.UseShellExecute=$false;$start.CreateNoWindow=$true
$start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
$start.EnvironmentVariables['TEMP']=$job;$start.EnvironmentVariables['TMP']=$job
# The x86 compiler's signer uses Windows PowerShell, not inherited PS7 modules.
# Limit this child environment only; do not change machine/user module paths.
$start.EnvironmentVariables['PSModulePath']=Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\Modules'
$process=New-Object Diagnostics.Process
$process.StartInfo=$start
$began=[DateTimeOffset]::UtcNow
if(-not $process.Start()){throw 'The installer compiler did not start.'}
$stdout=$process.StandardOutput.ReadToEndAsync();$stderr=$process.StandardError.ReadToEndAsync()
$process.WaitForExit();$exitCode=$process.ExitCode
$log=$stdout.GetAwaiter().GetResult()+$stderr.GetAwaiter().GetResult()
$log|Set-Content -LiteralPath (Join-Path $job 'Compiler.log') -Encoding UTF8
if($exitCode -ne 0){throw ('Inno Setup compile failed: '+$exitCode+[Environment]::NewLine+$log)}
if(-not (Test-Path -LiteralPath $setup)){throw 'The compiler returned zero without its expected installer.'}
$signature=Get-AuthenticodeSignature -LiteralPath $setup
if(-not $NoSign){$setupIntegrity=Test-YrtOwnedSignature -FilePath $setup -ExpectedThumbprint $CertificateThumbprint;if(-not $setupIntegrity.passed){throw 'The final pinned installer CMS or complete PE digest did not validate.'}}
$setupArchitecture=Get-PeArchitecture $setup
$record=[ordered]@{
    schemaVersion=1;editor='YRT-GPT';version=$version;targetArchitecture=$TargetArchitecture;applicationExecutionArchitecture=$applicationArchitecture.executionArchitecture;installerBootstrapArchitecture=$setupArchitecture.executionArchitecture;architectureCandidate=$false;targetArchitectureRuntimeExecuted=$hostRuntimeVerified;startedAtUtc=$began.ToString('o');completedAtUtc=[DateTimeOffset]::UtcNow.ToString('o')
    networkAcceptanceStatus=$networkStatus;networkAcceptancePerformed=$networkPerformed;requiredNetworkAcceptanceComplete=$networkComplete;installerExecutedByThisBuild=$false
    publicationStatus=$publication.status;formalReleaseDate=$publication.date;githubReleaseId=$publication.releaseId;publishedAtUtc=$publication.publishedAtUtc;passed=$true;compilerVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo($compiler).FileVersion
    compilerSha256=(Get-FileHash -LiteralPath $compiler -Algorithm SHA256).Hash
    applicationSha256=(Get-FileHash -LiteralPath $application -Algorithm SHA256).Hash
    installer=$setup;installerSha256=(Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash;installerBytes=(Get-Item -LiteralPath $setup).Length
    signed=(-not $NoSign);signedUninstaller=(-not $NoSign);developmentPayload=[bool]$AllowDevelopmentPayload
    localTrial=$localTrial;windowsSignatureStatus=[string]$signature.Status;signerThumbprint=if($signature.SignerCertificate){$signature.SignerCertificate.Thumbprint}else{$null}
    payloadDirectory=$payload;temporaryDirectory=$job;signingEvidenceDirectory=$evidence
    componentManifestSha256=$bundle.manifestSha256;componentFileCount=$bundle.fileCount;vendorFilesResigned=$false;perMonitorV2ConfigurationIncluded=$true;win10RuntimeAccessRuleIncluded=$true;windows10RuntimeExecutionVerified=$false
    compilerExitCode=$exitCode;githubPublished=$publication.published;timestampRequested=$false;rootCertificateImported=$false
}
$record|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $job 'BuildRecord.private.json') -Encoding UTF8
$publicRecord=[ordered]@{
    schemaVersion=1;editor='YRT-GPT';version=$version;targetArchitecture=$TargetArchitecture;applicationExecutionArchitecture=$applicationArchitecture.executionArchitecture;installerBootstrapArchitecture=$setupArchitecture.executionArchitecture;architectureCandidate=$false;targetArchitectureRuntimeExecuted=$hostRuntimeVerified;startedAtUtc=$record.startedAtUtc;completedAtUtc=$record.completedAtUtc
    networkAcceptanceStatus=$networkStatus;networkAcceptancePerformed=$networkPerformed;requiredNetworkAcceptanceComplete=$networkComplete;installerExecutedByThisBuild=$false
    publicationStatus=$publication.status;formalReleaseDate=$publication.date;githubReleaseId=$publication.releaseId;publishedAtUtc=$publication.publishedAtUtc;passed=$true;compilerVersion=$record.compilerVersion;compilerSha256=$record.compilerSha256
    applicationSha256=$record.applicationSha256;installer=($base+'.exe');installerSha256=$record.installerSha256;installerBytes=$record.installerBytes
    signed=$record.signed;signedUninstaller=$record.signedUninstaller;developmentPayload=$record.developmentPayload
    localTrial=$record.localTrial;windowsSignatureStatus=$record.windowsSignatureStatus;signerThumbprint=$record.signerThumbprint
    compilerExitCode=$exitCode;githubPublished=$publication.published;timestampRequested=$false;rootCertificateImported=$false
    componentManifestSha256=$bundle.manifestSha256;componentFileCount=$bundle.fileCount;vendorFilesResigned=$false;perMonitorV2ConfigurationIncluded=$true;win10RuntimeAccessRuleIncluded=$true;windows10RuntimeExecutionVerified=$false
    privacyNote='Public build summary. Machine-specific input, temporary and signing-log paths are retained only in private local build evidence.'
}
$publicRecord|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $output ($base+'.build.json')) -Encoding UTF8
Write-Output $setup
