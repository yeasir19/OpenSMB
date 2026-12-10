# Security Policy

## Supported Versions

| Version | Supported |
| :--- | :--- |
| `v1.4.x` | Yes |
| `v1.3.x` | Security updates via upgrade to `v1.4.x` |
| `< v1.3.0` | No (please upgrade immediately — older versions stored credentials in plaintext) |

## Security Architecture

- **No Default Credentials:** First-run setup requires creating a custom account before starting the SMB server.
- **At-Rest Protection:** Passwords are encrypted with Windows DPAPI (`LocalMachine` scope) in `%ProgramData%\OpenSMB\config.json`.
- **File & IPC Permissions:** Configuration, logs, and the Named Pipe (`\\.\pipe\OpenSMB.Control.v1`) are restricted to `SYSTEM` and `BuiltinAdministrators`.
- **Network Hardening:**
  - Built-in NTLM brute-force rate limiting (`10` attempts per `5` minutes).
  - Optional IP/CIDR Allowlist or Blocklist evaluated on incoming TCP 445 connections.
  - Windows Firewall rule scoped to `Private,Domain` profiles by default.
  - `SMB 1.0` disabled by default.

## Reporting a Vulnerability

**Please do not open a public GitHub issue for security vulnerabilities.**

Instead, report vulnerabilities privately via **GitHub Security Advisories** (`Security` tab -> `Report a vulnerability`) on https://github.com/yeasir19/OpenSMB/security/advisories/new.

When reporting, please include:
1. OpenSMB version and Windows version (`winver`).
2. Steps to reproduce or proof-of-concept.
3. Potential impact and any suggested mitigation.

We aim to acknowledge reports within 48 hours and provide a fix or mitigation promptly.
