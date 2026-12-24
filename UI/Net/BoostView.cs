using System.Windows;
using System.Windows.Controls;
using Laggy.Net;

namespace Laggy;

/// <summary>
/// The front of the Network Optimizer: one Boost button that checks the connection, picks the fastest DNS, turns on
/// the network settings your games' profiles ask for, tries two low-impact extras (kept only if ping doesn't get
/// worse), the Bandwidth Guard and the in-match lag check, measures again, and finds the best server region for each
/// of your games. Only safe, reversible changes; one Undo puts back exactly what it changed.
/// </summary>
internal sealed class BoostView
{
    private static NetSettings S => NetSettings.Current;

    private readonly RingGauge _ring = new() { Caption = "connection", Margin = new Thickness(0, 0, 22, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _summary = Ui.Txt("", 12.5, Theme.Sub, null, new Thickness(0, 4, 0, 0));
    private readonly TextBlock _status = Ui.Txt("", 12.5, Theme.Dim, null, new Thickness(14, 0, 0, 0));
    private readonly StackPanel _result = new();
    private readonly Button _boost;
    private bool _busy;

    public FrameworkElement View { get; }

    public BoostView()
    {
        _summary.TextWrapping = TextWrapping.Wrap;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextWrapping = TextWrapping.Wrap;
        _boost = Ui.AsyncBtn("Boost", BoostAsync, "BtnPrimary");
        _boost.MinWidth = 140;
        _boost.Margin = new Thickness(0, 0, 12, 0);
        if (TweakEngine.ReadOnly)
        {
            _boost.IsEnabled = false;
            _boost.ToolTip = "Boost changes Windows network settings, so Laggy needs to run as administrator.";
        }
        var action = Ui.Line(_boost, _status);
        action.Margin = new Thickness(0, 14, 0, 0);
        var text = Ui.Stack(Ui.Txt("Your connection", 16, Theme.Fg, FontWeights.SemiBold), _summary, action);
        text.VerticalAlignment = VerticalAlignment.Center;

        var hero = new Grid();
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hero.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(text, 1);
        hero.Children.Add(_ring);
        hero.Children.Add(text);

        View = Ui.Stack(Ui.Group(new Border { Padding = new Thickness(18, 16, 18, 18), Child = hero }), _result);
        Show();
    }

    private void Show()
    {
        var state = S.Boost;
        if (state == null)
        {
            _ring.Text = "-";
            _ring.Value = 0;
            _summary.Text = "Boost tests your connection, picks the fastest DNS, sets Windows up for online games and finds the best server for each of your games. About two minutes; Undo puts everything back.";
        }
        else
        {
            _ring.Text = state.Grade;
            _ring.Value = BoostRules.RingValue(state.Grade);
            var s = state.After ?? state.Before;
            _summary.Text = s is { Internet.Answered: true } i
                ? $"Ping {NetUi.Ms(i.Internet.Median)}, jitter {NetUi.Ms(i.Internet.Jitter)}, {NetUi.Pct(i.Internet.LossPercent)} lost. Checked {Age(state.At)}."
                : $"Checked {Age(state.At)}.";
        }
        ShowResult(state);
    }

    private static string Age(DateTime at) =>
        at.Date == DateTime.Today ? "today at " + at.ToString("HH:mm") : at.ToString("d MMM, HH:mm");

    private void ShowResult(BoostState? state)
    {
        _result.Children.Clear();
        if (state == null) return;
        var undo = Ui.AsyncBtn("Undo", UndoAsync, "BtnSubtle");
        undo.IsEnabled = state.ChangedSomething && !TweakEngine.ReadOnly && !_busy;
        var head = Ui.TwoCol(Ui.Heading("Last boost", first: true), undo);
        head.Margin = new Thickness(2, 28, 0, 8);
        _result.Children.Add(head);

        var rows = new List<UIElement>();
        rows.Add(state.LagSource is { } where
            ? NetUi.Status(NetUi.GlyphWarn, Theme.Caution, $"Grade {state.Grade}: {where}", "Found by the route test. Boost fixes what's on this PC; the rest is outside it.")
            : NetUi.Status(NetUi.GlyphOk, NetUi.GradeBrush(state.Grade), $"Grade {state.Grade}", "Graded on jitter and lost pings, the two things that make a match feel laggy."));

        rows.Add(state.DnsSetTo is { } dns
            ? NetUi.Status(NetUi.GlyphOk, Theme.Good, $"DNS: now {dns}", $"Fastest of {state.DnsTested} tested, about {NetUi.Ms(state.DnsGainMs)} quicker per new lookup. DNS speeds up logins and loading, not ping in a match.")
            : NetUi.Status(NetUi.GlyphOk, Theme.Sub, $"DNS: kept {state.DnsKept ?? "your current one"}",
                state.DnsTested > 0 ? $"Already the fastest of {state.DnsTested} tested, or close enough not to change it."
                : state.DnsKept != null ? "You picked a DNS server yourself, so Boost left it."
                : "DNS can't be changed on this PC."));

        var titles = state.TweaksTurnedOn.Except(state.TweaksTried).Select(TweaksTab.TitleOf).ToList();
        rows.Add(titles.Count > 0
            ? NetUi.Status(NetUi.GlyphOk, Theme.Good, $"{NetUi.Plural(titles.Count, "Windows network setting")} turned on", string.Join(", ", titles))
            : NetUi.Status(NetUi.GlyphOk, Theme.Sub, "Windows network settings already set", null));

        var kept = state.TweaksTried.Intersect(state.TweaksTurnedOn).Select(TweaksTab.TitleOf).ToList();
        var rejected = state.TweaksTried.Except(state.TweaksTurnedOn).Select(TweaksTab.TitleOf).ToList();
        if (kept.Count > 0)
            rows.Add(NetUi.Status(NetUi.GlyphOk, Theme.Good, $"Kept after testing: {string.Join(", ", kept)}",
                "Low-impact extras. Boost measured ping with them on and kept them because it didn't get worse. " + state.TrialSummary));
        if (rejected.Count > 0)
            rows.Add(NetUi.Status(NetUi.GlyphWarn, Theme.Caution, $"Turned back off: {string.Join(", ", rejected)}",
                "Ping got worse with them on, so Boost undid them. " + state.TrialSummary));

        if (S.GuardEnabled)
            rows.Add(NetUi.Status(NetUi.GlyphOk, state.GuardTurnedOn ? Theme.Good : Theme.Sub, "Bandwidth Guard: on during matches",
                $"Other apps share {S.GuardLimitPercent}% of your upload while you play, so the game keeps a clean line."));
        if (S.LiveEnabled)
            rows.Add(NetUi.Status(NetUi.GlyphOk, state.LiveTurnedOn ? Theme.Good : Theme.Sub, "Lag check during matches: on",
                "When your ping jumps, a line under the FPS counter says whose side the lag is on."));

        if (state.Before is { } b && state.After is { } a && b.Internet.Answered && a.Internet.Answered)
            rows.Add(Ui.Row($"Ping {NetUi.Ms(b.Internet.Median)} before, {NetUi.Ms(a.Internet.Median)} after",
                $"Jitter {NetUi.Ms(b.Internet.Jitter)} before, {NetUi.Ms(a.Internet.Jitter)} after. Measured to {NetServices.Config.RouteTarget}.", null, "\uE9D2"));

        string games = state.Games.Count > 0 ? string.Join(", ", state.Games) : "Online games";
        var others = NetUi.Status(NetUi.GlyphInfo, Theme.Sub, "About lag from other players",
            $"{games} pick their own match server. When the other player has a bad connection, the lag is on their side and no app can fix it. Laggy keeps your side clean and tells you when it happens.");
        if (state.Servers.Count == 0) rows.Add(others);
        _result.Children.Add(Ui.Group(rows));
        ShowServers(state, others);
    }

    private void ShowServers(BoostState state, UIElement last)
    {
        if (state.Servers.Count == 0) return;
        _result.Children.Add(Ui.Heading("Best server for you"));
        var rows = new List<UIElement>();
        foreach (var sv in state.Servers)
        {
            string detail = $"{NetUi.Ms(sv.Median)} ping, {NetUi.Ms(sv.Jitter)} jitter, {NetUi.Pct(sv.Loss)} lost." +
                (sv.AboutAsGood.Count > 0 ? $" {string.Join(" and ", sv.AboutAsGood)} {(sv.AboutAsGood.Count == 1 ? "is" : "are")} about as good." : "") +
                (sv.Approximate ? " Approximate: measured to the nearest Amazon data centres, because this game doesn't publish its servers." : "");
            rows.Add(NetUi.Status(NetUi.GlyphOk, Theme.Good, $"{sv.Game}: {sv.Region}", detail));
            if (sv.HowToPick != null) rows.Add(Ui.Row("In the game", sv.HowToPick, null, "\uE7FC"));
        }
        rows.Add(NetUi.Status(NetUi.GlyphInfo, Theme.Sub, "Why Laggy doesn't connect you itself",
            "The game's matchmaking picks the server. Forcing it means routing game traffic through a VPN or blocking servers, which anti-cheat can flag. Pick this region in the game where it lets you; the Regions tab has the full ranking."));
        rows.Add(last);
        _result.Children.Add(Ui.Group(rows));
    }

    private void SetStatus(string text) => _status.Text = text;

    private async Task BoostAsync()
    {
        if (_busy) return;
        if (NetServices.Games.Find() is { } running)
        {
            Dialog.Info("Close the game first", $"{running.Name} is running. Boost measures your connection and some settings drop it for a few seconds.");
            return;
        }
        _busy = true;
        _boost.IsEnabled = false;
        var state = new BoostState { At = DateTime.Now, GuardWasEnabled = S.GuardEnabled, PreviousLimitPercent = S.GuardLimitPercent };
        try
        {
            // 1. Check: pings, route (where lag starts), and a ping sample to compare with after.
            var progress = new Progress<string>(p => SetStatus(p + "…"));
            var snap = await NetServices.Diagnoser().RunAsync(false, progress, CancellationToken.None);
            if (snap.Error != null)
            {
                SetStatus(snap.Error);
                return;
            }
            await Task.Run(() => NetServices.Snapshots.Save(snap));
            var closest = snap.Pings.Where(p => !p.Router && p.Stats.Answered).OrderBy(p => p.Stats.Median).Select(p => p.Stats).FirstOrDefault() ?? PingStats.None;
            // A bufferbloat grade counts only while it's recent: a week-old speed test may be from another line or router.
            var full = await Task.Run(NetServices.Snapshots.LatestFull);
            string? bloat = full is { Taken: var t } && DateTime.Now - t < TimeSpan.FromDays(7) ? full.Load?.Grade : null;
            state.Grade = BoostRules.Grade(closest, string.IsNullOrEmpty(bloat) ? null : bloat);
            if (snap.Route?.Verdict is { Where: not LagWhere.None and not LagWhere.Unknown } v) state.LagSource = v.Headline;
            SetStatus("Measuring ping before changes…");
            state.Before = await TweaksTab.MeasureAsync();

            // 2. DNS: the fastest public server, unless you picked one yourself.
            await PickDnsAsync(state);

            // 3. The network settings your games' profiles ask for. Ones that ask for confirmation are left to you.
            var plan = BoostRules.Plan(NetServices.Config, AppSettings.Current.Games);
            state.Games = plan.Games.ToList();
            bool restarts = false;
            foreach (var id in plan.Tweaks)
            {
                if (Hub.Find(id) is not { Available: true, IsOn: false } vm || vm.Tweak.Confirm) continue;
                SetStatus($"Turning on {vm.Title}…");
                await Hub.Toggle(vm, true);
                if (vm.IsOn) state.TweaksTurnedOn.Add(id);
                restarts |= vm.Warning != null;
            }

            // 4. Bandwidth Guard and the in-match lag check.
            if (plan.Guard && !S.GuardEnabled)
            {
                S.GuardEnabled = true;
                S.GuardLimitPercent = plan.LimitPercent;
                state.GuardTurnedOn = true;
                NetServices.Guard.Apply();
            }
            if (!S.LiveEnabled)
            {
                S.LiveEnabled = true;
                state.LiveTurnedOn = true;
                NetServices.Live.Apply();
            }
            S.Boost = state;
            S.Save();

            // 5. Measure again, then try the low-impact extras and keep them only if ping doesn't get worse.
            SetStatus("Waiting for the connection to settle…");
            await TweaksTab.SettleAsync(restarts);
            SetStatus("Measuring ping after changes…");
            state.After = await TweaksTab.MeasureAsync();
            S.Save();
            await TryExtrasAsync(state, plan);

            // 6. The best server region for each of your games.
            await FindServersAsync(state, plan);
            S.Save();
            Log.Write($"Network Boost: grade {state.Grade}, DNS {state.DnsSetTo ?? "kept"}, {state.TweaksTurnedOn.Count} tweak(s) ({state.TweaksTried.Except(state.TweaksTurnedOn).Count()} extra undone), Guard {(state.GuardTurnedOn ? "on" : "unchanged")}, live check {(state.LiveTurnedOn ? "on" : "unchanged")}, servers: {string.Join(", ", state.Servers.Select(sv => sv.Game + " " + sv.Region))}");
            SetStatus("");
        }
        catch (Exception ex)
        {
            Log.Write("Network Boost failed: " + ex);
            SetStatus("Boost stopped: " + ex.Message);
            if (state.ChangedSomething)
            {
                S.Boost = state;
                S.Save();
            }
        }
        finally
        {
            _busy = false;
            _boost.IsEnabled = !TweakEngine.ReadOnly;
            Show();
        }
    }

    /// <summary>
    /// Turns on the low-impact extras (power plan, interrupt moderation off), measures, and turns them back off when
    /// ping got worse than it was right after the profile changes.
    /// </summary>
    private async Task TryExtrasAsync(BoostState state, BoostPlan plan)
    {
        var turned = new List<TweakVM>();
        bool restarts = false;
        foreach (var id in BoostRules.TrialTweaks(plan.Tweaks, SystemInfo.HasBattery))
        {
            if (Hub.Find(id) is not { Available: true, IsOn: false } vm || vm.Tweak.Confirm) continue;
            SetStatus($"Trying {vm.Title}…");
            await Hub.Toggle(vm, true);
            if (!vm.IsOn) continue;
            turned.Add(vm);
            state.TweaksTried.Add(id);
            state.TweaksTurnedOn.Add(id);
            restarts |= vm.Warning != null;
        }
        if (turned.Count == 0 || state.After is not { } before) return;
        S.Save();
        SetStatus("Waiting for the connection to settle…");
        await TweaksTab.SettleAsync(restarts);
        SetStatus("Measuring ping with the extras on…");
        var after = await TweaksTab.MeasureAsync();
        var (verdict, summary) = TrialRules.Judge(before, after);
        state.TrialSummary = summary;
        if (BoostRules.KeepTrial(verdict))
        {
            state.After = after;
            return;
        }
        SetStatus("Ping got worse with the extras, turning them back off…");
        // One by one, not Hub.ApplyMany: that ends with a summary dialog in the middle of Boost.
        foreach (var vm in turned)
        {
            await Hub.Toggle(vm, false);
            if (!vm.IsOn) state.TweaksTurnedOn.Remove(vm.Tweak.Id);
        }
        await TweaksTab.SettleAsync(restarts);
    }

    /// <summary>
    /// Pings every region of each game (10 pings each, as the Regions tab) and keeps the best one. A failed test
    /// only skips that game: Boost's changes are already done.
    /// </summary>
    private async Task FindServersAsync(BoostState state, BoostPlan plan)
    {
        foreach (var game in plan.ServerGames)
        {
            try
            {
                SetStatus($"Finding the best server for {game.Name}…");
                var progress = new Progress<(int Done, int Total)>(p => SetStatus($"Finding the best server for {game.Name}: {p.Done} of {p.Total} regions…"));
                var (ranked, _) = await NetServices.RegionTester().RankGameAsync(NetServices.Regions, game, S.RegionsAllAreas, progress, CancellationToken.None);
                if (BoostRules.BestServer(game, ranked) is { } best) state.Servers.Add(best);
            }
            catch (Exception ex)
            {
                Log.Write($"Boost server test for {game.Name} failed: " + ex.Message);
            }
        }
    }

    private async Task PickDnsAsync(BoostState state)
    {
        if (Hub.Find("net.dns") is not { Available: true } dnsVm) return;
        if (dnsVm.IsOn)
        {
            state.DnsKept = S.DnsChoice?.Name;
            return;
        }
        var adapter = await Task.Run(NetServices.Adapters.Read);
        var servers = DnsBenchmark.Candidates(NetServices.Config, adapter.DnsV4, S.DnsCustom);
        bool v6 = adapter.HasIPv6 && adapter.GatewayV6 != null;
        var progress = new Progress<(int Done, string Name)>(p => SetStatus($"Testing DNS {p.Name} ({Math.Min(p.Done + 1, servers.Count)} of {servers.Count})…"));
        var ranked = await Task.Run(() => NetServices.DnsBenchmark().RunAsync(servers, NetServices.Config.DnsTestDomains, v6, progress, CancellationToken.None));
        state.DnsTested = ranked.Count;
        var current = ranked.FirstOrDefault(r => r.Server.IsCurrent);
        state.DnsKept = current?.Server.Name;
        if (BoostRules.PickDns(ranked) is not { } best) return;

        S.DnsChoice = new DnsChoice { Id = best.Server.Id, Name = best.Server.Name, V4 = best.Server.V4.ToList(), V6 = best.V6Works ? best.Server.V6.ToList() : [] };
        S.Save();
        SetStatus($"Switching DNS to {best.Server.Name}…");
        await Hub.Toggle(dnsVm, true);
        if (!dnsVm.IsOn)
        {
            S.DnsChoice = null;
            S.Save();
            return;
        }
        state.DnsSetTo = best.Server.Name;
        state.DnsKept = null;
        if (current is { Answered: true, Uncached.Answered: true } && best.Uncached.Answered)
            state.DnsGainMs = Math.Max(0, current.Uncached.Median - best.Uncached.Median);
    }

    private async Task UndoAsync()
    {
        if (_busy || S.Boost is not { } state) return;
        if (!Dialog.Ask("Undo Boost?", "Laggy puts back your DNS, turns off the settings Boost turned on, and sets the Bandwidth Guard and lag check back to how they were.", "Undo", danger: true))
            return;
        _busy = true;
        try
        {
            if (state.DnsSetTo != null && Hub.Find("net.dns") is { IsOn: true } dns)
            {
                await Hub.Toggle(dns, false);
                S.DnsChoice = null;
            }
            var vms = state.TweaksTurnedOn.Select(Hub.Find).OfType<TweakVM>().Where(v => v.IsOn).ToList();
            await Hub.ApplyMany(vms, false);
            if (state.GuardTurnedOn)
            {
                S.GuardEnabled = state.GuardWasEnabled;
                S.GuardLimitPercent = state.PreviousLimitPercent;
                NetServices.Guard.Apply();
            }
            if (state.LiveTurnedOn)
            {
                S.LiveEnabled = false;
                NetServices.Live.Apply();
            }
            S.Boost = null;
            S.Save();
            Log.Write("Network Boost undone");
        }
        finally
        {
            _busy = false;
            Show();
        }
    }
}
