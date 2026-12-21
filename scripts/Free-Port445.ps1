#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Frees TCP Port 445 on Windows 10/11 so OpenSMB can listen directly for Windows Explorer & Mapped Drives.
#>

Write-Host "=== OpenSMB: Preparing TCP Port 445 ===" -ForegroundColor Cyan

$svc = Get-Service -Name "LanmanServer" -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne "Stopped") {
        Write-Host "[1/3] Stopping Windows Server service (LanmanServer)..."
        Stop-Service -Name "LanmanServer" -Force -ErrorAction SilentlyContinue
    }
    Set-Service -Name "LanmanServer" -StartupType Disabled
    Write-Host "      LanmanServer disabled." -ForegroundColor Green
}

& sc.exe config srv start= disabled 2>$null | Out-Null
& sc.exe stop srv 2>$null | Out-Null
& sc.exe config srv2 start= disabled | Out-Null
& sc.exe stop srv2 | Out-Null
& sc.exe config srvnet start= disabled | Out-Null
& sc.exe stop srvnet | Out-Null
if ((Get-Service -Name "srvnet" -ErrorAction SilentlyContinue).Status -ne "Stopped") {
    & net.exe stop srvnet /y 2>$null | Out-Null
}
Start-Sleep -Seconds 2

$port445 = Get-NetTCPConnection -LocalPort 445 -State Listen -ErrorAction SilentlyContinue
if ($port445) {
    Write-Host "[2/3] Port 445 is still held by PID $($port445[0].OwningProcess). A one-time reboot will release it completely." -ForegroundColor Yellow
} else {
    Write-Host "[2/3] Port 445 is FREE!" -ForegroundColor Green
}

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
    Write-Host "      Firewall rule enabled." -ForegroundColor Green
}

Write-Host "Done!" -ForegroundColor Cyan
