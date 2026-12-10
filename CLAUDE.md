# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Laggy is a Windows 10/11 gaming and latency tuner: C#, WPF, .NET 10, x64. The app always runs as administrator (`app.manifest`), and everything it changes in Windows can be undone.

## Commands

```
dotnet build -c Release                         # app + the DockTap plugin (copied to bin\...\Dock)
dotnet publish Laggy.csproj -c Release -o <dir> # runnable folder (Laggy.exe + Dock\)
dotnet test Laggy.Tests                         # unit tests
dotnet test Laggy.Tests --filter "FullyQualifiedName~StatsTests"   # one test class
dotnet test Laggy.Tests --filter "FullyQualifiedName~Percentile_interpolates"   # one test
```

Read-only self-test: opens every page, reads every tweak's state, saves page screenshots, changes nothing. It runs without elevation and uses a temporary data folder.

```
dotnet build -c Debug -p:SelfTest=true -o selftest
selftest\Laggy.exe --selftest result.txt        # expect "SELFTEST OK" at the end of result.txt
```

A normal Release build asks for elevation. From an unelevated shell, set `__COMPAT_LAYER=RunAsInvoker` to run it read-only (for example with `--selftest` or `--nettest`).

## Architecture

- **Pages are built in code, not XAML.** Each page derives from `PageBase` (`UI/Pages/PageBase.cs`) and builds its view once in `Build()` with the helpers in `UI/Ui.cs` (`Heading`, `Group`, `Row`, `Switch`, `LabeledSwitch`, `Segmented`, `Btn`, `AsyncBtn`, `Note`) and the colours and fonts in `UI/Theme.cs`. `MainWindow.xaml.cs` registers pages in the sidebar with `Add(glyph, title, factory)`. `Shown()` and `Hidden()` start and stop page timers.
- **Tweaks.** A `Tweak` (`Core/Tweak.cs`) is a list of `IChange` (`Core/Changes.cs`, `Core/CustomChanges.cs`) with `IsApplied`, `Capture`, `Apply` and `Restore`. `Core/Catalog.cs` lists every tweak. `TweakEngine` captures the old values into `backup.json` before the first apply and restores them on undo. `UI/Hub.cs` wraps tweaks in view models, creates a restore point before the first change of a session (`Hub.SafetyNet`), and runs presets and Undo all. New reversible settings should be new `IChange` types inside this system, not a separate backup.
- **Data** lives in `%ProgramData%\Laggy` (`AppPaths.Data` in `Core/Shell.cs`): `backup.json`, `settings.json` (`AppSettings`), `log.txt` (`Log.Write`), `dock.json`, and `Network\` for the network optimizer. Self-test and `--nettest` use a temporary folder instead.
- **Dev and installed editions** (`Core/Edition.cs`). Every build is the dev edition except the one `build-installer.ps1` makes (`-p:LaggyInstaller=true`). The dev edition runs beside the installed Laggy: data in `%ProgramData%\Laggy-Dev`, its own single-instance names and start-with-Windows task (`Laggy-Dev`), and `Laggy_Dev_` names for its ETW sessions, QoS policies and firewall rules. It shows a yellow DEV badge in the title bar and a yellow dot on its tray icon. Windows settings themselves are shared, so don't toggle the same tweak in both. Build any new global name from `Edition.Prefix` or `Edition.AppId`, never a literal `Laggy_`.
- **Read-only mode.** `TweakEngine.ReadOnly` is true when not elevated or in self-test. Code that changes Windows must check it.
- **Startup modes** are parsed in `App.xaml.cs` before the single-instance mutex: `--selftest`, `--scantest`, `--nettest`, `--dock-load`, `--docktest`, and `--undo-all` / `--undo-guard` (run by the setup program before uninstall, no window). `--tray` starts hidden in the tray.
- **DockTap** (`DockTap/`) is a separate project that runs inside explorer.exe through the XAML diagnostics API. `Laggy.csproj` excludes it from compilation, builds it in the `BuildDockTap` target and copies it to `Dock\`. Only `DockTap/DockSettings.cs` is shared by both projects.
- **Network optimizer** (`Network/`, page `UI/Pages/NetworkPage.cs`): diagnostics, Bandwidth Guard, live match monitor, region finder, DNS benchmark, Optimize (game profiles + network tweaks with before/after trials), reports (hourly probes, best hours, export). Each tab is a `NetTab` in `UI/Net/`; services are created once in `Network/NetServices.cs` behind interfaces (`IPinger`, `IQosStore`, `IGameDetector`, `ITrafficMonitor`, `IAdapterProbe`) so tests use fakes. Network changes that must survive a restart are catalog tweaks (`net.dns`, `net.dscp`). Game process names, endpoints, regions and DNS servers come from `Network/Config/network-config.json` (copied to the data folder, user-editable). Each entry carries a `verified` flag. Decisions made while building it are in `DECISIONS.md`.

## Hard rules (network optimizer and anything game-related)

1. **Anti-cheat safety.** Never inject into, hook, read memory of or open handles to a game process. Never modify game files. Never install drivers or packet interception (no WinDivert, no NDIS filters). Never delay, drop, duplicate or alter game packets. Only system-level, external means: Windows settings, registry, netsh/PowerShell, policy-based QoS, ETW, ping/DNS/route tests. Identify processes by name from `Process.GetProcesses()` snapshots. Never call `Process.GetProcessById`, `.MainModule`, `.Handle` or `OpenProcess` on a game.
   One owner-approved exception (2026-11-13): the Servers tab's server lock (`net.serverlock`) may add Windows Firewall rules named `Laggy_ServerLock` that block UDP to game server addresses the user picked themselves. It's a Windows setting applied through `TweakEngine`, never changed while the game runs, and removed by Undo everything. Second owner-approved exception (2026-11-14): `net.notcpmatch` may add one Windows Firewall rule per game exe, named `Laggy_NoTcpMatch`, that blocks the game's outgoing TCP to the server ports in its config entry (`tcpBlock`, eFootball 30000-35000), so matches use UDP; same conditions (TweakEngine, not changed while the game runs, removed by Undo everything). Third owner-approved exception (2026-11-14): `net.regionlock` may add Windows Firewall rules named `Laggy_RegionLock`, scoped to the game exe, that block its outgoing UDP to every Google Cloud region except the ones in its config entry (`regionLock`, eFootball Madrid), using Google's published range list; same conditions. Owner-approved extension (2026-11-14): the same rules also block the game's outgoing UDP to the EC2 ranges of the Amazon (AWS) regions listed in `regionLock.blockAws` (eFootball: Europe, Africa and the Middle East except Spain), from Amazon's published list; Amazon's GLOBAL ranges stay open. No other blocking, and no packet capture or interception. Owner-approved (2026-12-10): the Dashboard's Stop button may close a game it launched the way Alt+F4 does, by posting WM_CLOSE to the game's visible top-level windows (`Network/Boost/GameWindows.cs`). Windows are matched by `GetWindowThreadProcessId` against the PIDs from a `Process.GetProcesses()` snapshot. No process handle, no forced termination.
2. **Honesty.** Every number shown comes from a real measurement. If something doesn't measurably help, say so. Impact labels: High, Medium, Low, Placebo-risk.
3. **Reversible.** Save the original value before any change (through `TweakEngine`/`backup.json`, or the Guard journal for temporary session state). Offer Revert per item and Revert all. If Laggy closes or crashes while Game Mode (Bandwidth Guard) is active, restore everything on the next launch.
4. **Clean footprint.** QoS policies, scheduled tasks and ETW sessions that Laggy creates are named with the `Laggy_` prefix and are tracked, so Revert all removes them.
5. **Admin.** Laggy always runs as administrator. Each feature still explains why it needs admin rights.
6. **Unverified data.** Never hardcode unverified endpoints or process names. Put them in the JSON config and mark `"verified": false` when they can't be confirmed.
7. **Don't break Laggy.** Don't change or remove existing features. After each change: build, unit tests, `--selftest`.
8. **Stay light.** While a game runs: under about 1-2% CPU on average, no speed or bufferbloat tests, about one ping per second per target at most.
