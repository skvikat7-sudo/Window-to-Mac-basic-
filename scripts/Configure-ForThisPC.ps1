param(
    [switch]$SkipTests,
    [switch]$SwitchBalancedPowerPlan
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

$userDotnet = Join-Path $env:USERPROFILE ".dotnet"
if ((Test-Path $userDotnet) -and ($env:PATH -notlike "*$userDotnet*")) {
    $env:PATH = "$userDotnet;$env:PATH"
}

Write-Host "==================================================================" -ForegroundColor Cyan
Write-Host "  PROJECT CRYSTAL - PC Requirements Check & Hardware Auto-Tuner" -ForegroundColor Cyan
Write-Host "==================================================================" -ForegroundColor Cyan
Write-Host ""

$osBuild = [Environment]::OSVersion.Version.Build
$is64Bit = [Environment]::Is64BitOperatingSystem
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$cs = Get-CimInstance Win32_ComputerSystem | Select-Object -First 1
$gpus = Get-CimInstance Win32_VideoController

$ramGb = [math]::Round($cs.TotalPhysicalMemory / 1GB, 1)
$threads = [int]$cpu.NumberOfLogicalProcessors
$primaryGpu = ($gpus | Where-Object { $_.Name -notmatch "Basic|Remote|Mirage|Parsec" } | Select-Object -First 1)
if (-not $primaryGpu) { $primaryGpu = $gpus | Select-Object -First 1 }
$gpuName = if ($primaryGpu) { $primaryGpu.Name } else { "Unknown GPU" }
$isBasicGpu = ($gpuName -match "Basic Render|WARP|Software")

$activeScheme = (powercfg /getactivescheme 2>$null) -join ""
$isHighPerfPlan = ($activeScheme -match "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" -or $activeScheme -match "High performance|Ultimate")

if ($SwitchBalancedPowerPlan -and $isHighPerfPlan) {
    Write-Host "[Power] Switching active Windows Power Plan to Balanced (thermal optimization)..." -ForegroundColor Yellow
    powercfg /setactive 381b4222-f694-41f0-9685-ff5bb260df2e
    $activeScheme = (powercfg /getactivescheme 2>$null) -join ""
    $isHighPerfPlan = $false
}

Write-Host "Minimum Requirements   : Win 10 2004+ (19041) x64 | 4+ threads | 8 GB RAM | Direct3D 11 GPU | .NET 8"
Write-Host "Recommended Specs      : Win 11 x64 | 8+ threads | 16 GB RAM | 2+ GB D3D11 GPU | Balanced Power Plan"
Write-Host "------------------------------------------------------------------"
Write-Host ("This PC OS             : Windows Build {0} (64-bit={1})" -f $osBuild, $is64Bit)
Write-Host ("This PC CPU            : {0} ({1} threads)" -f $cpu.Name.Trim(), $threads)
Write-Host ("This PC RAM            : {0:N1} GB" -f $ramGb)
Write-Host ("This PC GPU            : {0}" -f $gpuName)
Write-Host ("Windows Power Plan     : {0}" -f $activeScheme)

$meetsMin = $is64Bit -and ($osBuild -ge 19041) -and (-not $isBasicGpu) -and ($threads -ge 2) -and ($ramGb -ge 5.5)
$meetsRec = $meetsMin -and ($threads -ge 8) -and ($ramGb -ge 12.0)

Write-Host ""
if (-not $meetsMin) {
    Write-Host "[CHECK] Below minimum GPU/CPU/RAM threshold -> Eco + Wallpaper Composited mode will be applied." -ForegroundColor Yellow
} elseif ($meetsRec) {
    Write-Host "[CHECK] Exceeds Recommended Requirements -> Smooth Ultra / Balanced ready." -ForegroundColor Green
} else {
    Write-Host "[CHECK] Meets Minimum Requirements -> Smooth Balanced / Eco ready." -ForegroundColor Green
}

if ($isHighPerfPlan) {
    Write-Host "[THERMAL TIP] Windows is using 'High performance' power plan. Laptops often stay warmer/louder" -ForegroundColor Yellow
    Write-Host "              at idle under High performance. Re-run with -SwitchBalancedPowerPlan or run:" -ForegroundColor Yellow
    Write-Host "              powercfg /setactive 381b4222-f694-41f0-9685-ff5bb260df2e" -ForegroundColor Yellow
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET 8 SDK was not found on PATH. Install .NET 8.0 SDK (x64) first: https://dotnet.microsoft.com/en-us/download/dotnet/8.0"
}

Write-Host ""
Write-Host "=== 1. Building ProjectCrystal.Shell (Release) ===" -ForegroundColor Cyan
dotnet build (Join-Path $root "src\ProjectCrystal.Shell\ProjectCrystal.Shell.csproj") --configuration Release
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }

if (-not $SkipTests) {
    Write-Host ""
    Write-Host "=== 2. Running Test & GPU Hardware Verification Suite ===" -ForegroundColor Cyan
    dotnet test (Join-Path $root "src\ProjectCrystal.Tests\ProjectCrystal.Tests.csproj") --configuration Release
    if ($LASTEXITCODE -ne 0) { throw "Tests failed with exit code $LASTEXITCODE" }
}

Write-Host ""
Write-Host "=== 3. Running Live GPU Shader & PC Auto-Tune Calibration ===" -ForegroundColor Cyan
$shellExe = Join-Path $root "src\ProjectCrystal.Shell\bin\Release\net8.0-windows10.0.22621.0\ProjectCrystal.exe"
if (-not (Test-Path $shellExe)) {
    $shellExe = Get-ChildItem -Path (Join-Path $root "src\ProjectCrystal.Shell\bin\Release") -Filter "ProjectCrystal.exe" -Recurse | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $shellExe -or -not (Test-Path $shellExe)) {
    throw "Built ProjectCrystal.exe not found under src\ProjectCrystal.Shell\bin\Release."
}

$tuner = Start-Process -FilePath $shellExe -ArgumentList '--auto-tune' -Wait -PassThru
if ($tuner.ExitCode -ne 0) { throw "Auto-tune exited with code $($tuner.ExitCode)" }

Write-Host ""
Write-Host "=== Calibration Saved ===" -ForegroundColor Green
Write-Host "Config : $env:LOCALAPPDATA\ProjectCrystal\config.json"
Write-Host "Report : $env:LOCALAPPDATA\ProjectCrystal\autotune_report.txt"
Write-Host "Next   : Run .\package.ps1 to build dist\ProjectCrystalSetup.exe, or launch ProjectCrystal.exe."
