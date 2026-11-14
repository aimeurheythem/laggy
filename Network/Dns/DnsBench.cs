using System.Diagnostics;
using System.Net;
using DnsClient;

namespace Laggy.Net;

/// <summary>A DNS server to benchmark: your current one, a public provider from the config, or one you added.</summary>
public sealed record DnsCandidate(string Id, string Name, IReadOnlyList<string> V4, IReadOnlyList<string> V6, string Kind, bool Verified, string? Note)
{
    public bool IsCurrent => Kind == "current";
}

/// <summary>
/// One server's result. Cached = answers it already had (what most lookups are); uncached = a made-up name it has to
/// ask the domain's own servers about. Score = cached median + half the uncached median + 10 ms per 1% failed.
/// </summary>
public sealed record DnsResult(DnsCandidate Server, string Address, PingStats Cached, PingStats Uncached, bool V6Works)
{
    public int Sent => Cached.Sent + Uncached.Sent;
    public int Failed => Sent - Cached.Received - Uncached.Received;
    public double FailPercent => Sent == 0 ? 100 : 100.0 * Failed / Sent;
    public bool Answered => Cached.Answered;
    public double Score => DnsScore.Of(Cached, Uncached, FailPercent);
}

public static class DnsScore
{
    /// <summary>
    /// What a failed lookup costs: Windows waits about a second before it asks again, so each 1% failed adds about
    /// 10 ms to the average lookup. (It was 20 per 1%, which let one lost lookup out of two dozen outweigh a server
    /// five times faster.)
    /// </summary>
    public const double PerFailPercent = 10;

    public static double Of(PingStats cached, PingStats uncached, double failPercent) =>
        !cached.Answered ? double.PositiveInfinity
        : cached.Median + 0.5 * (uncached.Answered ? uncached.Median : 1000) + PerFailPercent * failPercent;

    public static List<DnsResult> Rank(IEnumerable<DnsResult> results) =>
        results.OrderBy(r => r.Answered ? 0 : 1).ThenBy(r => r.Score).ThenBy(r => r.Server.Name).ToList();
}

public interface IDnsQuery
{
    /// <summary>Time in ms for one A lookup of <paramref name="name"/> at <paramref name="server"/>, or null on timeout or error. A "no such name" answer counts as an answer.</summary>
    Task<double?> TimeAsync(IPAddress server, string name, CancellationToken ct);
}

/// <summary>Plain UDP lookups with DnsClient: no cache on this side, no retries, 2 second timeout.</summary>
public sealed class DnsClientQuery : IDnsQuery
{
    public async Task<double?> TimeAsync(IPAddress server, string name, CancellationToken ct)
    {
        var client = new LookupClient(new LookupClientOptions(new NameServer(server))
        {
            UseCache = false,
            Retries = 0,
            Timeout = TimeSpan.FromSeconds(2),
            ThrowDnsErrors = false,
            ContinueOnDnsError = false,
            UseTcpFallback = true,
        });
        var watch = Stopwatch.StartNew();
        try
        {
            var reply = await client.QueryAsync(name, QueryType.A, QueryClass.IN, ct).ConfigureAwait(false);
            watch.Stop();
            return reply.HasError && reply.Header.ResponseCode != DnsHeaderResponseCode.NotExistentDomain ? null : watch.Elapsed.TotalMilliseconds;
        }
        catch (DnsResponseException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (System.Net.Sockets.SocketException) { return null; }
    }
}

/// <summary>Benchmarks DNS servers one after another so they don't compete for the line.</summary>
public sealed class DnsBenchmark(IDnsQuery query)
{
    public const int CachedRepeats = 3;

    /// <summary>The servers to test: your current DNS first, then the providers in the config, then your own.</summary>
    public static List<DnsCandidate> Candidates(NetConfig config, IReadOnlyList<string> currentDns, IEnumerable<string> custom)
    {
        var list = new List<DnsCandidate>();
        var current = currentDns.Where(s => IPAddress.TryParse(s, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).ToList();
        if (current.Count > 0)
        {
            var ip = IPAddress.Parse(current[0]);
            string note = IPAddress.IsLoopback(ip) ? "A program on this PC answers DNS (for example a VPN or filter)."
                : Pinger.IsPrivate(ip) ? "Your router, which passes lookups on to your ISP's DNS."
                : config.DnsServers.Any(d => d.V4.Contains(current[0])) ? "Already a public DNS provider."
                : "Your ISP's DNS server.";
            list.Add(new DnsCandidate("current", "Your current DNS", current, [], "current", true, note));
        }
        foreach (var d in config.DnsServers.Where(d => d.V4.Count > 0))
            list.Add(new DnsCandidate(d.Id, d.Name, d.V4, d.V6, "public", d.Verified, d.Source));
        foreach (var c in custom.Where(c => IPAddress.TryParse(c, out _)).Distinct())
            list.Add(new DnsCandidate("custom-" + c, c, [c], [], "custom", false, "Added by you"));
        return list;
    }

    public async Task<List<DnsResult>> RunAsync(IReadOnlyList<DnsCandidate> servers, IReadOnlyList<string> domains, bool testV6, IProgress<(int Done, string Name)>? progress, CancellationToken ct)
    {
        var results = new List<DnsResult>();
        for (int i = 0; i < servers.Count; i++)
        {
            progress?.Report((i, servers[i].Name));
            results.Add(await TestAsync(servers[i], domains, testV6, ct).ConfigureAwait(false));
        }
        progress?.Report((servers.Count, ""));
        return DnsScore.Rank(results);
    }

    internal async Task<DnsResult> TestAsync(DnsCandidate server, IReadOnlyList<string> domains, bool testV6, CancellationToken ct)
    {
        var ip = IPAddress.Parse(server.V4[0]);
        var cached = new List<double?>();
        var uncached = new List<double?>();
        foreach (var domain in domains)
        {
            ct.ThrowIfCancellationRequested();
            // The first lookup puts the name in the server's cache (if it wasn't); the next ones are timed.
            await query.TimeAsync(ip, domain, ct).ConfigureAwait(false);
            for (int r = 0; r < CachedRepeats; r++) cached.Add(await query.TimeAsync(ip, domain, ct).ConfigureAwait(false));
            uncached.Add(await query.TimeAsync(ip, UncachedName(domain), ct).ConfigureAwait(false));
        }
        bool v6 = false;
        if (testV6 && server.V6.Count > 0 && IPAddress.TryParse(server.V6[0], out var ip6))
            v6 = await query.TimeAsync(ip6, domains[0], ct).ConfigureAwait(false) != null;
        return new DnsResult(server, server.V4[0], Stats.Compute(cached), Stats.Compute(uncached), v6);
    }

    /// <summary>A name nobody has asked for yet, under a real domain, so the server must ask that domain's own servers.</summary>
    internal static string UncachedName(string domain) => $"laggy-{Guid.NewGuid():N}"[..18] + "." + domain;
}
