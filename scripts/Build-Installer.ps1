<#
.SYNOPSIS
    Builds a single self-contained Windows Installer: dist\OpenSMB-Setup.exe
.DESCRIPTION
    1. Publishes OpenSMB.Service and OpenSMB.UI as self-contained win-x64 binaries (no .NET SDK needed on target PCs).
    2. Locates Inno Setup 6 (ISCC.exe), installing it via winget if missing.
    3. Compiles installer\OpenSMB.iss into dist\OpenSMB-Setup.exe.
#>

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

Write-Host "=== [1/3] Publishing Self-Contained OpenSMB.Service (win-x64) ===" -ForegroundColor Cyan
dotnet publish src\OpenSMB.Service\OpenSMB.Service.csproj `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o publish\Service

Write-Host "=== [2/3] Publishing Self-Contained OpenSMB.UI (win-x64) ===" -ForegroundColor Cyan
dotnet publish src\OpenSMB.UI\OpenSMB.UI.csproj `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o publish\UI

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

Write-Host ""
Write-Host "SUCCESS! Your distributable installer is ready:" -ForegroundColor Green
Write-Host "  $RepoRoot\dist\OpenSMB-Setup.exe" -ForegroundColor White
