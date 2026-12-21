<p align="center">
  <img src="assets/OpenSMB.png" alt="OpenSMB Logo — Unlimited Local SMB File Server for Windows 10 and 11" width="96" />
</p>

<h1 align="center">OpenSMB</h1>

<p align="center">
  <strong>Turn any Windows 10 or 11 PC into a fast, manageable local NAS — unlimited SMB2/SMB3 connections beyond the 20-user cap</strong>
</p>

<p align="center">
  <a href="https://github.com/yeasir19/OpenSMB/actions/workflows/ci.yml">
    <img src="https://github.com/yeasir19/OpenSMB/actions/workflows/ci.yml/badge.svg" alt="CI Build &amp; Test" />
  </a>
  <a href="https://github.com/yeasir19/OpenSMB/releases/latest">
    <img src="https://img.shields.io/github/v/release/yeasir19/OpenSMB?color=2563EB&label=Release" alt="Latest Release" />
  </a>
  <a href="https://github.com/yeasir19/OpenSMB/releases">
    <img src="https://img.shields.io/github/downloads/yeasir19/OpenSMB/total?color=14B8A6&label=Downloads" alt="Total Downloads" />
  </a>
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/License-MIT-10B981.svg" alt="MIT License" />
  </a>
  <a href="https://buy.polar.sh/polar_cl_HoCEREdnHQFiqCIewhburL5ZCkMP22tll3BD21lIMN7">
    <img src="https://img.shields.io/badge/Sponsor-Polar.sh-EC4899.svg" alt="Sponsor OpenSMB" />
  </a>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64%20%26%20x86)-0EA5E9.svg" alt="Windows 10/11 x64 &amp; x86" />
  <img src="https://img.shields.io/badge/.NET-8.0-512BD4.svg" alt=".NET 8" />
</p>

---

**OpenSMB** is a free, open-source `.NET 8` SMB2/SMB3 file server (with optional **FTP & Encrypted FTPS**) and dark-themed control panel that turns any **Windows 10 or Windows 11** PC into a fast, manageable local **NAS**. Windows's built-in file sharing (`LanmanServer` / `srv2.sys`) caps incoming connections at **20 concurrent users/sessions**—OpenSMB removes that limit in user space over **TCP Port 445** while giving you **complete, centralized control** from one dashboard: manage OpenSMB or imported Windows user accounts (single or multi-select) with **Status** & **Last Login / Access** tracking, organize users into **Groups**, set per-user/per-group folder Read/Write permissions, monitor live **User Activity** across connected devices, optionally share folders to phones/cameras/FileZilla over **FTP / FTPS (`AUTH TLS`)** with a scannable QR code, enforce low-disk write protection, Brute-Force auto-ban shield, hybrid Block + Allow IP rules, Read/Write speed caps up to 10 Gbps, live 10-minute Disk I/O graphs, persistent logs, scheduled auto-updates, and encrypted backups without restarts. Clients connect natively via **Windows File Explorer** (`\\<Host-IP>\Share`), **Mapped Network Drives** (`Z:\`), macOS, Linux, Android, and iOS.

<p align="center">
  <img src="assets/SS-Dashboard-01.png" alt="OpenSMB Dashboard — Live 10-Minute Disk Throughput Graph and Quick Connect" width="880" />
</p>

<details>
<summary>More Screenshots — Server Settings &amp; Activity Logs</summary>
<p align="center">
  <img src="assets/SS-Dashboard-02.png" alt="OpenSMB Server Settings — SMB3/SMB2/SMB1, Speed Limits, Low-Disk Write Protection and Hybrid IP Access Control" width="880" />
</p>
<p align="center">
  <img src="assets/SS-Dashboard-03.png" alt="OpenSMB Activity Logs — Persistent Event Stream, Category &amp; Time Filters, and Diagnostic Zip Export" width="880" />
</p>
</details>

---

## Why OpenSMB? (Unlimited Sessions + Full Control)

| Area | Built-in Windows Sharing (`LanmanServer`) | **OpenSMB** |
| :--- | :--- | :--- |
| Concurrent Inbound Connections | Hard-capped at **20 users/sessions** | **Unlimited** concurrent LAN connections |
| Full Management &amp; Control | Scattered across Windows menus &amp; NTFS dialogs | **Centralized dashboard** with instant live updates (no restarts) |
| Per-User &amp; Group Permissions | Complex NTFS + Share ACL setup | Team **Groups** + clean **Read-Only / Read &amp; Write / Custom** access |
| IP Access Control | Separate Windows Firewall rules only | **Hybrid Allow + Block IP/CIDR lists** applied live |
| Brute-Force &amp; Disk Safety | No built-in SMB auto-ban or share write quota | **Auto-Ban Shield** after failed logins + **Low-Disk Write Protection** |
| Bandwidth &amp; Idle Control | None | Live **Max Read / Write caps (up to 1000 MB/s)** + **Idle Disconnect** |
| Live Session, User Activity &amp; Disk Visibility | Basic Computer Management MMC | **10-min Disk I/O graph**, 1s sessions, **User Activity** view &amp; **Session Details** popup |
| Mobile, Cameras &amp; Scanners (FTP / FTPS) | Requires manual IIS FTP setup | Built-in **FTP + Explicit FTPS (TLS)** with IoT direct upload, passive port monitor &amp; shared permissions |
| Audit Logs &amp; Backups | Scattered Windows Event Logs | **Persistent rotating logs** (time-filtered) + **AES-256-GCM backups** |

---

## Download & Install

Get the latest Windows installers from **[GitHub Releases](https://github.com/yeasir19/OpenSMB/releases/latest)**:

| Installer | Size | Requirements | Best For |
| :--- | :---: | :--- | :--- |
| **`OpenSMB-Setup-x64.exe`** *(Recommended)* | ~70 MB | None (all `.NET 8` runtime files included) | 64-bit Windows 10 / 11 PCs |
| **`OpenSMB-Setup-x64-Slim.exe`** | ~3.3 MB | [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) | 64-bit PCs with `.NET 8` installed |
| **`OpenSMB-Setup-x86.exe`** | ~65 MB | None (all `.NET 8` runtime files included) | 32-bit Windows 10 / 11 PCs |
| **`OpenSMB-Setup-x86-Slim.exe`** | ~3.2 MB | [.NET 8 Desktop Runtime (x86)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) | 32-bit PCs with `.NET 8` installed |

Verify download integrity in PowerShell:
```powershell
Get-FileHash .\OpenSMB-Setup-x64.exe -Algorithm SHA256
```

> **Note on Port 445:** Windows File Explorer and Mapped Network Drives require TCP Port 445. During fresh setup (or anytime inside **Server Settings**), OpenSMB can switch off Windows's built-in `LanmanServer` so OpenSMB listens on Port 445. Accessing shared folders on *other* PCs continues working normally, and uninstalling (or clicking **Restore Built-in Windows Sharing**) restores Windows defaults.
>
> **Upgrade Note (`v1.5.3`):** Release `v1.5.3` contained an SPNEGO NTLM login regression (`SEC_E_INVALID_TOKEN`) affecting share access; it is fully resolved in **`v1.5.5`**. If you installed `v1.5.3`, please upgrade directly to `v1.5.5` or later.

---

## Key Features

- **Unlimited Local Network Sharing (SMB 2.0 / 2.1 / 3.0):** Serve NTFS folders directly over Port 445 to Windows PCs, macOS, Linux, phones, printers, and scanners without hitting the Windows 20-connection limit.
- **Secure by Default & Windows Account Integration:** No default passwords or open shares. Create OpenSMB accounts (encrypted at rest with **Windows DPAPI** inside `%ProgramData%\OpenSMB\config.json`) or selectively import existing **Windows User Accounts** via **Import Windows Users...** so users authenticate seamlessly with their existing Windows passwords via Windows SSPI (`IntegratedNTLMAuthenticationProvider`) alongside OpenSMB accounts.
- **Hybrid IP Access Control (Allow + Block Together):** Configure **Allowed** and **Blocked** IPs or CIDR subnets simultaneously (for example, allow `192.168.1.0/24` while blocking `192.168.1.50`), applied live without restarting active transfers.
- **Per-Share Quotas, Recycle Bin (`_Trash`) & Drive Health:** Set optional per-share GB soft caps (`QuotaGb`), automatically move deleted SMB and FTP files into `<share>\_Trash\yyyy-MM-dd\` with scheduled retention auto-purge, and view live free/total drive usage bars alongside Windows physical disk health right in **Shared Folders**.
- **Sleep Prevention Guard & Dual x64/x86 Support:** Keep your PC awake automatically while clients have active SMB or FTP sessions/transfers (restoring normal sleep once idle), and install natively on both 64-bit (`win-x64`) and 32-bit (`win-x86`) Windows PCs with automatic updater architecture matching.
- **Per-User Folder Permissions & Drive Space Protection:** Grant Read-Only, Full Read & Write, or per-user access. Set a **Low-Disk Write Protection** threshold (rejecting writes cleanly with `STATUS_DISK_FULL` before the host OS drive fills up), and toggle folders/users via clickable `Active` checkboxes, delete icons, search filters, or right-click menus.
- **Brute-Force Auto-Ban Shield:** Tracks repeated failed NTLM login attempts per client IP, temporarily auto-bans attackers, disconnects active offending sockets immediately, surfaces Dashboard + System Tray alerts, and provides 1-click **Unban** / **Unban All** in **Server Settings**.
- **Realtime Dashboard & 10-Minute Disk Throughput Graph:** Monitor live Read/Write speeds with a smooth 10-minute graph, Total Sent/Received counters, and a **Quick Connect** share selector that generates UNC paths (`\\IP\Share`) and `net use` commands.
- **Live Multi-Select Session Inspector & Sticky Access History:** Track connected devices in real time (1-second refresh), select single or multiple sessions to **Disconnect** or **Block** via toolbar or right-click menu, and double-click any session to inspect **Open** and **Recent** accessed files/folders pinned **latest-first** at the top inside **Session Details**.
- **Persistent Activity Logs & Custom Time Filtering:** Daily rotating logs (`opensmb-*.log`) survive service restarts and app updates, with keyword search, 5 event categories, preset ranges (`15m`, `1h`, `24h`, `7d`), custom From/To date + time pickers, and 1-click `.zip` diagnostics export.
- **High-Speed Bandwidth Limits (Up to 10 Gbps) & Idle Disconnect:** Cap client download (`Max Read`) and upload (`Max Write`) speeds with presets from `5 MB/s` up to `300 MB/s (~2.5 Gbps)` and `1000 MB/s (~10 Gbps)`, and auto-close inactive client sessions cleanly.
- **Encrypted Backup & Restore (`.opensmb`):** Export and restore password-protected PBKDF2-SHA256 + AES-256-GCM configuration backups to migrate between PCs.
- **Smart In-App GitHub Updater & System Tray:** Checks GitHub Releases automatically, picks the right **Slim** (~3.2 MB) or **Full** (~69.6 MB) installer for your PC, verifies SHA-256 checksums, auto-relaunches after silent upgrade, and runs quietly in the System Tray.

---

## Common Use Cases & FAQ

- **Can I share folders with more than 20 devices on Windows 10 or Windows 11?**
  Yes. OpenSMB handles SMB2/SMB3 connections in its own Windows service (`OpenSMBService`) rather than Windows's `srv2.sys`, so there is no built-in 20-session ceiling.
- **Do client PCs need OpenSMB installed?**
  No. Any client on your Wi-Fi or LAN connects natively using **Windows File Explorer**, `net use` mapped drives, macOS, Linux (`smbclient` / `cifs`), or mobile file managers.
- **Can I restrict access to specific local IP addresses and block one device?**
  Yes. Use **Server Settings → IP Access Control** to combine an Allowed subnet (e.g., `192.168.1.0/24`) with Blocked IPs (e.g., `192.168.1.50`). Block rules always take priority.

---

## Building & Testing from Source

### Prerequisites
- Windows 10 or Windows 11 (`x64` or `x86`)
- [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)
- Optional: [Inno Setup 6](https://jrsoftware.org/isdl.php) (to compile Windows installers)

```powershell
git clone https://github.com/yeasir19/OpenSMB.git
cd OpenSMB

# Build & run unit/integration tests
dotnet build OpenSMB.sln -c Release
dotnet test OpenSMB.sln -c Release

# Build all Full & Slim installers (x64 & x86) + SHA-256 checksums
.\scripts\Build-Installer.ps1 -Mode All -Arch All
```

---

## Project Structure

- `.github/` — CI/Release workflows, Issue/PR templates, and Dependabot configuration.
- `assets/` — Transparent Windows 11 app icons (`OpenSMB.ico`, `OpenSMB.png`) and UI screenshots (`SS-Dashboard-01.png`, `SS-Dashboard-02.png`, `SS-Dashboard-03.png`).
- `installer/` — Inno Setup 6 script (`OpenSMB.iss`) supporting Full & Slim builds, smart upgrades, crash recovery, and uninstall cleanup.
- `scripts/` — `Build-Installer.ps1`, `Free-Port445.ps1`, `Restore-WindowsSharing.ps1`.
- `src/OpenSMB.Core/` — Shared models (`AppConfig`, `GroupConfig`), DPAPI credential protector, AES-256-GCM `ConfigBackupService`, `ShareAccessEvaluator`, hybrid CIDR `IpFilterEvaluator`, ACL-secured `ConfigStore`, and IPC protocol.
- `src/OpenSMB.Service/` — Windows Worker Service hosting `OpenSmbServerEngine`, `OpenFtpServer` (FTP + Explicit FTPS TLS + IoT direct upload), `ShareStorageService` (per-share quotas &amp; client-hidden `_Trash`), `DiskHealthInspector`, `SleepPreventionGuard`, `HybridNtlmMechanism` / `WindowsAccountEnumerator`, `BruteForceTracker` / `AuditingNtlmMechanism`, `UserAccessStore`, `SessionAccessTracker`, `ObservableFileStore`, `Port445Manager`, persistent `RollingFileLoggerProvider`, and `NamedPipeControlServer`.
- `src/OpenSMB.UI/` — Dark-themed WPF Desktop Dashboard with compact 10-minute throughput chart, live **Sessions** &amp; **User Activity** monitors, **FTP / FTPS** &amp; IoT upload manager, Groups manager, Session Details inspector, System Tray integration, scheduled auto-updater (`x64` &amp; `x86`), and GitHub updater.
- `tests/OpenSMB.Tests/` — xUnit test suite covering DPAPI security, group &amp; share access evaluation (`ShareAccessEvaluatorTests`), hybrid IP filtering, auto-ban tracking, low-disk write protection, backup round-trips, log persistence, layout preferences, and file audit tracking.
- `tools/OpenSMB.StressTest/` — Multi-session `SMB2Client` stress-testing console tool.

---

## Support OpenSMB

If **OpenSMB** helps simplify your home lab, office sharing, or local NAS setup, consider supporting ongoing development:

<p>
  <a href="https://buy.polar.sh/polar_cl_HoCEREdnHQFiqCIewhburL5ZCkMP22tll3BD21lIMN7">
    <img src="https://img.shields.io/badge/Donate_%2F_Sponsor-Polar.sh-EC4899?style=for-the-badge" alt="Donate / Sponsor OpenSMB on Polar.sh" />
  </a>
</p>

You can also star the repository, report issues, or sponsor directly via **[Polar.sh](https://buy.polar.sh/polar_cl_HoCEREdnHQFiqCIewhburL5ZCkMP22tll3BD21lIMN7)** — no raw checkout URL clutter.

---

## Documentation & Community

- [Changelog](CHANGELOG.md)
- [Privacy Policy](PRIVACY.md)
- [Security Policy](SECURITY.md)
- [Contributing Guide](CONTRIBUTING.md)
- [Code of Conduct](CODE_OF_CONDUCT.md)
- [Third-Party Notices](THIRD-PARTY-NOTICES.md)

---

## Licensing & Notes

- **OpenSMB License:** [MIT License](LICENSE)
- **Dependencies:** Uses [SMBLibrary](https://github.com/TalAloni/SMBLibrary) (`LGPL-3.0-or-later`) and `SMBLibrary.Win32`. `SMBLibrary.dll` and `SMBLibrary.Win32.dll` are distributed unmerged alongside `OpenSMB.Service.exe` in compliance with LGPL-3.0. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- **Windows Client EULA:** Windows 10/11 desktop license terms limit inbound device connections for file services. For commercial/enterprise deployments requiring high concurrency, verify compliance with Microsoft licensing or consider a dedicated Windows Server / Linux Samba host.
