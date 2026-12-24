namespace Laggy.Net;

/// <summary>The last minute of pings to one target, for its normal level and jitter.</summary>
public sealed class RollingStats(int capacity = 60)
{
    private readonly Queue<double> _values = new();

    public int Count => _values.Count;

    public void Add(double ms)
    {
        _values.Enqueue(ms);
        while (_values.Count > capacity) _values.Dequeue();
    }

    public double Median
    {
        get
        {
            if (_values.Count == 0) return double.NaN;
            var sorted = _values.OrderBy(v => v).ToList();
            return Stats.Percentile(sorted, 50);
        }
    }

    public double Jitter => Stats.Jitter(_values.ToList());
}

public enum SpikeCause { Local, OtherApp, Isp, Server }

/// <summary>A ping spike during a match and the most likely reason, from what was measured at that second.</summary>
public sealed record Spike(DateTime At, string Target, double? Ms, double Normal, SpikeCause Cause, string? App)
{
    public string Text => Cause switch
    {
        SpikeCause.Local => "Your PC or local network: the router spiked too",
        SpikeCause.OtherApp => $"{App} was using the connection heavily",
        SpikeCause.Isp => "Your ISP: its first router spiked too",
        _ => "The game server or the route to it",
    };
}

public static class SpikeRules
{
    /// <summary>
    /// A lost reply, or one above the last minute's median plus max(15 ms, 3 x jitter). Needs 10 replies of history
    /// first, so the start of a match doesn't count as spikes.
    /// </summary>
    public static bool IsSpike(double? ms, RollingStats history)
    {
        if (history.Count < 10) return false;
        if (ms == null) return true;
        double jitter = history.Jitter;
        return ms.Value > history.Median + Math.Max(15, 3 * (double.IsNaN(jitter) ? 0 : jitter));
    }

    /// <summary>
    /// Whether a lost ping to the game server counts as lag. Google's match servers drop about 1 ping in 20 while the
    /// match itself runs smoothly (the 2026-12-13 reports: 5.5% lost, the game's packets on time those seconds), so a
    /// lost ping counts only when the game's own packets were late that second, or when they can't be seen (no ETW yet).
    /// </summary>
    public static bool LostPingIsLag(bool? packetsStalled) => packetsStalled != false;

    /// <summary>Checked in order: the router (local), another app's heavy traffic, the ISP's first router, else the server.</summary>
    public static (SpikeCause Cause, string? App) Classify(bool routerSpiked, string? heavyApp, bool ispSpiked) =>
        routerSpiked ? (SpikeCause.Local, null)
        : heavyApp != null ? (SpikeCause.OtherApp, heavyApp)
        : ispSpiked ? (SpikeCause.Isp, null)
        : (SpikeCause.Server, null);

    /// <summary>The app (not the game) that moved the most data, if it used at least a third of the upload or 20 Mbps of download.</summary>
    public static string? HeavyApp(IEnumerable<AppTraffic> traffic, ISet<int> gamePids, double uploadMbps)
    {
        double upLimit = Math.Max(1, uploadMbps / 3);
        return traffic.Where(t => !t.Pids.Any(gamePids.Contains))
            .Where(t => t.UpMbps >= upLimit || t.DownMbps >= 20)
            .OrderByDescending(t => t.UpMbps / upLimit + t.DownMbps / 20)
            .Select(t => t.Exe).FirstOrDefault();
    }
}
