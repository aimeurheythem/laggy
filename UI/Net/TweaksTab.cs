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
    private readonly StackPanel _list = new();
    private readonly TextBlock _status = Ui.Sub("", new Thickness(0));
    private bool _busy;

    public override string Title => "Tweaks";

    protected override FrameworkElement Build() => Ui.Stack(
        Ui.Heading("Network tweaks", true), _list,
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
        right.Children.Add(Ui.Line(ImpactTag(def.Impact), Ui.LabeledSwitch(toggle)));
        var m = Ui.Line(measure);
        m.HorizontalAlignment = HorizontalAlignment.Right;
        m.Margin = new Thickness(0, 8, 0, 0);
        right.Children.Add(m);
        return Ui.Row(text, right, null);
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

    private UIElement TrialView(NetTweakDef def, TweakVM vm, TweakTrial t)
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
        panel.Children.Add(Ui.Txt($"Measured {t.At:d MMM, HH:mm}, turning it {(t.TurnedOn ? "on" : "off")}: {word}", 12.5, brush));
        panel.Children.Add(Ui.Sub(t.Summary));
        // Worse after turning it on, and still on: recommend undoing. Worse after turning it off, and still off: recommend turning it back on.
        if (t.Verdict == TrialVerdict.Worse && vm.IsOn == t.TurnedOn)
        {
            var fix = Ui.Btn(t.TurnedOn ? "Undo it" : "Turn it back on", () => _ = ToggleAsync(vm, !t.TurnedOn));
            fix.HorizontalAlignment = HorizontalAlignment.Left;
            fix.Margin = new Thickness(0, 6, 0, 0);
            fix.IsEnabled = !TweakEngine.ReadOnly && !_busy;
            panel.Children.Add(Ui.Sub(t.TurnedOn ? "Ping got worse with this on. Laggy recommends undoing it." : "Ping got worse with this off. Laggy recommends turning it back on.", new Thickness(0, 4, 0, 0)));
            panel.Children.Add(fix);
        }
        else if (t.Verdict == TrialVerdict.Same && def.Impact == NetImpact.PlaceboRisk && vm.IsOn)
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
    private static async Task<LatencySample> MeasureAsync()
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
    private static async Task SettleAsync(bool linkRestarts)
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
