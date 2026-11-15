using System.Net;
using Laggy.Net;

namespace Laggy.Tests;

public class SpikeRulesTests
{
    private static RollingStats Steady(int n, double ms = 40)
    {
        var h = new RollingStats();
        for (int i = 0; i < n; i++) h.Add(ms + (i % 2));
        return h;
    }

    [Fact]
    public void NoSpikesBeforeTenSamples()
    {
        Assert.False(SpikeRules.IsSpike(500, Steady(9)));
        Assert.False(SpikeRules.IsSpike(null, Steady(9)));
    }

    [Fact]
    public void LostReplyIsSpike() => Assert.True(SpikeRules.IsSpike(null, Steady(20)));

    [Fact]
    public void NeedsAtLeastFifteenMsAboveMedian()
    {
        var h = Steady(20);
        Assert.False(SpikeRules.IsSpike(50, h));
        Assert.True(SpikeRules.IsSpike(60, h));
    }

    [Fact]
    public void JitteryLineNeedsBiggerJump()
    {
        var h = new RollingStats();
        for (int i = 0; i < 30; i++) h.Add(i % 2 == 0 ? 30 : 60);
        Assert.False(SpikeRules.IsSpike(70, h));
    }

    [Fact]
    public void RollingStatsKeepsCapacity()
    {
        var h = new RollingStats(5);
        for (int i = 0; i < 20; i++) h.Add(i);
        Assert.Equal(5, h.Count);
        Assert.Equal(17, h.Median);
    }

    [Theory]
    [InlineData(true, "obs64.exe", true, SpikeCause.Local)]
    [InlineData(false, "chrome.exe", true, SpikeCause.OtherApp)]
    [InlineData(false, null, true, SpikeCause.Isp)]
    [InlineData(false, null, false, SpikeCause.Server)]
    public void ClassifyOrder(bool router, string? app, bool isp, SpikeCause expected) =>
        Assert.Equal(expected, SpikeRules.Classify(router, app, isp).Cause);

    [Fact]
    public void HeavyAppIgnoresGameAndSmallApps()
    {
        var traffic = new List<AppTraffic>
        {
            new("cs2.exe", [10], 20, 50),
            new("discord.exe", [20], 0.2, 0.5),
            new("onedrive.exe", [30], 12, 1),
        };
        Assert.Equal("onedrive.exe", SpikeRules.HeavyApp(traffic, new HashSet<int> { 10 }, 28));
        Assert.Null(SpikeRules.HeavyApp(traffic.Take(2), new HashSet<int> { 10 }, 28));
    }

}

public class PingGraphTests
{
    [Fact]
    public void RendersLinesAndLostMarks()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var pts = Enumerable.Range(0, 130).Select(i => ((double)i, i % 37 == 0 ? (double?)null : 40 + (i % 9) * 3 + (i == 80 ? 120 : 0))).ToList();
                var router = Enumerable.Range(0, 130).Select(i => ((double)i, (double?)1 + i % 2)).ToList();
                var g = new PingGraph { Width = 700 };
                g.Update([new(System.Windows.Media.Brushes.Gray, router), new(System.Windows.Media.Brushes.OrangeRed, pts)], 129);
                g.Measure(new System.Windows.Size(700, 160));
                g.Arrange(new System.Windows.Rect(0, 0, 700, 160));
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(700, 160, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(g);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                var dir = Environment.GetEnvironmentVariable("LAGGY_DATA_DIR")!;
                using var f = File.Create(Path.Combine(dir, "pinggraph.png"));
                enc.Save(f);
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }
}

/// <summary>Runs the live loop against the real router for a few seconds (skipped when offline).</summary>
public class LiveMonitorTests
{
    [Fact]
    public void WatchesAMatchAndSavesNothingUnderAMinute()
    {
        var adapter = NetServices.Adapters.Read();
        if (!adapter.Connected || adapter.GatewayV4 == null) return;
        var games = new FakeGames();
        var traffic = new FakeTraffic { Peer = IPAddress.Parse("34.175.33.36"), PerCall = 120 }; // a match stream: 60 packets a second
        var live = new LiveMonitor(games, NetServices.Pinger, traffic, NetServices.Adapters, new NoGeo(), () => NetServices.Config);
        NetSettings.Current.LiveEnabled = true;
        try
        {
            live.Apply();
            games.Running = new RunningGame("cs2", "Counter-Strike 2", "cs2.exe", [12345], true);
            var until = DateTime.Now.AddSeconds(25);
            while (DateTime.Now < until && (live.Views.FirstOrDefault()?.All.Count ?? 0) < 3) Thread.Sleep(200);
            var views = live.Views;
            Assert.Equal("Counter-Strike 2", live.Game?.Name);
            Assert.True(live.InMatch);
            Assert.Equal("Your router", views[0].Name);
            Assert.True(views[0].All.Count >= 3);
            Assert.Equal(views[0].All.Count, views[0].Recent.Count);
            int before = live.Sessions.List().Count;
            live.StopMatch();
            Assert.Null(live.Game);
            Assert.Equal(before, live.Sessions.List().Count);
        }
        finally
        {
            NetSettings.Current.LiveEnabled = false;
            live.Stop();
        }
    }

    [Fact]
    public void Follows_the_game_when_it_restarts_under_a_new_process_id()
    {
        var adapter = NetServices.Adapters.Read();
        if (!adapter.Connected || adapter.GatewayV4 == null) return;
        var games = new FakeGames();
        // The match stream belongs to the second process only, like eFootball restarting itself at launch.
        var traffic = new FakeTraffic { Peer = IPAddress.Parse("34.175.33.36"), PerCall = 120, Pid = 2 };
        var live = new LiveMonitor(games, NetServices.Pinger, traffic, NetServices.Adapters, new NoGeo(), () => NetServices.Config);
        NetSettings.Current.LiveEnabled = true;
        try
        {
            live.Apply();
            games.Running = new RunningGame("efootball", "eFootball", "eFootball.exe", [1], true);
            var until = DateTime.Now.AddSeconds(5);
            while (DateTime.Now < until && live.Game == null) Thread.Sleep(100);
            Assert.NotNull(live.Game);
            games.Running = new RunningGame("efootball", "eFootball", "eFootball.exe", [2], true);
            until = DateTime.Now.AddSeconds(25);
            while (DateTime.Now < until && !live.InMatch) Thread.Sleep(200);
            Assert.True(live.InMatch);
        }
        finally
        {
            NetSettings.Current.LiveEnabled = false;
            live.Stop();
        }
    }

    private sealed class NoGeo : IGeoIp
    {
        public Task<GeoInfo?> LookupAsync(IPAddress ip) => Task.FromResult<GeoInfo?>(null);
    }
}
