#requires -Version 5.1
# Editor: YRT-GPT. Installs a pinned, verified build tool into this project only.
param([string]$ToolsDirectory)
$ErrorActionPreference='Stop'
if(-not $ToolsDirectory){$ToolsDirectory=Join-Path $PSScriptRoot 'tools'}
$tools=[IO.Path]::GetFullPath($ToolsDirectory)
$compiler=Join-Path $tools 'InnoSetup-6.7.4\ISCC.exe'
if(Test-Path -LiteralPath $compiler){
    $existing=Get-AuthenticodeSignature -LiteralPath $compiler
    if($existing.Status -eq 'Valid' -and $existing.SignerCertificate.Subject -like '*Pyrsys B.V.*' -and [Diagnostics.FileVersionInfo]::GetVersionInfo($compiler).FileVersion -like '6.7.4*'){Write-Output $compiler;exit 0}
    throw 'An unexpected compiler is already present. Inspect it instead of overwriting it.'
}
New-Item -ItemType Directory -Path $tools -Force|Out-Null
$download=Join-Path $tools 'innosetup-6.7.4.exe'
$url='https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe'
$expected='A549929319F9120716677C685535CA4671E4B937B5FDC87E2585F32D8EB30E8C'
Invoke-WebRequest -Uri $url -OutFile $download
$hash=(Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash
$signature=Get-AuthenticodeSignature -LiteralPath $download
if($hash -ne $expected -or $signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike '*Pyrsys B.V.*'){throw 'The official compiler download failed its pinned hash or publisher verification.'}
$directory=Join-Path $tools 'InnoSetup-6.7.4'
$arguments='/CURRENTUSER /DIR="'+$directory+'" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /TASKS=""'
$process=Start-Process -FilePath $download -ArgumentList $arguments -WindowStyle Hidden -PassThru
$null=$process.Handle;$process.WaitForExit();$code=$process.ExitCode
if($code -ne 0 -or -not (Test-Path -LiteralPath $compiler)){throw ('Workspace compiler installation failed: '+$code)}
[ordered]@{schemaVersion=1;editor='YRT-GPT';source=$url;sha256=$hash;publisher=$signature.SignerCertificate.Subject;installedForCurrentUser=$true;restartRequested=$false;exitCode=$code;compiler=$compiler}|ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $tools 'CompilerVerification.json') -Encoding UTF8
Write-Output $compiler
