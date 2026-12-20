; Inno Setup script for ChurchLive (built by .github/workflows/windows-installer.yml).
; Expects the self-contained app + engine in ..\publish and the version in the CL_VERSION environment variable.

#define AppName "ChurchLive"
#define AppVersion GetEnv("CL_VERSION")
#if AppVersion == ""
  #define AppVersion "0.0.0-local"
#endif

[Setup]
AppId={{6B2E5F4C-0C1D-4C7B-9A5E-3F1C2B7D8E10}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=ChurchLive
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=ChurchLive-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
WizardStyle=modern
CloseApplications=yes
UninstallDisplayName={#AppName}

[Languages]
Name: "sk"; MessagesFile: "compiler:Languages\Slovak.isl"

[Dirs]
; Config, logs and engine state are shared by the UI and the engine process and must stay writable for the operator.
Name: "{commonappdata}\ChurchLive"; Permissions: users-modify

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\ChurchLive.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\ChurchLive.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Vytvoriť ikonu na pracovnej ploche"; Flags: checkedonce

[Run]
Filename: "{app}\ChurchLive.exe"; Description: "Spustiť ChurchLive"; Flags: nowait postinstall skipifsilent

[Code]
function GStreamerRootOk(Root: String): Boolean;
begin
  Result := (Root <> '') and FileExists(AddBackslash(Root) + 'bin\gstreamer-1.0-0.dll');
end;

{ The engine checks the same places (Gst.FindWindowsRoot): the environment variable from the machine or
  the user, then the default install folders. }
function GStreamerInstalled(): Boolean;
var
  Root: String;
begin
  Result := False;
  if RegQueryStringValue(HKLM, 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment',
    'GSTREAMER_1_0_ROOT_MSVC_X86_64', Root) and GStreamerRootOk(Root) then Result := True
  else if RegQueryStringValue(HKCU, 'Environment', 'GSTREAMER_1_0_ROOT_MSVC_X86_64', Root) and GStreamerRootOk(Root) then Result := True
  else if GStreamerRootOk(ExpandConstant('{commonpf64}\gstreamer\1.0\msvc_x86_64')) then Result := True
  else if GStreamerRootOk('C:\gstreamer\1.0\msvc_x86_64') then Result := True;
end;

function InitializeSetup(): Boolean;
var
  ErrorCode: Integer;
begin
  Result := True;
  if not GStreamerInstalled() then
  begin
    if MsgBox('ChurchLive potrebuje GStreamer 1.28 (MSVC 64-bit, inštalácia "Complete") na streamovanie.' + #13#10#13#10 +
              'Otvoriť stránku na stiahnutie? Inštaláciu ChurchLive môžeš dokončiť aj teraz a GStreamer doinštalovať neskôr.',
              mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', 'https://gstreamer.freedesktop.org/download/', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  // The engine keeps running when the UI closes (so a stream survives a UI crash); stop it to replace its files.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ChurchLive.Engine.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ChurchLive.Engine.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;
