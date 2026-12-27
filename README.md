# PC lock tools

<img src="src/PcLockTools/app_icon.png" alt="App icon" height="64">

A small Windows tray app that locks your PC when you have been away for a while, and counts the time it slept.

Windows can ask for your password at every wake or at none. PC lock tools goes by how long you were gone: a short nap
of the PC doesn't cost you a password, a long absence always does.

| You leave the PC… | Away for | With *1 hour* |
|---|---|---|
| idle for 15 min, then it sleeps for 50 min | 65 min | locked |
| idle for 15 min, then it sleeps for 30 min | 45 min | not locked |
| asleep for 15 min | 15 min | not locked |
| asleep for 65 min | 65 min | locked |
| idle for 65 min, awake all along | 65 min | locked ([unless you choose otherwise](#usage)) |

- **Time away**: 15 or 30 minutes, 1 or 2 hours, or a time of your own, from a minute to a week. It runs from your last
  touch of the keyboard or mouse, through sleep and hibernation.
- **Windows' own lock**: while PC lock tools is on, Windows doesn't ask at a wake. Once you turn it off, exit or
  uninstall it, or it stops for any reason, Windows asks as it did before (see [How it works](#how-it-works)).
- **Tray icon**: a closed padlock while it is on, an open grey one while it is off, an amber one when something needs
  you. A click opens the panel; a right-click opens a menu with the same choices and Exit.
- **Updates**: **Check for updates** looks for a newer release here; **Update to X.Y.Z** downloads its setup, checks it
  against the SHA-256 GitHub lists for it and runs it, which updates the app and starts it again. Nothing is checked
  unless you ask.
- **Local**: no account and no telemetry.

## Requirements

- Windows 10 or 11 (x64)
- Administrator rights to install it: a Windows service of its own changes Windows' lock at a wake

The .NET runtime comes with the setup.

## Install

Download `PcLockTools-X.Y.Z-setup.exe` from [Releases](https://github.com/dkozlov-ua/pc-lock-tools/releases) and run it.
It installs for the whole PC into `C:\Program Files\PcLockTools`, with a *PC lock tools* Start menu shortcut, and
registers the *PC lock tools* service, which starts with Windows. Running a newer setup, or **Update** in the app,
updates that folder in place; uninstall it from Settings → Apps → *Installed apps*. The setup isn't signed, so
SmartScreen may ask you to confirm (*More info* → *Run anyway*).

**Coming from [Sleep lock guard](https://github.com/dkozlov-ua/sleep-lock-guard)**, the PowerShell scripts this app
replaces: the setup finds it and offers to remove it. It turns Windows' lock at every wake back on for all power plans,
so that is what you get when PC lock tools is off, and deletes the two scheduled tasks. Choose your time again in the
panel. `%LOCALAPPDATA%\SleepLockGuard` is left, and you can delete it.

## Usage

- Click the tray icon to open the panel; click it again, press Esc or click elsewhere to close it. Its gear opens the
  settings beside it: the custom time, *Start with Windows*, updates and Exit. Every change is saved at once, and the
  (i) buttons explain each part.
- *Don't lock the PC if it didn't sleep* is off at first: the PC locks once you have been away for your time, even if it
  stayed awake throughout. Turn it on if a long film shouldn't lock it: then only an absence in which the PC slept counts,
  with the idle time before the sleep.
- *Start with Windows* is turned on when the app first starts. The app has to run to lock the PC; while it doesn't,
  Windows asks at every wake.

**On a PC with Modern Standby**, which most recent laptops have, Windows has a second setting that asks at a wake, and it
is yours to change: in Windows Settings → Accounts → Sign-in options, set *If you've been away, when should Windows
require you to sign in again?* to *Never*. The panel says so when it is needed.

Settings and a log, which says when and why it locked the PC or didn't, are in `%LOCALAPPDATA%\PcLockTools`.
Uninstalling leaves them.

## How it works

The app looks every 2 seconds, and at once when the PC wakes, at when you last touched the keyboard or mouse. Waking a
PC with a key is a touch too, so it doesn't start the time again by itself: first the time since the touch before it is
compared with yours, and if that is too long, the PC locks.

Windows' own setting, *Require a password on wakeup*, belongs to each power plan and takes administrator rights to change,
so the service does that. It turns the setting off only while the app is connected to it, on, and in the session at the
screen. When that ends, however it ends, the service puts back what each power plan had. It saves those values before it
changes the first one, so even a power cut in between is put right at the next start.

Whatever it can't tell counts as away: a needless lock costs a password, a missing one leaves the PC open.

What it doesn't do:

- It is for convenience, not against someone who already has your PC: a program running as you can change its settings
  or end it. (Ending it makes Windows ask again.)
- After a wake the PC may show your desktop for a moment before it locks: up to 2 seconds, more if the PC is slow to
  come back.
- It locks the session at the PC's own screen. While another user is switched in, or you are connected with Remote
  Desktop, Windows asks at a wake.
- A group policy that sets the lock at a wake wins; the panel says so.

## Development

```
dotnet build src/PcLockTools.sln
dotnet test src/PcLockTools.sln -c Release          # everything, UI tests included
dotnet test tests/PcLockTools.Tests -c Release      # the locking, the service, view models, the setup script
dotnet test tests/PcLockTools.UiTests -c Release    # end to end: drives the app's windows
```

It needs the .NET 10 SDK, and Inno Setup 6 for the setup (`winget install JRSoftware.InnoSetup`).

**A mistake here locks you out of what you are doing.** Try a build on a simulated PC, beside an installed copy, as the
instance `dev`:

```powershell
$env:PCLOCKTOOLS_INSTANCE = 'dev'
$env:PCLOCKTOOLS_SIMULATOR = "$env:TEMP\pc.json"
'{"ClockMinutes": 0, "IdleSeconds": 0}' | Set-Content $env:PCLOCKTOOLS_SIMULATOR
dotnet run --project src/PcLockTools.Service -- --console
dotnet run --project src/PcLockTools    # in another terminal, with the same variables
```

Setting `ClockMinutes` to 65 is a sleep of 65 minutes; a lock is a line in `pc.json.locks`. To try it on the real
keyboard and mouse, run the app without the simulator and with `--dry-run`: it writes to its log when it would lock.

| Path | Contents |
|---|---|
| `src/PcLockTools` | WPF tray app (Fluent theme, tray icon, the panel, the settings, Start with Windows, updates). It runs as you, watches and locks |
| `src/PcLockTools.Service` | The Windows service, running as SYSTEM, that turns Windows' own lock at a wake off and on |
| `src/PcLockTools.Core` | Everything without UI: when to lock (`AwayClock`, `AwayGuard`), the settings, the power plans (`WakeHandover`), who guards (`GuardRegistry`), the pipe between app and service |
| `tests/PcLockTools.Tests` | Core, the service, the view models against fakes, the real windows, and the setup script against the app |
| `tests/PcLockTools.UiTests` | End to end: starts the service in the foreground and the app, and uses it through UI Automation |
| `scripts/New-AppIcon.ps1` | Redraws the icon |
| `installer/PcLockTools.iss` | The Inno Setup script for the setup |
| `package.ps1`, `publish.ps1` | Build the setup, publish a GitHub release: see [Releases](#releases) |

### Testing

- **Instances.** `PCLOCKTOOLS_INSTANCE=name` runs a separate copy of the app and the service: its own settings and logs
  (`%LOCALAPPDATA%\PcLockTools-name`), single-instance signals, pipe and Start with Windows entry. It neither touches nor
  talks to the installed copy. The UI tests run as such instances.
- **Simulated PC.** With `PCLOCKTOOLS_SIMULATOR` set to a JSON file, that file is the clock, the idle time and the lock,
  and the power plans are in a file beside it (see `Simulator`). No test locks the PC or changes a real power plan.
- The UI tests and the window tests need a desktop session, and the desktop to themselves while they run.

### Releases

There is no CI: a release is built and published from a local checkout.

1. Set `<Version>` to `X.Y.Z` in `src/PcLockTools/PcLockTools.csproj`, the version that counts, and in
   `src/PcLockTools.Service/PcLockTools.Service.csproj`.
2. Write the notes at `docs/release-notes/vX.Y.Z.md`, for someone deciding whether to update now. Say plainly when what
   locks the PC, or what doesn't, changes.
3. Run all the tests, commit and push `main`.
4. Run `.\publish.ps1`. It builds the setup (`package.ps1`, which also checks that the packaged app and service start),
   creates the GitHub release with it, and confirms that GitHub's SHA-256 is that of the setup it built.

The tests never cover the installed service, which alone changes the real power plans. When that changes, install the
setup and check with `powercfg /q SCHEME_CURRENT SUB_NONE CONSOLELOCK` that both values are 0 while the app is on, and
what they were before once it is off, once it has exited, and once it is uninstalled. Then put the PC to sleep with a
time of 1 minute: for less than that, and for more.

## Inspired by

It is a rewrite of [Sleep lock guard](https://github.com/dkozlov-ua/sleep-lock-guard). The panel by the clock follows
[G-Helper](https://github.com/seerge/g-helper) by seerge. The panel's code, the service, the updates and the way
releases are made come from [PC power tools](https://github.com/dkozlov-ua/pc-power-tools) and
[Display tools](https://github.com/dkozlov-ua/display-tools), which is based on
[Gloam](https://github.com/halideworks/gloam) by halideworks.

[MIT license](LICENSE.txt). [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt) lists the components the setup ships.
