# Builds ReAtmo.dll and syncs the mod into the game's GameData folder.
#   -Dev $true  enables automatic diagnostics in Debug builds
#   -NoBuild    skip compiling, only sync files
#   -LocalEarth install the two non-distributable local vector maps
param(
    [string]$Ksp = "E:\SteamLibrary\steamapps\common\Kerbal Space Program",
    [string]$Configuration = "Debug",
    [switch]$NoBuild,
    [bool]$Dev = $false,
    [switch]$LocalEarth
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dst = Join-Path $Ksp "GameData\ReAtmo"

if (Get-Process KSP_x64 -ErrorAction SilentlyContinue) {
    Write-Output "KSP is running: the plugin DLL is locked while the game runs. Close the game and deploy again."
    exit 1
}

if ($LocalEarth) {
    $localSrc = Join-Path $root "build\local-clouds\ReAtmoLocal\PluginData"
    $localDst = Join-Path $Ksp "GameData\ReAtmoLocal\PluginData"
    $maps = 'EarthWeather.rav', 'EarthCirrus.rav'
    foreach ($map in $maps) {
        $stream = [IO.File]::OpenRead((Join-Path $localSrc $map))
        try {
            $gzip = [IO.Compression.GZipStream]::new($stream, [IO.Compression.CompressionMode]::Decompress)
            try {
                $reader = [IO.BinaryReader]::new($gzip)
                if ($reader.ReadUInt32() -ne 0x32564152 -or $reader.ReadUInt16() -ne 16384 -or $reader.ReadByte() -ne 16) {
                    throw "Expected a 16K RAV2 map: $map. Run build\vectorize-earth.py first."
                }
            } finally { $gzip.Dispose() }
        } finally { $stream.Dispose() }
    }
}

if (-not $NoBuild) {
    dotnet build (Join-Path $root "Source\ReAtmo\ReAtmo.csproj") -c $Configuration -nologo -v q "-p:KspRoot=$Ksp"
    if ($LASTEXITCODE -ne 0) { Write-Output "build failed"; exit 1 }
}

if ($Configuration -eq 'Release') {
    . (Join-Path $PSScriptRoot 'release-inputs.ps1')
    $version = ([xml](Get-Content -Raw (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.ReAtmoVersion
    $files = Get-ReAtmoReleaseFiles -Version $version
    foreach ($file in $files.GetEnumerator()) {
        $target = Join-Path $dst $file.Key
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        Copy-Item -LiteralPath $file.Value -Destination $target -Force
    }
} else {
    $atlas = Join-Path $PSScriptRoot 'local-clouds/atlas'
    foreach ($name in 'Earth.rav','Stock.rav') {
        if (!(Test-Path -LiteralPath (Join-Path $atlas $name))) { throw 'Run build/build-atlas.py before deployment.' }
    }

    # Static content. Each folder is mirrored so files deleted from the repo also disappear from the game.
    # Only the packaged Weather files are copied into PluginData. Preserve settings and imports.
    foreach ($sub in 'Configs', 'Localization') {
        $from = Join-Path $root "GameData\ReAtmo\$sub"
        if (Test-Path $from) {
            robocopy $from (Join-Path $dst $sub) /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
            if ($LASTEXITCODE -ge 8) { Write-Output "robocopy failed for $sub"; exit 1 }
        }
    }

    foreach ($sub in 'Plugins', 'Shaders', 'PluginData') { New-Item -ItemType Directory -Force (Join-Path $dst $sub) | Out-Null }

    Copy-Item (Join-Path $root "build\out\$Configuration\ReAtmo.dll") (Join-Path $dst "Plugins\ReAtmo.dll") -Force
    $bundles = Get-ChildItem (Join-Path $root "build\shaders") -Filter *.bundle -File -ErrorAction SilentlyContinue
    foreach ($b in $bundles) { Copy-Item $b.FullName (Join-Path $dst "Shaders\$($b.Name)") -Force }
    Copy-Item (Join-Path $root "LICENSE") (Join-Path $dst "LICENSE") -Force -ErrorAction SilentlyContinue
    Copy-Item (Join-Path $root "THIRD_PARTY_NOTICES.md") $dst -Force
    $weather = Join-Path $dst "PluginData/Weather"
    New-Item -ItemType Directory -Force $weather | Out-Null
    foreach ($name in 'Earth.rav','Stock.rav') {
        Copy-Item -LiteralPath (Join-Path $atlas $name) -Destination $weather -Force
    }
}

if ($LocalEarth) {
    New-Item -ItemType Directory -Force $localDst | Out-Null
    foreach ($map in $maps) {
        Copy-Item -LiteralPath (Join-Path $localSrc $map) -Destination $localDst -Force
    }
    Write-Output "Local-only Earth maps installed in $localDst"
}

$devFile = Join-Path $dst "PluginData\dev.cfg"
if ($Dev -and $Configuration -eq 'Debug') {
    $lines = @(
        'REATMO_DEV',
        '{',
        "`tautoDiag = true",
        "`tautoImport = false"
    )
    $lines += '}'
    [System.IO.File]::WriteAllLines($devFile, $lines, (New-Object System.Text.UTF8Encoding $false))
} elseif ($Configuration -eq 'Debug' -and (Test-Path -LiteralPath $devFile)) {
    Remove-Item $devFile -Force
}

Write-Output "deployed to $dst"
Get-ChildItem $dst -Recurse -File | Where-Object { $_.FullName -notmatch '\\PluginData\\diag\\' } |
    ForEach-Object { "{0,10:N0}  {1}" -f $_.Length, $_.FullName.Substring($dst.Length + 1) }
exit 0
