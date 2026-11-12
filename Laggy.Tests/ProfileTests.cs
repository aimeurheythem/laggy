using Laggy.Net;

namespace Laggy.Tests;

public class ProfileTests
{
    private static readonly NetConfig Config = NetConfigStore.Parse(NetConfigStore.Embedded());

    [Fact]
    public void EveryGameHasAProfilePlusGeneric()
    {
        foreach (var g in Config.Games) Assert.Contains(Config.Profiles, p => p.Game == g.Id);
        Assert.Contains(Config.Profiles, p => p.Game == Profiles.Generic);
    }

    [Fact]
    public void ProfileTweaksExistInTheCatalog()
    {
        foreach (var p in Config.Profiles)
        foreach (var t in p.Tweaks)
            Assert.Contains(Catalog.All, c => c.Id == t);
    }

    [Fact]
    public void UnknownGameFallsBackToGeneric() => Assert.Equal(Profiles.Generic, Profiles.For(Config, "nope").Game);

    [Fact]
    public void PlanSplitsOnOffMissingAndGuard()
    {
        var on = new HashSet<string> { "gaming.gamemode" };
        var plan = Profiles.Plan(Config, "fc27", id => id != "net.nicpower", on.Contains, guardEnabled: false, guardLimit: 75);
        Assert.Equal("EA SPORTS FC 27", plan.GameName);
        Assert.Contains("gaming.gamemode", plan.AlreadyOn);
        Assert.DoesNotContain("gaming.gamemode", plan.TurnOn);
        Assert.Contains("net.nicpower", plan.Missing);
        Assert.DoesNotContain("net.nicpower", plan.TurnOn);
        Assert.True(plan.EnableGuard);
        Assert.Equal(70, plan.LimitPercent);
        Assert.False(plan.NothingToDo);
    }

    [Fact]
    public void NothingToDoWhenAllOnAndGuardMatches()
    {
        var plan = Profiles.Plan(Config, "cs2", _ => true, _ => true, guardEnabled: true, guardLimit: 75);
        Assert.True(plan.NothingToDo);
        var other = Profiles.Plan(Config, "cs2", _ => true, _ => true, guardEnabled: true, guardLimit: 60);
        Assert.True(other.EnableGuard);
    }
}
