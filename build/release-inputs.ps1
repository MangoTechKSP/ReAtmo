# The release archive and local release deployment use exactly the same inputs.
. (Join-Path $PSScriptRoot 'shader-inputs.ps1')

function Export-ReAtmoReleaseLocalization([string]$Source, [string]$Destination) {
    # Keep the original BOM, line endings and translations for normal settings.
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    $text = $utf8.GetString([IO.File]::ReadAllBytes($Source))
    $debugKeys = '(?im)^[ \t]*#ReAtmo_(?:tab_debug|(?:dbg|grp_debug|set_debug)_\w+)[ \t]*=[^\r\n]*(?:\r?\n|$)'
    $filtered = [regex]::Replace($text, $debugKeys, '')
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Destination))
    [IO.File]::WriteAllBytes($Destination, $utf8.GetBytes($filtered))
}

function Get-ReAtmoReleaseFiles([string]$Version) {
    $root = Split-Path $PSScriptRoot -Parent
    if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version.' }
    $mod = Join-Path $root 'GameData\ReAtmo'
    $dll = Join-Path $root 'build\out\Release\ReAtmo.dll'
    if ([Reflection.AssemblyName]::GetAssemblyName($dll).Version -ne [version]($version+'.0')) {
        throw "Build the Release assembly for $version before creating a release."
    }
    # CLI metadata stores method and type names as null-terminated UTF-8 strings.
    # Read the file without loading KSP or locking the DLL in the host process.
    $metadata = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($dll))
    if ($metadata -cmatch '(?:DiagRunner|DevConfig|DrawDebug|PreviewOptions|PreviewWind)\x00') {
        throw 'Diagnostics or the reentry preview are still present in the DLL. Rebuild in Release mode.'
    }
    $files = [ordered]@{
        'Plugins/ReAtmo.dll' = $dll
        'LICENSE' = Join-Path $root 'LICENSE'
        'THIRD_PARTY_NOTICES.md' = Join-Path $root 'THIRD_PARTY_NOTICES.md'
    }
    foreach ($atlas in 'Earth','Stock') {
        $path = Join-Path $PSScriptRoot "local-clouds/atlas/$atlas.rav"
        if (!(Test-Path -LiteralPath $path)) { throw 'Build the public atlases with build/build-atlas.py first.' }
        $files["PluginData/Weather/$atlas.rav"] = $path
    }
    $targets = @{
        StandaloneWindows64 = 'reatmo-windows.bundle'
        StandaloneLinux64 = 'reatmo-linux.bundle'
        StandaloneOSX = 'reatmo-macos.bundle'
    }
    $receipt = Join-Path $PSScriptRoot 'logs\shader-build.json'
    if (!(Test-Path -LiteralPath $receipt -PathType Leaf)) { throw 'Run build-shaders.ps1 before creating a release.' }
    $build = Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json
    if ($build.dev -ne $false -or 'StandaloneWindows64' -notin @($build.bundles.target)) {
        throw 'Build the release Windows shader bundle before creating a release.'
    }
    if ($build.shaderSourceSha256 -ne (Get-ReAtmoShaderSourceHash (Join-Path $root 'UnityProject'))) {
        throw 'Shader sources differ from the last successful build. Run build-shaders.ps1 before creating a release.'
    }
    foreach ($record in $build.bundles) {
        $name = $targets[$record.target]
        if (!$name -or $name -cne $record.name -or $files.Contains("Shaders/$name")) {
            throw "Unexpected or duplicate shader build record for $($record.target)."
        }
        $shader = Join-Path $PSScriptRoot "shaders\$name"
        $platformBundle = Join-Path $PSScriptRoot "shaders\$($record.target)\$name"
        $manifest = "$platformBundle.manifest"
        if (!(Test-Path -LiteralPath $manifest -PathType Leaf) -or
            (Select-String -LiteralPath $manifest -Pattern '/Debug/' -SimpleMatch -Quiet) -or
            !(Select-String -LiteralPath $manifest -Pattern '/Airflow.compute' -SimpleMatch -Quiet) -or
            !(Select-String -LiteralPath $manifest -Pattern '/Cryogenic.shader' -SimpleMatch -Quiet) -or
            !(Select-String -LiteralPath $manifest -Pattern '/FlightTrails.shader' -SimpleMatch -Quiet)) {
            throw "Missing release assets or debug shader present in $manifest."
        }
        if ((Get-FileHash -LiteralPath $platformBundle).Hash -ne $record.sha256 -or
            (Get-FileHash -LiteralPath $shader).Hash -ne $record.sha256 -or
            (Get-FileHash -LiteralPath $manifest).Hash -ne $record.manifestSha256) {
            throw "Bundle or manifest differs from the last successful shader build for $name."
        }
        Write-Host "Verified $name ($($record.graphicsAPIs -join ', '))"
        $files["Shaders/$name"] = $shader
    }
    foreach ($folder in 'Configs','Localization') {
        $base = Join-Path $mod $folder
        foreach ($file in Get-ChildItem -LiteralPath $base -Recurse -File -Filter '*.cfg' | Sort-Object FullName) {
            $name = $file.FullName.Substring($mod.Length+1).Replace('\','/')
            if ($folder -eq 'Localization') {
                $copy = Join-Path $PSScriptRoot "out/Release/$name"
                Export-ReAtmoReleaseLocalization -Source $file.FullName -Destination $copy
                $files[$name] = $copy
            } else {
                $files[$name] = $file.FullName
            }
        }
    }
    return $files
}
