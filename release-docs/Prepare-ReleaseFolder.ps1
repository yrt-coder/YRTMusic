#requires -Version 5.1
# YRT-GPT. Explicit public file projection; never recurse through a runtime folder.
param(
    [Parameter(Mandatory=$true)][string]$SignedRuntimeDirectory,
    [Parameter(Mandatory=$true)][string]$DestinationDirectory,
    [Parameter(Mandatory=$true)][string]$VerificationSummaryPath,
    [Parameter(Mandatory=$true)][string]$ComponentsDirectory,
    [Parameter(Mandatory=$true)][string]$ReviewApprovalPath,
    [string]$ComponentManifestPath,
    [string]$SourceDirectory,
    [string]$SupportSourceDirectory,
    [string]$AnnotationEvidenceDirectory,
    [string]$FullSongFormatsSummaryPath
)
$ErrorActionPreference='Stop'
if(-not $SourceDirectory){$SourceDirectory=Split-Path -Parent $PSScriptRoot}
$source=[IO.Path]::GetFullPath($SourceDirectory).TrimEnd('\')
if(-not $SupportSourceDirectory){$SupportSourceDirectory=Join-Path (Split-Path -Parent (Split-Path -Parent $source)) 'outputs\YRTMusic_v1.3.5.1-x64\Info\Source'}
$support=[IO.Path]::GetFullPath($SupportSourceDirectory).TrimEnd('\')
function Resolve-OwnSource([string]$path){
    if(Test-Path -LiteralPath $path){return $path}
    if($path.StartsWith($source+'\',[StringComparison]::OrdinalIgnoreCase)){
        $relative=$path.Substring($source.Length+1)
        if($relative -match '^(browser-component|youtube-component|multiarch)[\\/]'){
            $candidate=Join-Path $support $relative
            if(Test-Path -LiteralPath $candidate){return $candidate}
        }
    }
    return $path
}
. (Join-Path $source 'tests\ComponentBundle.ps1')
. (Join-Path $PSScriptRoot 'ReviewApproval.ps1')
$runtime=[IO.Path]::GetFullPath($SignedRuntimeDirectory).TrimEnd('\')
$destination=[IO.Path]::GetFullPath($DestinationDirectory).TrimEnd('\')
if($runtime -eq $destination -or $destination.StartsWith($runtime+'\',[StringComparison]::OrdinalIgnoreCase) -or $runtime.StartsWith($destination+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Runtime and public output must be separate directory trees.'}
if((Test-Path -LiteralPath $destination) -and @(Get-ChildItem -LiteralPath $destination -Force).Count){throw 'Choose a new or empty public folder; existing user files are never removed.'}

function Read-Record([string]$path){
    $text=Get-Content -LiteralPath $path -Raw -Encoding UTF8
    if((Get-Command ConvertFrom-Json).Parameters.ContainsKey('DateKind')){return ConvertFrom-Json -InputObject $text -DateKind String}
    if($PSVersionTable.PSVersion.Major -ge 7){throw 'Use Windows PowerShell 5.1 or PowerShell 7.5+ so JSON timestamps remain strings.'}
    return ConvertFrom-Json -InputObject $text
}
function Copy-One([string]$from,[string]$to){
    $from=Resolve-OwnSource $from
    if(-not (Test-Path -LiteralPath $from -PathType Leaf)){throw ('Missing release input: '+$from)}
    if((Get-Item -LiteralPath $from -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Reparse-point inputs are not release source files.'}
    New-Item -ItemType Directory -Path (Split-Path -Parent $to) -Force|Out-Null
    Copy-Item -LiteralPath $from -Destination $to
}
function Copy-Top([string]$from,[string]$to,[string[]]$extensions){
    $from=Resolve-OwnSource $from
    if(-not (Test-Path -LiteralPath $from -PathType Container)){return}
    foreach($file in Get-ChildItem -LiteralPath $from -File -Force){
        if($extensions -contains $file.Extension.ToLowerInvariant() -and $file.Name -notmatch '[^\x20-\x7e]'){Copy-One $file.FullName (Join-Path $to $file.Name)}
    }
}
function Public-Record($value){
    if($null -eq $value){return $null}
    if($value -is [string]){
        if($value -match '^[a-zA-Z]:[\\/]'){return [IO.Path]::GetFileName($value.TrimEnd('\','/'))}
        $clean=[Regex]::Replace($value,'(?i)[a-z]:[\\/](?:Users|Documents and Settings|[^\s"<>]+[\\/](?:Documents|LocalCache))[\\/][^\r\n"<>]+','[local path omitted]')
        return [Regex]::Replace($clean,'(?i)https?://(?:127\.0\.0\.1|localhost|\[::1\])(?::\d+)?/[^\s"<>]+','[local playback URL omitted]')
    }
    if($value -is [System.Collections.IDictionary]){$copy=[ordered]@{};foreach($key in $value.Keys){$copy[$key]=Public-Record $value[$key]};return $copy}
    if($value -is [pscustomobject]){$copy=[ordered]@{};foreach($property in $value.PSObject.Properties){$copy[$property.Name]=Public-Record $property.Value};return $copy}
    if($value -is [System.Collections.IEnumerable]){$copy=@(foreach($item in $value){Public-Record $item});return ,$copy}
    return $value
}
function Write-Record([string]$path,$record){
    New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force|Out-Null
    $json=$record|ConvertTo-Json -Depth 60
    [IO.File]::WriteAllText($path,$json+[Environment]::NewLine,(New-Object Text.UTF8Encoding($false)))
}

$exe=Join-Path $runtime 'YRTMusic.exe'
if(-not(Test-Path -LiteralPath $exe -PathType Leaf)){throw 'The final signed executable is missing.'}
$hash=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
$reviewApproval=Read-X64ReviewApproval -ApprovalPath $ReviewApprovalPath -ApplicationSha256 $hash
$history=Read-Record (Join-Path $source 'assets\ChangeLog.json')
. (Join-Path $PSScriptRoot 'Publication.ps1')
$publication=Read-YrtPublication $history
$version=[string]$history.currentVersion
$payloadVersion = [version]::Parse([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion)
if($payloadVersion.Revision -ne 0 -or $payloadVersion.ToString(3) -ne $version){throw 'The final executable and current changelog version disagree.'}
$signingPath=Join-Path $runtime 'Info\Signing.json'
$signing=Read-Record $signingPath
if(-not $signing.passed -or [string]$signing.executableSha256 -ne $hash -or [string]$signing.applicationVersion -ne $payloadVersion.ToString()){throw 'The actual successful signing record does not match the final executable.'}
if($signing.timestampRequested -or $signing.privateKeyExported -or $signing.installedIntoRootOrTrustedPublisher){throw 'The signing record violates this release policy.'}
$verification=Read-Record ([IO.Path]::GetFullPath($VerificationSummaryPath))
if([string]$verification.applicationSha256 -ne $hash -or
   $verification.passed -ne $true -or $verification.executionScope -ne 'ActualWindowsHost' -or
   $verification.applicationVersion -ne '1.4.0' -or $verification.targetArchitecture -ne 'x64' -or
   $verification.publicationStatus -ne $publication.status -or $verification.formalReleaseDate -ne $publication.date -or
   $verification.githubReleaseId -ne $publication.releaseId -or $verification.publishedAtUtc -ne $publication.publishedAtUtc -or
   $verification.sameArtifactChecksPassed -lt 1){
    throw 'The verification summary must record actual successful x64 host checks for this exact v1.4.0 executable.'
}

$configuration=Join-Path $runtime 'YRTMusic.exe.config'
[void](Test-PerMonitorV2Configuration $configuration)
$bundle=Test-ComponentBundle -ComponentsDirectory $ComponentsDirectory -ManifestPath $ComponentManifestPath
if([string]$verification.componentManifestSha256 -ne [string]$bundle.manifestSha256){throw 'The same-release verification summary must bind the complete Components/Manifest.json hash.'}
. (Join-Path $source 'installer\Get-PeArchitecture.ps1')
if((Get-PeArchitecture $exe).executionArchitecture -ne 'x64' -or
   (Read-Record (Join-Path $ComponentsDirectory 'Browser\Component.json')).architecture -ne 'x64' -or
   (Read-Record (Join-Path $ComponentsDirectory 'YouTube\component-manifest.json')).architecture -ne 'win-x64'){
    throw 'The application and complete component manifests must identify x64.'
}

if(@($history.entries).Count -ne 12){throw 'The expected version history has twelve entries.'}
$currentEntry=@($history.entries|Where-Object{$_.version -eq $version})
foreach($language in @('en','zh-CN','zh-TW')){
    if(@($currentEntry[0].changes.$language).Count -ne 4){throw ('Expected four localized changes: '+$language)}
}
foreach($entry in $history.entries){
    if($entry.version -eq '1.0'){
        if($entry.date -ne '2026-10-31' -or $entry.status -ne 'published' -or $entry.publishedAtUtc -ne '2026-10-31T05:09:48Z'){throw 'Preserve the actual original GitHub publication date for v1.0.'}
    }elseif($entry.version -eq '1.1'){
        if($entry.date -ne '2026-11-04' -or $entry.status -ne 'published' -or $entry.publishedAtUtc -ne '2026-11-04T09:15:12Z'){throw 'Preserve the actual original GitHub publication date for v1.1.'}
    }elseif($entry.version -ne $version -and ($null -ne $entry.date -or $entry.status -ne 'candidate')){throw 'Unpublished versions cannot have formal release dates.'}
}
$components=(Resolve-Path -LiteralPath $ComponentsDirectory).Path.TrimEnd('\')
if($components -eq $destination -or $components.StartsWith($destination+'\',[StringComparison]::OrdinalIgnoreCase) -or $destination.StartsWith($components+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Components input and public output must be separate trees.'}

New-Item -ItemType Directory -Path $destination -Force|Out-Null
$info=Join-Path $destination 'Info'
$code=Join-Path $info 'Source'
Copy-One $exe (Join-Path $destination 'YRTMusic.exe')
Copy-One $configuration (Join-Path $destination 'YRTMusic.exe.config')
Copy-One (Join-Path $components 'Manifest.json') (Join-Path $destination 'Components\Manifest.json')
foreach($entry in $bundle.files){Copy-One (Resolve-ComponentPath $components $entry.path) (Join-Path $destination ('Components\'+$entry.path))}
Copy-One (Join-Path $source 'release-docs\README.txt') (Join-Path $destination 'README.txt')
Write-Record (Join-Path $info 'Verification\ReviewApproval.json') $reviewApproval
foreach($language in @('en','zh-CN','zh-TW')){Copy-One (Join-Path $source ('release-docs\Manual.'+$language+'.txt')) (Join-Path $info ('Manual.'+$language+'.txt'))}
Copy-One (Join-Path $runtime 'Info\YRT-GPT.cer') (Join-Path $info 'YRT-GPT.cer')
Copy-One (Join-Path $source 'release-docs\LICENSE') (Join-Path $info 'LICENSE.txt')
Copy-One (Join-Path $source 'assets\ChangeLog.json') (Join-Path $info 'VersionHistory.json')
foreach($name in @('Signing.txt','Signing.zh-CN.txt','Signing.zh-TW.txt')){
    $path=Join-Path $runtime ('Info\'+$name)
    if(Test-Path -LiteralPath $path -PathType Leaf){Copy-One $path (Join-Path $info $name)}
}
$publicSigning=Public-Record $signing
$publicSigning.executable='YRTMusic.exe';$publicSigning.publicCertificate='Info/YRT-GPT.cer'
$publicSigning.recordPrivacyProjection=[ordered]@{applied=$true;sourceRecordSha256=(Get-FileHash -LiteralPath $signingPath -Algorithm SHA256).Hash;executableModified=$false;trustedTimestampAdded=$false;note='Only local path and transient playback URL details are omitted. Actual signature facts and timestamp strings are preserved.'}
Write-Record (Join-Path $info 'Signing.json') $publicSigning
Write-Record (Join-Path $info 'Verification\Signature.json') $publicSigning
Write-Record (Join-Path $info 'Verification\HostSummary.json') (Public-Record $verification)
$fullSongEvidenceIncluded=$false;$annotationImageIncluded=$false
if($FullSongFormatsSummaryPath){
    $fullSongEvidence=[IO.Path]::GetFullPath($FullSongFormatsSummaryPath)
    if(-not(Test-Path -LiteralPath $fullSongEvidence -PathType Leaf)){throw 'The explicitly selected full-song summary is missing.'}
}else{$fullSongEvidence=Join-Path $source 'qa\fullsong-formats\SelectedFullSongFormatsSummary.json'}
if(Test-Path -LiteralPath $fullSongEvidence -PathType Leaf){
    $fullSongRecord=Read-Record $fullSongEvidence
    if($fullSongRecord.passed -ne $true -or $fullSongRecord.privateMediaIncludedInThisSummary -ne $false){throw 'Only the clean successful full-song metadata summary can be projected.'}
    $matchingSong=@($fullSongRecord.packages|Where-Object{$_.architecture -eq 'x64' -and $_.applicationSha256 -eq $hash -and $_.passed -eq $true})
    if($matchingSong.Count -ne 1){throw 'The full-song metadata must bind this exact host executable.'}
    Copy-One $fullSongEvidence (Join-Path $info 'Verification\FullSongFormats.json')
    $fullSongEvidenceIncluded=$true
}
$annotationArchitecture='x64'
if($AnnotationEvidenceDirectory){
    $annotationDirectory=[IO.Path]::GetFullPath($AnnotationEvidenceDirectory)
    foreach($required in @('AnnotationContactSheet.png','AnnotationReview.json')){
        if(-not(Test-Path -LiteralPath (Join-Path $annotationDirectory $required) -PathType Leaf)){throw 'The explicitly selected annotation evidence is incomplete.'}
    }
}else{$annotationDirectory=Join-Path $source ('qa\ui\final-r2-'+$annotationArchitecture+'\Annotations\Evidence')}
$annotationImage=Join-Path $annotationDirectory 'AnnotationContactSheet.png'
$annotationRecordPath=Join-Path $annotationDirectory 'AnnotationReview.json'
if(Test-Path -LiteralPath $annotationImage -PathType Leaf){
    $captureHash=$null;$captureReportHash=$null
    if(Test-Path -LiteralPath $annotationRecordPath -PathType Leaf){
        $annotationRecord=Read-Record $annotationRecordPath
        if($annotationRecord.passed -ne $true -or $annotationRecord.applicationVersion -ne $version){throw 'The selected annotation report did not pass for this application version.'}
        $captureHash=[string]$annotationRecord.applicationSha256
        if($captureHash -ne $hash){throw 'The annotation evidence belongs to different application bytes.'}
        $captureReportHash=(Get-FileHash -LiteralPath $annotationRecordPath -Algorithm SHA256).Hash
    }
    Copy-One $annotationImage (Join-Path $info 'Verification\Annotations.png')
    Write-Record (Join-Path $info 'Verification\Annotations.json') ([ordered]@{editor='YRT-GPT';retainedNoteIds=@('N01','N08','N10');image='Annotations.png';imageSha256=(Get-FileHash -LiteralPath $annotationImage -Algorithm SHA256).Hash;captureArchitecture=$annotationArchitecture;captureApplicationSha256=$captureHash;captureReportSha256=$captureReportHash;packageArchitecture='x64';scope='Native-resolution explanatory annotation crops from the exact x64 application, without user paths.'})
    $annotationImageIncluded=$true
}

$vmPerformed=[bool]$verification.virtualMachineAcceptancePerformed
$vmPassed=[bool]$verification.virtualMachineAcceptancePassed
$networkStatus=[string]$verification.networkAcceptanceStatus
if([string]::IsNullOrWhiteSpace($networkStatus)){$networkStatus='NotPerformed'}
$networkPerformed=$verification.networkAcceptancePerformed -eq $true
$networkComplete=$verification.requiredNetworkAcceptanceComplete -eq $true -and $networkPerformed -and $networkStatus -ne 'DeferredByUserNetworkCheck'
Write-Record (Join-Path $info 'Verification\ReleaseStatus.json') ([ordered]@{
    schemaVersion=1;editor='YRT-GPT';applicationVersion=$version;exeSha256=$hash
    hostVerificationPassed=$true;preparationChecksPassed=$true;targetArchitectureRuntimeExecuted=$true;architectureCandidate=$false;virtualMachineAcceptancePerformed=$vmPerformed;virtualMachineAcceptancePassed=$vmPassed
    status=if($publication.published){'PublishedReleaseHostVerified'}else{'UnpublishedCandidateHostVerified'}
    publicationStatus=$publication.status;formalReleaseDate=$publication.date;githubReleaseId=$publication.releaseId;publishedAtUtc=$publication.publishedAtUtc;virtualMachineAcceptanceRequired=$false;virtualMachineStatus='NotPerformed'
    networkAcceptanceStatus=$networkStatus;networkAcceptancePerformed=$networkPerformed;requiredNetworkAcceptanceComplete=$networkComplete;finalAcceptanceComplete=$networkComplete
    applicationZipCreated=$false;githubPublished=$publication.published;userRuntimeCopied=$false
})

Copy-Top (Join-Path $source 'src') (Join-Path $code 'src') @('.cs','.manifest','.config')
Copy-Top (Join-Path $source 'assets') (Join-Path $code 'assets') @('.ico','.png','.svg','.json')
foreach($name in @('GenerateIcon.ps1','OriginalDesign.txt')){Copy-One (Join-Path $source ('assets\'+$name)) (Join-Path $code ('assets\'+$name))}
Copy-One (Join-Path $source 'build.ps1') (Join-Path $code 'build.ps1')
if(Test-Path -LiteralPath (Join-Path $source 'release.json') -PathType Leaf){
    Copy-One (Join-Path $source 'release.json') (Join-Path $code 'release.json')
}
Copy-One (Join-Path $source 'SourceREADME.txt') (Join-Path $code 'README.txt')
Copy-One (Join-Path $source 'release-docs\LICENSE') (Join-Path $code 'LICENSE')
Copy-Top (Join-Path $source 'signing') (Join-Path $code 'signing') @('.cs','.ps1','.md')
Copy-Top (Join-Path $source 'installer') (Join-Path $code 'installer') @('.iss','.ps1','.py','.md','.txt')
Copy-Top (Join-Path $source 'installer\Languages') (Join-Path $code 'installer\Languages') @('.isl','.txt','.json')
Copy-Top (Join-Path $source 'release-docs') (Join-Path $code 'release-docs') @('.ps1','.py','.md','.txt')
Copy-One (Join-Path $source 'release-docs\LICENSE') (Join-Path $code 'release-docs\LICENSE')
Copy-One (Join-Path $source 'release-docs\gitignore.txt') (Join-Path $code '.gitignore')
foreach($qa in @('cache-qa','cache-server-qa','direct-audio-qa','proxy-audio-qa','cache-integration-qa','playback-qa','ui-qa','host-qa','progressive-qa','root-qa','volume-slider-qa','integrity-qa')){
    Copy-Top (Join-Path $source $qa) (Join-Path $code $qa) @('.cs','.ps1','.py')
    foreach($name in @('README.txt','README.md')){$path=Join-Path $source ($qa+'\'+$name);if(Test-Path -LiteralPath $path -PathType Leaf){Copy-One $path (Join-Path $code ($qa+'\'+$name))}}
}
foreach($name in @('Verify-Package.ps1','ComponentBundle.ps1')){Copy-One (Join-Path $source ('tests\'+$name)) (Join-Path $info ('Tests\'+$name))}
foreach($name in @('Components.Manifest.schema.json','ReleaseAcceptance.schema.json')){Copy-One (Join-Path $source ('tests\'+$name)) (Join-Path $info ('Tests\'+$name));Copy-One (Join-Path $source ('tests\'+$name)) (Join-Path $code ('tests\'+$name))}
Copy-Top (Join-Path $source 'tests') (Join-Path $code 'tests') @('.cs','.ps1','.py','.md','.txt')
Copy-Top (Join-Path $source 'formats') (Join-Path $code 'formats') @('.cs','.ps1','.py','.txt')
Copy-Top (Join-Path $source 'browser-component\host') (Join-Path $code 'browser-component\host') @('.cs','.csproj','.ps1','.manifest','.config','.md','.txt')
Copy-Top (Join-Path $source 'browser-component\bootstrap') (Join-Path $code 'browser-component\bootstrap') @('.ps1','.py','.md')
foreach($name in @('Provision-Browser.py','Finalize-ComponentManifest.py','BrowserComponent.lock.json','VendorFiles.lock.json','ComponentSourceRefs.json','UiTexts.json')){
    $path=Join-Path $source ('browser-component\'+$name)
    Copy-One $path (Join-Path $code ('browser-component\'+$name))
}
foreach($directory in @('audio-probe','settings-note-qa')){
    Copy-Top (Join-Path $source ('browser-component\'+$directory)) (Join-Path $code ('browser-component\'+$directory)) @('.cs','.ps1','.py','.md','.txt')
}
foreach($name in @('WebAudioUiTexts.json','SettingsNoteTexts.json')){Copy-One (Join-Path $source ('browser-component\'+$name)) (Join-Path $code ('browser-component\'+$name))}
Copy-Top (Join-Path $source 'youtube-component\qa') (Join-Path $code 'youtube-component\qa') @('.cs','.ps1','.py','.md','.txt')
# Windows Sandbox acceptance was cancelled by the user. Do not ship a pending-resume task.
Copy-Top (Join-Path $source 'browser-component\notices') (Join-Path $code 'browser-component\notices') @('.html','.txt')
Copy-Top (Join-Path $source 'youtube-component\src') (Join-Path $code 'youtube-component\src') @('.cs','.csproj','.config')
Copy-Top (Join-Path $source 'youtube-component\bootstrap') (Join-Path $code 'youtube-component\bootstrap') @('.ps1','.py','.md')
Copy-One (Join-Path $source 'youtube-component\bootstrap\README.txt') (Join-Path $code 'youtube-component\bootstrap\README.txt')
Copy-One (Join-Path $source 'youtube-component\bootstrap\downloads.lock.json') (Join-Path $code 'youtube-component\bootstrap\downloads.lock.json')
foreach($name in @('component-manifest.json','package-files.json')){Copy-One (Join-Path $components ('YouTube\'+$name)) (Join-Path $code ('youtube-component\'+$name))}
foreach($name in @('browser-component\host\YrtBrowserHost.cs','browser-component\host\Build-Host.ps1','src\YouTubeClient.cs','src\YouTubeModels.cs')){if(-not (Test-Path -LiteralPath (Join-Path $code $name) -PathType Leaf)){throw ('Required original component/application source was omitted: '+$name)}}
foreach($directory in @('browser-component','youtube-component')){foreach($name in @('README.txt','README.md')){$path=Join-Path $source ($directory+'\'+$name);if(Test-Path -LiteralPath $path -PathType Leaf){Copy-One $path (Join-Path $code ($directory+'\'+$name))}}}
foreach($name in @('CacheCoreAcceptance.cs','CacheGuardAcceptance.cs')){
    $path=Join-Path $source ('cache-qa\'+$name)
    if(Test-Path -LiteralPath $path -PathType Leaf){Copy-One $path (Join-Path $info ('Tests\Cache\'+$name))}
}

# Preserve current source-only tests without any media, raw reports, or run data.
# Presence of QA source is distinct from an actual same-binary executed result.
foreach($area in @('qa','root-qa')){
    $qaRoot=Join-Path $source $area
    if(-not(Test-Path -LiteralPath $qaRoot -PathType Container)){continue}
    foreach($file in Get-ChildItem -LiteralPath $qaRoot -Recurse -File -Force){
        if($file.Extension.ToLowerInvariant() -notin @('.cs','.ps1','.py')){continue}
        $relative=$file.FullName.Substring($qaRoot.Length+1)
        if($relative -match '(^|[\\/])(Evidence|Rebuild|bin|obj|__pycache__|build-tmp|signing-evidence)([\\/]|$)'){continue}
        Copy-One $file.FullName (Join-Path $code ($area+'\'+$relative))
    }
}
Copy-One (Join-Path $source 'release-docs\QaSourceGuide.txt') (Join-Path $code 'qa\README.txt')

$productionInputPaths=@(
    foreach($area in @('src','assets')){
        Get-ChildItem -LiteralPath (Join-Path $source $area) -Recurse -File -Force|ForEach-Object{$_.FullName.Substring($source.Length+1)}
    }
    'build.ps1'
)
$productionInputs=@(foreach($relative in $productionInputPaths){
    $original=Join-Path $source $relative;$provided=Join-Path $code $relative
    $originalHash=(Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash
    if(-not(Test-Path -LiteralPath $provided -PathType Leaf) -or (Get-FileHash -LiteralPath $provided -Algorithm SHA256).Hash -ne $originalHash){throw 'A current production source/build input was omitted or altered.'}
    [ordered]@{path=$relative.Replace('\','/');length=(Get-Item -LiteralPath $provided).Length;sha256=$originalHash}
})
$sourceFiles=@(Get-ChildItem -LiteralPath $code -Recurse -File -Force|Sort-Object FullName|ForEach-Object{
    $relative=$_.FullName.Substring($code.Length+1).Replace('\','/')
    $role=if($relative -eq 'build.ps1' -or $relative.StartsWith('src/') -or $relative.StartsWith('assets/')){'current-production-input'}elseif($relative.StartsWith('qa/') -or $relative.StartsWith('host-qa-') -or $relative.StartsWith('formats/')){'qa-source'}elseif($relative.StartsWith('installer/')){'installer-source'}else{'support-source-or-instructions'}
    [ordered]@{path=$relative;length=$_.Length;sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash;role=$role}
})
Write-Record (Join-Path $code 'SourceMap.json') ([ordered]@{
    schemaVersion=1;editor='YRT-GPT';applicationVersion=$version;applicationSha256=$hash
    currentProductionInputCount=$productionInputs.Count;currentProductionInputs=$productionInputs;files=$sourceFiles
    featureSources=[ordered]@{
        fourPlaybackModesAndLayout=@('src/App.Sequential.cs','src/App.PlayerLayout.cs','src/PlayerControls.cs','src/App.cs')
        immediatePlaybackAndOrderedCache=@('src/App.Cache.cs','src/App.YouTubePlayback.cs','src/CachePrefetchCoordinator.cs')
        sourceArtwork=@('src/App.Artwork.cs','src/TrackArtworkSource.cs','src/TrackArtworkImage.cs')
        browserPlaybackGesture=@('src/GequhaiPlayerScripts.cs','src/Core.GequhaiPlayer.cs','src/ChromeSession.cs','browser-component/host/YrtBrowserHost.cs','qa/Run-GequhaiNativeClickAcceptance.ps1')
        loadingModes=@('src/App.ExtendedPreload.cs','src/App.CacheSettings.cs','src/CachePrefetchCoordinator.cs','src/ArtworkLoaderProcess.cs','qa/Run-LoadingModeAcceptance.ps1')
        localDiagnostics=@('src/DiagnosticJournal.cs','src/App.Diagnostics.cs','qa/Run-DiagnosticAcceptance.ps1')
        shutdown=@('src/App.cs','qa/Run-GridExitAcceptance.ps1')
        themeAwareMeMenu=@('src/App.Library.cs','src/LibraryArtwork.cs')
        explicitStableUpdateCheck=@('src/UpdateClient.cs','src/App.Updates.cs')
        productAboutAndChangeLog=@('src/App.Updates.cs','src/ReleaseHistory.cs','assets/ChangeLog.json')
        independentLyricsTestMode=@('src/App.ExperimentalLyrics.cs','src/ExperimentalLyrics.cs','src/ExperimentalLyricsCache.cs','src/ExperimentalLyrics.Gequhai.cs','src/YouTubeClient.ExperimentalLyrics.cs')
        metadataPreservation=@('src/AudioConversionService.cs')
        libraryAndRecycle=@('src/LibraryStore.cs','src/LibraryModels.cs')
        typedSiteWaitPolicy=@('src/GequhaiRequestPolicy.cs','src/Core.cs')
        aacInputAndDefaultCachePlayback=@('src/AudioSources.cs','src/App.YouTubePlayback.cs','src/CachePlaybackServer.cs','src/PlaybackController.cs')
        cacheSpeedAndManualRetryMigration=@('src/CachePrefetchCoordinator.cs','src/App.CacheSettings.cs','src/App.Cache.cs','src/CacheSettingsForm.cs','src/App.cs')
    }
    scope='Source-file inventory excluding this map itself. Production inputs are byte-compared with the frozen source. Included QA code is not an executed test result or a network-success claim. Actual final-artifact verification is recorded separately in Info/Verification.'
})

# Audit the actual projected tree, including hidden files. Runtime roots are never inputs.
$files=@(Get-ChildItem -LiteralPath $destination -Recurse -File -Force)
$account=[Environment]::UserName
foreach($file in $files){
    $relative=$file.FullName.Substring($destination.Length+1)
    # Exact reviewed vendor files, archives, credits and licenses stay unmodified.
    # Their independent hashes were checked before copying and are checked again.
    if($relative.StartsWith('Components\',[StringComparison]::OrdinalIgnoreCase)){continue}
    if($relative -match '[^\x20-\x7e]' -or $relative -match '(^|[\\/])(\.cache|data|chrome-profile|incoming|tools|build-tmp|signing-evidence)([\\/]|$)' -or $file.Extension.ToLowerInvariant() -in @('.mp3','.wav','.aac','.m4a','.flac','.ogg','.pfx','.p12','.key','.zip','.yrtc','.yrti','.part','.log')){throw ('Forbidden public payload entry: '+$relative)}
    if($file.Extension.ToLowerInvariant() -in @('.exe','.dll','.cer','.ico','.png')){continue}
    $text=[IO.File]::ReadAllText($file.FullName)
    if(($account.Length -ge 3 -and $text.IndexOf($account,[StringComparison]::OrdinalIgnoreCase) -ge 0) -or
       $text -match '(?i)[a-z]:[\\/](?:Users|Documents and Settings)[\\/](?!Public[\\/]|Default[\\/])' -or
       $text -match 'S-1-5-21-\d+-\d+-\d+|-----BEGIN (?:RSA )?PRIVATE KEY-----' -or
       $text.IndexOf(('Wp'+'System'),[StringComparison]::OrdinalIgnoreCase) -ge 0){throw ('Private data was found in projected text: '+$relative)}
}
if((Get-FileHash -LiteralPath (Join-Path $destination 'YRTMusic.exe') -Algorithm SHA256).Hash -ne $hash -or (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $hash){throw 'The executable changed while preparing the public folder.'}
$copiedBundle=Test-ComponentBundle -ComponentsDirectory (Join-Path $destination 'Components')
if($copiedBundle.manifestSha256 -ne $bundle.manifestSha256){throw 'The component aggregate changed during public projection.'}
Write-Record (Join-Path $info 'Verification\PublicProjection.json') ([ordered]@{
    schemaVersion=1;editor='YRT-GPT';passed=$true;exeSha256=$hash;applicationVersion=$version;targetArchitecture='x64';architectureCandidate=$false;targetArchitectureRuntimeExecuted=$true
    userReviewApprovalSha256=(Get-FileHash -LiteralPath (Join-Path $info 'Verification\ReviewApproval.json') -Algorithm SHA256).Hash
    executableBytesUnchanged=$true;completeApplicationSourceIncluded=$true;installerSourceIncluded=$true
    runtimeCacheIncluded=$false;userDataIncluded=$false;browserProfileIncluded=$false;privateKeyIncluded=$false
    applicationArchiveCreated=$false;rawHostReportsIncluded=$false;cleanFullSongSummaryIncluded=$fullSongEvidenceIncluded;cleanAnnotationImageIncluded=$annotationImageIncluded;sourceMapIncluded=$true;currentProductionInputCount=$productionInputs.Count
    networkAcceptanceStatus=$networkStatus;networkAcceptancePerformed=$networkPerformed;requiredNetworkAcceptanceComplete=$networkComplete;finalAcceptanceComplete=$networkComplete
    componentManifestSha256=$bundle.manifestSha256;componentFileCount=$bundle.fileCount;completeBrowserAndYouTubeIncluded=$true
    vendorBytesModified=$false;vendorFilesResigned=$false;sourceMaterialsChecked=$true;perMonitorV2ConfigurationIncluded=$true
    sourceAccessModes=@($bundle.components|Where-Object{$_.id -eq 'YouTube'}|ForEach-Object{if($_.sourceAccessMode){[string]$_.sourceAccessMode}else{'bundled-source'}})
})
$inventory=@(Get-ChildItem -LiteralPath $destination -Recurse -File -Force|Sort-Object FullName|ForEach-Object{
    [ordered]@{path=$_.FullName.Substring($destination.Length+1).Replace('\','/');length=$_.Length;sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
})
Write-Record (Join-Path $info 'Files.json') ([ordered]@{schemaVersion=1;editor='YRT-GPT';scope='Unsigned exact file inventory excluding itself; not independent publisher certification.';files=$inventory})
Write-Output ('Public v'+$version+' folder prepared: '+$destination)
Write-Output ('Exact executable SHA-256: '+$hash)
Write-Output ('Inventory files excluding manifest itself: '+$inventory.Count)
