# OpenSMB — Host-Only Unlimited Local SMB2/3 Server for Windows 10 & 11

**OpenSMB** is a native `.NET 8` user-space SMB2/3 file server + WPF desktop control panel built for Windows 10 and 11 hosts. Instead of routing traffic through Windows's built-in `LanmanServer` (`srv2.sys`, capped at 20 concurrent inbound sessions), OpenSMB serves local NTFS folders directly via `SMBLibrary` and `NTDirectoryFileSystem` over TCP Port 445—so LAN clients can connect seamlessly using **Windows File Explorer** (`\\<Host-IP>\Share`) and **Mapped Network Drives** (`Z:\`).

## Key Features (v1.4)

- **Secure by Default:** No hardcoded default passwords or open shares. First-run setup creates your initial account; passwords are encrypted at rest with Windows **DPAPI** (`LocalMachine`) inside `%ProgramData%\OpenSMB\config.json` with strict `SYSTEM` + `Administrators` NTFS ACLs.
- **IP Access Control:** Allowlist or Blocklist by single IP or CIDR subnet (e.g., `192.168.1.0/24`) applied live without restarting.
- **Per-User Share Permissions:** Configure Read-Only, Read & Write, or per-user access policies per shared folder.
- **Live Throughput & File Audit:** Monitor real-time Read/Write speeds, total bytes transferred, and file create/delete/rename audit events.
- **Dedicated Sessions Inspector:** View connected devices, open file paths with `Read/Write` access & duration, idle disconnect timeout, and one-click device disconnect.
- **Zero-Reload Live Updates & Search:** Adding/editing shares, users, and IP rules applies immediately; built-in search/filtering for shares, users, and activity logs.
- **In-App GitHub Updater & Tray Autostart:** Automatic update notifications with Skip/Later/Update Now and SHA-256 verification, plus optional start minimized to System Tray.

## Project Structure

- `.github/workflows/` — CI (`ci.yml`) and tag-triggered automated Release (`release.yml`) workflows.
- `LICENSE` & `THIRD-PARTY-NOTICES.md` — MIT license for OpenSMB + LGPL-3.0-or-later notices for `SMBLibrary`.
- `assets/OpenSMB.ico` & `assets/OpenSMB.png` — Multi-size transparent Windows 11 app icon.
- `installer/OpenSMB.iss` — Inno Setup 6 installer script (supports both full `OpenSMB-Setup.exe` and framework-dependent `OpenSMB-Setup-Slim.exe`).
- `scripts/Build-Installer.ps1` — Builds full and slim installers (`-Mode All | Full | Slim`) with SHA-256 checksums.
- `scripts/Free-Port445.ps1` & `scripts/Restore-WindowsSharing.ps1` — Admin Port 445 helpers.
- `src/OpenSMB.Core/` — Shared config models, DPAPI protector, CIDR IP filter evaluator, ACL-secured `ConfigStore`, and IPC protocol.
- `src/OpenSMB.Service/` — Windows Worker Service hosting `OpenSmbServerEngine`, `ObservableFileStore`, `Port445Manager`, `RollingFileLoggerProvider`, and `NamedPipeControlServer`.
- `src/OpenSMB.UI/` — Dark-themed WPF Desktop Dashboard with in-window overlays, System Tray integration, and GitHub updater.
- `tests/OpenSMB.Tests/` — xUnit test suite covering security, IP filtering, access evaluation, and file audit tracking.
- `tools/OpenSMB.StressTest/` — Multi-session `SMB2Client` stress-testing console tool.

## Build, Test & Package

```powershell
# Build & run unit/integration tests
dotnet build OpenSMB.sln -c Release
dotnet test OpenSMB.sln -c Release

# Build both Full (~69 MB standalone) & Slim (requires .NET 8 Desktop Runtime) installers
.\scripts\Build-Installer.ps1 -Mode All
```

## Notes & Licensing

- **OpenSMB License:** [MIT License](LICENSE)
- **Dependencies:** Uses [SMBLibrary](https://github.com/TalAloni/SMBLibrary) (`LGPL-3.0-or-later`) and `SMBLibrary.Win32`. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- **Windows Client EULA:** Windows 10/11 desktop license terms limit inbound device connections for file services. For commercial/enterprise deployments requiring high concurrency, verify compliance with Microsoft licensing or consider a dedicated Windows Server / Linux Samba host.
