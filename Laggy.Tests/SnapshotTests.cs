using Laggy.Net;

namespace Laggy.Tests;

public class SnapshotTests
{
    private static PingStats P(double median, double jitter = 1, int received = 40) => new(40, received, median, median, median, median, median + 2, jitter);

    private static Snapshot Snap(double google, double upP95 = 40) => new()
    {
        Kind = "Full",
        Pings =
        [
            new TargetResult { Name = "Your router", Address = "192.168.1.1", Router = true, Stats = P(1.2) },
            new TargetResult { Name = "Google", Address = "8.8.8.8", Stats = P(google) },
        ],
        Load = new BufferbloatResult
        {
            Download = new LoadPhase { Mbps = 97, Targets = [new TargetResult { Name = "8.8.8.8", Stats = P(30) }] },
            Upload = new LoadPhase { Mbps = 28, Targets = [new TargetResult { Name = "8.8.8.8", Stats = P(upP95 - 2) }, new TargetResult { Name = "1.1.1.1", Stats = P(9) }] },
        },
    };

    [Fact]
    public void Compare_flags_only_changes_bigger_than_noise()
    {
        var lines = SnapshotCompare.Compare(Snap(29.5), Snap(29.0));
        var google = lines.Single(l => l.What == "Ping to Google");
        Assert.False(google.Meaningful);

        lines = SnapshotCompare.Compare(Snap(40), Snap(29));
        google = lines.Single(l => l.What == "Ping to Google");
        Assert.True(google.Meaningful);
        Assert.False(google.Better);
    }

    [Fact]
    public void Compare_names_the_router_in_lower_case()
    {
        var lines = SnapshotCompare.Compare(Snap(29), Snap(29));
        Assert.Contains(lines, l => l.What == "Ping to your router");
    }

    [Fact]
    public void Load_is_compared_per_target_only()
    {
        var before = Snap(29, 40);
        before.Load!.Upload.Targets.RemoveAll(t => t.Name == "1.1.1.1");
        var lines = SnapshotCompare.Compare(Snap(29, 80), before);
        var up = lines.Single(l => l.What.StartsWith("Ping to 8.8.8.8 while uploading"));
        Assert.True(up.Meaningful);
        Assert.False(up.Better);
        Assert.DoesNotContain(lines, l => l.What.StartsWith("Ping to 1.1.1.1 while"));
    }

    [Theory]
    [InlineData(6, "morning")]
    [InlineData(13, "afternoon")]
    [InlineData(20, "evening")]
    [InlineData(23, "night")]
    [InlineData(3, "night")]
    public void Part_of_day(int hour, string expected) => Assert.Equal(expected, Snapshot.PartOfDay(hour));

    [Theory]
    [InlineData("GOOGLE - Google LLC, US", "Google LLC, US")]
    [InlineData("Telecom Algeria - Telecom Algeria, DZ", "Telecom Algeria, DZ")]
    [InlineData("AMAZON-02, US", "AMAZON-02, US")]
    public void As_names_drop_the_network_handle(string raw, string expected) =>
        Assert.Equal(expected, CymruAsnLookup.CleanName(raw));
}
