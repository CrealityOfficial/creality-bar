#define AppVersion "1.6.0"
#ifndef Payload
  #define Payload "../artifacts/publish"
#endif

[Setup]
AppId={{E6D5029C-3655-4D77-857A-1BC2C4EFA160}
AppName=Creality Monitor
AppVersion={#AppVersion}
AppVerName=Creality Monitor {#AppVersion}
VersionInfoVersion=1.6.0.0
VersionInfoDescription=Creality Monitor 1.6.0 Setup
DefaultDirName={autopf}\Creality\Creality Monitor
DefaultGroupName=Creality Monitor
DisableDirPage=no
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=../artifacts/installer
OutputBaseFilename=Creality-Monitor-1.6.0-Windows-x64-Setup
SetupIconFile=../src/BambuBar/Resources/CrealityMonitor.ico
UninstallDisplayIcon={app}\CrealityMonitor.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
CloseApplicationsFilter=CrealityMonitor.exe
RestartApplications=no
; Wizard RTF copies are kept in sync with LICENSE and 安装说明.txt.
LicenseFile=wizard-license.rtf
InfoBeforeFile=wizard-guide.rtf
Uninstallable=yes
UsePreviousTasks=yes
SetupLogging=yes

[Languages]
Name: "zh"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
zh.DesktopShortcut=创建桌面快捷方式
zh.LaunchApp=运行 Creality Monitor
zh.ReadmeShortcut=使用说明
zh.DirNotWritable=当前没有权限写入所选目录：%1%n%n请选择其他有写入权限的目录，或右键安装程序选择“以管理员身份运行”。
zh.CloseAppFailed=无法自动关闭正在运行的 Creality Monitor，或目标文件正被占用（%1）。%n%n请先从系统托盘退出 Creality Monitor 后重新安装。
en.DesktopShortcut=Create a desktop shortcut
en.LaunchApp=Launch Creality Monitor
en.ReadmeShortcut=User guide
en.DirNotWritable=You do not have permission to write to the selected folder: %1%n%nPlease choose another writable folder, or right-click the installer and select "Run as administrator".
en.CloseAppFailed=Could not close the running Creality Monitor instance, or the target file is still in use (%1).%n%nPlease quit Creality Monitor from the system tray and try again.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopShortcut}"; Flags: unchecked

[Files]
Source: "{#Payload}\CrealityMonitor.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\Creality-Monitor-icon.png"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\Licenses\*"; DestDir: "{app}\Licenses"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "安装说明.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Creality Monitor"; Filename: "{app}\CrealityMonitor.exe"; WorkingDir: "{app}"; AppUserModelID: "Creality.Monitor"
Name: "{group}\{cm:ReadmeShortcut}"; Filename: "{app}\安装说明.txt"
Name: "{autodesktop}\Creality Monitor"; Filename: "{app}\CrealityMonitor.exe"; WorkingDir: "{app}"; Tasks: desktopicon; AppUserModelID: "Creality.Monitor"

[Run]
Filename: "{app}\CrealityMonitor.exe"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent unchecked runasoriginaluser

[Code]
const
  CM_WM_CLOSE = $0010;
  CM_SYNCHRONIZE_ACCESS = $00100000;
  CM_GENERIC_WRITE = $40000000;
  CM_DELETE_ACCESS = $00010000;
  CM_OPEN_EXISTING = 3;
  CM_FILE_ATTRIBUTE_READONLY = $00000001;
  CM_FILE_ATTRIBUTE_NORMAL = $00000080;
  CM_INVALID_FILE_ATTRIBUTES = $FFFFFFFF;
  CM_WAIT_OBJECT_0 = $00000000;
  CM_ERROR_FILE_NOT_FOUND = 2;
  CM_ERROR_PATH_NOT_FOUND = 3;
  CM_ERROR_ACCESS_DENIED = 5;
  APP_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{E6D5029C-3655-4D77-857A-1BC2C4EFA160}_is1';

function RegisterWindowMessageW(lpString: String): UINT;
  external 'RegisterWindowMessageW@user32.dll stdcall';

function GetWindowThreadProcessId(hWnd: HWND; var lpdwProcessId: DWORD): DWORD;
  external 'GetWindowThreadProcessId@user32.dll stdcall';

function OpenProcess(dwDesiredAccess: DWORD; bInheritHandle: BOOL; dwProcessId: DWORD): NativeInt;
  external 'OpenProcess@kernel32.dll stdcall';

function WaitForSingleObject(hHandle: NativeInt; dwMilliseconds: DWORD): DWORD;
  external 'WaitForSingleObject@kernel32.dll stdcall';

function CloseHandle(hObject: NativeInt): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

function GetCurrentProcessId: DWORD;
  external 'GetCurrentProcessId@kernel32.dll stdcall';

function CreateFileW(
  lpFileName: String;
  dwDesiredAccess: DWORD;
  dwShareMode: DWORD;
  lpSecurityAttributes: NativeInt;
  dwCreationDisposition: DWORD;
  dwFlagsAndAttributes: DWORD;
  hTemplateFile: NativeInt
): NativeInt;
  external 'CreateFileW@kernel32.dll stdcall';

function GetFileAttributesW(lpFileName: String): DWORD;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function SetFileAttributesW(lpFileName: String; dwFileAttributes: DWORD): BOOL;
  external 'SetFileAttributesW@kernel32.dll stdcall';

procedure ClearReadOnlyIfSet(const FilePath: String);
var
  Attrs: DWORD;
begin
  Attrs := GetFileAttributesW(FilePath);
  if (Attrs <> CM_INVALID_FILE_ATTRIBUTES) and ((Attrs and CM_FILE_ATTRIBUTE_READONLY) <> 0) then
    SetFileAttributesW(FilePath, Attrs and (not CM_FILE_ATTRIBUTE_READONLY));
end;

function CanReplaceFile(const FilePath: String; var ErrorCode: Integer): Boolean;
var
  Handle: NativeInt;
begin
  ErrorCode := 0;
  if not FileExists(FilePath) then
  begin
    Result := True;
    Exit;
  end;
  Handle := CreateFileW(FilePath, CM_GENERIC_WRITE or CM_DELETE_ACCESS, 0, 0, CM_OPEN_EXISTING, CM_FILE_ATTRIBUTE_NORMAL, 0);
  if Handle <> -1 then
  begin
    CloseHandle(Handle);
    Result := True;
    Exit;
  end;
  ErrorCode := DLLGetLastError;
  Result := (ErrorCode = CM_ERROR_FILE_NOT_FOUND) or (ErrorCode = CM_ERROR_PATH_NOT_FOUND);
end;

function IsDirWritable(const TargetDir: String): Boolean;
var
  Dir: String;
  ParentDir: String;
  ProbeFile: String;
begin
  Result := False;
  Dir := RemoveBackslashUnlessRoot(Trim(TargetDir));
  if Dir = '' then
    Exit;

  while (Dir <> '') and (not DirExists(Dir)) do
  begin
    ParentDir := ExtractFileDir(Dir);
    if (ParentDir = '') or (CompareText(ParentDir, Dir) = 0) then
      Exit;
    Dir := ParentDir;
  end;

  if not DirExists(Dir) then
    Exit;

  ProbeFile := AddBackslash(Dir) + '.cm-write-test-' + IntToStr(GetCurrentProcessId) + '.tmp';
  if SaveStringToFile(ProbeFile, '', False) then
  begin
    DeleteFile(ProbeFile);
    Result := True;
  end;
end;

procedure TryGracefulQuit;
var
  QuitMsg: UINT;
  TrayWnd: HWND;
  Pid: DWORD;
  ProcHandle: NativeInt;
  Attempts: Integer;
begin
  QuitMsg := RegisterWindowMessageW('CrealityMonitor.Quit');
  for Attempts := 1 to 3 do
  begin
    TrayWnd := FindWindowByWindowName('Creality Monitor tray');
    if TrayWnd = 0 then
      Exit;

    Pid := 0;
    GetWindowThreadProcessId(TrayWnd, Pid);
    ProcHandle := 0;
    if Pid <> 0 then
      ProcHandle := OpenProcess(CM_SYNCHRONIZE_ACCESS, False, Pid);

    Log('Sending graceful quit signal to Creality Monitor tray window (PID ' + IntToStr(Pid) + ').');
    if QuitMsg <> 0 then
      PostMessage(TrayWnd, QuitMsg, 0, 0);
    PostMessage(TrayWnd, CM_WM_CLOSE, 0, 0);

    if ProcHandle <> 0 then
    begin
      try
        if WaitForSingleObject(ProcHandle, 2500) = CM_WAIT_OBJECT_0 then
          Log('Creality Monitor exited gracefully.')
        else
          Log('Graceful exit timed out for PID ' + IntToStr(Pid) + '.');
      finally
        CloseHandle(ProcHandle);
      end;
    end
    else
      Sleep(500);

    if FindWindowByWindowName('Creality Monitor tray') = TrayWnd then
      Exit;
  end;
end;

function CloseRunningCrealityMonitor(const TargetExe: String; var LastError: Integer): Boolean;
var
  ResultCode: Integer;
  WaitCount: Integer;
begin
  LastError := 0;
  TryGracefulQuit;

  if Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM CrealityMonitor.exe', '', SW_HIDE,
    ewWaitUntilTerminated, ResultCode) then
    Log('Fallback taskkill CrealityMonitor.exe exit code: ' + IntToStr(ResultCode))
  else
    Log('Failed to invoke taskkill.exe.');

  for WaitCount := 1 to 50 do
  begin
    if CanReplaceFile(TargetExe, LastError) then
    begin
      Result := True;
      Exit;
    end;
    if (WaitCount = 1) and (LastError = CM_ERROR_ACCESS_DENIED) then
      ClearReadOnlyIfSet(TargetExe);
    Sleep(100);
  end;

  Result := CanReplaceFile(TargetExe, LastError);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Dir: String;
begin
  Result := True;
  if (CurPageID = wpSelectDir) and (not WizardSilent) then
  begin
    Dir := WizardDirValue;
    if not IsDirWritable(Dir) then
    begin
      SuppressibleMsgBox(FmtMessage(CustomMessage('DirNotWritable'), [Dir]), mbError, MB_OK, IDOK);
      Result := False;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  TargetDir: String;
  TargetExe: String;
  LastError: Integer;
begin
  Result := '';
  TargetDir := ExpandConstant('{app}');
  if not IsDirWritable(TargetDir) then
  begin
    Result := FmtMessage(CustomMessage('DirNotWritable'), [TargetDir]);
    Exit;
  end;

  TargetExe := ExpandConstant('{app}\CrealityMonitor.exe');
  if not CloseRunningCrealityMonitor(TargetExe, LastError) then
    Result := FmtMessage(CustomMessage('CloseAppFailed'), [TargetExe + ' (code ' + IntToStr(LastError) + ')']);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  PrevDir: String;
  CurrentDir: String;
begin
  if (CurStep = ssPostInstall) and IsAdminInstallMode then
  begin
    if RegQueryStringValue(HKCU, APP_UNINSTALL_KEY, 'Inno Setup: App Path', PrevDir) then
    begin
      CurrentDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
      if CompareText(RemoveBackslashUnlessRoot(PrevDir), CurrentDir) = 0 then
      begin
        Log('Removing superseded per-user uninstall entry for ' + CurrentDir);
        RegDeleteKeyIncludingSubkeys(HKCU, APP_UNINSTALL_KEY);
      end;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
  OwnedPrefix: String;
  LastError: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    CloseRunningCrealityMonitor(ExpandConstant('{app}\CrealityMonitor.exe'), LastError);

    OwnedPrefix := '"' + ExpandConstant('{app}\CrealityMonitor.exe') + '"';
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run',
      'Creality Monitor', Command) then
    begin
      if (CompareText(Command, OwnedPrefix) = 0) or
         (CompareText(Command, OwnedPrefix + ' --background') = 0) then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Creality Monitor');
    end;
  end;
end;
