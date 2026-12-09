$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$dist = Join-Path $root "dist"
Write-Host "=== 1. Running Automated Tests ==="
dotnet test (Join-Path $root "src\ProjectCrystal.Tests\ProjectCrystal.Tests.csproj") --configuration Release
if ($LASTEXITCODE -ne 0) { throw "Tests failed with exit code $LASTEXITCODE" }

Write-Host "=== 2. Publishing ProjectCrystal.Shell (Release win-x64) ==="
New-Item -ItemType Directory -Path $dist -Force | Out-Null
$stage = Join-Path $dist ([Guid]::NewGuid().ToString("N"))
$payloadDir = Join-Path $stage "payload"
$payloadZip = Join-Path $stage "payload.zip"
$installerOut = Join-Path $stage "installer"
try {
    dotnet publish (Join-Path $root "src\ProjectCrystal.Shell\ProjectCrystal.Shell.csproj") `
        --configuration Release `
        --runtime win-x64 `
        --self-contained false `
        --output $payloadDir
    if ($LASTEXITCODE -ne 0) { throw "Shell publish failed with exit code $LASTEXITCODE" }

    Write-Host "=== 3. Creating Embedded Installer Payload ==="
    Compress-Archive -Path (Join-Path $payloadDir "*") -DestinationPath $payloadZip -CompressionLevel Optimal

    Write-Host "=== 4. Building Standalone ProjectCrystalSetup.exe ==="
    dotnet publish (Join-Path $root "src\ProjectCrystal.Installer\ProjectCrystal.Installer.csproj") `
        --configuration Release `
        --runtime win-x64 `
        --self-contained false `
        -p:PublishSingleFile=true `
        "-p:CrystalPayload=$payloadZip" `
        --output $installerOut

    if ($LASTEXITCODE -ne 0) { throw "Installer publish failed with exit code $LASTEXITCODE" }

    $setup = Join-Path $dist "ProjectCrystalSetup.exe"
    $builtSetup = Join-Path $installerOut "ProjectCrystalSetup.exe"
    if (Test-Path $setup) {
        [IO.File]::Replace($builtSetup, $setup, (Join-Path $stage "previous.exe"))
    } else {
        [IO.File]::Move($builtSetup, $setup)
    }
} finally {
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
}

Write-Host "=== 5. Package Ready ==="
Get-Item (Join-Path $dist "ProjectCrystalSetup.exe") | Select-Object Name, Length, FullName
