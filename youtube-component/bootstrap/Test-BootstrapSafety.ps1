#requires -Version 5.1
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Prepare-YouTubeComponent.ps1') -FunctionsOnly -Offline
Add-Type -AssemblyName System.IO.Compression.FileSystem
$testRoot = Join-Path $PSScriptRoot ('staging/safety-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testRoot) | Out-Null
$results = New-Object System.Collections.Generic.List[object]

function New-FixtureZip([string]$Path, [string[]]$Entries, [switch]$SymbolicLink) {
    $stream = [IO.File]::Open($Path, [IO.FileMode]::CreateNew)
    try {
        $zip = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            foreach ($name in $Entries) {
                $entry = $zip.CreateEntry($name)
                if ($SymbolicLink) { $entry.ExternalAttributes = [int](0xA000 -shl 16) }
                $writer = New-Object IO.StreamWriter($entry.Open())
                try { $writer.Write('fixture') } finally { $writer.Dispose() }
            }
        } finally { $zip.Dispose() }
    } finally { $stream.Dispose() }
}

$fixtures = @(
    @{Name='parent traversal'; Entries=@('../outside.txt')},
    @{Name='absolute path'; Entries=@('/outside.txt')},
    @{Name='drive path'; Entries=@('C:/outside.txt')},
    @{Name='nested traversal'; Entries=@('safe/../../outside.txt')},
    @{Name='device filename'; Entries=@('NUL.txt')},
    @{Name='trailing space'; Entries=@('safe/file.txt ')},
    @{Name='case-insensitive duplicate'; Entries=@('safe/file.txt','safe/FILE.txt')},
    @{Name='symbolic link'; Entries=@('link'); SymbolicLink=$true}
)
$index = 0
foreach ($fixture in $fixtures) {
    $index++
    $archive = Join-Path $testRoot ('bad-' + $index + '.zip')
    if ($fixture.ContainsKey('SymbolicLink')) { New-FixtureZip $archive $fixture.Entries -SymbolicLink }
    else { New-FixtureZip $archive $fixture.Entries }
    $rejected = $false
    try { Expand-ReviewedZip $archive (Join-Path $testRoot ('extract-' + $index)) }
    catch { $rejected = $true }
    if (-not $rejected) { throw ('Unsafe fixture was accepted: ' + $fixture.Name) }
    $results.Add([pscustomobject]@{name=$fixture.Name; pass=$true})
}
if (Test-Path -LiteralPath (Join-Path $testRoot 'outside.txt')) { throw 'Traversal wrote outside extraction folder.' }

$validArchive = Join-Path $testRoot 'valid.zip'
New-FixtureZip $validArchive @('safe/file.txt')
$validRoot = Join-Path $testRoot 'valid-extract'
Expand-ReviewedZip $validArchive $validRoot
if ([IO.File]::ReadAllText((Join-Path $validRoot 'safe/file.txt')) -ne 'fixture') { throw 'Valid extraction failed.' }
$results.Add([pscustomobject]@{name='valid bounded archive'; pass=$true})

$source = Join-Path $testRoot 'source.bin'
$existing = Join-Path $testRoot 'existing.bin'
[IO.File]::WriteAllText($source, 'reviewed')
[IO.File]::WriteAllText($existing, 'user file')
$sourceHash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
$preservedHash = (Get-FileHash -LiteralPath $existing -Algorithm SHA256).Hash
$rejected = $false
try { Copy-WithoutOverwrite $source $existing $sourceHash } catch { $rejected = $true }
if (-not $rejected -or (Get-FileHash -LiteralPath $existing -Algorithm SHA256).Hash -ne $preservedHash) { throw 'Existing-file preservation failed.' }
$results.Add([pscustomobject]@{name='existing different file preserved'; pass=$true})

$copy = Join-Path $testRoot 'new.bin'
Copy-WithoutOverwrite $source $copy $sourceHash
Copy-WithoutOverwrite $source $copy $sourceHash
$results.Add([pscustomobject]@{name='identical file is idempotent'; pass=$true})

$rejected = $false
try { Assert-Hash $source ('0' * 64) } catch { $rejected = $true }
if (-not $rejected) { throw 'Hash mismatch was accepted.' }
$results.Add([pscustomobject]@{name='tampered checksum rejected'; pass=$true})

$rejected = $false
$asset = [pscustomobject]@{id='missing'; fileName='missing.exe'; url='https://github.com/yt-dlp/yt-dlp/releases/download/2026.10.26/missing.exe'; sha256=('0' * 64); bytes=1}
try { Get-ReviewedAsset $asset $testRoot | Out-Null } catch { $rejected = $_.Exception.Message.StartsWith('Offline cache is missing:') }
if (-not $rejected) { throw 'Offline missing-file behavior failed.' }
$results.Add([pscustomobject]@{name='offline missing asset rejected'; pass=$true})

$report = [pscustomobject]@{schemaVersion=1; passed=$results.Count; failed=0; checks=$results}
$report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'bootstrap-safety-report.json') -Encoding utf8
$report | ConvertTo-Json -Depth 6
