; Needle installer (per-user, no administrator rights needed).
; Build with installer\build-installer.ps1, which publishes the app first.

#define MyAppName "Needle"
#define MyAppVersion "1.3.0"
#define MyAppExeName "Needle.exe"

[Setup]
AppId={{11C9D8B8-0188-4F71-AF80-981AC09771F6}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=Needle
DefaultDirName={localappdata}\Programs\Needle
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
SetupIconFile=..\src\Needle\Needle.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
WizardStyle=modern
CloseApplications=yes
OutputDir=..\publish\installer
OutputBaseFilename=NeedleSetup
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked
Name: "deletedata"; Description: "Also delete my library database, listening history and caches when uninstalling"; GroupDescription: "My data:"; Flags: unchecked

[Files]
Source: "..\publish\installer-app\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\publish\installer-app\yt-dlp.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  Data: String;
  Tasks: String;
begin
  if CurStep = ssPostInstall then
  begin
    Tasks := WizardSelectedTasks(False);
    if Pos('deletedata', Tasks) > 0 then
      Data := '1'
    else
      Data := '0';
    RegWriteStringValue(HKCU, 'Software\Needle', 'DeleteDataOnUninstall', Data);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    if RegQueryStringValue(HKCU, 'Software\Needle', 'DeleteDataOnUninstall', Value) and (Value = '1') then
    begin
      if SuppressibleMsgBox('This will permanently delete your Needle library database, backups, listening history, lyrics cache and downloaded cover art.' + #13#10#13#10 + 'This cannot be undone. Delete these files?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
        DelTree(ExpandConstant('{localappdata}\Needle'), True, True, True);
    end;
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Needle');
  end;
end;
