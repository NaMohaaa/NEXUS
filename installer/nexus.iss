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
; Two of them at once would move each other's files.
SetupMutex=NEXUS-Setup-6E7B1C52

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

[UninstallDelete]
Type: filesandordirs; Name: "{app}\nexus-previous"
Type: filesandordirs; Name: "{localappdata}\NEXUS\updates"

[Run]
Filename: "{app}\NEXUS.exe"; Description: "Open NEXUS"; Flags: nowait postinstall skipifsilent
Filename: "{app}\NEXUS.exe"; Parameters: "--updated"; Flags: nowait; Check: IsUpdate

[Code]
var
  Folder: String;            { of the program, with a backslash at the end }
  OldFiles: TArrayOfString;
  IsAside, IsStopped, IsDone: Boolean;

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

{ The installed version steps aside into nexus-previous and comes back if the new one cannot be copied completely (full disk,
  virus scanner). It lists its files in nexus-files.txt. Whatever else is in the folder is not ours: people install into folders
  they already use.
  The list itself moves last, in both directions. So a list in nexus-previous means that the version there is complete, and that
  whatever a setup copied into the folder since is not. }
function MoveOne(Source, Target: String): Boolean;
var
  I: Integer;
begin
  Result := True;
  if not FileExists(Source) then Exit;
  ForceDirectories(ExtractFileDir(Target));
  if FileExists(Target) then DeleteFile(Target);
  { Something odd in the way, but only if it is empty. }
  if DirExists(Target) then RemoveDir(Target);
  Result := RenameFile(Source, Target);
  { A virus scanner that is just reading it lets go again. }
  for I := 1 to 20 do
  begin
    if Result then Exit;
    Sleep(250);
    Result := RenameFile(Source, Target);
  end;
end;

function LoadOldFiles(List: String): Boolean;
begin
  Result := LoadStringsFromFile(List, OldFiles);
  if not Result then Exit;
  SetArrayLength(OldFiles, GetArrayLength(OldFiles) + 1);
  OldFiles[GetArrayLength(OldFiles) - 1] := 'nexus-files.txt';
end;

function BringOldVersionBack(): Boolean;
var
  I, Last: Integer;
begin
  Result := True;
  Last := GetArrayLength(OldFiles) - 1;
  for I := 0 to Last do
    if (OldFiles[I] <> '') and (Pos('..', OldFiles[I]) = 0) and (Result or (I < Last)) then
      if not MoveOne(Folder + 'nexus-previous\' + OldFiles[I], Folder + OldFiles[I]) then Result := False;
  if Result then DelTree(Folder + 'nexus-previous', True, True, True);
end;

function SetOldVersionAside(): Boolean;
var
  I: Integer;
begin
  Result := True;
  { The last setup never got to its end: a power cut, for example. Without this, half a version would replace the good one. }
  if LoadOldFiles(Folder + 'nexus-previous\nexus-files.txt') then
  begin
    IsAside := True;
    Result := BringOldVersionBack();
    if not Result then Exit;
  end;
  if not LoadOldFiles(Folder + 'nexus-files.txt') then Exit;
  IsAside := True;
  for I := 0 to GetArrayLength(OldFiles) - 1 do
    if Result and (OldFiles[I] <> '') and (Pos('..', OldFiles[I]) = 0) then
      Result := MoveOne(Folder + OldFiles[I], Folder + 'nexus-previous\' + OldFiles[I]);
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
  Result := '';
  Folder := AddBackslash(ExpandConstant('{app}'));
  IsStopped := StopNexus();
  if not IsStopped then Result := 'NEXUS is still running. Quit it from its icon next to the clock, then try again.'
  else if not SetOldVersionAside() then
  begin
    { Now, not when the window is closed: whoever follows the advice may never close it. }
    IsAside := not BringOldVersionBack();
    Result := 'Another program is using the files of NEXUS. Restart your PC, then try again.';
  end;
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
  if CurStep <> ssPostInstall then Exit;
  IsDone := True;
  if not IsAside then Exit;
  { First the list: from here on the old version is no longer one to come back to. }
  DeleteFile(Folder + 'nexus-previous\nexus-files.txt');
  DelTree(Folder + 'nexus-previous', True, True, True);
end;

{ Also runs after a failure, when everything that was copied so far is gone again. }
procedure DeinitializeSetup();
var
  Code: Integer;
begin
  if IsDone then Exit;
  if IsAside then BringOldVersionBack();
  { NEXUS sees by itself that it is still the old version, and says so. }
  if IsUpdate() and IsStopped and FileExists(Folder + 'NEXUS.exe') then
    Exec(Folder + 'NEXUS.exe', '--updated', '', SW_SHOWNORMAL, ewNoWait, Code);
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
