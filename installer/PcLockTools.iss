; PC lock tools setup (Inno Setup 6). package.ps1 compiles it:
;
;   ISCC.exe /DVersion=X.Y.Z /DSourceDir=<staged package> /O<output dir> installer\PcLockTools.iss
;
; It installs for the whole machine, with administrator rights (Windows asks), into
; C:\Program Files\PcLockTools, where only administrators can change the files, and registers the
; PcLockTools Windows service (PcLockTools.Service.exe, LocalSystem, started at boot), which turns
; Windows' own lock at a wake off while the app watches, and back on when it does not. The app
; (PcLockTools.exe) runs as the user and does the locking. The setup adds a "PC lock tools" Start
; menu shortcut and an entry in Settings > Apps > Installed apps. Running a newer setup updates that
; same folder in place, so the shortcut, a taskbar pin and the Start with Windows registration (an
; HKCU Run value pointing at PcLockTools.exe) never need repointing.
;
; "Check for updates" in the settings downloads the release's setup and runs it with
;   /SILENT /SUPPRESSMSGBOXES /NORESTART /relaunch=1 /LOG={app}\setup.log
; and exits. The setup asks Windows for administrator rights, waits for the app to let go of its
; single-instance mutex and for the service to stop (its process holds a mutex too), replaces the
; files, starts the service, and starts the app again in the tray (--background), as the user rather
; than elevated: /relaunch=1 says to, because by the time the setup looks, the app that asked may
; already be gone. See UpdateService. Between the two, Windows asks for the password by itself.
;
; The unins000.exe the setup leaves beside PcLockTools.exe is how the app tells an installation from
; a dev run (UpdateService.IsInstallation): only an installation updates itself or takes over the
; Start with Windows registration.
;
; Uninstalling stops the service, which gives Windows its own lock back; makes sure of that with
; "PcLockTools.Service.exe --give-back"; and removes the service, its registry key, its event source,
; the installed files, the shortcut, and the Start with Windows registration when it points into the
; installation. %LOCALAPPDATA%\PcLockTools (settings and log) stays.
;
; PC lock tools replaces Sleep lock guard, two scheduled tasks and PowerShell scripts that turned
; Windows' own lock off for good. A setup run by hand offers to remove it: it makes Windows ask at
; every wake again (--ask-always), so that is what the service finds, and an uninstall gives back,
; and then deletes the two tasks. It runs none of Sleep lock guard's own scripts: they are in the
; user's folder, where any program of theirs could have changed them, and this setup is elevated.
;
; Keep this file ASCII.

#ifndef Version
  #error Pass the version: /DVersion=X.Y.Z
#endif
#ifndef SourceDir
  #error Pass the staged package: /DSourceDir=<folder holding PcLockTools.exe>
#endif

#define RepoUrl "https://github.com/dkozlov-ua/pc-lock-tools"

[Setup]
; Identifies the installation across versions: never change it.
AppId={{F366034F-9C64-4F8A-B6AE-8FBAF6F80062}
AppName=PC lock tools
AppVersion={#Version}
AppVerName=PC lock tools {#Version}
AppPublisher=Dmytro Kozlov
AppCopyright=Copyright (c) Dmytro Kozlov
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
VersionInfoVersion={#Version}
VersionInfoProductName=PC lock tools

; For the whole machine: {autopf} is Program Files here, which only administrators can change, and
; Windows' power plans take an administrator too.
PrivilegesRequired=admin
DefaultDirName={autopf}\PcLockTools
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

; The app and the service are waited for by [Code] below, through their own mutexes, rather than
; closed by Restart Manager: the app exits through its own Exit (or the update flow), the service
; through the Service Control Manager.
CloseApplications=no
RestartApplications=no

WizardStyle=modern
SetupIconFile=..\src\PcLockTools\app.ico
UninstallDisplayIcon={app}\PcLockTools.exe
UninstallDisplayName=PC lock tools
OutputBaseFilename=PcLockTools-{#Version}-setup
Compression=lzma2/max
SolidCompression=yes

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "System.Diagnostics.EventLog.Messages.dll"; Flags: ignoreversion recursesubdirs createallsubdirs
; Event Viewer keeps this one open while it shows the service's entries: then it waits for the next
; restart rather than failing a silent update. It holds nothing but the texts of the entries.
Source: "{#SourceDir}\System.Diagnostics.EventLog.Messages.dll"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete

[UninstallDelete]
; UpdateService.SetupLogPath: an update's log.
Type: files; Name: "{app}\setup.log"

[Icons]
Name: "{autoprograms}\PC lock tools"; Filename: "{app}\PcLockTools.exe"; Comment: "Locks the PC when you have been away for a while"

[Run]
; An update from the app, or a setup run over a running app: start it again, in the tray, as the user.
Filename: "{app}\PcLockTools.exe"; Parameters: "--background"; Check: ShouldRelaunch; Flags: nowait runasoriginaluser
Filename: "{app}\PcLockTools.exe"; Description: "Start PC lock tools"; Check: not ShouldRelaunch; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
const
  { Program.cs: held for the whole life of the app. }
  InstanceMutex = 'Local\PcLockTools-SingleInstance';
  { ServicePipe: the service's name, and the mutex its process holds until it exits. }
  ServiceName = 'PcLockTools';
  ServiceMutex = 'Global\PcLockTools-Service';
  ServiceExe = 'PcLockTools.Service.exe';
  { The service's Program.cs. }
  GiveBackArgument = '--give-back';
  AskAlwaysArgument = '--ask-always';
  { RegistryOriginalValues, and the source of the service's event log entries. }
  ServiceKey = 'SOFTWARE\PcLockTools';
  EventSourceKey = 'SYSTEM\CurrentControlSet\Services\EventLog\Application\PcLockTools';
  { StartupManager: the Start with Windows registration. }
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'PcLockTools';
  { Sleep lock guard's two scheduled tasks. }
  OldWatcherTask = 'SleepLockGuard - Watcher';
  OldWakeTask = 'SleepLockGuard - On Wake';

var
  WasRunning: Boolean;
  RemovesOldApp: Boolean;

function ShouldRelaunch: Boolean;
begin
  Result := WasRunning or (ExpandConstant('{param:relaunch|0}') = '1');
end;

{ True once none of Mutexes (comma-separated) is held, polling for up to Seconds. }
function WaitForMutexes(Mutexes: String; Seconds: Integer): Boolean;
var
  I: Integer;
begin
  for I := 1 to Seconds * 4 do
  begin
    if not CheckForMutexes(Mutexes) then
    begin
      Result := True;
      Exit;
    end;
    Sleep(250);
  end;
  Result := not CheckForMutexes(Mutexes);
end;

{ The app holds its files open while it runs. An update from the app exits right after starting a
  silent setup, so a silent run waits for that; a run by hand asks the user to exit it. }
function AppExited(Silent: Boolean): Boolean;
begin
  if Silent then
  begin
    Result := WaitForMutexes(InstanceMutex, 30);
    Exit;
  end;
  Result := WaitForMutexes(InstanceMutex, 1);
  while not Result do
  begin
    if MsgBox('PC lock tools is running. Exit it (right-click its tray icon, Exit), then click Retry.',
              mbError, MB_RETRYCANCEL) <> IDRETRY then
      Exit;
    Result := WaitForMutexes(InstanceMutex, 5);
  end;
end;

function Sc(Params: String): Integer;
begin
  if not Exec(ExpandConstant('{sys}\sc.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, Result) then
    Result := -1;
end;

{ Stops the service, if it is installed and running, and waits until its process is gone. }
function StopService: Boolean;
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\net.exe'), 'stop ' + ServiceName, '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := WaitForMutexes(ServiceMutex, 30);
end;

{ Runs PcLockTools.Service.exe once, elevated like this setup. True when it did what it was asked. }
function RunServiceExe(Argument: String): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{app}\') + ServiceExe, Argument, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
  if not Result then
    Log(ServiceExe + ' ' + Argument + ' failed.');
end;

function SchTasks(Params: String): Integer;
begin
  if not Exec(ExpandConstant('{sys}\schtasks.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, Result) then
    Result := -1;
end;

function TaskExists(Name: String): Boolean;
begin
  Result := SchTasks('/query /tn "' + Name + '"') = 0;
end;

{ Sleep lock guard would lock at its own limit, on top of this one's, so a run by hand asks to remove
  it. A silent run is an update: it leaves it alone. False when the user would rather keep it. }
function OldAppMayGo: Boolean;
begin
  Result := True;
  RemovesOldApp := False;
  if WizardSilent or not (TaskExists(OldWatcherTask) or TaskExists(OldWakeTask)) then
    Exit;
  Result := MsgBox('Sleep lock guard is installed. PC lock tools replaces it, and the two should not run together.' + #13#10#13#10 +
                   'Remove Sleep lock guard now? Its limit is not taken over: PC lock tools starts with 1 hour.',
                   mbConfirmation, MB_YESNO) = IDYES;
  RemovesOldApp := Result;
end;

{ Windows asks again first and the tasks go second, so at no moment does nobody lock the PC. }
procedure RemoveOldApp;
begin
  if not RunServiceExe(AskAlwaysArgument) then
    MsgBox('Windows could not be told to ask for the password at every wake again. If you uninstall PC lock tools later, ' +
           'check Windows Settings > Accounts > Sign-in options.', mbError, MB_OK);
  { Its watcher ends with its task. }
  SchTasks('/end /tn "' + OldWatcherTask + '"');
  SchTasks('/delete /f /tn "' + OldWatcherTask + '"');
  SchTasks('/delete /f /tn "' + OldWakeTask + '"');
  if TaskExists(OldWatcherTask) or TaskExists(OldWakeTask) then
    MsgBox('Sleep lock guard could not be removed. Run its Uninstall.ps1 yourself.', mbError, MB_OK);
end;

{ Registers the service (or points it at this installation again) and starts it. }
procedure InstallService;
var
  BinPath: String;
begin
  BinPath := 'binPath= "\"' + ExpandConstant('{app}\') + ServiceExe + '\""';
  { 1060: the service does not exist yet. }
  if Sc('query ' + ServiceName) = 1060 then
    Sc('create ' + ServiceName + ' ' + BinPath + ' start= auto DisplayName= "PC lock tools"')
  else
    Sc('config ' + ServiceName + ' ' + BinPath + ' start= auto DisplayName= "PC lock tools"');
  Sc('description ' + ServiceName + ' "Lets PC lock tools decide when Windows asks for the password at a wake, and gives that back to Windows when it is not running."');
  Sc('failure ' + ServiceName + ' reset= 86400 actions= restart/5000/restart/5000/restart/60000');
  if Sc('start ' + ServiceName) <> 0 then
    Log('The PcLockTools service did not start; see the Application event log.');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  WasRunning := CheckForMutexes(InstanceMutex);
  if not AppExited(WizardSilent) then
  begin
    Result := 'PC lock tools is still running. Exit it from its tray icon, then run the setup again.';
    Exit;
  end;
  if not OldAppMayGo then
  begin
    Result := 'Sleep lock guard is still installed. Run the setup again when it may be removed.';
    Exit;
  end;
  if not StopService then
    Result := 'The PC lock tools service did not stop. Restart Windows, then run the setup again.';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    { Before the service starts: it saves what it finds, to give back later. }
    if RemovesOldApp then
      RemoveOldApp;
    InstallService;
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := AppExited(UninstallSilent);
end;

{ The service goes before its files; the Start with Windows registration goes with the installation
  it points into, and only then: it may point somewhere else entirely. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    { Stopping gives Windows its own lock back; this makes sure, whatever happened to the service. }
    StopService;
    if not RunServiceExe(GiveBackArgument) and not UninstallSilent then
      MsgBox('Windows may not ask for your password after a sleep now. Check Windows Settings > Accounts > Sign-in options.',
             mbError, MB_OK);
    Sc('delete ' + ServiceName);
    RegDeleteKeyIncludingSubkeys(HKLM, ServiceKey);
    RegDeleteKeyIncludingSubkeys(HKLM, EventSourceKey);
  end;
  if CurUninstallStep <> usPostUninstall then
    Exit;
  if RegQueryStringValue(HKCU, RunKey, RunValue, Value) and
     (Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(Value)) > 0) then
    RegDeleteValue(HKCU, RunKey, RunValue);
end;
