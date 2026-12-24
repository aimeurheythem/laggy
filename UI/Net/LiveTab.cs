using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Laggy.Net;

namespace Laggy;

/// <summary>Live: ping to router, ISP and game server during a match, spikes with their cause, and recent matches.</summary>
internal sealed class LiveTab : NetTab
{
    private static readonly double[] TargetCols = [0, 90, 90, 96, 72];

    private readonly StackPanel _settings = new();
    private readonly StackPanel _now = new();
    private readonly StackPanel _sessions = new();
    private readonly PingGraph _graph = new() { Margin = new Thickness(18, 14, 18, 10) };
    private DateTime _lastDraw;
    private bool _visible;
    private RunningGame? _drawnFor;
    private bool _drawnInMatch;

    public override string Title => "Live";
    private static LiveMonitor Live => NetServices.Live;
    private static NetSettings S => NetSettings.Current;

    protected override FrameworkElement Build() => Ui.Stack(
        Ui.Heading("Settings", true), _settings,
        Ui.Heading("Now"), _now,
        Ui.Heading("Recent matches"), _sessions);

    public override void Shown()
    {
        _visible = true;
        Live.Changed += OnChanged;
        BuildSettings();
        BuildNow();
        _ = BuildSessionsAsync();
    }

    public override void Hidden()
    {
        _visible = false;
        Live.Changed -= OnChanged;
    }

    private void OnChanged() => _now.Dispatcher.BeginInvoke(() =>
    {
        if (!_visible || DateTime.Now - _lastDraw < TimeSpan.FromMilliseconds(900)) return;
        bool ended = (_drawnFor != null && Live.Game == null) || (_drawnInMatch && !Live.InMatch);
        BuildNow();
        if (ended) _ = BuildSessionsAsync();
    });

    private void BuildSettings()
    {
        var toggle = Ui.Switch(S.LiveEnabled, on =>
        {
            S.LiveEnabled = on;
            S.Save();
            Live.Apply();
            Log.Write("Live monitor " + (on ? "enabled" : "disabled"));
            BuildNow();
        });
        _settings.Children.Clear();
        _settings.Children.Add(Ui.Group(Ui.Row("Watch my matches",
            "When a game starts, Laggy pings your router, your ISP's first router and the game server once per second, marks each ping spike with its likely cause, and saves the match. Laggy stays in the tray to do this.",
            Ui.LabeledSwitch(toggle), "")));
        _settings.Children.Add(Ui.Note("Light: three pings per second, no overlay, nothing inside the game. Finding the game server uses Windows' event tracing, which needs administrator rights; the router and ISP lines work without it."));
    }

    /// <summary>
    /// The match server's city, big, from the moment Live sees the match (about 3 seconds in, while the game's accept
    /// screen is still up): green in the game's preferred region (eFootball: Madrid), amber anywhere else.
    /// </summary>
    private static UIElement ServerBanner(RunningGame game, string address, string? place)
    {
        var (preferred, inIt) = NetUi.ServerRegion(game.Id, place);
        // A peer-to-peer opponent's home isn't a server region: no "not Madrid" warning for it.
        if (Live.ServerPath == Peers.Label(PeerKind.Player)) inIt = null;
        var color = inIt switch { true => Theme.Good, false => Theme.Caution, null => Theme.Fg };
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(new TextBlock { Text = Live.ServerPath ?? "Match server", FontFamily = Theme.Display, FontSize = 13, Foreground = Theme.Sub });
        panel.Children.Add(new TextBlock { Text = place ?? "Finding the city…", FontFamily = Theme.Display, FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = color, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock
        {
            Text = address + inIt switch { true => $"  ·  in {preferred}", false => $"  ·  not {preferred}", null => "" },
            FontFamily = Theme.Display, FontSize = 13, Foreground = Theme.Sub,
        });
        return panel;
    }

    private void BuildNow()
    {
        _lastDraw = DateTime.Now;
        var game = Live.Game;
        _drawnFor = game;
        _drawnInMatch = Live.InMatch;
        _now.Children.Clear();
        if (game == null)
        {
            _now.Children.Add(Ui.Group(Ui.Row("No match running",
                S.LiveEnabled ? "The graph starts by itself when one of your games opens." : "Turn on Watch my matches above, then start a game.", null, NetUi.GlyphInfo)));
            return;
        }

        if (Live.InMatch && Live.ServerAddress is { } address) _now.Children.Add(ServerBanner(game, address, Live.ServerPlace));
        var targets = Live.Views;
        var main = targets.LastOrDefault();
        var rows = new List<UIElement>();
        if (!Live.InMatch)
        {
            rows.Add(Live.MatchEndedAt is { } at
                ? NetUi.Status(NetUi.GlyphInfo, Theme.Sub, $"Match over at {at:HH:mm}",
                    $"The graph below is that match, stopped. A new graph starts with your next {game.Name} match, with that match's server.")
                : NetUi.Status(NetUi.GlyphInfo, Theme.Sub, $"{game.Name} is open, waiting for a match",
                    "The graph starts when a match starts: Laggy sees the game begin a steady packet stream with a server."));
            if (targets.Count == 0)
            {
                _now.Children.Add(Ui.Group(rows));
                return;
            }
        }
        string serverLine = Live.ServerNote != null ? "Game server unknown: " + Live.ServerNote
            : Live.ServerSilent ? $"The game server {Live.ServerAddress}{(Live.ServerPlace is { } sp ? " (" + sp + ")" : "")} doesn't answer ping, so its delay can't be measured. The graph shows the internet target instead: that ms is not your ping to the game. Game packets below show if the match itself stalls."
            : Live.ServerAddress is { } sa && targets.Any(t => t.Address.ToString() == sa) ? $"{Live.ServerPath ?? "Game server"} {sa}" + (Live.ServerPlace is { } p ? ", " + p : "")
            : "Game server unknown.";
        if (Live.ServerTcp) serverLine += ". This match runs over TCP (a relay), the laggiest path: a firewall block on its usual UDP server can cause that.";
        if (Live.InMatch) rows.Add(NetUi.Status(NetUi.GlyphOk, Theme.Good, $"Watching {game.Name}", serverLine));
        else rows.Add(Ui.Row(serverLine, null, null, "\uE968"));

        var colors = new Brush[] { Theme.Dim, Theme.Sub, Theme.Accent };
        var series = targets.Select((t, i) => new PingGraph.Series(colors[Math.Min(i + (3 - targets.Count), 2)], t.Recent.ToList())).ToList();
        double now = targets.SelectMany(t => t.Recent).Select(p => p.T).DefaultIfEmpty(0).Max();
        _graph.Update(series, now);
        if (_graph.Parent is Border old) old.Child = null; // the graph is reused across redraws
        rows.Add(new Border { Child = _graph });

        rows.Add(NetUi.TableRow([NetUi.Head("Target", false), NetUi.Head("Now"), NetUi.Head("Median"), NetUi.Head("95% under"), NetUi.Head("Lost")], TargetCols, true));
        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            var st = Stats.Compute(t.All, t.Tcp);
            var name = NetUi.Name(t.Name, t.Address + (t.Tcp ? " (TCP)" : ""));
            var key = new StackPanel { Orientation = Orientation.Horizontal };
            key.Children.Add(new Border { Width = 10, Height = 3, CornerRadius = new CornerRadius(1.5), Background = series[i].Brush, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            key.Children.Add(name);
            rows.Add(NetUi.TableRow([key, NetUi.Num(t.Last is { } l ? NetUi.Ms(l) : "lost", t.Last == null ? Theme.Critical : Theme.Fg),
                NetUi.Num(NetUi.Ms(st.Median)), NetUi.Num(NetUi.Ms(st.P95)), NetUi.Num(NetUi.Pct(st.LossPercent), NetUi.LossBrush(st.LossPercent))], TargetCols));
        }
        _now.Children.Add(Ui.Group(rows));
        BuildPackets();

        var spikes = Live.Spikes;
        _now.Children.Add(Ui.Heading(spikes.Count == 0 ? "Spikes" : $"Spikes this match ({spikes.Count})"));
        if (spikes.Count == 0)
            _now.Children.Add(Ui.Group(Ui.Row("No spikes yet", $"A spike is a ping well above the last minute's normal level (at least 15 ms more) or a lost reply to the {(main?.Name ?? "main target").ToLowerInvariant()}.", null, NetUi.GlyphOk)));
        else
            _now.Children.Add(Ui.Group(spikes.TakeLast(8).Reverse().Select(s => (UIElement)Ui.Row(
                $"{s.At:HH:mm:ss}  {(s.Ms is { } ms ? NetUi.Ms(ms) : "lost")} (normal {NetUi.Ms(s.Normal)})", s.Text, null,
                s.Cause == SpikeCause.Server ? NetUi.GlyphInfo : NetUi.GlyphWarn))));
    }

    /// <summary>Game packets: the game's own traffic with the server, so a freeze shows up as a stall even when ping looks fine.</summary>
    private void BuildPackets()
    {
        var p = Live.Packets;
        _now.Children.Add(Ui.Heading(p is { Stalls.Count: > 0 } ? $"Game packets ({NetUi.Plural(p.Stalls.Count, "stall")})" : "Game packets"));
        if (p == null)
        {
            _now.Children.Add(Ui.Group(Ui.Row("Waiting for the game server",
                Live.ServerNote ?? "Counting starts with the match: Laggy needs the game server it streams packets with.", null, NetUi.GlyphInfo)));
            return;
        }
        var rows = new List<UIElement>();
        string rate = $"{p.InPerSec:0} a second from the server, {p.OutPerSec:0} to it (usually {p.MedianInPerSec:0})";
        rows.Add(p.Stalls.Count == 0
            ? NetUi.Status(NetUi.GlyphOk, Theme.Good, "Arriving steadily", $"{rate}. No gap longer than {p.LongestGapMs:0} ms this match.")
            : NetUi.Status(NetUi.GlyphWarn, Theme.Caution, $"{NetUi.Plural(p.Stalls.Count, "stall")} this match, longest {p.LongestGapMs:0} ms",
                $"{rate}. A stall is a moment when no packets arrived from the server: you feel it as a freeze or a slow-down."));
        foreach (var (at, gap) in p.Stalls.TakeLast(6).Reverse())
            rows.Add(Ui.Row($"{at:HH:mm:ss}  no packets for {gap:0} ms", null, null, "\uE916"));
        _now.Children.Add(Ui.Group(rows));
        _now.Children.Add(Ui.Note("Counted by Windows' event tracing as each packet arrives: the game's real traffic, not ping. If packets keep arriving steadily while the match feels slow, the slowness comes from the game or your opponent, not your line."));
    }

    private async Task BuildSessionsAsync()
    {
        var list = await Task.Run(() => Live.Sessions.List(10));
        _sessions.Children.Clear();
        if (list.Count == 0)
        {
            _sessions.Children.Add(Ui.Group(Ui.Row("No matches saved yet", "Each watched match of at least a minute is saved with its ping and spikes, for the Reports tab.", null, NetUi.GlyphInfo)));
            return;
        }
        _sessions.Children.Add(Ui.Group(list.Select(s => (UIElement)Ui.Row(
            $"{s.Game}, {s.Start:ddd d MMM, HH:mm} ({s.TimeOfDay}), {s.Length.TotalMinutes:0} min",
            Summary(s), null, "\uE7FC"))));
        _sessions.Children.Add(Ui.Note("Saved in " + NetPaths.Sessions + "."));
    }

    internal static string Summary(MatchSession s)
    {
        var main = s.Targets.LastOrDefault();
        var parts = new List<string>();
        if (s.ServerPlace != null || s.Server != null)
            parts.Add((s.Path ?? "Server") + " " + (s.ServerPlace ?? s.Server) + (s.Tcp ? " over TCP" : "") + (s.Switches > 0 ? $", moved {NetUi.Plural(s.Switches, "time")}" : ""));
        if (main is { Stats.Answered: true }) parts.Add($"{char.ToUpperInvariant(main.Name[0])}{main.Name[1..]} {NetUi.Ms(main.Stats.Median)} median, {NetUi.Pct(main.Stats.LossPercent)} lost");
        if (s.PacketsPerSecond is { } pps)
            parts.Add($"Game packets {pps:0} a second, " + (s.Stalls == 0 ? "no stalls" : $"{NetUi.Plural(s.Stalls, "stall")} (longest {s.LongestGapMs:0} ms)"));
        if (s.Spikes.Count == 0) parts.Add("No spikes");
        else
        {
            var causes = Enum.GetValues<SpikeCause>().Where(c => s.Count(c) > 0).Select(c => $"{s.Count(c)} {Cause(c, s)}");
            parts.Add($"{NetUi.Plural(s.Spikes.Count, "spike")}: " + string.Join(", ", causes));
        }
        return string.Join(". ", parts) + ".";
    }

    private static string Cause(SpikeCause c, MatchSession s) => c switch
    {
        SpikeCause.Local => "on your side",
        SpikeCause.OtherApp => "from other apps (" + string.Join(", ", s.Spikes.Where(x => x.App != null).Select(x => x.App).Distinct().Take(2)) + ")",
        SpikeCause.Isp => "at your ISP",
        _ => "at the server or on the way",
    };
}
