# OpenSMB Roadmap & Planned Versions

Future feature ideas and major architectural plans are tracked here so nothing gets forgotten between releases.

---

## Planned: v1.6.0 — 32-bit (x86) & 64-bit (x64) Support
- **Dual Architecture Builds (`win-x86` & `win-x64`):**
  - Publish and test `OpenSMB.Service` and `OpenSMB.UI` for both `win-x86` (32-bit Windows) and `win-x64` (64-bit Windows).
  - Update `installer/OpenSMB.iss` and `scripts/Build-Installer.ps1` to generate x86 and x64 installers (both Full and Slim) without `ArchitecturesAllowed=x64compatible` blocking 32-bit systems.
  - Update `.github/workflows/release.yml` and `.github/workflows/ci.yml` to build, test, and attach x86/x64 release installers + `.sha256` checksums.
  - Update `GitHubUpdaterService.cs` to detect `Environment.Is64BitOperatingSystem` and automatically pick the matching architecture installer (`x64` vs `x86`, Full vs Slim).
- **Pre-Release Reminder:** Before starting work on `v1.6.0`, verify whether additional features or fixes should be bundled with the x86/x64 release.
