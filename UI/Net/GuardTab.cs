using System.Windows;
using System.Windows.Controls;
using Laggy.Net;

namespace Laggy;

/// <summary>Bandwidth Guard: settings, the live list during a match, the Guard check (with its proof), never-limit list and tips.</summary>
internal sealed class GuardTab : NetTab
{
    private static readonly int[] Percents = [50, 60, 70, 75, 80, 90];
    private static readonly double[] LiveCols = [0, 110, 110, 150];

    private readonly StackPanel _settings = new();
    private readonly StackPanel _live = new();
    private readonly StackPanel _check = new();
    private readonly StackPanel _never = new();
    private readonly TextBlock _checkStatus = Ui.Sub("");
    private CancellationTokenSource? _checkRun;

    public override string Title => "Bandwidth Guard";
    private static NetSettings S => NetSettings.Current;
    private static GuardService Guard => NetServices.Guard;

    protected override FrameworkElement Build() => Ui.Stack(
        Ui.Heading("Bandwidth Guard", true), _settings,
        Ui.Note("Needs administrator rights: only administrators can create Windows QoS policies and read per-app traffic (event tracing). " +
                "The policies are named Laggy_Guard_..., kept only until Windows restarts, removed when the game closes, on the next launch if Laggy was closed during a match, " +
                "and by Undo everything on Backup & Restore. The game's own packets are never touched or delayed."),
        Ui.Heading("Live"), _live,
        Ui.Heading("Guard check and proof"), _check,
        Ui.Heading("Never limit"), _never,
        Ui.Heading("Other devices on your network"), Tips());

    public override void Shown()
    {
        Guard.Changed += OnChanged;
        BuildSettings();
        BuildLive();
        BuildCheck(GuardCheckResult.Load());
        BuildNever();
    }

    public override void Hidden() => Guard.Changed -= OnChanged;

    private void OnChanged() => _live.Dispatcher.BeginInvoke(BuildLive);

    // ---------------------------------------------------------------- settings

    private void BuildSettings()
    {
        var upload = GuardService.MeasuredUpload(NetServices.Snapshots);
        var limit = upload is { } up ? GuardPlan.LimitBps(up, S.GuardLimitPercent) / 1e6 : (double?)null;
        var desc = upload is { } u
            ? $"When a game starts, every other app shares {limit:0.#} Mbps of upload ({S.GuardLimitPercent}% of your measured {u:0.#} Mbps). The game and your never-limit apps keep full speed. Everything goes back when the game closes."
            : "When a game starts, every other app shares part of your upload, so a backup or upload can't fill the line and lag the match. Run a Full check on the Diagnose tab first so Laggy knows your upload speed.";
        var toggle = Ui.Switch(S.GuardEnabled, on => _ = SetEnabledAsync(on));
        if (TweakEngine.ReadOnly) toggle.IsEnabled = false;

        var percent = Ui.Segmented(Percents.Select(p => ($"{p}%", p)), Percents.Contains(S.GuardLimitPercent) ? S.GuardLimitPercent : 75, p =>
        {
            S.GuardLimitPercent = p;
            S.Save();
            BuildSettings();
        });

        _settings.Children.Clear();
        _settings.Children.Add(Ui.Group(
            Ui.Row("Limit other apps while I play", desc, Ui.LabeledSwitch(toggle), ""),
            Ui.Row("Share of upload for other apps", "75% leaves room for the game's own traffic while keeping uploads usable. Lower is safer for ping, higher keeps uploads faster. Takes effect at the next match.", percent, "\uE898"),
            Ui.Row("Pause OneDrive during matches", "Stopped with OneDrive's own exit switch and started again when the game closes.",
                Ui.LabeledSwitch(Ui.Switch(S.GuardPauseOneDrive, on => { S.GuardPauseOneDrive = on; S.Save(); })), "\uE753"),
            Ui.Row("Cap Windows Update downloads", $"Delivery Optimization may use at most {Hogs.DoCapPercent}% of your bandwidth during the match (its official policy), then the old values come back.",
                Ui.LabeledSwitch(Ui.Switch(S.GuardCapWindowsUpdate, on => { S.GuardCapWindowsUpdate = on; S.Save(); })), "\uE896")));
        if (TweakEngine.ReadOnly)
            _settings.Children.Add(Ui.Note("Laggy is running without administrator rights, so Bandwidth Guard is unavailable. Start Laggy normally (it asks for administrator rights)."));
    }

    private async Task SetEnabledAsync(bool on)
    {
        if (on)
        {
            await Hub.SafetyNet();
            if (GuardCheckResult.Load() is not { Mode: not GuardMode.Unknown })
                Dialog.Info("Run the Guard check once",
                    "The Guard is on, but Laggy hasn't tested yet how Windows limits upload on this PC. Run the Guard check below once, with no game open (about 40 seconds).");
        }
        S.GuardEnabled = on;
        S.Save();
        Guard.Apply();
        Log.Write("Bandwidth Guard " + (on ? "enabled" : "disabled"));
        BuildLive();
    }

    // ---------------------------------------------------------------- live

    private void BuildLive()
    {
        var st = Guard.Status;
        _live.Children.Clear();
        var rows = new List<UIElement>();
        if (!S.GuardEnabled)
            rows.Add(Ui.Row("Off", "Turn the Guard on above. It then waits in the background (Laggy stays in the tray) and starts by itself when a game opens.", null, NetUi.GlyphInfo));
        else if (st.Error != null)
            rows.Add(NetUi.Status(NetUi.GlyphWarn, Theme.Caution, st.Game != null ? $"{st.Game.Name} is running, but the Guard couldn't start" : "Bandwidth Guard", st.Error));
        else if (!st.Active)
            rows.Add(Ui.Row("Waiting for a game", "Checks every 3 seconds for the games in the config and in My Games. Nothing is limited until one starts.", null, ""));
        else
        {
            rows.Add(NetUi.Status(NetUi.GlyphOk, Theme.Good, $"On for {st.Game?.Name}",
                $"Other apps are limited to {st.LimitMbps:0.#} Mbps of upload" + (st.Mode == GuardMode.PerApp ? " each, as soon as they start uploading." : " in total.")));
            if (st.Apps.Count == 0)
                rows.Add(Ui.Row("No traffic yet", "Apps that send or receive data appear here with their live speed.", null, NetUi.GlyphInfo));
            else
            {
                rows.Add(NetUi.TableRow([NetUi.Head("App", false), NetUi.Head("Upload"), NetUi.Head("Download"), NetUi.Head("Status")], LiveCols, true));
                foreach (var a in st.Apps)
                {
                    var (label, brush) = a.State switch
                    {
                        GuardAppState.Game => ("Game, full speed", Theme.Good),
                        GuardAppState.NeverLimit => ("Never limited", Theme.Sub),
                        GuardAppState.Limited => ("Limited", Theme.Caution),
                        _ => ("Watched", Theme.Dim),
                    };
                    rows.Add(NetUi.TableRow([NetUi.Name(a.Exe, null), NetUi.Num(NetUi.Mbps(a.UpMbps)), NetUi.Num(NetUi.Mbps(a.DownMbps)), NetUi.Num(label, brush, 13)], LiveCols));
                }
            }
        }
        foreach (var w in st.Warnings) rows.Add(NetUi.Status(NetUi.GlyphWarn, Theme.Caution, "Download running", w));
        _live.Children.Add(Ui.Group(rows));
    }

    // ---------------------------------------------------------------- check and proof

    private void BuildCheck(GuardCheckResult? r)
    {
        _check.Children.Clear();
        var run = Ui.Btn(_checkRun == null ? "Run Guard check" : "Cancel", () =>
        {
            if (_checkRun != null) _checkRun.Cancel();
            else _ = RunCheckAsync();
        }, _checkRun == null ? "BtnPrimary" : "Btn");
        if (TweakEngine.ReadOnly) run.IsEnabled = false;
        if (_checkRun == null)
            _checkStatus.Text = r == null
                ? "About 40 seconds, no game open. Uploads test data with and without a limit and measures the real upload speed and ping, so you see what the Guard does on your line."
                : $"Last run {r.Taken:ddd d MMM, HH:mm}." + (r.Error != null ? " " + r.Error : "");
        _checkStatus.Foreground = r?.Error != null && _checkRun == null ? Theme.Critical : Theme.Sub;
        (_checkStatus.Parent as Panel)?.Children.Remove(_checkStatus); // kept across rebuilds
        var rows = new List<UIElement> { Ui.Row(Ui.Stack(Ui.Title("Guard check"), _checkStatus), run, "") };

        if (r is { FreeMbps: > 0 })
        {
            var cols = new double[] { 0, 120, 110, 80 };
            rows.Add(NetUi.TableRow([NetUi.Head("While uploading", false), NetUi.Head("Upload speed"), NetUi.Head("95% under"), NetUi.Head("Lost")], cols, true));
            rows.Add(NetUi.TableRow([NetUi.Name("Idle (nothing uploading)", null), NetUi.Num(""), NetUi.Num(NetUi.Ms(r.PingIdle.P95)), NetUi.Num(NetUi.Pct(r.PingIdle.LossPercent), NetUi.LossBrush(r.PingIdle.LossPercent))], cols));
            rows.Add(NetUi.TableRow([NetUi.Name("Guard off", null), NetUi.Num(NetUi.Mbps(r.FreeMbps)), NetUi.Num(NetUi.Ms(r.PingFree.P95)), NetUi.Num(NetUi.Pct(r.PingFree.LossPercent), NetUi.LossBrush(r.PingFree.LossPercent))], cols));
            if (r.CappedMbps > 0)
                rows.Add(NetUi.TableRow([NetUi.Name("Guard on", $"limit {r.LimitMbps:0.#} Mbps"), NetUi.Num(NetUi.Mbps(r.CappedMbps)), NetUi.Num(NetUi.Ms(r.PingCapped.P95)), NetUi.Num(NetUi.Pct(r.PingCapped.LossPercent), NetUi.LossBrush(r.PingCapped.LossPercent))], cols));
            rows.Add(Verdict(r));
        }
        _check.Children.Add(Ui.Group(rows));
        if (r is { FreeMbps: > 0 })
            _check.Children.Add(Ui.Note("Ping goes to the far test server (8.8.8.8) every 200 ms while 4 uploads run. A difference counts only when it is bigger than 1 ms and 5% (or 1 point for lost pings)."));
    }

    private static Border Verdict(GuardCheckResult r)
    {
        if (!r.CapWorks)
            return NetUi.Status(NetUi.GlyphWarn, Theme.Critical, "Windows didn't limit the upload", r.Error ?? "Bandwidth Guard can't work on this PC.");
        var mode = r.Mode == GuardMode.CatchAll
            ? "The limit works, and an app with its own policy escapes it. The Guard uses one limit for all apps, with the game and never-limit apps exempt."
            : "The limit works, but an app policy didn't escape a limit for all apps. The Guard limits each uploading app by name instead.";
        bool lossBetter = r.PingFree.LossPercent - r.PingCapped.LossPercent >= 1;
        bool p95Better = SnapshotCompare.Meaningful(r.PingFree.P95, r.PingCapped.P95) && r.PingCapped.P95 < r.PingFree.P95;
        bool worse = (SnapshotCompare.Meaningful(r.PingFree.P95, r.PingCapped.P95) && r.PingCapped.P95 > r.PingFree.P95) || r.PingCapped.LossPercent - r.PingFree.LossPercent >= 1;
        if (lossBetter || p95Better)
            return NetUi.Status(NetUi.GlyphOk, Theme.Good, "The Guard helps on your line",
                $"With the limit, {(p95Better ? $"95% of pings stayed under {NetUi.Ms(r.PingCapped.P95)} instead of {NetUi.Ms(r.PingFree.P95)}" : "")}{(p95Better && lossBetter ? " and " : "")}{(lossBetter ? $"{NetUi.Pct(r.PingCapped.LossPercent)} of pings were lost instead of {NetUi.Pct(r.PingFree.LossPercent)}" : "")}. {mode}");
        return NetUi.Status(NetUi.GlyphInfo, Theme.Sub, worse ? "The limit made ping worse in this test" : "No difference in ping on your line right now",
            (worse ? "Try a lower share, or leave the Guard off if this repeats. " : "Your line handles a full upload well at the moment; the Guard still protects you from uploads bigger than this test. ") + mode);
    }

    private async Task RunCheckAsync()
    {
        _checkRun = new CancellationTokenSource();
        BuildCheck(null);
        var progress = new Progress<string>(s => _checkStatus.Text = s + "…");
        try
        {
            await Hub.SafetyNet();
            var result = await Task.Run(() => NetServices.GuardCheck().RunAsync(S.GuardLimitPercent, () => NetServices.Games.Find()?.Name, progress, _checkRun.Token));
            _checkRun.Dispose();
            _checkRun = null;
            BuildCheck(result);
            BuildSettings();
        }
        catch (Exception ex)
        {
            Log.Write("Guard check failed: " + ex);
            _checkRun?.Dispose();
            _checkRun = null;
            BuildCheck(new GuardCheckResult { Taken = DateTime.Now, Error = "The check failed: " + ex.Message });
        }
    }

    // ---------------------------------------------------------------- never limit

    private void BuildNever()
    {
        _never.Children.Clear();
        var defaults = NetServices.Config.NeverLimit.ToDictionary(n => n.Exe, n => n.Why, StringComparer.OrdinalIgnoreCase);
        var rows = new List<UIElement>
        {
            Ui.Row("The game you're playing", "Always at full speed, never limited.", Ui.Txt("Always", 14, Theme.Sub), ""),
        };
        foreach (var exe in Guard.NeverLimit().OrderBy(e => e, StringComparer.OrdinalIgnoreCase))
        {
            var e = exe;
            rows.Add(Ui.Row(exe, defaults.TryGetValue(exe, out var why) ? why + " (default)" : "Added by you",
                Ui.Btn("Remove", () => Remove(e), "BtnSubtle"), "\uECAA"));
        }
        rows.Add(Ui.Row("Add an app", "Pick its .exe. Use this for voice chat, streaming or anything that must keep full upload during a match.", Ui.Btn("Add app", Add), "\uE710"));
        _never.Children.Add(Ui.Group(rows));
        _never.Children.Add(Ui.Note("If one of these apps uploads heavily during a match, Laggy shows a notification but never limits it."));
    }

    private void Remove(string exe)
    {
        if (S.NeverLimitAdded.RemoveAll(e => e.Equals(exe, StringComparison.OrdinalIgnoreCase)) == 0)
            S.NeverLimitRemoved.Add(exe);
        S.Save();
        BuildNever();
    }

    private void Add()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "App that must never be limited" };
        if (dialog.ShowDialog() != true) return;
        var exe = Path.GetFileName(dialog.FileName);
        S.NeverLimitRemoved.RemoveAll(e => e.Equals(exe, StringComparison.OrdinalIgnoreCase));
        if (!Guard.NeverLimit().Contains(exe, StringComparer.OrdinalIgnoreCase)) S.NeverLimitAdded.Add(exe);
        S.Save();
        Log.Write("Never-limit list: added " + exe);
        BuildNever();
    }

    // ---------------------------------------------------------------- tips

    private static UIElement Tips() => Ui.Stack(Ui.Group(
        Ui.Row("Phones, consoles and TVs share the same line", "Laggy can only limit this PC. Photo backups on phones, console and TV updates, and video calls on other devices upload too. Pause them before a match, or schedule them for the night.", null, ""),
        Ui.Row("Turn on QoS or Smart Queue in your router if it has one", "A router setting called SQM, Smart Queue or Bandwidth control, set to about 90% of your measured upload and download, fixes bufferbloat for every device at once. Many ISP routers don't have it.", null, ""),
        Ui.Row("Use a cable for the gaming PC", "Wi-Fi adds its own spikes that no limit can fix. A cable to the router removes them.", null, NetUi.GlyphEthernet)));
}
