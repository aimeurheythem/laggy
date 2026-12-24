using Laggy.Net;
using Xunit;

namespace Laggy.Tests;

public class RegionLockTests
{
    private static readonly List<(string Scope, string Prefix)> Google =
    [
        ("europe-southwest1", "34.175.0.0/16"),
        ("europe-west12", "34.17.0.0/16"),
        ("europe-west9", "34.155.0.0/16"),
        ("europe-west9", "34.156.0.0/16"), // next to the one above: merged
        ("europe-west8", "34.174.0.0/15"), // covers Madrid's 34.175.0.0/16: Madrid is cut out of it
        ("global", "34.36.0.0/16"),
        ("us-east5", "bad"),
    ];

    private static GameDef Ef(string name = "Madrid", params string[] allow) => new()
    {
        Id = "efootball", Exes = ["eFootball.exe"],
        RegionLock = new RegionLockDef { Name = name, Allow = allow.Length == 0 ? ["europe-southwest1"] : [.. allow] },
    };

    [Fact]
    public void Blocks_every_other_region_merged_and_leaves_madrid_and_global_alone()
    {
        var blocked = RegionLock.Blocked(Google, ["europe-southwest1"]);
        Assert.Equal(["34.17.0.0-34.17.255.255", "34.155.0.0-34.156.255.255", "34.174.0.0-34.174.255.255"], blocked);
    }

    [Fact]
    public void An_allowed_region_missing_from_googles_list_is_refused()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => RegionLock.Blocked(Google, ["europe-nowhere1"]));
        Assert.Contains("europe-nowhere1", ex.Message);
    }

    [Theory]
    [InlineData("34.175.0.0/16", "34.175.0.0", "34.175.255.255")]
    [InlineData("34.152.97.0/25", "34.152.97.0", "34.152.97.127")]
    [InlineData("8.8.8.8/32", "8.8.8.8", "8.8.8.8")]
    public void Cidr_gives_first_and_last_address(string prefix, string first, string last)
    {
        var r = RegionLock.Cidr(prefix)!.Value;
        Assert.Equal((Ip(first), Ip(last)), (r.First, r.Last));
    }

    [Theory]
    [InlineData("bad")]
    [InlineData("2600:1900::/28")]
    [InlineData("0.0.0.0/0")]
    [InlineData("34.175.0.0/33")]
    public void Cidr_rejects_what_isnt_a_plain_ipv4_prefix(string prefix) => Assert.Null(RegionLock.Cidr(prefix));

    [Fact]
    public void Parse_reads_the_token_and_ipv4_prefixes_only()
    {
        var (token, prefixes) = RegionLock.Google.Parse("""
            { "syncToken": "123", "prefixes": [
              { "ipv4Prefix": "34.175.0.0/16", "scope": "europe-southwest1" },
              { "ipv6Prefix": "2600:1900::/28", "scope": "europe-southwest1" } ] }
            """);
        Assert.Equal("123", token);
        Assert.Equal([("europe-southwest1", "34.175.0.0/16")], prefixes);
    }

    [Fact]
    public void A_token_that_isnt_digits_is_replaced_by_a_hash()
    {
        var token = RegionLock.Google.Token("""{ "syncToken": "1\" dir=in action=allow", "prefixes": [] }""");
        Assert.Matches("^[0-9A-F]{16}$", token);
    }

    [Fact]
    public void Commands_block_outgoing_udp_for_that_exe_only_in_chunks()
    {
        var ranges = Enumerable.Range(0, RegionLock.PerRule + 1).Select(i => $"10.0.{i / 256}.{i % 256}").ToList();
        var c = RegionLockChange.Commands(@"E:\x\eFootball.exe", ranges, "d").ToList();
        Assert.Equal(2, c.Count);
        Assert.StartsWith("advfirewall firewall add rule name=\"" + Edition.Prefix + "RegionLock\" dir=out action=block protocol=UDP remoteip=10.0.0.0,", c[0]);
        Assert.EndsWith("remoteip=10.0.0.100 program=\"E:\\x\\eFootball.exe\" description=\"d\"", c[1]);
    }

    [Theory]
    [InlineData("Madrid", "europe-southwest1", true)]
    [InlineData("Madrid\" dir=in", "europe-southwest1", false)]
    [InlineData("Madrid", "europe southwest1 action=allow", false)]
    public void Only_plain_names_and_region_ids_are_supported(string name, string allow, bool ok) =>
        Assert.Equal(ok, RegionLock.Supported(Ef(name, allow)));

    [Fact]
    public void An_aws_region_that_isnt_a_plain_id_is_not_supported()
    {
        var g = Ef();
        g.RegionLock!.BlockAws = ["eu-south-1\" dir=in"];
        Assert.False(RegionLock.Supported(g));
    }

    [Fact]
    public void Aws_list_keeps_ec2_by_region_and_global_as_global()
    {
        var (token, prefixes) = RegionLock.Aws.Parse("""
            { "syncToken": "1794670625", "prefixes": [
              { "ip_prefix": "18.102.0.0/16", "region": "eu-south-1", "service": "EC2" },
              { "ip_prefix": "18.102.0.0/16", "region": "eu-south-1", "service": "AMAZON" },
              { "ip_prefix": "3.33.128.0/17", "region": "GLOBAL", "service": "GLOBALACCELERATOR" } ] }
            """);
        Assert.Equal("1794670625", token);
        Assert.Equal([("eu-south-1", "18.102.0.0/16"), ("global", "3.33.128.0/17"), (RegionLock.RelayScope, "3.33.128.0/17")], prefixes);
    }

    [Fact]
    public void Aws_blocks_only_the_listed_regions_and_never_global()
    {
        List<(string, string)> aws =
        [
            ("eu-south-1", "18.102.0.0/16"),
            ("eu-south-2", "18.100.0.0/16"),     // Spain: not listed, stays open
            ("eu-central-1", "3.32.0.0/15"),
            ("global", "3.33.128.0/17"),         // inside the block above: cut out of it
        ];
        Assert.Equal(["3.32.0.0-3.33.127.255", "18.102.0.0-18.102.255.255"], RegionLock.BlockedAws(aws, ["eu-south-1", "eu-central-1"]));
        Assert.Throws<InvalidOperationException>(() => RegionLock.BlockedAws(aws, ["eu-nowhere-1"]));
    }

    [Fact]
    public void Description_names_the_aws_regions_only_when_some_are_blocked()
    {
        var def = Ef().RegionLock!;
        Assert.DoesNotContain("AWS", RegionLock.Describe(def, "1", null, "x.exe"));
        def.BlockAws = ["eu-south-1"];
        Assert.Equal("Laggy region lock: only Madrid (europe-southwest1), Google list 1, no AWS eu-south-1, Amazon list 2, x.exe", RegionLock.Describe(def, "1", "2", "x.exe"));
    }

    [Fact]
    public void Targets_are_the_my_games_paths_of_games_with_a_lock()
    {
        var t = RegionLock.Targets([Ef(), new GameDef { Id = "cs2", Exes = ["cs2.exe"] }], [@"E:\eFootball\EFOOTBALL.exe", @"C:\cs2.exe"]);
        Assert.Equal(@"E:\eFootball\EFOOTBALL.exe", Assert.Single(t).Program);
    }

    private static uint Ip(string s)
    {
        var b = System.Net.IPAddress.Parse(s).GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }
}
