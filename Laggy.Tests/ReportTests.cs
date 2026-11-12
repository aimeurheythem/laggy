using Laggy.Net;

namespace Laggy.Tests;

public class ReportTests
{
    private static PingStats P(double median, double p95, int lost = 0) => new(30, 30 - lost, median, median, p95, median, p95, 1);

    private static HourlyProbe Probe(int hour, double median, double p95 = double.NaN, int lost = 0) => new()
    {
        At = new DateTime(2026, 11, 1, hour, 0, 0), Hour = hour, Target = "1.1.1.1",
        Router = P(2, 3), Internet = P(median, double.IsNaN(p95) ? median + 2 : p95, lost),
    };

    [Fact]
    public void ComputeGroupsByHourAndMixesSessions()
    {
        var probes = new[] { Probe(20, 30), Probe(20, 40), Probe(3, 10) };
        var session = new MatchSession { Hour = 20, Targets = [new SessionTarget { Name = "Your router", Stats = P(2, 3) }, new SessionTarget { Name = "Game", Stats = P(50, 60) }] };
        var hours = BestHours.Compute(probes, [session]);
        var h20 = hours.Single(h => h.Hour == 20);
        Assert.Equal(3, h20.Samples);
        Assert.Equal(40, h20.Median); // median of 30, 40, 50 (the session's last target)
        Assert.Equal(1, hours.Single(h => h.Hour == 3).Samples);
    }

    [Fact]
    public void ComputeSkipsUnansweredProbes()
    {
        var dead = new HourlyProbe { Hour = 5, Internet = PingStats.None };
        Assert.Empty(BestHours.Compute([dead], []));
    }

    [Fact]
    public void RankedNeedsMinSamplesAndPenalisesLossAndSpread()
    {
        var hours = new List<HourSummary>
        {
            new(1, 5, 20, 22, 0),
            new(2, 5, 20, 60, 0),   // same median, big spread
            new(3, 5, 18, 20, 2),   // lowest median but 2% loss
            new(4, 1, 5, 5, 0),     // too few samples
        };
        var ranked = BestHours.Ranked(hours);
        Assert.Equal([1, 2, 3], ranked.Select(h => h.Hour).Take(3).OrderBy(h => h));
        Assert.Equal(1, ranked[0].Hour);
        Assert.DoesNotContain(ranked, h => h.Hour == 4);
    }

    [Fact]
    public void RangesJoinNeighboursAndWrapMidnight()
    {
        Assert.Equal(["20:00 to 23:00"], BestHours.Ranges([22, 20, 21]));
        Assert.Equal(["03:00 to 04:00", "23:00 to 00:00"], BestHours.Ranges([23, 3]));
        Assert.Empty(BestHours.Ranges([]));
    }

    [Fact]
    public void CsvHasHeaderRowsAndQuotes()
    {
        var session = new MatchSession
        {
            Start = new DateTime(2026, 11, 1, 21, 0, 0), Hour = 21, Game = "Game, \"quoted\"",
            Targets = [new SessionTarget { Name = "Server", Address = "1.2.3.4", Stats = P(40, 50) }],
            Spikes = [new Spike(DateTime.Now, "Server", 200, 40, SpikeCause.Server, null)],
        };
        var lines = ReportExport.Csv([Probe(9, 12.5)], [session]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("kind,time,hour", lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.Contains("probe,2026-11-01 09:00:00,9,,1.1.1.1,12.5,", lines[2]);
        Assert.Contains("\"Game, \"\"quoted\"\"\"", lines[3]);
        Assert.EndsWith(",1", lines[3]);
    }

    [Fact]
    public void JsonExportRoundTrips()
    {
        var json = ReportExport.Json([Probe(9, 12)], [], []);
        Assert.Contains("\"probes\"", json);
        Assert.Contains("1.1.1.1", json);
    }

    private sealed class FakeAdapters(bool connected) : IAdapterProbe
    {
        public AdapterReport Read() => new() { Connected = connected };
    }

    [Fact]
    public async Task HourlyProbeSkipsWhileAGameRuns()
    {
        var games = new FakeGames { Running = new RunningGame("cs2", "Counter-Strike 2", "cs2.exe", [1], true) };
        var hourly = new HourlyProbes(games, null!, new FakeAdapters(true), () => NetServices.Config);
        Assert.Null(await hourly.RunAsync(manual: true));
        Assert.Contains("Counter-Strike 2", hourly.LastSkip);
    }

    [Fact]
    public async Task HourlyProbeSkipsWhenOffline()
    {
        var hourly = new HourlyProbes(new FakeGames(), null!, new FakeAdapters(false), () => NetServices.Config);
        Assert.Null(await hourly.RunAsync(manual: true));
        Assert.Contains("No connection", hourly.LastSkip);
    }

    [Fact]
    public void DeleteMeasurementsKeepsSettingsConfigAndGuardJournal()
    {
        var keep = new[] { Path.Combine(NetPaths.Root, "settings.json"), GuardJournal.FilePath, GuardCheckResult.FilePath };
        var gone = new[] { Path.Combine(NetPaths.Probes, "probes.json"), Path.Combine(NetPaths.Sessions, "x.json"), Path.Combine(NetPaths.Snapshots, "y.json"), TweakTrials.FilePath, RegionHistory.FilePath };
        var existed = keep.Where(File.Exists).ToDictionary(f => f, File.ReadAllText);
        try
        {
            foreach (var f in keep.Concat(gone)) File.WriteAllText(f, "{}");
            NetPaths.DeleteMeasurements();
            Assert.All(keep, f => Assert.True(File.Exists(f), f));
            Assert.All(gone, f => Assert.False(File.Exists(f), f));
        }
        finally
        {
            foreach (var f in keep)
                if (existed.TryGetValue(f, out var text)) File.WriteAllText(f, text);
                else File.Delete(f);
        }
    }
}
