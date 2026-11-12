using System.Windows;
using System.Windows.Controls;
using Laggy.Net;

namespace Laggy;

/// <summary>
/// The front of the Network Optimizer: one Boost button that checks the connection, picks the fastest DNS, turns on
/// the network settings your games' profiles ask for, the Bandwidth Guard and the in-match lag check, then measures
/// again. Only safe, reversible changes; one Undo puts back exactly what it changed.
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
            _summary.Text = "Boost tests your connection, picks the fastest DNS and sets Windows up for online games. About a minute; Undo puts everything back.";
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

        var titles = state.TweaksTurnedOn.Select(id => Hub.Find(id)?.Title ?? id).ToList();
        rows.Add(titles.Count > 0
            ? NetUi.Status(NetUi.GlyphOk, Theme.Good, $"{NetUi.Plural(titles.Count, "Windows network setting")} turned on", string.Join(", ", titles))
            : NetUi.Status(NetUi.GlyphOk, Theme.Sub, "Windows network settings already set", null));

        if (S.GuardEnabled)
            rows.Add(NetUi.Status(NetUi.GlyphOk, state.GuardTurnedOn ? Theme.Good : Theme.Sub, "Bandwidth Guard: on during matches",
                $"Other apps share {S.GuardLimitPercent}% of your upload while you play, so the game keeps a clean line."));
        if (S.LiveEnabled)
            rows.Add(NetUi.Status(NetUi.GlyphOk, state.LiveTurnedOn ? Theme.Good : Theme.Sub, "Lag check during matches: on",
                "When your ping jumps, a line under the FPS counter says whose side the lag is on."));

        if (state.Before is { } b && state.After is { } a && b.Internet.Answered && a.Internet.Answered)
            rows.Add(Ui.Row($"Ping {NetUi.Ms(b.Internet.Median)} before, {NetUi.Ms(a.Internet.Median)} after",
                $"Jitter {NetUi.Ms(b.Internet.Jitter)} before, {NetUi.Ms(a.Internet.Jitter)} after. Measured to {NetServices.Config.RouteTarget}.", null, null));

        string games = state.Games.Count > 0 ? string.Join(", ", state.Games) : "Online games";
        rows.Add(NetUi.Status(NetUi.GlyphInfo, Theme.Sub, "About lag from other players",
            $"{games} pick their own match server. When the other player has a bad connection, the lag is on their side and no app can fix it. Laggy keeps your side clean and tells you when it happens."));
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

            // 5. Measure again.
            SetStatus("Waiting for the connection to settle…");
            await TweaksTab.SettleAsync(restarts);
            SetStatus("Measuring ping after changes…");
            state.After = await TweaksTab.MeasureAsync();
            S.Save();
            Log.Write($"Network Boost: grade {state.Grade}, DNS {state.DnsSetTo ?? "kept"}, {state.TweaksTurnedOn.Count} tweak(s), Guard {(state.GuardTurnedOn ? "on" : "unchanged")}, live check {(state.LiveTurnedOn ? "on" : "unchanged")}");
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
