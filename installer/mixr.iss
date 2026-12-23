; Setup program for mixr, built with Inno Setup 6.7 by scripts/build-installer.ps1.
;
; One path replaces the program files, whether a person runs the wizard or the app starts it as
;   mixr-setup-<version>.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /update=tray
; The app never copies files over itself. Setup stops mixr through the event Local\mixr-quit.
; While that event is set, every mixr process leaves at once, so nothing holds mixr.exe open.
; Whoever sets the event also resets it, on every path out of setup and uninstall.
;
; The program lives in {app}\bin. Setup unpacks into {app}\next and swaps the two folders when everything
; is there, so a run that breaks off halfway leaves the old version whole.

#ifndef AppVersion
  #error Pass the version: ISCC /DAppVersion=0.1.42
#endif
#ifndef PublishDir
  #error Pass the folder with the published app: ISCC /DPublishDir=C:\path\to\publish
#endif
#ifndef FileCount
  #error Pass the number of files in that folder: ISCC /DFileCount=300
#endif

; Setup and uninstall share the quit event, so only one of them may run.
#define MaintenanceMutex "mixr-setup"

[Setup]
; The braces of a GUID are doubled: the compiler reads {{ as a literal {.
AppId={{EC32169C-0B91-42B9-B1F9-7CA5154FE8EA}
AppName=mixr
AppVersion={#AppVersion}
AppVerName=mixr {#AppVersion}
AppPublisher=Safturento
AppPublisherURL=https://github.com/Safturento/mixr
VersionInfoVersion={#AppVersion}.0
VersionInfoDescription=mixr setup
; Per user: no administrator rights, nothing outside the user's own folders and registry.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\mixr
; A hand-copied install in that folder is taken over, so the folder existing is no reason to warn.
DirExistsWarning=no
DisableProgramGroupPage=yes
MinVersion=10.0.22000
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern dynamic
DisableWelcomePage=no
WizardImageFile=wizard-light.png
WizardImageFileDynamicDark=wizard-dark.png
WizardSmallImageFile=wizard-small.png
WizardSmallImageFileDynamicDark=wizard-small.png
SetupIconFile=..\src\Mixr.App\mixr.ico
UninstallDisplayIcon={app}\bin\mixr.exe
UninstallDisplayName=mixr
; The quit event does what Restart Manager would do, and it also tells mixr to put apps back.
CloseApplications=no
AllowCancelDuringInstall=no
RestartApplications=no
; The task starts from the Run value, not from what the last wizard run chose.
UsePreviousTasks=no
SetupMutex={#MaintenanceMutex}
OutputBaseFilename=mixr-setup
Compression=lzma2/max
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WinVersionTooLowError=mixr needs Windows 11.
WelcomeLabel2=This installs [name/ver] for your Windows account. It does not need administrator rights.%n%nIf mixr is running, setup stops it. Your apps then play where they normally do until mixr starts again.
WizardSelectTasks=Startup
SelectTasksDesc=Should mixr start when you sign in to Windows?
SelectTasksLabel2=mixr would start in the system tray, without opening its window. You can change this later in its Settings.
FinishedLabel=[name] is installed. It updates itself when its window is closed and no route is playing.

[Tasks]
Name: "autostart"; Description: "Start mixr with Windows"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}\next"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\mixr"; Filename: "{app}\bin\mixr.exe"

[InstallDelete]
; Left by a run that broke off.
Type: filesandordirs; Name: "{app}\next"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\bin"
Type: filesandordirs; Name: "{app}\next"
Type: filesandordirs; Name: "{app}\previous"
Type: dirifempty; Name: "{app}"

[Run]
; An update starts mixr itself (see CurStepChanged), and it is silent, so this is for the wizard only.
Filename: "{app}\bin\mixr.exe"; Description: "Start mixr"; Flags: nowait postinstall skipifsilent

[Code]
const
  QuitEventName = 'Local\mixr-quit';
  RunningEventName = 'Local\mixr-show';
  Synchronize = $00100000;
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  AutostartValue = 'mixr';
  RecoveryValue = 'mixr recovery';
  StopTimeoutMs = 60000;
  RetryMs = 250;
  MoveTries = 60;
  FolderInUse = 'This folder has other files in it. Choose an empty folder for mixr.';
  StopStillRunning = 'mixr is still running. Quit mixr from its tray icon, then try again.';

function CreateEventW(Attributes: THandle; ManualReset, InitialState: Integer; Name: String): THandle;
  external 'CreateEventW@kernel32.dll stdcall';
function OpenEventW(Access: Cardinal; Inherit: Integer; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Handle: THandle): Integer;
  external 'SetEvent@kernel32.dll stdcall';
function ResetEvent(Handle: THandle): Integer;
  external 'ResetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Integer;
  external 'CloseHandle@kernel32.dll stdcall';

var
  QuitHandle: THandle;
  UpdateMode: String;      { 'tray', 'window' or '' when a person runs the wizard }
  Updating: Boolean;
  MixrWasRunning: Boolean; { the app, not only its guard, ran before setup asked it to quit }
  QuitAsked: Boolean;
  MixrStopped: Boolean;    { no mixr process holds its file any more }
  InstallDone: Boolean;
  RemovalStarted: Boolean;
  Reinstall: Boolean;
  TasksPreset: Boolean;

function MixrExe: String;
begin
  Result := ExpandConstant('{app}\bin\mixr.exe');
end;

{ scripts/install.sh used to copy mixr straight into this folder. }
function OldMixrExe: String;
begin
  Result := ExpandConstant('{app}\mixr.exe');
end;

{ The app keeps this event for as long as it runs. The guard does not have it. }
function IsAppRunning: Boolean;
var
  Handle: THandle;
begin
  Handle := OpenEventW(Synchronize, 0, RunningEventName);
  Result := Handle <> 0;
  if Result then
    CloseHandle(Handle);
end;

{ A running exe cannot be opened for writing. Appending nothing leaves the file as it is. }
function IsLocked(const Path: String): Boolean;
begin
  Result := FileExists(Path) and not SaveStringToFile(Path, '', True);
end;

procedure SetQuitEvent;
begin
  if QuitHandle = 0 then
    QuitHandle := CreateEventW(0, 1, 0, QuitEventName);
  if QuitHandle <> 0 then
    SetEvent(QuitHandle)
  else
    Log('The quit event could not be created.');
end;

{ Reset before closing: another mixr process may keep the event alive, and it must not stay set. }
procedure ClearQuitEvent;
begin
  if QuitHandle <> 0 then
  begin
    ResetEvent(QuitHandle);
    CloseHandle(QuitHandle);
    QuitHandle := 0;
    Log('The quit event is reset.');
  end;
end;

{ An old copy knows no event and stays locked. Then nothing is changed and the event is reset. }
function StopMixr: Boolean;
var
  Waited: Integer;
begin
  MixrWasRunning := IsAppRunning;
  QuitAsked := True;
  SetQuitEvent;
  Waited := 0;
  while (IsLocked(MixrExe) or IsLocked(OldMixrExe)) and (Waited < StopTimeoutMs) do
  begin
    Sleep(RetryMs);
    Waited := Waited + RetryMs;
  end;
  Result := not (IsLocked(MixrExe) or IsLocked(OldMixrExe));
  if Result then
    MixrStopped := True
  else
  begin
    Log('mixr.exe is still locked.');
    ClearQuitEvent;
  end;
end;

procedure StartMixr(const Parameters: String; const ShowCmd: Integer);
var
  ResultCode: Integer;
begin
  if not Exec(MixrExe, Parameters, ExpandConstant('{app}'), ShowCmd, ewNoWait, ResultCode) then
    Log('mixr.exe could not be started: ' + SysErrorMessage(ResultCode));
end;

function InitializeSetup: Boolean;
begin
  UpdateMode := ExpandConstant('{param:update|}');
  Updating := UpdateMode <> '';
  Result := True;
end;

function HasMixr(const Folder: String): Boolean;
begin
  Result := FileExists(AddBackslash(Folder) + 'bin\mixr.exe') or FileExists(AddBackslash(Folder) + 'mixr.exe');
end;

{ A first install starts checked. A reinstall follows the Run value, which the app's Settings own.
  Setup fills the list of tasks when it shows the page, so an earlier choice would be lost. }
procedure PresetAutostart;
begin
  if TasksPreset then
    Exit;
  TasksPreset := True;
  if HasMixr(WizardDirValue) and not RegValueExists(HKCU, RunKey, AutostartValue) then
    WizardSelectTasks('!autostart');
end;

{ Setup deletes and replaces whole folders in here, so it must not be a folder with somebody else's files. }
function IsFolderForMixr(const Folder: String): Boolean;
var
  Found: TFindRec;
  Path: String;
begin
  Path := AddBackslash(Folder);
  Result := FileExists(Path + 'bin\mixr.exe') or FileExists(Path + 'previous\mixr.exe') or FileExists(Path + 'mixr.exe');
  if Result or not FindFirst(Path + '*', Found) then
  begin
    Result := True;
    Exit;
  end;
  Result := True;
  try
    repeat
      { A run that broke off can leave only "next" and the uninstaller. }
      if (Found.Name <> '.') and (Found.Name <> '..') and (Found.Name <> 'next') and (Pos('unins', Found.Name) = 0) then
        Result := False;
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

{ A silent run also "clicks" Next. It gets its answer from PrepareToInstall, without a message box. }
function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := WizardSilent or (CurPageID <> wpSelectDir) or IsFolderForMixr(WizardDirValue);
  if not Result then
    MsgBox(FolderInUse, mbError, MB_OK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  Reinstall := HasMixr(ExpandConstant('{app}'));
  if not IsFolderForMixr(ExpandConstant('{app}')) then
    Result := FolderInUse
  else if not StopMixr then
    Result := StopStillRunning;
end;

{ Programs that scan or show a folder can hold it for a moment. }
function MoveFolder(const Source, Target: String): Boolean;
var
  Tries: Integer;
begin
  Result := RenameFile(Source, Target);
  Tries := 1;
  while (not Result) and (Tries < MoveTries) do
  begin
    Sleep(RetryMs);
    Result := RenameFile(Source, Target);
    Tries := Tries + 1;
  end;
end;

function CountFiles(const Folder: String): Integer;
var
  Found: TFindRec;
begin
  Result := 0;
  if not FindFirst(Folder + '\*', Found) then
    Exit;
  try
    repeat
      if Found.Attributes and FILE_ATTRIBUTE_DIRECTORY = 0 then
        Result := Result + 1
      else if (Found.Name <> '.') and (Found.Name <> '..') then
        Result := Result + CountFiles(Folder + '\' + Found.Name);
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

{ Puts the unpacked version in place. When that fails, the old one is back where it was. }
function SwapIn: Boolean;
var
  Bin, Next, Previous: String;
begin
  Bin := ExpandConstant('{app}\bin');
  Next := ExpandConstant('{app}\next');
  Previous := ExpandConstant('{app}\previous');
  { A person can choose to skip a file that Windows refuses to write. }
  Result := CountFiles(Next) = {#FileCount};
  if not Result then
  begin
    Log('Files are missing from the unpacked version.');
    Exit;
  end;
  { An earlier swap broke off between its two moves. }
  if DirExists(Previous) and not DirExists(Bin) then
    MoveFolder(Previous, Bin);
  DelTree(Previous, True, True, True);
  Result := (not DirExists(Bin)) or MoveFolder(Bin, Previous);
  if Result then
  begin
    Result := MoveFolder(Next, Bin);
    if not Result and DirExists(Previous) then
      MoveFolder(Previous, Bin);
  end;
  if Result then
    DelTree(Previous, True, True, True);
end;

procedure RemoveOldCopy;
var
  App: String;
begin
  if not FileExists(OldMixrExe) then
    Exit;
  App := ExpandConstant('{app}\');
  DelTree(App + 'ui', True, True, True);
  DelTree(App + 'runtimes', True, True, True);
  DelTree(App + 'mixr.*', False, True, False);
  DelTree(App + '*.dll', False, True, False);
  DelTree(App + '*.pdb', False, True, False);
  DelTree(App + '*.xml', False, True, False);
end;

{ Nobody saw the checkbox in a silent reinstall, so the value stays as it was. Its folder can have changed. }
procedure WriteAutostart;
var
  Wanted: Boolean;
begin
  if WizardSilent and Reinstall then
    Wanted := RegValueExists(HKCU, RunKey, AutostartValue)
  else
    Wanted := WizardIsTaskSelected('autostart');
  if Wanted then
    RegWriteStringValue(HKCU, RunKey, AutostartValue, '"' + MixrExe + '" --tray')
  else
    RegDeleteValue(HKCU, RunKey, AutostartValue);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    InstallDone := SwapIn;
    if not InstallDone then
    begin
      Log('The new version could not be moved into place.');
      Exit;
    end;
    RemoveOldCopy;
    if not Updating then
      WriteAutostart;
    if RegValueExists(HKCU, RunKey, RecoveryValue) then
      RegWriteStringValue(HKCU, RunKey, RecoveryValue, '"' + MixrExe + '" --guard');
    ClearQuitEvent;
    { The guard leaves at once when nothing is parked. Otherwise it puts apps back when they open. }
    StartMixr('--guard', SW_HIDE);
    if Updating then
    begin
      if UpdateMode = 'window' then
        StartMixr('', SW_SHOWNORMAL)
      else
        StartMixr('--tray', SW_SHOWNORMAL);
    end;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectTasks then
    PresetAutostart;
  if (CurPageID = wpFinished) and not InstallDone then
  begin
    WizardForm.FinishedHeadingLabel.Caption := 'mixr was not installed';
    WizardForm.FinishedLabel.Caption := 'Some files could not be written, or another program is using the mixr folder. Run this setup again. A version that was installed before still works.';
    WizardForm.RunList.Visible := False;
    if WizardForm.RunList.Items.Count > 0 then
      WizardForm.RunList.Checked[0] := False;
  end;
end;

function GetCustomSetupExitCode: Integer;
begin
  if InstallDone then
    Result := 0
  else
    Result := 1;
end;

{ Every way out of setup comes through here, so this is where a failed or cancelled run is put right. }
procedure DeinitializeSetup;
begin
  ClearQuitEvent;
  { An update starts mixr even when mixr.exe stayed locked: mixr may have quit while its guard hung on. }
  if (not InstallDone) and ((Updating and QuitAsked) or (MixrStopped and MixrWasRunning)) then
  begin
    Log('Setup did not finish. mixr is started again.');
    if UpdateMode = 'window' then
      StartMixr('', SW_SHOWNORMAL)
    else
      StartMixr('--tray', SW_SHOWNORMAL);
  end
  else if (not InstallDone) and MixrStopped then
    { Only the guard ran, or nothing. It still has to put back apps that were closed. }
    StartMixr('--guard', SW_HIDE);
end;

{ ---- Uninstall ---- }

function ParkedFile: String;
begin
  Result := ExpandConstant('{localappdata}\mixr\parked.json');
end;

function SkipSpaces(const S: String; Start: Integer): Integer;
begin
  Result := Start;
  while (Result <= Length(S)) and ((S[Result] = ' ') or (S[Result] = #9) or (S[Result] = #10) or (S[Result] = #13)) do
    Result := Result + 1;
end;

{ Anything but a missing file or an empty list counts as entries, also a file that cannot be read.
  mixr renames a damaged journal to .bad, and nobody knows what was in it. }
function JournalIsEmpty: Boolean;
var
  Raw: AnsiString;
begin
  Result := False;
  if FileExists(ParkedFile + '.bad') then
    Exit;
  Result := not FileExists(ParkedFile);
  if not Result and LoadStringFromFile(ParkedFile, Raw) then
    Result := Trim(String(Raw)) = '[]';
end;

{ The apps in the journal, one per line and indented. }
function ParkedAppNames: String;
var
  Raw: AnsiString;
  Json, Name: String;
  I: Integer;
begin
  Result := '';
  if not LoadStringFromFile(ParkedFile, Raw) then
    Exit;
  Json := String(Raw);
  while True do
  begin
    I := Pos('"app"', Json);
    if I = 0 then
      Break;
    Json := Copy(Json, I + 5, Length(Json));
    I := SkipSpaces(Json, 1);
    if (I <= Length(Json)) and (Json[I] = ':') then
    begin
      I := SkipSpaces(Json, I + 1);
      if (I <= Length(Json)) and (Json[I] = '"') then
      begin
        Name := '';
        I := I + 1;
        while (I <= Length(Json)) and (Json[I] <> '"') do
        begin
          if (Json[I] = '\') and (I < Length(Json)) then
            I := I + 1;
          Name := Name + Json[I];
          I := I + 1;
        end;
        if (Name <> '') and (Pos('  ' + Name + #13#10, Result) = 0) then
          Result := Result + '  ' + Name + #13#10;
      end;
    end;
  end;
end;

function InitializeUninstall: Boolean;
var
  Names, Question: String;
  Answer: Integer;
begin
  Result := False;
  if CheckForMutexes('{#MaintenanceMutex}') then
  begin
    SuppressibleMsgBox('mixr setup is running. Wait until it is done, then try again.', mbError, MB_OK, IDOK);
    Exit;
  end;
  CreateMutex('{#MaintenanceMutex}');

  { Quitting puts back the apps that are open. }
  if not StopMixr then
  begin
    SuppressibleMsgBox(StopStillRunning, mbError, MB_OK, IDOK);
    Exit;
  end;

  Result := JournalIsEmpty;
  if Result then
    Exit;

  Names := ParkedAppNames;
  if Names = '' then
    Names := '  (mixr could not read which)' + #13#10;
  Question :=
    'These apps are closed, and Windows still sends their sound to the quiet device:' + #13#10#13#10 +
    Names + #13#10 +
    'mixr can only put them back while they are open. If you remove mixr now, they stay silent ' +
    'until you choose another output for them in the Windows sound settings.' + #13#10#13#10 +
    'Remove mixr anyway? Choose No to keep mixr. It then puts each app back when you open it.';
  if UninstallSilent then
    Answer := IDNO
  else
    Answer := MsgBox(Question, mbConfirmation, MB_YESNO or MB_DEFBUTTON2);

  Result := Answer = IDYES;
  if not Result then
    Log('Uninstall stopped: the journal still has entries.');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  if CurUninstallStep = usUninstall then
    RemovalStarted := True;
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, RunKey, AutostartValue);
    RegDeleteValue(HKCU, RunKey, RecoveryValue);
    { config.json stays. The journal stays too when it still has entries, so a later install can use it. }
    Data := ExpandConstant('{localappdata}\mixr');
    DelTree(Data + '\webview', True, True, True);
    DelTree(Data + '\updates', True, True, True);
    DeleteFile(Data + '\mixr.log');
    DeleteFile(Data + '\mixr.log.old');
    DeleteFile(Data + '\update.log');
    DeleteFile(Data + '\engine.lock');
    if JournalIsEmpty then
    begin
      DeleteFile(Data + '\parked.json');
      DeleteFile(Data + '\parked.json.new');
    end;
    RemoveDir(Data);
  end;
end;

{ Windows asks "are you sure" after InitializeUninstall, so mixr is already stopped when the person says no. }
procedure DeinitializeUninstall;
begin
  ClearQuitEvent;
  if QuitAsked and not RemovalStarted then
  begin
    if MixrStopped and MixrWasRunning then
      StartMixr('--tray', SW_SHOWNORMAL)
    else
      StartMixr('--guard', SW_HIDE);
  end;
end;
