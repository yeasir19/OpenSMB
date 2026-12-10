<#
.SYNOPSIS
    Builds a single self-contained Windows Installer: dist\OpenSMB-Setup.exe
.DESCRIPTION
    1. Cleans publish folders and publishes OpenSMB.Service and OpenSMB.UI as self-contained win-x64 binaries
       (keeping SMBLibrary DLLs unmerged for LGPL-3.0 relinking compliance; stripped of unused satellite languages and PDBs).
    2. Locates Inno Setup 6 (ISCC.exe), installing it via winget if missing.
    3. Compiles installer\OpenSMB.iss into dist\OpenSMB-Setup.exe and generates SHA-256 checksum.
#>

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

if (Test-Path "publish\Service") { Remove-Item "publish\Service" -Recurse -Force }
if (Test-Path "publish\UI") { Remove-Item "publish\UI" -Recurse -Force }

Write-Host "=== [1/3] Publishing Self-Contained OpenSMB.Service (win-x64) ===" -ForegroundColor Cyan
dotnet publish src\OpenSMB.Service\OpenSMB.Service.csproj `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false `
    -p:DebugType=none -p:DebugSymbols=false `
    -p:SatelliteResourceLanguages=en `
    -o publish\Service

Write-Host "=== [2/3] Publishing Self-Contained OpenSMB.UI (win-x64) ===" -ForegroundColor Cyan
dotnet publish src\OpenSMB.UI\OpenSMB.UI.csproj `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false `
    -p:DebugType=none -p:DebugSymbols=false `
    -p:SatelliteResourceLanguages=en `
    -o publish\UI

# Remove crash-dump helper binaries not needed in production installer
foreach ($dump in @("publish\Service\createdump.exe", "publish\UI\createdump.exe")) {
    if (Test-Path $dump) { Remove-Item $dump -Force }
}

Write-Host "=== [3/3] Compiling Single Executable Installer (dist\OpenSMB-Setup.exe) ===" -ForegroundColor Cyan
$isccCandidates = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)

$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    Write-Host "Inno Setup 6 not found. Installing via winget..." -ForegroundColor Yellow
    winget install --id JRSoftware.InnoSetup -e --accept-source-agreements --accept-package-agreements
    $iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}

if (-not $iscc) {
    throw "Could not locate ISCC.exe. Please install Inno Setup 6 from https://jrsoftware.org/isdl.php and re-run this script."
}

& $iscc "installer\OpenSMB.iss"

$setupExe = Join-Path $RepoRoot "dist\OpenSMB-Setup.exe"
$hash = (Get-FileHash -Path $setupExe -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$setupExe.sha256" -Value "$hash *OpenSMB-Setup.exe" -Encoding ASCII

$sizeMb = [Math]::Round((Get-Item $setupExe).Length / 1MB, 2)
Write-Host ""
Write-Host "SUCCESS! Your distributable installer is ready:" -ForegroundColor Green
Write-Host "  $setupExe ($sizeMb MB)" -ForegroundColor White
Write-Host "  SHA-256: $hash" -ForegroundColor Gray
