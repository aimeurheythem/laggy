using System.Text.Json.Nodes;
using Laggy.Net;

namespace Laggy.Tests;

public class TweakTests
{
    private static LatencySample L(double median, double p95, double jitter, int received = 20) =>
        new(PingStats.None, new PingStats(20, received, median, median, p95, median, p95, jitter));

    [Fact]
    public void JudgeIgnoresNoise()
    {
        var (v, summary) = TrialRules.Judge(L(40, 45, 1.0), L(40.5, 45.8, 1.4));
        Assert.Equal(TrialVerdict.Same, v);
        Assert.Contains("40 ms to 41 ms", summary);
    }

    [Fact]
    public void JudgeFindsBetterWorseMixed()
    {
        Assert.Equal(TrialVerdict.Better, TrialRules.Judge(L(40, 60, 5), L(39.5, 48, 2)).Verdict);
        Assert.Equal(TrialVerdict.Worse, TrialRules.Judge(L(40, 48, 2), L(41, 70, 2)).Verdict);
        Assert.Equal(TrialVerdict.Mixed, TrialRules.Judge(L(40, 60, 2), L(48, 50, 2)).Verdict);
        Assert.Equal(TrialVerdict.Worse, TrialRules.Judge(L(40, 45, 1), L(40, 45, 1, received: 19)).Verdict);
        Assert.Equal(TrialVerdict.NotMeasured, TrialRules.Judge(L(40, 45, 1), new LatencySample(PingStats.None, PingStats.None with { Sent = 20 })).Verdict);
    }

    [Fact]
    public void EveryNetTweakIsInTheCatalogAndLabelled()
    {
        foreach (var d in NetTweaks.All)
        {
            Assert.Contains(Catalog.All, t => t.Id == d.Id);
            Assert.False(string.IsNullOrWhiteSpace(d.Why));
        }
        Assert.Equal(["High", "Medium", "Low", "Placebo-risk"], Enum.GetValues<NetImpact>().Select(NetTweaks.Label));
        foreach (var id in new[] { "power.plan", "net.nicpower", "net.interrupts", "net.throttling", "input.mmcss", "net.nagle", "net.dscp", "gaming.gamemode", "gaming.dvr" })
            Assert.Contains(NetTweaks.All, d => d.Id == id);
    }

    [Fact]
    public void DscpCreatesOnePolicyPerGameExeAndRestoreRemovesOnlyItsOwn()
    {
        var qos = new FakeQos();
        qos.Live.Add((Edition.Prefix + "DSCP_old.exe", PowerShellQosStore.Saved));   // existed before: kept
        qos.Live.Add((Edition.Prefix + "Guard_All", PowerShellQosStore.Temporary));   // not the tweak's: untouched
        var change = new DscpChange(() => qos, () => ["cs2.exe", "CS2.exe", "eFootball.exe"]);
        Assert.False(change.IsApplied());
        var saved = change.Capture();
        change.Apply();
        Assert.Equal(2, qos.Created.Count);
        Assert.All(qos.Created, p => Assert.Equal(46, p.Dscp));
        Assert.All(qos.Created, p => Assert.Equal(0UL, p.ThrottleBps));
        Assert.All(qos.Created, p => Assert.StartsWith(Edition.Prefix + "DSCP_", p.Name));
        Assert.True(change.IsApplied());
        change.Restore(saved);
        Assert.False(change.IsApplied());
        Assert.Contains(qos.Live, p => p.Name == Edition.Prefix + "DSCP_old.exe");
        Assert.Contains(qos.Live, p => p.Name == Edition.Prefix + "Guard_All");
        Assert.Equal(2, qos.Live.Count);
    }

    [Fact]
    public void DscpRestoreWithoutBackupRemovesAll()
    {
        var qos = new FakeQos();
        var change = new DscpChange(() => qos, () => ["cs2.exe"]);
        change.Apply();
        change.Restore(null);
        Assert.Empty(qos.Live);
    }

    [Fact]
    public void DscpRestoreFailureIsReported()
    {
        var qos = new FakeQos();
        var change = new DscpChange(() => qos, () => ["cs2.exe"]);
        change.Apply();
        qos.FailRemove = true;
        Assert.Throws<InvalidOperationException>(() => change.Restore(new JsonArray()));
    }
}
