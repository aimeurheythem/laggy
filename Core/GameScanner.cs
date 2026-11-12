using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Laggy;

/// <summary>An installed game: its name, the launcher it came from, and the .exe that runs while you play.</summary>
public sealed record FoundGame(string Name, string Store, string Exe);

/// <summary>
/// Finds installed games from the launchers' own records: Steam libraries, Epic manifests, GOG, EA, Ubisoft and Riot.
/// Only files and registry keys are read; no game is started or opened.
/// </summary>
public static partial class GameScanner
{
    public static List<FoundGame> Scan()
    {
        var found = new List<FoundGame>();
        void Try(string store, Func<IEnumerable<FoundGame>> source)
        {
            try { found.AddRange(source()); }
            catch (Exception ex) { Log.Write($"Game scan ({store}): {ex.Message}"); }
        }
        Try("Steam", Steam);
        Try("Epic", Epic);
        Try("GOG", Gog);
        Try("EA", Ea);
        Try("Ubisoft", Ubisoft);
        Try("Riot", Riot);
        // One entry per exe; the first store that listed it wins.
        return found.Where(g => File.Exists(g.Exe)).Select(g => g with { Name = Clean(g.Name) })
            .GroupBy(g => g.Exe, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ---------------------------------------------------------------- Steam

    /// <summary>Steam tools that are installed like games but aren't games.</summary>
    private static readonly string[] NotGames = ["Steamworks Common Redistributables", "SteamVR", "Wallpaper Engine", "Steam Linux Runtime", "Proton", "Dedicated Server", "Soundtrack", "SDK"];

    private static IEnumerable<FoundGame> Steam()
    {
        var steam = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string)?.Replace('/', '\\');
        if (steam == null || !Directory.Exists(steam)) yield break;
        var libraries = new List<string> { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf)) libraries.AddRange(LibraryPaths(File.ReadAllText(vdf)));
        foreach (var lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                var (name, dir) = Manifest(File.ReadAllText(acf));
                if (name == null || dir == null || NotGames.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase))) continue;
                var folder = Path.Combine(apps, "common", dir);
                if (PickExe(folder, name) is { } exe) yield return new FoundGame(name, "Steam", exe);
            }
        }
    }

    /// <summary>Library folders listed in libraryfolders.vdf ("path" "D:\\SteamLibrary").</summary>
    internal static IEnumerable<string> LibraryPaths(string vdf) =>
        VdfPath().Matches(vdf).Select(m => m.Groups[1].Value.Replace(@"\\", @"\"));

    /// <summary>The game's name and install folder from an appmanifest_*.acf.</summary>
    internal static (string? Name, string? InstallDir) Manifest(string acf) =>
        (VdfValue("name").Match(acf) is { Success: true } n ? n.Groups[1].Value : null,
         VdfValue("installdir").Match(acf) is { Success: true } d ? d.Groups[1].Value : null);

    private static Regex VdfValue(string key) => new($"\"{key}\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPath();

    // ---------------------------------------------------------------- Epic

    private static IEnumerable<FoundGame> Epic()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(dir)) yield break;
        foreach (var file in Directory.EnumerateFiles(dir, "*.item"))
            if (EpicManifest(File.ReadAllText(file)) is { } g) yield return g;
    }

    /// <summary>A game from an Epic .item manifest: only complete installs in the "games" category.</summary>
    internal static FoundGame? EpicManifest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        string? Str(string key) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (r.TryGetProperty("bIsIncompleteInstall", out var inc) && inc.ValueKind == JsonValueKind.True) return null;
        if (r.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array &&
            !cats.EnumerateArray().Any(c => c.GetString() == "games")) return null;
        var name = Str("DisplayName");
        var folder = Str("InstallLocation");
        var launch = Str("LaunchExecutable");
        if (name == null || folder == null) return null;
        var exe = launch != null ? Path.Combine(folder, launch.Replace('/', '\\')) : PickExe(folder, name);
        // The launch exe is often a small starter (RunFallGuys.exe, FortniteLauncher.exe) that runs the real game exe.
        if (exe != null && PickExe(folder, name) is { } better && EngineScore(better) > EngineScore(exe)) exe = better;
        return exe == null ? null : new FoundGame(name, "Epic", exe);
    }

    // ---------------------------------------------------------------- GOG, EA, Ubisoft, Riot

    private static IEnumerable<FoundGame> Gog()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (key == null) yield break;
        foreach (var id in key.GetSubKeyNames())
        {
            using var g = key.OpenSubKey(id);
            if (g?.GetValue("exe") is string exe && g.GetValue("gameName") is string name) yield return new FoundGame(name, "GOG", exe);
        }
    }

    private static IEnumerable<FoundGame> Ea()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\EA Games");
        if (key == null) yield break;
        foreach (var name in key.GetSubKeyNames())
        {
            using var g = key.OpenSubKey(name);
            if (g?.GetValue("Install Dir") is string dir && PickExe(dir, name) is { } exe) yield return new FoundGame(name, "EA", exe);
        }
    }

    private static IEnumerable<FoundGame> Ubisoft()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
        if (key == null) yield break;
        foreach (var id in key.GetSubKeyNames())
        {
            using var g = key.OpenSubKey(id);
            if (g?.GetValue("InstallDir") is not string dir) continue;
            dir = dir.Replace('/', '\\');
            var name = Path.GetFileName(dir.TrimEnd('\\'));
            if (PickExe(dir, name) is { } exe) yield return new FoundGame(name, "Ubisoft", exe);
        }
    }

    /// <summary>Riot games (Valorant, League of Legends) from the Riot Client's product settings files.</summary>
    private static IEnumerable<FoundGame> Riot()
    {
        var meta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Riot Games\Metadata");
        if (!Directory.Exists(meta)) yield break;
        foreach (var file in Directory.EnumerateFiles(meta, "*.product_settings.yaml", SearchOption.AllDirectories))
        {
            var m = Regex.Match(File.ReadAllText(file), "product_install_full_path:\\s*\"?([^\"\\r\\n]+)\"?");
            if (!m.Success) continue;
            var dir = m.Groups[1].Value.Trim().Replace('/', '\\');
            var name = Path.GetFileName(dir.TrimEnd('\\'));
            if (name.Equals("live", StringComparison.OrdinalIgnoreCase)) name = Path.GetFileName(Path.GetDirectoryName(dir.TrimEnd('\\'))) ?? name;
            if (PickExe(dir, name) is { } exe) yield return new FoundGame(name, "Riot", exe);
        }
    }

    // ---------------------------------------------------------------- the right exe

    /// <summary>Helpers that ship next to games: crash reporters, installers, anti-cheat services, browsers, tools.</summary>
    private static readonly string[] Helpers =
    [
        "crash", "report", "unins", "setup", "install", "redist", "vcredist", "dxsetup", "dxwebsetup", "dotnet", "directx",
        "easyanticheat", "eac_launcher", "beservice", "battleye", "anticheat", "cefsharp", "webhelper", "qtwebengine",
        "update", "patch", "helper", "ue4prereq", "ueprereq", "prereq", "touchup", "cleanup", "activation",
        "python", "ffmpeg", "7z", "unitycrashhandler", "vc_redist", "oalinst", "physx", "steamerrorreporter",
        "editor", "server", "benchmark", "config", "settings", "register", "uploader", "diagnos", "repair",
        "start_protected_game", "eosbootstrapper", "epiconlineservices",
    ];

    /// <summary>
    /// The .exe that most likely runs while you play: the config's known game exes first, then the best score from
    /// the name matching the game, Unreal's Binaries\Win64 folder, "-Shipping" in the name, and size.
    /// </summary>
    internal static string? PickExe(string folder, string gameName)
    {
        if (!Directory.Exists(folder)) return null;
        List<FileInfo> exes;
        try
        {
            exes = new DirectoryInfo(folder).EnumerateFiles("*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true })
                .Where(f => !Helpers.Any(h => f.Name.Contains(h, StringComparison.OrdinalIgnoreCase)))
                .Where(f => !f.FullName.Contains(@"\_CommonRedist\", StringComparison.OrdinalIgnoreCase) && !f.FullName.Contains(@"\Redist\", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        if (exes.Count == 0) return null;

        var known = KnownExes();
        if (exes.FirstOrDefault(f => known.Contains(f.Name)) is { } k) return k.FullName;

        string game = Letters(gameName);
        double Score(FileInfo f)
        {
            var stem = Letters(Path.GetFileNameWithoutExtension(f.Name).Replace("Win64-Shipping", "").Replace("-Shipping", ""));
            double s = 0;
            if (stem.Length > 0 && game.Length > 0)
            {
                if (stem == game) s += 100;
                else if (game.Contains(stem) || stem.Contains(game)) s += 60;
            }
            s += EngineScore(f.FullName);
            if (f.Name.Contains("launcher", StringComparison.OrdinalIgnoreCase)) s -= 25;
            s += Math.Min(25, f.Length / (4.0 * 1024 * 1024)); // up to 25 points at 100 MB
            return s;
        }
        return exes.OrderByDescending(Score).First().FullName;
    }

    private static HashSet<string> KnownExes()
    {
        try { return Net.NetServices.Config.Games.SelectMany(g => g.Exes).ToHashSet(StringComparer.OrdinalIgnoreCase); }
        catch { return []; }
    }

    /// <summary>
    /// How much a path looks like the exe a game engine builds: Unity puts a "Name_Data" folder next to Name.exe;
    /// Unreal puts the real game in Binaries\Win64 and names it "-Shipping". Starters and launchers have neither.
    /// </summary>
    private static int EngineScore(string exe)
    {
        int s = 0;
        if (Directory.Exists(Path.Combine(Path.GetDirectoryName(exe) ?? "", Path.GetFileNameWithoutExtension(exe) + "_Data"))) s += 40;
        if (exe.Contains(@"\Binaries\Win64\", StringComparison.OrdinalIgnoreCase)) s += 30;
        if (Path.GetFileName(exe).Contains("Shipping", StringComparison.OrdinalIgnoreCase)) s += 30;
        return s;
    }

    /// <summary>"eFootball™" becomes "eFootball".</summary>
    internal static string Clean(string name) => name.Replace("™", "").Replace("®", "").Replace("(TM)", "").Trim();

    private static string Letters(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    // ---------------------------------------------------------------- My Games

    /// <summary>
    /// Adds installed games that aren't in My Games yet. A game the user removed is never added back. Only the list
    /// changes: each boost stays off until the user turns it on. Returns the games added.
    /// </summary>
    public static List<FoundGame> AddNew(IEnumerable<FoundGame> found)
    {
        var s = AppSettings.Current;
        var have = s.Games.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = s.GamesRemoved.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = found.Where(g => !have.Contains(Path.GetFileName(g.Exe)) && !removed.Contains(g.Exe))
            .GroupBy(g => Path.GetFileName(g.Exe), StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        if (added.Count == 0) return added;
        s.Games = [.. s.Games, .. added.Select(g => g.Exe)];
        s.Save();
        foreach (var g in added) Log.Write($"Game found ({g.Store}): {g.Name} - {g.Exe}");
        return added;
    }
}
