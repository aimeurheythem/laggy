using Laggy.Net;

namespace Laggy.Tests;

public class LagLocatorTests
{
    private const int Telecom = 36947, Google = 15169;
    private static readonly PingStats GoodRouter = new(40, 40, 1.2, 0.8, 2, 1.1, 1.4, 0.3);

    private static Hop H(int ttl, string ip, bool priv, int? asn, double loss = 0, double median = 10, double p95 = 12) => new()
    {
        Ttl = ttl, Address = ip, IsPrivate = priv, Asn = asn, Sent = 100, Received = (int)Math.Round(100 - loss),
        Median = median, P95 = p95, Jitter = 1,
    };

    private static List<Hop> Route(double ispLoss = 0, double insideLoss = 0, double beyondLoss = 0, double middleOnlyLoss = 0) =>
    [
        H(1, "192.168.1.1", true, null, median: 1, p95: 1.5),
        H(2, "41.103.0.1", false, Telecom, ispLoss, 4, 8),
        H(3, "10.104.2.9", true, null, Math.Max(insideLoss, ispLoss) + middleOnlyLoss, 7, 9),
        H(4, "41.200.0.1", false, Telecom, Math.Max(insideLoss, ispLoss), 8, 10),
        H(5, "142.250.47.214", false, Google, Math.Max(beyondLoss, Math.Max(insideLoss, ispLoss)), 26, 27),
        H(6, "8.8.8.8", false, Google, Math.Max(beyondLoss, Math.Max(insideLoss, ispLoss)), 30, 31),
    ];

    [Fact]
    public void Clean_route_has_no_problem() =>
        Assert.Equal(LagWhere.None, LagLocator.Locate(Route(), GoodRouter, false, true).Where);

    [Fact]
    public void Loss_at_one_middle_hop_only_is_ignored()
    {
        var v = LagLocator.Locate(Route(middleOnlyLoss: 30), GoodRouter, false, true);
        Assert.Equal(LagWhere.None, v.Where);
        Assert.Contains("Hop 3", v.Detail);
    }

    [Fact]
    public void Bad_router_means_local_problem()
    {
        var lossyRouter = new PingStats(40, 36, 1.2, 0.8, 2, 1.1, 1.4, 0.3);
        Assert.Equal(LagWhere.Local, LagLocator.Locate(Route(), lossyRouter, false, true).Where);
    }

    [Fact]
    public void Loss_from_first_public_hop_is_the_line_to_the_isp()
    {
        var v = LagLocator.Locate(Route(ispLoss: 10), GoodRouter, false, true);
        Assert.Equal(LagWhere.Router, v.Where);
        Assert.Equal(2, v.Ttl);
    }

    [Fact]
    public void Loss_starting_inside_the_isp_is_the_isp()
    {
        var v = LagLocator.Locate(Route(insideLoss: 10), GoodRouter, false, true);
        Assert.Equal(LagWhere.Isp, v.Where);
        Assert.Equal(3, v.Ttl);
    }

    [Fact]
    public void Loss_starting_in_another_network_is_beyond()
    {
        var v = LagLocator.Locate(Route(beyondLoss: 10), GoodRouter, false, true);
        Assert.Equal(LagWhere.Beyond, v.Where);
        Assert.Equal(5, v.Ttl);
    }

    [Fact]
    public void Private_hop_after_the_isp_inherits_the_isp_network()
    {
        var hops = Route();
        Assert.Equal(LagWhere.Isp, LagLocator.Place(hops, 2));
    }

    [Fact]
    public void No_replies_is_unknown()
    {
        var hops = new List<Hop> { new() { Ttl = 1, Sent = 10 }, new() { Ttl = 2, Sent = 10 } };
        Assert.Equal(LagWhere.Unknown, LagLocator.Locate(hops, null, false, false).Where);
    }
}
