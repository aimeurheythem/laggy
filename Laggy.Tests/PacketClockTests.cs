using Laggy.Net;
using Xunit;

namespace Laggy.Tests;

public class PacketClockTests
{
    [Fact]
    public void Steady_packets_give_the_rate_and_a_small_gap()
    {
        var c = new PacketClock();
        for (int i = 0; i <= 150; i++) c.Received(i * 33.3);   // 30 a second for 5 seconds
        for (int i = 0; i <= 100; i++) c.Sent(i * 50.0);       // 20 a second
        var f = c.Take();
        Assert.InRange(f.InPerSec, 29, 31);
        Assert.InRange(f.OutPerSec, 19, 21);
        Assert.InRange(f.MaxGapMs, 33, 34);
        Assert.Equal(151, f.Arrived);
    }

    [Fact]
    public void A_silence_shows_as_the_longest_gap_then_resets()
    {
        var c = new PacketClock();
        c.Received(0);
        c.Received(30);
        c.Received(480);   // nothing for 450 ms
        c.Received(510);
        Assert.Equal(450, c.Take().MaxGapMs);
        c.Received(540);
        Assert.Equal(30, c.Take().MaxGapMs);
        Assert.Equal(0, c.Take().Arrived);
    }

    [Fact]
    public void Stall_threshold_is_four_missed_packets_but_at_least_150_ms()
    {
        Assert.Equal(150, PacketClock.StallThreshold(60));
        Assert.Equal(200, PacketClock.StallThreshold(20));
        Assert.Equal(150, PacketClock.StallThreshold(0));
    }
}
