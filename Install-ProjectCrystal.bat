@echo off
setlocal EnableExtensions
title Project Crystal - Installer & Launcher

echo ============================================================
echo   PROJECT CRYSTAL - Liquid Glass Desktop for Windows 11
echo ============================================================
echo   Windows 10 build 19041+ or Windows 11 x64
echo   Direct3D 11 hardware graphics and .NET 8 Desktop x64
echo   Use a freshly packaged installer for measured setup.
echo ============================================================
echo.

:: Check for .NET 8 Desktop Runtime (x64)
set "HAS_DOTNET8=0"
where dotnet >nul 2>nul
if %ERRORLEVEL%==0 (
    dotnet --list-runtimes 2>nul | findstr /R "Microsoft\.WindowsDesktop\.App 8\." >nul 2>nul
    if %ERRORLEVEL%==0 set "HAS_DOTNET8=1"
)

if "%HAS_DOTNET8%"=="0" (
    if exist "%ProgramFiles%\dotnet\shared\Microsoft.WindowsDesktop.App\8.*" set "HAS_DOTNET8=1"
)

if "%HAS_DOTNET8%"=="0" (
    echo [1/2] .NET 8 Desktop Runtime not detected. Installing via winget...
    where winget >nul 2>nul
    if %ERRORLEVEL%==0 (
        winget install --id Microsoft.DotNet.DesktopRuntime.8 -e --accept-package-agreements --accept-source-agreements
        if errorlevel 1 (
            echo.
            echo Could not auto-install .NET 8 Desktop Runtime.
            echo Please download and install it from:
            echo   https://dotnet.microsoft.com/en-us/download/dotnet/8.0
            echo Then re-run this script.
            pause
            exit /b 1
        )
    ) else (
        echo Please install .NET 8.0 Desktop Runtime ^(x64^) from:
        echo   https://dotnet.microsoft.com/en-us/download/dotnet/8.0
        echo Then re-run this script.
        pause
        exit /b 1
    )
) else (
    echo [1/2] .NET 8 Desktop Runtime detected.
)

echo [2/2] Launching Project Crystal Setup...
if exist "%~dp0dist\ProjectCrystalSetup.exe" (
    start "" "%~dp0dist\ProjectCrystalSetup.exe"
) else (
    echo Prebuilt installer not found. Obtain a trusted release installer.
    echo Developers may build separately using package.ps1.
    pause
    exit /b 1
)

exit /b 0
