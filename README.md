# Laggy

A standalone Windows 10/11 gaming and latency tuner (C#, WPF, .NET 10). It is separate from MacDock and runs on its own.

## What it does

- **55 tweaks** in seven groups (Input & Latency, Gaming & GPU, CPU & Power, Network, Snappy Windows, Clean & Private, Services). Every card shows its real state read from Windows, an honest impact label (big / medium / small gain), and whether it needs a restart.
- **Presets**: Recommended (safe on every PC) and Competitive (adds advanced latency tweaks). Trade-offs such as turning off Memory Integrity are never applied by a preset.
- **Game Booster**: holds the 0.5 ms system timer, empties standby memory before it causes stutter, and can start hidden in the tray at sign-in.
- **My Games**: per-game High CPU priority (or the Low-priority slow-motion fix for eFootball), high-performance GPU, exclusive fullscreen and a Defender folder exclusion, applied by Windows at every launch.
- **Health check**: finds screens running below their maximum refresh rate and fixes them (with a 15-second automatic revert), plus power plan, GPU scheduling, Game DVR and mouse acceleration.
- **Uninstall Apps**: lists every installed program and Store app, including hidden system components, updates and frameworks. It runs each app's own uninstaller and waits for the copies it starts of itself. It then scans for leftovers: program and data folders in every user profile, shortcuts, registry keys, startup entries, App Paths, services, scheduled tasks, firewall rules, and COM and file-type registrations. A deep registry search then finds every trace that points into the app's folders, even after its uninstaller deleted them: MuiCache, compatibility records (AppCompatFlags), UserAssist, Game Bar and background activity records, graphics preferences, Windows Installer folder records and shared DLL counters. File types the app only took over (such as ftp) keep their key; only the app's "open" command is offered. Each leftover is marked Certain, Likely or Check first. Registry items and tasks are exported to `%ProgramData%\Laggy\Uninstall backups` before removal, files go to the Recycle Bin by default, and locked files are deleted at the next restart. System folders and Windows' own registry keys are never offered.
- **Boost** (dashboard): memory-in-use ring and one button that frees memory idle background programs hold and deletes temporary files older than 4 hours. Smart boost does it by itself when memory stays above 90% or temporary files pass 1 GB, never while one of your games runs.
- **Cleanup**: Deep cleanup of temporary files, Windows Update downloads, Delivery Optimization cache, crash dumps, thumbnail cache, browser caches and the Recycle Bin, each with its size; plus a large files finder that skips Windows and program folders and deletes to the Recycle Bin.
- **Startup Apps**: every Run entry and Startup folder item with an on/off switch, using the same StartupApproved flag as Task Manager, and the memory each one uses now.
- **Processes**: running programs grouped by app with live memory and processor use and End task; Windows' own processes are protected.
- **Protection** (dashboard): antivirus, firewall, last installed update and last restore point, each with a fix action.
- **Customization**: a Mac dock theme for Windows 11's own taskbar. Start, the app buttons, the tray icons and the clock move together into one floating dock in the middle of the screen, and icons grow under the pointer while their neighbours make room, like macOS. It is still Explorer's taskbar (pinning, previews, jump lists and the calendar keep working) and it goes back to normal the moment the switch is turned off. Laggy loads a small plugin (`DockTap`) into Explorer through Windows' XAML diagnostics API and puts it back after Explorer restarts.
- **Network Optimizer**: finds where lag spikes come from and fixes the part that is on the PC. Every number on it is measured, never estimated. Seven tabs:
  - **Diagnose**: adapter details, ping and loss to the router, the internet and each game's servers (ICMP, with a TCP fallback when ping is blocked), a route test that says whether a problem is at home, at the ISP or further away, a bufferbloat grade with a Cloudflare speed test, and saved snapshots compared with a baseline. Also available as `Laggy.exe --nettest`.
  - **Bandwidth Guard**: during a match, other apps share a set part of your measured upload through Windows QoS policies (`Laggy_Guard_*`), so a cloud sync or update can't flood the line. Games, voice chat and an editable never-limit list are left alone. A one-time Guard check measures whether QoS limits actually work on the PC.
  - **Live**: watches your matches (ping graph, spikes with the most likely cause: your PC or home network, another app, the ISP or the game server) and saves a summary of each one.
  - **Regions**: ranks game server regions by median, jitter and loss (Steam relay list for Valve games, config entries for the others), with history by time of day.
  - **DNS**: benchmarks your DNS against public resolvers (cached and uncached lookups) and switches with one click. It says plainly that DNS does not change in-game ping.
  - **Optimize**: per-game profiles plus the network tweaks, each with an impact label (High / Medium / Low / Placebo-risk) and a before/after ping measurement that recommends undoing a tweak that made things worse.
  - **Reports**: optional hourly ping tests while Laggy runs (never during a game), best hours to play, matches compared with the baseline, JSON/CSV export, and the data folder and config.

  It never touches games: no injection, no drivers, no reading or opening game processes, no packet changes. It only uses Windows settings, the registry, netsh, QoS policies, ETW byte counters per app, and ping, DNS and route tests. Everything it changes goes through the same backup and undo as the tweaks, and anything it creates is named `Laggy_*`. Games, servers, DNS providers and profiles live in `%ProgramData%\Laggy\Network\network-config.json`; entries Laggy could not verify are marked `"verified": false`. Design decisions are in `DECISIONS.md`.
- **Look**: a dark gaming dashboard. Your games are cards with their own art (read from your Steam files), the chosen game is shown big with its start button, and your measured matches are listed with the server's flag and ping. Fonts: Outfit. Icons: Phosphor. This PC shows a live measurement of how late Windows wakes up from a 1 ms sleep.
- **Undo**: before each change, the previous value is saved to `%ProgramData%\Laggy\backup.json`. Any tweak, a whole page, or everything can be put back exactly. A Windows restore point is created before the first change of each session. Every change is logged in `log.txt`.

## Credits

The app icon is drawn from the "gauge" icon of [Lucide](https://lucide.dev), used under the ISC licence (see `Assets/Lucide-LICENSE.txt`).

## Build

```
dotnet build -c Release
```

The app requires administrator rights (see `app.manifest`).

Read-only self-test (runs unelevated, changes nothing, opens every page):

```
dotnet build -c Debug -p:SelfTest=true -o selftest
selftest\Laggy.exe --selftest result.txt
```

Unit tests for the network module (data goes to a temporary folder):

```
dotnet test Laggy.Tests/Laggy.Tests.csproj
```
