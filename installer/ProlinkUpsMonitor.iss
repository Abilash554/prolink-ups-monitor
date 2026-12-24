; Inno Setup 6 script for Prolink UPS Monitor
; Supports fresh install, in-place upgrades preserving user data (%LocalAppData%\ProlinkUpsMonitor),
; and automatic shutdown of any already-running instance before installing or uninstalling.

#ifndef MyAppVersion
  #define MyAppVersion "2.3.0"
#endif
#ifndef MyReleaseTag
  #define MyReleaseTag "v2.3"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\release-artifacts"
#endif

#define MyAppName "Prolink UPS Monitor"
#define MyAppPublisher "Abilash554"
#define MyAppURL "https://github.com/Abilash554/prolink-ups-monitor"
#define MyAppExeName "ProlinkUpsMonitor.exe"
#define MyAppId "{7D8B4F3E-9C4A-4B61-A5E2-1F8D3C9A6E42}"

[Setup]
; Fixed AppId ensures future versions detect and upgrade the existing installation in-place
AppId={{7D8B4F3E-9C4A-4B61-A5E2-1F8D3C9A6E42}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\ProlinkUpsMonitor
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
UsePreviousGroup=yes
UsePreviousTasks=yes
AllowNoIcons=yes
LicenseFile=..\LICENSE
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
#if VER >= 0x06030000
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#else
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
#endif
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=ProlinkUpsMonitor-Setup-{#MyReleaseTag}-win-x64
SetupIconFile=..\src\ProlinkUps.App\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
; CloseRunningInstances() handles graceful shutdown (ShutdownEvent) + forced termination + file-unlock wait
; directly in PrepareToInstall(), avoiding Restart Manager prompts on tray-minimized instances.
CloseApplications=no
RestartApplications=no
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoDescription={#MyAppName} Setup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  EVENT_MODIFY_STATE = $0002;
  SYNCHRONIZE = $00100000;
  SINGLE_INSTANCE_MUTEX = 'Global\ProlinkUpsMonitor_SingleInstance';
  DEMO_INSTANCE_MUTEX = 'Global\ProlinkUpsMonitor_Demo_SingleInstance';
  SHUTDOWN_EVENT_NAME = 'Global\ProlinkUpsMonitor_ShutdownEvent';
  DEMO_SHUTDOWN_EVENT_NAME = 'Global\ProlinkUpsMonitor_Demo_ShutdownEvent';
  APP_EXE_NAME = '{#MyAppExeName}';
  UNINSTALL_SUBKEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#MyAppId}_is1';
  RUN_REG_KEY = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RUN_REG_VALUE = 'ProlinkUpsMonitor';

function OpenEventW(dwDesiredAccess: DWORD; bInheritHandle: BOOL; lpName: string): THandle;
  external 'OpenEventW@kernel32.dll stdcall';

function SetEvent(hEvent: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';

function OpenMutexW(dwDesiredAccess: DWORD; bInheritHandle: BOOL; lpName: string): THandle;
  external 'OpenMutexW@kernel32.dll stdcall';

function CloseHandle(hObject: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

function IsMutexActive(const MutexName: string): Boolean;
var
  Handle: THandle;
begin
  Handle := OpenMutexW(SYNCHRONIZE, False, MutexName);
  if Handle <> 0 then
  begin
    CloseHandle(Handle);
    Result := True;
  end
  else
  begin
    Result := False;
  end;
end;

function SignalNamedEvent(const EventName: string): Boolean;
var
  Handle: THandle;
begin
  Handle := OpenEventW(EVENT_MODIFY_STATE, False, EventName);
  if Handle <> 0 then
  begin
    SetEvent(Handle);
    CloseHandle(Handle);
    Result := True;
  end
  else
  begin
    Result := False;
  end;
end;

function IsAnyAppInstanceRunning(): Boolean;
begin
  Result := IsMutexActive(SINGLE_INSTANCE_MUTEX) or IsMutexActive(DEMO_INSTANCE_MUTEX);
end;

function IsTargetExeLocked(): Boolean;
var
  ExePath: string;
  Stream: TFileStream;
begin
  Result := False;
  ExePath := ExpandConstant('{app}\{#MyAppExeName}');
  if not FileExists(ExePath) then
    Exit;

  try
    Stream := TFileStream.Create(ExePath, fmOpenReadWrite);
    Stream.Free;
  except
    Result := True;
  end;
end;

function GetInstalledVersion(): string;
var
  Ver: string;
begin
  if RegQueryStringValue(HKCU, UNINSTALL_SUBKEY, 'DisplayVersion', Ver) then
    Result := Ver
  else if RegQueryStringValue(HKLM, UNINSTALL_SUBKEY, 'DisplayVersion', Ver) then
    Result := Ver
  else
    Result := '';
end;

function IsUpgradeInstall(): Boolean;
begin
  Result :=
    RegKeyExists(HKCU, UNINSTALL_SUBKEY) or
    RegKeyExists(HKLM, UNINSTALL_SUBKEY) or
    FileExists(ExpandConstant('{autopf}\ProlinkUpsMonitor\{#MyAppExeName}'));
end;

procedure CloseRunningInstances();
var
  WasRunning: Boolean;
  Signaled: Boolean;
  Attempts: Integer;
  ResultCode: Integer;
  PsScript: string;
begin
  WasRunning := IsAnyAppInstanceRunning() or IsTargetExeLocked();
  Signaled := False;

  // 1. Request a clean shutdown first (v2.2+ listens on ShutdownEvent so tray icon & session state close cleanly)
  if SignalNamedEvent(SHUTDOWN_EVENT_NAME) then
    Signaled := True;
  if SignalNamedEvent(DEMO_SHUTDOWN_EVENT_NAME) then
    Signaled := True;

  if Signaled then
  begin
    for Attempts := 1 to 40 do
    begin
      if (not IsAnyAppInstanceRunning()) and (not IsTargetExeLocked()) then
        Break;
      Sleep(150);
    end;
  end;

  // 2. Fallback: terminate any remaining ProlinkUpsMonitor.exe process (e.g. older v1.0-v2.1 installs or slow exit)
  if IsAnyAppInstanceRunning() or IsTargetExeLocked() or (not Signaled) then
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ' + APP_EXE_NAME + ' /T', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    for Attempts := 1 to 30 do
    begin
      if (not IsAnyAppInstanceRunning()) and (not IsTargetExeLocked()) then
        Break;
      Sleep(150);
    end;
  end;

  // 3. Fallback for previously running standalone portable executables (e.g. ProlinkUpsMonitor-v2.1-win-x64.exe)
  //    Excludes any *Setup* executable and any ancestor process of this installer.
  if IsAnyAppInstanceRunning() or IsTargetExeLocked() then
  begin
    PsScript :=
      '$anc = [System.Collections.Generic.HashSet[int]]::new(); ' +
      '$cur = $PID; ' +
      'while ($cur -gt 0 -and $anc.Add($cur)) { ' +
      '  $p = Get-CimInstance Win32_Process -Filter (''ProcessId='' + $cur) -ErrorAction SilentlyContinue; ' +
      '  if ($p) { $cur = [int]$p.ParentProcessId } else { break } ' +
      '}; ' +
      'Get-Process -Name ''ProlinkUpsMonitor*'' -ErrorAction SilentlyContinue | ' +
      'Where-Object { -not $anc.Contains($_.Id) -and ($_.ProcessName -notlike ''*Setup*'') } | ' +
      'Stop-Process -Force -ErrorAction SilentlyContinue';

    Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoProfile -NonInteractive -WindowStyle Hidden -Command "' + PsScript + '"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

    for Attempts := 1 to 30 do
    begin
      if (not IsAnyAppInstanceRunning()) and (not IsTargetExeLocked()) then
        Break;
      Sleep(150);
    end;
  end;

  if WasRunning then
    Sleep(250);
end;

function PrepareToInstall(var NeedsRestart: Boolean): string;
begin
  CloseRunningInstances();
  Result := '';
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: string): string;
var
  S: string;
  OldVer: string;
begin
  S := '';

  if IsUpgradeInstall() then
  begin
    OldVer := GetInstalledVersion();
    S := S + 'Upgrade mode:' + NewLine;
    if OldVer <> '' then
      S := S + Space + 'Updating existing installation (v' + OldVer + ' -> v{#MyAppVersion}) in place.' + NewLine
    else
      S := S + Space + 'Updating existing installation to v{#MyAppVersion} in place.' + NewLine;
    S := S + Space + 'All settings, telemetry history, events, and schedules will be kept.' + NewLine + NewLine;
  end;

  if IsAnyAppInstanceRunning() or IsTargetExeLocked() then
  begin
    S := S + 'Running instance:' + NewLine;
    S := S + Space + 'Prolink UPS Monitor is currently running and will be closed automatically before installing.' + NewLine + NewLine;
  end;

  if MemoDirInfo <> '' then
    S := S + MemoDirInfo + NewLine + NewLine;
  if MemoGroupInfo <> '' then
    S := S + MemoGroupInfo + NewLine + NewLine;
  if MemoTasksInfo <> '' then
    S := S + MemoTasksInfo + NewLine + NewLine;

  Result := S;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ExistingRunCmd: string;
  InstalledRunCmd: string;
begin
  if CurStep = ssPostInstall then
  begin
    // If Windows Startup was already enabled (e.g. from a prior portable EXE or older install path),
    // update it to point to the newly installed executable without altering the user's on/off choice.
    if RegQueryStringValue(HKCU, RUN_REG_KEY, RUN_REG_VALUE, ExistingRunCmd) then
    begin
      InstalledRunCmd := '"' + ExpandConstant('{app}\{#MyAppExeName}') + '" --minimized';
      RegWriteStringValue(HKCU, RUN_REG_KEY, RUN_REG_VALUE, InstalledRunCmd);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: string;
begin
  if CurUninstallStep = usUninstall then
  begin
    CloseRunningInstances();
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    // Remove Windows Startup entry so Windows doesn't attempt to launch a deleted binary
    RegDeleteValue(HKCU, RUN_REG_KEY, RUN_REG_VALUE);

    // Keep user data (%LocalAppData%\ProlinkUpsMonitor) by default; only delete if user explicitly agrees
    DataDir := ExpandConstant('{localappdata}\ProlinkUpsMonitor');
    if (not UninstallSilent) and DirExists(DataDir) then
    begin
      if SuppressibleMsgBox(
        'Do you also want to delete your saved Prolink UPS Monitor settings, telemetry history database, and schedules?' + #13#10#13#10 +
        'Choose No to keep your data for future installations.',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      begin
        DelTree(DataDir, True, True, True);
      end;
    end;
  end;
end;
