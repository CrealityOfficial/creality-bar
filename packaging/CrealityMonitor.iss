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
DefaultDirName={localappdata}\Programs\Creality\Creality Monitor
DefaultGroupName=Creality Monitor
DisableDirPage=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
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
CloseApplications=no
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
en.DesktopShortcut=Create a desktop shortcut
en.LaunchApp=Launch Creality Monitor
en.ReadmeShortcut=User guide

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
Name: "{userdesktop}\Creality Monitor"; Filename: "{app}\CrealityMonitor.exe"; WorkingDir: "{app}"; Tasks: desktopicon; AppUserModelID: "Creality.Monitor"

[Run]
Filename: "{app}\CrealityMonitor.exe"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent unchecked

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
  OwnedPrefix: String;
begin
  if CurUninstallStep = usUninstall then
  begin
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
