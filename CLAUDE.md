# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

PC lock tools is a Windows tray app (WPF, .NET 10) that locks the PC once the user has been away for a chosen time,
counting time asleep. While it is on, Windows' own "require a password on wakeup" is off, so a short sleep doesn't ask.
It is a rewrite of [Sleep lock guard](https://github.com/dkozlov-ua/sleep-lock-guard) (PowerShell); the flyout, the
service, the release tooling and the tests mirror [PC power tools](https://github.com/dkozlov-ua/pc-power-tools) and
[Display tools](https://github.com/dkozlov-ua/display-tools). The app is "PC lock tools"; files, assemblies, namespaces,
the service and system names are `PcLockTools`, the environment variables `PCLOCKTOOLS_*`.

## Running this code can lock the user out of their machine

`WindowsSession.Lock` calls `LockWorkStation`. **Never run the app on the real session while working on it**: use
`PCLOCKTOOLS_SIMULATOR` or `--dry-run`. No test may call `WindowsSession.Lock`, `WindowsWakeSetting.Write` or `Apply`.

## Commands

The .NET 10 SDK is pinned by `global.json`. It builds anywhere (`EnableWindowsTargeting`), and runs only on Windows.

```powershell
$env:PCLOCKTOOLS_INSTANCE='dev'; $env:PCLOCKTOOLS_SIMULATOR="$env:TEMP\pc.json"   # write {"ClockMinutes":0,"IdleSeconds":0} into it
dotnet run --project src/PcLockTools.Service -- --console             # the service, in the foreground, on simulated power plans
dotnet run --project src/PcLockTools                                  # the tray app, talking to it
dotnet test src/PcLockTools.sln -c Release                            # full suite, UI tests included (must pass before a release)
dotnet test tests/PcLockTools.Tests -c Release --filter "FullyQualifiedName~AwayClockTests"   # one class
dotnet build src/PcLockTools.sln -c Release -p:PcLockToolsStrictBuild=true   # warnings-as-errors; must be clean
.\package.ps1                                                         # Releases\PcLockTools-X.Y.Z-setup.exe (needs Inno Setup 6)
.\publish.ps1                                                         # package this commit and publish it as a GitHub release
.\scripts\New-AppIcon.ps1 -PreviewPath src\PcLockTools\app_icon.png  # redraw app.ico and the README's icon
```

`PcLockTools.exe`: `--background` (tray only: logon, an update's relaunch), `--dry-run` (logs instead of locking, and
leaves Windows asking), `--smoke --data-dir <dir>` (packaging check). `PcLockTools.Service.exe`: `--console` (needs the
simulator), `--give-back` and `--ask-always` (the setup's; they change real power plans), `--smoke`.

## Architecture

`PcLockTools.Core` (all logic, no UI) → `PcLockTools.Service` (LocalSystem service) and `PcLockTools` (WPF app, unelevated).

- **`AwayClock`** decides. The one invariant: **the time of the last input moves forward to a new input only after the
  time between the two was found shorter than the limit.** The key that wakes a PC is itself an input, so an idle time
  read after a wake says nothing about the absence. An unlock starts the time again. Only `DateTime.UtcNow` differences
  count, never ticks, which stop in sleep. What is unknown is null, never zero, and every doubt locks. When adding a
  branch, ask which way it fails.
- **`AwayGuard`** runs it in the user's session (LockWorkStation acts on the caller's): every 2 s, and at once on
  `SessionSwitch`, `PowerModeChanged` and the screen turning on. A lock Windows doesn't carry out is retried every 30 s,
  5 times, then the clock starts again, so a wrong lock state can't lock someone out for ever.
- **`GuardRegistry`** and **`WakeHandover`** (in the service): CONSOLELOCK is 0 on every power plan only while a client
  that says it guards is connected (`ServiceServer`/`ServiceLink`, a named pipe with JSON lines) from the session at the
  screen. The connection's end is the signal, so a crash gives Windows its lock back. No heartbeat, on purpose: Modern
  Standby freezes the app, and a missed beat would make every wake ask. The plans' own values are saved
  (`HKLM\SOFTWARE\PcLockTools`) before the first plan changes and cleared once all are back; damaged or unknown ones come
  back as asking. The client's session comes from Windows, never from the client.
- The service writes no files, only the event log (Application, source PcLockTools): nothing to protect in %ProgramData%.
- **`WindowsWakeSetting`** uses powrprof.dll: powercfg.exe prints in the system language, and the power service writes
  its own copy back over the registry. The setting has no subgroup (`fea3413e…`, "NONE").
- **`ModernStandby`**: such PCs also have a per-user `DelayLockInterval`; the app only asks the user to set it to Never.
- **App**: `App.xaml.cs` composes `SettingsStore` (settings.json, immutable `AppSettings`), the guard, `ServiceLink`,
  `MainViewModel`, `MainWindow` (the flyout), `SettingsWindow` (beside it, by the gear) and `TrayIcon`. Every control saves
  at once; every change comes back through `Changed` → `Refresh` on the UI thread. On exit the service link goes before the
  guard, so Windows asks again before the watching ends.

### Test notes

- `tests/PcLockTools.Tests`: `FakeSession` has a clock of its own (`Wait`, `Sleep`, `Touch`); the pipe is tested for real
  over fake plans; `WindowsTests` only reads. `FlyoutWindowTests` builds the real windows and saves them to
  `%TEMP%\PcLockToolsFlyout.png` and `PcLockToolsSettings.png`: look at the UI there, screen capture of WPF on an HDR
  desktop comes out blank. A module initializer points `AppPaths` at a temp folder; code that owns a path must use it.
  WPF tests run in `WpfTestHost.Run`, which loads the app's resources first. WPF queues `OnStartup` from the `App`
  constructor, so it does nothing unless `Program.Main` set `IsStartedByMain`: the real one guards the real session.
- `tests/PcLockTools.UiTests` start the real executables as an instance of their own on a simulated PC: pc.json holds
  `ClockMinutes` (a jump is a sleep), `IdleSeconds`, `Locked`; locks are lines in `pc.json.locks`, plans in `pc.json.plans`.
- Tests run serially, and those that show a window hold `DesktopLock`, because both assemblies run at once under
  `dotnet test src/PcLockTools.sln` and the flyout hides when it loses activation. They need a desktop session.
- The installed service and the setup have only the manual check under "Releases" in README.md.

## Releases

See "Releases" in `README.md`. No CI and no code signing. Bump `<Version>` in both `src/PcLockTools/PcLockTools.csproj` (the
one that counts) and `src/PcLockTools.Service/PcLockTools.Service.csproj`, and write `docs/release-notes/vX.Y.Z.md` first.

- **The setup** (`installer\PcLockTools.iss`, Inno Setup 6) installs per machine, elevated, into the fixed
  `C:\Program Files\PcLockTools` and registers the service. Never change its `AppId`. Keep it ASCII; `InstallerScriptTests`
  pin its names and switches to the C# constants, and the order that keeps the PC locked by someone at every step.
- It offers to remove Sleep lock guard (its tasks `SleepLockGuard - Watcher` and `SleepLockGuard - On Wake`), and runs none
  of that app's scripts, which are user-writable, elevated. Nothing elevated reads or writes a user-writable path.
- **`unins000.exe` beside `PcLockTools.exe` marks an installation** (`UpdateService.IsInstallation`): only that updates
  itself, turns Start with Windows on at first start, or repairs a stale Run value.
- **Updates happen on a click**, from `dkozlov-ua/pc-lock-tools`'s latest release (no token: it must be public), checked
  against GitHub's SHA-256 digest through a write-denying handle.

## Conventions

- Work in the `main` branch directly: commit there, without feature branches or pull requests.
- Changes under `src/PcLockTools.Core` and `src/PcLockTools.Service` need tests, and so do view models; UI behaviour belongs
  in the UI tests. Never weaken or delete a test to make a change pass.
- Comments explain *why* and record invariants. Style follows `.editorconfig` (LF, 4-space C#, block-scoped namespaces).
  NuGet versions are central in `Directory.Packages.props`. `.ps1` files are ASCII.
