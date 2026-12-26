# Creates an installable GameData archive from the already built release artifacts.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'release-inputs.ps1')
$version = ([xml](Get-Content -Raw (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.ReAtmoVersion
$files = Get-ReAtmoReleaseFiles -Version $version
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
