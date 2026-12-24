using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Laggy.Net;

/// <summary>
/// Region lock: Windows Firewall rules (Laggy_RegionLock) that block a game's outgoing UDP to every Google Cloud region
/// except the ones in its config entry (eFootball: europe-southwest1, Madrid), and to the Amazon (AWS) regions the entry
/// lists (eFootball: Milan and the rest of Europe except Spain). The ranges come from Google's and Amazon's published
/// lists, so the lock works from the first match, before Laggy has seen any server. Scoped to the game's exe from My
/// Games; logins and menus (TCP), Google's global addresses and Amazon's Global Accelerator are left alone. Turning the
/// tweak off deletes the rules.
/// </summary>
public static class RegionLock
{
    public const string TweakId = "net.regionlock";
    public const string RuleName = Edition.Prefix + "RegionLock";
    /// <summary>Ranges per firewall rule, so no netsh command line gets near its length limit.</summary>
    internal const int PerRule = 100;

    /// <summary>Google's own list of Google Cloud address ranges per region.</summary>
    internal static readonly RangeList Google = new("https://www.gstatic.com/ipranges/cloud.json", "gcp-ranges.json", "Google", ReadGoogle);
    /// <summary>Amazon's own list of AWS address ranges per region: EC2 (where game servers run) plus GLOBAL, which is kept.</summary>
    internal static readonly RangeList Aws = new("https://ip-ranges.amazonaws.com/ip-ranges.json", "aws-ranges.json", "Amazon", ReadAws);

    private const string Id = "^[a-z0-9-]{1,40}$";

    /// <summary>The config is user-editable, so only plain region ids and names reach netsh.</summary>
    public static bool Supported(GameDef game) =>
        game.RegionLock is { Allow.Count: > 0 } r && r.Allow.All(a => Regex.IsMatch(a, Id)) && r.BlockAws.All(a => Regex.IsMatch(a, Id))
        && Regex.IsMatch(r.Name, "^[A-Za-z0-9 ,()-]{1,40}$");

    /// <summary>The exe paths from My Games for every game whose config entry has a region lock.</summary>
    public static List<(string Program, RegionLockDef Lock)> Targets() =>
        Targets(NetServices.Config.Games, AppSettings.Current.Games);

    internal static List<(string Program, RegionLockDef Lock)> Targets(IEnumerable<GameDef> games, IEnumerable<string> paths) =>
        [.. from g in games
            where Supported(g)
            from p in g.PathsIn(paths)
            select (p, g.RegionLock!)];

    private static List<(string Scope, string Prefix)> ReadGoogle(JsonElement root)
    {
        var list = new List<(string, string)>();
        foreach (var p in root.EnumerateArray())
            if (p.TryGetProperty("ipv4Prefix", out var v4) && p.TryGetProperty("scope", out var s) && v4.GetString() is { } prefix && s.GetString() is { } scope)
                list.Add((scope, prefix));
        return list;
    }

    /// <summary>The scope given to Global Accelerator prefixes (the relays eFootball detours through), on top of "global".</summary>
    internal const string RelayScope = "relay";

    /// <summary>
    /// EC2 ranges by region, and every GLOBAL range as "global" so the region lock never blocks it. Global Accelerator
    /// prefixes are listed a second time as <see cref="RelayScope"/>, for the "no detours" switch.
    /// </summary>
    private static List<(string Scope, string Prefix)> ReadAws(JsonElement root)
    {
        var list = new List<(string, string)>();
        foreach (var p in root.EnumerateArray())
        {
            if (!p.TryGetProperty("ip_prefix", out var v4) || !p.TryGetProperty("region", out var r) || v4.GetString() is not { } prefix || r.GetString() is not { } region) continue;
            string service = p.TryGetProperty("service", out var s) ? s.GetString() ?? "" : "";
            if (region.Equals("GLOBAL", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(("global", prefix));
                if (service == "GLOBALACCELERATOR") list.Add((RelayScope, prefix));
            }
            else if (service == "EC2") list.Add((region, prefix));
        }
        return list;
    }

    private static bool IsGlobal(string scope) => scope.Equals("global", StringComparison.OrdinalIgnoreCase) || scope == RelayScope;

    /// <summary>Amazon's Global Accelerator ranges (the relays), merged.</summary>
    internal static List<string> Relays(IReadOnlyList<(string Scope, string Prefix)> prefixes) =>
        [.. Merge(prefixes.Where(p => p.Scope == RelayScope).Select(p => Cidr(p.Prefix)).OfType<(uint, uint)>()).Select(Text)];

    /// <summary>
    /// Google: every region's prefixes except the allowed regions and "global", merged into as few "first-last" ranges as
    /// possible, minus anything the kept regions cover. Throws when an allowed region isn't in the list (a typo or a
    /// renamed region would otherwise block it too).
    /// </summary>
    internal static List<string> Blocked(IReadOnlyList<(string Scope, string Prefix)> prefixes, IReadOnlyCollection<string> allow)
    {
        Require(prefixes, allow, "Google", "regionLock");
        return Ranges(prefixes, s => !IsGlobal(s) && !allow.Contains(s, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Amazon: only the listed regions' EC2 prefixes, minus anything else in the list covers (GLOBAL included).</summary>
    internal static List<string> BlockedAws(IReadOnlyList<(string Scope, string Prefix)> prefixes, IReadOnlyCollection<string> block)
    {
        Require(prefixes, block, "Amazon", "regionLock.blockAws");
        return Ranges(prefixes, s => !IsGlobal(s) && block.Contains(s, StringComparer.OrdinalIgnoreCase));
    }

    private static void Require(IReadOnlyList<(string Scope, string Prefix)> prefixes, IEnumerable<string> regions, string owner, string key)
    {
        foreach (var a in regions)
            if (!prefixes.Any(p => p.Scope.Equals(a, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"{owner}'s list has no region named \"{a}\". Check {key} in Laggy's network config.");
    }

    private static List<string> Ranges(IReadOnlyList<(string Scope, string Prefix)> prefixes, Func<string, bool> blocked)
    {
        var block = Merge(prefixes.Where(p => blocked(p.Scope)).Select(p => Cidr(p.Prefix)).OfType<(uint, uint)>());
        var keep = Merge(prefixes.Where(p => !blocked(p.Scope)).Select(p => Cidr(p.Prefix)).OfType<(uint, uint)>());
        return [.. Subtract(block, keep).Select(Text)];
    }

    private static string Text((uint First, uint Last) r) => r.First == r.Last ? Ip(r.First) : Ip(r.First) + "-" + Ip(r.Last);

    /// <summary>A prefix like "34.175.0.0/16" as its first and last address, or null when it isn't valid IPv4.</summary>
    internal static (uint First, uint Last)? Cidr(string prefix)
    {
        var parts = prefix.Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork
            || !int.TryParse(parts[1], out int bits) || bits is < 8 or > 32) return null;
        var b = ip.GetAddressBytes();
        uint first = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        uint mask = bits == 32 ? uint.MaxValue : ~(uint.MaxValue >> bits);
        first &= mask;
        return (first, first | ~mask);
    }

    private static List<(uint First, uint Last)> Merge(IEnumerable<(uint First, uint Last)> ranges)
    {
        var merged = new List<(uint First, uint Last)>();
        foreach (var r in ranges.OrderBy(r => r.First))
        {
            if (merged.Count > 0 && (ulong)merged[^1].Last + 1 >= r.First)
                merged[^1] = (merged[^1].First, Math.Max(merged[^1].Last, r.Last));
            else merged.Add(r);
        }
        return merged;
    }

    private static IEnumerable<(uint First, uint Last)> Subtract(List<(uint First, uint Last)> block, List<(uint First, uint Last)> keep)
    {
        foreach (var (first, last) in block)
        {
            ulong start = first;
            foreach (var k in keep.Where(k => k.Last >= first && k.First <= last))
            {
                if (k.First > start) yield return ((uint)start, k.First - 1);
                start = (ulong)k.Last + 1;
            }
            if (start <= last) yield return ((uint)start, last);
        }
    }

    private static string Ip(uint v) => $"{v >> 24}.{(v >> 16) & 255}.{(v >> 8) & 255}.{v & 255}";

    /// <summary>The rule description: what is allowed and blocked, which copies of the lists, and for which exe. IsApplied compares it.</summary>
    internal static string Describe(RegionLockDef def, string googleToken, string? awsToken, string program) =>
        $"Laggy region lock: only {def.Name} ({string.Join(",", def.Allow)}), Google list {googleToken}"
        + (def.BlockAws.Count > 0 ? $", no AWS {string.Join(",", def.BlockAws)}, Amazon list {awsToken}" : "")
        + $", {program}";
}

/// <summary>One published list of cloud address ranges: downloaded on turn-on, saved for when the site can't be reached.</summary>
internal sealed class RangeList(string url, string file, string owner, Func<JsonElement, List<(string Scope, string Prefix)>> read)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    internal string CachePath => Path.Combine(NetPaths.Root, file);

    /// <summary>The list as saved on the last turn-on, or null when it was never downloaded.</summary>
    private string? Cached()
    {
        try { return File.Exists(CachePath) ? File.ReadAllText(CachePath) : null; }
        catch (IOException) { return null; }
    }

    /// <summary>A fresh copy of the list (saved for next time), or the saved one when the site can't be reached.</summary>
    internal (string Token, List<(string Scope, string Prefix)> Prefixes) Download()
    {
        string json;
        (string, List<(string, string)>) list;
        try
        {
            json = Http.GetStringAsync(url).GetAwaiter().GetResult();
            list = Parse(json); // don't overwrite a good copy with something unreadable
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
        {
            return Parse(Cached() ?? throw new InvalidOperationException($"Couldn't download {owner}'s list of server ranges. Check your connection and try again."));
        }
        try
        {
            File.WriteAllText(CachePath, json);
            _cachedToken = (File.GetLastWriteTimeUtc(CachePath), list.Item1); // so IsApplied doesn't parse the big file again
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Couldn't save {owner}'s list of server ranges: " + ex.Message);
        }
        return list;
    }

    private (DateTime Stamp, List<(string Scope, string Prefix)>? Prefixes) _saved;

    /// <summary>The saved list's prefixes, parsed again only when the file changes; null when it was never downloaded or can't be read.</summary>
    internal List<(string Scope, string Prefix)>? Saved()
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            var stamp = File.GetLastWriteTimeUtc(CachePath);
            if (_saved.Stamp != stamp) _saved = (stamp, Parse(File.ReadAllText(CachePath)).Prefixes);
            return _saved.Prefixes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    private (DateTime Stamp, string? Token) _cachedToken;

    /// <summary>The saved list's version stamp, read again only when the file changes (the On/Off check runs often).</summary>
    internal string? CachedToken()
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            var stamp = File.GetLastWriteTimeUtc(CachePath);
            if (_cachedToken.Stamp != stamp) _cachedToken = (stamp, Token(File.ReadAllText(CachePath)));
            return _cachedToken.Token;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    /// <summary>The list's version stamp alone.</summary>
    internal string Token(string json)
    {
        using var doc = Read(json);
        return Token(doc.RootElement, json);
    }

    /// <summary>The version stamp and every IPv4 prefix with its region. Anything unreadable is InvalidDataException.</summary>
    internal (string Token, List<(string Scope, string Prefix)> Prefixes) Parse(string json)
    {
        using var doc = Read(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("prefixes", out var prefixes) || prefixes.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{owner}'s list has no prefixes.");
        var list = read(prefixes);
        if (list.Count == 0) throw new InvalidDataException($"{owner}'s list has no IPv4 ranges.");
        return (Token(root, json), list);
    }

    private JsonDocument Read(string json)
    {
        try
        {
            var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object) return doc;
            doc.Dispose();
        }
        catch (JsonException) { }
        throw new InvalidDataException($"{owner}'s list isn't readable JSON.");
    }

    /// <summary>syncToken goes into a netsh argument, so it must be digits; anything else is replaced by a hash of the list.</summary>
    private static string Token(JsonElement root, string json)
    {
        var token = root.TryGetProperty("syncToken", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
        return Regex.IsMatch(token, @"^\d{1,20}$")
            ? token
            : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)))[..16];
    }
}

/// <summary>Creates or deletes the Laggy_RegionLock rules. Nothing existed before, so the backup is empty and undo deletes them.</summary>
public sealed class RegionLockChange(Func<IReadOnlyList<(string Program, RegionLockDef Lock)>> targets) : IChange
{
    private static bool UsesAws(IEnumerable<(string Program, RegionLockDef Lock)> want) => want.Any(t => t.Lock.BlockAws.Count > 0);

    /// <summary>On when every target exe has its rules for the saved copies of the lists (read from disk, no download).</summary>
    public bool IsApplied()
    {
        var want = targets();
        if (want.Count == 0 || RegionLock.Google.CachedToken() is not { } google) return false;
        bool usesAws = UsesAws(want);
        string? aws = usesAws ? RegionLock.Aws.CachedToken() : null;
        if (usesAws && aws == null) return false;
        return FirewallRule.HasAll(RegionLock.RuleName, [.. want.Select(t => RegionLock.Describe(t.Lock, google, aws, t.Program))]);
    }

    public JsonNode? Capture() => null;

    public void Apply()
    {
        var want = targets();
        FirewallRule.RequireReady(want.Count, RegionLock.Supported);
        var (google, googlePrefixes) = RegionLock.Google.Download();
        (string? aws, List<(string Scope, string Prefix)> awsPrefixes) = UsesAws(want) ? RegionLock.Aws.Download() : (null, []);
        FirewallRule.Replace(RegionLock.RuleName, want.SelectMany(t => Commands(t.Program,
            [.. RegionLock.Blocked(googlePrefixes, t.Lock.Allow), .. RegionLock.BlockedAws(awsPrefixes, t.Lock.BlockAws)],
            RegionLock.Describe(t.Lock, google, aws, t.Program))));
    }

    public void Restore(JsonNode? saved) => FirewallRule.Delete(RegionLock.RuleName);

    /// <summary>One outgoing UDP block rule per <see cref="RegionLock.PerRule"/> ranges, all for this exe only.</summary>
    internal static IEnumerable<string> Commands(string program, IReadOnlyList<string> ranges, string description) =>
        ranges.Chunk(RegionLock.PerRule).Select(chunk =>
            $"advfirewall firewall add rule name=\"{RegionLock.RuleName}\" dir=out action=block protocol=UDP remoteip={string.Join(",", chunk)} program=\"{program}\" description=\"{description}\"");
}
