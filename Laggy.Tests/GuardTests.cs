using System.Net;
using Laggy.Net;

namespace Laggy.Tests;

public class GuardPlanTests
{
    private static readonly RunningGame Cs2 = new("cs2", "Counter-Strike 2", "cs2.exe", [100], true);

    [Fact]
    public void Catch_all_caps_everything_and_frees_the_game_and_never_limit_apps()
    {
        var free = GuardPlan.FreeExes(Cs2, ["Discord.exe", "obs64.exe"]);
        var list = GuardPlan.Start(GuardMode.CatchAll, 21_000_000, free, PowerShellQosStore.Temporary);
        var all = Assert.Single(list, p => p.App == null);
        Assert.Equal(GuardPlan.AllName, all.Name);
        Assert.Equal(21_000_000UL, all.ThrottleBps);
        Assert.Contains(list, p => p.App == "cs2.exe" && p.ThrottleBps == PowerShellQosStore.Unlimited);
        Assert.Contains(list, p => p.App == "discord.exe" && p.ThrottleBps == PowerShellQosStore.Unlimited);
        Assert.All(list, p => Assert.StartsWith(Edition.Prefix + "Guard_", p.Name));
        Assert.All(list, p => Assert.Equal(PowerShellQosStore.Temporary, p.Store));
    }

    [Fact]
    public void Per_app_mode_creates_nothing_up_front() =>
        Assert.Empty(GuardPlan.Start(GuardMode.PerApp, 21_000_000, ["cs2.exe"], PowerShellQosStore.Temporary));

    [Fact]
    public void An_app_with_its_own_policy_is_not_freed_twice()
    {
        var list = GuardPlan.Start(GuardMode.CatchAll, 1_000_000, ["cs2.exe"], PowerShellQosStore.Temporary, new HashSet<string> { "cs2.exe" });
        Assert.DoesNotContain(list, p => p.App == "cs2.exe");
    }

    [Theory]
    [InlineData(28, 75, 21_000_000UL)]
    [InlineData(28, 10, 14_000_000UL)]   // clamped to 50%
    [InlineData(28, 100, 26_600_000UL)]  // clamped to 95%
    [InlineData(0.5, 75, 1_000_000UL)]   // never below 1 Mbps
    public void Limit_is_a_clamped_share_of_the_measured_upload(double up, int percent, ulong expected) =>
        Assert.Equal(expected, GuardPlan.LimitBps(up, percent));

    [Fact]
    public void Names_are_made_safe_for_powershell()
    {
        Assert.Equal("evil_.exe__Remove-Item_x", PowerShellQosStore.Safe("evil'.exe; Remove-Item x"));
        Assert.Equal(Edition.Prefix + "Guard_Cap_my_app.exe", GuardPlan.ForApp("My App.exe", 1, PowerShellQosStore.Temporary).Name);
    }

    [Theory]
    [InlineData(28, 21, 20, true)]
    [InlineData(28, 21, 27, false)]    // barely slowed: no cap
    [InlineData(28, 21, 26, false)]
    public void Cap_works_only_when_the_rate_stays_near_the_limit(double free, double limit, double capped, bool works) =>
        Assert.Equal(works, GuardCheckResult.Capped(free, limit, capped));

    [Fact]
    public void Mode_follows_the_two_checks()
    {
        Assert.Equal(GuardMode.CatchAll, GuardCheckResult.ModeFor(true, true));
        Assert.Equal(GuardMode.PerApp, GuardCheckResult.ModeFor(true, false));
        Assert.Equal(GuardMode.Unknown, GuardCheckResult.ModeFor(false, false));
        Assert.True(GuardCheckResult.Escaped(21, 27));
        Assert.False(GuardCheckResult.Escaped(21, 22));
    }
}

/// <summary>Records policies instead of creating them.</summary>
internal sealed class FakeQos : IQosStore
{
    public readonly List<(string Name, string Store)> Live = [];
    public readonly List<QosPolicy> Created = [];

    public Task<string?> CreateAsync(IReadOnlyList<QosPolicy> policies)
    {
        Created.AddRange(policies);
        Live.AddRange(policies.Select(p => (p.Name, p.Store)));
        return Task.FromResult<string?>(null);
    }

    public bool FailRemove;

    public Task<bool> RemoveAsync(IEnumerable<(string Name, string Store)> policies)
    {
        if (FailRemove) return Task.FromResult(false);
        foreach (var p in policies.ToList()) Live.Remove(p);
        return Task.FromResult(true);
    }

    public Task<List<(string Name, string Store)>> ListAsync(string prefix = Edition.Prefix) =>
        Task.FromResult(Live.Where(p => p.Name.StartsWith(prefix, StringComparison.Ordinal)).ToList());
}

internal sealed class FakeGames : IGameDetector
{
    public RunningGame? Running;
    public RunningGame? Find() => Running;
}

internal sealed class FakeTraffic : ITrafficMonitor
{
    public List<AppTraffic> Next = [];
    public bool Running { get; private set; }
    public string? Error => null;
    public bool Start() => Running = true;
    public void Stop() => Running = false;
    public List<AppTraffic> Sample(string owner) => Next;
    /// <summary>Each UdpPeers call adds PerCall packets for Peer, like a running match stream.</summary>
    public IPAddress? Peer;
    public long PerCall;
    private long _total;
    /// <summary>When set, the stream belongs to this process id only.</summary>
    public int? Pid;
    public Dictionary<IPAddress, long> UdpPeers(IReadOnlyCollection<int> pids) =>
        Peer == null || (Pid is { } p && !pids.Contains(p)) ? [] : new() { [Peer] = _total += PerCall };
    public void WatchPeer(IPAddress? peer) { }
    public PacketFlow TakeFlow() => default;
    public void Dispose() { }
}

/// <summary>The Guard's whole life with a fake QoS store: on at game start, off at game exit, cleaned after a crash.</summary>
[Collection("Guard files")]
public class GuardServiceTests
{
    private static readonly RunningGame Cs2 = new("cs2", "Counter-Strike 2", "cs2.exe", [100], true);

    private static (GuardService Guard, FakeQos Qos, FakeGames Games, FakeTraffic Traffic) Make(GuardMode mode)
    {
        GuardJournal.Delete();
        new GuardCheckResult { Taken = DateTime.Now.AddYears(1), FreeMbps = 28, Mode = mode, Store = PowerShellQosStore.Temporary }.Save();
        var s = NetSettings.Current;
        s.GuardEnabled = true;
        s.GuardLimitPercent = 75;
        s.GuardPauseOneDrive = false;
        s.GuardCapWindowsUpdate = false;
        var qos = new FakeQos();
        var games = new FakeGames();
        var traffic = new FakeTraffic();
        return (new GuardService(games, qos, traffic, () => NetConfigStore.Parse(NetConfigStore.Embedded())), qos, games, traffic);
    }

    [Fact]
    public async Task Policies_are_created_when_the_game_starts_and_removed_when_it_exits()
    {
        var (guard, qos, games, traffic) = Make(GuardMode.CatchAll);
        await guard.TickAsync();
        Assert.Empty(qos.Live);

        games.Running = Cs2;
        await guard.TickAsync();
        Assert.True(guard.Status.Active);
        Assert.Contains(qos.Live, p => p.Name == GuardPlan.AllName);
        Assert.Equal(21.0, guard.Status.LimitMbps, 1);
        Assert.True(File.Exists(GuardJournal.FilePath));
        Assert.True(traffic.Running);

        games.Running = null;
        await guard.TickAsync();
        Assert.Empty(qos.Live);
        Assert.False(guard.Status.Active);
        Assert.False(File.Exists(GuardJournal.FilePath));
        Assert.False(traffic.Running);
    }

    [Fact]
    public async Task A_game_with_a_DSCP_policy_gets_no_second_free_policy()
    {
        var (guard, qos, games, _) = Make(GuardMode.CatchAll);
        qos.Live.Add((DscpChange.PolicyName("cs2.exe"), PowerShellQosStore.Saved));
        games.Running = Cs2;
        await guard.TickAsync();
        Assert.Contains(qos.Created, p => p.Name == GuardPlan.AllName);
        Assert.DoesNotContain(qos.Created, p => p.App == "cs2.exe");
        games.Running = null;
        await guard.TickAsync();
        Assert.Contains(qos.Live, p => p.Name == DscpChange.PolicyName("cs2.exe")); // the Guard never removes the tweak's policy
    }

    [Fact]
    public async Task Per_app_mode_caps_a_heavy_uploader_but_never_the_game_or_voice_chat()
    {
        var (guard, qos, games, traffic) = Make(GuardMode.PerApp);
        games.Running = Cs2;
        await guard.TickAsync();
        Assert.Empty(qos.Live);

        traffic.Next =
        [
            new AppTraffic("cs2.exe", [100], 30, 5),
            new AppTraffic("discord.exe", [200], 20, 1),
            new AppTraffic("onedrive.exe", [300], 15, 0),
            new AppTraffic("chrome.exe", [400], 0.2, 3),
        ];
        await guard.TickAsync();
        var cap = Assert.Single(qos.Created);
        Assert.Equal("onedrive.exe", cap.App);
        Assert.Contains(guard.Status.Apps, a => a.Exe == "cs2.exe" && a.State == GuardAppState.Game);
        Assert.Contains(guard.Status.Apps, a => a.Exe == "discord.exe" && a.State == GuardAppState.NeverLimit);
        Assert.Contains(guard.Status.Apps, a => a.Exe == "onedrive.exe" && a.State == GuardAppState.Limited);

        games.Running = null;
        await guard.TickAsync();
        Assert.Empty(qos.Live);
    }

    [Fact]
    public async Task Leftovers_from_a_crash_are_removed_at_launch()
    {
        var (guard, qos, _, _) = Make(GuardMode.CatchAll);
        qos.Live.Add((GuardPlan.AllName, PowerShellQosStore.Temporary));
        qos.Live.Add((Edition.Prefix + "GuardCheck_Curl", PowerShellQosStore.Saved));
        qos.Live.Add(("SomeoneElse_Policy", PowerShellQosStore.Saved));
        new GuardJournal { Game = "cs2", Policies = [new(GuardPlan.AllName, PowerShellQosStore.Temporary)] }.Save();

        await guard.RecoverAsync();
        Assert.Equal([("SomeoneElse_Policy", PowerShellQosStore.Saved)], qos.Live);
        Assert.False(File.Exists(GuardJournal.FilePath));
    }

    [Fact]
    public async Task A_failed_removal_stays_in_the_journal_for_the_next_launch()
    {
        var (guard, qos, games, _) = Make(GuardMode.CatchAll);
        games.Running = Cs2;
        await guard.TickAsync();
        qos.FailRemove = true;
        games.Running = null;
        await guard.TickAsync();
        Assert.True(File.Exists(GuardJournal.FilePath));

        qos.FailRemove = false;
        await guard.RecoverAsync();
        Assert.Empty(qos.Live);
        Assert.False(File.Exists(GuardJournal.FilePath));
    }

    [Fact]
    public async Task Without_a_guard_check_nothing_is_limited()
    {
        var (guard, qos, games, _) = Make(GuardMode.Unknown);
        games.Running = Cs2;
        await guard.TickAsync();
        Assert.Empty(qos.Live);
        Assert.False(guard.Status.Active);
        Assert.NotNull(guard.Status.Error);
    }
}
