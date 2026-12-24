using System.Reflection;
using System.Text.Json;

namespace Laggy.Net;

/// <summary>The editable network config (games, endpoints, DNS servers). Every entry says whether it was verified.</summary>
public sealed class NetConfig
{
    public int Version { get; set; }
    public List<GameDef> Games { get; set; } = [];
    public List<PingTargetDef> PingTargets { get; set; } = [];
    public string RouteTarget { get; set; } = "8.8.8.8";
    public SpeedTestDef SpeedTest { get; set; } = new();
    public AsnDef Asn { get; set; } = new();
    public GeoIpDef GeoIp { get; set; } = new();
    /// <summary>Valve's relay list for a Steam game ({0} = app id).</summary>
    public string SteamSdrUrl { get; set; } = "https://api.steampowered.com/ISteamApps/GetSDRConfig/v1/?appid={0}";
    public List<NeverLimitDef> NeverLimit { get; set; } = [];
    public List<LauncherDef> Launchers { get; set; } = [];
    public List<RegionTargetDef> RegionTargets { get; set; } = [];
    public List<DnsServerDef> DnsServers { get; set; } = [];
    public List<string> DnsTestDomains { get; set; } = [];
    public List<ProfileDef> Profiles { get; set; } = [];

    public GameDef? Game(string id) => Games.FirstOrDefault(g => g.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}

public sealed class GameDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Exes { get; set; } = [];
    public string? AntiCheat { get; set; }
    public bool Verified { get; set; }
    public string? Source { get; set; }
    public RegionSource Regions { get; set; } = new();
    public string? HowToPickRegion { get; set; }
    /// <summary>Server-side TCP ports to block for "Block TCP matches", or null when the game has no such option.</summary>
    public TcpBlockDef? TcpBlock { get; set; }
    /// <summary>Google Cloud regions to allow for "Region lock" (every other region gets blocked), or null when the game has none.</summary>
    public RegionLockDef? RegionLock { get; set; }
    /// <summary>
    /// False when the Servers tab's server lock must never block this game's servers: the game (or a platform like FACEIT)
    /// assigns one server and the match can't connect when it's blocked.
    /// </summary>
    public bool ServerLock { get; set; } = true;
    /// <summary>How the Launch button on the Dashboard starts the game: a Steam link like steam://rungameid/1665460, or null.</summary>
    public string? Launch { get; set; }

    /// <summary>The paths in My Games whose file name is one of this game's exes.</summary>
    public IEnumerable<string> PathsIn(IEnumerable<string> myGames) =>
        myGames.Where(p => Exes.Contains(Path.GetFileName(p), StringComparer.OrdinalIgnoreCase));
}

public sealed class RegionLockDef
{
    /// <summary>Region ids as Google's list names them, e.g. europe-southwest1.</summary>
    public List<string> Allow { get; set; } = [];
    /// <summary>Amazon (AWS) regions as Amazon's list names them, e.g. eu-south-1 (Milan), whose EC2 servers are blocked too.</summary>
    public List<string> BlockAws { get; set; } = [];
    /// <summary>The name shown for them, e.g. Madrid.</summary>
    public string Name { get; set; } = "";
    public bool Verified { get; set; }
    public string? Source { get; set; }
}

public sealed class TcpBlockDef
{
    public string Ports { get; set; } = "";
    public bool Verified { get; set; }
    public string? Source { get; set; }
}

public sealed class RegionSource
{
    /// <summary>steam-sdr, epic or aws.</summary>
    public string Kind { get; set; } = "aws";
    public int AppId { get; set; }
}

public sealed class PingTargetDef
{
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public bool Ipv6 { get; set; }
    public bool Verified { get; set; }
    public string? Source { get; set; }
}

public sealed class SpeedTestDef
{
    public string DownUrl { get; set; } = "https://speed.cloudflare.com/__down?bytes={0}";
    public string UpUrl { get; set; } = "https://speed.cloudflare.com/__up";
    public List<string> PingHosts { get; set; } = ["1.1.1.1", "8.8.8.8"];
    public int Streams { get; set; } = 4;
    public int Seconds { get; set; } = 8;
    public bool Verified { get; set; }
    public string? Source { get; set; }
}

public sealed class AsnDef
{
    public string OriginZone { get; set; } = "origin.asn.cymru.com";
    public string Origin6Zone { get; set; } = "origin6.asn.cymru.com";
    public string NameZone { get; set; } = "asn.cymru.com";
    public bool Verified { get; set; }
    public string? Source { get; set; }
}

public sealed class GeoIpDef
{
    public string Url { get; set; } = "https://ipinfo.io/{0}/json";
    public bool Verified { get; set; }
    public string? Source { get; set; }
}

public sealed class NeverLimitDef
{
    public string Exe { get; set; } = "";
    public string? Why { get; set; }
}

public sealed class LauncherDef
{
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
    public string? HowToPause { get; set; }
}

public sealed class RegionTargetDef
{
    public string Group { get; set; } = "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Region { get; set; } = "";
    /// <summary>EU, ME, NA, SA, AS: Europe and the Middle East are tested first.</summary>
    public string Area { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 443;
    public bool Verified { get; set; }
    public string? Source { get; set; }
}

public sealed class DnsServerDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> V4 { get; set; } = [];
    public List<string> V6 { get; set; } = [];
    public bool Verified { get; set; }
    public string? Source { get; set; }
}

public sealed class ProfileDef
{
    public string Game { get; set; } = "";
    public bool Guard { get; set; } = true;
    public int LimitPercent { get; set; } = 75;
    public List<string> Tweaks { get; set; } = [];
    public string? Tip { get; set; }
}

/// <summary>
/// Loads the config from the data folder, writing the built-in default there on first run. A newer built-in
/// version replaces the file and keeps the old one as network-config.v&lt;n&gt;.bak.json.
/// </summary>
internal static class NetConfigStore
{
    private static NetConfig? _current;
    public static NetConfig Current => _current ??= Load(NetPaths.Root, out _);
    /// <summary>Why the user's file couldn't be read (the built-in default is used instead), or null.</summary>
    public static string? LoadError { get; private set; }
    public static string FileName => "network-config.json";
    public static string FilePath => Path.Combine(NetPaths.Root, FileName);

    public static string Embedded()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Laggy.network-config.json")
            ?? throw new InvalidOperationException("The built-in network config is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static NetConfig Parse(string json) =>
        JsonSerializer.Deserialize<NetConfig>(json, NetJson.Options) ?? throw new JsonException("The config is empty.");

    public static NetConfig Load(string folder, out string? error)
    {
        error = null;
        var embedded = Embedded();
        var builtIn = Parse(embedded);
        var path = Path.Combine(folder, FileName);
        try
        {
            Directory.CreateDirectory(folder);
            if (!File.Exists(path))
            {
                File.WriteAllText(path, embedded);
                return builtIn;
            }
            NetConfig user;
            try { user = Parse(File.ReadAllText(path)); }
            catch (JsonException ex)
            {
                error = $"{FileName} has a mistake ({ex.Message.Split('.')[0]}), so Laggy is using its built-in settings. Fix the file or delete it to get the default back.";
                LoadError = error;
                Log.Write("Network config: " + error);
                return builtIn;
            }
            if (user.Version < builtIn.Version)
            {
                var bak = Path.Combine(folder, $"network-config.v{user.Version}.bak.json");
                File.Copy(path, bak, true);
                File.WriteAllText(path, embedded);
                Log.Write($"Network config updated to version {builtIn.Version}; the old file is {Path.GetFileName(bak)}");
                return builtIn;
            }
            return user;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "Couldn't read or write " + path + ": " + ex.Message;
            LoadError = error;
            return builtIn;
        }
    }
}
