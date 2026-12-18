; RamSweep installer (Inno Setup 6). Build: ISCC.exe /DRuntime=NetFramework|Net10 /DExe=<path to the exe> [/DTray=<path to ramsweep-tray.exe>] installer\RamSweep.iss
; NetFramework wraps RamSweep.exe (.NET Framework 4.8), Net10 wraps RamSweep-SelfContained.exe (.NET 10 built in); both install as RamSweep.exe, with the tray next to it.
; It only copies the exe and registers the uninstaller: the app itself manages its service, startup task and Start menu shortcut.

#ifndef Runtime
  #define Runtime "NetFramework"
#endif
#ifndef Exe
  #define Exe "..\src\bin\Release\RamSweep.exe"
#endif
#define AppVersion GetVersionNumbersString(Exe)

[Setup]
; Same id as the app's single-instance mutex, so the setup asks to close a running RamSweep (the app or its tray)
AppId={{C7F29A45-8B3E-4D2F-9A1C-5E7B2D4F8C6A}
AppMutex=C7F29A45-8B3E-4D2F-9A1C-5E7B2D4F8C6A,Local\RamSweep.Tray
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
#if Runtime == "Net10"
; .NET 10 runs on Windows 10 1607 or later, 64-bit only
ArchitecturesAllowed=x64compatible
MinVersion=10.0.14393
#else
MinVersion=10.0
#endif
OutputBaseFilename=RamSweep-Setup-{#Runtime}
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
#ifdef Tray
; The tray (rust/tray): RamSweep.exe and the startup task start it when it is next to the app
Source: "{#Tray}"; DestDir: "{app}"; DestName: "ramsweep-tray.exe"; Flags: ignoreversion
#endif

[Icons]
Name: "{userprograms}\RamSweep"; Filename: "{app}\RamSweep.exe"

[Run]
Filename: "{app}\RamSweep.exe"; Description: "{cm:LaunchProgram,RamSweep}"; Flags: nowait postinstall skipifsilent shellexec; Check: CanLaunchRamSweep

[UninstallRun]
; Removes the Windows service if the app installed it, and the startup task
Filename: "{app}\RamSweep.exe"; Parameters: "/Uninstall"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveService"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""RamSweep"""; Flags: runhidden; RunOnceId: "RemoveStartupTask"

[UninstallDelete]
; Files the in-app updater may leave next to the exe
Type: files; Name: "{app}\RamSweep.exe.*"
Type: files; Name: "{app}\ramsweep-tray.exe*"
Type: dirifempty; Name: "{app}"

[Code]
var
  DotNetRestartPending: Boolean;

#if Runtime == "NetFramework"
const
  // Microsoft's .NET Framework 4.8 web installer (1.4 MB, signed by Microsoft; it downloads the rest). The hash pins this exact file
  DotNetUrl = 'https://download.visualstudio.microsoft.com/download/pr/2d6bb6b2-226a-4baa-bdec-798822606ff1/9b7b8746971ed51a1770ae4293618187/ndp48-web.exe';
  DotNetSha256 = '0bba3094588c4bfec301939985222a20b340bf03431563dec8b2b4478b06fffa';

// RamSweep.exe needs .NET Framework 4.8 (release 528040 or later)
function IsDotNet48Installed(): Boolean;
var
  Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) and (Release >= 528040);
end;

// Without .NET Framework 4.8 (older Windows 10): download Microsoft's installer, check its hash and run it before copying RamSweep
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Params: String;
  ResultCode: Integer;
begin
  Result := '';
  if IsDotNet48Installed() then
    Exit;

  try
    DownloadTemporaryFile(DotNetUrl, 'ndp48-web.exe', DotNetSha256, nil);
  except
    Result := 'Could not download .NET Framework 4.8, which RamSweep needs: ' + GetExceptionMessage + #13#10#13#10 +
      'Check the internet connection and run this setup again, or install .NET Framework 4.8 from Microsoft first.';
    Exit;
  end;

  if WizardSilent() then
    Params := '/q /norestart'
  else
    Params := '/passive /norestart';

  if not Exec(ExpandConstant('{tmp}\ndp48-web.exe'), Params, '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then
    Result := 'Could not start the .NET Framework 4.8 setup: ' + SysErrorMessage(ResultCode)
  else if (ResultCode = 1641) or (ResultCode = 3010) then
    DotNetRestartPending := True
  else if ResultCode <> 0 then
    Result := Format('The .NET Framework 4.8 setup did not finish (code %d). Install .NET Framework 4.8 from Microsoft and run this setup again.', [ResultCode]);
end;

// .NET Framework asked for a restart: Windows offers it at the end, and RamSweep is not started before it
function NeedRestart(): Boolean;
begin
  Result := DotNetRestartPending;
end;

#endif

function CanLaunchRamSweep(): Boolean;
begin
  Result := not DotNetRestartPending;
end;
