[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256
)
$ErrorActionPreference='Stop'
$app=(Resolve-Path -LiteralPath $Application).ProviderPath
$out=[IO.Path]::GetFullPath($Evidence)
if(Test-Path -LiteralPath $out){throw 'Use fresh metadata diagnosis evidence.'}
if((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $ExpectedSha256){throw 'Application changed.'}
$hostPath=Join-Path ([IO.Path]::GetDirectoryName($app)) ('YouTubeLookupDiagnostic-' + [Guid]::NewGuid().ToString('N') + '.exe')
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Path $out|Out-Null
try {
    & $compiler /nologo /target:exe /platform:x64 /utf8output /codepage:65001 /r:System.Core.dll /r:System.Web.Extensions.dll /r:System.Runtime.Serialization.dll /r:System.Xml.dll ("/r:$app") ("/out:$hostPath") (Join-Path $PSScriptRoot 'YouTubeLookupDiagnostic.cs')
    if($LASTEXITCODE -ne 0){throw 'Diagnostic test harness compilation failed.'}
    Copy-Item -LiteralPath ($app+'.config') -Destination ($hostPath+'.config')
    & $hostPath $out
    if($LASTEXITCODE -ne 0){throw 'Diagnostic harness did not complete.'}
} finally {
    if(Test-Path -LiteralPath $hostPath -PathType Leaf){Remove-Item -LiteralPath $hostPath}
    if(Test-Path -LiteralPath ($hostPath+'.config') -PathType Leaf){Remove-Item -LiteralPath ($hostPath+'.config')}
}
