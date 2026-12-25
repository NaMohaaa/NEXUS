; Per-user installer: no admin rights, installs to %LOCALAPPDATA%\Programs\NEXUS.
; Built by build.ps1 -Installer, which passes AppVersion, SourceDir and OutputDir.
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{6E7B1C52-3B0E-4C57-9D0B-2F0A6C1E9A41}
AppName=NEXUS
AppVersion={#AppVersion}
AppVerName=NEXUS {#AppVersion}
AppPublisher=NaMoha
AppPublisherURL=https://github.com/NaMohaaa/NEXUS
AppSupportURL=https://github.com/NaMohaaa/NEXUS/issues
AppUpdatesURL=https://github.com/NaMohaaa/NEXUS/releases
VersionInfoVersion={#AppVersion}
VersionInfoCompany=NaMoha
VersionInfoProductName=NEXUS
VersionInfoCopyright=(c) 2026 NaMoha
LicenseFile=terms.txt
DefaultDirName={localappdata}\Programs\NEXUS
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=NEXUS-Setup-{#AppVersion}
SetupIconFile=..\src\Nexus.App\Assets\nexus.ico
UninstallDisplayIcon={app}\NEXUS.exe
UninstallDisplayName=NEXUS
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; NEXUS is asked to quit below; Restart Manager would only offer to kill it.
CloseApplications=no

[Tasks]
Name: "desktopicon"; Description: "Put NEXUS on the desktop"
Name: "startup"; Description: "Start NEXUS when I sign in (it waits in the tray)"; Flags: unchecked; Check: IsFirstInstall

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\NEXUS"; Filename: "{app}\NEXUS.exe"; Comment: "All your apps in one place"
Name: "{userdesktop}\NEXUS"; Filename: "{app}\NEXUS.exe"; Comment: "All your apps in one place"; Tasks: desktopicon; Check: WantsDesktopIcon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "NEXUS"; ValueData: """{app}\NEXUS.exe"" --autostart"; Tasks: startup; Flags: uninsdeletevalue

[Run]
Filename: "{app}\NEXUS.exe"; Description: "Open NEXUS"; Flags: nowait postinstall skipifsilent
Filename: "{app}\NEXUS.exe"; Parameters: "--updated"; Flags: nowait; Check: IsUpdate

[Code]
{ After that, start-up is switched in the settings of NEXUS. An upgrade that remembers the first choice would undo that. }
function IsFirstInstall(): Boolean;
begin
  Result := not RegKeyExists(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E7B1C52-3B0E-4C57-9D0B-2F0A6C1E9A41}_is1');
end;

{ NEXUS updates itself by running this setup with /SILENT /UPDATE=1. }
function IsUpdate(): Boolean;
begin
  Result := ExpandConstant('{param:UPDATE|0}') = '1';
end;

{ An update must not bring back a shortcut that the user, or "Tidy desktop", took away. }
function WantsDesktopIcon(): Boolean;
begin
  Result := not IsUpdate() or FileExists(ExpandConstant('{userdesktop}\NEXUS.lnk'));
end;

{ Removes the files of the installed version, because the new one may no longer ship all of them. That version lists them in
  nexus-files.txt. Whatever else is in the folder is not ours: people install into folders they already use. }
procedure RemoveOldVersion();
var
  Folder: String;
  Files: TArrayOfString;
  I: Integer;
begin
  Folder := AddBackslash(ExpandConstant('{app}'));
  if LoadStringsFromFile(Folder + 'nexus-files.txt', Files) then
    for I := 0 to GetArrayLength(Files) - 1 do
      if (Files[I] <> '') and (Pos('..', Files[I]) = 0) then DeleteFile(Folder + Files[I]);
end;

{ A program that runs cannot be opened for writing. Unlike a list of processes, this needs no other program. }
function IsRunning(Exe: String): Boolean;
var
  Stream: TFileStream;
begin
  Result := False;
  if not FileExists(Exe) then Exit;
  try
    Stream := TFileStream.Create(Exe, fmOpenReadWrite or fmShareExclusive);
    Stream.Free;
  except
    Result := True;
  end;
end;

{ Asks NEXUS to quit, which saves the settings, and waits up to ten seconds for it. }
function StopNexus(): Boolean;
var
  Code, I: Integer;
  Exe: String;
begin
  Exe := ExpandConstant('{app}\NEXUS.exe');
  if IsRunning(Exe) then Exec(Exe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  I := 0;
  while IsRunning(Exe) and (I < 40) do
  begin
    Sleep(250);
    I := I + 1;
  end;
  Result := not IsRunning(Exe);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if StopNexus() then Result := ''
  else Result := 'NEXUS is still running. Quit it from its icon next to the clock, then try again.';
end;

{ Uninstalling around a running copy would leave half of it behind. }
function InitializeUninstall(): Boolean;
begin
  Result := StopNexus();
  if not Result then
    SuppressibleMsgBox('NEXUS is still running. Quit it from its icon next to the clock, then uninstall it again.', mbError, MB_OK, IDOK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then RemoveOldVersion();
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'NEXUS');
  end;
  if (CurUninstallStep = usPostUninstall) and DirExists(ExpandConstant('{localappdata}\NEXUS')) and not UninstallSilent() then
  begin
    if MsgBox('Delete your NEXUS settings, favorites and collections as well?' + #13#10 + #13#10 +
              'Desktop shortcuts that NEXUS stored stay in Documents\NEXUS either way.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{localappdata}\NEXUS'), True, True, True);
  end;
end;
