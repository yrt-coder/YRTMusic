param([Parameter(Mandatory=$true)][string]$ComponentDirectory,[ValidateSet('x64','x86','arm64')][string]$TargetArchitecture='x64')
$ErrorActionPreference='Stop'
$component=[IO.Path]::GetFullPath($ComponentDirectory)
New-Item -ItemType Directory -Path $component -Force | Out-Null
$compiler=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
if(-not(Test-Path -LiteralPath $compiler)){$compiler=Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319/csc.exe'}
$platform=if($TargetArchitecture -eq 'arm64'){'anycpu'}else{$TargetArchitecture}
$argsList=@('/nologo','/target:winexe',('/platform:'+$platform),'/optimize+','/utf8output','/codepage:65001','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Core.dll','/r:System.Web.Extensions.dll',('/r:'+(Join-Path $component 'Microsoft.Web.WebView2.Core.dll')),('/r:'+(Join-Path $component 'Microsoft.Web.WebView2.WinForms.dll')),('/out:'+(Join-Path $component 'YrtBrowserHost.exe')),(Join-Path $PSScriptRoot 'YrtBrowserHost.cs'))
if($TargetArchitecture -ne 'x64'){$argsList+=('/define:YRT_'+$TargetArchitecture.ToUpperInvariant())}
& $compiler @argsList
if($LASTEXITCODE -ne 0){throw 'Private browser host build failed.'}
if($TargetArchitecture -eq 'arm64'){
    [IO.File]::WriteAllText((Join-Path $component 'YrtBrowserHost.exe.config'),'<?xml version="1.0" encoding="utf-8"?><configuration><startup><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8.1" /></startup></configuration>',(New-Object Text.UTF8Encoding($false)))
}
Write-Output (Join-Path $component 'YrtBrowserHost.exe')
