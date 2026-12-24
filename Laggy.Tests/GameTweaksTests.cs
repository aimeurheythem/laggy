using Xunit;

namespace Laggy.Tests;

public class GameTweaksTests
{
    private static bool HasSlowMotionFix(string exe) => GameTweaks.OptionsFor(exe).Any(o => o.Title.StartsWith("Slow-motion fix"));

    [Fact]
    public void Slow_motion_fix_is_only_offered_for_eFootball()
    {
        Assert.True(HasSlowMotionFix(@"E:\Games\eFootball\Binaries\Win64\eFootball.exe"));
        Assert.True(HasSlowMotionFix(@"E:\Games\EFOOTBALL.EXE"));
        Assert.False(HasSlowMotionFix(@"E:\Games\cs2.exe"));
    }

    [Fact]
    public void Other_games_keep_every_general_option()
    {
        Assert.Equal(GameTweaks.Options.Count(o => o.For == null), GameTweaks.OptionsFor(@"E:\Games\cs2.exe").Count());
        Assert.Contains(GameTweaks.OptionsFor(@"E:\Games\cs2.exe"), o => o.Title == "High CPU priority");
    }
}
