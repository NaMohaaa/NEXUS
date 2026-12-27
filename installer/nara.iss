; Per-user installer: no admin rights, installs to %LOCALAPPDATA%\Programs\NaRa. NaRa was called NEXUS up to version 1.1.0: whoever
; has that is upgraded in the folder it is in, and its shortcuts, startup entry and settings carry over.
; Built by build.ps1 -Installer, which passes AppVersion, SourceDir and OutputDir.
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
; The id, the mutex and the names of the nexus-… files stay as they were, or an old version would not be recognised.
AppId={{6E7B1C52-3B0E-4C57-9D0B-2F0A6C1E9A41}
AppName=NaRa
AppVersion={#AppVersion}
AppVerName=NaRa {#AppVersion}
AppPublisher=NaMoha
AppPublisherURL=https://github.com/NaMohaaa/NEXUS
AppSupportURL=https://github.com/NaMohaaa/NEXUS/issues
AppUpdatesURL=https://github.com/NaMohaaa/NEXUS/releases
VersionInfoVersion={#AppVersion}
VersionInfoCompany=NaMoha
VersionInfoProductName=NaRa
VersionInfoCopyright=(c) 2026 NaMoha
ShowLanguageDialog=no
DefaultDirName={localappdata}\Programs\NaRa
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=NaRa-Setup-{#AppVersion}
SetupIconFile=..\src\Nexus.App\Assets\nara.ico
UninstallDisplayIcon={app}\NaRa.exe
UninstallDisplayName=NaRa
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Tells Windows about .narapack at the end.
ChangesAssociations=yes
; NaRa is asked to quit below; Restart Manager would only offer to kill it.
CloseApplications=no
; Two of them at once would move each other's files.
SetupMutex=NEXUS-Setup-6E7B1C52

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"; LicenseFile: "terms.txt"
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"; LicenseFile: "terms.ar.txt"

[CustomMessages]
en.TaskDesktop=Put NaRa on the desktop
ar.TaskDesktop=وضع NaRa على سطح المكتب
en.TaskStartup=Start NaRa when I sign in (it waits in the tray)
ar.TaskStartup=تشغيل NaRa عند تسجيل الدخول (ينتظر بجانب الساعة)
en.LinkComment=All your apps in one place
ar.LinkComment=كل تطبيقاتك في مكان واحد
en.PackFile=NaRa pack
ar.PackFile=حزمة NaRa
en.OpenNow=Open NaRa
ar.OpenNow=فتح NaRa
en.StillRunning=NaRa is still running. Quit it from its icon next to the clock, then try again.
ar.StillRunning=لا يزال NaRa يعمل. أغلقه من أيقونته بجانب الساعة، ثم حاول مرة أخرى.
en.FilesInUse=Another program is using the files of NaRa. Restart your PC, then try again.
ar.FilesInUse=يستخدم برنامج آخر ملفات NaRa. أعد تشغيل الكمبيوتر، ثم حاول مرة أخرى.
en.DeleteData=Delete your NaRa settings, favorites and collections as well?%n%nDesktop shortcuts that NaRa stored stay in Documents either way.
ar.DeleteData=هل تريد أيضًا حذف إعدادات NaRa والمفضلة والمجموعات؟%n%nتبقى اختصارات سطح المكتب التي حفظها NaRa في مجلد المستندات في كل الأحوال.

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktop}"
Name: "startup"; Description: "{cm:TaskStartup}"; Flags: unchecked; Check: IsFirstInstall

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\NaRa"; Filename: "{app}\NaRa.exe"; Comment: "{cm:LinkComment}"
Name: "{userdesktop}\NaRa"; Filename: "{app}\NaRa.exe"; Comment: "{cm:LinkComment}"; Tasks: desktopicon; Check: WantsDesktopIcon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "NaRa"; ValueData: """{app}\NaRa.exe"" --autostart"; Tasks: startup; Flags: uninsdeletevalue
; Files that share a set of apps. If the user gave them to another program, it stays that way. ForgetPacks removes all of this.
Root: HKCU; Subkey: "Software\Classes\NaRa.Pack"; ValueType: string; ValueData: "{cm:PackFile}"
Root: HKCU; Subkey: "Software\Classes\NaRa.Pack\DefaultIcon"; ValueType: string; ValueData: "{app}\NaRa.exe,0"
Root: HKCU; Subkey: "Software\Classes\NaRa.Pack\shell\open\command"; ValueType: string; ValueData: """{app}\NaRa.exe"" ""%1"""
Root: HKCU; Subkey: "Software\Classes\.narapack"; ValueType: string; ValueData: "NaRa.Pack"; Flags: createvalueifdoesntexist
Root: HKCU; Subkey: "Software\Classes\.narapack\OpenWithProgids"; ValueType: string; ValueName: "NaRa.Pack"; ValueData: ""

[UninstallDelete]
Type: filesandordirs; Name: "{app}\nexus-previous"

[Run]
Filename: "{app}\NaRa.exe"; Description: "{cm:OpenNow}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\NaRa.exe"; Parameters: "--updated"; Flags: nowait; Check: IsUpdate

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  PackKey = 'Software\Classes\NaRa.Pack';
  PackExtensionKey = 'Software\Classes\.narapack';
  ApprovedKey = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';
  CLSID_ShellLink = '{00021401-0000-0000-C000-000000000046}';

type
  { Only what is used here has its real parameters; the dummies keep the order. WScript.Shell would be shorter, but it cannot
    handle a path with letters from outside the code page of the PC, such as a desktop folder with an Arabic name. }
  IShellLinkW = interface(IUnknown)
    '{000214F9-0000-0000-C000-000000000046}'
    function GetPath(Path: String; Size: Integer; Data: Cardinal; Flags: Cardinal): HResult;
    procedure Dummy2;
    procedure Dummy3;
    procedure Dummy4;
    procedure Dummy5;
    procedure Dummy6;
    procedure Dummy7;
    procedure Dummy8;
    procedure Dummy9;
    procedure Dummy10;
    procedure Dummy11;
    procedure Dummy12;
    procedure Dummy13;
    procedure Dummy14;
    function SetIconLocation(Path: String; Icon: Integer): HResult;
    procedure Dummy16;
    procedure Dummy17;
    function SetPath(Path: String): HResult;
  end;

  IPersistFile = interface(IUnknown)
    '{0000010B-0000-0000-C000-000000000046}'
    procedure Dummy1;
    procedure Dummy2;
    function Load(Path: String; Mode: Longint): HResult;
    function Save(Path: String; Remember: BOOL): HResult;
  end;

var
  Folder: String;            { of the program, with a backslash at the end }
  OldFiles: TArrayOfString;
  IsAside, IsStopped, IsDone: Boolean;

{ After that, start-up is switched in the settings of NaRa. An upgrade that remembers the first choice would undo that. }
function IsFirstInstall(): Boolean;
begin
  Result := not RegKeyExists(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E7B1C52-3B0E-4C57-9D0B-2F0A6C1E9A41}_is1');
end;

{ NaRa updates itself by running this setup with /SILENT /UPDATE=1. }
function IsUpdate(): Boolean;
begin
  Result := ExpandConstant('{param:UPDATE|0}') = '1';
end;

{ Where a shortcut leads, as it is written in it, or nothing if it cannot be read. }
function TargetOf(Link: String): String;
var
  Shortcut: IUnknown;
  I: Integer;
begin
  Result := '';
  try
    Shortcut := CreateComObject(StringToGuid(CLSID_ShellLink));
    OleCheck(IPersistFile(Shortcut).Load(Link, 0));
    Result := StringOfChar(#0, 1024);
    OleCheck(IShellLinkW(Shortcut).GetPath(Result, 1024, 0, 4));
    I := Pos(#0, Result);
    if I > 0 then SetLength(Result, I - 1);
  except
    Result := '';
  end;
end;

{ Is this shortcut one that NEXUS made? Other programs have that name too. If it cannot be read, its name has to do. }
function IsOldShortcut(Link: String): Boolean;
var
  Target: String;
begin
  Result := FileExists(Link);
  if not Result then Exit;
  Target := TargetOf(Link);
  Result := (Target = '') or (CompareText(Target, ExpandConstant('{app}\NEXUS.exe')) = 0);
end;

{ An update must not bring back a shortcut that the user, or "Tidy desktop", took away. }
function WantsDesktopIcon(): Boolean;
begin
  Result := not IsUpdate() or FileExists(ExpandConstant('{userdesktop}\NaRa.lnk')) or IsOldShortcut(ExpandConstant('{userdesktop}\NEXUS.lnk'));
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

{ Asks it to quit, which saves the settings, and waits up to ten seconds for it. }
function StopProgram(Exe: String): Boolean;
var
  Code, I: Integer;
begin
  if IsRunning(Exe) then Exec(Exe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  I := 0;
  while IsRunning(Exe) and (I < 120) do
  begin
    Sleep(250);
    I := I + 1;
  end;
  Result := not IsRunning(Exe);
end;

function StopNaRa(): Boolean;
begin
  Result := StopProgram(ExpandConstant('{app}\NaRa.exe')) and StopProgram(ExpandConstant('{app}\NEXUS.exe'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  Folder := AddBackslash(ExpandConstant('{app}'));
  IsStopped := StopNaRa();
  if not IsStopped then Result := CustomMessage('StillRunning')
  else if not SetOldVersionAside() then
  begin
    { Now, not when the window is closed: whoever follows the advice may never close it. }
    IsAside := not BringOldVersionBack();
    Result := CustomMessage('FilesInUse');
  end;
end;

{ Uninstalling around a running copy would leave half of it behind. }
function InitializeUninstall(): Boolean;
begin
  Result := StopNaRa();
  if not Result then
    SuppressibleMsgBox(CustomMessage('StillRunning'), mbError, MB_OK, IDOK);
end;

{ What Windows knows about NEXUS now has to lead to NaRa. A block set in Task Manager stays a block. }
procedure CarryOver();
var
  Shortcut: IUnknown;
  Name, NewName, Command, Pin: String;
  Block: AnsiString;
begin
  Name := ExpandConstant('{userprograms}\NEXUS.lnk');
  if IsOldShortcut(Name) then DeleteFile(Name);
  Name := ExpandConstant('{userdesktop}\NEXUS.lnk');
  if IsOldShortcut(Name) then
  begin
    { [Icons] knows only what was ticked in the setup, not that somebody put it there later. }
    NewName := ExpandConstant('{userdesktop}\NaRa.lnk');
    try
      if IsUpdate() and not FileExists(NewName) then
        CreateShellLink(NewName, CustomMessage('LinkComment'), Folder + 'NaRa.exe', '', Folder, '', 0, SW_SHOWNORMAL);
    except
    end;
    DeleteFile(Name);
  end;

  if RegQueryStringValue(HKEY_CURRENT_USER, RunKey, 'NEXUS', Command) and (Pos(Lowercase(Folder + 'NEXUS.exe'), Lowercase(Command)) > 0) then
  begin
    if RegWriteStringValue(HKEY_CURRENT_USER, RunKey, 'NaRa', '"' + Folder + 'NaRa.exe" --autostart') then
    begin
      if RegQueryBinaryValue(HKEY_CURRENT_USER, ApprovedKey, 'NEXUS', Block) then RegWriteBinaryValue(HKEY_CURRENT_USER, ApprovedKey, 'NaRa', Block);
      RegDeleteValue(HKEY_CURRENT_USER, RunKey, 'NEXUS');
      RegDeleteValue(HKEY_CURRENT_USER, ApprovedKey, 'NEXUS');
    end;
  end;

  Pin := ExpandConstant('{userappdata}\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\NEXUS.lnk');
  if not IsOldShortcut(Pin) then Exit;
  try
    Shortcut := CreateComObject(StringToGuid(CLSID_ShellLink));
    OleCheck(IPersistFile(Shortcut).Load(Pin, 2));
    OleCheck(IShellLinkW(Shortcut).SetPath(Folder + 'NaRa.exe'));
    OleCheck(IShellLinkW(Shortcut).SetIconLocation(Folder + 'NaRa.exe', 0));
    OleCheck(IPersistFile(Shortcut).Save(Pin, True));
  except
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then Exit;
  IsDone := True;
  CarryOver();
  if not IsAside then Exit;
  { First the list: from here on the old version is no longer one to come back to. }
  DeleteFile(Folder + 'nexus-previous\nexus-files.txt');
  DelTree(Folder + 'nexus-previous', True, True, True);
end;

{ Also runs after a failure, when everything that was copied so far is gone again. }
procedure DeinitializeSetup();
var
  Code: Integer;
  Exe: String;
begin
  if IsDone then Exit;
  if IsAside then BringOldVersionBack();
  { NaRa sees by itself that it is still the old version, and says so. Also when it took too long: by now it may have quit after all. }
  Exe := Folder + 'NaRa.exe';
  if FileExists(Folder + 'NEXUS.exe') then Exe := Folder + 'NEXUS.exe';
  if IsUpdate() and (Folder <> '') and FileExists(Exe) then
    Exec(Exe, '--updated', '', SW_SHOWNORMAL, ewNoWait, Code);
end;

{ The same marks as in NexusPaths.cs. Another program called Nexus may have a settings.json as well. }
function HasData(Data: String): Boolean;
var
  Marks: Integer;
begin
  Marks := 0;
  if FileExists(Data + '\library.json') then Marks := Marks + 1;
  if FileExists(Data + '\catalog.json') then Marks := Marks + 1;
  if FileExists(Data + '\scan-cache.json') then Marks := Marks + 1;
  if FileExists(Data + '\logs\nexus.log') then Marks := Marks + 1;
  Result := Marks >= 2;
end;

{ Pack files, but only what still leads to this copy of NaRa. }
procedure ForgetPacks();
var
  Value: String;
begin
  if not RegQueryStringValue(HKEY_CURRENT_USER, PackKey + '\shell\open\command', '', Value) then Exit;
  if Pos(Lowercase(ExpandConstant('{app}\NaRa.exe')), Lowercase(Value)) = 0 then Exit;
  RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, PackKey);
  RegDeleteValue(HKEY_CURRENT_USER, PackExtensionKey + '\OpenWithProgids', 'NaRa.Pack');
  RegDeleteKeyIfEmpty(HKEY_CURRENT_USER, PackExtensionKey + '\OpenWithProgids');
  if RegQueryStringValue(HKEY_CURRENT_USER, PackExtensionKey, '', Value) and (Value = 'NaRa.Pack') then
    RegDeleteValue(HKEY_CURRENT_USER, PackExtensionKey, '');
  RegDeleteKeyIfEmpty(HKEY_CURRENT_USER, PackExtensionKey);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data, Before: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    RegDeleteValue(HKEY_CURRENT_USER, RunKey, 'NaRa');
    { Or a "no" from the Task Manager would still count for the next installation. }
    RegDeleteValue(HKEY_CURRENT_USER, ApprovedKey, 'NaRa');
    ForgetPacks();
  end;
  if CurUninstallStep <> usPostUninstall then Exit;
  { Whoever had NEXUS still has the folder with that name, see NexusPaths.cs. }
  Data := ExpandConstant('{localappdata}\NaRa');
  Before := ExpandConstant('{localappdata}\NEXUS');
  if HasData(Data) then DelTree(Data + '\updates', True, True, True);
  if HasData(Before) then DelTree(Before + '\updates', True, True, True);
  if UninstallSilent() then Exit;
  if not HasData(Data) and not HasData(Before) then Exit;
  if MsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) <> IDYES then Exit;
  if HasData(Data) then DelTree(Data, True, True, True);
  if HasData(Before) then DelTree(Before, True, True, True);
end;
