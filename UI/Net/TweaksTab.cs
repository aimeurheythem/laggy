using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Laggy.Net;

namespace Laggy;

/// <summary>
/// Tweaks: the network-related Windows settings, each with an honest impact label, a switch, and a "measure" button
/// that pings before and after the change and says whether it helped.
/// </summary>
internal sealed class TweaksTab : NetTab
{
    private readonly StackPanel _profile = new();
    private readonly StackPanel _list = new();
    private readonly TextBlock _status = Ui.Sub("", new Thickness(0));
    private bool _busy;

    public override string Title => "Optimize";
    private static NetSettings S => NetSettings.Current;

    protected override FrameworkElement Build() => Ui.Stack(
        Ui.Heading("Game profile", true), _profile,
        Ui.Heading("Network tweaks"), _list,
        Ui.Note("High, Medium and Low say how much a tweak can do for online play. Placebo-risk means popular in tweak guides but rarely measurable; try it with Measure and keep it only if the numbers improve. Every change is backed up first and can be undone here, on the Backup & Restore page, or with Undo everything."));

    public override void Shown()
    {
        Hub.Changed -= OnHubChanged;
        Hub.Changed += OnHubChanged;
        BuildList();
        _ = Hub.RefreshAsync();
    }

    public override void Hidden() => Hub.Changed -= OnHubChanged;

    private void OnHubChanged() => _list.Dispatcher.BeginInvoke(() => { if (!_busy) BuildList(); });

    private void BuildList()
    {
        BuildProfile();
        var trials = TweakTrials.Latest();
        var rows = new List<UIElement>();
        if (TweakEngine.ReadOnly)
            rows.Add(NetUi.Status(NetUi.GlyphInfo, Theme.Sub, "Look only", "Laggy isn't running as administrator, so these switches can't change Windows settings. Each tweak needs administrator rights because it changes a system-wide setting."));
        foreach (var def in NetTweaks.All)
        {
            if (Hub.Find(def.Id) is not { } vm) continue;
            rows.Add(Row(def, vm, trials.GetValueOrDefault(def.Id)));
        }
        (_status.Parent as Panel)?.Children.Remove(_status);
        if (_status.Text.Length > 0) rows.Add(Ui.Row(_status, null, NetUi.GlyphInfo));
        _list.Children.Clear();
        _list.Children.Add(Ui.Group(rows));
    }

    // ---------------------------------------------------------------- game profile

    private static string ProfileGameId =>
        S.ProfileGame is { } g && (g == Profiles.Generic || NetServices.Config.Game(g) != null) ? g
        : NetServices.Games.Find()?.Id ?? NetServices.Config.Games.FirstOrDefault()?.Id ?? Profiles.Generic;

    private static ProfilePlan CurrentPlan() => Profiles.Plan(NetServices.Config, ProfileGameId,
        id => Hub.Find(id) is { Reason: null },
        id => Hub.Find(id) is { IsOn: true },
        S.GuardEnabled, S.GuardLimitPercent);

    private void BuildProfile()
    {
        var gameId = ProfileGameId;
        var plan = CurrentPlan();
        var options = NetServices.Config.Games.Select(g => (g.Id switch { "cs2" => "CS2", "fc27" => "FC 27", _ => g.Name }, g.Id))
            .Append(("Any game", Profiles.Generic));
        var picker = Ui.Segmented(options, gameId, id =>
        {
            S.ProfileGame = id;
            S.Save();
            BuildProfile();
        });

        var what = new List<string>();
        if (plan.TurnOn.Count > 0) what.Add("Turns on: " + string.Join(", ", plan.TurnOn.Select(TitleOf)) + ".");
        if (plan.AlreadyOn.Count > 0) what.Add("Already on: " + string.Join(", ", plan.AlreadyOn.Select(TitleOf)) + ".");
        what.Add(plan.Profile.Guard
            ? $"Bandwidth Guard: on during matches, other apps share {plan.LimitPercent}% of your upload" + (S.GuardEnabled && S.GuardLimitPercent == plan.LimitPercent ? " (already set)." : ".")
            : "Bandwidth Guard: left as it is.");
        if (plan.Profile.Guard && GuardCheckResult.Load() is not { Mode: not GuardMode.Unknown })
            what.Add("The Guard needs one Guard check first (Bandwidth Guard tab, about 40 seconds).");
        if (plan.Missing.Count > 0) what.Add("Not available on this PC: " + string.Join(", ", plan.Missing) + ".");

        var applied = S.Profile;
        var go = Ui.Btn(plan.NothingToDo ? "Already optimized" : $"Optimize for {plan.GameName}", () => _ = OptimizeAsync(), "BtnPrimary");
        go.IsEnabled = !plan.NothingToDo && !TweakEngine.ReadOnly && !_busy;
        var buttons = new List<UIElement>();
        if (applied != null)
        {
            var undo = Ui.Btn("Undo profile", () => _ = UndoProfileAsync());
            undo.IsEnabled = !TweakEngine.ReadOnly && !_busy;
            buttons.Add(undo);
        }
        buttons.Add(go);

        var rows = new List<UIElement>
        {
            Ui.Row("Game", "Each game has its own profile in network-config.json: which tweaks, and how much upload other apps may use.", picker, "\uE7FC"),
            Ui.Row(Ui.Stack(Ui.Title("What it does"), Ui.Sub(string.Join("\n", what))), Ui.Line(buttons.ToArray()), "\uE9F5"),
        };
        if (plan.Profile.Tip != null) rows.Add(Ui.Row("Tip", plan.Profile.Tip, null, NetUi.GlyphInfo));
        if (applied != null)
            rows.Add(Ui.Row($"Profile applied: {(applied.Game == Profiles.Generic ? "any game" : NetServices.Config.Game(applied.Game)?.Name ?? applied.Game)}",
                $"{applied.AppliedAt:ddd d MMM, HH:mm}. Undo profile turns off the {applied.TweaksTurnedOn.Count} tweak(s) it turned on and puts the Guard back as it was.", null, NetUi.GlyphOk));
        if (TweakTrials.Latest().GetValueOrDefault("profile." + gameId) is { } t)
            rows.Add(Ui.Row(TrialView(new NetTweakDef("profile." + gameId, NetImpact.Low, ""), null, t), null, "\uE9D2"));
        _profile.Children.Clear();
        _profile.Children.Add(Ui.Group(rows));
    }

    internal static string TitleOf(string id) => Hub.Find(id)?.Title ?? id;

    /// <summary>Measure, turn on the profile's tweaks and the Guard, measure again, and remember what changed.</summary>
    private async Task OptimizeAsync()
    {
        if (_busy) return;
        var gameId = ProfileGameId;
        var plan = CurrentPlan();
        if (plan.NothingToDo) return;
        if (NetServices.Games.Find() is { } running)
        {
            Dialog.Info("Close the game first", $"{running.Name} is running. Laggy measures before and after, and some tweaks drop the connection for a few seconds.");
            return;
        }
        var list = string.Join("\n", plan.TurnOn.Select(id => "\u2022  " + TitleOf(id)));
        if (!Dialog.Ask($"Optimize for {plan.GameName}?",
                (plan.TurnOn.Count > 0 ? $"Laggy will turn on:\n\n{list}\n\n" : "") +
                (plan.EnableGuard ? $"Bandwidth Guard turns on, with other apps sharing {plan.LimitPercent}% of your upload during matches.\n\n" : "") +
                "Ping is measured before and after (about 15 seconds in total). Everything is backed up first; Undo profile puts it back.",
                "Optimize"))
            return;

        _busy = true;
        var state = new ProfileState { Game = gameId, AppliedAt = DateTime.Now, GuardWasEnabled = S.GuardEnabled, PreviousLimitPercent = S.GuardLimitPercent };
        var trial = new TweakTrial { Id = "profile." + gameId, At = DateTime.Now, TurnedOn = true };
        try
        {
            SetStatus("Measuring before the changes\u2026");
            trial.Before = await MeasureAsync();
            await Hub.SafetyNet();
            bool restarts = false;
            foreach (var id in plan.TurnOn)
            {
                if (Hub.Find(id) is not { } vm) continue;
                SetStatus($"Turning on {vm.Title}\u2026");
                await Hub.Toggle(vm, true);
                if (vm.IsOn) state.TweaksTurnedOn.Add(id);
                restarts |= vm.Tweak.Warning != null;
            }
            if (plan.EnableGuard)
            {
                S.GuardEnabled = true;
                S.GuardLimitPercent = plan.LimitPercent;
                NetServices.Guard.Apply();
            }
            S.Profile = state;
            S.Save();
            Log.Write($"Profile {gameId} applied: {state.TweaksTurnedOn.Count} tweak(s) on" + (plan.EnableGuard ? $", Guard on at {plan.LimitPercent}%" : ""));
            SetStatus("Waiting for the connection to settle\u2026");
            await SettleAsync(restarts);
            SetStatus("Measuring after the changes\u2026");
            trial.After = await MeasureAsync();
            (trial.Verdict, trial.Summary) = TrialRules.Judge(trial.Before, trial.After);
            if (plan.EnableGuard) trial.Summary += " The Guard only acts during a match, so it isn't part of this measurement.";
            await Task.Run(() => TweakTrials.Add(trial));
            SetStatus("");
        }
        catch (Exception ex)
        {
            Log.Write("Profile failed: " + ex);
            SetStatus("Optimizing failed: " + ex.Message);
        }
        finally
        {
            _busy = false;
            BuildList();
        }
    }

    private async Task UndoProfileAsync()
    {
        if (_busy || S.Profile is not { } state) return;
        if (!Dialog.Ask("Undo profile?", $"Laggy turns off the {state.TweaksTurnedOn.Count} tweak(s) the profile turned on and puts Bandwidth Guard back as it was. Tweaks that were already on stay on.", "Undo profile", danger: true))
            return;
        _busy = true;
        try
        {
            var vms = state.TweaksTurnedOn.Select(Hub.Find).OfType<TweakVM>().Where(v => v.IsOn).ToList();
            await Hub.ApplyMany(vms, false);
            S.GuardEnabled = state.GuardWasEnabled;
            S.GuardLimitPercent = state.PreviousLimitPercent;
            S.Profile = null;
            S.Save();
            NetServices.Guard.Apply();
            Log.Write($"Profile {state.Game} undone");
        }
        finally
        {
            _busy = false;
            BuildList();
        }
    }

    // ---------------------------------------------------------------- tweaks

    private UIElement Row(NetTweakDef def, TweakVM vm, TweakTrial? trial)
    {
        var text = new StackPanel();
        text.Children.Add(Ui.Title(vm.Title));
        text.Children.Add(Ui.Sub(def.Why));
        if (vm.Tweak.Warning != null) text.Children.Add(Ui.Sub(vm.Tweak.Warning, new Thickness(0, 4, 0, 0)));
        if (vm.Reason != null) text.Children.Add(Ui.Sub("Not available: " + vm.Reason, new Thickness(0, 4, 0, 0)));
        if (vm.Status is { Length: > 0 } st) text.Children.Add(Ui.Txt(st, 12.5, vm.StatusBrush as Brush ?? Theme.Sub, margin: new Thickness(0, 4, 0, 0)));
        if (trial != null) text.Children.Add(TrialView(def, vm, trial));

        var toggle = Ui.Switch(vm.IsOn, on => _ = ToggleAsync(vm, on));
        toggle.IsEnabled = vm.CanToggle && !TweakEngine.ReadOnly && !_busy;
        var measure = Ui.Btn(vm.IsOn ? "Measure turning off" : "Measure", () => _ = TrialAsync(def, vm, !vm.IsOn));
        measure.IsEnabled = toggle.IsEnabled;
        measure.ToolTip = "Pings for about 5 seconds, makes the change, pings again, and compares.";

        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var state = Ui.Line(ImpactTag(def.Impact), Ui.LabeledSwitch(toggle));
        state.HorizontalAlignment = HorizontalAlignment.Right;
        right.Children.Add(state);
        var m = Ui.Line(measure);
        m.HorizontalAlignment = HorizontalAlignment.Right;
        m.Margin = new Thickness(0, 8, 0, 0);
        right.Children.Add(m);
        return Ui.Row(text, right, "\uE713");
    }

    private static Border ImpactTag(NetImpact i)
    {
        var (fg, bg) = i switch
        {
            NetImpact.High => (Theme.Good, Theme.GoodSoft),
            NetImpact.Medium => (Theme.Accent, Theme.AccentSoft),
            NetImpact.Low => (Theme.Sub, Theme.Control),
            _ => (Theme.Caution, Theme.Control),
        };
        var tag = Ui.Tag(NetTweaks.Label(i), fg, bg);
        tag.VerticalAlignment = VerticalAlignment.Center;
        tag.Margin = new Thickness(0, 0, 12, 0);
        return tag;
    }

    private UIElement TrialView(NetTweakDef def, TweakVM? vm, TweakTrial t)
    {
        var (word, brush) = t.Verdict switch
        {
            TrialVerdict.Better => ("Better", Theme.Good),
            TrialVerdict.Worse => ("Worse", Theme.Critical),
            TrialVerdict.Mixed => ("Mixed", Theme.Caution),
            TrialVerdict.Same => ("No measurable difference", Theme.Sub),
            _ => ("Not measured", Theme.Dim),
        };
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(Ui.Txt(vm == null ? $"Measured {t.At:d MMM, HH:mm}, before and after optimizing: {word}" : $"Measured {t.At:d MMM, HH:mm}, turning it {(t.TurnedOn ? "on" : "off")}: {word}", 12.5, brush));
        panel.Children.Add(Ui.Sub(t.Summary));
        // Worse after turning it on, and still on: recommend undoing. Worse after turning it off, and still off: recommend turning it back on.
        if (vm != null && t.Verdict == TrialVerdict.Worse && vm.IsOn == t.TurnedOn)
        {
            var fix = Ui.Btn(t.TurnedOn ? "Undo it" : "Turn it back on", () => _ = ToggleAsync(vm, !t.TurnedOn));
            fix.HorizontalAlignment = HorizontalAlignment.Left;
            fix.Margin = new Thickness(0, 6, 0, 0);
            fix.IsEnabled = !TweakEngine.ReadOnly && !_busy;
            panel.Children.Add(Ui.Sub(t.TurnedOn ? "Ping got worse with this on. Laggy recommends undoing it." : "Ping got worse with this off. Laggy recommends turning it back on.", new Thickness(0, 4, 0, 0)));
            panel.Children.Add(fix);
        }
        else if (vm == null && t.Verdict == TrialVerdict.Worse && S.Profile != null)
            panel.Children.Add(Ui.Sub("Ping got worse after optimizing. Laggy recommends Undo profile, then trying the tweaks one at a time with Measure.", new Thickness(0, 4, 0, 0)));
        else if (vm != null && t.Verdict == TrialVerdict.Same && def.Impact == NetImpact.PlaceboRisk && vm.IsOn)
            panel.Children.Add(Ui.Sub("No difference on your connection. You can leave it on or undo it; neither changes your ping.", new Thickness(0, 4, 0, 0)));
        return panel;
    }

    private async Task ToggleAsync(TweakVM vm, bool on)
    {
        if (_busy) return;
        _busy = true;
        try { await Hub.Toggle(vm, on); }
        finally
        {
            _busy = false;
            BuildList();
        }
    }

    /// <summary>Measure (5 s of pings), change, wait for the link to settle, measure again, judge, save.</summary>
    private async Task TrialAsync(NetTweakDef def, TweakVM vm, bool on)
    {
        if (_busy) return;
        if (NetServices.Games.Find() is { } game)
        {
            Dialog.Info("Close the game first", $"{game.Name} is running. A fair before-and-after needs a quiet line, and some tweaks drop the connection for a few seconds.");
            return;
        }
        _busy = true;
        var trial = new TweakTrial { Id = def.Id, At = DateTime.Now, TurnedOn = on };
        try
        {
            SetStatus($"{vm.Title}: measuring before the change…");
            trial.Before = await MeasureAsync();
            SetStatus($"{vm.Title}: {(on ? "turning on" : "turning off")}…");
            await Hub.Toggle(vm, on);
            if (vm.IsOn != on)
            {
                SetStatus($"{vm.Title}: the change didn't go through, so nothing was measured.");
                return;
            }
            SetStatus($"{vm.Title}: waiting for the connection to settle…");
            await SettleAsync(vm.Tweak.Warning != null);
            SetStatus($"{vm.Title}: measuring after the change…");
            trial.After = await MeasureAsync();
            (trial.Verdict, trial.Summary) = TrialRules.Judge(trial.Before, trial.After);
            await Task.Run(() => TweakTrials.Add(trial));
            Log.Write($"Tweak trial {def.Id} ({(on ? "on" : "off")}): {trial.Verdict}. {trial.Summary}");
            SetStatus("");
        }
        catch (Exception ex)
        {
            Log.Write("Tweak trial failed: " + ex);
            SetStatus("The measurement failed: " + ex.Message);
        }
        finally
        {
            _busy = false;
            BuildList();
        }
    }

    private void SetStatus(string text)
    {
        _status.Text = text;
        BuildList();
    }

    /// <summary>20 pings each to the router and the internet target, 250 ms apart, at the same time (about 5 seconds).</summary>
    internal static async Task<LatencySample> MeasureAsync()
    {
        var adapter = NetServices.Adapters.Read();
        var cfg = NetServices.Config;
        var router = adapter.GatewayV4 is { } gw && IPAddress.TryParse(gw, out var g) ? g : null;
        var far = await Pinger.ResolveAsync(cfg.RouteTarget);
        var p = NetServices.Pinger;
        var r = router == null ? Task.FromResult(PingStats.None) : p.SeriesAsync(router, TrialRules.Pings, 250, 80, CancellationToken.None);
        var i = far == null ? Task.FromResult(PingStats.None) : p.SeriesAsync(far, TrialRules.Pings, 250, 443, CancellationToken.None);
        return new LatencySample(await r, await i);
    }

    /// <summary>Adapter changes restart the link: wait until the router answers again (up to 30 s), then 3 more seconds.</summary>
    internal static async Task SettleAsync(bool linkRestarts)
    {
        if (!linkRestarts)
        {
            await Task.Delay(2000);
            return;
        }
        await Task.Delay(3000);
        var until = DateTime.Now.AddSeconds(30);
        while (DateTime.Now < until)
        {
            var a = NetServices.Adapters.Read();
            if (a.Connected && a.GatewayV4 is { } gw && IPAddress.TryParse(gw, out var ip) && await Task.Run(() => NetServices.Pinger.Icmp(ip, 800)) != null) break;
            await Task.Delay(1000);
        }
        await Task.Delay(3000);
    }
}
