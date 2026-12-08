# OpenSMB — Host-Only Unlimited Local SMB2/3 Server for Windows 10 & 11

**OpenSMB** is a native `.NET 8` user-space SMB2/3 file server + WPF desktop control panel built for Windows 10 and 11 hosts. Instead of routing traffic through Windows's built-in `LanmanServer` (`srv2.sys`, capped at 20 concurrent inbound sessions), OpenSMB serves local NTFS folders directly via `SMBLibrary` and `NTDirectoryFileSystem` over TCP Port 445—so LAN clients can connect seamlessly using **Windows File Explorer** (`\\<Host-IP>\Share`) and **Mapped Network Drives** (`Z:\`).

## Project Structure

- `assets/OpenSMB.ico` & `assets/OpenSMB.png` — Multi-size transparent Windows 11 app icon.
- `scripts/Free-Port445.ps1` — Admin helper to stop/disable `LanmanServer`, release `srv2`, and open Windows Firewall TCP 445.
- `scripts/Restore-WindowsSharing.ps1` — 1-click restore of default Windows File Sharing.
- `src/OpenSMB.Core/` — Shared config models, JSON `ConfigStore` (`%ProgramData%\OpenSMB\config.json`), and Named Pipe IPC protocol.
- `src/OpenSMB.Service/` — Windows Worker Service (also runnable as a Console app) hosting `SMBLibrary` SMB2/3 server, `Port445Manager`, and `NamedPipeControlServer`.
- `src/OpenSMB.UI/` — Dark-themed WPF Desktop Dashboard for managing shares, users, Port 445, and monitoring live client sessions.

## Prerequisites (Host PC)

- Windows 10 or Windows 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) (or Visual Studio 2022)
- Administrator privileges (required to bind TCP Port 445 and manage `LanmanServer`)

## Quick Start (Build & Test)

1. **Build the solution:**
   ```powershell
   dotnet build OpenSMB.sln -c Release
   ```

2. **Free TCP Port 445 (Run PowerShell as Administrator):**
   ```powershell
   .\scripts\Free-Port445.ps1
   ```
   > If the script warns that Windows kernel (`PID 4 / srvnet`) still holds Port 445, reboot once—after reboot, Port 445 will be completely free.

3. **Run the Server (as Administrator):**
   ```powershell
   .\src\OpenSMB.Service\bin\Release\net8.0-windows\OpenSMB.Service.exe
   ```
   On first run, OpenSMB creates `%ProgramData%\OpenSMB\config.json` with a default share `Public` and default user `admin` / `ChangeMe123!`. **Change this default password immediately from the UI.**

4. **Launch the Desktop Dashboard (`OpenSMB.UI.exe`):**
   ```powershell
   .\src\OpenSMB.UI\bin\Release\net8.0-windows\OpenSMB.UI.exe
   ```
   Add your local folders under **Shared Folders**, add users under **Users**, and click **Save & Reload Server**.

5. **Connect from any Windows 10/11 Client PC:**
   - **File Explorer:** `\\<HOST-IP>\Public`
   - **Mapped Drive:**
     ```cmd
     net use Z: \\<HOST-IP>\Public /user:admin ChangeMe123! /persistent:yes
     ```

## Install as an Auto-Start Windows Service

Run in an **Administrator** PowerShell:

```powershell
dotnet publish src\OpenSMB.Service\OpenSMB.Service.csproj -c Release -r win-x64 --self-contained false -o C:\Program Files\OpenSMB\Service
sc.exe create OpenSMBService binPath= "\"C:\Program Files\OpenSMB\Service\OpenSMB.Service.exe\"" start= auto DisplayName= "OpenSMB File Server"
sc.exe start OpenSMBService
```

## Notes & Licensing

- **Dependencies:** Uses the open-source [SMBLibrary](https://github.com/TalAloni/SMBLibrary) (`LGPL-3.0-or-later`) and `SMBLibrary.Win32`.
- **Windows Client EULA:** Windows 10/11 desktop license terms limit inbound device connections for file services. For commercial/enterprise deployments requiring high concurrency, verify compliance with Microsoft licensing or consider a dedicated Windows Server / Linux Samba host.
