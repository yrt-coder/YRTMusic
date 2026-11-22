#requires -Version 5.1
# YRT-GPT. Shared read-only validation of an exact reviewed third-party bundle.
# Dot-sourcing defines functions only; it never executes tools or changes trust.
function Resolve-ComponentPath([string]$Root,[string]$Relative){
    if([string]::IsNullOrWhiteSpace($Relative) -or [IO.Path]::IsPathRooted($Relative) -or $Relative -match '(^|[\\/])\.\.?([\\/]|$)|[\x00-\x1f<>:"|?*]'){throw 'A component path must be a clean relative path.'}
    $resolved=[IO.Path]::GetFullPath((Join-Path $Root $Relative))
    if(-not $resolved.StartsWith($Root.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'A component path escapes the reviewed bundle.'}
    return $resolved
}
function Get-ComponentReferencePath($Reference){
    if($Reference -is [string]){return [string]$Reference}
    return [string]$Reference.path
}
function Test-ComponentBundle {
    param([Parameter(Mandatory=$true)][string]$ComponentsDirectory,[string]$ManifestPath,[switch]$AllowIncompleteSourceMaterials)
    $root=(Resolve-Path -LiteralPath $ComponentsDirectory -ErrorAction Stop).Path.TrimEnd('\')
    if(-not $ManifestPath){$ManifestPath=Join-Path $root 'Manifest.json'}
    $manifestFull=(Resolve-Path -LiteralPath $ManifestPath -ErrorAction Stop).Path
    if($manifestFull -ne (Join-Path $root 'Manifest.json')){throw 'The reviewed aggregate must be Components\Manifest.json.'}
    foreach($entry in @(Get-Item -LiteralPath $root -Force)+@(Get-ChildItem -LiteralPath $root -Recurse -Force)){
        if($entry.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Component reparse points are not distributable inputs.'}
    }
    $manifest=Get-Content -LiteralPath $manifestFull -Raw -Encoding UTF8|ConvertFrom-Json
    if($manifest.schemaVersion -ne 1 -or @($manifest.components).Count -ne 2 -or @($manifest.files).Count -eq 0){throw 'The aggregate requires schemaVersion=1, Browser and YouTube components and a complete files inventory.'}
    $listed=New-Object 'System.Collections.Generic.Dictionary[string,object]' ([StringComparer]::OrdinalIgnoreCase)
    $verified=New-Object 'System.Collections.Generic.List[object]'
    foreach($file in $manifest.files){
        $relative=([string]$file.path).Replace('\','/')
        if($relative -eq 'Manifest.json' -or $listed.ContainsKey($relative)){throw 'The aggregate cannot include itself or duplicate Windows file paths.'}
        $path=Resolve-ComponentPath $root $relative
        if(-not (Test-Path -LiteralPath $path -PathType Leaf) -or [string]$file.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or [string]$file.length -notmatch '^[0-9]+$'){throw ('Incomplete component file entry: '+$relative)}
        $actual=Get-Item -LiteralPath $path
        if($actual.Length -ne [long]$file.length -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne [string]$file.sha256){throw ('Reviewed component file differs: '+$relative)}
        # Vendor archives/credits/data files are retained byte for byte. These
        # names identify private application runtime, never vendor source archives.
        if($relative -match '(^|/)(\.cache|chrome-profile|incoming|signing-evidence|build-tmp)(/|$)' -or $actual.Extension.ToLowerInvariant() -in @('.mp3','.wav','.aac','.m4a','.flac','.ogg','.pfx','.p12','.key','.yrtc','.yrti','.part','.log')){throw ('Private runtime material is not a component: '+$relative)}
        $listed.Add($relative,$file);$verified.Add([pscustomobject]@{path=$relative;length=$actual.Length;sha256=([string]$file.sha256).ToUpperInvariant()})
    }
    $actualFiles=@(Get-ChildItem -LiteralPath $root -Recurse -File -Force|Where-Object{$_.FullName -ne $manifestFull})
    if($actualFiles.Count -ne $listed.Count){throw 'The component directory has missing or unlisted files.'}
    foreach($file in $actualFiles){$relative=$file.FullName.Substring($root.Length+1).Replace('\','/');if(-not $listed.ContainsKey($relative)){throw ('Unreviewed component file: '+$relative)}}
    $ids=New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach($component in $manifest.components){
        $id=[string]$component.id
        if($id -notin @('Browser','YouTube') -or -not $ids.Add($id) -or [string]::IsNullOrWhiteSpace([string]$component.version)){throw 'Exactly one versioned Browser and one versioned YouTube component are required.'}
        $componentManifest=([string]$component.manifestPath).Replace('\','/')
        if(-not $listed.ContainsKey($componentManifest) -or [string]$component.manifestSha256 -ne [string]$listed[$componentManifest].sha256){throw ('The original component manifest is not bound: '+$id)}
        if(@($component.licensePaths|Where-Object{-not [string]::IsNullOrWhiteSpace((Get-ComponentReferencePath $_))}).Count -eq 0){throw ('License paths are required for '+$id)}
        foreach($reference in $component.licensePaths){$path=(Get-ComponentReferencePath $reference).Replace('\','/');if(-not $listed.ContainsKey($path)){throw ('Required license is not in the bundle: '+$path)}}
        foreach($reference in @($component.sourceMaterialPaths)){
            $path=Get-ComponentReferencePath $reference
            if($path -and -not $listed.ContainsKey($path.Replace('\','/'))){throw ('Source material is not in the bundle: '+$path)}
        }
        if($id -eq 'YouTube'){
            if(@($component.sourceMaterialPaths|Where-Object{-not [string]::IsNullOrWhiteSpace((Get-ComponentReferencePath $_))}).Count -eq 0){throw 'YouTube source materials or precise verified access directions must accompany the component.'}
            $corePath=Resolve-ComponentPath $root 'YouTube/component-manifest.json'
            $coreManifest=Get-Content -LiteralPath $corePath -Raw -Encoding UTF8|ConvertFrom-Json
            $javascriptExecutable='deno.exe'
            if($coreManifest.javaScriptRuntime){
                $javascriptExecutable=[string]$coreManifest.javaScriptRuntime.executable
                $javascriptName=[string]$coreManifest.javaScriptRuntime.name
                if(-not (($javascriptName -eq 'deno' -and $javascriptExecutable -eq 'deno.exe') -or ($javascriptName -eq 'node' -and $javascriptExecutable -eq 'node.exe')) -or [string]::IsNullOrWhiteSpace([string]$coreManifest.javaScriptRuntime.version)){throw 'The reviewed JavaScript runtime must explicitly name its supported executable and version.'}
            }
            foreach($name in @('yt-dlp.exe',$javascriptExecutable,'ffmpeg.exe','ffprobe.exe')){if(-not $listed.ContainsKey('YouTube/'+$name)){throw ('Missing complete YouTube tool: '+$name)}}
            if($componentManifest -ne 'YouTube/component-manifest.json'){throw 'Keep the original hard-pinned YouTube manifest name.'}
            if(-not $listed.ContainsKey('YouTube/package-files.json')){throw 'The YouTube payload whitelist is required alongside its frozen core manifest.'}
            $youtubePackage=Get-Content -LiteralPath (Join-Path $root 'YouTube\package-files.json') -Raw -Encoding UTF8|ConvertFrom-Json
            if($component.sourceAccessMode -eq 'network-source'){
                $inventoryPath=([string]$component.sourceAccessInventory).Replace('\','/')
                if(-not $listed.ContainsKey($inventoryPath)){throw 'The exact source-access inventory is not part of the reviewed component bundle.'}
                $access=Get-Content -LiteralPath (Resolve-ComponentPath $root $inventoryPath) -Raw -Encoding UTF8|ConvertFrom-Json
                if(-not $AllowIncompleteSourceMaterials){
                    if($component.verifiedSourceLocationsComplete -ne $true -or $access.schemaVersion -ne 1 -or $access.accessMode -ne 'network-source' -or $access.verifiedSourceLocationsComplete -ne $true -or $null -eq $access.PSObject.Properties['outstanding'] -or @($access.outstanding|Where-Object{$null -ne $_}).Count -or @($access.components).Count -lt 3){throw 'The actual verified network-source inventory is incomplete.'}
                    foreach($sourceComponent in $access.components){
                        if([string]::IsNullOrWhiteSpace([string]$sourceComponent.id) -or [string]::IsNullOrWhiteSpace([string]$sourceComponent.observedVersion) -or -not $sourceComponent.versionEvidence -or $null -eq $sourceComponent.PSObject.Properties['gaps'] -or @($sourceComponent.gaps|Where-Object{$null -ne $_}).Count -or @($sourceComponent.sourceLocations).Count -eq 0){throw 'An exact dependency version, evidence or source location is missing.'}
                        foreach($location in $sourceComponent.sourceLocations){
                            $uri=$null
                            if(-not [Uri]::TryCreate([string]$location.url,[UriKind]::Absolute,[ref]$uri) -or $uri.Scheme -ne 'https' -or $uri.UserInfo -or [string]$location.url -match '/(?:latest|heads/(?:main|master))(?:/|$)|^https://github\.com/[^/]+/[^/]+/?$' -or [string]::IsNullOrWhiteSpace([string]$location.revision) -or [string]$location.revision -match '^(?:main|master|HEAD|latest)$' -or $location.availability.verified -ne $true -or [int]$location.availability.status -lt 200 -or [int]$location.availability.status -ge 300){throw 'A matching source location is unverified, unavailable or not pinned.'}
                        }
                    }
                }
            }elseif(-not $AllowIncompleteSourceMaterials -and ($component.sourceMaterialsComplete -ne $true -or $youtubePackage.completeCorrespondingSource -ne $true)){throw 'Bundled matching source is incomplete and no complete verified network-source route was provided.'}
        }else{
            $terms=([string]$component.installerTermsPath).Replace('\','/')
            if($terms -ne 'Browser/Licenses/Runtime-EULA.txt' -or -not $listed.ContainsKey($terms)){throw 'The separate installer runtime terms must be the reviewed Browser/Licenses/Runtime-EULA.txt.'}
            foreach($name in @('YrtBrowserHost.exe','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll')){if(-not $listed.ContainsKey('Browser/'+$name)){throw ('Missing private browser component file: '+$name)}}
            if(-not @($verified|Where-Object{$_.path -match '^Browser/Runtime/[^/]+/msedgewebview2\.exe$'}).Count){throw 'The complete bundled fixed WebView2 runtime is required; installed Chrome is not a substitute.'}
        }
    }
    return [pscustomobject]@{schemaVersion=1;passed=$true;manifestSha256=(Get-FileHash -LiteralPath $manifestFull -Algorithm SHA256).Hash;components=$manifest.components;files=$verified.ToArray();fileCount=$verified.Count;sourceMaterialsRequired=(-not $AllowIncompleteSourceMaterials);vendorBytesModified=$false;vendorFilesResigned=$false}
}
function Test-PerMonitorV2Configuration([string]$ConfigurationPath){
    if(-not (Test-Path -LiteralPath $ConfigurationPath -PathType Leaf)){throw 'The required YRTMusic.exe.config is missing.'}
    [xml]$configuration=Get-Content -LiteralPath $ConfigurationPath -Raw -Encoding UTF8
    $nodes=@($configuration.SelectNodes('/configuration/System.Windows.Forms.ApplicationConfigurationSection/add[@key="DpiAwareness"]'))
    if($nodes.Count -ne 1 -or $nodes[0].value -ne 'PerMonitorV2'){throw 'The required .NET Framework per-monitor DPI configuration is not PerMonitorV2.'}
    return $true
}
