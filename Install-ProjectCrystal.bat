@echo off
setlocal EnableExtensions
title Project Crystal - Installer & Launcher

echo ============================================================
echo   PROJECT CRYSTAL - Liquid Glass Desktop for Windows 11
echo ============================================================
echo   Minimum PC: Win 10 2004+ / Win 11 x64, 4+ threads,
echo               8 GB RAM, Direct3D 11 GPU, .NET 8 Desktop x64
echo   Recommended: 8+ threads, 16 GB RAM, Balanced Power Plan
echo ============================================================
echo.

:: Check for .NET 8 Desktop Runtime (x64)
set "X64_DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
if defined ProgramW6432 set "X64_DOTNET=%ProgramW6432%\dotnet\dotnet.exe"
if exist "%X64_DOTNET%" (
    "%X64_DOTNET%" --list-runtimes 2>nul | findstr /B /L /C:"Microsoft.WindowsDesktop.App 8." >nul
    if not errorlevel 1 goto :runtime_ready
)

echo [1/2] .NET 8 Desktop Runtime ^(x64^) not detected. Installing via winget...
where winget >nul 2>nul
if not errorlevel 1 (
    winget install --id Microsoft.DotNet.DesktopRuntime.8 -e --architecture x64 --accept-package-agreements --accept-source-agreements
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

:runtime_ready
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
