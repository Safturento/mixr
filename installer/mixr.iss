; Setup program for mixr, built with Inno Setup 6.7 by scripts/build-installer.ps1.
;
; One path replaces the program files, whether a person runs the wizard or the app starts it as
;   mixr-setup-<version>.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /update=tray
; The app never copies files over itself. Setup stops mixr through the event Local\mixr-quit.
; While that event is set, every mixr process leaves at once, so nothing holds mixr.exe open.
; Whoever sets the event also resets it, on every path out of setup and uninstall.

#ifndef AppVersion
  #error Pass the version: ISCC /DAppVersion=0.1.42
#endif
#ifndef PublishDir
  #error Pass the folder with the published app: ISCC /DPublishDir=C:\path\to\publish
#endif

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
SetupIconFile=..\src\Mixr.App\mixr.ico
UninstallDisplayIcon={app}\mixr.exe
UninstallDisplayName=mixr
; The quit event does what Restart Manager would do, and it also tells mixr to put apps back.
CloseApplications=no
RestartApplications=no
; The task starts from the Run value, not from what the last wizard run chose.
UsePreviousTasks=no
SetupMutex=mixr-setup
OutputBaseFilename=mixr-setup
Compression=lzma2/max
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WinVersionTooLowError=mixr needs Windows 11.

[Tasks]
Name: "autostart"; Description: "Start mixr with Windows"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\mixr"; Filename: "{app}\mixr.exe"

[InstallDelete]
; Files of an older copy that this version no longer ships. They only go from a folder that holds mixr.
Type: filesandordirs; Name: "{app}\ui"; Check: IsMixrFolder
Type: filesandordirs; Name: "{app}\runtimes"; Check: IsMixrFolder
Type: files; Name: "{app}\*.dll"; Check: IsMixrFolder
Type: files; Name: "{app}\*.pdb"; Check: IsMixrFolder
Type: files; Name: "{app}\*.json"; Check: IsMixrFolder

[UninstallDelete]
Type: filesandordirs; Name: "{app}\ui"
Type: dirifempty; Name: "{app}"

[Run]
; An update starts mixr itself (see CurStepChanged), and it is silent, so this is for the wizard only.
Filename: "{app}\mixr.exe"; Description: "Start mixr"; Flags: nowait postinstall skipifsilent

[Code]
const
  QuitEventName = 'Local\mixr-quit';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  AutostartValue = 'mixr';
  RecoveryValue = 'mixr recovery';
  StopTimeoutMs = 30000;
  StopStillRunning = 'mixr is still running. Quit mixr from its tray icon, then try again.';

function CreateEventW(Attributes: THandle; ManualReset, InitialState: Integer; Name: String): THandle;
  external 'CreateEventW@kernel32.dll stdcall';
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
  MixrWasRunning: Boolean; { mixr.exe was open when setup first looked }
  QuitAsked: Boolean;
  MixrStopped: Boolean;    { setup told mixr to quit and mixr.exe was released }
  InstallDone: Boolean;

function IsMixrFolder: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\mixr.exe'));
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
function StopMixr(const ExePath: String): Boolean;
var
  Waited: Integer;
begin
  MixrWasRunning := IsLocked(ExePath);
  QuitAsked := True;
  SetQuitEvent;
  Waited := 0;
  while IsLocked(ExePath) and (Waited < StopTimeoutMs) do
  begin
    Sleep(250);
    Waited := Waited + 250;
  end;
  Result := not IsLocked(ExePath);
  if Result then
    MixrStopped := True
  else
  begin
    Log('mixr.exe is still locked after 30 s.');
    ClearQuitEvent;
  end;
end;

procedure StartMixr(const Parameters: String; const ShowCmd: Integer);
var
  ResultCode: Integer;
begin
  if not Exec(ExpandConstant('{app}\mixr.exe'), Parameters, ExpandConstant('{app}'), ShowCmd, ewNoWait, ResultCode) then
    Log('mixr.exe could not be started: ' + SysErrorMessage(ResultCode));
end;

function InitializeSetup: Boolean;
begin
  UpdateMode := ExpandConstant('{param:update|}');
  Updating := UpdateMode <> '';
  Result := True;
end;

{ A first install starts checked. A reinstall follows the Run value, which the app's Settings own. }
procedure InitializeWizard;
begin
  if FileExists(AddBackslash(WizardDirValue) + 'mixr.exe') then
  begin
    if RegValueExists(HKCU, RunKey, AutostartValue) then
      WizardSelectTasks('autostart')
    else
      WizardSelectTasks('!autostart');
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not StopMixr(ExpandConstant('{app}\mixr.exe')) then
    Result := StopStillRunning;
end;

procedure WriteAutostart;
begin
  if WizardIsTaskSelected('autostart') then
    RegWriteStringValue(HKCU, RunKey, AutostartValue, '"' + ExpandConstant('{app}\mixr.exe') + '" --tray')
  else
    RegDeleteValue(HKCU, RunKey, AutostartValue);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    InstallDone := True;
    if not Updating then
      WriteAutostart;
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
  end;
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

{ The apps in the journal, one per line and indented. Empty when the journal has no entries. }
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
  Result := True;
  { Quitting puts back the apps that are open. }
  if not StopMixr(ExpandConstant('{app}\mixr.exe')) then
  begin
    SuppressibleMsgBox(StopStillRunning, mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;

  Names := ParkedAppNames;
  if Names = '' then
    Exit;

  Question :=
    'These apps are closed, and Windows still sends their sound to a silent device:' + #13#10#13#10 +
    Names + #13#10 +
    'mixr can only put them back while they are open. If you remove mixr now, they stay silent ' +
    'until you choose another output for them in the Windows sound settings.' + #13#10#13#10 +
    'Remove mixr anyway? Choose No to stop. mixr then keeps watching and puts each app back when you open it.';
  if UninstallSilent then
    Answer := IDNO
  else
    Answer := MsgBox(Question, mbConfirmation, MB_YESNO or MB_DEFBUTTON2);

  if Answer <> IDYES then
  begin
    Log('Uninstall stopped: the journal still has entries.');
    ClearQuitEvent;
    StartMixr('--guard', SW_HIDE);
    Result := False;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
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
    if ParkedAppNames = '' then
    begin
      DeleteFile(Data + '\parked.json');
      DeleteFile(Data + '\parked.json.new');
      DeleteFile(Data + '\parked.json.bad');
    end;
    RemoveDir(Data);
  end;
end;

procedure DeinitializeUninstall;
begin
  ClearQuitEvent;
end;
