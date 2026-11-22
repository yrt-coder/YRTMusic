param(
    [Parameter(Mandatory=$true)][string]$AppDirectory,
    [Parameter(Mandatory=$true)][string]$OwnedFixturePath,
    [Parameter(Mandatory=$true)][string]$ReportDirectory
)
$ErrorActionPreference='Stop'
$app=[IO.Path]::GetFullPath($AppDirectory)
$fixture=(Resolve-Path -LiteralPath $OwnedFixturePath).Path
$browser=Join-Path $app 'Components/Browser'
if(-not(Test-Path -LiteralPath (Join-Path $browser 'Microsoft.Web.WebView2.Core.dll'))){throw 'The isolated test app root must contain the reviewed Components/Browser payload.'}
if(Test-Path -LiteralPath (Join-Path $app 'Info/Files.json')){throw 'Use an isolated QA copy, not an inventoried delivery folder.'}
$sourceRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../src'))
$sourcePaths=@((Join-Path $PSScriptRoot 'WebAudioEngineAcceptance.cs'),(Join-Path $PSScriptRoot 'WebViewAudioProbe.cs'),(Join-Path $sourceRoot 'ArchitectureConfig.cs'),(Join-Path $sourceRoot 'ChromeSession.cs'),(Join-Path $sourceRoot 'WebAudioEngine.cs'),(Join-Path $sourceRoot 'WebAudioDependencies.cs'))
$compiler=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$testExe=Join-Path $app 'WebAudioEngineAcceptance.exe'
$arguments=@('/nologo','/target:exe','/main:WebAudioEngineAcceptance','/platform:x64','/optimize+','/utf8output','/r:System.Core.dll','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',('/r:'+(Join-Path $browser 'Microsoft.Web.WebView2.Core.dll')),('/out:'+$testExe))+$sourcePaths
& $compiler @arguments
if($LASTEXITCODE -ne 0){throw 'WebAudioEngine acceptance compilation failed.'}
& $testExe $fixture ([IO.Path]::GetFullPath($ReportDirectory))
if($LASTEXITCODE -ne 0){throw 'WebAudioEngine acceptance failed; inspect its JSON report.'}
