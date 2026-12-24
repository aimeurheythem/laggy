using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Laggy.Net;

namespace Laggy;

/// <summary>
/// Diagnose: the connection, a quick or full check (ping, route, speed and bufferbloat), and saved snapshots
/// compared with the baseline. Read-only: nothing in Windows is changed here.
/// </summary>
internal sealed class DiagnoseTab : NetTab
{
    private static readonly double[] PingCols = [0, 96, 96, 96, 72];
    private static readonly double[] HopCols = [44, 0, 72, 96, 96];
    private static readonly double[] CompareCols = [0, 110, 110, 130];

    private readonly StackPanel _connection = new();
    private readonly StackPanel _results = new();
    private readonly StackPanel _snapshots = new();
    private readonly TextBlock _status = Ui.Sub("");
    private readonly ContentControl _checkRight = new() { Focusable = false };
    private readonly Button _quick, _full, _cancel;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _gameWatch = new() { Interval = TimeSpan.FromSeconds(3) };
    private CancellationTokenSource? _run;
    private DateTime _started;
    private string _step = "";
    private Snapshot? _shown;
    private bool _loaded;

    public override string Title => "Diagnose";

    public DiagnoseTab()
    {
        // Plain buttons: RunAsync guards against a second run, and AsyncBtn would undo the game lock on Full.
        _quick = Ui.Btn("Quick check", () => _ = RunAsync(false));
        _full = Ui.Btn("Full check", () => _ = RunAsync(true), "BtnPrimary");
        _full.Margin = new Thickness(8, 0, 0, 0);
        _cancel = Ui.Btn("Cancel", () => _run?.Cancel());
        _clock.Tick += (_, _) => ShowStep();
        _gameWatch.Tick += (_, _) => UpdateGameLock();
    }

    protected override FrameworkElement Build()
    {
        _checkRight.Content = Ui.Line(_quick, _full);
        _status.Text = "Quick: ping and route, about 30 seconds. Full: adds speed and bufferbloat, about 50 seconds and uses your whole connection.";
        var check = Ui.Row(Ui.Stack(Ui.Title("Check your connection"), _status), _checkRight, "");

        return Ui.Stack(
            Ui.Heading("Connection", true), _connection,
            Ui.Heading("Check"), Ui.Group(check),
            Ui.Note("No admin rights are used here: the checks only send pings and download or upload test data. A Full check never starts while a game is running, and stops if one starts."),
            _results,
            Ui.Heading("Snapshots"), _snapshots);
    }

    public override void Shown()
    {
        _ = RefreshConnectionAsync();
        UpdateGameLock();
        _gameWatch.Start();
        if (_loaded) return;
        _loaded = true;
        _ = LoadLatestAsync();
    }

    public override void Hidden() => _gameWatch.Stop();

    private async Task LoadLatestAsync()
    {
        var latest = await Task.Run(() => NetServices.Snapshots.List(1).FirstOrDefault());
        if (_shown == null) ShowResult(latest);
        await RefreshSnapshotsAsync();
    }

    // ---------------------------------------------------------------- connection

    private async Task RefreshConnectionAsync()
    {
        AdapterReport a;
        try { a = await Task.Run(NetServices.Adapters.Read); }
        catch (Exception ex)
        {
            Log.Write("Network adapter read failed: " + ex.Message);
            a = new AdapterReport();
        }
        _connection.Children.Clear();
        _connection.Children.Add(Ui.Group(ConnectionRows(a)));
    }

    private static IEnumerable<UIElement> ConnectionRows(AdapterReport a)
    {
        if (!a.Connected)
        {
            yield return NetUi.Status(NetUi.GlyphWarn, Theme.Critical, "No network connection",
                "No adapter with a working route to the internet. Connect a cable or Wi-Fi; the checks need a connection.");
            yield break;
        }

        var kind = a.Kind == "Other" ? "Network" : a.Kind;
        var gateway = a.GatewayV4 ?? a.GatewayV6;
        var detail = a.Description + (gateway != null ? $". Router {gateway}" : "") + (a.DnsServers.Count > 0 ? $". DNS {string.Join(", ", a.DnsServers.Take(2))}" : "");
        yield return Ui.Row($"{kind}, {a.LinkText}", detail,
            a.IsWifi ? Ui.Tag("Wireless", Theme.Caution, Theme.CautionSoft) : Ui.Tag("Wired", Theme.Good, Theme.GoodSoft),
            a.IsWifi ? NetUi.GlyphWifi : NetUi.GlyphEthernet);

        if (a.IsWifi)
            yield return NetUi.Status(NetUi.GlyphWarn, Theme.Caution, "Wi-Fi adds ping spikes",
                "Wi-Fi shares the air with neighbours and other devices, which causes short spikes and lost packets. A cable to the router is the biggest single fix for online games.");
        if (a.Vpn != null)
            yield return NetUi.Status(NetUi.GlyphWarn, Theme.Caution, $"VPN active: {a.Vpn}",
                a.VpnIsRoute
                    ? "Your internet traffic goes through the VPN, so ping is measured to the VPN server and back. Turn it off for matches unless it gives you a better route."
                    : "A VPN adapter is connected but your normal traffic doesn't go through it.");
        if (a.Proxy != null)
            yield return NetUi.Status(NetUi.GlyphInfo, Theme.Sub, $"Proxy set: {a.Proxy}",
                "Browsers and some launchers send web traffic through this proxy. Game traffic usually doesn't, but downloads may be slower.");
        if (a.LocalDns.Count > 0)
            yield return NetUi.Status(NetUi.GlyphInfo, Theme.Sub, "DNS points at an app on this PC",
                $"Your adapter lists {string.Join(", ", a.LocalDns)} as DNS, an address on this PC (a VPN, filter or DNS app, or one left behind by a VPN)." +
                (a.DnsV4.Any(d => System.Net.IPAddress.TryParse(d, out var ip) && !System.Net.IPAddress.IsLoopback(ip)) ? $" It also has {string.Join(", ", a.DnsV4)}." : "") +
                " The DNS tab checks whether it answers.");
        if (a.HasVirtualSwitch)
            yield return NetUi.Status(NetUi.GlyphInfo, Theme.Sub, "Hyper-V virtual switch present",
                "WSL, Docker or a virtual machine can send traffic that Windows forwards for them. Bandwidth Guard can't see that traffic.");
        yield return Ui.Row("IPv6", a.HasIPv6 ? "Your connection has IPv6, so IPv6 targets are tested too." : "Your connection has no IPv6. Only IPv4 targets are tested.",
            Ui.Txt(a.HasIPv6 ? "Yes" : "No", 14, Theme.Sub), "\uE774");
    }

    // ---------------------------------------------------------------- running a check

    private void UpdateGameLock()
    {
        if (_run != null) return;
        var game = NetServices.Games.Find();
        _full.IsEnabled = game == null;
        _full.ToolTip = game == null ? null : $"{game.Name} is running. Speed and bufferbloat tests use your whole connection, so they wait until it closes.";
    }

    private async Task RunAsync(bool full)
    {
        if (_run != null) return;
        if (full && NetServices.Games.Find() is { } game)
        {
            Dialog.Info("Full check waits", $"{game.Name} is running. A Full check uses your whole connection for about 20 seconds, so it only runs while no game is open. A Quick check is fine.");
            return;
        }

        _run = new CancellationTokenSource();
        _started = DateTime.Now;
        _step = "Starting";
        _checkRight.Content = _cancel;
        _status.Foreground = Theme.Sub;
        ShowStep();
        _clock.Start();
        var progress = new Progress<string>(s => { _step = s; ShowStep(); });
        try
        {
            var snap = await Task.Run(() => NetServices.Diagnoser().RunAsync(full, progress, _run.Token));
            if (snap.Adapter.Connected) NetServices.Snapshots.Save(snap);
            Log.Write($"Network {snap.Kind.ToLowerInvariant()} check done" + (snap.Load is { } l ? $", bufferbloat grade {l.Grade}" : ""));
            ShowResult(snap);
            await RefreshSnapshotsAsync();
            _status.Text = snap.Error ?? $"Done in {(DateTime.Now - _started).TotalSeconds:0} s. Saved as a snapshot.";
            _status.Foreground = snap.Error != null ? Theme.Critical : Theme.Sub;
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Check cancelled. Nothing was saved.";
        }
        catch (Exception ex)
        {
            Log.Write("Network check failed: " + ex);
            _status.Text = "The check failed: " + ex.Message;
            _status.Foreground = Theme.Critical;
        }
        finally
        {
            _clock.Stop();
            _run.Dispose();
            _run = null;
            _checkRight.Content = Ui.Line(_quick, _full);
            UpdateGameLock();
        }
    }

    private void ShowStep()
    {
        if (_run == null) return;
        _status.Text = $"{_step}. {(DateTime.Now - _started).TotalSeconds:0} s";
    }

    // ---------------------------------------------------------------- results

    private void ShowResult(Snapshot? s)
    {
        _shown = s;
        _results.Children.Clear();
        if (s == null)
        {
            _results.Children.Add(Ui.Heading("Results"));
            _results.Children.Add(Ui.Group(Ui.Row("No checks yet",
                "Run a Full check now, at a quiet time with nothing downloading. It becomes your baseline, and later checks are compared with it.", null, NetUi.GlyphInfo)));
            return;
        }

        var baseline = NetServices.Snapshots.Baseline();
        bool isBaseline = baseline?.File != null && baseline.File == s.File;
        _results.Children.Add(Ui.Heading($"Results: {s.Kind} check, {s.Label}" + (isBaseline ? " (baseline)" : "")));
        if (s.Error != null)
        {
            _results.Children.Add(Ui.Group(NetUi.Status(NetUi.GlyphWarn, Theme.Critical, "The check couldn't run", s.Error)));
            return;
        }

        _results.Children.Add(PingTable(s.Pings));
        if (s.Pings.Any(p => p.Stats.Tcp))
            _results.Children.Add(Ui.Note("TCP: this target ignores ping, so Laggy timed a connection to it instead. The numbers are comparable but slightly higher."));

        if (s.Route != null) AddRoute(s.Route);
        AddLoad(s.Load);
        if (baseline != null && !isBaseline) AddCompare(s, baseline);
    }

    private static Border PingTable(List<TargetResult> pings)
    {
        var rows = new List<UIElement>
        {
            NetUi.TableRow([NetUi.Head("Target", false), NetUi.Head("Median"), NetUi.Head("95% under"), NetUi.Head("Jitter"), NetUi.Head("Lost")], PingCols, true),
        };
        foreach (var p in pings)
        {
            var t = p.Stats;
            var name = NetUi.Name(p.Name, p.Address + (t.Tcp ? "  (TCP)" : ""));
            if (!t.Answered)
            {
                rows.Add(NetUi.TableRow([name, NetUi.Num("no reply", Theme.Critical), NetUi.Num(""), NetUi.Num(""), NetUi.Num("100%", Theme.Critical)], PingCols));
                continue;
            }
            rows.Add(NetUi.TableRow([name, NetUi.Num(NetUi.Ms(t.Median)), NetUi.Num(NetUi.Ms(t.P95)), NetUi.Num(NetUi.Ms(t.Jitter)),
                NetUi.Num(NetUi.Pct(t.LossPercent), NetUi.LossBrush(t.LossPercent))], PingCols));
        }
        return Ui.Group(rows);
    }

    private void AddRoute(RouteResult r)
    {
        _results.Children.Add(Ui.Heading("Where lag starts"));
        var v = r.Verdict;
        var (glyph, color) = v?.Where switch
        {
            LagWhere.None => (NetUi.GlyphOk, Theme.Good),
            LagWhere.Unknown or null => (NetUi.GlyphInfo, Theme.Sub),
            LagWhere.Beyond => (NetUi.GlyphWarn, Theme.Caution),
            _ => (NetUi.GlyphWarn, Theme.Critical),
        };
        var rows = new List<UIElement>
        {
            NetUi.Status(glyph, color, v?.Headline ?? "No verdict", v?.Detail),
            NetUi.TableRow([NetUi.Head("Hop", false), NetUi.Head("Router", false), NetUi.Head("Lost"), NetUi.Head("Median"), NetUi.Head("95% under")], HopCols, true),
        };
        bool pastRouter = false;
        foreach (var h in r.Hops)
        {
            bool start = v?.Ttl == h.Ttl && v.Where is not (LagWhere.None or LagWhere.Unknown);
            var owner = h.IsCarrierNat ? "ISP (shared address)"
                : h.IsPrivate ? (pastRouter ? "Private address past your router" : "Private (your network)")
                : h.AsName ?? (h.Asn is { } n ? "AS" + n : null);
            if (h.Answered && !h.IsPrivate) pastRouter = true;
            var name = NetUi.Name(h.Address ?? "No reply", owner);
            if (start && name.Children[0] is TextBlock first) { first.Foreground = color; first.Text += "  (starts here)"; }
            var num = NetUi.Num(h.Ttl.ToString(), Theme.Dim, 13);
            num.TextAlignment = TextAlignment.Left;
            if (!h.Answered)
            {
                name.Children[0].SetValue(TextBlock.ForegroundProperty, Theme.Dim);
                rows.Add(NetUi.TableRow([num, name, NetUi.Num("", Theme.Dim), NetUi.Num("", Theme.Dim), NetUi.Num("", Theme.Dim)], HopCols));
                continue;
            }
            rows.Add(NetUi.TableRow([num, name, NetUi.Num(NetUi.Pct(h.LossPercent), NetUi.LossBrush(h.LossPercent)), NetUi.Num(NetUi.Ms(h.Median)), NetUi.Num(NetUi.Ms(h.P95))], HopCols));
        }
        _results.Children.Add(Ui.Group(rows));
        _results.Children.Add(Ui.Note($"{r.Rounds} rounds to {r.Target}" + (r.Reached ? "" : " (the target didn't answer the route test)") +
            ". A loss or delay at one middle hop alone is normal: routers answer tests last. It only counts when it continues to every later hop."));
    }

    private void AddLoad(BufferbloatResult? l)
    {
        _results.Children.Add(Ui.Heading("Under load"));
        if (l == null)
        {
            _results.Children.Add(Ui.Group(Ui.Row("Not measured in a Quick check",
                "A Full check downloads and uploads at full speed for about 8 seconds each while pinging, to show how much your ping rises when the line is busy (bufferbloat).", null, NetUi.GlyphInfo)));
            return;
        }
        if (l.Error != null)
        {
            _results.Children.Add(Ui.Group(NetUi.Status(NetUi.GlyphWarn, Theme.Caution, "Speed and bufferbloat test stopped", l.Error)));
            return;
        }

        var grade = Ui.Display(l.Grade, 34, FontWeights.SemiBold, NetUi.GradeBrush(l.Grade));
        grade.Margin = new Thickness(0, 0, 4, 0);
        var worse = l.UploadWorse ? l.Upload : l.Download;
        bool bad = Bufferbloat.Rank(l.Grade) > Bufferbloat.Rank("A");
        var headline = !bad
            ? "Ping stays steady when the connection is busy"
            : $"Ping rises when you {(l.UploadWorse ? "upload" : "download")}";
        var detail = $"While {(l.UploadWorse ? "uploading" : "downloading")}, 95% of pings to {worse.PingTarget} stayed under {NetUi.Ms(worse.Ping.P95)}, " +
            $"{NetUi.Ms(worse.RiseMs)} above idle" + (worse.LossPercent >= 1 ? $", and {NetUi.Pct(worse.LossPercent)} more pings were lost" : "") + ".";

        var names = l.IdleTargets.Select(t => t.Name).ToList();
        var cols = new List<double> { 0, 110 };
        cols.AddRange(names.Select(_ => 110.0));
        cols.AddRange([72, 64]);
        var head = new List<UIElement> { NetUi.Head("", false), NetUi.Head("Speed") };
        head.AddRange(names.Select(n => (UIElement)NetUi.Head(n)));
        head.AddRange([NetUi.Head("Lost"), NetUi.Head("Grade")]);

        var rows = new List<UIElement>
        {
            Ui.Row(Ui.Stack(Ui.Title("Bufferbloat grade: " + headline), Ui.Sub(detail)), grade, "\uE9D9"),
            NetUi.TableRow(head, cols, true),
            PhaseRow("Idle", null, l.IdleTargets, names, l.IdleTargets.Select(t => t.Stats.LossPercent).DefaultIfEmpty(0).Max(), false, cols),
            PhaseRow("Downloading", l.Download, l.Download.Targets, names, l.Download.LossPercent, bad && !l.UploadWorse, cols),
            PhaseRow("Uploading", l.Upload, l.Upload.Targets, names, l.Upload.LossPercent, bad && l.UploadWorse, cols),
        };
        _results.Children.Add(Ui.Group(rows));
        _results.Children.Add(Ui.Note(
            "Each server column is the time 95% of pings stayed under. The grade uses how far that rose above the idle median on the worse server: A+ under 5 ms, A under 30, B under 60, C under 200, D under 400, F above. " +
            "Lost is the share of extra pings lost compared with idle, and it caps the grade (1% at best B, 3% C, 10% D). Some routers drop pings before game traffic when busy, so loss here is a warning sign, not proof."));
    }

    private static Border PhaseRow(string label, LoadPhase? phase, List<TargetResult> targets, List<string> names, double loss, bool highlight, List<double> cols)
    {
        var name = NetUi.Name(label, highlight ? "The main problem" : null);
        if (highlight && name.Children.Count > 1 && name.Children[1] is TextBlock d) d.Foreground = Theme.Caution;
        var cells = new List<UIElement> { name, NetUi.Num(phase == null ? "" : NetUi.Mbps(phase.Mbps)) };
        foreach (var n in names)
        {
            var t = targets.FirstOrDefault(x => x.Name == n)?.Stats;
            cells.Add(t is { Answered: true } ? NetUi.Num(NetUi.Ms(t.P95)) : NetUi.Num("no reply", Theme.Critical));
        }
        cells.Add(NetUi.Num(NetUi.Pct(loss), NetUi.LossBrush(loss)));
        cells.Add(NetUi.Num(phase?.Grade ?? "", phase == null ? Theme.Dim : NetUi.GradeBrush(phase.Grade)));
        return NetUi.TableRow(cells, cols);
    }

    private void AddCompare(Snapshot now, Snapshot baseline)
    {
        var lines = SnapshotCompare.Compare(now, baseline);
        _results.Children.Add(Ui.Heading($"Compared with your baseline ({baseline.Label})"));
        if (lines.Count == 0)
        {
            _results.Children.Add(Ui.Group(Ui.Row("Nothing to compare",
                "The baseline and this check measured different things. Run a Full check to compare speed and bufferbloat too.", null, NetUi.GlyphInfo)));
            return;
        }
        var rows = new List<UIElement> { NetUi.TableRow([NetUi.Head("", false), NetUi.Head("Baseline"), NetUi.Head("Now"), NetUi.Head("Change")], CompareCols, true) };
        foreach (var line in lines)
        {
            var change = !line.Meaningful ? "about the same" : line.Better ? "better" : "worse";
            var brush = !line.Meaningful ? Theme.Dim : line.Better ? Theme.Good : Theme.Critical;
            rows.Add(NetUi.TableRow([NetUi.Name(line.What, null), NetUi.Num(line.Before, Theme.Sub), NetUi.Num(line.After), NetUi.Num(change, brush, 13)], CompareCols));
        }
        _results.Children.Add(Ui.Group(rows));
        _results.Children.Add(Ui.Note("A change counts only when it is bigger than normal run-to-run noise: 1 ms and 5% for ping, 5% for speed, 1 point for lost pings. Evening results are usually worse than the morning, so compare checks taken at a similar time of day."));
    }

    // ---------------------------------------------------------------- snapshots

    private async Task RefreshSnapshotsAsync()
    {
        var list = await Task.Run(() => NetServices.Snapshots.List(12));
        _snapshots.Children.Clear();
        if (list.Count == 0)
        {
            _snapshots.Children.Add(Ui.Group(Ui.Row("No snapshots yet", "Every check is saved here with its date and time of day, so you can see how your connection changes in the evening.", null, NetUi.GlyphInfo)));
            return;
        }
        var baselineFile = NetSettings.Current.BaselineFile;
        var rows = new List<UIElement>();
        foreach (var s in list)
        {
            var summary = Summary(s);
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            if (s.File == baselineFile) right.Children.Add(Ui.Tag("Baseline", Theme.Fg, Theme.AccentSoft));
            else if (s.IsFull && s.Error == null)
            {
                var file = s.File!;
                right.Children.Add(Ui.Btn("Set as baseline", () => { NetServices.Snapshots.SetBaseline(file); ShowResult(_shown); _ = RefreshSnapshotsAsync(); }, "BtnSubtle"));
            }
            var snap = s;
            var view = Ui.Btn("View", () => ShowResult(snap));
            view.Margin = new Thickness(8, 0, 0, 0);
            right.Children.Add(view);
            rows.Add(Ui.Row($"{s.Kind} check, {s.Label}", summary, right, "\uE81C"));
        }
        _snapshots.Children.Add(Ui.Group(rows));
        _snapshots.Children.Add(Ui.Note("Snapshots are saved in " + NetPaths.Snapshots + ". The first Full check becomes the baseline; pick another one taken at a quiet time if that one was unusual."));
    }

    private static string Summary(Snapshot s)
    {
        if (s.Error != null) return s.Error;
        var parts = s.Pings.Where(p => !p.Router && p.Stats.Answered).Take(2).Select(p => $"{p.Name} {NetUi.Ms(p.Stats.Median)}").ToList();
        if (s.Route?.Verdict is { } v) parts.Add(v.Where == LagWhere.None ? "route clean" : "route: " + v.Where.ToString().ToLowerInvariant());
        if (s.Load is { Error: null } l) parts.Add($"{NetUi.Mbps(l.Download.Mbps)} down, {NetUi.Mbps(l.Upload.Mbps)} up, grade {l.Grade}");
        return string.Join(", ", parts);
    }
}
