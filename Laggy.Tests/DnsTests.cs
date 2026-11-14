using System.Net;
using System.Text.Json.Nodes;
using Laggy.Net;
using Xunit.Abstractions;

namespace Laggy.Tests;

public class DnsTests(ITestOutputHelper output)
{
    private sealed class FakeQuery(Func<IPAddress, string, double?> answer) : IDnsQuery
    {
        public List<string> Names { get; } = [];
        public Task<double?> TimeAsync(IPAddress server, string name, CancellationToken ct)
        {
            lock (Names) Names.Add(name);
            return Task.FromResult(answer(server, name));
        }
    }

    [Fact]
    public void CandidatesStartWithCurrentAndLabelIt()
    {
        var config = NetConfigStore.Parse(NetConfigStore.Embedded());
        var list = DnsBenchmark.Candidates(config, ["192.168.1.1", "fe80::1"], ["1.1.1.2", "nope"]);
        Assert.Equal("current", list[0].Id);
        Assert.Contains("router", list[0].Note);
        Assert.Contains(list, c => c.Id == "cloudflare");
        Assert.Single(list, c => c.Kind == "custom");
        Assert.Equal("custom-1.1.1.2", list[^1].Id);
    }

    [Fact]
    public void NoCurrentWhenOnlyIpv6Dns()
    {
        var config = NetConfigStore.Parse(NetConfigStore.Embedded());
        Assert.DoesNotContain(DnsBenchmark.Candidates(config, ["2001:db8::1"], []), c => c.IsCurrent);
    }

    [Fact]
    public async Task CachedAndUncachedAreTimedSeparately()
    {
        var q = new FakeQuery((_, name) => name.StartsWith("laggy-") ? 60 : 5);
        var server = new DnsCandidate("x", "X", ["9.9.9.9"], ["2620:fe::fe"], "public", true, null);
        var r = await new DnsBenchmark(q).TestAsync(server, ["a.com", "b.com"], testV6: true, CancellationToken.None);
        Assert.Equal(2 * DnsBenchmark.CachedRepeats, r.Cached.Sent);
        Assert.Equal(2, r.Uncached.Sent);
        Assert.Equal(5, r.Cached.Median);
        Assert.Equal(60, r.Uncached.Median);
        Assert.True(r.V6Works);
        Assert.Equal(35, r.Score);
        Assert.Equal(2, q.Names.Count(n => n.StartsWith("laggy-")));
    }

    [Fact]
    public void FailuresAndSilenceRankLast()
    {
        PingStats S(params double?[] v) => Stats.Compute(v);
        var good = new DnsResult(new("a", "A", ["1.1.1.1"], [], "public", true, null), "1.1.1.1", S(10, 10, 10), S(40), false);
        var flaky = new DnsResult(new("b", "B", ["8.8.8.8"], [], "public", true, null), "8.8.8.8", S(5, null, 5), S(30), false);
        var dead = new DnsResult(new("c", "C", ["9.9.9.9"], [], "public", true, null), "9.9.9.9", S(null, null), S([null]), false);
        var ranked = DnsScore.Rank([dead, flaky, good]);
        Assert.Equal(["a", "b", "c"], ranked.Select(r => r.Server.Id));
        Assert.Equal(25, flaky.FailPercent);
    }

    [Fact]
    public void OneLostLookupDoesNotOutweighAMuchFasterServer()
    {
        // Seen on a real PC: Cloudflare 10 ms cached with 1 of 24 lookups lost, OpenDNS 54 ms with none lost.
        double?[] Fill(double v, int n, int lost) => [.. Enumerable.Repeat<double?>(v, n - lost), .. Enumerable.Repeat<double?>(null, lost)];
        var fast = new DnsResult(new("cf", "Cloudflare", ["1.1.1.1"], [], "public", true, null), "1.1.1.1", Stats.Compute(Fill(10, 18, 1)), Stats.Compute(Fill(49, 6, 0)), false);
        var slow = new DnsResult(new("od", "OpenDNS", ["208.67.222.222"], [], "public", true, null), "208.67.222.222", Stats.Compute(Fill(54, 18, 0)), Stats.Compute(Fill(69, 6, 0)), false);
        Assert.Equal(["cf", "od"], DnsScore.Rank([slow, fast]).Select(r => r.Server.Id));
    }

    [Fact]
    public void UncachedNamesAreUnique()
    {
        var a = DnsBenchmark.UncachedName("ea.com");
        Assert.EndsWith(".ea.com", a);
        Assert.NotEqual(a, DnsBenchmark.UncachedName("ea.com"));
    }

    [Fact]
    public void NetshCommandsSetStaticOrDhcp()
    {
        Assert.Equal(["interface ipv4 set dnsservers name=\"Ethernet\" source=dhcp"], DnsChange.Commands("Ethernet", false, []));
        var cmds = DnsChange.Commands("Ethernet 2", true, ["2606:4700:4700::1111", "2606:4700:4700::1001"]);
        Assert.Equal(2, cmds.Count);
        Assert.Equal("interface ipv6 set dnsservers name=\"Ethernet 2\" source=static address=2606:4700:4700::1111 register=primary validate=no", cmds[0]);
        Assert.Equal("interface ipv6 add dnsservers name=\"Ethernet 2\" address=2606:4700:4700::1001 index=2 validate=no", cmds[1]);
        Assert.DoesNotContain("\"\"", DnsChange.Commands("Bad\"Name", false, [])[0]);
    }

    [Fact]
    public void NameServerValueParsing()
    {
        Assert.Empty(DnsChange.Split(null));
        Assert.Empty(DnsChange.Split(""));
        Assert.Equal(["1.1.1.1", "1.0.0.1"], DnsChange.Split("1.1.1.1,1.0.0.1"));
        Assert.Equal(["8.8.8.8", "8.8.4.4"], DnsChange.Split("8.8.8.8 8.8.4.4"));
    }

    [Fact]
    public void CaptureListsActiveAdaptersReadOnly()
    {
        var node = new DnsChange(() => null).Capture() as JsonObject;
        Assert.NotNull(node);
        foreach (var (_, a) in node!) Assert.NotNull(a?["alias"]);
        Assert.False(new DnsChange(() => null).IsApplied());
    }

    /// <summary>Real benchmark of the configured servers (skipped offline). Prints the ranking.</summary>
    [Fact]
    public async Task BenchmarksLive()
    {
        var adapter = NetServices.Adapters.Read();
        if (!adapter.Connected) return;
        var servers = DnsBenchmark.Candidates(NetServices.Config, adapter.DnsV4, []);
        var ranked = await NetServices.DnsBenchmark().RunAsync(servers, NetServices.Config.DnsTestDomains, false, null, CancellationToken.None);
        foreach (var r in ranked)
            output.WriteLine($"{r.Server.Name,-18} {r.Address,-15} cached {Stats.Ms(r.Cached.Median),8} uncached {Stats.Ms(r.Uncached.Median),8} failed {r.FailPercent,3:0}% score {r.Score:0}");
        Assert.Contains(ranked, r => r.Answered);
    }
}
