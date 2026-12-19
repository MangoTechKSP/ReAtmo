# Creates an installable GameData archive from the already built release artifacts.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content -Raw (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.ReAtmoVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version.' }
$mod = Join-Path $root 'GameData\ReAtmo'
$dll = Join-Path $root 'build\out\Release\ReAtmo.dll'
$shader = Join-Path $root 'build\shaders\reatmo-windows.bundle'
$manifest = Join-Path $root 'build\shaders\StandaloneWindows64\reatmo-windows.bundle.manifest'
if ([Reflection.AssemblyName]::GetAssemblyName($dll).Version -ne [version]($version+'.0')) {
    throw "Build the Release assembly for $version before packaging."
}
if (!(Test-Path -LiteralPath $manifest -PathType Leaf) -or
    (Select-String -LiteralPath $manifest -Pattern '/Debug/' -SimpleMatch -Quiet) -or
    !(Select-String -LiteralPath $manifest -Pattern '/Airflow.compute' -SimpleMatch -Quiet)) {
    throw 'Build the release Windows shader bundle before packaging.'
}
$platformBundle = Join-Path (Split-Path $manifest -Parent) 'reatmo-windows.bundle'
if ((Get-FileHash -LiteralPath $platformBundle).Hash -ne (Get-FileHash -LiteralPath $shader).Hash) {
    throw 'Shader bundle does not match the release manifest.'
}

$files = [ordered]@{
    'Plugins/ReAtmo.dll' = $dll
    'Shaders/reatmo-windows.bundle' = $shader
    'LICENSE' = Join-Path $root 'LICENSE'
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
