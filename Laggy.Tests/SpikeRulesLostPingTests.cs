using Laggy.Net;
using Xunit;

namespace Laggy.Tests;

public class SpikeRulesLostPingTests
{
    [Fact]
    public void Lost_ping_with_packets_on_time_is_not_lag() => Assert.False(SpikeRules.LostPingIsLag(false));

    [Fact]
    public void Lost_ping_with_late_packets_is_lag() => Assert.True(SpikeRules.LostPingIsLag(true));

    [Fact]
    public void Lost_ping_without_packet_data_is_lag() => Assert.True(SpikeRules.LostPingIsLag(null));
}
