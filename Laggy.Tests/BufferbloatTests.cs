using Laggy.Net;

namespace Laggy.Tests;

public class BufferbloatTests
{
    [Theory]
    [InlineData(2, "A+")]
    [InlineData(10, "A")]
    [InlineData(45, "B")]
    [InlineData(150, "C")]
    [InlineData(300, "D")]
    [InlineData(500, "F")]
    public void Grade_follows_the_rise_of_the_95th_percentile(double rise, string grade) =>
        Assert.Equal(grade, Bufferbloat.GradeFor(rise));

    [Theory]
    [InlineData(0, "A+")]
    [InlineData(1.5, "B")]
    [InlineData(5, "C")]
    [InlineData(12, "D")]
    public void Lost_pings_cap_the_grade(double loss, string cap) =>
        Assert.Equal(cap, Bufferbloat.LossCap(loss));

    private static TargetResult T(string name, int sent, int received, double median, double p95) =>
        new() { Name = name, Address = name, Stats = new PingStats(sent, received, median, median, p95, median, p95, 1) };

    [Fact]
    public void Grade_uses_the_worse_target_and_loss_above_idle()
    {
        var r = new BufferbloatResult
        {
            IdleTargets = [T("1.1.1.1", 25, 25, 7, 8), T("8.8.8.8", 25, 25, 30, 31)],
            Download = new LoadPhase { Targets = [T("1.1.1.1", 40, 33, 6, 8.3), T("8.8.8.8", 40, 35, 29, 30)] },
            Upload = new LoadPhase { Targets = [T("1.1.1.1", 40, 40, 7, 9), T("8.8.8.8", 40, 40, 31, 70)] },
        };
        Bufferbloat.Grade(r);

        // Download: tiny rise but 17.5% more pings lost, so D.
        Assert.Equal("D", r.Download.Grade);
        Assert.Equal(17.5, r.Download.LossPercent, 6);
        // Upload: 8.8.8.8 rose 70 - 30 = 40 ms, no loss, so B, graded on 8.8.8.8.
        Assert.Equal("B", r.Upload.Grade);
        Assert.Equal("8.8.8.8", r.Upload.PingTarget);
        Assert.Equal(40, r.Upload.RiseMs, 6);
        Assert.False(r.UploadWorse);
        Assert.Equal("D", r.Grade);
    }

    [Fact]
    public void Worse_picks_the_lower_grade()
    {
        Assert.Equal("C", Bufferbloat.Worse("A", "C"));
        Assert.Equal("D", Bufferbloat.Worse("D", "B"));
    }
}
