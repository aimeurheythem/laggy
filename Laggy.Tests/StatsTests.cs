using Laggy.Net;

namespace Laggy.Tests;

public class StatsTests
{
    [Fact]
    public void Percentile_interpolates_between_samples()
    {
        double[] sorted = [10, 20, 30, 40, 50];
        Assert.Equal(10, Stats.Percentile(sorted, 0));
        Assert.Equal(30, Stats.Percentile(sorted, 50));
        Assert.Equal(48, Stats.Percentile(sorted, 95), 6);
        Assert.Equal(50, Stats.Percentile(sorted, 100));
    }

    [Fact]
    public void Jitter_is_mean_absolute_difference_of_consecutive_replies()
    {
        Assert.Equal(10, Stats.Jitter([10, 20, 10, 20]), 6);
        Assert.Equal(0, Stats.Jitter([15]));
    }

    [Fact]
    public void Compute_counts_lost_replies_and_ignores_them_in_times()
    {
        var s = Stats.Compute([10, null, 20, 30, null]);
        Assert.Equal(5, s.Sent);
        Assert.Equal(3, s.Received);
        Assert.Equal(40, s.LossPercent, 6);
        Assert.Equal(20, s.Median, 6);
        Assert.Equal(10, s.Min, 6);
        Assert.Equal(30, s.Max, 6);
        Assert.Equal(20, s.Avg, 6);
        Assert.True(s.Answered);
    }

    [Fact]
    public void Compute_with_no_replies_is_not_answered()
    {
        var s = Stats.Compute([null, null]);
        Assert.False(s.Answered);
        Assert.Equal(100, s.LossPercent, 6);
        Assert.True(double.IsNaN(s.Median));
    }

    [Theory]
    [InlineData(double.NaN, "–")]
    [InlineData(1.234, "1.2 ms")]
    [InlineData(28.6, "29 ms")]
    public void Ms_formats_for_display(double ms, string expected) =>
        Assert.Equal(expected, Stats.Ms(ms).Replace(',', '.'));
}
