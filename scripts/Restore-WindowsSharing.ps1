#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Restores built-in Windows File and Printer Sharing (LanmanServer) on Port 445.
#>

Write-Host "=== OpenSMB: Restoring Default Windows Sharing ===" -ForegroundColor Cyan

# Stop OpenSMB service if installed
$openSmb = Get-Service -Name "OpenSMBService" -ErrorAction SilentlyContinue
if ($openSmb -and $openSmb.Status -ne "Stopped") {
    Write-Host "[1/2] Stopping OpenSMBService..."
    Stop-Service -Name "OpenSMBService" -Force -ErrorAction SilentlyContinue
}

Write-Host "[2/2] Re-enabling and starting LanmanServer..."
Set-Service -Name "LanmanServer" -StartupType Automatic
Start-Service -Name "LanmanServer" -ErrorAction SilentlyContinue

Write-Host "Windows built-in File Sharing has been restored." -ForegroundColor Green
