using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Laggy.Net;

/// <summary>One place a game can put you: a data centre or relay, with the addresses to ping for it.</summary>
public sealed record RegionCandidate(string Id, string Name, string Area, IReadOnlyList<string> Hosts, int Port, string Kind, bool Verified, string? Source);

/// <summary>A tested region. Score = median + 2 x jitter + 10 ms per 1% lost: lower is better.</summary>
public sealed record RegionResult(RegionCandidate Region, string? Address, PingStats Stats)
{
    public double Score => RegionScore.Of(Stats);
}

public static class RegionScore
{
    public static double Of(PingStats s) =>
        !s.Answered ? double.PositiveInfinity : s.Median + 2 * (double.IsNaN(s.Jitter) ? 0 : s.Jitter) + 10 * s.LossPercent;

    /// <summary>Answered regions by score, then the silent ones.</summary>
    public static List<RegionResult> Rank(IEnumerable<RegionResult> results) =>
        results.OrderBy(r => r.Stats.Answered ? 0 : 1).ThenBy(r => r.Score).ThenBy(r => r.Region.Name).ToList();

    /// <summary>
    /// Area from a longitude and latitude: EU and ME are the ones tested first. Rough boxes, enough to sort Valve's
    /// relay locations.
    /// </summary>
    public static string AreaOf(double lon, double lat) =>
        lat >= 35 && lon is >= -25 and <= 45 ? "EU"
        : lat is >= 12 and < 42 && lon is >= 25 and <= 63 ? "ME"
        : lat is >= -36 and < 35 && lon is >= -20 and < 52 ? "AF"
        : lon < -30 && lat >= 13 ? "NA"
        : lon < -30 ? "SA"
        : lat < -10 && lon > 110 ? "OC"
        : "AS";

    private static readonly HashSet<string> Europe = new(StringComparer.OrdinalIgnoreCase)
    {
        "Germany", "Austria", "France", "Spain", "Netherlands", "Sweden", "Poland", "England", "United Kingdom", "UK",
        "Finland", "Italy", "Portugal", "Romania", "Belgium", "Denmark", "Norway", "Ireland", "Switzerland", "Czechia",
        "Czech Republic", "Hungary", "Bulgaria", "Greece", "Luxembourg", "Ukraine",
    };
    private static readonly HashSet<string> MiddleEast = new(StringComparer.OrdinalIgnoreCase)
    {
        "United Arab Emirates", "UAE", "Israel", "Saudi Arabia", "Bahrain", "Qatar", "Kuwait", "Oman", "Turkey", "Türkiye", "Jordan",
    };

    /// <summary>
    /// Area from a place name like "Madrid (Spain)" when the country is a known European or Middle East one, else from
    /// the coordinates. Names come first because some of Valve's coordinates have latitude and longitude swapped.
    /// </summary>
    public static string AreaOf(string desc, double? lon, double? lat)
    {
        int open = desc.LastIndexOf('('), close = desc.LastIndexOf(')');
        if (open >= 0 && close > open)
        {
            var country = desc[(open + 1)..close].Trim();
            if (Europe.Contains(country)) return "EU";
            if (MiddleEast.Contains(country)) return "ME";
        }
        return lon is { } x && lat is { } y ? AreaOf(x, y) : "AS";
    }

    public static readonly string[] FirstAreas = ["EU", "ME"];

    /// <summary>The best answered region and up to two others within 5 points of it ("about as good"), or null.</summary>
    public static (RegionResult Best, List<string> Close)? Best(IReadOnlyList<RegionResult> ranked)
    {
        var answered = ranked.Where(r => r.Stats.Answered).ToList();
        if (answered.Count == 0) return null;
        var best = answered[0];
        return (best, answered.Skip(1).Where(r => r.Score - best.Score <= 5).Select(r => r.Region.Name).Take(2).ToList());
    }

    public static string AreaName(string area) => area switch
    {
        "EU" => "Europe",
        "ME" => "Middle East",
        "AF" => "Africa",
        "NA" => "North America",
        "SA" => "South America",
        "OC" => "Oceania",
        "AS" => "Asia",
        "" => "Seen in your matches",
        _ => area,
    };
}

/// <summary>Where a game's regions come from: Valve's live relay list, Epic's ping hosts, AWS endpoints, servers seen in matches.</summary>
public interface IRegionCatalog
{
    /// <summary>The regions to test for a game, and a note about where they came from (or why some are missing).</summary>
    Task<(List<RegionCandidate> Regions, string Note)> ForGameAsync(GameDef game, CancellationToken ct);
}

public sealed class RegionCatalog(Func<NetConfig> config) : IRegionCatalog
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public async Task<(List<RegionCandidate> Regions, string Note)> ForGameAsync(GameDef game, CancellationToken ct)
    {
        var list = new List<RegionCandidate>();
        string note;
        switch (game.Regions.Kind)
        {
            case "steam-sdr":
                var (pops, sdrNote) = await SteamSdrAsync(game.Regions.AppId, ct).ConfigureAwait(false);
                list.AddRange(pops);
                note = sdrNote;
                break;
            case "epic":
                list.AddRange(FromConfig("epic"));
                note = "Epic's own ping hosts, one per Fortnite matchmaking region (from network-config.json).";
                break;
            default:
                list.AddRange(FromConfig("aws"));
                note = $"{game.Name} doesn't publish its server list. Laggy pings Amazon (AWS) data centres instead, which is where many games run their servers; treat the result as a guide to which area suits your line, not as {game.Name}'s exact servers.";
                break;
        }
        var learned = LearnedServers.All().GetValueOrDefault(game.Id) ?? [];
        foreach (var s in learned.Take(5))
            list.Add(new RegionCandidate("seen-" + s.Address, "Server from your match" + (s.Place != null ? ", " + s.Place : ""), "",
                [s.Address], 443, "learned", true, $"Seen in {s.Matches} watched match(es), last {s.LastSeen:d MMM}"));
        if (learned.Count > 0) note += $" Plus {Math.Min(5, learned.Count)} server(s) Laggy saw in your own matches.";
        return (list, note);
    }

    private IEnumerable<RegionCandidate> FromConfig(string group) =>
        config().RegionTargets.Where(r => r.Group == group)
            .Select(r => new RegionCandidate(r.Id, r.Name, r.Area, [r.Host], r.Port, group, r.Verified, r.Source));

    private static string SdrCache(int appId) => Path.Combine(NetPaths.Root, $"steam-sdr-{appId}.json");

    /// <summary>Valve's relay locations for a Steam game, fetched live (cached for when Steam can't be reached).</summary>
    private async Task<(List<RegionCandidate>, string)> SteamSdrAsync(int appId, CancellationToken ct)
    {
        string? json = null;
        string note;
        try
        {
            json = await Http.GetStringAsync(string.Format(config().SteamSdrUrl, appId), ct).ConfigureAwait(false);
            File.WriteAllText(SdrCache(appId), json);
            note = "Valve's relay list for this game, downloaded just now. CS2 connects you through these relays, so their ping is what the game sees.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(SdrCache(appId)))
            {
                json = File.ReadAllText(SdrCache(appId));
                note = $"Steam couldn't be reached, so Laggy used the relay list saved on {File.GetLastWriteTime(SdrCache(appId)):d MMM}.";
            }
            else return ([], "Steam couldn't be reached and there's no saved relay list yet. Check your connection and try again.");
        }
        try { return (ParseSdr(json), note); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return ([], "Valve's relay list came back in a form Laggy doesn't understand: " + ex.Message);
        }
    }

    /// <summary>Reads the pops of a GetSDRConfig reply: name, location, and up to three relay addresses each.</summary>
    internal static List<RegionCandidate> ParseSdr(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<RegionCandidate>();
        foreach (var pop in doc.RootElement.GetProperty("pops").EnumerateObject())
        {
            var p = pop.Value;
            if (!p.TryGetProperty("relays", out var relays) || relays.ValueKind != JsonValueKind.Array) continue;
            var hosts = relays.EnumerateArray()
                .Select(r => r.TryGetProperty("ipv4", out var ip) ? ip.GetString() : null)
                .Where(ip => ip != null && IPAddress.TryParse(ip, out _)).Cast<string>().Take(3).ToList();
            if (hosts.Count == 0) continue;
            string desc = p.TryGetProperty("desc", out var d) ? d.GetString() ?? pop.Name : pop.Name;
            bool hasGeo = p.TryGetProperty("geo", out var geo) && geo.ValueKind == JsonValueKind.Array && geo.GetArrayLength() == 2;
            string area = RegionScore.AreaOf(desc, hasGeo ? geo[0].GetDouble() : null, hasGeo ? geo[1].GetDouble() : null);
            list.Add(new RegionCandidate(pop.Name, desc, area, hosts, 27015, "steam-sdr", true, "Valve SDR relay " + pop.Name));
        }
        return list;
    }
}

/// <summary>Pings every region of a game (10 pings each, 8 at a time) and ranks them.</summary>
public sealed class RegionTester(IPinger pinger)
{
    public const int Pings = 10;

    /// <summary>
    /// A game's full region test, as the Regions tab and Boost run it: the region list (Europe and the Middle East
    /// only unless <paramref name="allAreas"/>), ranked, and saved to the region history. Empty when there's nothing
    /// to test; the note says why.
    /// </summary>
    public async Task<(List<RegionResult> Ranked, string Note)> RankGameAsync(IRegionCatalog catalog, GameDef game, bool allAreas,
        IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var (regions, note) = await catalog.ForGameAsync(game, ct).ConfigureAwait(false);
        if (!allAreas) regions = regions.Where(r => r.Area == "" || RegionScore.FirstAreas.Contains(r.Area)).ToList();
        if (regions.Count == 0) return ([], note);
        progress?.Report((0, regions.Count));
        var at = DateTime.Now;
        var done = progress == null ? null : new Progress<int>(n => progress.Report((n, regions.Count)));
        var ranked = await RunAsync(regions, done, ct).ConfigureAwait(false);
        if (game.Id != Profiles.Generic) await Task.Run(() => RegionHistory.Add(game.Id, at, ranked), ct).ConfigureAwait(false);
        return (ranked, note);
    }

    public async Task<List<RegionResult>> RunAsync(IReadOnlyList<RegionCandidate> regions, IProgress<int>? done, CancellationToken ct)
    {
        using var slots = new SemaphoreSlim(8);
        int finished = 0;
        var tasks = regions.Select(async region =>
        {
            await slots.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var result = await TestAsync(region, ct).ConfigureAwait(false);
                done?.Report(Interlocked.Increment(ref finished));
                return result;
            }
            finally { slots.Release(); }
        }).ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return RegionScore.Rank(results);
    }

    /// <summary>The first of the region's addresses that answers is pinged 10 times; a silent region keeps "no reply".</summary>
    private async Task<RegionResult> TestAsync(RegionCandidate region, CancellationToken ct)
    {
        foreach (var host in region.Hosts)
        {
            ct.ThrowIfCancellationRequested();
            if (await Pinger.ResolveAsync(host).ConfigureAwait(false) is not { } ip) continue;
            bool answers = await Task.Run(() => pinger.Icmp(ip, 800) != null || pinger.Tcp(ip, region.Port, 800) != null, ct).ConfigureAwait(false);
            if (!answers) continue;
            var stats = await pinger.SeriesAsync(ip, Pings, 300, region.Port, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new RegionResult(region, ip.ToString(), stats);
        }
        return new RegionResult(region, null, PingStats.None with { Sent = Pings });
    }
}

/// <summary>One region test, kept to show which region wins at each time of day.</summary>
public sealed class RegionRun
{
    public DateTime At { get; set; }
    public string TimeOfDay { get; set; } = "";
    public List<RegionRunEntry> Top { get; set; } = [];
}

public sealed class RegionRunEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public double Median { get; set; }
    public double Jitter { get; set; }
    public double Loss { get; set; }
    public double Score { get; set; }
}

/// <summary>A line of the "by time of day" summary: the region that won most often and its usual ping.</summary>
public sealed record TimeOfDayBest(string TimeOfDay, int Tests, string BestName, int Wins, double Median);

internal static class RegionHistory
{
    private static readonly object Gate = new();
    internal static string FilePath => Path.Combine(NetPaths.Root, "regions-history.json");

    public static Dictionary<string, List<RegionRun>> All()
    {
        lock (Gate) return NetJson.Read<Dictionary<string, List<RegionRun>>>(FilePath) ?? [];
    }

    public static void Add(string gameId, DateTime at, IReadOnlyList<RegionResult> ranked)
    {
        var run = new RegionRun
        {
            At = at,
            TimeOfDay = Snapshot.PartOfDay(at.Hour),
            Top = ranked.Where(r => r.Stats.Answered).Take(5).Select(r => new RegionRunEntry
            {
                Id = r.Region.Id, Name = r.Region.Name, Median = r.Stats.Median,
                Jitter = r.Stats.Jitter, Loss = r.Stats.LossPercent, Score = r.Score,
            }).ToList(),
        };
        if (run.Top.Count == 0) return;
        lock (Gate)
        {
            var all = NetJson.Read<Dictionary<string, List<RegionRun>>>(FilePath) ?? [];
            var list = all.TryGetValue(gameId, out var l) ? l : all[gameId] = [];
            list.Add(run);
            if (list.Count > 200) list.RemoveRange(0, list.Count - 200);
            NetJson.Write(FilePath, all);
        }
    }

    /// <summary>Per time of day: how many tests, which region came first most often, and that region's median ping.</summary>
    public static List<TimeOfDayBest> ByTimeOfDay(IEnumerable<RegionRun> runs)
    {
        string[] order = ["morning", "afternoon", "evening", "night"];
        return runs.Where(r => r.Top.Count > 0).GroupBy(r => r.TimeOfDay)
            .OrderBy(g => Array.IndexOf(order, g.Key))
            .Select(g =>
            {
                var best = g.GroupBy(r => r.Top[0].Id).OrderByDescending(w => w.Count()).ThenByDescending(w => w.Max(r => r.At)).First();
                var medians = best.Select(r => r.Top[0].Median).OrderBy(v => v).ToList();
                return new TimeOfDayBest(g.Key, g.Count(), best.First().Top[0].Name, best.Count(), Stats.Percentile(medians, 50));
            }).ToList();
    }
}
