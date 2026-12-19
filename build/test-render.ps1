# Renders test images of the atmosphere and clouds with Unity in batch mode (a graphics device is needed,
# so this does not pass -nographics). Output: build\render-test\*.png
#   -Only <text>   render only the views whose name contains the text
param(
    [string]$Unity = "D:\Program Files\2019.4.18f1c1\Editor\Unity.exe",
    [string]$Only = ""
)

$root = Split-Path $PSScriptRoot -Parent
$logDir = Join-Path $root "build\logs"
$log = Join-Path $logDir "unity-render-test.log"
New-Item -ItemType Directory -Force $logDir | Out-Null
if (Test-Path $log) { Remove-Item $log -Force }

# The editor compiles its own copy of the Unity-only rendering classes the plugin uses.
$shared = Join-Path $root "UnityProject\Assets\ReAtmo\Editor\RenderCore"
New-Item -ItemType Directory -Force $shared | Out-Null
Copy-Item (Join-Path $root "Source\ReAtmo\RenderCore\*.cs") $shared -Force

$env:REATMO_TEST_ONLY = $Only
$unityArgs = @(
    '-batchmode', '-quit',
    '-projectPath', ('"' + (Join-Path $root 'UnityProject') + '"'),
    '-executeMethod', 'ReAtmo.EditorTools.RenderTest.Run',
    '-logFile', ('"' + $log + '"')
)
$p = Start-Process -FilePath $Unity -ArgumentList $unityArgs -WindowStyle Hidden -PassThru
# Wait for the editor itself only; helper processes it leaves behind would otherwise stall the script.
$p.WaitForExit()
"Unity exit code: $($p.ExitCode)"

if (Test-Path $log) {
    Select-String -Path $log -Pattern '\[ReAtmoTest\]|Shader error|Shader warning|error CS|Compilation failed|No valid Unity|license' |
        ForEach-Object { $_.Line } | Select-Object -Unique
}
Get-ChildItem (Join-Path $root "build\render-test") -Filter *.png -ErrorAction SilentlyContinue |
    ForEach-Object { "{0}  {1} bytes  {2}" -f $_.Name, $_.Length, $_.LastWriteTime }
if ($p.ExitCode -ne 0) { exit $p.ExitCode }
if (-not (Test-Path -LiteralPath $log) -or (Select-String -LiteralPath $log -Quiet -Pattern 'Shader error|error CS\d+|Compilation failed|finished, success=False')) {
    Write-Error "Unity failed: see $log"
    exit 1
}
exit 0
