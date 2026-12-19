; Inno Setup script for PC Manager. Build with build-installer.cmd.

#define AppName "PC Manager"
#define AppExe "PCManager.exe"
#define AppVersion GetStringFileInfo(AddBackslash(SourcePath) + "build\" + AppExe, "ProductVersion")
; Four-part number (e.g. 2.6.0.0) for the setup exe's own file version, shown in its Properties.
#define AppFileVersion GetVersionNumbersString(AddBackslash(SourcePath) + "build\" + AppExe)
#define AppPublisher "INNOVATION HUB"

[Setup]
AppId={{53105C2D-CA8E-4D79-B9D0-BD2AAB276205}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppFileVersion}
VersionInfoProductVersion={#AppFileVersion}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Setup
VersionInfoCopyright=Copyright (c) 2026 Rafik Patel. MIT License.
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Installs per-user by default (no admin prompt); the user can choose "all users" instead.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=dist
OutputBaseFilename=PCManager-Setup-{#AppVersion}
; build-installer.cmd also writes dist\PCManager-Portable-<version>.exe
SetupIconFile=icon.ico
; Free, open-source (MIT); shown as the license page during setup.
LicenseFile=LICENSE
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
AppMutex=PCManagerApp.SingleInstance
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "startup"; Description: "Start the widget when I sign in to Windows"; GroupDescription: "Startup:"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "build\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
; The browser relay (native messaging host) and the browser extension, for downloads.
Source: "build\PCManagerHost.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "extension\*"; DestDir: "{app}\extension"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Same value the widget's "Run when Windows starts" setting toggles; removed on uninstall either way.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "PCManager"; ValueData: """{app}\{#AppExe}"" --startup"; Tasks: startup
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "PCManager"; Flags: uninsdeletevalue

[Run]
; Tells every installed Chromium browser where the relay is (per user, no admin).
Filename: "{app}\{#AppExe}"; Parameters: "--register"; Flags: runhidden
; Opens the guided browser setup (the extension can only be added by the user, in the browser itself).
Filename: "{app}\{#AppExe}"; Parameters: "--browser-setup"; Description: "Start {#AppName} and add its browser extension (recommended)"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}} only"; Flags: nowait postinstall skipifsilent unchecked
; An update from Settings > Update runs this setup silently with /relaunch=1: start the widget again.
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: Relaunch

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--unregister"; Flags: runhidden; RunOnceId: "UnregisterBrowsers"

[Code]
function Relaunch: Boolean;
begin
  Result := ExpandConstant('{param:relaunch|0}') = '1';
end;
