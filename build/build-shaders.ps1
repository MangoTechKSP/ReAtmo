# Builds the shader bundles with Unity in batch mode. Output: build\shaders\reatmo-<platform>.bundle
param(
    [string]$Unity = "D:\Program Files\2019.4.18f1c1\Editor\Unity.exe",
    [switch]$Dev
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'shader-inputs.ps1')
$project = Join-Path $root 'UnityProject'
$sourceHash = Get-ReAtmoShaderSourceHash $project
$logDir = Join-Path $root "build\logs"
$log = Join-Path $logDir "unity-shaders.log"
New-Item -ItemType Directory -Force $logDir, (Join-Path $root "build\shaders") | Out-Null
$receipt = Join-Path $logDir 'shader-build.json'
foreach ($path in $log,$receipt) {
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
}

$unityArgs = @(
    '-batchmode', '-nographics', '-quit',
    '-projectPath', ('"' + $project + '"'),
    '-executeMethod', 'ReAtmo.EditorTools.BuildBundles.BuildAll',
    '-logFile', ('"' + $log + '"')
)
$previousDev = $env:REATMO_DEV_SHADERS
try {
    $env:REATMO_DEV_SHADERS = if($Dev) {'1'} else {'0'}
    $p = Start-Process -FilePath $Unity -ArgumentList $unityArgs -WindowStyle Hidden -PassThru
} finally { $env:REATMO_DEV_SHADERS = $previousDev }
# Wait for the editor itself only; helper processes it leaves behind would otherwise stall the script.
$p.WaitForExit()
"Unity exit code: $($p.ExitCode)"

if (Test-Path $log) {
    Select-String -Path $log -Pattern '\[ReAtmoBuild\]|Shader error|error CS|Compilation failed|No valid Unity|license' |
        ForEach-Object { $_.Line } | Select-Object -Unique
}
Get-ChildItem (Join-Path $root "build\shaders") -Filter *.bundle -ErrorAction SilentlyContinue |
    ForEach-Object { "{0}  {1} bytes  {2}" -f $_.Name, $_.Length, $_.LastWriteTime }
if ($p.ExitCode -ne 0) { exit $p.ExitCode }
if (-not (Test-Path -LiteralPath $log) -or
    !(Select-String -LiteralPath $log -Quiet -SimpleMatch -Pattern '[ReAtmoBuild] finished, success=True') -or
    (Select-String -LiteralPath $log -Quiet -Pattern 'Shader error|error CS\d+|Compilation failed|finished, success=False')) {
    Write-Error "Unity failed: see $log"
    exit 1
}

# Only successful targets from this invocation are eligible for the release archive.
$records = foreach ($line in Get-Content -LiteralPath $log) {
    if ($line -match '^\[ReAtmoBuild\] built (Standalone\w+) (reatmo-\w+\.bundle) ([\w+]+) ') {
        $target, $name, $apis = $Matches[1], $Matches[2], $Matches[3]
        $built = Join-Path $root "build\shaders\$target\$name"
        [ordered]@{
            target = $target
            name = $name
            graphicsAPIs = $apis.Split('+')
            sha256 = (Get-FileHash -LiteralPath $built -Algorithm SHA256).Hash
            manifestSha256 = (Get-FileHash -LiteralPath "$built.manifest" -Algorithm SHA256).Hash
        }
    }
}
if ('StandaloneWindows64' -notin @($records.target)) { throw "Missing Windows build record in $log" }
if ((Get-ReAtmoShaderSourceHash $project) -ne $sourceHash) {
    throw 'Shader sources changed during the build. Run build-shaders.ps1 again.'
}
[ordered]@{
    dev = [bool]$Dev
    shaderSourceSha256 = $sourceHash
    bundles = @($records)
} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $receipt -Encoding UTF8
exit 0
