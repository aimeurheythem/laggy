using System.Net;
using System.Net.NetworkInformation;

namespace Laggy.Net;

public sealed class RouteResult
{
    public string Target { get; set; } = "";
    public bool Reached { get; set; }
    public int Rounds { get; set; }
    public List<Hop> Hops { get; set; } = [];
    public Verdict? Verdict { get; set; }
}

public interface IRouteTracer
{
    /// <summary>An MTR-style route test: every router on the way, pinged <paramref name="rounds"/> times.</summary>
    Task<RouteResult> TraceAsync(IPAddress target, PingStats? router, bool wifi, int rounds, IProgress<string>? progress, CancellationToken ct);
}

public sealed class RouteTracer(IPinger pinger, IAsnLookup asn) : IRouteTracer
{
    private const int MaxHops = 30;
    private const int TimeoutMs = 1500;

    public async Task<RouteResult> TraceAsync(IPAddress target, PingStats? router, bool wifi, int rounds, IProgress<string>? progress, CancellationToken ct)
    {
        var result = new RouteResult { Target = target.ToString(), Rounds = rounds };
        progress?.Report("Finding the route to " + target);

        // Discovery: which TTL reaches the target. Twice, because routers drop some of these replies.
        int last = 0;
        int highestAnswered = 0;
        for (int attempt = 0; attempt < 2 && last == 0 && !ct.IsCancellationRequested; attempt++)
        {
            var replies = await Task.WhenAll(Enumerable.Range(1, MaxHops).Select(ttl => pinger.TtlAsync(target, ttl, TimeoutMs))).ConfigureAwait(false);
            for (int i = 0; i < replies.Length; i++)
            {
                if (replies[i].Answered) highestAnswered = Math.Max(highestAnswered, i + 1);
                if (replies[i].Status == IPStatus.Success) { last = i + 1; break; }
            }
        }
        result.Reached = last > 0;
        if (last == 0) last = Math.Min(MaxHops, Math.Max(highestAnswered, 1));

        var samples = Enumerable.Range(0, last).Select(_ => new List<HopReply>()).ToArray();
        for (int round = 0; round < rounds && !ct.IsCancellationRequested; round++)
        {
            progress?.Report($"Testing the route: round {round + 1} of {rounds}");
            var started = DateTime.UtcNow;
            var replies = await Task.WhenAll(Enumerable.Range(1, last).Select(ttl => pinger.TtlAsync(target, ttl, TimeoutMs))).ConfigureAwait(false);
            for (int i = 0; i < last; i++) samples[i].Add(replies[i]);
            var wait = TimeSpan.FromMilliseconds(500) - (DateTime.UtcNow - started);
            if (wait > TimeSpan.Zero)
            {
                try { await Task.Delay(wait, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        for (int i = 0; i < last; i++)
        {
            var list = samples[i];
            var from = list.Where(r => r.Answered && r.From != null).GroupBy(r => r.From!.ToString())
                .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            var stats = Stats.Compute(list.Select(r => r.Answered ? r.Ms : (double?)null).ToList());
            var hop = new Hop
            {
                Ttl = i + 1, Address = from, Sent = stats.Sent, Received = stats.Received,
                Median = stats.Median, P95 = stats.P95, Jitter = stats.Jitter,
            };
            if (from != null && IPAddress.TryParse(from, out var ip))
            {
                hop.IsPrivate = Pinger.IsPrivate(ip);
                hop.IsCarrierNat = Pinger.IsCarrierNat(ip);
            }
            result.Hops.Add(hop);
        }

        progress?.Report("Looking up who runs each router");
        await Task.WhenAll(result.Hops.Where(h => h.Address != null && !h.IsPrivate).Select(async h =>
        {
            var info = await asn.LookupAsync(IPAddress.Parse(h.Address!)).ConfigureAwait(false);
            h.Asn = info?.Asn;
            h.AsName = info?.Name;
        })).ConfigureAwait(false);

        result.Verdict = LagLocator.Locate(result.Hops, router, wifi, result.Reached);
        return result;
    }
}
