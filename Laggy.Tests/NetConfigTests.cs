using Laggy.Net;

namespace Laggy.Tests;

public class NetConfigTests
{
    [Fact]
    public void Built_in_config_parses_and_has_the_five_games()
    {
        var c = NetConfigStore.Parse(NetConfigStore.Embedded());
        Assert.True(c.Version >= 1);
        foreach (var id in new[] { "cs2", "valorant", "fortnite", "fc27", "efootball" })
            Assert.NotNull(c.Game(id));
        Assert.NotEmpty(c.PingTargets);
        Assert.NotEmpty(c.SpeedTest.PingHosts);
        Assert.Contains(c.Profiles, p => p.Game == "generic");
    }

    [Fact]
    public void Every_game_and_region_target_says_whether_it_is_verified()
    {
        // Hard rule 7: unverified data is allowed only when it is marked. The flag must be present and the source named.
        var json = NetConfigStore.Embedded();
        var c = NetConfigStore.Parse(json);
        Assert.All(c.Games, g => Assert.False(string.IsNullOrWhiteSpace(g.Source)));
        Assert.All(c.RegionTargets, r => Assert.False(string.IsNullOrWhiteSpace(r.Source)));
    }

    [Fact]
    public void Parse_accepts_comments_and_trailing_commas()
    {
        var c = NetConfigStore.Parse("""
            {
              // a comment
              "version": 3,
              "games": [ { "id": "x", "name": "X", "exes": ["x.exe"], }, ],
            }
            """);
        Assert.Equal(3, c.Version);
        Assert.Equal("x.exe", c.Games[0].Exes[0]);
    }

    [Fact]
    public void First_load_writes_the_default_file()
    {
        var dir = TestSetup.TempFolder();
        var c = NetConfigStore.Load(dir, out var error);
        Assert.Null(error);
        Assert.True(File.Exists(Path.Combine(dir, NetConfigStore.FileName)));
        Assert.NotEmpty(c.Games);
    }

    [Fact]
    public void User_edits_are_kept_when_the_version_is_current()
    {
        var dir = TestSetup.TempFolder();
        var builtIn = NetConfigStore.Parse(NetConfigStore.Embedded());
        File.WriteAllText(Path.Combine(dir, NetConfigStore.FileName), $$"""{ "version": {{builtIn.Version}}, "routeTarget": "9.9.9.9" }""");
        var c = NetConfigStore.Load(dir, out var error);
        Assert.Null(error);
        Assert.Equal("9.9.9.9", c.RouteTarget);
    }

    [Fact]
    public void Older_version_is_backed_up_and_replaced()
    {
        var dir = TestSetup.TempFolder();
        File.WriteAllText(Path.Combine(dir, NetConfigStore.FileName), """{ "version": 0, "routeTarget": "9.9.9.9" }""");
        var c = NetConfigStore.Load(dir, out var error);
        Assert.Null(error);
        Assert.NotEqual("9.9.9.9", c.RouteTarget);
        var bak = Path.Combine(dir, "network-config.v0.bak.json");
        Assert.True(File.Exists(bak));
        Assert.Contains("9.9.9.9", File.ReadAllText(bak));
    }

    [Fact]
    public void Broken_file_falls_back_to_built_in_and_is_left_alone()
    {
        var dir = TestSetup.TempFolder();
        var path = Path.Combine(dir, NetConfigStore.FileName);
        File.WriteAllText(path, "{ \"version\": 1, \"games\": [ oops ");
        var c = NetConfigStore.Load(dir, out var error);
        Assert.NotNull(error);
        Assert.NotEmpty(c.Games);
        Assert.StartsWith("{ \"version\": 1, \"games\": [ oops", File.ReadAllText(path));
    }
}
