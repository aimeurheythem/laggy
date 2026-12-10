using System.Text.Json.Nodes;

namespace Laggy.Net;

/// <summary>
/// Marks the known games' outgoing packets with DSCP 46 (Expedited Forwarding) through saved QoS policies named
/// Laggy_DSCP_&lt;exe&gt;. Nothing touches the game: Windows marks the packets after they leave it.
/// </summary>
public sealed class DscpChange(Func<IQosStore> store, Func<IEnumerable<string>> exes) : IChange
{
    private IQosStore qos => store();
    public const string Prefix = Edition.Prefix + "DSCP_";
    public const int Ef = 46;

    public static string PolicyName(string exe) => Prefix + PowerShellQosStore.Safe(exe);

    private List<string> Wanted() => exes().Select(e => e.ToLowerInvariant()).Distinct().ToList();

    private List<(string Name, string Store)> Existing() =>
        qos.ListAsync(Prefix).GetAwaiter().GetResult().Where(p => p.Store == PowerShellQosStore.Saved).ToList();

    public bool IsApplied()
    {
        var have = Existing().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var want = Wanted();
        return want.Count > 0 && want.All(e => have.Contains(PolicyName(e)));
    }

    /// <summary>Laggy_DSCP_ policies that already existed (normally none), so Restore leaves exactly those.</summary>
    public JsonNode? Capture() => new JsonArray(Existing().Select(p => (JsonNode?)p.Name).ToArray());

    public void Apply()
    {
        var policies = Wanted().Select(e => new QosPolicy(PolicyName(e), e, 0, PowerShellQosStore.Saved, Ef)).ToList();
        var error = qos.CreateAsync(policies).GetAwaiter().GetResult();
        if (error != null) throw new InvalidOperationException(error);
    }

    public void Restore(JsonNode? saved)
    {
        var keep = (saved as JsonArray)?.Select(n => n?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var remove = Existing().Where(p => !keep.Contains(p.Name)).ToList();
        if (remove.Count > 0 && !qos.RemoveAsync(remove).GetAwaiter().GetResult())
            throw new InvalidOperationException("Windows didn't remove the Laggy_DSCP_ QoS policies.");
    }
}

/// <summary>How much a tweak can do for online play, in plain words. Placebo-risk = popular, but rarely measurable.</summary>
public enum NetImpact { High, Medium, Low, PlaceboRisk }

/// <summary>A catalog tweak as the Tweaks tab shows it: why it matters for online games and an honest impact label.</summary>
public sealed record NetTweakDef(string Id, NetImpact Impact, string Why);

public static class NetTweaks
{
    /// <summary>The tweaks on the Tweaks tab, most useful first. Ids point at Laggy's existing catalog.</summary>
    public static readonly NetTweakDef[] All =
    [
        new("net.delivery", NetImpact.Medium,
            "Windows can upload updates to other people's PCs in the background. Upload is the narrow side of your line, and a busy upload is the most common cause of ping spikes."),
        new("net.nicpower", NetImpact.Medium,
            "Energy-Efficient Ethernet lets the link doze between packets and wake up when traffic comes. Some adapters (Realtek among them) add small delay spikes when they wake."),
        new("gaming.dvr", NetImpact.Low,
            "Game Bar background recording keeps the GPU and disk busy. It costs frames rather than ping, but frame drops feel like lag."),
        new("gaming.gamemode", NetImpact.Low,
            "Game Mode gives the game priority and holds back Windows Update installs and notifications while you play."),
        new("power.plan", NetImpact.Low,
            "A high-performance power plan keeps the processor from sleeping between bursts of network work. Mostly helps laptops and power-saving desktops."),
        new("net.interrupts", NetImpact.Low,
            "The adapter reports each packet to the processor right away instead of grouping them. Saves a fraction of a millisecond; uses a little more CPU."),
        new("net.throttling", NetImpact.PlaceboRisk,
            "Removes a limit Windows applies to network processing while media plays. Popular in tweak guides, but rarely measurable on a modern PC."),
        new("input.mmcss", NetImpact.PlaceboRisk,
            "SystemResponsiveness: how much processor time Windows keeps for background tasks while games and media run. Rarely changes ping."),
        new("net.nagle", NetImpact.PlaceboRisk,
            "Turns off TCP packet bundling (Nagle). CS2, Valorant, Fortnite, FC and eFootball send game traffic over UDP, which Nagle never touches."),
        new("net.dscp", NetImpact.PlaceboRisk,
            "Marks game packets as urgent (DSCP 46). Only helps if your router or ISP honours the mark; most home routers and ISPs ignore or erase it."),
    ];

    public static string Label(NetImpact i) => i switch
    {
        NetImpact.High => "High",
        NetImpact.Medium => "Medium",
        NetImpact.Low => "Low",
        _ => "Placebo-risk",
    };
}

/// <summary>Ping to the router and to the internet target, measured just before and just after a change.</summary>
public sealed record LatencySample(PingStats Router, PingStats Internet);

public enum TrialVerdict { Better, Same, Mixed, Worse, NotMeasured }

/// <summary>One "measure, change, measure" run of a tweak.</summary>
public sealed class TweakTrial
{
    public string Id { get; set; } = "";
    public DateTime At { get; set; }
    /// <summary>True when the trial turned the tweak on; false when it turned it off.</summary>
    public bool TurnedOn { get; set; }
    public LatencySample? Before { get; set; }
    public LatencySample? After { get; set; }
    public TrialVerdict Verdict { get; set; }
    public string Summary { get; set; } = "";
}

public static class TrialRules
{
    public const int Pings = 20;

    /// <summary>
    /// Compares the internet target before and after (median, 95th percentile, jitter, loss). A change counts only
    /// when it's above run-to-run noise: more than 1 ms and 5%, or 1 point of loss.
    /// </summary>
    public static (TrialVerdict Verdict, string Summary) Judge(LatencySample before, LatencySample after)
    {
        var b = before.Internet;
        var a = after.Internet;
        if (!b.Answered || !a.Answered) return (TrialVerdict.NotMeasured, "The internet target didn't answer, so there's nothing to compare.");
        int better = 0, worse = 0;
        void Check(double x, double y)
        {
            if (!SnapshotCompare.Meaningful(x, y)) return;
            if (y < x) better++; else worse++;
        }
        Check(b.Median, a.Median);
        Check(b.P95, a.P95);
        Check(b.Jitter, a.Jitter);
        double lossChange = a.LossPercent - b.LossPercent;
        if (Math.Abs(lossChange) >= 1) { if (lossChange < 0) better++; else worse++; }

        string numbers = $"Median {Stats.Ms(b.Median)} to {Stats.Ms(a.Median)}, 95% under {Stats.Ms(b.P95)} to {Stats.Ms(a.P95)}, jitter {Stats.Ms(b.Jitter)} to {Stats.Ms(a.Jitter)}, lost {b.LossPercent:0}% to {a.LossPercent:0}%.";
        var verdict = better > 0 && worse == 0 ? TrialVerdict.Better
            : worse > 0 && better == 0 ? TrialVerdict.Worse
            : better > 0 ? TrialVerdict.Mixed
            : TrialVerdict.Same;
        return (verdict, numbers);
    }
}

internal static class TweakTrials
{
    private static readonly object Gate = new();
    internal static string FilePath => Path.Combine(NetPaths.Root, "tweak-trials.json");

    public static Dictionary<string, TweakTrial> Latest()
    {
        lock (Gate)
            return (NetJson.Read<List<TweakTrial>>(FilePath) ?? []).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.MaxBy(t => t.At)!);
    }

    public static void Add(TweakTrial trial)
    {
        lock (Gate)
        {
            var list = NetJson.Read<List<TweakTrial>>(FilePath) ?? [];
            list.Add(trial);
            if (list.Count > 300) list.RemoveRange(0, list.Count - 300);
            NetJson.Write(FilePath, list);
        }
    }
}
