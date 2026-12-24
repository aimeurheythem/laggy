using System.Net;
using Laggy.Net;
using Xunit;

namespace Laggy.Tests;

public class MatchReportTests
{
    private static readonly RunningGame Ef = new("efootball", "eFootball", "eFootball.exe", [1], true);
    private static readonly DateTime T0 = new(2026, 12, 13, 20, 0, 0);

    [Fact]
    public void Traffic_adds_up_per_address_and_survives_a_counter_reset()
    {
        var r = new MatchRecorder(Ef, 20, T0);
        var milan = IPAddress.Parse("34.154.92.40");
        var relay = IPAddress.Parse("3.33.154.237");
        r.Traffic(new() { [relay] = 100 }, new() { [milan] = 50 }, T0);
        r.Traffic(new() { [relay] = 207 }, new() { [milan] = 50 }, T0.AddSeconds(1)); // milan quiet: last seen stays
        r.Traffic(new() { [relay] = 40 }, [], T0.AddSeconds(2));                         // counts restarted from zero

        var peers = Peek(r);
        var rp = peers.Single(p => p.Address == "3.33.154.237");
        Assert.Equal(247, rp.UdpPackets); // 100 + 107 + 40
        Assert.Equal(107, rp.PeakRate);
        Assert.Equal(T0.AddSeconds(2), rp.LastSeen);
        var mp = peers.Single(p => p.Address == "34.154.92.40");
        Assert.Equal(50, mp.TcpPackets);
        Assert.Equal(T0, mp.LastSeen);
    }

    /// <summary>The peer list is filled when the report is written; write it to the test data folder.</summary>
    private static List<ReportPeer> Peek(MatchRecorder r)
    {
        r.Write();
        return r.Report.Peers;
    }

    [Fact]
    public void Cloud_names_the_narrowest_region_and_prefers_global_accelerator()
    {
        List<(string, string)> aws =
        [
            ("eu-south-1", "18.102.0.0/16"),
            ("eu-south-1", "18.0.0.0/8"),
            ("global", "3.33.128.0/17"),
            (RegionLock.RelayScope, "3.33.128.0/17"),
        ];
        Assert.Equal("amazon eu-south-1", MatchRecorder.Cloud("18.102.169.132", "amazon", aws));
        Assert.Equal("amazon global accelerator", MatchRecorder.Cloud("3.33.154.237", "amazon", aws));
        Assert.Null(MatchRecorder.Cloud("34.175.33.185", "amazon", aws));
        Assert.Null(MatchRecorder.Cloud("34.175.33.185", "google", null));
    }

    [Fact]
    public void A_match_keeps_its_seconds_and_later_seconds_go_nowhere_until_the_next_match()
    {
        var r = new MatchRecorder(Ef, null, T0);
        var s = new MatchSession { Server = "34.175.33.185" };
        r.MatchStarted(s);
        r.Second(new ReportSecond(1, 2, 3, 30, 40, 54, 54, 20, null));
        r.MatchEnded();
        r.Second(new ReportSecond(2, 2, 3, 30, 40, 0, 0, 0, null));
        var m = Assert.Single(r.Report.Matches);
        Assert.Same(s, m.Summary);
        Assert.Single(m.Seconds);
    }
}

public class TunnelTests
{
    [Theory]
    [InlineData("Ethernet 5 TAP-Win32 Adapter V9", true)]          // Mudfish
    [InlineData("Ethernet TAP-Windows Adapter V9", true)]
    [InlineData("WireGuard Tunnel", true)]
    [InlineData("Ethernet Realtek PCIe GbE Family Controller", false)]
    [InlineData("vEthernet (Default Switch) Hyper-V Virtual Ethernet Adapter", false)]
    public void Tunnel_adapters_are_recognised_by_name(string text, bool vpn) => Assert.Equal(vpn, AdapterProbe.IsVpnText(text));

    [Fact]
    public void A_route_off_the_internet_adapter_is_a_tunnel_even_without_a_vpn_name()
    {
        Assert.True(new RoutePath("Ethernet 5", "Some adapter", false, false).Tunnel);
        Assert.False(new RoutePath("Ethernet", "Realtek", false, true).Tunnel);
        Assert.Equal("Ethernet 5 (TAP-Win32 Adapter V9), a tunnel, not the normal connection", new RoutePath("Ethernet 5", "TAP-Win32 Adapter V9", true, false).ToString());
    }
}
