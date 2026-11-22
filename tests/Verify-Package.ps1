# Editor: YRT-GPT. Reads and hashes only. No application or network execution.
param([Parameter(Mandatory=$true)][string]$AppDirectory,[Parameter(Mandatory=$true)][string]$ReportPath)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath($AppDirectory).TrimEnd('\')
. (Join-Path $PSScriptRoot 'ComponentBundle.ps1')
foreach($name in @('YRTMusic.exe','YRTMusic.exe.config','README.txt','Info','Components')){if(-not (Test-Path -LiteralPath (Join-Path $root $name))){throw ('Required package entry is missing: '+$name)}}
if(@(Get-ChildItem -LiteralPath $root -Force|Where-Object{$_.Name -notin @('YRTMusic.exe','YRTMusic.exe.config','README.txt','Info','Components')}).Count){throw 'The clean public package root contains an unexpected file or runtime directory.'}
[void](Test-PerMonitorV2Configuration (Join-Path $root 'YRTMusic.exe.config'))
$bundle=Test-ComponentBundle -ComponentsDirectory (Join-Path $root 'Components')
$manifest=Get-Content -LiteralPath (Join-Path $root 'Info\Files.json') -Raw -Encoding UTF8|ConvertFrom-Json
$checks=@()
$listed=New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach($item in $manifest.files){
    $relative=([string]$item.path).Replace('\','/')
    if($relative -eq 'Info/Files.json' -or -not $listed.Add($relative)){throw 'Package inventory cannot include itself or duplicate paths.'}
    $path=Resolve-ComponentPath $root $relative
    $exists=Test-Path -LiteralPath $path -PathType Leaf
    $length=if($exists){(Get-Item -LiteralPath $path).Length}else{-1}
    $actual=if($exists){(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash}else{''}
    $checks += [pscustomobject]@{path=$item.path;passed=($exists -and $length -eq $item.length -and $actual -eq $item.sha256);exists=$exists;expectedLength=$item.length;actualLength=$length;expectedSha256=$item.sha256;actualSha256=$actual}
}
$actualFiles=@(Get-ChildItem -LiteralPath $root -Recurse -File -Force|Where-Object{$_.FullName -ne (Join-Path $root 'Info\Files.json')})
if($actualFiles.Count -ne $listed.Count){throw 'The public package includes an unlisted or missing file.'}
foreach($file in $actualFiles){if($file.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'The public package cannot contain reparse files.'};if(-not $listed.Contains($file.FullName.Substring($root.Length+1).Replace('\','/'))){throw 'The public package contains a file outside its inventory.'}}
$failed=@($checks|Where-Object{-not $_.passed}).Count
$result=[ordered]@{schemaVersion=2;editor='YRT-GPT';checkedAtUtc=[DateTimeOffset]::UtcNow.ToString('o');scope='Exact file inventory, required DPI configuration and complete reviewed Browser/YouTube bundle only. Not application, installer or VM execution; the unsigned inventory is not independent publisher certification.';appDirectory=$root;passed=($failed -eq 0 -and $checks.Count -gt 0);filesChecked=$checks.Count;failedFiles=$failed;componentManifestSha256=$bundle.manifestSha256;componentFilesChecked=$bundle.fileCount;sourceMaterialsChecked=$true;perMonitorV2ConfigurationChecked=$true;checks=$checks;networkUsed=$false;applicationExecuted=$false;installerExecuted=$false;virtualMachineAcceptancePerformed=$false}
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($ReportPath)))|Out-Null
$result|ConvertTo-Json -Depth 8|Set-Content -LiteralPath $ReportPath -Encoding UTF8
[pscustomobject]$result|Select-Object passed,filesChecked,failedFiles|ConvertTo-Json
if(-not $result.passed){exit 1}
