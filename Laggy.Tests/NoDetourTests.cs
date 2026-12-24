using Laggy.Net;
using Xunit;

namespace Laggy.Tests;

public class NoDetourTests
{
    [Fact]
    public void Relays_are_only_global_accelerator_ranges_merged()
    {
        List<(string, string)> aws =
        [
            ("global", "3.33.128.0/17"),
            (RegionLock.RelayScope, "3.33.128.0/17"),
            (RegionLock.RelayScope, "3.33.0.0/17"),   // touches the one above: merged
            (RegionLock.RelayScope, "166.117.0.0/16"),
            ("global", "13.32.0.0/15"),               // CloudFront and the like: not a relay
            ("eu-south-1", "18.102.0.0/16"),
        ];
        Assert.Equal(["3.33.0.0-3.33.255.255", "166.117.0.0-166.117.255.255"], RegionLock.Relays(aws));
    }

    [Fact]
    public void Relay_scope_never_changes_what_the_region_lock_blocks()
    {
        List<(string, string)> aws =
        [
            ("eu-central-1", "3.32.0.0/15"),
            ("global", "3.33.128.0/17"),
            (RegionLock.RelayScope, "3.33.128.0/17"),
        ];
        Assert.Equal(["3.32.0.0-3.33.127.255"], RegionLock.BlockedAws(aws, ["eu-central-1"]));
    }

    [Fact]
    public void Commands_block_relay_udp_and_far_tcp_but_keep_web_ports()
    {
        string d = NoDetour.Describe(new RegionLockDef { Allow = ["europe-southwest1"], Name = "Madrid" }, "1", "2", @"E:\x\eFootball.exe");
        Assert.Equal(@"Laggy no detours: no Amazon relays, no TCP outside Madrid, Google list 1, Amazon list 2, E:\x\eFootball.exe", d);

        var udp = Assert.Single(NoDetourChange.Commands(@"E:\x\eFootball.exe", "UDP", null, ["3.33.0.0-3.33.255.255"], d));
        Assert.Equal($"advfirewall firewall add rule name=\"{NoDetour.RuleName}\" dir=out action=block protocol=UDP remoteip=3.33.0.0-3.33.255.255 program=\"E:\\x\\eFootball.exe\" description=\"{d}\"", udp);

        var far = Enumerable.Range(1, 150).Select(i => $"34.{i}.0.0-34.{i}.255.255").ToList();
        var tcp = NoDetourChange.Commands(@"E:\x\eFootball.exe", "TCP", NoDetour.TcpPorts, far, d).ToList();
        Assert.Equal(2, tcp.Count); // 100 ranges per rule
        Assert.All(tcp, c => Assert.Contains("protocol=TCP remoteport=1-79,81-442,444-65535 remoteip=", c));
    }
}
