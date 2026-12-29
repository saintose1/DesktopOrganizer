; Per-user installer (no administrator rights). Built by scripts/publish.ps1 or CI:
;   ISCC.exe /DAppVersion=0.2.0 /DSourceDir=artifacts\publish\DesktopOrganizer installer\DesktopOrganizer.iss
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\publish\DesktopOrganizer"
#endif

#define HookName "DesktopOrganizer.ShellHook." + GetSHA256OfFile(SourceDir + "\DesktopOrganizer.ShellHook.dll") + ".dll"

[Setup]
AppId={{6E0A3C55-2B5D-4D2E-9F1B-8C4A7E1D2F90}
AppName=DesktopOrganizer
AppVersion={#AppVersion}
AppPublisher=saintose1
AppPublisherURL=https://github.com/saintose1/DesktopOrganizer
DefaultDirName={localappdata}\Programs\DesktopOrganizer
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputBaseFilename=DesktopOrganizer-{#AppVersion}-setup
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\src\DesktopOrganizer.App\Assets\Branding\application.ico
UninstallDisplayIcon={app}\DesktopOrganizer.App.exe
LicenseFile=..\LICENSE
; Do not inherit the v0.7 unconditional Run deletion or the unchecked UninstallRun.
UninstallLogMode=overwrite
CloseApplications=no
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
english.Busy=Exit DesktopOrganizer from the tray, then retry. Another session or maintenance task may be active.
russian.Busy=Закройте DesktopOrganizer через меню трея и повторите попытку. Возможно, активен другой сеанс или установщик.
english.Incomplete=Desktop recovery is incomplete. Keep the current installation and recovery journals. Check the desktop and try again.
russian.Incomplete=Восстановление не завершено. Сохраните текущую установку и журналы восстановления. Проверьте рабочий стол и повторите попытку.
english.NoExplorer=The Explorer desktop is unavailable. Try again after signing in.
russian.NoExplorer=Рабочий стол Проводника недоступен. Повторите попытку после входа в систему.
english.Retry=The desktop changed or did not respond. Please retry.
russian.Retry=Рабочий стол изменился или не отвечает. Повторите попытку.
english.Mapped=ShellHook is still in use. Sign out of Windows and back in, then retry.
russian.Mapped=ShellHook ещё используется. Выйдите из Windows, войдите снова и повторите попытку.
english.PackageError=Package verification failed. Run Setup again.
russian.PackageError=Не удалось проверить комплект файлов. Повторите установку.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "DesktopOrganizer.ShellHook.dll,DesktopOrganizer.App.exe"; Flags: recursesubdirs ignoreversion; BeforeInstall: SavePrevious
Source: "{#SourceDir}\DesktopOrganizer.ShellHook.dll"; DestDir: "{app}"; DestName: "{#HookName}"; Check: NeedHook; Flags: ignoreversion uninsneveruninstall; BeforeInstall: SavePrevious
Source: "{#SourceDir}\DesktopOrganizer.App.exe"; DestDir: "{app}"; Flags: ignoreversion; BeforeInstall: SavePrevious; AfterInstall: VerifyPackage

[Icons]
Name: "{userprograms}\DesktopOrganizer"; Filename: "{app}\DesktopOrganizer.App.exe"
Name: "{userdesktop}\DesktopOrganizer"; Filename: "{app}\DesktopOrganizer.App.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\DesktopOrganizer.App.exe"; Description: "{cm:LaunchProgram,DesktopOrganizer}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\DesktopOrganizer.App.exe"; Flags: nowait postinstall; Check: ShouldRelaunchAfterUpdate

[Code]
const
  GateName = 'Local\DesktopOrganizer.Maintenance';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  AppExe = 'DesktopOrganizer.App.exe';
  HookPrefix = 'DesktopOrganizer.ShellHook.';

var
  Gate: THandle;
  Staged, Installing, Committed: Boolean;
  Previous: TStringList;

function AcquireGate(Attributes: Integer; Owner: Boolean; Name: String): THandle;
  external 'CreateMutexW@kernel32.dll stdcall';
function ReleaseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';
function OpenProcess(DesiredAccess: DWORD; InheritHandle: Boolean; ProcessId: DWORD): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: DWORD): DWORD;
  external 'WaitForSingleObject@kernel32.dll stdcall';

procedure LeaveMaintenance;
begin
  if Gate <> 0 then ReleaseHandle(Gate);
  Gate := 0;
end;

function Prepare(const Folder: String): String;
var
  Code: Integer;
begin
  Result := CustomMessage('Busy');
  Gate := AcquireGate(0, False, GateName);
  if Gate = 0 then Exit;
  if DLLGetLastError = 183 then begin
    LeaveMaintenance;
    Exit;
  end;
  if not Exec(AddBackslash(Folder) + AppExe, '--PrepareForMaintenance=true --Quiet=true',
      Folder, SW_HIDE, ewWaitUntilTerminated, Code) then Code := -1;
  Log(Format('Desktop maintenance result %d', [Code]));
  case Code of
    10: Result := '';
    1: Result := CustomMessage('Incomplete');
    2: Result := CustomMessage('Busy');
    3: Result := CustomMessage('NoExplorer');
    4: Result := CustomMessage('Retry');
    else Result := CustomMessage('PackageError');
  end;
  if Result <> '' then LeaveMaintenance;
end;

function StageDir: String;
begin
  { ExtractTemporaryFiles leaves destination constants literal under the temporary directory. }
  Result := ExpandConstant('{tmp}\') + '{app}\';
end;

function Available(const Path: String): Boolean;
var
  Stream: TFileStream;
begin
  Result := True;
  if not FileExists(Path) then Exit;
  try
    Stream := TFileStream.Create(Path, fmOpenWrite or fmShareExclusive);
    Stream.Free;
  except
    Result := False;
  end;
end;

function ShouldRelaunchAfterUpdate: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:RELAUNCH|0}') = '1');
end;

procedure WaitForUpdatingProcess;
var
  Pid, Attempt: Integer;
  ProcessHandle: THandle;
begin
  Pid := StrToIntDef(ExpandConstant('{param:WAITPID|0}'), 0);
  if Pid > 0 then begin
    ProcessHandle := OpenProcess($00100000, False, Pid);
    if ProcessHandle <> 0 then begin
      try
        WaitForSingleObject(ProcessHandle, 15000);
      finally
        ReleaseHandle(ProcessHandle);
      end;
    end;
    for Attempt := 1 to 25 do begin
      if Available(ExpandConstant('{app}\') + AppExe) then Break;
      Sleep(200);
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  LeaveMaintenance;
  WaitForUpdatingProcess;
  { Older installations have no gate. Detect an active image before recovery. }
  if not Available(ExpandConstant('{app}\') + AppExe) then begin
    Result := CustomMessage('Busy');
    Exit;
  end;
  if not Staged then begin
    ExtractTemporaryFiles('{app}\*');
    Staged := True;
  end;
  Result := Prepare(StageDir);
end;

function NeedHook: Boolean;
var
  Path: String;
begin
  Path := ExpandConstant('{app}\{#HookName}');
  Result := not FileExists(Path) or
    (CompareText(GetSHA256OfFile(Path), '{#GetSHA256OfFile(SourceDir + "\DesktopOrganizer.ShellHook.dll")}') <> 0);
end;

procedure SavePrevious;
var
  Path, CopyPath: String;
begin
  Path := ExpandConstant(CurrentFilename);
  if Previous.IndexOf(Path) >= 0 then Exit;
  CopyPath := ExpandConstant('{tmp}\old-') + IntToStr(Previous.Count);
  if FileExists(Path) and not CopyFile(Path, CopyPath, False) then
    RaiseException(CustomMessage('Busy'));
  Previous.Add(Path);
end;

procedure VerifyPackage;
var
  Index: Integer;
  Path, Source: String;
begin
  for Index := 0 to Previous.Count - 1 do begin
    Path := Previous[Index];
    Source := StageDir + Copy(Path, Length(ExpandConstant('{app}\')) + 1, MaxInt);
    if not FileExists(Path) or (GetSHA256OfFile(Path) <> GetSHA256OfFile(Source)) then
      RaiseException(CustomMessage('PackageError'));
  end;
  if NeedHook then RaiseException(CustomMessage('PackageError'));
end;

{ Only retire content-addressed modules whose names still match their contents. }
function RetireHooks(ProbeOnly: Boolean): Boolean;
var
  Entry: TFindRec;
  Path, Hash: String;
begin
  Result := True;
  if FindFirst(ExpandConstant('{app}\') + HookPrefix + '*.dll', Entry) then try
    repeat
      Path := ExpandConstant('{app}\') + Entry.Name;
      if (Length(Entry.Name) = Length(HookPrefix) + 68) and
         (ProbeOnly or IsUninstaller or (CompareText(Entry.Name, '{#HookName}') <> 0)) then begin
        try
          Hash := GetSHA256OfFile(Path);
          if CompareText(Entry.Name, HookPrefix + Hash + '.dll') = 0 then begin
            if ProbeOnly then begin
              if not Available(Path) then Result := False;
            end else if not DeleteFile(Path) then Result := False;
          end;
        except
          Result := False;
        end;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
  if not Result then Log('ShellHook cleanup deferred until next maintenance');
end;

procedure CurStepChanged(Step: TSetupStep);
begin
  if Step = ssInstall then begin
    Previous := TStringList.Create;
    Installing := True;
  end;
  if Step = ssPostInstall then begin
    VerifyPackage;
    Committed := True;
    RetireHooks(False);
    LeaveMaintenance;
  end;
end;

procedure DeinitializeSetup;
var
  Index: Integer;
  Path, CopyPath: String;
begin
  if Installing and not Committed then begin
    for Index := Previous.Count - 1 downto 0 do begin
      Path := Previous[Index];
      CopyPath := ExpandConstant('{tmp}\old-') + IntToStr(Index);
      if FileExists(CopyPath) then begin
        if not CopyFile(CopyPath, Path, False) then begin
          Log('Could not restore a previous package file');
          if not CopyFile(CopyPath, Path + '.previous', True) then Log('Could not retain rollback copy');
        end;
      end else if FileExists(Path) then begin
        CopyPath := StageDir + Copy(Path, Length(ExpandConstant('{app}\')) + 1, MaxInt);
        try
          if FileExists(CopyPath) and (GetSHA256OfFile(CopyPath) = GetSHA256OfFile(Path)) then DeleteFile(Path);
        except
          Log('Retaining an unverifiable file during rollback');
        end;
      end;
    end;
  end;
  if Installing then Previous.Free;
  LeaveMaintenance;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Failure, Current, Expected: String;
begin
  if Step = usUninstall then begin
    if not Available(ExpandConstant('{app}\') + AppExe) then Failure := CustomMessage('Busy')
    else Failure := Prepare(ExpandConstant('{app}'));
    if (Failure = '') and not RetireHooks(True) then Failure := CustomMessage('Mapped');
    if Failure <> '' then begin
      Log(Failure);
      if not UninstallSilent then MsgBox(Failure, mbError, MB_OK);
      Abort;
    end;
    { A repeat install may have reused an identical DLL without a new log entry. }
    RetireHooks(False);
  end;
  if Step = usPostUninstall then begin
    Expected := '"' + ExpandConstant('{app}\') + AppExe + '" --StartInTray=true';
    if RegQueryStringValue(HKCU, RunKey, 'DesktopOrganizer', Current) and
        (CompareText(Current, Expected) = 0) then RegDeleteValue(HKCU, RunKey, 'DesktopOrganizer');
  end;
end;

procedure DeinitializeUninstall;
begin
  LeaveMaintenance;
end;
