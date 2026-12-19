@echo off
setlocal
chcp 65001 >nul
set "TOOL_DIR=%~dp0"
set "SCRIPT=%TOOL_DIR%Invoke-ReAtmoTool.ps1"

if not exist "%SCRIPT%" (
    echo [ERROR] Missing Invoke-ReAtmoTool.ps1 next to this bat file.
    pause
    exit /b 1
)

where powershell.exe >nul 2>nul
if errorlevel 1 (
    echo [ERROR] Windows PowerShell was not found.
    pause
    exit /b 1
)

if "%~1"=="" (
    powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%" -Action Menu
) else (
    powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%" %*
)
set "TOOL_EXIT=%ERRORLEVEL%"

if not "%TOOL_EXIT%"=="0" (
    echo.
    echo ReAtmo tool exited with code %TOOL_EXIT%.
    pause
)
endlocal & exit /b %TOOL_EXIT%
