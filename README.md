# OpenSMB — Host-Only Unlimited Local SMB2/3 Server for Windows 10 & 11

**OpenSMB** is a native `.NET 8` user-space SMB2/3 file server + WPF desktop control panel built for Windows 10 and 11 hosts. Instead of routing traffic through Windows's built-in `LanmanServer` (`srv2.sys`, capped at 20 concurrent inbound sessions), OpenSMB serves local NTFS folders directly via `SMBLibrary` and `NTDirectoryFileSystem` over TCP Port 445—so LAN clients can connect seamlessly using **Windows File Explorer** (`\\<Host-IP>\Share`) and **Mapped Network Drives** (`Z:\`).

## Key Features (v1.3)

- **Secure by Default:** No hardcoded default passwords or open shares. On first launch, an Initial Setup wizard creates your account; credentials are encrypted at rest with Windows **DPAPI** (`LocalMachine`) inside `%ProgramData%\OpenSMB\config.json` with strict `SYSTEM` + `Administrators` NTFS permissions, and never echoed back over IPC.
- **Per-User Share Permissions:** Configure Read-Only, Read & Write, or per-user access policies per shared folder.
- **Zero-Reload Live Updates:** Adding/editing/toggling users and shares applies immediately on the running server without dropping active client connections.
- **Live Session Monitor & Kick:** Inspect connected client IPs, device names, dialects, open file handles, and disconnect clients on demand.
- **Multi-NIC & Hostname Picker:** Prioritizes physical Ethernet/Wi-Fi adapters over virtual/VPN interfaces and supports `\\HOSTNAME\Share`.
- **Rolling Logs & Diagnostics Export:** Daily rotating logs under `%ProgramData%\OpenSMB\logs\` plus 1-click sanitized Diagnostics `.zip` export.
- **Built-in NTLM Rate Limiting:** Protects against brute-force login attempts on the LAN.

## Project Structure

- `LICENSE` & `THIRD-PARTY-NOTICES.md` — MIT license for OpenSMB + LGPL-3.0-or-later notices for `SMBLibrary`.
- `assets/OpenSMB.ico` & `assets/OpenSMB.png` — Multi-size transparent Windows 11 app icon.
- `installer/OpenSMB.iss` — Inno Setup 6 installer script (supports fresh install, smart upgrade, crash recovery, and optional uninstall cleanup).
- `scripts/Build-Installer.ps1` — Builds self-contained `win-x64` binaries (`PublishSingleFile=false` for LGPL-3.0 DLL compliance), `dist\OpenSMB-Setup.exe`, and SHA-256 checksum.
- `scripts/Free-Port445.ps1` — Admin helper to stop/disable `LanmanServer`, release `srv2`, and open Windows Firewall TCP 445.
- `scripts/Restore-WindowsSharing.ps1` — 1-click restore of default Windows File Sharing.
- `src/OpenSMB.Core/` — Shared config models, DPAPI credential protector, ACL-secured `ConfigStore`, and Named Pipe IPC protocol.
- `src/OpenSMB.Service/` — Windows Worker Service hosting `OpenSmbServerEngine`, `Port445Manager`, `RollingFileLoggerProvider`, and `NamedPipeControlServer`.
- `src/OpenSMB.UI/` — Dark-themed WPF Desktop Dashboard with System Tray integration and single-instance window restore.
- `tools/OpenSMB.StressTest/` — Multi-session `SMB2Client` stress-testing console tool.

## Prerequisites (Host PC)

- Windows 10 or Windows 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) (for building from source; `OpenSMB-Setup.exe` is self-contained)
- Administrator privileges (required to bind TCP Port 445 and manage `LanmanServer`)

## Quick Start (Build & Run from Source)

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

4. **Launch the Desktop Dashboard (`OpenSMB.UI.exe`):**
   ```powershell
   .\src\OpenSMB.UI\bin\Release\net8.0-windows\OpenSMB.UI.exe
   ```
   Complete the **Initial Setup** prompt to create your first SMB user, then add shared folders under **Shared Folders**.

## Build Distributable Installer

```powershell
.\scripts\Build-Installer.ps1
```
Outputs `dist\OpenSMB-Setup.exe` and `dist\OpenSMB-Setup.exe.sha256`.

## Notes & Licensing

- **OpenSMB License:** [MIT License](LICENSE)
- **Dependencies:** Uses [SMBLibrary](https://github.com/TalAloni/SMBLibrary) (`LGPL-3.0-or-later`) and `SMBLibrary.Win32`. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- **Windows Client EULA:** Windows 10/11 desktop license terms limit inbound device connections for file services. For commercial/enterprise deployments requiring high concurrency, verify compliance with Microsoft licensing or consider a dedicated Windows Server / Linux Samba host.
