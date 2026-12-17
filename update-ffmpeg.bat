@echo off
setlocal
REM Downloads the newest ffmpeg.exe and ffprobe.exe into the "tools" folder next to this file.
cd /d "%~dp0"

echo Updating ffmpeg and ffprobe in the tools folder...
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0get-ffmpeg.ps1"
if errorlevel 1 (
    echo.
    echo Update failed.
    pause
    exit /b 1
)
echo.
echo Done.
pause
exit /b 0
