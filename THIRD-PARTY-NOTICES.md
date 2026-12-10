# Third-Party Notices

OpenSMB incorporates or depends on the following third-party open-source components:

---

## 1. SMBLibrary & SMBLibrary.Win32

- **Author:** Tal Aloni
- **Repository:** https://github.com/TalAloni/SMBLibrary
- **Packages Used:** `SMBLibrary` (`1.5.8.1`), `SMBLibrary.Win32` (`1.5.8`)
- **License:** GNU Lesser General Public License v3.0 or later (`LGPL-3.0-or-later`)

Under the terms of the LGPL-3.0-or-later license:
- `SMBLibrary.dll` and `SMBLibrary.Win32.dll` are distributed as separate dynamic-link libraries alongside `OpenSMB.Service.exe` (not merged into a single-file binary) so that users may modify or replace those libraries and relink/run OpenSMB with their own compatible version.
- The full source code for `SMBLibrary` is available at https://github.com/TalAloni/SMBLibrary.
- A copy of the GNU LGPL v3.0 license text is available at https://www.gnu.org/licenses/lgpl-3.0.txt.

---

## 2. Microsoft .NET 8 Runtime & Extensions

- `Microsoft.Extensions.Hosting` (`8.0.1`)
- `Microsoft.Extensions.Hosting.WindowsServices` (`8.0.1`)
- `System.ServiceProcess.ServiceController` (`8.0.1`)
- **License:** MIT License (https://github.com/dotnet/runtime)
