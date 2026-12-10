using Laggy.Net;
using Xunit;

namespace Laggy.Tests;

public class ServerLockTests
{
    private static List<LearnedServer> Seen(params string[] a) => a.Select(x => new LearnedServer { Address = x }).ToList();

    [Fact]
    public void Blocked_servers_take_their_24_unless_a_kept_server_shares_it()
    {
        var learned = new Dictionary<string, List<LearnedServer>>
        {
            ["efootball"] = Seen("34.175.33.36", "34.175.33.185", "34.162.74.80", "34.92.192.14"),
        };
        var picks = new Dictionary<string, ServerPicks>
        {
            ["efootball"] = new() { Blocked = ["34.175.33.185", "34.162.74.80", "34.92.192.14"] },
        };
        // .185 shares 34.175.33.x with the kept Madrid server, so only that address goes.
        Assert.Equal(["34.162.74.0/24", "34.175.33.185", "34.92.192.0/24"], ServerLock.Ranges(picks, learned));
    }

    [Fact]
    public void The_only_server_is_never_blocked_and_IPv6_is_skipped()
    {
        var learned = new Dictionary<string, List<LearnedServer>> { ["g"] = Seen("10.0.0.1", "10.0.1.1") };
        var picks = new Dictionary<string, ServerPicks>
        {
            ["g"] = new() { Only = "10.0.0.1", Blocked = ["10.0.0.1", "10.0.1.1", "2001:db8::1"] },
        };
        Assert.Equal(["10.0.1.0/24"], ServerLock.Ranges(picks, learned));
        Assert.Empty(ServerLock.Ranges(new Dictionary<string, ServerPicks> { ["g"] = new() }, learned));
    }

    [Fact]
    public void Rule_blocks_udp_and_carries_the_ranges_in_its_description()
    {
        var cmd = ServerLockChange.Commands("out", ["1.2.3.0/24", "5.6.7.8"]);
        Assert.Contains("name=\"" + Edition.Prefix + "ServerLock\"", cmd);
        Assert.Contains("dir=out action=block protocol=UDP remoteip=1.2.3.0/24,5.6.7.8", cmd);
        Assert.Contains("description=\"Laggy server lock: 1.2.3.0/24,5.6.7.8\"", cmd);
    }
}
