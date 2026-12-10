<#
.SYNOPSIS
    Builds OpenSMB Windows Installers:
      - dist\OpenSMB-Setup.exe      (Self-contained win-x64, zero prerequisites)
      - dist\OpenSMB-Setup-Slim.exe (Framework-dependent win-x64, requires .NET 8 Desktop Runtime)
.PARAMETER Mode
    All (default), Full, or Slim.
#>
param(
    [ValidateSet("All", "Full", "Slim")]
    [string]$Mode = "All"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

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

function Build-Variant([bool]$Slim) {
    $suffix = if ($Slim) { "-Slim" } else { "" }
    $selfContained = if ($Slim) { "false" } else { "true" }
    $svcDir = "publish\Service$suffix"
    $uiDir = "publish\UI$suffix"
    $setupFile = Join-Path $RepoRoot "dist\OpenSMB-Setup$suffix.exe"

    if (Test-Path $svcDir) { Remove-Item $svcDir -Recurse -Force }
    if (Test-Path $uiDir) { Remove-Item $uiDir -Recurse -Force }

    Write-Host "=== Publishing OpenSMB.Service (win-x64, self-contained=$selfContained) ===" -ForegroundColor Cyan
    dotnet publish src\OpenSMB.Service\OpenSMB.Service.csproj `
        -c Release -r win-x64 --self-contained $selfContained `
        -p:PublishSingleFile=false `
        -p:DebugType=none -p:DebugSymbols=false `
        -p:SatelliteResourceLanguages=en `
        -o $svcDir

    Write-Host "=== Publishing OpenSMB.UI (win-x64, self-contained=$selfContained) ===" -ForegroundColor Cyan
    dotnet publish src\OpenSMB.UI\OpenSMB.UI.csproj `
        -c Release -r win-x64 --self-contained $selfContained `
        -p:PublishSingleFile=false `
        -p:DebugType=none -p:DebugSymbols=false `
        -p:SatelliteResourceLanguages=en `
        -o $uiDir

    foreach ($dump in @("$svcDir\createdump.exe", "$uiDir\createdump.exe")) {
        if (Test-Path $dump) { Remove-Item $dump -Force }
    }

    Write-Host "=== Compiling $setupFile ===" -ForegroundColor Cyan
    if ($Slim) {
        & $iscc "/DSlimBuild" "installer\OpenSMB.iss"
    } else {
        & $iscc "installer\OpenSMB.iss"
    }

    $hash = (Get-FileHash -Path $setupFile -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path "$setupFile.sha256" -Value "$hash *$(Split-Path -Leaf $setupFile)" -Encoding ASCII

    $sizeMb = [Math]::Round((Get-Item $setupFile).Length / 1MB, 2)
    Write-Host "READY: $setupFile ($sizeMb MB) | SHA-256: $hash" -ForegroundColor Green
}

if ($Mode -in @("All", "Full")) { Build-Variant -Slim $false }
if ($Mode -in @("All", "Slim")) { Build-Variant -Slim $true }
