#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Restores built-in Windows File and Printer Sharing (LanmanServer + srv2 + srvnet) on Port 445.
#>

Write-Host "=== OpenSMB: Restoring Default Windows Sharing ===" -ForegroundColor Cyan

$openSmb = Get-Service -Name "OpenSMBService" -ErrorAction SilentlyContinue
if ($openSmb -and $openSmb.Status -ne "Stopped") {
    Write-Host "[1/3] Stopping OpenSMBService..."
    Stop-Service -Name "OpenSMBService" -Force -ErrorAction SilentlyContinue
}

Write-Host "[2/3] Re-enabling srvnet, srv2, and LanmanServer..."
& sc.exe config srvnet start= demand | Out-Null
& sc.exe config srv2 start= demand | Out-Null
Set-Service -Name "LanmanServer" -StartupType Automatic
Start-Service -Name "LanmanServer" -ErrorAction SilentlyContinue

Write-Host "[3/3] Removing OpenSMB Firewall rule..."
Remove-NetFirewallRule -DisplayName "OpenSMB Server (TCP-In 445)" -ErrorAction SilentlyContinue

Write-Host "Windows built-in File Sharing has been restored." -ForegroundColor Green
