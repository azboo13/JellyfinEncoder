@echo off
setlocal
REM ---------------------------------------------------------------------------
REM Builds a single-file, self-contained Windows exe into .\publish\win-x64
REM Double-click this file, or run it from a command prompt. Needs the .NET SDK.
REM The window always waits for a key at the end so you can read the result.
REM (CI use: build.bat nopause)
REM The full build output is saved in build-log.txt next to this file.
REM ---------------------------------------------------------------------------

cd /d "%~dp0"
set "LOG=%~dp0build-log.txt"
set "PAUSE_CMD=pause"
if /i "%~1"=="nopause" set "PAUSE_CMD=rem"

where dotnet >nul 2>nul
if errorlevel 1 (
    echo The .NET SDK was not found.
    echo Install the .NET SDK from https://dotnet.microsoft.com/download and run this file again.
    goto :fail
)
for /f "delims=" %%v in ('dotnet --version') do echo Using .NET SDK %%v

REM ffmpeg.exe and ffprobe.exe are downloaded once straight into .\publish\win-x64\tools (next to the program).
set "TOOLS=%~dp0publish\win-x64\tools"
if not exist "%TOOLS%\ffmpeg.exe" (
    echo ffmpeg was not found in the tools folder, downloading the newest build...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0get-ffmpeg.ps1" -OutDir "%TOOLS%"
    if errorlevel 1 goto :fail
)

echo.
echo Building JellyfinEncoder. The first build downloads packages and can take a few minutes...
dotnet publish "%~dp0JellyfinEncoder.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "%~dp0publish\win-x64" > "%LOG%" 2>&1
if errorlevel 1 goto :builderror

if not exist "%~dp0publish\win-x64\JellyfinEncoder.exe" (
    echo The build reported success but JellyfinEncoder.exe was not created. See the log: %LOG%
    goto :fail
)

echo.
echo Done: %~dp0publish\win-x64\JellyfinEncoder.exe
echo ffmpeg.exe and ffprobe.exe are in the "tools" folder next to the program. Keep that folder with it.
%PAUSE_CMD%
exit /b 0

:builderror
echo.
echo ---------------- build errors ----------------
findstr /i /c:": error " "%LOG%"
echo -----------------------------------------------
echo Last lines of the build output:
powershell -NoProfile -Command "Get-Content -Tail 25 -LiteralPath '%LOG%'"
echo.
echo The full output is saved in: %LOG%
goto :fail

:fail
echo.
echo Build failed.
%PAUSE_CMD%
exit /b 1
