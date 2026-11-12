using Laggy.Net;
using Xunit.Abstractions;

namespace Laggy.Tests;

public class RegionTests(ITestOutputHelper output)
{
    private static RegionCandidate C(string id, string area = "EU") => new(id, id, area, ["1.1.1.1"], 443, "aws", true, null);

    [Theory]
    [InlineData(8.68, 50.12, "EU")]   // Frankfurt
    [InlineData(-3.7, 40.4, "EU")]    // Madrid
    [InlineData(55.3, 25.25, "ME")]   // Dubai
    [InlineData(50.6, 26.2, "ME")]    // Bahrain
    [InlineData(28.0, -26.2, "AF")]   // Johannesburg
    [InlineData(-77.4, 39.0, "NA")]   // Virginia
    [InlineData(-46.6, -23.5, "SA")]  // Sao Paulo
    [InlineData(103.8, 1.28, "AS")]   // Singapore
    [InlineData(151.2, -33.9, "OC")]  // Sydney
    public void AreaFromLocation(double lon, double lat, string area) => Assert.Equal(area, RegionScore.AreaOf(lon, lat));

    [Theory]
    [InlineData("Datapacket Frankfurt (Germany)", 50.11, 8.68, "EU")]   // Valve swapped lat and lon here
    [InlineData("Datapacket Fujairah (UAE)", 56.3, 25.1, "ME")]
    [InlineData("Dallas (Texas)", -96.8, 32.77, "NA")]
    public void AreaPrefersCountryName(string desc, double lon, double lat, string area) => Assert.Equal(area, RegionScore.AreaOf(desc, lon, lat));

    [Fact]
    public void ScorePenalisesJitterAndLoss()
    {
        var steady = new PingStats(10, 10, 41, 40, 42, 41, 42, 1);
        var jittery = new PingStats(10, 10, 38, 30, 60, 35, 58, 10);
        var lossy = new PingStats(10, 9, 39, 38, 40, 39, 40, 1);
        Assert.Equal(43, RegionScore.Of(steady));
        Assert.Equal(55, RegionScore.Of(jittery));
        Assert.Equal(141, RegionScore.Of(lossy));
        Assert.True(double.IsPositiveInfinity(RegionScore.Of(PingStats.None with { Sent = 10 })));
    }

    [Fact]
    public void RankPutsSilentRegionsLast()
    {
        var ranked = RegionScore.Rank([
            new RegionResult(C("silent"), null, PingStats.None with { Sent = 10 }),
            new RegionResult(C("far"), "1.1.1.1", new PingStats(10, 10, 90, 90, 90, 90, 90, 0)),
            new RegionResult(C("near"), "1.1.1.1", new PingStats(10, 10, 40, 40, 40, 40, 40, 0)),
        ]);
        Assert.Equal(["near", "far", "silent"], ranked.Select(r => r.Region.Id));
    }

    [Fact]
    public void ParsesSteamSdrPops()
    {
        const string json = """
        { "revision": 1, "pops": {
            "fra": { "desc": "Frankfurt (Germany)", "geo": [8.68, 50.12], "relays": [ { "ipv4": "155.133.226.68", "port_range": [27015, 27140] } ] },
            "dxb": { "desc": "Dubai (United Arab Emirates)", "geo": [55.3, 25.25], "relays": [ { "ipv4": "185.25.183.163" }, { "ipv4": "185.25.183.164" } ] },
            "nor": { "desc": "No relays", "geo": [0, 50] }
        } }
        """;
        var pops = RegionCatalog.ParseSdr(json);
        Assert.Equal(2, pops.Count);
        Assert.Equal("EU", pops.Single(p => p.Id == "fra").Area);
        Assert.Equal(2, pops.Single(p => p.Id == "dxb").Hosts.Count);
        Assert.Equal("ME", pops.Single(p => p.Id == "dxb").Area);
    }

    [Fact]
    public void BestByTimeOfDayCountsWins()
    {
        RegionRun Run(int hour, string best, double ms) => new()
        {
            At = new DateTime(2026, 11, 12, hour, 0, 0),
            TimeOfDay = Snapshot.PartOfDay(hour),
            Top = [new RegionRunEntry { Id = best, Name = best, Median = ms }],
        };
        var lines = RegionHistory.ByTimeOfDay([Run(9, "mad", 38), Run(10, "mad", 40), Run(20, "par", 60), Run(21, "mad", 70), Run(19, "par", 64)]);
        Assert.Equal(2, lines.Count);
        Assert.Equal(("morning", "mad", 2, 2), (lines[0].TimeOfDay, lines[0].BestName, lines[0].Wins, lines[0].Tests));
        Assert.Equal("par", lines[1].BestName);
        Assert.Equal(62, lines[1].Median);
    }

    /// <summary>Real run against Valve's relay list (skipped when offline). Prints the ranking.</summary>
    [Fact]
    public async Task RanksCs2RelaysLive()
    {
        var adapter = NetServices.Adapters.Read();
        if (!adapter.Connected) return;
        var game = NetServices.Config.Game("cs2")!;
        var (regions, note) = await new RegionCatalog(() => NetServices.Config).ForGameAsync(game, CancellationToken.None);
        output.WriteLine(note);
        regions = regions.Where(r => RegionScore.FirstAreas.Contains(r.Area)).ToList();
        Assert.NotEmpty(regions);
        var ranked = await new RegionTester(NetServices.Pinger).RunAsync(regions, null, CancellationToken.None);
        foreach (var r in ranked) output.WriteLine($"{r.Region.Id,-5} {r.Region.Name,-36} {r.Region.Area} {Stats.Ms(r.Stats.Median),8} jit {Stats.Ms(r.Stats.Jitter),7} loss {r.Stats.LossPercent,3:0}% score {r.Score:0}");
        Assert.Contains(ranked, r => r.Stats.Answered);
    }
}
