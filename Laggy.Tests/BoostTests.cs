using Laggy.Net;

namespace Laggy.Tests;

public class BoostTests
{
    private static PingStats P(double median, double jitter, int lost = 0) => new(40, 40 - lost, median, median, median + jitter, median, median + jitter, jitter);

    [Fact]
    public void Grade_comes_from_jitter_and_loss_not_distance()
    {
        Assert.Equal("A", BoostRules.Grade(P(140, 2)));     // far but steady
        Assert.Equal("B", BoostRules.Grade(P(15, 7)));
        Assert.Equal("D", BoostRules.Grade(P(15, 3, lost: 1))); // 2.5% loss
        Assert.Equal("F", BoostRules.Grade(PingStats.None));
        Assert.Equal("C", BoostRules.Grade(P(15, 2), "C"));    // bufferbloat C wins over a clean idle A
        Assert.Equal("B", BoostRules.Grade(P(15, 7), "A+"));   // a better bufferbloat grade doesn't lift it
    }

    [Fact]
    public void Plan_merges_profiles_of_my_games_and_takes_the_lowest_guard_limit()
    {
        var config = new NetConfig
        {
            Games =
            [
                new GameDef { Id = "a", Name = "Game A", Exes = ["a.exe"] },
                new GameDef { Id = "b", Name = "Game B", Exes = ["b.exe"] },
                new GameDef { Id = "c", Name = "Game C", Exes = ["c.exe"] },
            ],
            Profiles =
            [
                new ProfileDef { Game = "a", Guard = true, LimitPercent = 80, Tweaks = ["t1", "t2"] },
                new ProfileDef { Game = "b", Guard = true, LimitPercent = 70, Tweaks = ["t2", "t3"] },
                new ProfileDef { Game = Profiles.Generic, Guard = false, Tweaks = ["g"] },
            ],
        };
        var plan = BoostRules.Plan(config, [@"D:\Games\A\a.exe", @"E:\B\B.EXE", @"C:\Other\x.exe"]);
        Assert.Equal(["t1", "t2", "t3"], plan.Tweaks);
        Assert.True(plan.Guard);
        Assert.Equal(70, plan.LimitPercent);
        Assert.Equal(["Game A", "Game B"], plan.Games);

        var none = BoostRules.Plan(config, [@"C:\Other\x.exe"]);
        Assert.Equal(["g"], none.Tweaks);
        Assert.False(none.Guard);
    }

    private static DnsResult Dns(string id, string kind, double cached, double uncached) =>
        new(new DnsCandidate(id, id, ["1.1.1.1"], [], kind, true, null), "1.1.1.1", P(cached, 1), P(uncached, 1), false);

    [Fact]
    public void Dns_switches_only_for_a_clear_gain()
    {
        var current = Dns("current", "current", 20, 60);
        var fast = Dns("fast", "public", 8, 25);
        Assert.Equal("fast", BoostRules.PickDns(DnsScore.Rank([current, fast]))!.Server.Id);

        var close = Dns("close", "public", 19, 58);  // under 10% better
        Assert.Null(BoostRules.PickDns(DnsScore.Rank([current, close])));
        Assert.Null(BoostRules.PickDns(DnsScore.Rank([Dns("current", "current", 5, 20), fast]))); // current already fastest
    }

    [Fact]
    public void Lag_note_names_the_side_for_five_seconds()
    {
        var at = new DateTime(2026, 11, 12, 21, 0, 0);
        var server = new Spike(at, "server", 180, 40, SpikeCause.Server, null);
        Assert.Equal("Lag: server or other player", BoostRules.LagNote(server, at.AddSeconds(2)));
        Assert.Null(BoostRules.LagNote(server, at.AddSeconds(6)));
        Assert.Null(BoostRules.LagNote(null, at));
        Assert.Equal("Lag: OneDrive is using your internet",
            BoostRules.LagNote(new Spike(at, "router", 90, 3, SpikeCause.OtherApp, "OneDrive.exe"), at.AddSeconds(1)));
        Assert.Equal("Lag: your PC or Wi-Fi", BoostRules.LagNote(server with { Cause = SpikeCause.Local }, at));
    }

    [Fact]
    public void Trial_tweaks_skip_the_power_plan_on_battery_and_ones_the_profile_has()
    {
        string[] profile = ["gaming.gamemode", "gaming.dvr", "net.nicpower", "net.delivery"];   // the shipped profiles
        Assert.Equal(["power.plan", "net.interrupts"], BoostRules.TrialTweaks(profile, hasBattery: false));
        Assert.Equal(["net.interrupts"], BoostRules.TrialTweaks(profile, hasBattery: true));
        Assert.Equal(["net.interrupts"], BoostRules.TrialTweaks([.. profile, "power.plan"], hasBattery: false));
        Assert.DoesNotContain("net.nagle", BoostRules.TrialTweaks([], hasBattery: false));   // placebo-risk never
        Assert.True(BoostRules.KeepTrial(TrialVerdict.Same));
        Assert.True(BoostRules.KeepTrial(TrialVerdict.NotMeasured));
        Assert.False(BoostRules.KeepTrial(TrialVerdict.Worse));
    }

    private static RegionResult Region(string name, string kind, PingStats stats) =>
        new(new RegionCandidate(name, name, "EU", ["h"], 443, kind, true, null), "1.2.3.4", stats);

    [Fact]
    public void Best_server_is_the_top_answered_region_with_close_ones_named()
    {
        var game = new GameDef { Id = "fortnite", Name = "Fortnite", HowToPickRegion = "Settings > Game" };
        var ranked = RegionScore.Rank([
            Region("Paris", "epic", P(40, 1)),
            Region("London", "epic", P(42, 1)),     // score 44 vs 42: about as good
            Region("Frankfurt", "epic", P(60, 2)),
            Region("Silent", "epic", PingStats.None with { Sent = 10 }),
        ]);
        var best = BoostRules.BestServer(game, ranked)!;
        Assert.Equal("Paris", best.Region);
        Assert.Equal(["London"], best.AboutAsGood);
        Assert.Equal("Settings > Game", best.HowToPick);
        Assert.False(best.Approximate);
        Assert.True(BoostRules.BestServer(game, [Region("eu-west-1", "aws", P(30, 1))])!.Approximate);
        Assert.Null(BoostRules.BestServer(game, [Region("Silent", "epic", PingStats.None with { Sent = 10 })]));
    }

    [Fact]
    public void Server_games_fall_back_to_a_generic_aws_test_when_no_game_is_known()
    {
        var config = new NetConfig { Games = [new GameDef { Id = "a", Name = "Game A", Exes = ["a.exe"] }] };
        Assert.Equal(["a"], BoostRules.Plan(config, [@"C:\a.exe"]).ServerGames.Select(g => g.Id));
        var generic = BoostRules.Plan(config, [@"C:\x.exe"]).ServerGames.Single();
        Assert.Equal(Profiles.Generic, generic.Id);
        Assert.Equal("aws", generic.Regions.Kind);
    }
}
