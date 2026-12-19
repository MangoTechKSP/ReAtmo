# Builds the shader bundles with Unity in batch mode. Output: build\shaders\reatmo-<platform>.bundle
param(
    [string]$Unity = "D:\Program Files\2019.4.18f1c1\Editor\Unity.exe",
    [switch]$Dev
)

$root = Split-Path $PSScriptRoot -Parent
$logDir = Join-Path $root "build\logs"
$log = Join-Path $logDir "unity-shaders.log"
New-Item -ItemType Directory -Force $logDir, (Join-Path $root "build\shaders") | Out-Null
if (Test-Path $log) { Remove-Item $log -Force }

$unityArgs = @(
    '-batchmode', '-nographics', '-quit',
    '-projectPath', ('"' + (Join-Path $root 'UnityProject') + '"'),
    '-executeMethod', 'ReAtmo.EditorTools.BuildBundles.BuildAll',
    '-logFile', ('"' + $log + '"')
)
$env:REATMO_DEV_SHADERS = if($Dev) {'1'} else {'0'}
$p = Start-Process -FilePath $Unity -ArgumentList $unityArgs -WindowStyle Hidden -PassThru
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
if (-not (Test-Path -LiteralPath $log) -or (Select-String -LiteralPath $log -Quiet -Pattern 'Shader error|error CS\d+|Compilation failed|finished, success=False')) {
    Write-Error "Unity failed: see $log"
    exit 1
}
exit 0
