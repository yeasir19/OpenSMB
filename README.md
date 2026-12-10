<p align="center">
  <img src="assets/OpenSMB.png" alt="OpenSMB Logo" width="96" />
</p>

<h1 align="center">OpenSMB</h1>

<p align="center">
  <strong>Host-only unlimited local SMB2/3 file server &amp; desktop control panel for Windows 10 &amp; 11</strong>
</p>

<p align="center">
  <a href="https://github.com/yeasir19/OpenSMB/actions/workflows/ci.yml">
    <img src="https://github.com/yeasir19/OpenSMB/actions/workflows/ci.yml/badge.svg" alt="CI Build &amp; Test" />
  </a>
  <a href="https://github.com/yeasir19/OpenSMB/releases/latest">
    <img src="https://img.shields.io/github/v/release/yeasir19/OpenSMB?color=2563EB&label=Release" alt="Latest Release" />
  </a>
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/License-MIT-10B981.svg" alt="MIT License" />
  </a>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-0EA5E9.svg" alt="Windows 10/11 x64" />
  <img src="https://img.shields.io/badge/.NET-8.0-512BD4.svg" alt=".NET 8" />
</p>

---

**OpenSMB** is a native `.NET 8` user-space SMB2/3 file server and dark-themed WPF dashboard for Windows 10 and 11 hosts. Instead of routing traffic through Windows's built-in `LanmanServer` (`srv2.sys`, capped at 20 concurrent inbound sessions), OpenSMB serves local NTFS folders directly via `SMBLibrary` and `NTDirectoryFileSystem` over TCP Port 445—so LAN clients connect seamlessly using **Windows File Explorer** (`\\<Host-IP>\Share`) and **Mapped Network Drives** (`Z:\`).

---

## Download & Install

Get the latest installers from the **[GitHub Releases](https://github.com/yeasir19/OpenSMB/releases/latest)** page:

| Installer | Size | Requirements | Best For |
| :--- | :---: | :--- | :--- |
| **`OpenSMB-Setup.exe`** *(Recommended)* | ~69.6 MB | None (all `.NET 8` runtime files included) | Everyday Windows 10 / 11 users |
| **`OpenSMB-Setup-Slim.exe`** | ~3.2 MB | [Microsoft .NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) | PCs that already have `.NET 8` installed |

Verify the download checksum in PowerShell:
```powershell
Get-FileHash .\OpenSMB-Setup.exe -Algorithm SHA256
```

> **Note on Port 445:** Windows File Explorer and Mapped Drives always connect on TCP Port 445. During fresh installation (or from **Server Settings**), OpenSMB can disable Windows's built-in `LanmanServer` so OpenSMB can listen on Port 445. Outbound file sharing from your PC to other computers remains unaffected, and uninstalling (or clicking **Restore Built-in Windows Sharing**) restores Windows defaults.

---

## Key Features

- **Secure by Default:** No hardcoded default passwords or open shares. First-run setup creates your first user; passwords are encrypted at rest with Windows **DPAPI (`LocalMachine`)** inside `%ProgramData%\OpenSMB\config.json` with strict `SYSTEM` + `Administrators` NTFS permissions.
- **IP Access Control (Allow + Block Together):** Combine Allowed and Blocked IP/CIDR rules simultaneously (e.g., allow `192.168.1.0/24` while blocking `192.168.1.50`), applied live without restarting.
- **Per-User Folder Permissions:** Grant View-Only (`Read-Only`), Full Access (`Read & Write`), or per-user permissions on every shared folder.
- **Zero-Reload Live Updates:** Adding/editing users, shared folders, and IP filters applies immediately without disconnecting active clients.
- **Live Throughput Graph & Session Inspector:** Monitor real-time Read/Write speeds with a 10-minute live graph, Total Sent/Received bytes, persistent activity logs with custom time-range filtering, connected devices, open file handles (`Read`/`Write` mode + duration), idle disconnect timeout, and disconnect/block clients on demand.
- **Activity Logs & Report Export:** Daily rotating logs under `%ProgramData%\OpenSMB\logs\` with keyword/category filters and 1-click password-free ZIP report export.
- **In-App GitHub Updater & System Tray:** Startup update check (with Skip / Remind Later / One-Click Update + SHA-256 verification) and optional start minimized to System Tray.

---

## Building & Testing from Source

### Prerequisites
- Windows 10 or Windows 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)
- Optional: [Inno Setup 6](https://jrsoftware.org/isdl.php) (to compile Windows installers)

```powershell
git clone https://github.com/yeasir19/OpenSMB.git
cd OpenSMB

# Build & run unit/integration tests
dotnet build OpenSMB.sln -c Release
dotnet test OpenSMB.sln -c Release

# Build both Full & Slim installers + SHA-256 checksums
.\scripts\Build-Installer.ps1 -Mode All
```

---

## Project Structure

- `.github/` — CI/Release workflows, Issue/PR templates, and Dependabot configuration.
- `assets/` — Transparent Windows 11 app icons (`OpenSMB.ico`, `OpenSMB.png`).
- `installer/` — Inno Setup 6 script (`OpenSMB.iss`) supporting full & slim builds, smart upgrades, crash recovery, and optional uninstall cleanup.
- `scripts/` — `Build-Installer.ps1`, `Free-Port445.ps1`, `Restore-WindowsSharing.ps1`.
- `src/OpenSMB.Core/` — Shared models, DPAPI credential protector, CIDR IP filter evaluator, ACL-secured `ConfigStore`, and IPC protocol.
- `src/OpenSMB.Service/` — Windows Worker Service hosting `OpenSmbServerEngine`, `ObservableFileStore`, `Port445Manager`, `RollingFileLoggerProvider`, and `NamedPipeControlServer`.
- `src/OpenSMB.UI/` — Dark-themed WPF Desktop Dashboard with centered overlays, System Tray integration, and GitHub updater.
- `tests/OpenSMB.Tests/` — xUnit test suite covering security, IP filtering, access evaluation, and file audit tracking.
- `tools/OpenSMB.StressTest/` — Multi-session `SMB2Client` stress-testing console tool.

---

## Documentation & Community

- [Changelog](CHANGELOG.md)
- [Security Policy](SECURITY.md)
- [Contributing Guide](CONTRIBUTING.md)
- [Code of Conduct](CODE_OF_CONDUCT.md)
- [Third-Party Notices](THIRD-PARTY-NOTICES.md)

---

## Licensing & Notes

- **OpenSMB License:** [MIT License](LICENSE)
- **Dependencies:** Uses [SMBLibrary](https://github.com/TalAloni/SMBLibrary) (`LGPL-3.0-or-later`) and `SMBLibrary.Win32`. `SMBLibrary.dll` and `SMBLibrary.Win32.dll` are distributed unmerged alongside `OpenSMB.Service.exe` in compliance with LGPL-3.0. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- **Windows Client EULA:** Windows 10/11 desktop license terms limit inbound device connections for file services. For commercial/enterprise deployments requiring high concurrency, verify compliance with Microsoft licensing or consider a dedicated Windows Server / Linux Samba host.
