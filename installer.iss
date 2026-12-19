; Awake installer — built by the Release workflow with Inno Setup
; Per-user install, no admin rights: %LOCALAPPDATA%\Programs\Awake

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{6F2B1C7A-4E0D-4C59-9C3E-8A3B7D1E5A21}
AppName=Awake
AppVersion={#AppVersion}
AppVerName=Awake {#AppVersion}
AppPublisher=Andrea Polazzo
AppPublisherURL=https://github.com/AndreaPolazzo/Awake
AppSupportURL=https://github.com/AndreaPolazzo/Awake/issues
AppUpdatesURL=https://github.com/AndreaPolazzo/Awake/releases
DefaultDirName={localappdata}\Programs\Awake
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=dist
OutputBaseFilename=AwakeSetup
SetupIconFile=Awake.ico
UninstallDisplayIcon={app}\Awake.exe
UninstallDisplayName=Awake
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[CustomMessages]
en.LoginTask=Launch Awake when I sign in to Windows
it.LoginTask=Avvia Awake con Windows
es.LoginTask=Iniciar Awake con Windows
fr.LoginTask=Lancer Awake au démarrage de Windows
de.LoginTask=Awake mit Windows starten

[Tasks]
Name: "login"; Description: "{cm:LoginTask}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "dist\Awake.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Awake"; Filename: "{app}\Awake.exe"
Name: "{userdesktop}\Awake"; Filename: "{app}\Awake.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Awake"; ValueData: """{app}\Awake.exe"" --startup"; Tasks: login; Flags: uninsdeletevalue

[Run]
Filename: "{app}\Awake.exe"; Description: "{cm:LaunchProgram,Awake}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{cmd}"; Parameters: "/c taskkill /im Awake.exe /f"; Flags: runhidden; RunOnceId: "KillAwake"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
// Awake is a tray app with no window, so Restart Manager can't always close it: stop it before copying
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/im Awake.exe /f', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Awake');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Awake');
  end;
end;
