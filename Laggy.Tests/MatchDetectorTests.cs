using System.Net;
using Laggy.Net;
using Xunit;

namespace Laggy.Tests;

public class MatchDetectorTests
{
    private static readonly IPAddress Madrid = IPAddress.Parse("34.175.33.36"), Italy = IPAddress.Parse("34.154.1.1");

    [Fact]
    public void A_match_starts_after_two_busy_checks_ends_after_ten_quiet_seconds_and_the_next_has_its_own_server()
    {
        var d = new MatchDetector();
        long m = 0, i = 0;
        MatchChange Step(long addMadrid, long addItaly) =>
            d.Update(new() { [Madrid] = m += addMadrid, [Italy] = i += addItaly }, 2);

        Assert.Equal(MatchChange.None, Step(4, 2));        // menus: a few packets
        Assert.Equal(MatchChange.None, Step(120, 0));      // first busy check
        Assert.Equal(MatchChange.Started, Step(120, 0));   // second: match on
        Assert.Equal(Madrid, d.Server);
        for (int k = 0; k < 4; k++) Assert.Equal(MatchChange.None, Step(0, 0));
        Assert.Equal(MatchChange.Ended, Step(0, 0));       // fifth quiet check: over
        Assert.Null(d.Server);
        Step(0, 120);
        Assert.Equal(MatchChange.Started, Step(0, 120));
        Assert.Equal(Italy, d.Server);
    }

    [Fact]
    public void A_short_burst_is_not_a_match_and_a_short_pause_does_not_end_one()
    {
        var d = new MatchDetector();
        long m = 0;
        MatchChange Step(long add) => d.Update(new() { [Madrid] = m += add }, 2);
        Step(200);
        Assert.Equal(MatchChange.None, Step(2));  // a region probe, then quiet
        Step(100);
        Assert.Equal(MatchChange.Started, Step(100));
        Step(0);
        Step(0);
        Assert.Equal(MatchChange.None, Step(100)); // 4 seconds of nothing, then packets again: same match
        Assert.Equal(Madrid, d.Server);
    }

    [Fact]
    public void Checked_every_second_a_match_starts_after_three_seconds_and_ends_after_ten_quiet()
    {
        var d = new MatchDetector();
        long m = 0;
        MatchChange Step(long add) => d.Update(new() { [Madrid] = m += add }, 1);
        Assert.Equal(MatchChange.None, Step(60));
        Assert.Equal(MatchChange.None, Step(60));
        Assert.Equal(MatchChange.Started, Step(60)); // 3 seconds: still on the accept screen
        for (int k = 0; k < 9; k++) Assert.Equal(MatchChange.None, Step(0));
        Assert.Equal(MatchChange.Ended, Step(0));
    }

    [Fact]
    public void Counts_that_reset_do_not_end_the_match()
    {
        var d = new MatchDetector();
        d.Update(new() { [Madrid] = 100 }, 2);
        d.Update(new() { [Madrid] = 200 }, 2);
        Assert.Equal(Madrid, d.Server);
        Assert.Equal(MatchChange.None, d.Update(new() { [Madrid] = 90 }, 2)); // the counter was cleared and refilled
        Assert.Equal(45, d.Rate);
    }

    [Fact]
    public void Two_streams_side_by_side_still_start_a_match()
    {
        // A peer-to-peer opponent and a relay, each steady, the busier one changing every second: before, the streak
        // reset whenever the busiest address changed, so the match was never seen.
        var d = new MatchDetector();
        var peer = IPAddress.Parse("41.108.191.44");
        long m = 0, p = 0;
        Assert.Equal(MatchChange.None, d.Update(new() { [Madrid] = m += 60, [peer] = p += 50 }, 1));
        Assert.Equal(MatchChange.None, d.Update(new() { [Madrid] = m += 50, [peer] = p += 60 }, 1));
        Assert.Equal(MatchChange.Started, d.Update(new() { [Madrid] = m += 60, [peer] = p += 50 }, 1));
    }

    [Fact]
    public void A_match_that_moves_to_another_address_stays_one_match()
    {
        var d = new MatchDetector();
        var relay = IPAddress.Parse("3.33.154.237");
        long m = 0, r = 0;
        MatchChange Step(long addMadrid, long addRelay) => d.Update(new() { [Madrid] = m += addMadrid, [relay] = r += addRelay }, 1);
        Step(100, 0);
        Step(100, 0);
        Assert.Equal(MatchChange.Started, Step(100, 0));
        Step(0, 100);                                      // Madrid quiet 1 s, relay busy 1 s
        Step(0, 100);
        Assert.Equal(MatchChange.Switched, Step(0, 100)); // relay steady 3 s while Madrid is quiet: same match, new address
        Assert.Equal(relay, d.Server);
        Assert.Equal(MatchChange.None, Step(0, 100));
    }
}
