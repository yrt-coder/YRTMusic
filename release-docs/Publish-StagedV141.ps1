#requires -Version 5.1
param([string]$ApprovalPath = '.github/release/v1.4.1.approved.json')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repository = 'yrt-coder/YRTMusic'
$tag = 'v1.4.1'
$sourceBranch = 'release/v1.4.1-source'
$signer = '829F1791163A1EEEF649844EAC79A294CCB7B82A'
$installerName = 'YRTMusic-Setup-v1.4.1-x64.exe'
$portableName = 'YRTMusic-v1.4.1-x64.zip'
$sourceName = 'YRTMusic-v1.4.1-Source.zip'
$sumsName = 'SHA256SUMS.txt'
$assetNames = @($installerName, $portableName, $sourceName, $sumsName)

function Api([string[]]$Arguments) {
    $response = & gh api @Arguments
    if ($LASTEXITCODE -ne 0) { throw ('GitHub API request failed: ' + ($Arguments -join ' ')) }
    ConvertFrom-Json -InputObject ($response -join [Environment]::NewLine)
}

function FileDigest([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function RepoText([string]$Path) {
    $response = Api @("repos/$repository/contents/${Path}?ref=$sourceCommit")
    [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($response.content)).TrimStart([char]0xfeff)
}

function DownloadVerifiedAsset($Asset, [string]$Destination, [string]$ExpectedHash) {
    if ($Asset.state -ne 'uploaded' -or $Asset.digest -ne ('sha256:' + $ExpectedHash.ToLowerInvariant())) {
        throw ('The draft asset digest differs from the approved digest: ' + $Asset.name)
    }
    $uri = "https://api.github.com/repos/$repository/releases/assets/$($Asset.id)"
    & curl.exe --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --max-time 600 @apiHeaders --header 'Accept: application/octet-stream' --output $Destination $uri
    if ($LASTEXITCODE -ne 0 -or (FileDigest $Destination) -ne $ExpectedHash) {
        throw ('Downloaded bytes do not match the approved digest: ' + $Asset.name)
    }
}

function VerifySignature([string]$File) {
    $signature = Get-AuthenticodeSignature -LiteralPath $File
    if ($signature.Status -ne 'Valid' -or $null -eq $signature.SignerCertificate -or
        $signature.SignerCertificate.Thumbprint -ne $signer) {
        throw ('The expected YRT-GPT Authenticode signature could not be verified: ' + [IO.Path]::GetFileName($File))
    }
}

function VerifyX64([string]$Path) {
    $file = [IO.File]::OpenRead($Path)
    $reader = [IO.BinaryReader]::new($file)
    try {
        if ($file.Length -lt 64 -or $reader.ReadUInt16() -ne 0x5a4d) { throw 'Invalid application PE header.' }
        $file.Position = 0x3c
        $peOffset = $reader.ReadInt32()
        if ($peOffset -lt 64 -or $peOffset -gt ($file.Length - 6)) { throw 'Invalid application PE offset.' }
        $file.Position = $peOffset
        if ($reader.ReadUInt32() -ne 0x00004550 -or $reader.ReadUInt16() -ne 0x8664) {
            throw 'The approved application executable is not Windows x64.'
        }
    } finally { $reader.Dispose() }
}

function ReadZipText($Entry) {
    $reader = [IO.StreamReader]::new($Entry.Open(), [Text.Encoding]::UTF8, $true)
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function ReadPortable([string]$Path) {
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $entryList = @($zip.Entries | Where-Object { !$_.FullName.EndsWith('/') })
        $appEntry = @($entryList | Where-Object { $_.FullName -cmatch '(^|/)YRTMusic\.exe$' })
        if ($appEntry.Count -ne 1) { throw 'The portable ZIP must contain exactly one YRTMusic.exe.' }
        $prefix = $appEntry[0].FullName.Substring(0, $appEntry[0].FullName.Length - 'YRTMusic.exe'.Length)
        $entries = [Collections.Generic.Dictionary[string,IO.Compression.ZipArchiveEntry]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($entry in $entryList) {
            if (!$entry.FullName.StartsWith($prefix, [StringComparison]::Ordinal) -or
                $entry.FullName -match '(^/|\\|:|(^|/)\.\.?(/|$))') { throw 'Unexpected path in portable ZIP.' }
            $relative = $entry.FullName.Substring($prefix.Length)
            if ($relative -match '(^|/)(data|\.cache|chrome-profile)(/|$)|\.(pfx|p12|key)$') {
                throw ('Private runtime data or a signing key was found in the portable ZIP: ' + $relative)
            }
            $entries.Add($relative, $entry)
        }
        foreach ($required in @('YRTMusic.exe','YRTMusic.exe.config','Info/YRT-GPT.cer','Info/VersionHistory.json','Components/Browser/YrtBrowserHost.exe','SHA256SUMS.txt')) {
            if (!$entries.ContainsKey($required)) { throw ('The portable ZIP is missing ' + $required) }
        }
        $listed = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $hasher = [Security.Cryptography.SHA256]::Create()
        try {
            foreach ($line in (ReadZipText $entries['SHA256SUMS.txt']) -split '\r?\n') {
                if ([string]::IsNullOrWhiteSpace($line)) { continue }
                if ($line -notmatch '^([0-9a-f]{64})  (.+)$') { throw 'Invalid portable checksum line.' }
                $expected = $Matches[1]
                $name = $Matches[2]
                if ($name -eq 'SHA256SUMS.txt' -or !$listed.Add($name) -or !$entries.ContainsKey($name)) { throw 'Unexpected portable checksum entry.' }
                $stream = $entries[$name].Open()
                try { $actual = [BitConverter]::ToString($hasher.ComputeHash($stream)).Replace('-', '') }
                finally { $stream.Dispose() }
                if ($actual -ne $expected) { throw ('Portable member hash mismatch: ' + $name) }
            }
        } finally { $hasher.Dispose() }
        if ($listed.Count -ne $entries.Count - 1) { throw 'The portable checksum list does not cover the whole package.' }
        $version = ReadZipText $entries['Info/VersionHistory.json'] | ConvertFrom-Json
        if ($version.currentVersion -ne '1.4.1' -or $version.releaseDate -ne $releaseDay) {
            throw 'The portable version history date does not match the approval.'
        }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entries['YRTMusic.exe'], $runtimeExe, $false)
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entries['Info/YRT-GPT.cer'], $certificate, $false)
    } finally {
        $zip.Dispose()
    }
}

function AddGeneratedAsset([string]$File, [string]$Name, [string]$Type) {
    $sha = (FileDigest $File).ToLowerInvariant()
    $draft = Api @("repos/$repository/releases/$releaseId")
    if (!$draft.draft) { throw 'The release is no longer a draft.' }
    $existing = @($draft.assets | Where-Object name -ceq $Name)
    if ($existing.Count -eq 1 -and $existing[0].state -eq 'uploaded' -and $existing[0].digest -eq ('sha256:' + $sha)) {
        return
    }
    if ($existing.Count) { throw ('A different file already exists in the draft: ' + $Name) }
    $upload = "https://uploads.github.com/repos/$repository/releases/$releaseId/assets?name=" + [Uri]::EscapeDataString($Name)
    $json = & curl.exe --fail --silent --show-error --proto '=https' --max-time 600 @apiHeaders --request POST --header "Content-Type: $Type" --data-binary "@$File" $upload
    if ($LASTEXITCODE -ne 0) { throw ('Draft asset upload failed: ' + $Name) }
    $asset = ConvertFrom-Json -InputObject ($json -join [Environment]::NewLine)
    if ($asset.name -cne $Name -or $asset.state -ne 'uploaded' -or $asset.digest -ne ('sha256:' + $sha)) {
        throw ('GitHub did not confirm the generated asset digest: ' + $Name)
    }
}

function DraftBody([string]$Day) {
    @"
Windows x64 · $Day（北京时间）

## 本版更新

- 手动刷新重新联网，并明确标注历史搜索结果的保存日期。
- 后台优先访问公开结果页，连接暂时中断时在限定时间内重试。
- 已读到的分页会保留。只有没有当次结果时才显示同关键词的历史记录。

## 已知问题

在本次验收的网络环境下，歌曲海实时搜索仍未恢复。搜索失败时可查看上次保存的结果及保存日期。

## 下载

- [Windows x64 签名安装包](https://github.com/$repository/releases/download/$tag/$installerName)
- [Windows x64 完整便携版](https://github.com/$repository/releases/download/$tag/$portableName)
- [对应源码](https://github.com/$repository/releases/download/$tag/$sourceName)
- [SHA-256 校验清单](https://github.com/$repository/releases/download/$tag/$sumsName)
"@
}

if ($env:GITHUB_REPOSITORY -ne $repository -or $env:GITHUB_REF -ne 'refs/heads/codex/v1.4.1-release-prep' -or !$env:GH_TOKEN) {
    throw 'Run through the approved preparation branch and the GitHub Actions release job.'
}
$approval = Get-Content -LiteralPath $ApprovalPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($approval.publish -ne $true -or $approval.draft_id -notmatch '^[1-9][0-9]{0,14}$' -or
    $approval.source_commit -notmatch '^[0-9a-f]{40}$' -or $approval.release_date_shanghai -notmatch '^\d{4}-\d{2}-\d{2}$') {
    throw 'The approval must name a specific draft, source commit and Beijing calendar date.'
}
foreach ($hash in @($approval.application_sha256, $approval.installer_sha256, $approval.portable_sha256)) {
    if ($hash -notmatch '^[0-9a-f]{64}$') { throw 'Approval is missing a SHA-256 digest.' }
}
$releaseId = [long]$approval.draft_id
$sourceCommit = $approval.source_commit
$releaseDay = $approval.release_date_shanghai
if ([DateTimeOffset]::UtcNow.ToOffset([TimeSpan]::FromHours(8)).ToString('yyyy-MM-dd') -ne $releaseDay) {
    throw 'The signed package date is not the current Beijing date.'
}

$apiHeaders = @('--header', ('Authorization: Bearer ' + $env:GH_TOKEN), '--header', 'X-GitHub-Api-Version: 2022-11-28')
$ref = Api @("repos/$repository/git/ref/heads/$sourceBranch")
if ($ref.object.sha -ne $sourceCommit) { throw 'The approved source commit is not the head of the source preparation branch.' }
$changes = RepoText 'assets/ChangeLog.json' | ConvertFrom-Json
$sourceRelease = RepoText 'release.json' | ConvertFrom-Json
if ($changes.author -ne 'YRT-GPT' -or $changes.currentVersion -ne '1.4.1' -or $changes.releaseDate -ne $releaseDay -or
    $sourceRelease.display_version -ne '1.4.1' -or $sourceRelease.release_date -ne $releaseDay) {
    throw 'The source version or release date does not match the approved packages.'
}
if ((RepoText 'src/Core.cs') -notmatch 'NavigateGequhaiWithRecoveryAsync' -or
    (RepoText 'src/GequhaiSearchSnapshotCache.cs') -notmatch 'GequhaiSearchSnapshotCache') {
    throw 'The source does not contain the reviewed search recovery and historical results implementation.'
}

$draft = Api @("repos/$repository/releases/$releaseId")
if (!$draft.draft -or $draft.tag_name -cne $tag -or $draft.target_commitish -notin @($sourceBranch, $sourceCommit)) {
    throw 'The release ID must point to a v1.4.1 draft targeted at the approved source.'
}
if (@($draft.assets | Where-Object { $_.name -cnotin $assetNames }).Count) {
    throw 'The draft contains extra attachments. Review the draft before publishing.'
}
$installerAsset = @($draft.assets | Where-Object name -ceq $installerName)
$portableAsset = @($draft.assets | Where-Object name -ceq $portableName)
if ($installerAsset.Count -ne 1 -or $portableAsset.Count -ne 1) {
    throw 'The draft must contain the signed installer and the full portable ZIP.'
}

$work = Join-Path $env:RUNNER_TEMP ("yrt-v141-release-" + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $work
$installer = Join-Path $work $installerName
$portable = Join-Path $work $portableName
$sourceZip = Join-Path $work $sourceName
$sums = Join-Path $work $sumsName
$runtimeExe = Join-Path $work 'YRTMusic.exe'
$certificate = Join-Path $work 'YRT-GPT.cer'
$installation = Join-Path $work 'installed'
DownloadVerifiedAsset $installerAsset[0] $installer $approval.installer_sha256
DownloadVerifiedAsset $portableAsset[0] $portable $approval.portable_sha256
ReadPortable $portable
if ((FileDigest $runtimeExe) -ne $approval.application_sha256 -or
    [Reflection.AssemblyName]::GetAssemblyName($runtimeExe).Version.ToString() -ne '1.4.1.0') {
    throw 'The portable executable differs from the approved v1.4.1 application.'
}

$publicCert = [Security.Cryptography.X509Certificates.X509Certificate2]::new($certificate)
if ($publicCert.Subject -ne 'CN=YRT-GPT' -or $publicCert.Thumbprint -ne $signer -or $publicCert.HasPrivateKey) {
    throw 'The portable public certificate does not match the release certificate pin.'
}
$null = Import-Certificate -FilePath $certificate -CertStoreLocation 'Cert:\CurrentUser\Root'
$null = Import-Certificate -FilePath $certificate -CertStoreLocation 'Cert:\CurrentUser\TrustedPublisher'
VerifyX64 $runtimeExe
VerifySignature $runtimeExe
VerifySignature $installer

$program = [Reflection.Assembly]::ReflectionOnlyLoadFrom($runtimeExe)
$resource = $program.GetManifestResourceStream('YrtMusic.ChangeLog')
if ($null -eq $resource) { throw 'The program is missing its embedded version history.' }
$reader = [IO.StreamReader]::new($resource)
try { $embedded = $reader.ReadToEnd() | ConvertFrom-Json }
finally { $reader.Dispose() }
if ($embedded.currentVersion -ne '1.4.1' -or $embedded.author -ne 'YRT-GPT' -or $embedded.releaseDate -ne $releaseDay) {
    throw 'The embedded About date differs from the approved Beijing release date.'
}

# The signed installer runs on the isolated Windows runner, with no publication token inherited.
$token = $env:GH_TOKEN
$env:GH_TOKEN = $null
try {
    $setup = Start-Process -FilePath $installer -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-','/NOICONS','/TASKS=','/LANG=zhcn','/ACCEPTRIGHTS=YES','/ACCEPTCOMPONENTTERMS=YES',('/DIR="' + $installation + '"')) -Wait -PassThru -WindowStyle Hidden
    if ($setup.ExitCode -ne 0) { throw ('Cloud installation returned ' + $setup.ExitCode) }
    $installedExe = Join-Path $installation 'YRTMusic.exe'
    if ((FileDigest $installedExe) -ne $approval.application_sha256) {
        throw 'The installer and portable ZIP contain different application executables.'
    }
    VerifySignature $installedExe
    if (!(Test-Path -LiteralPath (Join-Path $installation 'Components/Browser/YrtBrowserHost.exe') -PathType Leaf)) {
        throw 'The installed runtime is incomplete.'
    }
    $uninstaller = @(Get-ChildItem -LiteralPath (Join-Path $installation 'Info/Uninstall') -Filter 'unins*.exe' -File)
    if ($uninstaller.Count -ne 1) { throw 'The cloud installer smoke check did not produce an uninstaller.' }
    $uninstall = Start-Process -FilePath $uninstaller[0].FullName -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -Wait -PassThru -WindowStyle Hidden
    if ($uninstall.ExitCode -ne 0 -or (Test-Path -LiteralPath $installedExe)) { throw 'Cloud uninstall smoke check failed.' }
} finally {
    $env:GH_TOKEN = $token
}

$archive = "https://api.github.com/repos/$repository/zipball/$sourceCommit"
& curl.exe --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --max-time 600 @apiHeaders --output $sourceZip $archive
if ($LASTEXITCODE -ne 0) { throw 'Unable to archive the exact source commit.' }
$sourceArchive = [IO.Compression.ZipFile]::OpenRead($sourceZip)
try {
    if (@($sourceArchive.Entries | Where-Object FullName -match '/src/GequhaiSearchSnapshotCache\.cs
} finally { $sourceArchive.Dispose() }
$checksumLines = @(
    ((FileDigest $installer).ToLowerInvariant() + '  ' + $installerName),
    ((FileDigest $portable).ToLowerInvariant() + '  ' + $portableName),
    ((FileDigest $sourceZip).ToLowerInvariant() + '  ' + $sourceName)
)
[IO.File]::WriteAllLines($sums, [string[]]$checksumLines, [Text.UTF8Encoding]::new($false))
AddGeneratedAsset $sourceZip $sourceName 'application/zip'
AddGeneratedAsset $sums $sumsName 'text/plain'

$draft = Api @("repos/$repository/releases/$releaseId")
if (!$draft.draft -or $draft.tag_name -cne $tag -or @($draft.assets).Count -ne 4) {
    throw 'The draft changed during validation.'
}
$expectedDigests = @{
    $installerName = (FileDigest $installer)
    $portableName = (FileDigest $portable)
    $sourceName = (FileDigest $sourceZip)
    $sumsName = (FileDigest $sums)
}
foreach ($name in $assetNames) {
    $actual = @($draft.assets | Where-Object name -ceq $name)
    if ($actual.Count -ne 1 -or $actual[0].state -ne 'uploaded' -or
        $actual[0].digest -ne ('sha256:' + $expectedDigests[$name].ToLowerInvariant())) {
        throw ('Release attachment verification failed: ' + $name)
    }
}

$existingTag = @(Api @("repos/$repository/git/matching-refs/tags/$tag") | Where-Object ref -ceq "refs/tags/$tag")
if ($existingTag.Count -and (Api @("repos/$repository/commits/$tag")).sha -ne $sourceCommit) {
    throw 'The existing release tag points to a different source commit. The draft was not published.'
}
$payload = Join-Path $work 'publish.json'
$changesToPublish = [ordered]@{tag_name=$tag;target_commitish=$sourceCommit;name='YRT Music v1.4.1';body=(DraftBody $releaseDay);draft=$false;prerelease=$false;make_latest='true'}
[IO.File]::WriteAllText($payload, ($changesToPublish | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
# Leave time for GitHub to commit the publication before the date signed into the app rolls over.
$beijing = [DateTimeOffset]::UtcNow.ToOffset([TimeSpan]::FromHours(8))
if ($beijing.ToString('yyyy-MM-dd') -ne $releaseDay -or $beijing.TimeOfDay -ge [TimeSpan]::FromMinutes(1438)) {
    throw 'The Beijing release date has changed or is too close to midnight. The release is still a draft.'
}
$published = Api @('--method','PATCH',"repos/$repository/releases/$releaseId",'--input',$payload)
if ($published.draft -or !$published.published_at) { throw 'GitHub did not confirm publication.' }
$publishedAt = [DateTimeOffset]::Parse([string]$published.published_at).ToOffset([TimeSpan]::FromHours(8))
if ($publishedAt.ToString('yyyy-MM-dd') -ne $releaseDay) {
    throw ('Publication needs reconciliation with the signed About date. GitHub published at ' + $publishedAt.ToString('o'))
}
$tagCommit = Api @("repos/$repository/commits/$tag")
if ($tagCommit.sha -ne $sourceCommit) { throw 'The published tag does not match the reviewed source commit.' }
foreach ($name in $assetNames) {
    $destination = Join-Path $work ("public-" + $name)
    $publicUrl = "https://github.com/$repository/releases/download/$tag/$name"
    & curl.exe --fail --silent --show-error --location --retry 3 --retry-all-errors --retry-delay 2 --proto '=https' --proto-redir '=https' --max-time 600 --output $destination $publicUrl
    if ($LASTEXITCODE -ne 0 -or (FileDigest $destination) -ne $expectedDigests[$name]) {
        throw ('Published download hash could not be verified: ' + $name)
    }
    Remove-Item -LiteralPath $destination
}
Write-Host ('Published and verified ' + $published.html_url + ' at ' + $publishedAt.ToString('o'))
).Count -ne 1) {
        throw 'The source archive does not contain the expected v1.4.1 source.'
    }
    foreach ($entry in $sourceArchive.Entries) {
        $relative = $entry.FullName.Substring($entry.FullName.IndexOf('/') + 1)
        if ($relative -match '^(YRTMusic-v.+\.(zip|exe)$|(Build|outputs|data)(/|$))|(^|/)(\.cache|chrome-profile|audio-profile)(/|$)|\.(pfx|p12|key)
} finally { $sourceArchive.Dispose() }
$checksumLines = @(
    ((FileDigest $installer).ToLowerInvariant() + '  ' + $installerName),
    ((FileDigest $portable).ToLowerInvariant() + '  ' + $portableName),
    ((FileDigest $sourceZip).ToLowerInvariant() + '  ' + $sourceName)
)
[IO.File]::WriteAllLines($sums, [string[]]$checksumLines, [Text.UTF8Encoding]::new($false))
AddGeneratedAsset $sourceZip $sourceName 'application/zip'
AddGeneratedAsset $sums $sumsName 'text/plain'

$draft = Api @("repos/$repository/releases/$releaseId")
if (!$draft.draft -or $draft.tag_name -cne $tag -or @($draft.assets).Count -ne 4) {
    throw 'The draft changed during validation.'
}
$expectedDigests = @{
    $installerName = (FileDigest $installer)
    $portableName = (FileDigest $portable)
    $sourceName = (FileDigest $sourceZip)
    $sumsName = (FileDigest $sums)
}
foreach ($name in $assetNames) {
    $actual = @($draft.assets | Where-Object name -ceq $name)
    if ($actual.Count -ne 1 -or $actual[0].state -ne 'uploaded' -or
        $actual[0].digest -ne ('sha256:' + $expectedDigests[$name].ToLowerInvariant())) {
        throw ('Release attachment verification failed: ' + $name)
    }
}

# Leave time for GitHub to commit the publication before the date signed into the app rolls over.
$beijing = [DateTimeOffset]::UtcNow.ToOffset([TimeSpan]::FromHours(8))
if ($beijing.ToString('yyyy-MM-dd') -ne $releaseDay -or $beijing.TimeOfDay -ge [TimeSpan]::FromMinutes(1438)) {
    throw 'The Beijing release date has changed or is too close to midnight. The release is still a draft.'
}
$existingTag = @(Api @("repos/$repository/git/matching-refs/tags/$tag") | Where-Object ref -ceq "refs/tags/$tag")
if ($existingTag.Count -and (Api @("repos/$repository/commits/$tag")).sha -ne $sourceCommit) {
    throw 'The existing release tag points to a different source commit. The draft was not published.'
}
$payload = Join-Path $work 'publish.json'
$changesToPublish = [ordered]@{tag_name=$tag;target_commitish=$sourceCommit;name='YRT Music v1.4.1';body=(DraftBody $releaseDay);draft=$false;prerelease=$false;make_latest='true'}
[IO.File]::WriteAllText($payload, ($changesToPublish | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
$published = Api @('--method','PATCH',"repos/$repository/releases/$releaseId",'--input',$payload)
if ($published.draft -or !$published.published_at) { throw 'GitHub did not confirm publication.' }
$publishedAt = [DateTimeOffset]::Parse([string]$published.published_at).ToOffset([TimeSpan]::FromHours(8))
if ($publishedAt.ToString('yyyy-MM-dd') -ne $releaseDay) {
    throw ('Publication needs reconciliation with the signed About date. GitHub published at ' + $publishedAt.ToString('o'))
}
$tagCommit = Api @("repos/$repository/commits/$tag")
if ($tagCommit.sha -ne $sourceCommit) { throw 'The published tag does not match the reviewed source commit.' }
foreach ($name in $assetNames) {
    $destination = Join-Path $work ("public-" + $name)
    $publicUrl = "https://github.com/$repository/releases/download/$tag/$name"
    & curl.exe --fail --silent --show-error --location --retry 2 --proto '=https' --proto-redir '=https' --max-time 600 --output $destination $publicUrl
    if ($LASTEXITCODE -ne 0 -or (FileDigest $destination) -ne $expectedDigests[$name]) {
        throw ('Published download hash could not be verified: ' + $name)
    }
    Remove-Item -LiteralPath $destination
}
Write-Host ('Published and verified ' + $published.html_url + ' at ' + $publishedAt.ToString('o'))
) {
            throw ('Remove old release packages and private or generated files from the source branch: ' + $relative)
        }
    }
} finally { $sourceArchive.Dispose() }
$checksumLines = @(
    ((FileDigest $installer).ToLowerInvariant() + '  ' + $installerName),
    ((FileDigest $portable).ToLowerInvariant() + '  ' + $portableName),
    ((FileDigest $sourceZip).ToLowerInvariant() + '  ' + $sourceName)
)
[IO.File]::WriteAllLines($sums, [string[]]$checksumLines, [Text.UTF8Encoding]::new($false))
AddGeneratedAsset $sourceZip $sourceName 'application/zip'
AddGeneratedAsset $sums $sumsName 'text/plain'

$draft = Api @("repos/$repository/releases/$releaseId")
if (!$draft.draft -or $draft.tag_name -cne $tag -or @($draft.assets).Count -ne 4) {
    throw 'The draft changed during validation.'
}
$expectedDigests = @{
    $installerName = (FileDigest $installer)
    $portableName = (FileDigest $portable)
    $sourceName = (FileDigest $sourceZip)
    $sumsName = (FileDigest $sums)
}
foreach ($name in $assetNames) {
    $actual = @($draft.assets | Where-Object name -ceq $name)
    if ($actual.Count -ne 1 -or $actual[0].state -ne 'uploaded' -or
        $actual[0].digest -ne ('sha256:' + $expectedDigests[$name].ToLowerInvariant())) {
        throw ('Release attachment verification failed: ' + $name)
    }
}

# Leave time for GitHub to commit the publication before the date signed into the app rolls over.
$beijing = [DateTimeOffset]::UtcNow.ToOffset([TimeSpan]::FromHours(8))
if ($beijing.ToString('yyyy-MM-dd') -ne $releaseDay -or $beijing.TimeOfDay -ge [TimeSpan]::FromMinutes(1438)) {
    throw 'The Beijing release date has changed or is too close to midnight. The release is still a draft.'
}
$existingTag = @(Api @("repos/$repository/git/matching-refs/tags/$tag") | Where-Object ref -ceq "refs/tags/$tag")
if ($existingTag.Count -and (Api @("repos/$repository/commits/$tag")).sha -ne $sourceCommit) {
    throw 'The existing release tag points to a different source commit. The draft was not published.'
}
$payload = Join-Path $work 'publish.json'
$changesToPublish = [ordered]@{tag_name=$tag;target_commitish=$sourceCommit;name='YRT Music v1.4.1';body=(DraftBody $releaseDay);draft=$false;prerelease=$false;make_latest='true'}
[IO.File]::WriteAllText($payload, ($changesToPublish | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
$published = Api @('--method','PATCH',"repos/$repository/releases/$releaseId",'--input',$payload)
if ($published.draft -or !$published.published_at) { throw 'GitHub did not confirm publication.' }
$publishedAt = [DateTimeOffset]::Parse([string]$published.published_at).ToOffset([TimeSpan]::FromHours(8))
if ($publishedAt.ToString('yyyy-MM-dd') -ne $releaseDay) {
    throw ('Publication needs reconciliation with the signed About date. GitHub published at ' + $publishedAt.ToString('o'))
}
$tagCommit = Api @("repos/$repository/commits/$tag")
if ($tagCommit.sha -ne $sourceCommit) { throw 'The published tag does not match the reviewed source commit.' }
foreach ($name in $assetNames) {
    $destination = Join-Path $work ("public-" + $name)
    $publicUrl = "https://github.com/$repository/releases/download/$tag/$name"
    & curl.exe --fail --silent --show-error --location --retry 2 --proto '=https' --proto-redir '=https' --max-time 600 --output $destination $publicUrl
    if ($LASTEXITCODE -ne 0 -or (FileDigest $destination) -ne $expectedDigests[$name]) {
        throw ('Published download hash could not be verified: ' + $name)
    }
    Remove-Item -LiteralPath $destination
}
Write-Host ('Published and verified ' + $published.html_url + ' at ' + $publishedAt.ToString('o'))
