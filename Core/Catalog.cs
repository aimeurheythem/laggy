using Microsoft.Win32;

namespace Laggy;

/// <summary>
/// Every tweak Laggy offers. Each one says what it really does and how much it really helps
/// ("Impact"), and is undone by putting back exactly what was there before.
/// </summary>
internal static class Catalog
{
    private const string Mouse = @"Control Panel\Mouse";
    private const string Keyboard = @"Control Panel\Keyboard";
    private const string Desktop = @"Control Panel\Desktop";
    private const string Access = @"Control Panel\Accessibility\";
    private const string PriorityControl = @"SYSTEM\CurrentControlSet\Control\PriorityControl";
    private const string Multimedia = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
    private const string MmGames = Multimedia + @"\Tasks\Games";
    private const string Kernel = @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel";
    private const string GameStore = @"System\GameConfigStore";
    private const string GameBar = @"Software\Microsoft\GameBar";
    private const string Graphics = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    private const string DeviceGuard = @"SYSTEM\CurrentControlSet\Control\DeviceGuard";
    private const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
    private const string Advanced = Explorer + @"\Advanced";
    private const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string Policies = @"SOFTWARE\Policies\Microsoft\Windows";
    private const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";

    private static RegChange U(string path, string name, object? on, object? def) => new(RegistryHive.CurrentUser, path, name, on, def);
    private static RegChange M(string path, string name, object? on, object? def) => new(RegistryHive.LocalMachine, path, name, on, def);
    private static ServiceChange Svc(string name, int def, bool delayed = false) => new(name, 4, def, delayed);

    private static readonly NicChange NicPower = new(new Dictionary<string, string>
    {
        ["*EEE"] = "0", ["EEELinkAdvertisement"] = "0", ["AdvancedEEE"] = "0", ["EnableGreenEthernet"] = "0",
        ["GreenEthernet"] = "0", ["*SelectiveSuspend"] = "0", ["PowerSavingMode"] = "0", ["ULPMode"] = "0",
        ["EnableSavePowerNow"] = "0", ["AutoPowerSaveModeEnabled"] = "0", ["*DeviceSleepOnDisconnect"] = "0",
    }, neverPowerOff: true);

    private static readonly NicChange NicInterrupts = new(new Dictionary<string, string> { ["*InterruptModeration"] = "0" }, neverPowerOff: false);
    private static readonly MsiChange GpuMsi = new(DisplayClass);

    private static bool? _compressionOff;
    private static bool CompressionOff() =>
        _compressionOff ??= Shell.PowerShell("(Get-MMAgent).MemoryCompression").Output.Contains("False", StringComparison.OrdinalIgnoreCase);

    public static readonly Tweak[] All = Build();

    private static Tweak[] Build() =>
    [
        // ------------------------------------------------------------------ Input & latency
        new()
        {
            Id = "input.mouse", Category = Category.Input, Impact = Impact.High, Live = Laggy.Live.Mouse,
            Title = "Raw mouse input (no acceleration)",
            Description = "Turns off \"Enhance pointer precision\". The cursor moves exactly as far as your hand does at any speed, so your aim becomes muscle memory. Games with raw input already ignore it; menus, older games and the desktop don't.",
            Changes = [U(Mouse, "MouseSpeed", "0", "1"), U(Mouse, "MouseThreshold1", "0", "6"), U(Mouse, "MouseThreshold2", "0", "10")],
        },
        new()
        {
            Id = "input.keyboard", Category = Category.Input, Impact = Impact.Low, Live = Laggy.Live.Keyboard,
            Title = "Fastest key repeat",
            Description = "Shortest wait before a held key repeats and the fastest repeat rate. A single press is already instant; this makes held keys respond right away.",
            Changes = [U(Keyboard, "KeyboardDelay", "0", "1"), U(Keyboard, "KeyboardSpeed", "31", "31")],
        },
        new()
        {
            Id = "input.sticky", Category = Category.Input, Impact = Impact.Low, Live = Laggy.Live.Accessibility,
            Title = "No Sticky Keys pop-ups mid-game",
            Description = "Pressing Shift five times (or holding it) no longer throws you out of the game to ask about Sticky Keys or Filter Keys. The features themselves still work from Settings.",
            // Bit 0x4 is "the keyboard shortcut is active" for Sticky, Filter and Toggle Keys.
            Changes =
            [
                new FlagBitChange(RegistryHive.CurrentUser, Access + "StickyKeys", "Flags", 0x4, set: false, fallback: 510),
                new FlagBitChange(RegistryHive.CurrentUser, Access + "Keyboard Response", "Flags", 0x4, set: false, fallback: 126),
                new FlagBitChange(RegistryHive.CurrentUser, Access + "ToggleKeys", "Flags", 0x4, set: false, fallback: 62),
            ],
        },
        new()
        {
            Id = "input.foreground", Category = Category.Input, Impact = Impact.Low,
            Title = "The game in front gets more CPU time",
            Description = "Windows gives the window you're using longer, three-times-bigger turns on the processor than background programs (Win32PrioritySeparation = 0x26).",
            Changes = [M(PriorityControl, "Win32PrioritySeparation", 0x26, 2)],
        },
        new()
        {
            Id = "input.mmcss", Category = Category.Input, Impact = Impact.Low, After = After.Restart,
            Title = "Games get top multimedia priority",
            Description = "Raises the CPU, GPU and disk priority Windows' multimedia scheduler (MMCSS) gives to games, and keeps only 10% of the CPU reserved for background work instead of 20%.",
            Changes =
            [
                M(Multimedia, "SystemResponsiveness", 10, 20),
                M(MmGames, "GPU Priority", 8, 8), M(MmGames, "Priority", 6, 2),
                M(MmGames, "Scheduling Category", "High", "Medium"), M(MmGames, "SFIO Priority", "High", "Normal"),
            ],
        },
        new()
        {
            Id = "input.hpet", Category = Category.Input, Impact = Impact.Medium, After = After.Restart,
            Title = "Undo forced HPET and platform tick",
            Description = "Old tweak guides force Windows onto the HPET clock with bcdedit, which makes every timer read slower and adds latency. This removes those settings so Windows picks the fast clock itself. If they were never set, this is already on.",
            Changes = [new BcdChange("useplatformclock", null), new BcdChange("useplatformtick", null)],
        },
        new()
        {
            Id = "input.globaltimer", Category = Category.Input, Level = Level.Advanced, Impact = Impact.Low, After = After.Restart, MinBuild = 22000,
            Title = "Global timer resolution",
            Description = "Windows 11 only gives a fine timer to the program that asked for it. This brings back the old behaviour: when any program (or Laggy's Game Booster) asks for 0.5 ms, everything gets it.",
            Changes = [M(Kernel, "GlobalTimerResolutionRequests", 1, null)],
        },
        new()
        {
            Id = "input.dynamictick", Category = Category.Input, Level = Level.Advanced, Impact = Impact.Low, After = After.Restart,
            Title = "Steady system timer (no dynamic tick)",
            Description = "Windows normally skips timer ticks when it thinks nothing is happening, to save power. This keeps the clock ticking steadily. Uses a little more power.",
            Changes = [new BcdChange("disabledynamictick", "yes")],
        },

        // ------------------------------------------------------------------ Gaming & GPU
        new()
        {
            Id = "gaming.gamemode", Category = Category.Gaming, Impact = Impact.Low,
            Title = "Game Mode on",
            Description = "Windows pauses Windows Update installs and driver installs while you play and gives the game priority over background work.",
            Changes = [U(GameBar, "AutoGameModeEnabled", 1, null), U(GameBar, "AllowAutoGameMode", 1, null)],
        },
        new()
        {
            Id = "gaming.dvr", Category = Category.Gaming, Impact = Impact.Medium,
            Title = "No background game recording",
            Description = "Stops Xbox Game Bar from silently recording the last minutes of every game, which costs frames and video-encoder time, and stops its pop-ups. Win+G still opens Game Bar.",
            Changes =
            [
                U(GameStore, "GameDVR_Enabled", 0, 1),
                U(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, null),
                U(GameBar, "ShowStartupPanel", 0, null),
                M(Policies + @"\GameDVR", "AllowGameDVR", 0, null),
            ],
        },
        new()
        {
            Id = "gaming.hags", Category = Category.Gaming, Impact = Impact.Medium, After = After.Restart,
            Title = "Hardware-accelerated GPU scheduling",
            Description = "The graphics card schedules its own work instead of the CPU doing it: less overhead and lower latency. Needs a GTX 1000 / RX 5000 / Intel Arc or newer with a recent driver. Required for DLSS Frame Generation.",
            Changes = [M(Graphics, "HwSchMode", 2, 1)],
        },
        new()
        {
            Id = "gaming.windowed", Category = Category.Gaming, Impact = Impact.Medium, MinBuild = 22000,
            Title = "Optimizations for windowed games",
            Description = "DirectX 10/11 games in windowed or borderless mode use the modern \"flip\" presentation: same low latency as fullscreen, with Alt+Tab still instant.",
            Changes = [new DxGlobalChange("SwapEffectUpgradeEnable", "1")],
        },
        new()
        {
            Id = "gaming.fso", Category = Category.Gaming, Level = Level.Advanced, Impact = Impact.Medium,
            Title = "Real exclusive fullscreen (no fullscreen optimizations)",
            Description = "Fullscreen games get the screen to themselves again instead of running as a borderless window. Most noticeable in older DirectX 9/11 games. To do this for one game only, use My Games instead.",
            Warning = "On Windows 11 some modern games run better with optimizations on. If a game feels worse, turn this back off.",
            Changes =
            [
                U(GameStore, "GameDVR_FSEBehaviorMode", 2, null), U(GameStore, "GameDVR_HonorUserFSEBehaviorMode", 1, 0),
                U(GameStore, "GameDVR_FSEBehavior", 2, null), U(GameStore, "GameDVR_DXGIHonorFSEWindowsCompatible", 1, 0),
            ],
        },
        new()
        {
            Id = "gaming.msi", Category = Category.Gaming, Level = Level.Advanced, Impact = Impact.Low, After = After.Restart, Confirm = true,
            Title = "MSI mode for the graphics card",
            Description = "The graphics card signals the CPU with messages instead of shared interrupt lines, which lowers interrupt (DPC) latency. Many AMD and Intel GPUs already use it; many NVIDIA cards don't.",
            Warning = "Boot-level driver setting. If the PC ever fails to start afterwards: hold Shift while clicking Restart, open Safe Mode, run Laggy and undo this.",
            Unsupported = () => GpuMsi.HasTargets ? null : "No graphics card found",
            Changes = [GpuMsi],
        },
        new()
        {
            Id = "gaming.mpo", Category = Category.Gaming, Level = Level.Situational, Impact = Impact.Low, After = After.Restart,
            Title = "Fix flicker and stutter: no multiplane overlay",
            Description = "Turns off multiplane overlay (MPO), a known cause of flickering, black screens and stutter in borderless games and browsers on some NVIDIA and multi-monitor setups. Only use it if you have those problems.",
            Changes = [M(@"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", 5, null)],
        },
        new()
        {
            Id = "gaming.vbs", Category = Category.Gaming, Level = Level.Tradeoff, Impact = Impact.High, After = After.Restart, Confirm = true,
            Title = "Turn off Memory Integrity and VBS",
            Description = "Virtualization-based security runs part of Windows inside a hypervisor and can cost 5-15% FPS in some games. Microsoft's own gaming guide lists turning it off as an option.",
            Warning = "Security trade-off: this removes protection against kernel-level malware and vulnerable drivers. Some anti-cheats (e.g. FACEIT, Vanguard on some PCs) may ask for it back. Not possible if your organisation locks it.",
            Changes =
            [
                M(DeviceGuard + @"\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled", 0, null),
                M(DeviceGuard, "EnableVirtualizationBasedSecurity", 0, null),
            ],
        },

        // ------------------------------------------------------------------ CPU & power
        new()
        {
            Id = "power.plan", Category = Category.Power, Impact = Impact.Medium,
            Title = "Laggy Ultimate power plan",
            Description = "Creates and switches to a copy of Windows' hidden Ultimate Performance plan, with every CPU core awake at full speed and no USB, PCIe or disk power saving. The CPU no longer slows down between frames.",
            Warning = SystemInfo.HasBattery ? "This PC has a battery: the plan uses more battery and runs warmer. Undo it when you're not gaming." : null,
            Changes = [new PowerPlanChange()],
        },
        new()
        {
            Id = "power.usb", Category = Category.Power, Impact = Impact.Low,
            Title = "USB devices never sleep",
            Description = "Turns off USB selective suspend in the active plan, so your mouse, keyboard and headset never need to wake up first.",
            Changes = [new PowerChange(Power.Usb, Power.UsbSuspend, 0, 1)],
        },
        new()
        {
            Id = "power.throttling", Category = Category.Power, Impact = Impact.Low,
            Title = "No power throttling",
            Description = "Windows stops slowing down programs it thinks are in the background (voice chat, overlays, launchers, a game on a second screen).",
            Changes = [M(@"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 1, null)],
        },
        new()
        {
            Id = "power.parking", Category = Category.Power, Level = Level.Advanced, Impact = Impact.Low,
            Title = "All CPU cores stay awake",
            Description = "Turns off core parking in the active plan, so threads never wait for a sleeping core to wake. (Already part of the Laggy Ultimate plan.)",
            Changes = [new PowerChange(Power.Processor, Power.CoreParkingMin, 100, 10)],
        },
        new()
        {
            Id = "power.aspm", Category = Category.Power, Level = Level.Advanced, Impact = Impact.Low,
            Title = "PCI Express link stays at full power",
            Description = "Turns off PCIe link power saving in the active plan, so the graphics card and NVMe drive never have to wake their link.",
            Changes = [new PowerChange(Power.Pci, Power.Aspm, 0, 1)],
        },
        new()
        {
            Id = "power.compression", Category = Category.Power, Level = Level.Situational, Impact = Impact.Low, After = After.Restart,
            Title = "No memory compression (16 GB+ RAM)",
            Description = "Windows stops compressing memory pages, which costs CPU time while gaming. Only worth it when you have plenty of RAM.",
            Warning = "Needs the SysMain service running to change.",
            Unsupported = () => SystemInfo.RamGb < 15.5 ? "Needs 16 GB of RAM" : null,
            Changes =
            [
                new CmdChange(CompressionOff,
                    () => { Shell.Check(Shell.PowerShell("Disable-MMAgent -MemoryCompression -ErrorAction Stop")); _compressionOff = null; },
                    () => { Shell.PowerShell("Enable-MMAgent -MemoryCompression"); _compressionOff = null; }),
            ],
        },
        new()
        {
            Id = "power.hibernate", Category = Category.Power, Level = Level.Situational, Impact = Impact.Low,
            Title = "No hibernation or Fast Startup",
            Description = "Every shutdown becomes a real one, so drivers start fresh each time, and the hibernation file (as big as your RAM) is deleted.",
            Warning = SystemInfo.HasBattery ? "Laptops can no longer hibernate when the battery runs low." : null,
            Changes =
            [
                new CmdChange(() => Reg.Get(Reg.Machine, @"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled") is int v && v == 0,
                    () => Shell.Check(Shell.Run(Power.Cfg, "/hibernate off")),
                    () => Shell.Run(Power.Cfg, "/hibernate on")),
            ],
        },

        // ------------------------------------------------------------------ Network
        new()
        {
            Id = "net.throttling", Category = Category.Network, Impact = Impact.Low, After = After.Restart,
            Title = "No network throttling",
            Description = "Windows limits network packet processing while media plays (about 10 packets per millisecond). This removes the limit.",
            Changes = [M(Multimedia, "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), 10)],
        },
        new()
        {
            Id = "net.nagle", Category = Category.Network, Impact = Impact.Low,
            Title = "Send small packets immediately (no Nagle)",
            Description = "Windows stops holding back small TCP packets and acknowledgements to bundle them. Helps games that use TCP (many MMOs, some older games); shooters mostly use UDP and aren't affected.",
            Changes = [new NagleChange()],
        },
        new()
        {
            Id = "net.nicpower", Category = Category.Network, Impact = Impact.Low,
            Title = "Network adapter never saves power",
            Description = "Turns off Energy-Efficient Ethernet, Green Ethernet and power saving in the network adapter, and stops Windows from turning it off. Fewer ping spikes when the link wakes up.",
            Warning = "The connection drops for a few seconds while this is applied.",
            Unsupported = () => NicPower.HasTargets ? null : "No network adapter found",
            Changes = [NicPower],
        },
        new()
        {
            Id = "net.interrupts", Category = Category.Network, Level = Level.Advanced, Impact = Impact.Low,
            Title = "Network adapter: no interrupt moderation",
            Description = "The adapter tells the CPU about every packet right away instead of grouping them. Slightly lower latency, slightly more CPU use.",
            Warning = "The connection drops for a few seconds while this is applied.",
            Unsupported = () => NicInterrupts.HasTargets ? null : "Your adapter doesn't offer this",
            Changes = [NicInterrupts],
        },
        new()
        {
            Id = "net.dns", Category = Category.Network, Level = Level.Situational, Impact = Impact.Low,
            Title = "Use the DNS server Laggy measured fastest",
            Description = "Sets the DNS server you picked on the Network Optimizer's DNS tab on your connected adapters (IPv4, and IPv6 where it works). DNS only speeds up looking up names when a game or website connects; it does not change your ping in a match.",
            Changes = [new Net.DnsChange(() => Net.NetSettings.Current.DnsChoice)],
        },
        new()
        {
            Id = "net.dscp", Category = Category.Network, Level = Level.Situational, Impact = Impact.None,
            Title = "Mark game packets as urgent (DSCP 46)",
            Description = "Windows tags the outgoing packets of CS2, Valorant, Fortnite, FC and eFootball with DSCP 46 (Expedited Forwarding) through QoS policies named Laggy_DSCP_. It only helps if your router or ISP honours the tag; most home routers and ISPs ignore or erase it. Nothing inside the game is touched.",
            Changes =
            [
                M(@"SYSTEM\CurrentControlSet\Services\Tcpip\QoS", "Do not use NLA", "1", null),
                new Net.DscpChange(() => Net.NetServices.Qos, () => Net.NetServices.Config.Games.SelectMany(g => g.Exes)),
            ],
        },
        new()
        {
            Id = Net.ServerLock.TweakId, Category = Category.Network, Level = Level.Situational, Impact = Impact.None,
            Title = "Block the game servers you picked",
            Description = "Blocks the servers you picked on the Network Optimizer's Servers tab with Windows Firewall rules named Laggy_ServerLock (UDP only, so logins and menus keep working; scoped to that game's exe, so other programs are never blocked), so matchmaking has to use the ones you keep. Nothing inside the game is touched.",
            Warning = "With fewer servers allowed, finding a match can take longer or fail.",
            Changes = [new Net.ServerLockChange(Net.ServerLock.Targets)],
        },
        new()
        {
            Id = Net.TcpMatchBlock.TweakId, Category = Category.Network, Level = Level.Situational, Impact = Impact.None,
            Title = "eFootball: block TCP matches",
            Description = "A Windows Firewall rule named Laggy_NoTcpMatch blocks eFootball's outgoing TCP to the relay ports in Laggy's network config (tcpBlock), so matches use UDP. The ports come from players, not from Konami, so they are marked unverified. Logins and menus use other ports. Nothing inside the game is touched.",
            Warning = "If Konami moves the relay to other ports this does nothing; if it starts using these ports for something else, that part can stop working. Turn it off to undo.",
            Changes = [new Net.TcpMatchBlockChange(Net.TcpMatchBlock.Targets)],
        },
        new()
        {
            Id = Net.RegionLock.TweakId, Category = Category.Network, Level = Level.Situational, Impact = Impact.None,
            Title = "eFootball: region lock",
            Description = "Windows Firewall rules named Laggy_RegionLock block eFootball's outgoing UDP to every Google Cloud region except the ones in Laggy's network config (regionLock, Madrid), and to the Amazon (AWS) regions it lists (Milan and the rest of Europe, Africa and the Middle East except Spain), using Google's and Amazon's published lists of address ranges. Matches can then only run on the allowed region's servers, from the first match. Scoped to eFootball's exe; logins and menus (TCP) and Amazon's matchmaking addresses are not touched. Nothing inside the game is touched.",
            Warning = "If no opponent fits the allowed region, finding a match takes longer or fails. Servers outside Google Cloud and the listed Amazon regions are not blocked. Turn it off to undo.",
            Changes = [new Net.RegionLockChange(Net.RegionLock.Targets)],
        },
        new()
        {
            Id = Net.NoDetour.TweakId, Category = Category.Network, Level = Level.Situational, Impact = Impact.None,
            Title = "eFootball: no detours to far servers",
            Description = "Windows Firewall rules named Laggy_NoDetour close the two ways a far match still got through with the region lock on: eFootball's outgoing UDP to Amazon's Global Accelerator relays (their 29 ms ping is only to Amazon's nearest entry, not to the far server behind it), and its outgoing TCP to the regions the region lock blocks, except ports 80 and 443 (logins, menus, store). Uses the same published lists as the region lock. Nothing inside the game is touched.",
            Warning = "Not tested with eFootball yet: a match the game can only reach through a relay or TCP won't connect, and if the game counts that as a disconnect it can cost you. Turn it off to undo.",
            Changes = [new Net.NoDetourChange(Net.NoDetour.Targets)],
        },
        new()
        {
            Id = Net.WarpTunnel.TweakId, Category = Category.Network, Level = Level.Situational, Impact = Impact.High,
            Title = "Route through Cloudflare WARP (Algeria fix)",
            Description = "Builds Laggy's own Cloudflare WARP tunnel so your traffic reaches the game servers over Cloudflare's backbone instead of the congested evening path. Nothing to install: Laggy registers a free WARP account and runs the tunnel with its own bundled WireGuard engine. Measured 2026-12-23 at peak to the Madrid eFootball servers: raw path about 50 ms with 5-7 ms jitter, through WARP about 18 ms with under 1 ms jitter and no loss. Laggy never touches game files or packets; the tunnel is a normal system VPN. Turning it off removes the tunnel.",
            Warning = "Routes ALL your internet through the tunnel. Using a VPN in online matches may breach the game's terms and carry a ban risk, which is unverified for eFootball (judged low, not zero).",
            Unsupported = () => Net.WarpTunnel.Available ? null : "This build has no WireGuard engine bundled",
            Changes = [new Net.WarpTunnelChange()],
        },
        new()
        {
            Id = "net.delivery", Category = Category.Network, Impact = Impact.Low,
            Title = "No uploading updates to other PCs",
            Description = "Windows stops using your upload bandwidth to send updates to strangers' PCs over the internet (Delivery Optimization).",
            Changes = [M(Policies + @"\DeliveryOptimization", "DODownloadMode", 0, null)],
        },

        // ------------------------------------------------------------------ Snappy Windows
        new()
        {
            Id = "win.visual", Category = Category.Windows, Impact = Impact.Medium, After = After.SignOut, Live = Laggy.Live.Visual,
            Title = "No animation lag",
            Description = "Windows open, close, minimise and fade instantly. Smooth fonts, thumbnails and window contents while dragging are kept.",
            Changes =
            [
                U(Explorer + @"\VisualEffects", "VisualFXSetting", 3, null),
                U(Desktop, "UserPreferencesMask", new byte[] { 0x90, 0x12, 0x03, 0x80, 0x10, 0x00, 0x00, 0x00 }, new byte[] { 0x9E, 0x1E, 0x07, 0x80, 0x12, 0x00, 0x00, 0x00 }),
                U(Desktop + @"\WindowMetrics", "MinAnimate", "0", "1"),
                U(Advanced, "TaskbarAnimations", 0, null),
                U(Advanced, "ListviewAlphaSelect", 0, null),
                U(Advanced, "ListviewShadow", 0, null),
                U(@"Software\Microsoft\Windows\DWM", "EnableAeroPeek", 0, null),
            ],
        },
        new()
        {
            Id = "win.menus", Category = Category.Windows, Impact = Impact.Medium, Live = Laggy.Live.Menus,
            Title = "Instant menus",
            Description = "Sub-menus open the moment you point at them. Windows waits 0.4 seconds by default.",
            Changes = [U(Desktop, "MenuShowDelay", "0", "400")],
        },
        new()
        {
            Id = "win.startup", Category = Category.Windows, Impact = Impact.Low,
            Title = "No start-up app delay",
            Description = "Removes the pause Windows adds before launching start-up apps after you sign in.",
            Changes = [U(Explorer + @"\Serialize", "StartupDelayInMSec", 0, null), U(Explorer + @"\Serialize", "WaitForIdleState", 0, null)],
        },
        new()
        {
            Id = "win.background", Category = Category.Windows, Impact = Impact.Low,
            Title = "No background Store apps",
            Description = "Store apps (Mail, Weather, Phone Link, Xbox app...) can't keep running in the background. Saves memory and CPU wake-ups.",
            Warning = "Those apps only show notifications while they're open.",
            Changes =
            [
                U(@"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1, null),
                U(@"Software\Microsoft\Windows\CurrentVersion\Search", "BackgroundAppGlobalToggle", 0, null),
                M(Policies + @"\AppPrivacy", "LetAppsRunInBackground", 2, null),
            ],
        },
        new()
        {
            Id = "win.transparency", Category = Category.Windows, Level = Level.Advanced, Impact = Impact.Low, Live = Laggy.Live.Theme,
            Title = "No transparency effects",
            Description = "Start, the taskbar and Settings use solid colours instead of blur, which the GPU has to keep redrawing.",
            Changes = [U(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0, 1)],
        },
        new()
        {
            Id = "win.shutdown", Category = Category.Windows, Level = Level.Advanced, Impact = Impact.Low,
            Title = "Faster shutdown",
            Description = "Windows waits 2 seconds instead of 5 for frozen apps and closes them automatically at shutdown.",
            Warning = "An app with unsaved work is closed without asking.",
            Changes = [U(Desktop, "AutoEndTasks", "1", null), U(Desktop, "HungAppTimeout", "2000", null), U(Desktop, "WaitToKillAppTimeout", "2000", null)],
        },

        // ------------------------------------------------------------------ Clean & private
        new()
        {
            Id = MediaTasks.TweakId, Category = Category.Windows, Level = Level.Situational, Impact = Impact.None, After = After.Restart,
            Title = "Repair video and sound playback",
            Description = "Some stripped-down editions of Windows ship without the entries Windows' own player needs, so videos and sounds don't play in many apps, Laggy's Community included. This puts Microsoft's original entries back. It doesn't make games faster.",
            Unsupported = () => MediaTasks.Missing().Length == 0 && !Backup.Has(MediaTasks.TweakId) ? "Nothing is missing on this PC" : null,
            Changes = [new MediaTasks.Change()],
        },
        new()
        {
            Id = "clean.telemetry", Category = Category.Privacy, Impact = Impact.Low,
            Title = "Send Microsoft as little data as possible",
            Description = "Diagnostic data is set to the minimum and the telemetry services (Connected User Experiences, WAP push) stop running in the background.",
            Changes =
            [
                M(Policies + @"\DataCollection", "AllowTelemetry", 0, null),
                Svc("DiagTrack", 2), Svc("dmwappushservice", 3),
            ],
        },
        new()
        {
            Id = "clean.ads", Category = Category.Privacy, Impact = Impact.Low,
            Title = "No ads, suggestions or silently installed apps",
            Description = "No suggested apps in Start, no tips and \"finish setting up\" nags, no OneDrive ads in Explorer, and Windows stops installing sponsored apps (Candy Crush & co.) on its own.",
            Changes =
            [
                U(Cdm, "SilentInstalledAppsEnabled", 0, 1), U(Cdm, "SystemPaneSuggestionsEnabled", 0, 1), U(Cdm, "SoftLandingEnabled", 0, 1),
                U(Cdm, "SubscribedContent-338388Enabled", 0, 1), U(Cdm, "SubscribedContent-338389Enabled", 0, 1),
                U(Cdm, "SubscribedContent-353694Enabled", 0, 1), U(Cdm, "SubscribedContent-353696Enabled", 0, 1),
                U(Cdm, "SubscribedContent-310093Enabled", 0, 1),
                U(@"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0, null),
                U(Advanced, "ShowSyncProviderNotifications", 0, null),
                U(Advanced, "Start_IrisRecommendations", 0, null),
                M(Policies + @"\CloudContent", "DisableWindowsConsumerFeatures", 1, null),
            ],
        },
        new()
        {
            Id = "clean.bing", Category = Category.Privacy, Impact = Impact.Low,
            Title = "No Bing in Start search",
            Description = "Searching from Start only shows what's on this PC: faster results and nothing you type is sent to Bing.",
            Changes =
            [
                U(@"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null),
                U(@"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0, null),
                U(@"Software\Microsoft\Windows\CurrentVersion\Search", "CortanaConsent", 0, null),
            ],
        },
        new()
        {
            Id = "clean.widgets", Category = Category.Privacy, Impact = Impact.Low,
            Title = "No News, Widgets or weather on the taskbar",
            Description = "Turns off News and Interests (Windows 10) and Widgets (Windows 11), which keep loading web content in the background.",
            Changes = [M(Policies + @"\Windows Feeds", "EnableFeeds", 0, null), M(@"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, null)],
        },
        new()
        {
            Id = "clean.copilot", Category = Category.Privacy, Impact = Impact.Low, MinBuild = 22000,
            Title = "No Copilot or Recall",
            Description = "Turns off Windows Copilot and Recall's screen snapshots, and hides the Copilot button.",
            Changes =
            [
                U(@"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, null),
                M(Policies + @"\WindowsCopilot", "TurnOffWindowsCopilot", 1, null),
                M(Policies + @"\WindowsAI", "DisableAIDataAnalysis", 1, null),
                U(Advanced, "ShowCopilotButton", 0, null),
            ],
        },
        new()
        {
            Id = "clean.activity", Category = Category.Privacy, Impact = Impact.Low,
            Title = "No activity history",
            Description = "Windows stops recording which apps and files you use and uploading that timeline.",
            Changes = [M(Policies + @"\System", "EnableActivityFeed", 0, null), M(Policies + @"\System", "PublishUserActivities", 0, null), M(Policies + @"\System", "UploadUserActivities", 0, null)],
        },
        new()
        {
            Id = "clean.cortana", Category = Category.Privacy, Impact = Impact.Low,
            Title = "No Cortana",
            Description = "Cortana can't run or listen in the background.",
            Changes = [M(Policies + @"\Windows Search", "AllowCortana", 0, null)],
        },
        new()
        {
            Id = "clean.edge", Category = Category.Privacy, Impact = Impact.Low,
            Title = "Edge stays closed in the background",
            Description = "Microsoft Edge stops pre-loading at sign-in and stops running after you close it.",
            Warning = "Edge will say \"Managed by your organization\": that's how it shows this setting.",
            Changes = [M(@"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled", 0, null), M(@"SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", 0, null)],
        },

        // ------------------------------------------------------------------ Services
        new()
        {
            Id = "svc.wer", Category = Category.Services, Impact = Impact.Low,
            Title = "Windows Error Reporting",
            Description = "Stops collecting crash reports and uploading them to Microsoft after an app crashes.",
            Changes = [Svc("WerSvc", 3)],
        },
        new()
        {
            Id = "svc.maps", Category = Category.Services, Impact = Impact.Low,
            Title = "Offline maps downloader",
            Description = "Stops the service that keeps downloaded Windows Maps up to date.",
            Changes = [Svc("MapsBroker", 2, delayed: true)],
        },
        new()
        {
            Id = "svc.trk", Category = Category.Services, Impact = Impact.Low,
            Title = "Distributed Link Tracking",
            Description = "Only used to fix shortcuts to files moved between PCs on a company network.",
            Changes = [Svc("TrkWks", 2)],
        },
        new()
        {
            Id = "svc.fax", Category = Category.Services, Impact = Impact.Low,
            Title = "Fax and retail demo",
            Description = "Stops the fax service and the shop-display demo service.",
            Changes = [Svc("Fax", 3), Svc("RetailDemo", 3)],
        },
        new()
        {
            Id = "svc.insider", Category = Category.Services, Impact = Impact.Low,
            Title = "Windows Insider service",
            Description = "Only needed to receive Windows preview builds.",
            Changes = [Svc("wisvc", 3)],
        },
        new()
        {
            Id = "svc.parental", Category = Category.Services, Impact = Impact.Low,
            Title = "Parental controls monitor",
            Description = "Only needed if this PC has a child account with Microsoft Family Safety.",
            Changes = [Svc("WpcMonSvc", 3)],
        },
        new()
        {
            Id = "svc.diaghub", Category = Category.Services, Impact = Impact.Low,
            Title = "Diagnostics hub collector",
            Description = "A data collector for developer diagnostics and telemetry. Not needed for gaming.",
            Changes = [Svc("diagnosticshub.standardcollector.service", 3)],
        },
        new()
        {
            Id = "svc.sysmain", Category = Category.Services, Level = Level.Advanced, Impact = Impact.Low,
            Title = "SysMain (Superfetch)",
            Description = "Stops Windows pre-loading apps into memory in the background. On an SSD the benefit is tiny and the background disk and CPU work can cause hitches.",
            Warning = "Memory compression can only be changed while SysMain runs.",
            Changes = [Svc("SysMain", 2)],
        },
        new()
        {
            Id = "svc.search", Category = Category.Services, Level = Level.Situational, Impact = Impact.Low,
            Title = "Search indexing",
            Description = "Stops Windows from indexing your files in the background.",
            Warning = "Searching in Start and Explorer becomes slower.",
            Changes = [Svc("WSearch", 2, delayed: true)],
        },
        new()
        {
            Id = "svc.spooler", Category = Category.Services, Level = Level.Situational, Impact = Impact.Low,
            Title = "Printing",
            Description = "Stops the Print Spooler service. Only if you never print or scan.",
            Changes = [Svc("Spooler", 2)],
        },
    ];
}
