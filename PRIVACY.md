# Privacy Policy — OpenSMB

**Effective Date:** December 21, 2026  
**Project:** [OpenSMB](https://github.com/yeasir19/OpenSMB)

OpenSMB is a free, open-source local network file server (SMB2/SMB3 and optional FTP/FTPS) and desktop control panel for Windows 10 and Windows 11. Your privacy is fundamental to how OpenSMB is built: **OpenSMB does not collect, transmit, or sell any telemetry, analytics, or personal data.**

---

## 1. Data Collection

OpenSMB collects **zero** telemetry, usage analytics, advertising identifiers, or remote crash diagnostics. The application operates completely locally on your PC and local area network (LAN).

---

## 2. Local Data Storage & Security

All configuration, access logs, and user state remain exclusively on your Windows machine:

- **Configuration & Credentials (`%ProgramData%\OpenSMB\config.json`):** Stores share paths, IP allow/block rules, server settings, and OpenSMB user definitions. Passwords for OpenSMB-managed accounts are encrypted at rest using **Windows DPAPI**, and the configuration file ACL is restricted to `Administrators` and `SYSTEM`. Imported Windows accounts authenticate directly against Windows SSPI without storing Windows passwords in OpenSMB.
- **Persistent Access & Activity Logs (`%ProgramData%\OpenSMB\logs\`, `user-access.json`):** Stores local SMB/FTP connection events, security alerts (such as brute-force auto-bans), file audit events, and user last-access timestamps to help the host administrator monitor their local server.
- **UI Layout & Startup Preferences (`HKCU\Software\OpenSMB` & Task Scheduler):** Stores local window size/column widths and the optional Windows System Tray startup task (`OpenSMB Tray Startup`).
- **Encrypted Backups (`.opensmb`):** When you manually export a configuration backup, it is encrypted locally using **PBKDF2-SHA256 + AES-256-GCM** with your chosen passphrase and saved only to the file path you select.
- **Per-Share Recycle Bin (`_Trash`):** When enabled per share, deleted files are moved locally into `<ShareRoot>\_Trash\` on your host drive and purged locally based on your configured retention period.

---

## 3. Network Communication

- **Local Network File Sharing:** OpenSMB listens on TCP Port `445` (SMB) and, only if explicitly enabled by you, TCP Port `21` and passive ports (`50000–50099` by default) for FTP/Explicit FTPS (`AUTH TLS` using a locally generated self-signed TLS certificate `ftp-tls.pfx`). File transfers stay within the network interfaces and IP/CIDR rules you configure.
- **Optional Update Checks:** OpenSMB queries the public GitHub Releases API (`https://api.github.com/repos/yeasir19/OpenSMB/releases/latest`) when you open the app or enable automatic updates to check whether a newer release is available and verify SHA-256 installer checksums. No personally identifying data is sent in update requests.
- **User-Initiated External Links:** Clicking links on the **About** page (GitHub repository, issue tracker, or optional Polar.sh sponsorship checkout) opens those third-party sites in your default web browser.

---

## 4. Data Retention & Removal

- Local configuration files, logs, and `_Trash` folders remain under your control until you delete them.
- During interactive uninstallation, OpenSMB lets you choose whether to keep your local configuration (`%ProgramData%\OpenSMB`) for future reinstallation or remove your local settings and logs completely, while restoring built-in Windows file sharing (`LanmanServer`).

---

## 5. Contact

If you have questions about OpenSMB's privacy or security practices, please open an issue at:  
https://github.com/yeasir19/OpenSMB/issues
