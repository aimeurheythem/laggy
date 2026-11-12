using System.Net;

namespace Laggy.Net;

public interface IDiagnoser
{
    /// <summary>Connection info, pings and a route test; <paramref name="full"/> adds speed and bufferbloat.</summary>
    Task<Snapshot> RunAsync(bool full, IProgress<string>? progress, CancellationToken ct);
}

public sealed class Diagnoser(NetConfig config, IAdapterProbe adapters, IPinger pinger, IRouteTracer route, ILoadTester load, IGameDetector games) : IDiagnoser
{
    public async Task<Snapshot> RunAsync(bool full, IProgress<string>? progress, CancellationToken ct)
    {
        var now = DateTime.Now;
        var snap = new Snapshot { Taken = now, Hour = now.Hour, TimeOfDay = Snapshot.PartOfDay(now.Hour), Kind = full ? "Full" : "Quick" };
        progress?.Report("Reading your network adapter");
        snap.Adapter = await Task.Run(adapters.Read, ct).ConfigureAwait(false);
        if (!snap.Adapter.Connected)
        {
            snap.Error = "No network connection. Connect a cable or Wi-Fi and try again.";
            return snap;
        }

        // Router first (port 80 when it ignores ping), then the public targets, all at once for 10 seconds.
        var targets = new List<(TargetResult Result, IPAddress Ip, int Port)>();
        if (snap.Adapter.GatewayV4 is { } gw && IPAddress.TryParse(gw, out var gwIp))
            targets.Add((new TargetResult { Name = "Your router", Address = gw, Router = true }, gwIp, 80));
        foreach (var t in config.PingTargets.Where(t => !t.Ipv6 || snap.Adapter.HasIPv6))
            if (await Pinger.ResolveAsync(t.Host, t.Ipv6).ConfigureAwait(false) is { } ip)
                targets.Add((new TargetResult { Name = t.Name, Address = ip.ToString() }, ip, 443));
        progress?.Report($"Pinging {targets.Count} targets (10 s)");
        var series = targets.Select(t => pinger.SeriesAsync(t.Ip, 40, 250, t.Port, ct)).ToArray();
        var stats = await Task.WhenAll(series).ConfigureAwait(false);
        for (int i = 0; i < targets.Count; i++)
        {
            targets[i].Result.Stats = stats[i];
            snap.Pings.Add(targets[i].Result);
        }
        ct.ThrowIfCancellationRequested();

        if (await Pinger.ResolveAsync(config.RouteTarget).ConfigureAwait(false) is { } routeIp)
        {
            var router = snap.Pings.FirstOrDefault(p => p.Router)?.Stats;
            snap.Route = await route.TraceAsync(routeIp, router, snap.Adapter.IsWifi, 10, progress, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();

        if (full)
            snap.Load = await load.RunAsync(() => games.Find()?.Name, progress, ct).ConfigureAwait(false);
        // The load test turns a cancel into an error result; a cancelled check is never saved.
        ct.ThrowIfCancellationRequested();
        return snap;
    }
}
