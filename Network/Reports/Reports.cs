using System.Globalization;
using System.Net;
using System.Text;

namespace Laggy.Net;

/// <summary>One background test: ping to the router and the internet target, about 15 seconds of pings.</summary>
public sealed class HourlyProbe
{
    public DateTime At { get; set; }
    public int Hour { get; set; }
    public string TimeOfDay { get; set; } = "";
    public string Target { get; set; } = "";
    public PingStats Router { get; set; } = PingStats.None;
    public PingStats Internet { get; set; } = PingStats.None;
}

/// <summary>One hour of the day, over every probe and match taken in that hour.</summary>
public sealed record HourSummary(int Hour, int Samples, double Median, double P95, double Loss)
{
    /// <summary>Median + half the spread to the 95th percentile + 10 per 1% lost: lower is better.</summary>
    public double Score => Median + 0.5 * Math.Max(0, P95 - Median) + 10 * Loss;
}

public static class BestHours
{
    /// <summary>Hours need this many samples before they are ranked.</summary>
    public const int MinSamples = 2;

    /// <summary>
    /// Per hour of the day: the median of the probes' internet medians and 95th percentiles, and the average loss.
    /// Match sessions count too (their main line), so evenings you play are covered even without probes.
    /// </summary>
    public static List<HourSummary> Compute(IEnumerable<HourlyProbe> probes, IEnumerable<MatchSession> sessions)
    {
        var points = probes.Where(p => p.Internet.Answered).Select(p => (p.Hour, p.Internet))
            .Concat(sessions.Select(s => (s.Hour, s.Targets.LastOrDefault()?.Stats ?? PingStats.None)).Where(x => x.Item2.Answered));
        return points.GroupBy(x => x.Hour).OrderBy(g => g.Key).Select(g =>
        {
            var med = g.Select(x => x.Item2.Median).OrderBy(v => v).ToList();
            var p95 = g.Select(x => x.Item2.P95).OrderBy(v => v).ToList();
            return new HourSummary(g.Key, g.Count(), Stats.Percentile(med, 50), Stats.Percentile(p95, 50), g.Average(x => x.Item2.LossPercent));
        }).ToList();
    }

    /// <summary>Ranked hours with enough samples, best first.</summary>
    public static List<HourSummary> Ranked(IEnumerable<HourSummary> hours) =>
        hours.Where(h => h.Samples >= MinSamples).OrderBy(h => h.Score).ToList();

    /// <summary>Joins neighbouring hours into ranges: [20, 21, 22] becomes "20:00 to 23:00".</summary>
    public static List<string> Ranges(IEnumerable<int> hours)
    {
        var list = hours.Distinct().OrderBy(h => h).ToList();
        var result = new List<string>();
        for (int i = 0; i < list.Count;)
        {
            int start = list[i], end = start;
            while (i + 1 < list.Count && list[i + 1] == end + 1) end = list[++i];
            i++;
            result.Add($"{start:00}:00 to {(end + 1) % 24:00}:00");
        }
        return result;
    }
}

internal static class ProbeStore
{
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(NetPaths.Probes, "probes.json");
    /// <summary>About 60 days of hourly tests.</summary>
    public const int Keep = 24 * 60;

    public static List<HourlyProbe> All()
    {
        lock (Gate) return NetJson.Read<List<HourlyProbe>>(FilePath) ?? [];
    }

    public static void Add(HourlyProbe p)
    {
        lock (Gate)
        {
            var list = NetJson.Read<List<HourlyProbe>>(FilePath) ?? [];
            list.Add(p);
            if (list.Count > Keep) list.RemoveRange(0, list.Count - Keep);
            NetJson.Write(FilePath, list);
        }
    }
}

/// <summary>
/// Hourly background tests while Laggy runs: 30 pings each to the router and the internet target, never while a game
/// runs and never when offline. No speed test, so it uses almost no data.
/// </summary>
public sealed class HourlyProbes(IGameDetector games, IPinger pinger, IAdapterProbe adapters, Func<NetConfig> config)
{
    public const int Pings = 30;
    private Timer? _timer;
    private int _running;

    public event Action? Changed;
    public DateTime? LastRun { get; private set; }
    public string? LastSkip { get; private set; }

    private static NetSettings S => NetSettings.Current;

    public void Apply()
    {
        if (S.HourlyEnabled) _timer ??= new Timer(_ => _ = TickAsync(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5));
        else
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>Runs a probe when the last one is at least 55 minutes old.</summary>
    internal async Task TickAsync()
    {
        if (!S.HourlyEnabled) return;
        var last = LastRun ?? ProbeStore.All().LastOrDefault()?.At;
        if (last is { } l && DateTime.Now - l < TimeSpan.FromMinutes(55)) return;
        await RunAsync(manual: false).ConfigureAwait(false);
    }

    /// <summary>One probe now. Returns it, or null when skipped (game running, offline, already running).</summary>
    public async Task<HourlyProbe?> RunAsync(bool manual)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return null;
        try
        {
            if (games.Find() is { } game) return Skip($"{game.Name} was running, so the test waited.");
            var adapter = adapters.Read();
            if (!adapter.Connected) return Skip("No connection, so the test was skipped.");
            var cfg = config();
            var router = adapter.GatewayV4 is { } gw && IPAddress.TryParse(gw, out var g) ? g : null;
            var far = await Pinger.ResolveAsync(cfg.RouteTarget).ConfigureAwait(false);
            var r = router == null ? Task.FromResult(PingStats.None) : pinger.SeriesAsync(router, Pings, 500, 80, CancellationToken.None);
            var i = far == null ? Task.FromResult(PingStats.None) : pinger.SeriesAsync(far, Pings, 500, 443, CancellationToken.None);
            var now = DateTime.Now;
            var probe = new HourlyProbe
            {
                At = now, Hour = now.Hour, TimeOfDay = Snapshot.PartOfDay(now.Hour), Target = cfg.RouteTarget,
                Router = await r.ConfigureAwait(false), Internet = await i.ConfigureAwait(false),
            };
            // A game that started during the 15 seconds would have shared the line: drop the probe.
            if (!manual && games.Find() != null) return Skip("A game started during the test, so it was thrown away.");
            ProbeStore.Add(probe);
            LastRun = now;
            LastSkip = null;
            Log.Write($"Hourly test: internet {Stats.Ms(probe.Internet.Median)} median, {probe.Internet.LossPercent:0}% lost");
            Changed?.Invoke();
            return probe;
        }
        catch (Exception ex)
        {
            Log.Write("Hourly test failed: " + ex.Message);
            return Skip("The test failed: " + ex.Message);
        }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    private HourlyProbe? Skip(string why)
    {
        LastSkip = why;
        Changed?.Invoke();
        return null;
    }
}

/// <summary>Everything measured, as JSON or CSV, for keeping or sharing.</summary>
public static class ReportExport
{
    public static string Json(IEnumerable<HourlyProbe> probes, IEnumerable<MatchSession> sessions, IEnumerable<Snapshot> snapshots) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            exported = DateTime.Now,
            probes,
            sessions,
            snapshots,
        }, NetJson.Options);

    /// <summary>One row per probe line and per session line: kind, when, hour, game, target, median, p95, jitter, loss, spikes.</summary>
    public static string Csv(IEnumerable<HourlyProbe> probes, IEnumerable<MatchSession> sessions)
    {
        var sb = new StringBuilder("kind,time,hour,game,target,median_ms,p95_ms,jitter_ms,loss_percent,spikes\r\n");
        static string N(double v) => double.IsNaN(v) ? "" : v.ToString("0.##", CultureInfo.InvariantCulture);
        static string Q(string? s) => s == null ? "" : s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        void Row(string kind, DateTime at, int hour, string? game, string target, PingStats st, int? spikes) =>
            sb.Append($"{kind},{at:yyyy-MM-dd HH:mm:ss},{hour},{Q(game)},{Q(target)},{N(st.Median)},{N(st.P95)},{N(st.Jitter)},{N(st.LossPercent)},{spikes}\r\n");
        foreach (var p in probes)
        {
            Row("probe", p.At, p.Hour, null, "router", p.Router, null);
            Row("probe", p.At, p.Hour, null, p.Target, p.Internet, null);
        }
        foreach (var s in sessions)
            foreach (var t in s.Targets)
                Row("match", s.Start, s.Hour, s.Game, t.Name + " " + t.Address, t.Stats, t == s.Targets[^1] ? s.Spikes.Count : null);
        return sb.ToString();
    }
}
