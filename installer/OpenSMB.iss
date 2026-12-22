; OpenSMB 1-Click Windows Installer (Inno Setup 6)
; Supports Fresh Install (asks Port 445 permission) AND Smart Seamless Upgrade (auto-closes app & preserves settings)
; Pass /DArch=x64 or /DArch=x86 and optional /DSlimBuild to ISCC.exe

#define MyAppName "OpenSMB"
#define MyAppVersion "1.6.3"
#define MyAppPublisher "OpenSMB"
#define MyAppExeName "OpenSMB.UI.exe"
#define MyAppId "{{B8E4A1D2-9C3F-4E7A-8B5D-1F2E3D4C5B6A}"

#ifndef Arch
  #define Arch "x64"
#endif

#ifdef SlimBuild
  #define SlimSuffix "-Slim"
#else
  #define SlimSuffix ""
#endif

#define ServiceSrcDir "..\publish\Service-" + Arch + SlimSuffix + "\*"
#define UiSrcDir "..\publish\UI-" + Arch + SlimSuffix + "\*"
#define SetupOutputName "OpenSMB-Setup-" + Arch + SlimSuffix

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} ({#Arch})
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
#if Arch == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
LicenseFile=..\LICENSE
SetupIconFile=..\assets\OpenSMB.ico
UninstallDisplayIcon={app}\UI\{#MyAppExeName}
OutputDir=..\dist
OutputBaseFilename={#SetupOutputName}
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

[InstallDelete]
; Clean Service and UI folders before copying so switching between Full and Slim never leaves stale runtime DLLs
Type: filesandordirs; Name: "{app}\Service"
Type: filesandordirs; Name: "{app}\UI"

[Files]
Source: "{#ServiceSrcDir}"; DestDir: "{app}\Service"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#UiSrcDir}"; DestDir: "{app}\UI"; Flags: ignoreversion recursesubdirs createallsubdirs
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

; Interactive finish page launch checkbox
Filename: "{app}\UI\{#MyAppExeName}"; Description: "Launch OpenSMB Dashboard"; Flags: nowait postinstall skipifsilent shellexec

; Silent in-app updater auto-relaunch (/SILENT /LAUNCH=1)
Filename: "{app}\UI\{#MyAppExeName}"; Flags: nowait shellexec; Check: ShouldSilentAutoLaunch

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/F /IM OpenSMB.UI.exe"; Flags: runhidden waituntilterminated; RunOnceId: "KillOpenSMBUI"
Filename: "schtasks.exe"; Parameters: "/Delete /TN ""OpenSMB Tray Startup"" /F"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteOpenSMBStartupTask"
Filename: "reg.exe"; Parameters: "delete ""HKCU\Software\Microsoft\Windows\CurrentVersion\Run"" /v ""OpenSMB"" /f"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteOpenSMBLegacyRun"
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

#ifdef SlimBuild
function HasDotNet8DesktopRuntime(): Boolean;
var
  FindRec: TFindRec;
  BasePath: String;
begin
  Result := False;
  BasePath := ExpandConstant('{pf64}\dotnet\shared\Microsoft.WindowsDesktop.App');
  if DirExists(BasePath) and FindFirst(BasePath + '\8.*', FindRec) then
  begin
    Result := True;
    FindClose(FindRec);
  end;
end;
#endif

function IsUpgrade(): Boolean;
begin
  Result := UpgradeMode;
end;

function ShouldConfigureService(): Boolean;
begin
  Result := UpgradeMode or WizardIsTaskSelected('installservice');
end;

function ShouldSilentAutoLaunch(): Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:LAUNCH|0}') = '1');
end;

function InitializeSetup(): Boolean;
#ifdef SlimBuild
var
  ErrorCode: Integer;
#endif
begin
#ifdef SlimBuild
  if not HasDotNet8DesktopRuntime() then
  begin
    if MsgBox('OpenSMB Slim requires the Microsoft .NET 8 Desktop Runtime (x64).' + #13#10 + #13#10 +
              'Open the official Microsoft download page now (or download the full standalone OpenSMB-Setup.exe)?',
              mbConfirmation, MB_YESNO) = IDYES then
    begin
      ShellExec('open', 'https://dotnet.microsoft.com/en-us/download/dotnet/8.0', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
    end;
    Result := False;
    Exit;
  end;
#endif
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

function AskShouldDeleteUserData(const DataDir: String): Boolean;
var
  Form: TSetupForm;
  TitleLbl: TNewStaticText;
  DescLbl: TNewStaticText;
  DeleteCheck: TNewCheckBox;
  OkBtn: TNewButton;
begin
  Result := False;
  Form := CreateCustomForm(ScaleX(440), ScaleY(190), False, True);
  try
    Form.Caption := 'OpenSMB — Saved Settings';
    Form.BorderStyle := bsDialog;
    Form.Position := poScreenCenter;

    TitleLbl := TNewStaticText.Create(Form);
    TitleLbl.Parent := Form;
    TitleLbl.Left := ScaleX(20);
    TitleLbl.Top := ScaleY(18);
    TitleLbl.Width := Form.ClientWidth - ScaleX(40);
    TitleLbl.Font.Style := [fsBold];
    TitleLbl.Caption := 'Keep your OpenSMB settings for next time?';

    DescLbl := TNewStaticText.Create(Form);
    DescLbl.Parent := Form;
    DescLbl.Left := ScaleX(20);
    DescLbl.Top := ScaleY(44);
    DescLbl.Width := Form.ClientWidth - ScaleX(40);
    DescLbl.Height := ScaleY(52);
    DescLbl.AutoSize := False;
    DescLbl.WordWrap := True;
    DescLbl.Caption :=
      'If you reinstall OpenSMB later, your shared folders list and user accounts will load back automatically.' + #13#10 +
      'Leave the box below unchecked to keep them.';

    DeleteCheck := TNewCheckBox.Create(Form);
    DeleteCheck.Parent := Form;
    DeleteCheck.Left := ScaleX(20);
    DeleteCheck.Top := ScaleY(108);
    DeleteCheck.Width := Form.ClientWidth - ScaleX(40);
    DeleteCheck.Checked := False;
    DeleteCheck.Caption := 'Delete my saved settings, accounts, and logs permanently';

    OkBtn := TNewButton.Create(Form);
    OkBtn.Parent := Form;
    OkBtn.Caption := 'Finish';
    OkBtn.Width := Form.CalculateButtonWidth([OkBtn.Caption]);
    OkBtn.Height := ScaleY(26);
    OkBtn.Left := Form.ClientWidth - OkBtn.Width - ScaleX(20);
    OkBtn.Top := Form.ClientHeight - OkBtn.Height - ScaleY(16);
    OkBtn.Default := True;
    OkBtn.ModalResult := mrOk;

    if Form.ShowModal() = mrOk then
    begin
      Result := DeleteCheck.Checked;
    end;
  finally
    Form.Free();
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  // Silent / WinGet uninstall always preserves user data so future installs load config seamlessly.
  // Interactive uninstall shows a simple checkbox (unchecked by default = keep data).
  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) then
  begin
    DataDir := ExpandConstant('{commonappdata}\OpenSMB');
    if DirExists(DataDir) or RegKeyExists(HKCU, 'Software\OpenSMB') then
    begin
      if AskShouldDeleteUserData(DataDir) then
      begin
        if DirExists(DataDir) then
        begin
          DelTree(DataDir, True, True, True);
        end;
        RegDeleteKeyIncludingSubkeys(HKCU, 'Software\OpenSMB');
      end;
    end;
  end;
end;

function NeedRestart(): Boolean;
begin
  Result := Port445StillBusyBySystem;
end;
