using Laggy.Net;
using Xunit;

namespace Laggy.Tests;

public class GameLaunchTests
{
    [Theory]
    [InlineData("steam://rungameid/1665460", true)]
    [InlineData("steam://rungameid/", false)]
    [InlineData("steam://rungameid/1665460 && calc", false)]
    [InlineData("C:\\Windows\\System32\\cmd.exe", false)]
    [InlineData("steam://run/1665460", false)]
    [InlineData(null, false)]
    public void Only_plain_steam_game_links_are_launched(string? link, bool ok) =>
        Assert.Equal(ok, LaunchRules.IsLaunchLink(link));

    [Fact]
    public void Session_waits_for_the_game_then_ends_when_it_closes()
    {
        var start = new DateTime(2026, 12, 10, 20, 0, 0);
        var s = new LaunchSession { Started = start };
        Assert.Equal(LaunchStep.Wait, LaunchRules.Next(s, false, start.AddMinutes(1)));
        Assert.Equal(LaunchStep.Running, LaunchRules.Next(s, true, start.AddMinutes(2)));
        s.SeenRunning = true;
        Assert.Equal(LaunchStep.Running, LaunchRules.Next(s, true, start.AddHours(2)));
        Assert.Equal(LaunchStep.End, LaunchRules.Next(s, false, start.AddHours(2)));
    }

    [Fact]
    public void Session_ends_when_the_game_never_starts() =>
        Assert.Equal(LaunchStep.End, LaunchRules.Next(new LaunchSession { Started = DateTime.Now.AddMinutes(-6) }, false, DateTime.Now));

    [Fact]
    public void Built_in_config_launches_efootball_through_steam()
    {
        var game = NetConfigStore.Parse(NetConfigStore.Embedded()).Game("efootball");
        Assert.True(LaunchRules.IsLaunchLink(game?.Launch));
    }

    [Fact]
    public void A_stopped_launch_still_closes_a_late_game_until_the_start_window_ends()
    {
        var start = new DateTime(2026, 12, 10, 20, 0, 0);
        Assert.Equal(start + LaunchRules.StartWindow, LaunchRules.CloseUntil(new LaunchSession { Started = start }));
    }
}
