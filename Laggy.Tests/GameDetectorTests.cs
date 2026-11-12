using Laggy.Net;

namespace Laggy.Tests;

public class GameDetectorTests
{
    private static readonly List<GameDef> Games =
    [
        new() { Id = "cs2", Name = "Counter-Strike 2", Exes = ["cs2.exe"], Verified = true },
        new() { Id = "fc27", Name = "EA SPORTS FC 27", Exes = ["FC27.exe", "FC26.exe"] },
    ];

    private static Dictionary<string, int[]> Running(params string[] names) =>
        names.ToDictionary(n => n, _ => new[] { 1234 }, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Finds_a_config_game_by_process_name_ignoring_case()
    {
        var g = GameDetector.Match(Running("explorer", "CS2"), Games, []);
        Assert.NotNull(g);
        Assert.Equal("cs2", g!.Id);
        Assert.True(g.Verified);
    }

    [Fact]
    public void Any_listed_exe_counts()
    {
        var g = GameDetector.Match(Running("FC26"), Games, []);
        Assert.Equal("fc27", g?.Id);
        Assert.False(g!.Verified);
    }

    [Fact]
    public void Games_picked_in_My_Games_are_found_too()
    {
        var g = GameDetector.Match(Running("RocketLeague"), Games, [@"D:\Games\rocketleague\Binaries\RocketLeague.exe"]);
        Assert.Equal("user:rocketleague", g?.Id);
    }

    [Fact]
    public void Nothing_running_is_null() =>
        Assert.Null(GameDetector.Match(Running("explorer", "chrome"), Games, []));

    [Fact]
    public void Process_table_lists_this_process_and_caches_it()
    {
        var names = ProcessTable.Names();
        Assert.Contains(Environment.ProcessId, names.Keys);
        Assert.Same(names, ProcessTable.Names());
    }
}
