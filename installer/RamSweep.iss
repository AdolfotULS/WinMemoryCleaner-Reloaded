; RamSweep installer (Inno Setup 6). Build: ISCC.exe /DExe=<path to RamSweep.exe> installer\RamSweep.iss
; It only copies the exe and registers the uninstaller: the app itself manages its service, startup task and Start menu shortcut.

#ifndef Exe
  #define Exe "..\src\bin\Release\RamSweep.exe"
#endif
#define AppVersion GetVersionNumbersString(Exe)

[Setup]
; Same id as the app's single-instance mutex, so the setup asks to close a running RamSweep
AppId={{C7F29A45-8B3E-4D2F-9A1C-5E7B2D4F8C6A}
AppMutex=C7F29A45-8B3E-4D2F-9A1C-5E7B2D4F8C6A
AppName=RamSweep
AppVersion={#AppVersion}
AppPublisher=AdolfotULS
ArchitecturesInstallIn64BitMode=x64compatible
AppPublisherURL=https://github.com/AdolfotULS/ram-sweep
AppSupportURL=https://github.com/AdolfotULS/ram-sweep/issues
AppUpdatesURL=https://github.com/AdolfotULS/ram-sweep/releases
DefaultDirName={autopf}\RamSweep
DisableProgramGroupPage=yes
DisableDirPage=auto
LicenseFile=..\LICENSE
MinVersion=6.1sp1
OutputBaseFilename=RamSweep-Setup
OutputDir=..
PrivilegesRequired=admin
SetupIconFile=..\src\Resources\Images\ramsweep.ico
UninstallDisplayIcon={app}\RamSweep.exe
UninstallDisplayName=RamSweep
; The shortcut goes where the app itself creates it, so there is never a second one
UsedUserAreasWarning=no
VersionInfoVersion={#AppVersion}
WizardStyle=modern
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "pt"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "{#Exe}"; DestDir: "{app}"; DestName: "RamSweep.exe"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\RamSweep"; Filename: "{app}\RamSweep.exe"

[Run]
Filename: "{app}\RamSweep.exe"; Description: "{cm:LaunchProgram,RamSweep}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Removes the Windows service if the app installed it, and the startup task
Filename: "{app}\RamSweep.exe"; Parameters: "/Uninstall"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveService"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""RamSweep"""; Flags: runhidden; RunOnceId: "RemoveStartupTask"

[UninstallDelete]
; Files the in-app updater may leave next to the exe
Type: files; Name: "{app}\RamSweep.exe.*"
Type: dirifempty; Name: "{app}"

[Code]
// RamSweep.exe needs .NET Framework 4.8 (release 528040 or later); without it, point to the self-contained build
function InitializeSetup(): Boolean;
var
  Release: Cardinal;
  ErrorCode: Integer;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) and (Release >= 528040);
  if not Result then
    if SuppressibleMsgBox('RamSweep needs .NET Framework 4.8, which is not installed.' + #13#10#13#10 +
      'Install .NET Framework 4.8 from Microsoft, or download RamSweep-SelfContained.exe, which needs no .NET.' + #13#10#13#10 +
      'Open the download page?', mbError, MB_YESNO, IDNO) = IDYES then
      ShellExec('open', 'https://github.com/AdolfotULS/ram-sweep/releases/latest', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;
