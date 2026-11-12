namespace Laggy.Net;

/// <summary>One router on the way to a server, measured over several rounds.</summary>
public sealed class Hop
{
    public int Ttl { get; set; }
    public string? Address { get; set; }
    public bool IsPrivate { get; set; }
    public bool IsCarrierNat { get; set; }
    public int Sent { get; set; }
    public int Received { get; set; }
    public double Median { get; set; } = double.NaN;
    public double P95 { get; set; } = double.NaN;
    public double Jitter { get; set; } = double.NaN;
    public int? Asn { get; set; }
    public string? AsName { get; set; }

    public double LossPercent => Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent;
    /// <summary>How far the slow replies sit above the typical one.</summary>
    public double Spread => Received == 0 ? double.NaN : P95 - Median;
    public bool Answered => Received > 0;
}

public enum LagWhere { None, Local, Router, Isp, Beyond, Unknown }

/// <summary>Where trouble on the route starts, in plain words.</summary>
public sealed record Verdict(LagWhere Where, int? Ttl, string Headline, string Detail);

/// <summary>
/// Reads a route test like a network engineer would. Loss or spikes at one router only matter when every router
/// after it shows them too; otherwise that router is just slow to answer pings (they deprioritise it).
/// </summary>
public static class LagLocator
{
    public const double LossBad = 2.0;
    public const double SpreadBad = 20.0;

    public static Verdict Locate(IReadOnlyList<Hop> hops, PingStats? router, bool wifi, bool reached)
    {
        var answered = hops.Where(h => h.Answered).ToList();
        if (answered.Count == 0)
            return new Verdict(LagWhere.Unknown, null, "The route test got no replies",
                "No router on the way answered. Something on this PC or network blocks the test (some firewalls and VPNs do).");

        if (router is { Answered: true } r && RouterBad(r, wifi))
            return new Verdict(LagWhere.Local, 1, "The problem is on your side: this PC, its cable or Wi-Fi, or the router",
                $"Even your router answers badly: {Describe(r.LossPercent, r.P95 - r.Median, r.P95)}. " +
                (wifi ? "Wi-Fi is the most likely cause. Try a cable." : "Check the cable and restart the router."));
        if (router is { Answered: false, Sent: > 0 })
            return new Verdict(LagWhere.Local, 1, "Your router doesn't answer",
                "Laggy couldn't reach your router at all. Check that this PC is connected.");

        var dest = answered[^1];
        bool lossy = dest.LossPercent >= LossBad;
        bool spiky = dest.Spread >= SpreadBad;
        string tail = reached ? "" : " (the server itself doesn't answer ping, so this is the last router that did)";
        if (!lossy && !spiky)
        {
            var noisy = answered.Take(answered.Count - 1).FirstOrDefault(h => h.LossPercent >= LossBad || h.Spread >= SpreadBad);
            return new Verdict(LagWhere.None, null, "No problem found right now",
                $"Everything from this PC to {dest.Address}{tail} is clean: {Describe(dest.LossPercent, dest.Spread, dest.P95)}." +
                (noisy != null ? $" Hop {noisy.Ttl} drops or delays some pings, but the routers after it don't, so it only answers pings slowly; it doesn't slow your traffic." : ""));
        }

        // The first router from which the problem carries on all the way to the end.
        int start = answered.Count - 1;
        for (int i = 0; i < answered.Count - 1; i++)
        {
            if (!Shows(answered[i], lossy, spiky, strict: true)) continue;
            if (answered.Skip(i + 1).All(h => Shows(h, lossy, spiky, strict: false)))
            {
                start = i;
                break;
            }
        }
        var hop = answered[start];
        var where = Place(answered, start);
        string what = $"From hop {hop.Ttl} ({hop.Address}{(hop.AsName != null ? ", " + hop.AsName : "")}) onwards: {Describe(hop.LossPercent, hop.Spread, hop.P95)}{tail}.";
        return where switch
        {
            LagWhere.Local => new Verdict(where, hop.Ttl, "The problem is on your side: this PC, its cable or Wi-Fi, or the router",
                what + (wifi ? " Wi-Fi is the most likely cause. Try a cable." : " Check the cable and restart the router.")),
            LagWhere.Router => new Verdict(where, hop.Ttl, "The problem starts between your router and your ISP",
                what + " That is the line, the modem or ONT, or the ISP's first router. If it keeps happening, report it to your ISP with this result."),
            LagWhere.Isp => new Verdict(where, hop.Ttl, "The problem is inside your ISP's network",
                what + " Nothing on your PC causes this, and only your ISP can fix it. It is often worst in the evening when everyone is online."),
            _ => new Verdict(LagWhere.Beyond, hop.Ttl, "The problem is past your ISP",
                what + " Neither you nor your ISP control that part of the route. A different game region may avoid it."),
        };
    }

    private static bool RouterBad(PingStats r, bool wifi) =>
        r.LossPercent >= LossBad || r.P95 - r.Median >= (wifi ? 30 : 10) || r.Median >= (wifi ? 20 : 5);

    private static bool Shows(Hop h, bool lossy, bool spiky, bool strict) =>
        (lossy && h.LossPercent >= (strict ? LossBad : LossBad / 2)) || (spiky && h.Spread >= (strict ? SpreadBad : SpreadBad / 2));

    /// <summary>Which part of the path a hop belongs to: your router, the line to the ISP, the ISP, or beyond.</summary>
    public static LagWhere Place(IReadOnlyList<Hop> answered, int index)
    {
        var hop = answered[index];
        if (hop.Ttl == 1) return LagWhere.Local;
        int firstPublic = -1;
        for (int i = 0; i < answered.Count; i++)
            if (!answered[i].IsPrivate) { firstPublic = i; break; }
        if (hop.IsCarrierNat) return LagWhere.Isp;
        if (firstPublic < 0 || index < firstPublic) return hop.IsPrivate ? LagWhere.Router : LagWhere.Isp;
        if (index == firstPublic) return LagWhere.Router;
        var ispAsn = answered[firstPublic].Asn;
        // A private address past the first public router is inside whichever network the route was last seen in.
        var asn = hop.Asn;
        if (asn == null && hop.IsPrivate)
            for (int i = index - 1; i >= firstPublic && asn == null; i--)
                if (!answered[i].IsPrivate) asn = answered[i].Asn;
        if (ispAsn != null && asn != null) return asn == ispAsn ? LagWhere.Isp : LagWhere.Beyond;
        // No AS numbers: the first three public routers count as the ISP.
        return index - firstPublic < 3 ? LagWhere.Isp : LagWhere.Beyond;
    }

    private static string Describe(double loss, double spread, double p95)
    {
        var parts = new List<string>();
        parts.Add(loss >= 0.05 ? $"{loss:0.#}% of pings lost" : "no pings lost");
        if (!double.IsNaN(spread)) parts.Add(spread >= SpreadBad ? $"spikes up to {Stats.Ms(p95)}" : "steady times");
        return string.Join(", ", parts);
    }
}
