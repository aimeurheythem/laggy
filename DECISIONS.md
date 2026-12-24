# Network optimizer: decisions

What was chosen and why, one or two lines each. Newest decisions are added at the end of each section.

## From the owner (2026-11-12)

1. **Data folder:** `%ProgramData%\Laggy\Network`, next to the existing `backup.json` and `log.txt`, so one folder holds all undo data.
2. **Admin:** Laggy keeps running as administrator. Each feature still says in its own text why it needs admin rights.
3. **Reuse:** `TweakEngine`, `backup.json`, the Backup & Restore page, `Hub.SafetyNet`, tray notifications and the existing network tweaks in `Core/Catalog.cs` are reused, not rebuilt.
4. **Structure:** one sidebar page, "Network Optimizer", with six tabs: Diagnose, Bandwidth Guard, Live, Regions, DNS, Reports.
5. **Language and style:** English, same layout language as the rest of Laggy (`Ui.Group`/`Ui.Row`, Windows 11 look).
6. **CLAUDE.md** records the project rules and the hard rules.
7. **Never-limit list** in Bandwidth Guard, editable. Defaults: the game, Discord and other voice chat, OBS. Heavy upload from one of them during a match shows a warning but is never throttled.
8. **QoS scope is tested first**, then the approach that works is used (one policy per app if needed). See "Bandwidth Guard" below.

## Platform and structure

- **Code lives in `Network/`**, one folder per feature (Diagnostics, Guard, Monitor, Regions, Dns, Reports), each a service behind an interface, wired in `Network/Net.cs`. UI is `UI/Pages/NetworkPage.cs` plus one file per tab in `UI/Net/`, built with the existing `Ui` helpers.
- **Config:** `Network/Config/network-config.json` is embedded in Laggy.exe and copied to `%ProgramData%\Laggy\Network\network-config.json` on first run. The user edits that copy. When a newer Laggy ships a higher config `version`, the old file is kept as `network-config.v<old>.bak.json` and the new one is written (merging edited JSON automatically is error-prone; the backup keeps the edits).
- **Every config entry has `verified`** (true only when it was confirmed live on 2026-11-12 or from the publisher) and a `source` note.
- **Unit tests** in `Laggy.Tests` (xUnit), which references Laggy.csproj. `LAGGY_DATA_DIR` overrides the data folder so tests never touch the real `backup.json`.
- **`--nettest <out> [diag|full|regions|dns]`** runs the measurements without the UI, read-only, in the temporary self-test data folder. It exists so the measurements can be proven from an unelevated shell.
- **New packages:** `DnsClient` (DNS benchmark and the ASN lookup), `Microsoft.Diagnostics.Tracing.TraceEvent` (per-app traffic via ETW). Both are widely used; TraceEvent is Microsoft's own.

## Diagnostics (Phase 1)

- **Ping** uses `System.Net.NetworkInformation.Ping` (ICMP, no admin) on a dedicated thread, timed with `Stopwatch` for sub-millisecond results. When a target never answers ICMP, Laggy times a TCP connect to port 443 (port 80 for the router) instead and labels the row "TCP".
- **Jitter** is the mean absolute difference between consecutive replies (RFC 3550 style). p95 uses linear interpolation.
- **Route test** sends TTL-limited pings, 10 rounds per hop (MTR style). Loss or delay at a middle hop only counts if it continues to every later hop, because routers often rate-limit their own replies.
- **ISP boundary** comes from the AS number of each public hop, looked up through Team Cymru's DNS service (`origin.asn.cymru.com`, verified live). The first public hop's AS number is the ISP. If the lookup fails, the first three public hops count as the ISP.
- **Verdict** says where trouble starts: your PC or local network (router hop bad), the router or line to the ISP (first public hop), the ISP (inside the ISP's AS number), or beyond (outside it).
- **Speed and bufferbloat** use Cloudflare's public test (`speed.cloudflare.com/__down` and `/__up`, verified live): 4 parallel streams, about 8 s each way, pinging 1.1.1.1 five times per second throughout.
- **Bufferbloat grade** uses the rise of the 95th-percentile ping under load over the idle median: A+ under 5 ms, A under 30, B under 60, C under 200, D under 400, F above. This is stricter than sites that grade the average, because spikes are what you feel in a match. The upload result is shown first when it's the worse one.
- **Two ping targets under load:** 1.1.1.1 (nearby) and 8.8.8.8 (international), graded on whichever rose more. The first live run showed 1.1.1.1 only 7 ms away (a local Cloudflare node), which can miss bloat on international links that game traffic to Europe crosses.
- **Lost pings under load cap the grade** (1-3% at best B, 3-10% C, 10%+ D). The first live run showed 5-12% loss under load with only a small delay rise: a line that drops instead of queueing still hurts games. Routers may also drop ping before game traffic under load, so the page calls it a warning sign, not proof.
- **Cloudflare refuses 100 MB downloads (HTTP 403)**, so each download request asks for 25 MB and streams repeat until the time is up.
- **Snapshots** are JSON files in `Network\snapshots`, tagged with date, hour and time of day (morning, afternoon, evening, night). The first full check becomes the Baseline; you can pick another.
- **Heavy tests never run while a game is running** (checked before and during the test).
- **What the first live runs showed (2026-11-12, this PC):** under load the delay barely rises (1-3 ms) but 7-17% of pings are lost. The line drops packets instead of queueing them. That matches the owner's Waveform result (upload p95 286 ms): Waveform measures over TCP, where a dropped packet comes back as a retransmit delay. For UDP games a drop is a lost update, so Bandwidth Guard (staying under the limit where drops start) is the right fix to test in Phase 2.
- **Private addresses past the first public router** (for example 10.104.2.9 after 41.103.0.1) belong to the network the route was last seen in, so they count as the ISP when the ISP's AS number came before them. They are labelled "Private address past your router", not "your network".
- **AS names** drop Cymru's network handle ("GOOGLE - Google LLC, US" becomes "Google LLC, US").
- **DNS on 127.x** (a VPN, filter or DNS app on this PC answers lookups) is shown in the Connection group, because the DNS tab will test and change it.
- **Snapshot compare** only compares a server with the same server (a nearby and an international server aren't comparable), and marks a change as noise when it is under 1 ms and 5% for ping, 5% for speed, or 1 point for lost pings.
- **Region targets** all carry a `source` note; Epic Brazil was checked again (answers ping, about 236 ms from Algeria).

## Bandwidth Guard (Phase 2)

- **Game detection** reads process names from `Process.GetProcesses()` every 3 seconds. No handle is opened to any process (no `MainModule`, no `GetProcessById`). Games come from the config plus the exes picked in My Games.
- **Per-app traffic** comes from a real-time ETW session `Laggy_NetMonitor` (kernel TCP/IP and UDP/IP events: process id, size, remote address). Only counters are kept. A leftover `Laggy_NetMonitor` session from a crash is stopped at start.
- **QoS throttle scope:** Microsoft documents that a throttle rate limits the *aggregate* traffic matching a policy, and that a policy naming an application wins over one that matches all applications. Laggy can't rely on documentation alone (hard rule 7), so the first time the Guard turns on it runs a 20-second "Guard check" with no game running: it creates a temporary capped policy, uploads with 4 parallel `curl.exe` streams, and measures the adapter's real send rate; then it adds an uncapped policy for `curl.exe` and checks that it escapes the cap. Result: "catch-all" mode (one capped policy for everything, uncapped policies for the game and never-limit apps) when both checks pass; otherwise "per-app" mode (a capped policy for each app that uploads during the match, created as they appear).
- **Limit:** 75% of the measured upload by default (adjustable 50 to 95%). Without a measurement, Laggy asks for a Full check first.
- **Policies** are named `Laggy_Guard_*`, created with `New-NetQosPolicy` in the temporary store (`ActiveStore`, gone after a restart, so a crash can't leave a limit for long). If the Guard check shows the temporary store has no effect, it tries the saved store (`localhost`) and the Guard uses whichever worked. Every policy is recorded in `Network\guard-active.json` before it is created and removed when the game exits. On the next launch after a crash, the journal plus any `Laggy_Guard_*` / `Laggy_GuardCheck_*` policy still in Windows is removed.
- **The game and never-limit apps escape the catch-all limit** with their own policy whose throttle is 10 Gbps (never reached). That way their packets get no DSCP change or delay; a policy needs an action, and this one does nothing.
- **Per-app mode** caps an app once it uploads at 25% of the limit or more (at least 1 Mbps), each at the full limit. Splitting the limit between apps was left out: it would need re-creating policies every few seconds.
- **Guard check = proof:** the same 40-second test measures ping to 8.8.8.8 while uploading with the Guard off and on (curl.exe uploads to Cloudflare, real send rate from the adapter's byte counter, no admin-free shortcut). The tab shows both rows and says plainly when the limit doesn't help or makes ping worse.
- **Laggy stays in the tray** while the Guard is enabled (like the existing timer and memory helpers), because it must see the game start. ETW runs only during a match, to stay light.
- **Notifications** use the existing tray icon: Guard on, Guard off, heavy upload from a never-limit app, and the crash restore.
- **Undo everything** on Backup & Restore also turns the Guard off and removes every Laggy QoS policy.
- **Not verifiable from the build machine:** creating QoS policies, the ETW session and the Guard check need administrator rights, which the development shell doesn't have. They are covered by unit tests with a fake QoS store; the real effect is measured by the Guard check on the owner's PC.
- **DSCP:** when the DSCP tweak already has a `Laggy_DSCP_<game>` policy, the Guard doesn't add a second policy for that game (two equally specific policies would conflict).
- **Download hogs:** OneDrive is stopped with its own `/shutdown` switch and restarted unelevated through Explorer afterwards. Windows Update downloads are capped with Delivery Optimization's official policy (`DOPercentageMaxBackgroundBandwidth`, `DOPercentageMaxForegroundBandwidth`) and put back afterwards. Steam, Epic, EA app and other launchers have no official pause switch, so Laggy only shows a warning naming the app and where to pause it.
- **Limits:** traffic from WSL, Docker and virtual machines is forwarded by Windows, not sent by an app, so app policies don't see it. The Guard says so when Hyper-V adapters exist.

## Live monitor (Phase 3)

- **Game server** is the public remote address with the most UDP packets from the game's processes, from ETW. Without ETW there is no server line; the router and ISP lines still work.
- **GeoIP** from `ipinfo.io` (free, no key, verified live), cached in `Network\geoip-cache.json`. Only the server's address is sent.
- **Pings** once per second to the router, the first ISP hop and the server. A spike is a reply above the target's 60-second median plus max(15 ms, 3 times its jitter), or a lost reply.
- **Spike cause**, checked in this order: router spiked too, so your PC or local network; another app on the PC was sending or receiving heavily in the last 2 seconds, so that app is named; the first ISP hop spiked, so the ISP; otherwise the game server or the route to it.
- **Sessions** are saved in `Network\sessions` when the game exits. The tray tooltip shows the live ping. No overlay.

## Regions (Phase 4)

- **CS2:** relay list from Steam's `ISteamApps/GetSDRConfig/v1/?appid=730` (verified live, 53 locations), pinged by ICMP (Valve relays answer).
- **Fortnite:** Epic's sub-region ping hosts `ping-<code>.ds.on.epicgames.com` (gb, fr, de, bah, mum, il, va, tok verified to resolve and answer; `ping-me` resolves but doesn't answer ICMP).
- **Valorant, FC 27, eFootball:** the publishers don't publish server addresses, so Laggy times AWS regional endpoints (`dynamodb.<region>.amazonaws.com`) as an approximation, labelled "approximate". AWS Bahrain (me-south-1) doesn't answer from this network and is marked unverified. Servers actually seen in Live monitor are added per game as "learned".
- **Score** = median + 2 × jitter + 10 × loss %. EU and Middle East are tested first. Results are kept per hour of day.

## DNS (Phase 5)

- **Benchmark** with DnsClient, cache off. Uncached queries ask for a random name under each game domain (forces a full lookup); cached queries repeat a real name. Ranked by failure rate, then median, then p95.
- **Apply** is a new reversible tweak `net.dns` (IPv4 and IPv6 server lists on the active adapters, original values saved in `backup.json`, DNS cache flushed). The page says plainly that DNS doesn't change in-game ping.

## Tweaks and profiles (Phases 6 and 7)

- **Existing tweaks are reused** (`power.plan`, `net.nicpower`, `net.interrupts`, `net.throttling`, `input.mmcss`, `net.nagle`, `gaming.gamemode`, `gaming.dvr`, `net.delivery`). The only new one is `net.dscp` (DSCP 46 / EF policies for the games, `Laggy_DSCP_*`).
- **Impact labels in the Network page** describe effect on network latency, not frame rate: High, Medium, Low or Placebo-risk. Nagle, network throttling, MMCSS and DSCP are Placebo-risk for these UDP games on a home router with no QoS.
- **Before/after:** a 30-second latency measurement before and after applying. A change counts only when the median moves more than max(1 ms, 5%) or loss changes; worse results show a Revert button.
- **Profiles** live in the config (one per game plus a generic one). "Optimize for <game>" turns on the Guard for that game and the Low-or-better tweaks, after a confirmation listing each change.

## Reports (Phase 8)

- **Hourly background test** runs inside Laggy (tray) instead of a scheduled task: 20 pings each to the router, 1.1.1.1 and the best region, about 30 seconds of very light traffic, skipped while a game runs. Off by default. Speed tests are never part of it.
- **Best hours to play** groups those results by hour of day (score as in Regions) and highlights the three best hours.
- **Export** to JSON or CSV with a save dialog.

## Phase 3: Live monitor

- **Off by default.** "Watch my matches" keeps Laggy in the tray when the window closes, which changes how Laggy behaves today. So it is a switch the user turns on.
- **Three lines, one per second:** your router (TCP port 80 if it ignores ping), your ISP's first public router (from the latest route test, else found with TTL pings), and the game server. About 3 pings per second, no overlay, nothing inside the game.
- **Game server = the public address the game exchanged the most UDP packets with** (at least 50), from ETW. Checked at second 10, then every 15 s, so a server change is picked up. ETW needs administrator rights; without them the tab says so and the router and ISP lines still work.
- **Server that ignores ping:** many game servers drop ICMP. If the server answers none of its first 10 pings, the graph uses the internet target (the route test target) and says so. Laggy never sends anything to the game's own port.
- **Spike rule:** a lost reply, or a reply above the last minute's median plus max(15 ms, 3 x jitter). Needs 10 replies of history first. A run of bad seconds counts as one spike.
- **Cause, checked in this order:** router spiked too (your PC or home network), another app used at least a third of the measured upload or 20 Mbps download (named), the ISP's first router spiked too (your ISP), else the server or the route to it. These are likely causes from what was measured in that second, and the text says "likely".
- **GeoIP:** ipinfo.io free endpoint, only the game server's address is sent, cached in Network\geoip-cache.json. The URL lives in network-config.json.
- **Sessions:** saved to Network\sessions when a watched match lasts at least 60 s. Servers seen are remembered per game in learned-servers.json (20 most recent) for the Regions tab.
- **Tray:** the tooltip shows "Laggy: <game> <ping> ms" during a match. No balloon per spike, to avoid noise during play.
- **Shared ETW session:** the Guard and the live monitor share one kernel session. Each gets its own traffic rate window (`Sample(owner)`), and the session is released only when both have stopped.
- **Not verifiable here:** ETW server detection needs an elevated Laggy and a real match. The loop itself is covered by an integration test against the real router.

## Phase 4: Regions

- **Sources per game:** CS2 uses Valve's live relay list (`GetSDRConfig`, app 730, no key; URL in network-config.json). It was checked on 2026-11-12: 53 relay sites, and the relays answer ping. Fortnite uses Epic's ping hosts from the config. Valorant, FC 27 and eFootball don't publish servers, so AWS endpoints stand in for them, and the tab says this is a guide, not the game's own servers. Up to 5 servers seen in your watched matches (Phase 3) are tested too.
- **Steam list offline:** the last downloaded list is cached (steam-sdr-730.json) and used when Steam can't be reached, with its date shown.
- **Area of a Valve relay:** taken from the country in its name first, then from coordinates, because some of Valve's "Datapacket" entries have latitude and longitude swapped (for example, Datapacket Frankfurt is listed at 50.11, 8.68 in the wrong order).
- **Europe and the Middle East first:** by default only EU and ME regions are tested (faster). A switch adds every other continent.
- **Measurement:** the first address of a region that answers gets 10 pings, 300 ms apart, with 8 regions tested at a time (about 10 to 30 seconds). Hosts that ignore ICMP use TCP connect time on the configured port (shown as "TCP").
- **Score = median + 2 x jitter + 10 per 1% lost.** Lower is better. Jitter and loss hurt more in games than a few extra milliseconds. Regions within 5 points of the best are named as "about as good".
- **Allowed while a game runs:** 10 pings per region is a tiny amount of traffic. It isn't a speed or bufferbloat test, so hard rule 9 doesn't block it.
- **Remembered per time of day:** every test is saved in regions-history.json (200 per game). The tab shows, for morning, afternoon, evening and night, which region won most often and its usual ping.
- **Config version 2:** adds `steamSdrUrl`. As designed, an older user file is backed up to network-config.v1.bak.json and replaced.
- **Live result on this PC (2026-11-12, afternoon):** Madrid 39 ms is best, then Datapacket London 48 ms and Paris 51 ms. Dubai is 221 ms.
- **Selftest:** the Regions tab runs a real test (pings only) so the screenshots show results. A second pass now re-opens every tab. It found a Phase 2 crash, where re-opening the Bandwidth Guard tab re-parented a kept element, and that crash is fixed.

## Phase 5: DNS benchmark

- **Servers:** your current DNS (the adapter's real IPv4 entries), Cloudflare, Google, Quad9, OpenDNS and AdGuard from network-config.json, plus any IPv4 servers you add. They are tested one after another so they don't compete for the line.
- **Cached vs uncached:** for each game and launcher domain in the config, one lookup primes the server's cache, then 3 timed lookups give the "cached" time (what you get most of the time). One lookup of a new made-up name under the same domain (laggy-<random>.domain) gives the "uncached" time, because the server has to ask that domain's own servers. A "no such name" answer counts as an answer. Some resolvers can answer made-up names from signed-zone records (RFC 8198), which can make their uncached time look better than it is; the note on the tab explains what uncached means.
- **Score = cached median + half the uncached median + 10 per 1% failed** (was 20 until 2026-11-13: one lost lookup out of about 24 cost 84 points and ranked a 54 ms server above a 10 ms one; 10 per 1% matches the roughly one second Windows waits after a failed lookup). The verdict says "answers fastest" only when the top server's cached time really is lower; otherwise it says it's more reliable, not faster. Lower is better. Within 5 points of the best, or the same address as the best, the tab says changing won't make a difference you can feel.
- **Honest note:** DNS only affects name lookups when something connects. It does not change in-game ping. The tab says this right under the benchmark.
- **Applying = catalog tweak `net.dns`** (Network category, Situational, so it's never in a preset). It goes through TweakEngine, so it gets the same restore point, backup.json entry, Backup & Restore listing and Undo everything as every other tweak. The backup is each active adapter's own DNS list per family. An empty list means DHCP and is put back as DHCP. Picking a second server keeps the first backup (the real original).
- **IPv6:** the provider's IPv6 servers are set only if the adapter has a public IPv6 address and a test lookup over IPv6 worked. Otherwise only IPv4 is changed.
- **netsh, not the registry:** `netsh interface ipv4|ipv6 set dnsservers ... validate=no`, then `ipconfig /flushdns`. A restore tries every adapter and family before reporting the first error.
- **Found on this PC:** the Ethernet adapter's IPv6 DNS list holds ::ffff:127.0.2.2 and ::ffff:127.0.2.3 (IPv4 addresses written into the IPv6 list, typical of Cloudflare WARP). Nothing answers there. Phase 1 showed them as the "current DNS"; the adapter report now keeps real IPv4 DNS (`DnsV4`) and local entries (`LocalDns`) apart, and the DNS tab warns when a local entry doesn't answer, with steps to remove it. Laggy doesn't remove it by itself.
- **Live result on this PC (2026-11-12):** the current DNS is already Cloudflare 1.1.1.1 (about 8 ms cached, 50 ms uncached), the fastest. Google 33 ms, Quad9 43 ms, AdGuard and OpenDNS 55 ms cached.
- **Not verifiable here:** applying and putting back DNS need an elevated Laggy. The netsh commands, the parsing and the read-only capture are unit-tested.

## Phase 6: Tweaks

- **Reuse, not copies:** the Tweaks tab lists Laggy's existing catalog tweaks (power.plan, net.nicpower which covers adapter power and EEE, net.interrupts, net.throttling, input.mmcss which sets SystemResponsiveness, net.nagle, gaming.gamemode, gaming.dvr which covers Game Bar recording, net.delivery) plus one new one, net.dscp. The switches go through Hub.Toggle, so each change gets the restore point, the backup.json entry, the Backup & Restore listing and Undo everything, exactly like on the other pages.
- **Impact labels for online play:** High, Medium, Low, Placebo-risk. They are judged for ping, not FPS: net.delivery and net.nicpower are Medium (upload hogging and EEE wake-up spikes are real and common). Game Bar, Game Mode, the power plan and interrupt moderation are Low. NetworkThrottlingIndex, SystemResponsiveness, Nagle (all five games use UDP) and DSCP are Placebo-risk. No tweak is labelled High: on a wired line nothing in Windows settings gives a large, reliable ping gain, and saying otherwise would break the honesty rule.
- **DSCP 46 (net.dscp):** saved QoS policies (localhost store, so they survive a restart like any tweak) named `Laggy_DSCP_<exe>`, one per game exe in the config, with `-DSCPAction 46 -NetworkProfile All` and no throttle. Windows applies DSCP marking on PCs that aren't in a domain only with `HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\QoS\Do not use NLA = "1"`, so the tweak sets that value too. It's a Windows-defined name that can't carry the Laggy_ prefix; it's backed up and removed on undo like every registry change. Off by default and never in a preset. The user's FiberHome router has no QoS, so the label says it likely does nothing.
- **Guard and DSCP:** a DSCP policy already matches the game by app, which wins over the Guard's catch-all limit. The Guard now reads the Laggy_DSCP_ policies before it starts and skips its own Laggy_Guard_Free_ policy for those games, so there are never two policies with the same condition. The Guard never removes the DSCP policies.
- **Before/after measurement ("Measure"):** 20 pings each to the router and the internet target, 250 ms apart, at the same time (about 5 seconds). Then the change, then a wait (2 seconds, or until the router answers again plus 3 seconds for tweaks that restart the adapter), then the same measurement. Verdict from the internet target: median, 95th percentile, jitter (each must change by more than 1 ms and 5%) and loss (1 point). Better, Worse, Mixed or No measurable difference. Blocked while a game runs.
- **Recommend revert when worse:** if turning a tweak on made ping worse and it's still on, the row says so and offers "Undo it". The reverse case offers "Turn it back on". A Placebo-risk tweak with no difference says plainly that it doesn't matter either way.
- **Trials are saved** in tweak-trials.json (last 300). A 5-second test is noisy; the threshold is there so noise reads as "no difference".
- **Not verifiable here:** switching and measuring need an elevated Laggy. The verdict rules, the DSCP create and remove logic, and the Guard skip are unit-tested.

## Phase 7: Game profiles

- **Where:** the profiles sit at the top of the tab that holds the network tweaks, renamed "Optimize". So the page has seven tabs: Diagnose, Bandwidth Guard, Live, Regions, DNS, Optimize, Reports. The agreed list had six; the Phase 6 tweaks and the Phase 7 "Optimize for <game>" button needed a home, and one tab for both keeps them together, because a profile is a set of those tweaks.
- **Profile = config entry:** each game (CS2, Valorant, Fortnite, FC 27, eFootball) and "Any game" (generic) has a profile in network-config.json: which catalog tweaks, whether to turn on Bandwidth Guard, the Guard's share for other apps, and a tip. Unknown games use the generic profile.
- **"Optimize for <game>":** shows what will be turned on and what is already on, asks once, measures ping (5 s), turns on only the tweaks that are off (through Hub.Toggle: restore point, backup, undo), turns on the Guard with the profile's share, waits for the link to settle, measures again and shows the verdict like a tweak trial. Blocked while a game runs.
- **Undo profile:** ProfileState (in Network\settings.json) records the tweaks the profile actually turned on and how the Guard was set before. Undo turns off only those tweaks (tweaks that were already on stay on) and puts the Guard's switch and share back. Undo everything also clears the profile state.
- **Honesty:** the Guard only acts during a match, so the before/after note says it isn't part of that measurement. If ping got worse, the tab recommends Undo profile and then trying the tweaks one at a time.
- **All five game profiles use the same four tweaks today** (Game Mode, no background recording, adapter never saves power, no update uploading). What really differs per game is the Guard share (70% for the jitter-sensitive football games) and the tip. Nothing game-specific is invented beyond that.

## Phase 8: Reports

- **Hourly tests run inside Laggy, not as a scheduled task.** A timer checks every 5 minutes and runs a test when the last one is at least 55 minutes old. A scheduled task would need its own process and a Laggy_ task to track and remove; the in-app timer needs neither, leaves nothing behind, and can check for a running game right before it starts. The cost: tests only happen while Laggy runs. With the switch on, closing the window keeps Laggy in the tray (same as the Live and Guard switches), and the switch's text says so.
- **What a test is:** 30 pings each to the router and the internet target (RouteTarget), 500 ms apart, at the same time (about 15 seconds). No speed test and no bufferbloat test, so it uses almost no data and never loads the line. Skipped when a game is running or there is no connection; a scheduled test that sees a game start during the 15 seconds is thrown away. The reason for the last skip is shown on the tab. "Test now" runs one on demand (still blocked while a game runs).
- **Storage:** probes\probes.json under %ProgramData%\Laggy\Network, the last 1440 tests (about 60 days of hourly tests).
- **Best hours to play:** per hour of the day, the median of the internet medians and 95th percentiles from tests and watched matches (a match counts with its game-server line), plus average loss. Score = median + half the spread to the 95th percentile + 10 per 1% lost. An hour needs at least 2 samples to be ranked; with fewer than 3 ranked hours the tab says there isn't enough data yet and how many hours are covered. Best and worst three hours are joined into ranges ("20:00 to 23:00"). The worst hours are only called out if they are more than 5 points worse; the text says plainly that ISP busy hours can't be fixed on the PC.
- **Matches against the baseline:** the last 15 saved matches with the Live tab's summary, plus a comparison of the match's router line with the baseline's router line (meaningful change rule from Phase 1, or 1 point more loss). Router slower than the baseline means something on the home network was busy. Without a baseline, the tab explains how to set one on Diagnose.
- **Export:** JSON (tests, matches and diagnostics snapshots, every field) and CSV (one row per test line and per match target: kind, time, hour, game, target, median, p95, jitter, loss, spikes) through a Save dialog. Invariant culture, so the CSV numbers use dots.
- **Live result on this PC (2026-11-12 16:19):** one test, internet 29 ms median, 0% lost.

## Phase 9: Polish

- **Settings live on the Reports tab** ("Data and settings"): which background features are on (Watch my matches, Bandwidth Guard, Hourly tests) and what they cost during a game, the data folder, the network config (with how many games are unverified, or the reason an edited file couldn't be read), and "Delete measurements". The switches themselves stay on their own tabs, next to what they explain. No separate settings page: everything is in one place.
- **Delete measurements** removes snapshots (including the baseline), matches, hourly tests, region history and tweak trials. It never touches settings, the config, the Guard check or the Guard journal, so nothing Laggy changed in Windows is forgotten. It asks first and says it can't be undone.
- **Hard-rule review:**
  - No game process is opened: there is no OpenProcess, ReadProcessMemory, MainModule, .Handle, GetProcessById, WinDivert or hooks anywhere in the module. Games are found by name from one process snapshot.
  - Everything Laggy creates is named Laggy_: Laggy_Guard_*, Laggy_GuardCheck_*, Laggy_DSCP_*, and the ETW session Laggy_NetMonitor. The one exception is the Windows-defined "Do not use NLA" value; it is backed up like any tweak.
  - Undo everything now also runs the Guard cleanup when only a Guard check was ever run, because a cut-off check can leave Laggy_GuardCheck_ policies.
- **Fixes from the simplify pass:**
  - QoS commands now use Windows PowerShell from System32 through the shared `Shell.PowerShell`. Before, plain `powershell.exe` came from PATH, so an elevated Laggy could have run a planted copy. Progress output also no longer leaks into error messages.
  - The Delivery Optimization cap uses the shared `Reg` helpers and removes the policy key again when Laggy created it.
  - One process snapshot (1.5 s cache) now serves the Guard, Live and game detection, instead of up to two full snapshots a second during a match.
  - The tray tooltip only reaches Explorer when its text changes.
  - The hourly timer reads the probe file once, not every 5 minutes.
  - The Guard's leftover check at launch runs off the UI thread.
- **Left as is (noted by the review, not worth the risk now):**
  - The run/cancel button code is shared by four tabs but written out in each.
  - Undo everything knows about the Guard directly.
  - The ETW callback allocates per packet.
  - Guard policies are created through PowerShell rather than CIM.
  - The Live tab rebuilds its "Now" section every second while visible.
  - None of these breaks a hard rule. The ETW and Live costs only grow during long matches with the Live tab open.
- **Tests:** 126 unit tests cover:
  - stats, config parsing and versioning
  - backup and restore of DSCP and Guard policies (create, remove, leftovers after a crash, failed removal kept in the journal)
  - DNS netsh commands, spike rules, region scoring
  - tweak verdicts, profiles, best hours, CSV/JSON export
  - hourly-test skips, and what Delete measurements keeps

## Boost: extras and best server (2026-11-13)

- **Best server, found not forced (owner's choice):** after its changes, Boost runs the Regions test for each game in My Games (the AWS data centres as a guide when none is known) and shows the best region with how to pick it in the game. Laggy can't move a game onto a server: matchmaking decides, and forcing it would need a VPN relay or blocking servers, which hard rule 1 bans. Results go into the Regions history like a normal test.
- **Low-impact extras, kept only if not worse (owner's choice):** Boost also tries the power plan and "no interrupt moderation" on top of the profile tweaks, measures, and turns them back off when the trial verdict is Worse. The power plan is skipped on PCs with a battery. Placebo-risk tweaks stay out of Boost.

## Servers tab: server lock (2026-11-13)

- **Owner's call, against the earlier "found not forced" decision:** the owner wanted eFootball to stay on near servers (Madrid at 25 ms instead of Singapore or Columbus). Hard rule 1 now has one narrow exception for this: Windows Firewall rules, nothing else. Tools that do this with WinDivert (packet interception) stay banned.
- **Only servers Laggy saw.** The list is the live monitor's learned servers (ETW, UDP peers) for each game. Laggy can't know a game's server list in advance, so a server shows up only after you play on it. "Only this" covers that gap: after each match, newly seen servers are blocked too.
- **Judged by real ping, not place.** GeoIP put an AWS Global Accelerator address in "Seattle", but it answers in 39 ms from Algeria. The tab pings every server (3 pings, 1 a second) and "Block slower" uses those numbers. Servers that don't answer ping are never blocked by the limit.
- **UDP only, /24 ranges.** Logins and menus run over TCP, so they keep working. A blocked server takes its /24 with it (servers come in blocks), unless a server you keep is in that /24.
- **Never during a match.** Blocking the server of the match you're in drops it (and can count as a quit), so a change made while the game runs is saved and applied when the game closes.
- **A normal catalog tweak (`net.serverlock`).** Capture is empty because the rules are Laggy's own; undo deletes them. The picks are written into the rule's description, so IsApplied knows whether the rules match the current picks.

## Live: game packets (2026-11-13)

- **Real traffic, not ping.** Ping to Google-hosted game servers loses 13-20% of replies at night while UDP lookups to Google lose none, so ping loss alone can't say whether the line drops game data. The live monitor now times every UDP packet between the game and its server through the same ETW session (kernel UDP events, their own timestamps; no contents, nothing opened in the game).
- **Stall = four missed packets, at least 150 ms.** The normal rate is the match's median packets per second. A gap longer than four packet intervals (never under 150 ms) is a stall the player feels. Seconds with no packet at all (menus, match over) aren't judged.
- **No opponent filter.** In eFootball's server modes the opponent connects to Konami's server, so their address and connection are never visible; in P2P modes blocking a peer mid-connect means a disconnect penalty. Not built.

## Servers tab: block TCP matches (2026-11-14)

- eFootball can run a match three ways: peer to peer, through a Konami server over UDP, or through a Konami server over TCP. Players report the TCP relay as the laggiest, and block server TCP ports 30000-35000 so matches fall back to UDP (r/eFootball post, 2024, quoting a Telegram group). Not confirmed by Konami, so the ports live in `network-config.json` as `tcpBlock` with `"verified": false` (config version 3).
- Tweak `net.notcpmatch`: one outbound TCP block rule per exe path in My Games whose name matches the game's exes, named `Laggy_NoTcpMatch`. Owner-approved as a second firewall exception to hard rule 1. Undo deletes the rule.
- The switch lives on the Servers tab and refuses to change while the game runs, so a TCP match in progress isn't cut.
- The ports string is checked against a plain port-list pattern before it reaches netsh, because the config is user-editable.

## Live: one session per match (2026-11-14)

- Before, the whole time a game was open was one "match", with one graph, and the server was re-picked every 15 seconds from total packet counts, so the old server of the last match could stay on screen.
- Now `MatchDetector` reads the game's UDP packet counts per address every 2 seconds. A match starts after 2 checks in a row with at least 20 packets a second to one server, and ends after 5 checks (10 seconds) under 3 a second. Each match gets its own session, graph (time from 0) and server. Between matches there are no pings and the last graph stays on screen, stopped.
- The thresholds are a first guess: menus and matchmaking probes are expected to stay well under 20 a second, but this was not measured on eFootball yet. The start log line records the server's rate, to tune them.
- Without ETW (no administrator rights) the old behaviour stays: the whole time the game is open is one match.

## Servers tab: region lock (2026-11-14)

- Goal: every eFootball match on the closest server (Madrid, about 28 ms here, against 52 ms for Turin), from the first match. The server lock only blocks servers Laggy has already seen, so each new far server cost one bad match.
- How: `net.regionlock` downloads Google's published list (www.gstatic.com/ipranges/cloud.json) when turned on, and adds `Laggy_RegionLock` rules that block eFootball.exe's outgoing UDP to every Google Cloud region except `regionLock.allow` (europe-southwest1). Ranges are merged (about 490), 100 per rule. Only outgoing is blocked: replies are stateful, so nothing comes in without it.
- Left alone on purpose: TCP (logins, menus, store), Google's `global` scope (shared load balancers), every non-Google address. The Amazon addresses seen in matches (Tokyo, and 166.117.x, which is AWS Global Accelerator) look like matchmaking probes; blocking them could break matchmaking itself.
- The saved copy of the list (Network\gcp-ranges.json) stamps the rule description with its syncToken, so the switch reads On only for rules built from that copy. If Google can't be reached, the saved copy is used.
- Unverified: that Konami runs match servers only on Google Cloud. If a match still lands outside Madrid with the lock on, the Live tab shows the server; that is the evidence to extend the lock to AWS.


## Region lock: Amazon servers too (2026-11-14)

- **Why:** with only Google blocked, a match landed on Amazon Milan (18.102.169.132, eu-south-1). Athens (75.45.131.150) and Lagos (96.0.44.31) were Amazon Local Zones seen earlier. So Konami runs match servers on both clouds.
- **How:** `regionLock.blockAws` lists Amazon regions. Their EC2 ranges, from https://ip-ranges.amazonaws.com/ip-ranges.json (saved as `aws-ranges.json`), go into the same `Laggy_RegionLock` rules. Spain (eu-south-2) is not listed.
- **Left open:** Amazon's GLOBAL ranges (Global Accelerator: 3.33.x, 166.117.x) and Tokyo 35.76.243.83, which looked like matchmaking, and the game's TCP 443 to us-west-2 (login/API).
- **Rule description** now carries both list stamps, so the switch shows Off until it is turned on again with the new lists.
- **Unverified:** that blocking these regions never breaks matchmaking. Measured on this PC: Madrid 27-35 ms, Turin 55 ms; Amazon Milan doesn't answer ping.
- **Live:** when the server doesn't answer ping, the Live tab now says that the graph's ms is the internet target, not the game.

## Peer to peer and missed matches (2026-11-27)

- **Evidence (log.txt, 2026-11-26 21:29):** the server lock blocked 34.175.54.0/24 (Madrid). eFootball picked 34.175.54.15 anyway; Laggy saw only the server's half of the stream (50 packets a second, against 108 in a normal match), the game gave up after 18 seconds and played the next 25 minutes some other way that the UDP-only detector never saw. Same pattern: the lock also held opponents' home lines (Tunisie Telecom, GVA Côte d'Ivoire) and Amazon Global Accelerator relays (3.33.x, 99.83.x, 166.117.x), because "only this server" blocked every address seen in a match, and in eFootball's peer-to-peer modes (Quick Match, Friend Match 1v1, per Konami's online-match page) that address is the opponent.
- **Server lock never blocks opponents or relays.** `Peers.Of` sorts an address into server, relay (Amazon's GLOBAL ranges from the saved `aws-ranges.json`) or player (a GeoIP organisation that isn't a hosting company). Only servers go into `Laggy_ServerLock`, whatever the picks say; the Servers tab marks the others "Never blocked". An address with no place yet counts as a server, as before. The hosting-company word list is a heuristic: an unknown host counts as a player, which only means it isn't blocked.
- **Rules from an older Laggy are rebuilt at launch** when they don't match the picks any more, so the old blocks on opponents go away before the next match.
- **Live sees every match:** each address keeps its own steady-stream streak (two streams side by side, peer and relay, used to reset each other), TCP outside ports 80/443 counts too (a match pushed onto a TCP relay), and a match whose stream moves to another address stays one match ("moved"). The Live tab and saved sessions say whether the other end was a game server, a relay or a peer-to-peer opponent, and whether the match ran over TCP.
- **Not done, on purpose:** Laggy can't make a match peer to peer. The game mode decides (Quick Match and Friend Match 1v1 are P2P; Division and events use Konami's servers). Router UPnP/NAT isn't touched.

## eFootball launch button (2026-12-10)

- **One click on the Dashboard** (and in the tray menu) gets the PC ready and starts eFootball. First launch: the eFootball profile tweaks, after a restore point, undone by Undo profile. Every launch: Bandwidth Guard, the live match check and the timer hold, each turned on only if it was off and put back when the game closes. Nothing is blocked; the region lock stays a separate choice.
- **Started through Steam, not as administrator:** the config's `launch` link (`steam://rungameid/1665460`) is handed to `explorer.exe`, so Steam and the game run as the signed-in user. Only a plain `steam://rungameid/<digits>` link is accepted, because the config is user-editable.
- **The game is found by process name every 5 seconds**, as everywhere else. The session ends when the game closes, or after 5 minutes if it never appears. A session left by a Laggy that closed mid-game is picked up at the next launch.
- **Stop (owner-approved, 2026-12-10).** While the game starts or runs, the button turns into Stop. Before the game appears, Stop turns the session boost back off at once; a game that still turns up within the 5 minutes is asked to close. While the game runs, Stop asks first, then sends its windows WM_CLOSE, the same as Alt+F4. No handle to the game process and no forced close: the game may ask the player to confirm, and Stop can be clicked again.
- **Light while playing:** the card's animations stop while it isn't on screen, nothing animates while the game runs, and Windows' "Animation effects" setting turns them all off.

## Servers tab: no detours (2026-12-13)

- **Evidence (log.txt, 2026-12-11 to 12-13):** with the region lock on, far matches still happened. Konami picked Milan (34.154.x) or Lappeenranta (35.228.0.120); the game connected to it over TCP for about 15 seconds, then played the match through an Amazon Global Accelerator relay (3.33.154.237, 13.248.162.144, 99.83.207.200, 166.117.135.250; all in Amazon's GLOBALACCELERATOR ranges). The relay answers ping in about 29 ms because that ping stops at Amazon's nearest entry point; the far server behind it isn't in that number. That fits the owner's report: "ping 22-30 ms but the game feels slow". Relay matches went from 1-2 a day to 7, 3 and 4 a day on Dec 11-13.
- **Owner's call (2026-12-13):** close those paths. `net.nodetour` adds `Laggy_NoDetour` rules, scoped to the exe of each game with a region lock: outgoing UDP to Amazon's Global Accelerator ranges (service GLOBALACCELERATOR only, not every GLOBAL range, so CloudFront and the rest stay open), and outgoing TCP to the ranges the region lock blocks, every port except 80 and 443 (logins, menus, store). Same published lists as the region lock; the description carries both list stamps.
- **Separate switch, not part of the region lock,** so it can be tested and undone alone.
- **Unverified:** what eFootball does when a far match can't connect at all (find another match, show an error, or count a disconnect), and whether matchmaking itself uses Global Accelerator over UDP. The earlier "relays look like matchmaking probes" note was a guess. If matchmaking stops working with the switch on, that is the answer: turn it off.
- **Server lock unchanged:** it still never blocks relays or opponents. The Servers tab's relay rows now say "Block with No detours" or "Blocked by No detours".

## Live: match reports (2026-12-13)

- **Why:** the owner wants every eFootball session recorded in full so it can be studied later (by Claude in a dev session) to improve Boost and find new problems. log.txt only had one line per event, and matches under a minute (failed connects, the 15-second TCP tries before a relay) were never saved.
- **What:** while a game is open, `MatchRecorder` fills one report, `Network\match-reports\<opened>-<game>.json`: Laggy version, measured upload, the `net.*` tweaks that were on when the game opened, every event (watching, restarted, match started/moved/over, what the server is), every match (the session summary, short ones included) with a per-second timeline (ping to router, ISP, server, internet; game packets in and out; longest gap; heavy app), and the 60 busiest addresses the game talked to, with packet counts and the cloud region from the saved Google and Amazon lists.
- **Light and private:** it reuses the counts and pings the live monitor already takes (no new pings, no new lookups). The region comes from the saved lists, offline: no address goes to ipinfo.io that didn't before. Written after each match (off the loop thread) and when the game closes; the last 100 reports are kept; Delete measurements removes them.
- **Not in it:** FPS (only logged by the overlay to log.txt every 30 s, when it is on) and connections the firewall blocked (ETW counts only traffic that happened).

## Boost and play, tunnels, fuller match reports (2026-12-13)

- **Evidence:** the 19:29 Madrid match (3 bars) ran through Mudfish. It routed Google Cloud (34.128.0.0/10) to its TAP adapter ("TAP-Win32 Adapter V9"), so the server answered in 49-83 ms instead of the usual 18-30. Laggy missed it twice: "tap-win32" wasn't in the VPN word list, and VPN detection only looked at the route to 8.8.8.8, which Mudfish left alone.
- **Tunnel check per match:** `AdapterProbe.PathTo(server)` asks Windows (GetBestInterface) which adapter reaches the match server. A VPN-named adapter, or any adapter other than the internet one, is a tunnel. Saved in the session (`routeVia`, `tunnel`), the match report and log.txt. Owner's call: no warning, it's only recorded.
- **Internet ping every second during matches,** even when the server answers, so a report can tell a slow route to the server from a slow line. One more ping a second (hard rule 8).
- **FPS in the report:** the overlay passes its reading to the live monitor; each report second carries FPS and 1% low when the reading is under 2 seconds old.
- **Boost and play (owner's call):** the Launch button is now "Boost and play". It also turns on the game overlay for the session (back off when the game closes), and closes Laggy's window to the tray once the game starts. The overlay shows the server and its ping. The eFootball profile (config version 7) now includes `net.regionlock` and `net.nodetour`, so the first Boost and play turns them on and Undo profile turns them off.
- **Not possible, said plainly:** Laggy can't pick the opponent or force Konami's matchmaking, so "5 bars every match" can't be guaranteed. What it can do is keep the server Madrid, keep the path direct and the line quiet, and record each match so the next problem can be found.
- **Card art:** the Boost and play card shows eFootball's banner from the player's own Steam cache (`appcache\librarycache\<appid>\...\library_hero.jpg`), behind a scrim in the card colour; nothing is downloaded or shipped. No art, plain card.
- **RAM ring:** changes glide (exponential ease-out) and the number counts with them; a drop of 3 points or more (Boost) leaves a fading trail over the freed part. Off with Windows' animation effects.

## Home and About (2026-12-13)

- **Owner's call:** Dashboard and Community are one page, **Home**, the first page. On top: the eFootball card, memory Boost, how late Windows wakes up, startup apps, storage, the health check and tweaks by area. Under them, the community (its bar, then the feed), all in one scroll. The tiles hide while a post or the review queue is open. Home isn't immersive: the sidebar keeps its full width.
- **About** (last in the sidebar) has the rest: This PC, Protection, the one-click setups (including Undo everything), Processes and Bigger wins outside Windows.
- Both pages come from `DashboardPage` (`about` flag); Home is `CommunityPage` hosting it. The community's unread dot now sits on Home.

## Home as a social layout (2026-12-13)

- The community bar (sign in, search, Create post) is pinned at the top of Home, and the feed is the centre column, so posts are the first thing on the page.
- The dashboard cards go in the side columns. Big window (1380 px of page and up): Boost and play, restart bar, RAM boost, timer, startup and storage on the left; account, feeds, health check, tweaks by area and the posting rules on the right. Medium (900 px and up): all of them in the right column. Narrow: they fold into a "Your PC" panel above the feed, closed by default.
- Home is immersive again (sidebar as an icon rail, no page header), so the three columns have room.
- The timer card puts its reading under the title when the card is narrower than 440 px, and the tweaks-by-area meters are slimmer, so both fit a 320 px column.
- Search caret: the Pill text box template applied Padding to its border as well as to the text, so the text started 28 px right of the hint. The border no longer takes Padding, and the search hint moves by the padding instead.

## Match window (2026-12-13)

- Boost and play now swaps the main window for a small match window (`UI/MatchWindow.cs`). Before this, it only closed the main window, and the FPS overlay was the only thing left on screen. A full-screen game hides that overlay, so nothing showed.
- The window shows the match status and its clock, the server city (green in the preferred region, amber elsewhere), the address and UDP/TCP, the live ping graph (router, ISP, main target), ping now, median, jitter, loss, spikes, FPS with its 1% low, game packets with stalls, and the latest spike's cause. Everything comes from the live monitor. There is no estimate of eFootball's own signal bars, because nothing measures them.
- It opens at the top right of a second screen when there is one, since a full-screen game covers the first. It never takes focus from the game, and it closes when the game session ends. It has Open Laggy and Close the game buttons.
- If Laggy restarts while a launch session is still running, the window opens again.

## What the first three match reports said (2026-12-13)

- 19:29, version 1.8.1: Madrid 34.175.8.239 over TCP (a relay), with No TCP match on. Ping median 49 ms, 95th percentile 81 ms. In the last 3 minutes the ping climbed to 80 ms and there were 34 gaps over 100 ms in the game's packets. This was the bad match. The report didn't record the relay's port, so it is unknown whether `tcpBlock` (30000-35000) covers it.
- 21:39 and 22:10, versions 1.8.3 and 1.8.5: Madrid over UDP. Ping medians were 26 and 35 ms, jitter under 1 ms, no stalls, longest packet gaps 121 and 96 ms, and router and ISP were clean. This is as good as this line gets; there was nothing to tune.
- In those two matches, 5.5% of the pings to the Google server were lost, while 8.8.8.8 lost under 1%. In the seconds with a lost ping, the game's packets arrived on time: the median gap was 39 ms, the same as the rest of the match. So the server drops pings; it isn't lag. Laggy still counted each lost ping as a "server spike": 55 and 46 false spikes per match. Fix: a lost ping to the game server counts as a spike only when the game's packets were late that same second, or when packet timing isn't known yet (`SpikeRules.LostPingIsLag`). The match window no longer shows that loss in red while the packets are fine.
- A TCP match now logs its server port or ports from Windows' TCP connection table (`IPGlobalProperties`, the same thing netstat shows; no game access), so the next relay match shows whether `tcpBlock` needs another range.
- FPS: medians of 180 and 235, with 1% lows above 150. The dips under 60 fall in the first 40 seconds (kickoff) and the last seconds, so they are cutscenes, not gameplay.


## eFootball feels slow at a good ping (2026-12-23)

- The owner reports slow, heavy play even at 17-19 ms, with the opponent looking faster. The match reports agree that ping isn't the cause: the same complaint came with clean Madrid matches.
- Steam threads from 29 September and 8 October 2026 (eFootball v6.1.0) describe matches in slow motion with delayed controls while the FPS counter looks normal. Players say Efficiency Mode on eFootball.exe, or Hyper-Threading off, fixes it. One player wrote "Still not fixed" on 5 November. No Konami statement was found.
- Laggy's "High CPU priority" is the opposite of that fix, and it was on for eFootball on the owner's PC. My Games now has an eFootball-only switch that starts it at Low priority instead (`CpuPriorityClass` 1). Efficiency Mode also sets EcoQoS, which needs a handle to the game, so Laggy doesn't.
- Not proven on the owner's PC. The game's packet rate can't show it: eFootball sent 54 packets a second in nearly every match since 16 November, and the server sends 54 too.

## 2026-12-23: Laggy carries its own Cloudflare WARP tunnel (net.warp), hard rule 1 relaxed
Measured at evening peak: raw path to the Madrid eFootball servers ~50 ms / 5-7 ms jitter; through Cloudflare WARP ~18 ms / <1 ms jitter, 0% loss (same servers, 50 pings each). Only WARP's entry reaches them fast from this line. Owner required the fix to live inside Laggy and be shareable (no separate app), and approved reversing the no-driver/no-VPN rule. Implementation: generate a WireGuard X25519 key (BouncyCastle), register a free WARP account via Cloudflare's client API (wgcf method, no third-party binary), bring the tunnel up/down with the bundled signed wireguard.exe (/installtunnelservice), tunnel named Laggy_WARP. Reversible (Undo removes it), honest (measured), never touches game files/packets. Open caveat: eFootball/Konami VPN policy unverified (ban risk judged low, not zero). Next: port/endpoint optimizer that locks to the fastest Cloudflare entry.

## The gaming look (2026-12-24)

- **Owner's call:** the whole app follows an NFT dashboard picture the owner chose: plum background, notched cards with the art inside, round buttons, an icon rail, one yellow accent. Home and Game Booster were approved as drawings first. The type is Outfit (shipped, SIL Open Font License) and the icons are Phosphor (MIT). It replaces the Windows 11 look and the Windows accent colour.
- **Home** is games only: the cards, Match history and the chosen game big with its start button. The community has its own page again, and the old Home tiles are on **This PC** (Settings section), so "Home and About" and "Home as a social layout" above no longer apply. Memory Boost, the timer hold and the FPS counter are cards on Game Booster.
- **Boosted / Normal** at the top sets how every game starts; a card's bolt changes one game. eFootball Boosted is the full Boost and play session. Any other game Boosted frees memory and old temporary files first. Both start through Steam or Explorer, never as administrator.
- **Real numbers only:** the ping is the match server's own, the FPS is the median of the last recorded match, hours come from the player's Steam files. A game that was never measured says "No fps".
- **Art** is read from the player's own Steam cache at run time; nothing is downloaded or shipped. Other games get colours from their icon.
- **Flags** are flag-icons artwork (MIT). A first set was cut from one sheet and 237 of 257 had the wrong name, so each one is now rendered by name and `LibraryTests` checks the colours.
- **Pages in design units:** Home and Game Booster are laid out at 1200 x 812 and scaled to the window (`StagePage`). Under 1000 units they become one column.
- **Self-test in parts:** `--selftest <out> [pages] [Network tabs]`, so parts can run side by side.

## Notifications, match history and playback (2.1.0, 2026-12-24)

- **Notifications** sit behind the bell on every page: likes, comments, "@Name" replies and later comments on a post you commented on, plus changes waiting for a restart. The list is read at startup, when Community opens and every 3 minutes while the window is on screen, never while a game runs. The database needs `Community/upgrade-notifications.sql` once; without it only comments on your own posts show, as before.
- **Match History** is its own page and shows every saved session file, not the last 200. Files are read once per run. Damaged files are counted on the page, not hidden.
- **Community videos** are downloaded, then played (`VideoCache`, 300 MB at most): WPF's player refuses https links.
- **`win.mediatasks`** puts back the MMCSS task entries that some stripped Windows editions (ReviOS on the owner's PC) lack. Without "Playback", no app that uses Windows' own player works (error 1550). The values are Microsoft's. Only missing entries are added, and undo removes only those.
- **Memory cache:** the limit now means the size of the cache, not free memory, because that is how the owner read it. It is emptied at most once a minute. **Smart boost** acts above 75% (90% was almost never reached) and after a game closes.
- **Tall card** on Home and Game Booster keeps a fixed width (392 units); the column beside it gets the rest.
- **Network Optimizer** has no "Advanced tools" switch any more: the tools are always under Boost.

## Opening quickly (2.1.0, 2026-12-24)

- **Window first.** A normal start shows the window before the tray icon, Guard, live monitor and the other helpers start. The games are read while the window is built, several files at a time, and the first picture waits up to half a second for them.
- **From the tray:** when Laggy starts with Windows, the window is built 15 seconds later (not while a game runs), so opening it only has to show it. A second start wakes the running copy before WPF loads (`Program.cs`). Nothing is drawn again when nothing changed.
- **Freeing memory skips Laggy itself.** It used to push Laggy's own window out of memory.
- **The installer build is compiled ahead** (ReadyToRun). On its own it made no measurable difference on the owner's PC, where the files were already in memory.
- **Measured** on the owner's PC with a copy of the real data, not administrator, three runs each in turns: games on screen after 1.34-1.50 s before, 0.93-1.00 s after. Opened from the tray for the first time (one run each): 1.7 s before, 0.13 s after. `--starttest` measures a start and closes; every start writes a "Start:" line to the log.
- **Leftover Guard policies:** 906 journal entries (9 different ones) made a PowerShell command longer than Windows allows, so the clean-up failed at every start. Each policy is now removed once, in parts, and one that is already gone counts as removed.

## The setup window (2.1.0, 2026-12-24)

- **Same look as the app**, asked for by the owner: install, update and remove share one window with the plum surface, a notched card and Outfit. It replaces the Windows 11 dialog look (Mica, light mode, the Windows accent colour).
- `Theme.cs`, `Ph.cs` and `NotchCard.cs` are compiled into both programs, so the two can't drift apart. Keep those three free of anything else from the app.
- **The gauge is the progress meter:** its needle follows the real progress of the job and stays where a failed job stopped. The steps listed are the ones `Installer` reports.
- A failed job now has **Back**, so "Put back every change" can be turned off without starting again.
- `-p:SetupPreview=true` builds a setup program that only saves a picture of every page (`LaggySetup.exe <folder>`). `build-installer.ps1` never sets it.
- **Round corners (2.1.1):** the window cuts everything inside it to its rounded shape (`MainWindow.Trim`), because Community's own background covered the bottom right corner. The self-test fails when any page draws in a corner.
- **Notification menu (2.1.2):** it opens beside the bell and points at it (`NotificationPanel.Place`), and follows the bell when the window changes size. Before, it sat at the bottom of the page, level with the profile picture.
