using System.Text.Json;
using System.Text.Json.Serialization;

namespace Laggy.Net;

/// <summary>Folders of the network optimizer, all under Laggy's data folder.</summary>
internal static class NetPaths
{
    public static string Root => Dir(Path.Combine(AppPaths.Data, "Network"));
    public static string Snapshots => Dir(Path.Combine(Root, "snapshots"));
    public static string Sessions => Dir(Path.Combine(Root, "sessions"));
    public static string Probes => Dir(Path.Combine(Root, "probes"));
    public static string Reports => Dir(Path.Combine(Root, "match-reports"));
    public static string Warp => Dir(Path.Combine(Root, "warp"));

    private static string Dir(string path)
    {
        try { Directory.CreateDirectory(path); } catch { }
        return path;
    }

    /// <summary>
    /// Deletes measurements only: snapshots (and the baseline), saved matches, hourly tests, region history and tweak
    /// trials. Settings, the config, the Guard check and the Guard journal stay, so nothing Laggy changed is forgotten.
    /// Returns how many files were deleted.
    /// </summary>
    public static int DeleteMeasurements()
    {
        int n = 0;
        foreach (var f in MeasurementFiles())
            try { File.Delete(f); n++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("Couldn't delete " + f + ": " + ex.Message); }
        Log.Write($"Network measurements deleted ({n} files)");
        return n;
    }

    /// <summary>The files Delete measurements removes.</summary>
    internal static List<string> MeasurementFiles() =>
        new[] { Snapshots, Sessions, Probes, Reports }.SelectMany(d => Directory.EnumerateFiles(d, "*.json"))
            .Append(RegionHistory.FilePath)
            .Append(TweakTrials.FilePath)
            .Where(File.Exists).ToList();
}

/// <summary>JSON with readable names, comments allowed, and NaN for "no reply" kept as-is.</summary>
internal static class NetJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() },
    };

    public static T? Read<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : null; }
        catch (Exception ex)
        {
            Log.Write($"Couldn't read {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Writes through a temporary file, so a crash never leaves half a file.</summary>
    public static bool Write<T>(string path, T value)
    {
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
            File.Move(tmp, path, true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Couldn't save {Path.GetFileName(path)}: {ex.Message}");
            return false;
        }
    }
}

/// <summary>The network optimizer's own choices (separate from Laggy's settings.json).</summary>
public sealed class NetSettings
{
    /// <summary>File name of the snapshot used as the baseline.</summary>
    public string? BaselineFile { get; set; }

    /// <summary>Bandwidth Guard turns on by itself when a game starts.</summary>
    public bool GuardEnabled { get; set; }
    /// <summary>Watch matches: 1 ping per second to router, ISP and server, spikes with causes, sessions saved.</summary>
    public bool LiveEnabled { get; set; }
    /// <summary>Other apps share this percentage of the measured upload during a match (50 to 95).</summary>
    public int GuardLimitPercent { get; set; } = 75;
    /// <summary>Regions tab: the game last picked, and whether to test other continents too.</summary>
    public string? RegionsGame { get; set; }
    public bool RegionsAllAreas { get; set; }
    /// <summary>DNS tab: servers the user added, and the server picked (what net.dns sets).</summary>
    public List<string> DnsCustom { get; set; } = [];
    public DnsChoice? DnsChoice { get; set; }
    /// <summary>Optimize tab: the game picked, and what the last "Optimize for" changed (null after Undo).</summary>
    public string? ProfileGame { get; set; }
    public ProfileState? Profile { get; set; }
    /// <summary>What the last one-click Boost changed (null after Undo).</summary>
    public BoostState? Boost { get; set; }
    /// <summary>A game launched from the Dashboard: what it turned on for this game session (null when none).</summary>
    public LaunchSession? Launched { get; set; }
    /// <summary>Reports tab: a short ping test every hour while Laggy runs (never during a game).</summary>
    public bool HourlyEnabled { get; set; }
    public bool GuardPauseOneDrive { get; set; } = true;
    public bool GuardCapWindowsUpdate { get; set; } = true;
    /// <summary>Exes the user added to the never-limit list, and defaults they took off it.</summary>
    public List<string> NeverLimitAdded { get; set; } = [];
    public List<string> NeverLimitRemoved { get; set; } = [];
    /// <summary>Servers tab: per game, the servers blocked (what net.serverlock blocks) and the "only this server" pick.</summary>
    public Dictionary<string, ServerPicks> ServerLock { get; set; } = [];

    private static string FilePath => Path.Combine(NetPaths.Root, "settings.json");
    private static NetSettings? _current;
    public static NetSettings Current => _current ??= NetJson.Read<NetSettings>(FilePath) ?? new();

    public void Save() => NetJson.Write(FilePath, this);
}
