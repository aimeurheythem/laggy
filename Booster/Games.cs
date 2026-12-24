using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace Laggy;

/// <summary>
/// Per-game boosts Windows applies by itself every time the game starts, with or without Laggy running.
/// Each option reads its real state from Windows, so nothing has to be remembered here.
/// </summary>
internal static class GameTweaks
{
    /// <param name="For">The game exe this option is only for, or null for every game.</param>
    public sealed record Option(string Title, string Description, Func<string, bool> IsOn, Action<string, bool> Set, string? For = null);

    /// <summary>The options to show for a game.</summary>
    public static IEnumerable<Option> OptionsFor(string exe) =>
        Options.Where(o => o.For == null || o.For.Equals(Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase));

    private const string Ifeo = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\";
    private const string Layers = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    private const string FsoFlag = "DISABLEDXMAXIMIZEDWINDOWEDMODE";

    public static readonly Option[] Options =
    [
        new("High CPU priority",
            "Windows starts the game at High priority every time, so background programs can't take its turns on the processor.",
            exe => Priority(exe) == High, (exe, on) => SetPriority(exe, on ? High : null)),
        // Efficiency Mode in Task Manager, which players report as the fix, is this priority plus EcoQoS. EcoQoS needs a
        // handle to the game, so Laggy leaves it out.
        new("Slow-motion fix (Low CPU priority)",
            "For matches that feel slow and heavy while the FPS looks fine. Players on Steam report this since eFootball's update of 8 October 2026, and that Low priority with Efficiency Mode fixes it. Not proven on every PC: try it in training first. Replaces High CPU priority and works from the game's next start. Close heavy background programs while you play, because they now go before the game.",
            exe => Priority(exe) == Low, (exe, on) => SetPriority(exe, on ? Low : null), For: "eFootball.exe"),
        new("Always use the fast graphics card",
            "On laptops and PCs with two GPUs, the game always runs on the powerful one instead of the built-in one.",
            exe => DxPrefs.Get(exe, "GpuPreference") == "2",
            (exe, on) => DxPrefs.Set(exe, "GpuPreference", on ? "2" : null)),
        new("Real exclusive fullscreen",
            "Turns off fullscreen optimizations for this game only. Often makes older DirectX games feel more direct.",
            exe => Flags(exe).Any(f => f.Equals(FsoFlag, StringComparison.OrdinalIgnoreCase)),
            (exe, on) => SetFlag(exe, FsoFlag, on)),
        new("Skip antivirus scans of the game folder",
            "Windows Security stops scanning the game's files while it loads them: fewer loading hitches and shader-cache stutter. Only for games from trusted stores (Steam, Epic, official installers).",
            exe => DefenderExcluded(Path.GetDirectoryName(exe)!),
            (exe, on) => SetDefender(Path.GetDirectoryName(exe)!, on)),
    ];

    /// <summary>Values of CpuPriorityClass: the priority Windows gives a program when it starts.</summary>
    private const int Low = 1, High = 3;

    private static int? Priority(string exe) => Reg.Get(Reg.Machine, PerfKey(exe), "CpuPriorityClass") as int?;

    private static void SetPriority(string exe, int? value)
    {
        if (value is int v)
        {
            Reg.Set(Reg.Machine, PerfKey(exe), "CpuPriorityClass", v);
            return;
        }
        Reg.Delete(Reg.Machine, PerfKey(exe), "CpuPriorityClass");
        Reg.DeleteKeyIfEmpty(Reg.Machine, PerfKey(exe));
        Reg.DeleteKeyIfEmpty(Reg.Machine, Ifeo + Path.GetFileName(exe));
    }

    private static string PerfKey(string exe) => Ifeo + Path.GetFileName(exe) + @"\PerfOptions";

    private static List<string> Flags(string exe) =>
        ((Reg.Get(Reg.User, Layers, exe) as string) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

    private static void SetFlag(string exe, string flag, bool on)
    {
        var flags = Flags(exe).Where(f => f != "~" && !f.Equals(flag, StringComparison.OrdinalIgnoreCase)).ToList();
        if (on) flags.Add(flag);
        if (flags.Count == 0) Reg.Delete(Reg.User, Layers, exe);
        else Reg.Set(Reg.User, Layers, exe, "~ " + string.Join(" ", flags));
    }

    private static bool DefenderExcluded(string dir)
    {
        static string Norm(string p) => p.TrimEnd('\\');
        var names = Reg.ValueNames(Reg.Machine, @"SOFTWARE\Microsoft\Windows Defender\Exclusions\Paths");
        if (names.Length > 0) return names.Any(n => Norm(n).Equals(Norm(dir), StringComparison.OrdinalIgnoreCase));
        var (_, output) = Shell.PowerShell("(Get-MpPreference).ExclusionPath");
        return output.Split('\n').Any(l => Norm(l.Trim()).Equals(Norm(dir), StringComparison.OrdinalIgnoreCase));
    }

    private static void SetDefender(string dir, bool on)
    {
        Shell.Check(Shell.PowerShell($"{(on ? "Add" : "Remove")}-MpPreference -ExclusionPath {Shell.Quote(dir)} -ErrorAction Stop"));
        Log.Write($"Defender exclusion {(on ? "added" : "removed")}: {dir}");
    }
}

/// <summary>Preinstalled apps that can be removed. Each one can be reinstalled from the Microsoft Store.</summary>
internal static class Debloat
{
    public sealed record Bloat(string Package, string Name, string Note);

    public static readonly Bloat[] Known =
    [
        new("Microsoft.BingNews", "Microsoft News", "News feed"),
        new("Microsoft.BingWeather", "Weather", "Weather app"),
        new("Microsoft.BingSearch", "Bing Search", "Web search add-on"),
        new("Microsoft.GetHelp", "Get Help", "Support chat app"),
        new("Microsoft.Getstarted", "Tips", "Windows tips"),
        new("Microsoft.MicrosoftSolitaireCollection", "Solitaire Collection", "Ad-supported card games"),
        new("Microsoft.MicrosoftOfficeHub", "Microsoft 365 (Office) hub", "Launcher that advertises Office"),
        new("Microsoft.People", "People", "Contacts app"),
        new("Microsoft.WindowsFeedbackHub", "Feedback Hub", "Sends feedback to Microsoft"),
        new("Microsoft.WindowsMaps", "Maps", "Offline maps"),
        new("Microsoft.ZuneVideo", "Movies & TV", "Video store and player"),
        new("Microsoft.Microsoft3DViewer", "3D Viewer", "3D model viewer"),
        new("Microsoft.MixedReality.Portal", "Mixed Reality Portal", "Only for Windows VR headsets"),
        new("Microsoft.SkypeApp", "Skype", "Discontinued by Microsoft"),
        new("Microsoft.549981C3F5F10", "Cortana", "Voice assistant app"),
        new("Clipchamp.Clipchamp", "Clipchamp", "Video editor"),
        new("MicrosoftTeams", "Teams (personal)", "Chat app pinned to the taskbar"),
        new("MSTeams", "Teams (new)", "Chat app"),
        new("Microsoft.YourPhone", "Phone Link", "Connects an Android phone or iPhone"),
        new("Microsoft.PowerAutomateDesktop", "Power Automate", "Automation tool"),
        new("Microsoft.Todos", "Microsoft To Do", "Task list"),
        new("Microsoft.OutlookForWindows", "Outlook (new)", "Mail app"),
        new("microsoft.windowscommunicationsapps", "Mail and Calendar", "Old mail app"),
        new("Microsoft.Windows.DevHome", "Dev Home", "Developer dashboard"),
        new("Microsoft.Copilot", "Copilot app", "AI assistant"),
        new("Microsoft.ZuneMusic", "Media Player / Groove", "Music player (Windows 11's Media Player)"),
        new("*CandyCrush*", "Candy Crush games", "Sponsored game"),
        new("*Disney*", "Disney+", "Sponsored app"),
        new("SpotifyAB.SpotifyMusic", "Spotify (preinstalled)", "Keep it if you use Spotify"),
        new("*Facebook*", "Facebook", "Sponsored app"),
        new("*TikTok*", "TikTok", "Sponsored app"),
        new("*Instagram*", "Instagram", "Sponsored app"),
    ];

    /// <summary>The known apps that are installed, with the exact package names found.</summary>
    public static async Task<List<(Bloat App, string[] Packages)>> InstalledAsync()
    {
        var (code, output) = await Task.Run(() => Shell.PowerShell("Get-AppxPackage -AllUsers | ForEach-Object { $_.Name }"));
        if (code != 0) throw new InvalidOperationException(Shell.FirstLine(output));
        var names = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Known
            .Select(a => (a, names.Where(n => Like(n, a.Package)).ToArray()))
            .Where(x => x.Item2.Length > 0)
            .ToList();
    }

    public static bool IsKnownExtra(string package) => Known.Any(a => Like(package, a.Package));

    private static bool Like(string name, string pattern) =>
        Regex.IsMatch(name, "^" + Regex.Escape(pattern).Replace(@"\*", ".*") + "$", RegexOptions.IgnoreCase);

    public static Task<string> RemoveAsync(IReadOnlyCollection<string> packages) => Task.Run(() =>
    {
        var script = new StringBuilder();
        foreach (var name in packages)
        {
            var q = Shell.Quote(name);
            script.Append($"Get-AppxPackage -AllUsers -Name {q} | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue;");
            script.Append($"Get-AppxProvisionedPackage -Online | Where-Object DisplayName -eq {q} | Remove-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Out-Null;");
        }
        var (_, output) = Shell.PowerShell(script.ToString(), 900_000);
        Log.Write("Removed apps: " + string.Join(", ", packages));
        return output;
    });
}

/// <summary>A scheduled task that starts Laggy in the tray at sign-in, with administrator rights and no UAC prompt.</summary>
internal static class StartupTask
{
    private const string Name = Edition.AppId;
    private static string Tasks => Shell.Sys("schtasks.exe");

    public static bool Exists() => Shell.Run(Tasks, $"/Query /TN \"{Name}\"").Code == 0;

    /// <summary>
    /// The app was called ZeroLag before. Its start-with-Windows task (pointing to the old exe) is
    /// replaced by one for this exe, and its power plan gets the new name.
    /// </summary>
    public static void MigrateFromZeroLag()
    {
        if (Shell.Run(Tasks, "/Query /TN \"ZeroLag\"").Code == 0)
        {
            Shell.Run(Tasks, "/Delete /TN \"ZeroLag\" /F");
            Set(true);
            Log.Write("Replaced the ZeroLag start-up task with the Laggy one");
        }
        if (Power.SchemeName(PowerPlanChange.Ours) is { } name && name.StartsWith("ZeroLag", StringComparison.OrdinalIgnoreCase))
            Shell.Run(Power.Cfg, $"-changename {PowerPlanChange.Ours} \"Laggy Ultimate\" \"Full speed, lowest latency. Made by Laggy.\"");
    }

    public static bool Set(bool on)
    {
        if (!on) return Shell.Run(Tasks, $"/Delete /TN \"{Name}\" /F").Code == 0;

        var user = SecurityElement.Escape(System.Security.Principal.WindowsIdentity.GetCurrent().Name);
        var exe = SecurityElement.Escape(Environment.ProcessPath ?? "");
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Starts Laggy in the tray (live helpers and the taskbar dock).</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId><Delay>PT5S</Delay></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{exe}</Command><Arguments>--tray</Arguments></Exec></Actions>
            </Task>
            """;
        var file = Path.Combine(AppPaths.Data, "startup-task.xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            var (code, output) = Shell.Run(Tasks, $"/Create /TN \"{Name}\" /XML \"{file}\" /F");
            if (code != 0) Log.Write("Startup task failed: " + Shell.FirstLine(output));
            return code == 0;
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }
}
