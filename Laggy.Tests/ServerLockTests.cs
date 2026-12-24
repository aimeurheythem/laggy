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
    public void Rule_blocks_udp_for_the_game_exe_only_and_carries_the_ranges_in_its_description()
    {
        var cmd = ServerLockChange.Commands("out", ["1.2.3.0/24", "5.6.7.8"], @"C:\g\eFootball.exe");
        Assert.Contains("name=\"" + Edition.Prefix + "ServerLock\"", cmd);
        Assert.Contains("dir=out action=block protocol=UDP remoteip=1.2.3.0/24,5.6.7.8 program=\"C:\\g\\eFootball.exe\"", cmd);
        Assert.Contains("description=\"Laggy server lock: 1.2.3.0/24,5.6.7.8, C:\\g\\eFootball.exe\"", cmd);
    }

    private static readonly GameDef Cs2 = new() { Id = "cs2", Exes = ["cs2.exe"], ServerLock = false };
    private static readonly GameDef Efootball = new() { Id = "efootball", Exes = ["eFootball.exe"] };
    private static readonly GameDef Pubg = new() { Id = "pubg", Exes = ["TslGame.exe"] };

    [Fact]
    public void Each_game_gets_only_its_own_ranges_on_its_own_exe_and_CS2_is_never_locked()
    {
        var learned = new Dictionary<string, List<LearnedServer>> { ["cs2"] = Seen("155.133.226.72"), ["efootball"] = Seen("34.92.192.14") };
        var picks = new Dictionary<string, ServerPicks>
        {
            ["cs2"] = new() { Blocked = ["155.133.226.72"] },
            ["efootball"] = new() { Blocked = ["34.92.192.14"] },
        };
        string[] myGames = [@"E:\cs\cs2.exe", @"E:\ef\eFootball.exe", @"D:\pubg\TslGame.exe"];
        var targets = ServerLock.Targets(picks, learned, [Cs2, Efootball, Pubg], myGames, (_, _) => PeerKind.Server);
        // Valve's 155.133.226.x (a CS2 relay) is blocked nowhere; eFootball's pick touches eFootball.exe only.
        var t = Assert.Single(targets);
        Assert.Equal(@"E:\ef\eFootball.exe", t.Program);
        Assert.Equal(["34.92.192.0/24"], t.Ranges);
    }

    [Fact]
    public void A_game_not_in_My_Games_blocks_nothing()
    {
        var learned = new Dictionary<string, List<LearnedServer>> { ["efootball"] = Seen("34.92.192.14") };
        var picks = new Dictionary<string, ServerPicks> { ["efootball"] = new() { Blocked = ["34.92.192.14"] } };
        Assert.Empty(ServerLock.Targets(picks, learned, [Efootball], [@"E:\cs\cs2.exe"], (_, _) => PeerKind.Server));
    }

    [Fact]
    public void Built_in_config_never_server_locks_CS2()
    {
        var config = NetConfigStore.Parse(NetConfigStore.Embedded());
        Assert.False(config.Game("cs2")!.ServerLock);
        Assert.True(config.Game("efootball")!.ServerLock);
    }

    [Fact]
    public void Peer_to_peer_opponents_and_relays_are_never_blocked()
    {
        var learned = new Dictionary<string, List<LearnedServer>>
        {
            ["efootball"] =
            [
                new() { Address = "34.175.54.15", Place = "Madrid, ES (Google LLC)" },
                new() { Address = "196.185.36.189", Place = "Tunis, TN (Tunisie Telecom)" },
                new() { Address = "3.33.154.237", Place = "Seattle, US (Amazon.com, Inc.)" },
                new() { Address = "34.92.192.14" },
            ],
        };
        var picks = new Dictionary<string, ServerPicks>
        {
            ["efootball"] = new() { Blocked = ["34.175.54.15", "196.185.36.189", "3.33.154.237", "34.92.192.14"] },
        };
        // 3.33.x is the relay (Amazon GLOBAL), Tunis is an opponent's home line; a server with no place yet is still blocked.
        Assert.Equal(["34.175.54.0/24", "34.92.192.0/24"],
            ServerLock.Ranges(picks, learned, (a, place) => Peers.Of(a, place, x => x.StartsWith("3.33."))));
    }

    [Fact]
    public void Peer_kind_comes_from_the_organisation()
    {
        Assert.Equal(PeerKind.Player, Peers.Of("41.108.191.44", "Blida, DZ (Telecom Algeria)", _ => false));
        Assert.Equal(PeerKind.Server, Peers.Of("34.175.33.185", "Madrid, ES (Google LLC)", _ => false));
        Assert.Equal(PeerKind.Server, Peers.Of("155.133.246.50", "Madrid, ES (Valve Corporation)", _ => false));
        Assert.Equal(PeerKind.Server, Peers.Of("1.2.3.4", null, _ => false));
        Assert.Equal(PeerKind.Relay, Peers.Of("3.33.154.237", "Seattle, US (Amazon.com, Inc.)", _ => true));
    }
}
