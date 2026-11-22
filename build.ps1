param([string]$OutputDirectory,[string]$BrowserComponentDirectory,[ValidateSet('x64','x86','arm64')][string]$TargetArchitecture='x64',[string]$YouTubeComponentDirectory)
$ErrorActionPreference='Stop'
if(-not $OutputDirectory){$OutputDirectory=Join-Path $PSScriptRoot 'Build'}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$src=Join-Path $PSScriptRoot 'src'
$assets=Join-Path $PSScriptRoot 'assets'
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if(-not(Test-Path -LiteralPath $csc)){$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'}
if(-not $BrowserComponentDirectory){
    foreach($candidate in @((Join-Path $PSScriptRoot 'Components\Browser'),(Join-Path $PSScriptRoot '..\..\Components\Browser'),(Join-Path $PSScriptRoot 'browser-component\payload\Components\Browser'))){
        if(Test-Path -LiteralPath (Join-Path $candidate 'Microsoft.Web.WebView2.Core.dll')){$BrowserComponentDirectory=[IO.Path]::GetFullPath($candidate);break}
    }
}
$browserSdk=if($BrowserComponentDirectory){Join-Path $BrowserComponentDirectory 'Microsoft.Web.WebView2.Core.dll'}else{$null}
if(-not $browserSdk -or -not(Test-Path -LiteralPath $browserSdk)){throw 'Provide the reviewed Browser component directory with Microsoft.Web.WebView2.Core.dll.'}
if(-not (Test-Path -LiteralPath $csc)){throw 'The Windows .NET Framework C# compiler was not found.'}
$platform=if($TargetArchitecture -eq 'arm64'){'anycpu'}else{$TargetArchitecture}
$buildArgs=@('/nologo','/target:winexe',('/platform:'+$platform),'/optimize+','/utf8output','/codepage:65001','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Core.dll','/r:System.Security.dll','/r:System.Web.Extensions.dll',('/win32manifest:'+(Join-Path $src 'app.manifest')),('/win32icon:'+(Join-Path $assets 'app.ico')),('/resource:'+(Join-Path $assets 'logo.png')+',YrtMusic.BrandLogo'),('/out:'+(Join-Path $OutputDirectory 'YRTMusic.exe')))
if($TargetArchitecture -ne 'x64'){
    $buildArgs+=('/define:YRT_'+$TargetArchitecture.ToUpperInvariant())
    if(-not $YouTubeComponentDirectory){$YouTubeComponentDirectory=Join-Path (Split-Path $BrowserComponentDirectory -Parent) 'YouTube'}
    $componentManifest=Join-Path $YouTubeComponentDirectory 'component-manifest.json'
    if(-not(Test-Path -LiteralPath $componentManifest)){throw 'Provide the reviewed architecture-specific YouTube component directory.'}
    $manifest=Get-Content -LiteralPath $componentManifest -Raw | ConvertFrom-Json
    if($manifest.architecture -ne ('win-'+$TargetArchitecture)){throw 'The YouTube manifest architecture does not match the build target.'}
    $buildArgs+=('/resource:'+$componentManifest+',YrtMusic.YouTubeManifest')
}
$buildArgs+=Get-ChildItem -LiteralPath $src -Filter '*.cs'|Select-Object -ExpandProperty FullName
$buildArgs+=('/r:'+$browserSdk)
$buildArgs+=('/resource:'+(Join-Path $assets 'ChangeLog.json')+',YrtMusic.ChangeLog')
& $csc @buildArgs
if($LASTEXITCODE -ne 0){throw 'YRT Music build failed'}
Copy-Item -LiteralPath (Join-Path $src 'app.config') -Destination (Join-Path $OutputDirectory 'YRTMusic.exe.config')
if($TargetArchitecture -eq 'arm64'){
    $config=[IO.File]::ReadAllText((Join-Path $OutputDirectory 'YRTMusic.exe.config')).Replace('.NETFramework,Version=v4.8"','.NETFramework,Version=v4.8.1"')
    [IO.File]::WriteAllText((Join-Path $OutputDirectory 'YRTMusic.exe.config'),$config,(New-Object Text.UTF8Encoding($false)))
}
Write-Output (Join-Path $OutputDirectory 'YRTMusic.exe')
