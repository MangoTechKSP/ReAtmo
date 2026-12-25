# Creates an installable GameData archive from the already built release artifacts.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'shader-inputs.ps1')
$version = ([xml](Get-Content -Raw (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.ReAtmoVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version.' }
$mod = Join-Path $root 'GameData\ReAtmo'
$dll = Join-Path $root 'build\out\Release\ReAtmo.dll'
if ([Reflection.AssemblyName]::GetAssemblyName($dll).Version -ne [version]($version+'.0')) {
    throw "Build the Release assembly for $version before packaging."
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
if (!(Test-Path -LiteralPath $receipt -PathType Leaf)) { throw 'Run build-shaders.ps1 before packaging.' }
$build = Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json
if ($build.dev -ne $false -or 'StandaloneWindows64' -notin @($build.bundles.target)) {
    throw 'Build the release Windows shader bundle before packaging.'
}
if ($build.shaderSourceSha256 -ne (Get-ReAtmoShaderSourceHash (Join-Path $root 'UnityProject'))) {
    throw 'Shader sources differ from the last successful build. Run build-shaders.ps1 before packaging.'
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
    Write-Output "Packaging $name ($($record.graphicsAPIs -join ', '))"
    $files["Shaders/$name"] = $shader
}
foreach ($folder in 'Configs','Localization') {
    $base = Join-Path $mod $folder
    foreach ($file in Get-ChildItem -LiteralPath $base -Recurse -File -Filter '*.cfg' | Sort-Object FullName) {
        $name = $file.FullName.Substring($mod.Length+1).Replace('\','/')
        $files[$name] = $file.FullName
    }
}
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
$staging = Join-Path $PSScriptRoot ('ReAtmo-'+$version+'.staging.zip')
$archive = Join-Path $root ('ReAtmo-'+$version+'.zip')
$stream = [IO.File]::Open($staging,[IO.FileMode]::Create)
$zip = [IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach($file in $files.GetEnumerator()) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.Value,
            ('GameData/ReAtmo/'+$file.Key),[IO.Compression.CompressionLevel]::Optimal)
    }
} finally {
    $zip.Dispose()
    $stream.Dispose()
}
$zip = [IO.Compression.ZipFile]::OpenRead($staging)
try {
    if($zip.Entries.Count -ne $files.Count) { throw 'Unexpected contents in staged archive.' }
    foreach($file in $files.GetEnumerator()) {
        $entry = $zip.GetEntry('GameData/ReAtmo/'+$file.Key)
        if($null -eq $entry) { throw ('Missing file in archive: '+$file.Key) }
        $payload = $entry.Open()
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            $actual = ([BitConverter]::ToString($sha.ComputeHash($payload))).Replace('-','')
        } finally {
            $sha.Dispose()
            $payload.Dispose()
        }
        if($actual -ne (Get-FileHash -LiteralPath $file.Value -Algorithm SHA256).Hash) {
            throw ('Archive content differs from built artifact: '+$file.Key)
        }
    }
} finally { $zip.Dispose() }
Move-Item -LiteralPath $staging -Destination $archive -Force
Get-Item -LiteralPath $archive | Select-Object FullName,Length
Get-FileHash -LiteralPath $archive -Algorithm SHA256
