#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Frees TCP Port 445 on Windows 10/11 so OpenSMB can listen directly for Windows Explorer & Mapped Drives.
.DESCRIPTION
    Stops and sets LanmanServer (built-in Windows Server service) to Manual, stops srv2 if still bound,
    and ensures Windows Firewall allows inbound TCP 445 on Private/Domain profiles.
    Note: Outbound SMB (LanmanWorkstation) remains enabled so this PC can still access other network shares.
#>

Write-Host "=== OpenSMB: Preparing TCP Port 445 ===" -ForegroundColor Cyan

# 1. Stop and set LanmanServer to Manual
$svc = Get-Service -Name "LanmanServer" -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne "Stopped") {
        Write-Host "[1/3] Stopping Windows Server service (LanmanServer)..."
        Stop-Service -Name "LanmanServer" -Force -ErrorAction SilentlyContinue
    }
    Set-Service -Name "LanmanServer" -StartupType Disabled
    Write-Host "      LanmanServer disabled." -ForegroundColor Green
}

# 2. Check if srv2 kernel driver still holds Port 445
$port445 = Get-NetTCPConnection -LocalPort 445 -State Listen -ErrorAction SilentlyContinue
if ($port445) {
    Write-Host "[2/3] Port 445 is still held by PID $($port445[0].OwningProcess). Attempting to stop srv2..." -ForegroundColor Yellow
    & sc.exe stop srv2 | Out-Null
    Start-Sleep -Seconds 2
    $port445After = Get-NetTCPConnection -LocalPort 445 -State Listen -ErrorAction SilentlyContinue
    if ($port445After) {
        Write-Host "      WARNING: Windows kernel (PID 4 / srvnet) still holds Port 445." -ForegroundColor Red
        Write-Host "      Please REBOOT your PC once; after reboot Port 445 will be completely free for OpenSMB." -ForegroundColor Yellow
    } else {
        Write-Host "      Port 445 is now FREE!" -ForegroundColor Green
    }
} else {
    Write-Host "[2/3] Port 445 is FREE!" -ForegroundColor Green
}

# 3. Ensure Firewall rule for OpenSMB
Write-Host "[3/3] Configuring Windows Firewall rule for OpenSMB (TCP 445)..."
$ruleName = "OpenSMB Server (TCP-In 445)"
if (-not (Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName $ruleName `
        -Direction Inbound `
        -Protocol TCP `
        -LocalPort 445 `
        -Action Allow `
        -Profile Private,Domain | Out-Null
    Write-Host "      Firewall rule created." -ForegroundColor Green
} else {
    Enable-NetFirewallRule -DisplayName $ruleName | Out-Null
    Write-Host "      Firewall rule already exists and is enabled." -ForegroundColor Green
}

Write-Host "Done! You can now start OpenSMB." -ForegroundColor Cyan
