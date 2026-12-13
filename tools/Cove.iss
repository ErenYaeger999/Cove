[Setup]
AppId=ErenYaeger999.Cove
AppName=Cove
AppVersion={#CoveVersion}
AppPublisher=ErenYaeger999
AppPublisherURL=https://github.com/ErenYaeger999/Cove
AppSupportURL=https://github.com/ErenYaeger999/Cove/issues
AppUpdatesURL=https://github.com/ErenYaeger999/Cove/releases
DefaultDirName={localappdata}\Programs\Cove
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
SetupIconFile=..\src\Assets\Cove.ico
UninstallDisplayIcon={app}\Cove.exe
WizardStyle=modern dynamic
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=no
DisableFinishedPage=yes
CloseApplications=no
Compression=lzma2/normal
SolidCompression=yes

[Languages]
Name: "zhCN"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Messages]
ReadyLabel1=点击「安装」即可开始，完成后自动打开 Cove。
ReadyLabel2a=仅为当前用户安装，无需另装运行环境。
ReadyLabel2b=仅为当前用户安装，无需另装运行环境。

[Files]
Source: "{#CoveSource}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Cove"; Filename: "{app}\Cove.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\Cove.exe"; WorkingDir: "{app}"; Flags: nowait skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  CloseMessage = '未能确认 Cove 已退出并恢复任务栏。请右键程序坞中的设置图标，选择「退出 Cove」。若已退出，请在安装目录运行 Cove.exe --restore-taskbar，确认 Windows 任务栏已恢复后重试。';

function UpdateReadyMemo(Space, NewLine, UserInfo, Dir, SetupType, Components,
  Group, Tasks: String): String;
begin
  Result := '首次打开时，可以先在窗口中试用，也可以直接启用桌面。' +
    NewLine + NewLine + '默认保留现有壁纸和 Windows 任务栏，不开启登录启动。' +
    NewLine + NewLine + '安装后可在开始菜单搜索 Cove。' +
    NewLine + NewLine + '安装位置' + NewLine + ExpandConstant('{app}');
end;

function InstallerProcessId(): LongWord;
  external 'GetCurrentProcessId@kernel32.dll stdcall';

function ProcessIdToSessionId(ProcessId: LongWord; var SessionId: LongWord): Boolean;
  external 'ProcessIdToSessionId@kernel32.dll stdcall';

function RequiresShutdownCheck(): Boolean;
var
  SessionId: LongWord;
begin
  { Old binaries may be damaged. Only depend on them if the session has a
    host, a taskbar guard or a recovery record that needs verification. }
  Result := True;
  if CheckForMutexes('Local\Cove.Desktop.0,Local\Cove.Taskbar.Owner.1') then
    Exit;
  if ProcessIdToSessionId(InstallerProcessId(), SessionId) then
    Result := FileExists(ExpandConstant('{localappdata}\Cove\taskbar-') + IntToStr(SessionId) + '.json');
end;

function StopInstalledCopy(): Boolean;
var
  Exe: String;
  ExitCode: Integer;
begin
  Exe := ExpandConstant('{app}\Cove.exe');
  Result := (not FileExists(Exe)) or (not RequiresShutdownCheck());
  if not Result then
    Result := Exec(Exe, '--quit', ExpandConstant('{app}'), SW_HIDE,
      ewWaitUntilTerminated, ExitCode) and (ExitCode = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\unins000.exe')) then
    if not StopInstalledCopy() then
      Result := CloseMessage;
end;

procedure RemoveStartupShortcut();
var
  Name: String;
  Shell, Shortcut: Variant;
begin
  Name := ExpandConstant('{userstartup}\Cove.lnk');
  if not FileExists(Name) then
    Exit;
  { A portable copy may own the link. Never remove it by name alone. }
  try
    Shell := CreateOleObject('WScript.Shell');
    Shortcut := Shell.CreateShortcut(Name);
    if (CompareText(Shortcut.TargetPath, ExpandConstant('{app}\Cove.exe')) = 0)
       and (Shortcut.Arguments = '--startup') then
      if not DeleteFile(Name) then
        Log('Could not remove the Cove startup shortcut.');
  except
    Log('Could not verify the Cove startup shortcut. Leaving it in place.');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value, Expected: String;
begin
  if CurUninstallStep <> usUninstall then
    Exit;
  if not StopInstalledCopy() then begin
    SuppressibleMsgBox(CloseMessage, mbError, MB_OK, IDOK);
    Abort;
  end;
  RemoveStartupShortcut();
  Expected := '"' + ExpandConstant('{app}\Cove.exe') + '" --startup';
  if RegQueryStringValue(HKCU, RunKey, 'Cove', Value) and (CompareText(Value, Expected) = 0) then
    RegDeleteValue(HKCU, RunKey, 'Cove');
end;
