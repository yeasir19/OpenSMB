# Contributing to OpenSMB

Thank you for your interest in contributing to **OpenSMB**!

## Getting Started

### Prerequisites
- Windows 10 or Windows 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)
- Optional: [Inno Setup 6](https://jrsoftware.org/isdl.php) (to compile installers)

### Build & Test Locally

```powershell
git clone https://github.com/yeasir19/OpenSMB.git
cd OpenSMB

# Restore, build, and run tests
dotnet build OpenSMB.sln -c Release
dotnet test OpenSMB.sln -c Release
```

## Making Changes

1. **Fork** the repository and create a descriptive branch from `main` (e.g. `fix/session-timeout` or `feat/ip-ban-list`).
2. Follow the repository's `.editorconfig` and `.gitattributes` formatting rules.
3. Keep changes focused, clean, and well-tested—add or update unit tests in `tests/OpenSMB.Tests` for any `OpenSMB.Core` or `OpenSMB.Service` logic changes.
4. Ensure `dotnet build OpenSMB.sln -c Release` and `dotnet test OpenSMB.sln -c Release` pass with zero warnings/errors.
5. Do **not** commit `bin/`, `obj/`, `publish/`, `dist/`, or `.zip` build artifacts.
6. Open a **Pull Request** against `main` describing the problem, your approach, and how you tested it.

## Licensing

By contributing, you agree that your contributions to OpenSMB source files will be licensed under the [MIT License](LICENSE). Note that `SMBLibrary` and `SMBLibrary.Win32` remain licensed under `LGPL-3.0-or-later` (see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)).
