; OpenSMB 1-Click Windows Installer (Inno Setup 6)
; Supports Fresh Install (asks Port 445 permission) AND Smart Seamless Upgrade (auto-closes app & preserves settings)

#define MyAppName "OpenSMB"
#define MyAppVersion "1.3.0"
#define MyAppPublisher "OpenSMB"
#define MyAppExeName "OpenSMB.UI.exe"
#define MyAppId "{{B8E4A1D2-9C3F-4E7A-8B5D-1F2E3D4C5B6A}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
LicenseFile=..\LICENSE
SetupIconFile=..\assets\OpenSMB.ico
UninstallDisplayIcon={app}\UI\{#MyAppExeName}
OutputDir=..\dist
OutputBaseFilename=OpenSMB-Setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
AlwaysRestart=no
CloseApplications=force
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "freeport445"; Description: "Allow OpenSMB to free TCP Port 445 (disables built-in Windows LanmanServer/srv2/srvnet & opens Firewall Port 445)"; GroupDescription: "Port 445 Permission (Required for Explorer & Mapped Drives):"; Check: not IsUpgrade
Name: "installservice"; Description: "Install OpenSMB as an auto-start Windows Background Service"; GroupDescription: "Service Configuration:"; Check: not IsUpgrade
Name: "desktopicon"; Description: "Create a Desktop shortcut for OpenSMB Dashboard"; GroupDescription: "Shortcuts:"; Check: not IsUpgrade

[Files]
Source: "..\publish\Service\*"; DestDir: "{app}\Service"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\publish\UI\*"; DestDir: "{app}\UI"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\scripts\Free-Port445.ps1"; DestDir: "{app}\Scripts"; Flags: ignoreversion
Source: "..\scripts\Restore-WindowsSharing.ps1"; DestDir: "{app}\Scripts"; Flags: ignoreversion
Source: "..\assets\OpenSMB.ico"; DestDir: "{app}\Assets"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\UI\{#MyAppExeName}"; IconFilename: "{app}\Assets\OpenSMB.ico"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\UI\{#MyAppExeName}"; IconFilename: "{app}\Assets\OpenSMB.ico"; Tasks: desktopicon

[Run]
; Fresh Install: run Free-Port445.ps1 if user approved
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\Scripts\Free-Port445.ps1"""; StatusMsg: "Freeing TCP Port 445 and configuring Windows Firewall..."; Flags: runhidden waituntilterminated; Tasks: freeport445

; Fresh Install OR Upgrade: register/update, configure crash recovery, and start OpenSMBService
Filename: "sc.exe"; Parameters: "stop OpenSMBService"; Flags: runhidden waituntilterminated; Check: ShouldConfigureService
Filename: "sc.exe"; Parameters: "delete OpenSMBService"; Flags: runhidden waituntilterminated; Check: ShouldConfigureService
Filename: "sc.exe"; Parameters: "create OpenSMBService binPath= ""\""{app}\Service\OpenSMB.Service.exe\"""" start= auto DisplayName= ""OpenSMB File Server"""; StatusMsg: "Configuring OpenSMB Windows Service..."; Flags: runhidden waituntilterminated; Check: ShouldConfigureService
Filename: "sc.exe"; Parameters: "description OpenSMBService ""OpenSMB Unlimited Local SMB2/3 File Server"""; Flags: runhidden waituntilterminated; Check: ShouldConfigureService
Filename: "sc.exe"; Parameters: "failure OpenSMBService reset= 86400 actions= restart/5000/restart/5000/restart/5000"; Flags: runhidden waituntilterminated; Check: ShouldConfigureService
Filename: "sc.exe"; Parameters: "start OpenSMBService"; StatusMsg: "Starting OpenSMB Service..."; Flags: runhidden waituntilterminated; Check: ShouldConfigureService

; Launch Dashboard cleanly with UAC elevation support (shellexec prevents error 740)
Filename: "{app}\UI\{#MyAppExeName}"; Description: "Launch OpenSMB Dashboard"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/F /IM OpenSMB.UI.exe"; Flags: runhidden waituntilterminated; RunOnceId: "KillOpenSMBUI"
Filename: "sc.exe"; Parameters: "stop OpenSMBService"; Flags: runhidden waituntilterminated; RunOnceId: "StopOpenSMB"
Filename: "sc.exe"; Parameters: "delete OpenSMBService"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteOpenSMB"
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\Scripts\Restore-WindowsSharing.ps1"""; Flags: runhidden waituntilterminated; RunOnceId: "RestoreWinSharing"

[Code]
var
  Port445StillBusyBySystem: Boolean;
  UpgradeMode: Boolean;

function DetectExistingInstall(): Boolean;
var
  UninstallKey: String;
begin
  UninstallKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{B8E4A1D2-9C3F-4E7A-8B5D-1F2E3D4C5B6A}_is1';
  Result := RegKeyExists(HKLM, UninstallKey) or RegKeyExists(HKLM64, UninstallKey);
end;

function IsUpgrade(): Boolean;
begin
  Result := UpgradeMode;
end;

function ShouldConfigureService(): Boolean;
begin
  Result := UpgradeMode or WizardIsTaskSelected('installservice');
end;

function InitializeSetup(): Boolean;
begin
  UpgradeMode := DetectExistingInstall();
  Result := True;
end;

procedure InitializeWizard();
begin
  if UpgradeMode then
  begin
    WizardForm.WelcomeLabel1.Caption := 'Update OpenSMB to {#MyAppVersion}';
    WizardForm.WelcomeLabel2.Caption :=
      'An existing installation of OpenSMB was detected.' + #13#10 + #13#10 +
      'Setup will automatically close any running OpenSMB windows, update the service and dashboard while keeping all your shares, users, and Port 445 settings intact, and restart OpenSMB.';
  end;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  // On upgrade, skip directory and tasks pages automatically
  if UpgradeMode and ((PageID = wpSelectDir) or (PageID = wpSelectTasks)) then
    Result := True
  else
    Result := False;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Result := '';
  // Always gracefully close any running UI (even minimized in tray) and stop service before replacing binaries
  Exec('taskkill.exe', '/F /IM OpenSMB.UI.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec('sc.exe', 'stop OpenSMBService', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(1200);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if (CurStep = ssPostInstall) and (not UpgradeMode) and WizardIsTaskSelected('freeport445') then
  begin
    if Exec('powershell.exe', '-NoProfile -Command "if (Get-NetTCPConnection -LocalPort 445 -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.OwningProcess -eq 4 }) { exit 0 } else { exit 1 }"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      Port445StillBusyBySystem := (ResultCode = 0);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) then
  begin
    DataDir := ExpandConstant('{commonappdata}\OpenSMB');
    if DirExists(DataDir) then
    begin
      if MsgBox('Do you also want to delete saved OpenSMB configuration, encrypted user accounts, and logs?' + #13#10 + DataDir, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        DelTree(DataDir, True, True, True);
      end;
    end;
  end;
end;

function NeedRestart(): Boolean;
begin
  Result := Port445StillBusyBySystem;
end;
