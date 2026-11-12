namespace Laggy.Net;

/// <summary>What the one-click network Boost changed, so Undo puts back exactly that.</summary>
public sealed class BoostState
{
    public DateTime At { get; set; }
    public string Grade { get; set; } = "";
    /// <summary>Where the route test found the lag (LagLocator headline), or null when the line was clean.</summary>
    public string? LagSource { get; set; }
    public LatencySample? Before { get; set; }
    public LatencySample? After { get; set; }

    /// <summary>The DNS Boost set (null = kept the current one), and how many servers it compared.</summary>
    public string? DnsSetTo { get; set; }
    public string? DnsKept { get; set; }
    public int DnsTested { get; set; }
    /// <summary>Uncached lookup time saved, in ms.</summary>
    public double DnsGainMs { get; set; }

    /// <summary>Tweaks that were off and Boost turned on (tweaks already on are left alone by Undo).</summary>
    public List<string> TweaksTurnedOn { get; set; } = [];
    public bool GuardTurnedOn { get; set; }
    public bool GuardWasEnabled { get; set; }
    public int PreviousLimitPercent { get; set; }
    public bool LiveTurnedOn { get; set; }
    /// <summary>Names of the games whose profiles Boost used.</summary>
    public List<string> Games { get; set; } = [];

    public bool ChangedSomething => DnsSetTo != null || TweaksTurnedOn.Count > 0 || GuardTurnedOn || LiveTurnedOn;
}

/// <summary>The tweaks and Guard limit the games in My Games ask for.</summary>
public sealed record BoostPlan(IReadOnlyList<string> Tweaks, bool Guard, int LimitPercent, IReadOnlyList<string> Games);

public static class BoostRules
{
    /// <summary>
    /// A letter for how steady the line is, from the closest internet target's jitter and lost pings, and the last
    /// bufferbloat grade when there is one (the worse of the two wins). Distance to a server isn't graded: a far
    /// server is slow for everyone, but jitter and loss are what make a match feel laggy.
    /// </summary>
    public static string Grade(PingStats internet, string? bloatGrade = null)
    {
        if (!internet.Answered) return "F";
        double jitter = double.IsNaN(internet.Jitter) ? 0 : internet.Jitter;
        double loss = internet.LossPercent;
        string g = jitter < 5 && loss < 0.5 ? "A"
            : jitter < 10 && loss < 1 ? "B"
            : jitter < 20 && loss < 2 ? "C"
            : jitter < 40 && loss < 5 ? "D"
            : "F";
        return Worse(g, bloatGrade);
    }

    private static readonly string[] Order = ["A+", "A", "B", "C", "D", "E", "F"];

    private static string Worse(string a, string? b)
    {
        int ia = Array.IndexOf(Order, a), ib = b == null ? -1 : Array.IndexOf(Order, b);
        return ib > ia ? Order[ib] : a;
    }

    /// <summary>How full the grade ring is drawn.</summary>
    public static double RingValue(string grade) => grade switch
    {
        "A+" => 100, "A" => 92, "B" => 76, "C" => 58, "D" => 40, "E" => 28, "F" => 18, _ => 0,
    };

    /// <summary>
    /// The union of the profiles for the games in My Games (matched by exe name), the Guard on if any profile wants
    /// it, at the lowest limit any of them asks for. No known game: the generic profile.
    /// </summary>
    public static BoostPlan Plan(NetConfig config, IEnumerable<string> myGames)
    {
        var exes = myGames.Select(Path.GetFileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var games = config.Games.Where(g => g.Exes.Any(exes.Contains)).ToList();
        var profiles = games.Select(g => Profiles.For(config, g.Id)).Distinct().ToList();
        if (profiles.Count == 0) profiles.Add(Profiles.For(config, Profiles.Generic));
        var tweaks = profiles.SelectMany(p => p.Tweaks).Distinct().ToList();
        var guarded = profiles.Where(p => p.Guard).ToList();
        int limit = guarded.Count == 0 ? 75 : Math.Clamp(guarded.Min(p => p.LimitPercent), 50, 95);
        return new BoostPlan(tweaks, guarded.Count > 0, limit, games.Select(g => g.Name).ToList());
    }

    /// <summary>
    /// The DNS server to switch to, or null to keep the current one: the fastest public server that answered, only
    /// when it beats the current server by at least 10% (a smaller gain isn't worth changing a system setting).
    /// </summary>
    public static DnsResult? PickDns(IReadOnlyList<DnsResult> ranked)
    {
        var best = ranked.FirstOrDefault(r => r.Answered && r.Server.Kind == "public");
        if (best == null) return null;
        var current = ranked.FirstOrDefault(r => r.Server.IsCurrent);
        if (current is { Answered: true } && best.Score >= current.Score * 0.9) return null;
        return best;
    }

    /// <summary>
    /// The short line under the FPS counter right after a ping spike in a match (for 5 seconds), or null.
    /// It says whose side the lag is on; a player with a bad connection shows up as the server side.
    /// </summary>
    public static string? LagNote(Spike? last, DateTime now)
    {
        if (last == null || now - last.At > TimeSpan.FromSeconds(5) || now < last.At) return null;
        return last.Cause switch
        {
            SpikeCause.Local => "Lag: your PC or Wi-Fi",
            SpikeCause.OtherApp => $"Lag: {Path.GetFileNameWithoutExtension(last.App ?? "an app")} is using your internet",
            SpikeCause.Isp => "Lag: your internet provider",
            _ => "Lag: server or other player",
        };
    }
}
