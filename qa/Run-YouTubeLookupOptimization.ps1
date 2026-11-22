[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Application,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSha256
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Application).ProviderPath
$output = [IO.Path]::GetFullPath($Evidence)
if (Test-Path -LiteralPath $output) { throw 'Use a fresh YouTube worker evidence directory.' }
if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $ExpectedSha256) { throw 'Candidate hash mismatch.' }
$dir = [IO.Path]::GetDirectoryName($app)
$runner = Join-Path $dir ('YouTubeLookupOptimization-' + [Guid]::NewGuid().ToString('N') + '.exe')
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$source = Join-Path $PSScriptRoot 'YouTubeLookupOptimization.cs'
$fixture = Join-Path $output 'WorkerFixture'
New-Item -ItemType Directory -Path $fixture | Out-Null
$fake = Join-Path $fixture 'yt-dlp.exe'
try {
    & $csc /nologo /target:exe /platform:x64 /utf8output /codepage:65001 /d:FIXTURE_WORKER /r:System.Core.dll /r:System.Web.Extensions.dll ("/r:$app") ("/out:$fake") $source
    if ($LASTEXITCODE -ne 0) { throw 'Fake metadata worker compilation failed.' }
    $digest = (Get-FileHash -LiteralPath $fake -Algorithm SHA256).Hash
    $files = foreach ($name in 'yt-dlp.exe', 'deno.exe', 'ffmpeg.exe', 'ffprobe.exe') {
        if ($name -ne 'yt-dlp.exe') { Copy-Item -LiteralPath $fake -Destination (Join-Path $fixture $name) }
        @{ name = $name; sha256 = $digest }
    }
    @{ schemaVersion = 1; files = @($files) } | ConvertTo-Json -Depth 4 -Compress |
        Set-Content -LiteralPath (Join-Path $fixture 'component-manifest.json') -Encoding utf8
    & $csc /nologo /target:exe /platform:x64 /utf8output /codepage:65001 /r:System.Core.dll /r:System.Web.Extensions.dll ("/r:$app") ("/out:$runner") $source
    if ($LASTEXITCODE -ne 0) { throw 'YouTube optimization harness compilation failed.' }
    Copy-Item -LiteralPath ($app + '.config') -Destination ($runner + '.config')
    & $runner $output $fixture
    $result = $LASTEXITCODE
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $ExpectedSha256) { throw 'Application changed during test.' }
    if ($result -ne 0) { throw 'YouTube lookup optimization fixture did not pass. See its report.' }
}
finally {
    foreach ($artifact in @($runner, ($runner + '.config')) + @('yt-dlp.exe','deno.exe','ffmpeg.exe','ffprobe.exe' | ForEach-Object { Join-Path $fixture $_ })) {
        if (Test-Path -LiteralPath $artifact -PathType Leaf) { Remove-Item -LiteralPath $artifact }
    }
}
