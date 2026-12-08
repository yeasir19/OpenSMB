; OpenSMB 1-Click Windows Installer (Inno Setup 6)
; Compiles into a single distributable dist\OpenSMB-Setup.exe

#define MyAppName "OpenSMB"
#define MyAppVersion "1.1.0"
#define MyAppPublisher "OpenSMB"
#define MyAppExeName "OpenSMB.UI.exe"

[Setup]
AppId={{B8E4A1D2-9C3F-4E7A-8B5D-1F2E3D4C5B6A}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\assets\OpenSMB.ico
UninstallDisplayIcon={app}\UI\{#MyAppExeName}
OutputDir=..\dist
OutputBaseFilename=OpenSMB-Setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
AlwaysRestart=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "freeport445"; Description: "Allow OpenSMB to free TCP Port 445 (disables built-in Windows LanmanServer/srv2/srvnet & opens Firewall Port 445)"; GroupDescription: "Port 445 Permission (Required for Explorer & Mapped Drives):"
Name: "installservice"; Description: "Install OpenSMB as an auto-start Windows Background Service"; GroupDescription: "Service Configuration:"
Name: "desktopicon"; Description: "Create a Desktop shortcut for OpenSMB Dashboard"; GroupDescription: "Shortcuts:"

[Files]
Source: "..\publish\Service\*"; DestDir: "{app}\Service"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\publish\UI\*"; DestDir: "{app}\UI"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\scripts\Free-Port445.ps1"; DestDir: "{app}\Scripts"; Flags: ignoreversion
Source: "..\scripts\Restore-WindowsSharing.ps1"; DestDir: "{app}\Scripts"; Flags: ignoreversion
Source: "..\assets\OpenSMB.ico"; DestDir: "{app}\Assets"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\UI\{#MyAppExeName}"; IconFilename: "{app}\Assets\OpenSMB.ico"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\UI\{#MyAppExeName}"; IconFilename: "{app}\Assets\OpenSMB.ico"; Tasks: desktopicon

[Run]
; Step 1: If user granted Port 445 permission, run Free-Port445.ps1 automatically
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\Scripts\Free-Port445.ps1"""; StatusMsg: "Freeing TCP Port 445 and configuring Windows Firewall..."; Flags: runhidden waituntilterminated; Tasks: freeport445

; Step 2: Register and start OpenSMBService as an auto-start Windows Service
Filename: "sc.exe"; Parameters: "stop OpenSMBService"; Flags: runhidden waituntilterminated; Tasks: installservice
Filename: "sc.exe"; Parameters: "delete OpenSMBService"; Flags: runhidden waituntilterminated; Tasks: installservice
Filename: "sc.exe"; Parameters: "create OpenSMBService binPath= ""\""{app}\Service\OpenSMB.Service.exe\"""" start= auto DisplayName= ""OpenSMB File Server"""; StatusMsg: "Installing OpenSMB Windows Service..."; Flags: runhidden waituntilterminated; Tasks: installservice
Filename: "sc.exe"; Parameters: "description OpenSMBService ""OpenSMB Unlimited Local SMB2/3 File Server"""; Flags: runhidden waituntilterminated; Tasks: installservice
Filename: "sc.exe"; Parameters: "start OpenSMBService"; StatusMsg: "Starting OpenSMB Service..."; Flags: runhidden waituntilterminated; Tasks: installservice

; Step 3: Launch OpenSMB Dashboard via ShellExecute (fixes UAC elevation code 740)
Filename: "{app}\UI\{#MyAppExeName}"; Description: "Launch OpenSMB Dashboard"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
Filename: "sc.exe"; Parameters: "stop OpenSMBService"; Flags: runhidden waituntilterminated; RunOnceId: "StopOpenSMB"
Filename: "sc.exe"; Parameters: "delete OpenSMBService"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteOpenSMB"
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\Scripts\Restore-WindowsSharing.ps1"""; Flags: runhidden waituntilterminated; RunOnceId: "RestoreWinSharing"

[Code]
var
  Port445StillBusyBySystem: Boolean;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('freeport445') then
  begin
    // Exit code 0 means PID 4 (Windows kernel) still holds Port 445 -> prompt reboot
    if Exec('powershell.exe', '-NoProfile -Command "if (Get-NetTCPConnection -LocalPort 445 -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.OwningProcess -eq 4 }) { exit 0 } else { exit 1 }"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      Port445StillBusyBySystem := (ResultCode = 0);
    end;
  end;
end;

function NeedRestart(): Boolean;
begin
  Result := Port445StillBusyBySystem;
end;
