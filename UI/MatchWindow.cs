using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Laggy.Net;

namespace Laggy;

/// <summary>
/// The small window Boost and play opens in place of Laggy's main window: the match server, the live ping graph and the
/// match's numbers, about once a second. It opens on a second screen when there is one (a full-screen game covers
/// the first), never takes focus from the game, and closes when the game session ends. Everything it shows comes from
/// the live monitor (<see cref="LiveMonitor"/>): pings, game packets counted by ETW, and the FPS overlay's reading.
/// </summary>
internal sealed class MatchWindow : Window
{
    private static MatchWindow? _current;
    private static LiveMonitor Live => NetServices.Live;

    private readonly TextBlock _status = new() { FontSize = 13, Foreground = Theme.Sub, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _dot = new() { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _path = new() { FontFamily = Theme.Display, FontSize = 12.5, Foreground = Theme.Sub };
    private readonly TextBlock _place = new() { FontFamily = Theme.Display, FontSize = 28, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _address = new() { FontFamily = Theme.Display, FontSize = 12.5, Foreground = Theme.Sub, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly PingGraph _graph = new() { Height = 110 };
    private readonly TextBlock _graphNote = new() { FontSize = 11.5, Foreground = Theme.Dim, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly Grid _stats = new() { Margin = new Thickness(0, 14, 0, 0) };
    private readonly (TextBlock Value, TextBlock Label)[] _cells = new (TextBlock, TextBlock)[6];
    private readonly TextBlock _packets = new() { FontSize = 12.5, Foreground = Theme.Sub, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _note = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Caution, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
    private DateTime _lastDraw;

    /// <summary>Opens the window, or brings it back if it's hidden or minimized.</summary>
    public static void Open()
    {
        if (App.SelfTest) return;
        _current ??= new MatchWindow();
        _current.Show();
        if (_current.WindowState == WindowState.Minimized) _current.WindowState = WindowState.Normal;
    }

    /// <summary>The self-test's look at the window, shown without a game.</summary>
    internal static Window Preview()
    {
        var w = new MatchWindow();
        w.Show();
        return w;
    }

    /// <summary>Closes the window when the game session is over.</summary>
    public static void CloseIfOpen()
    {
        _current?.Close();
        _current = null;
    }

    private MatchWindow()
    {
        Title = "Laggy · Match";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        ShowActivated = false; // the game keeps focus
        Background = Theme.Bg;
        Foreground = Theme.Fg;
        FontFamily = Theme.Font;
        Icon = (Application.Current?.MainWindow ?? Application.Current?.Windows.OfType<Window>().FirstOrDefault())?.Icon;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        head.Children.Add(_dot);
        head.Children.Add(_status);

        var graphBox = new Border { Background = Theme.Layer, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 14, 0, 0), Child = Ui.Stack(_graph, _graphNote) };

        for (int c = 0; c < 3; c++) _stats.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < 2; r++) _stats.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < _cells.Length; i++)
        {
            var value = new TextBlock { FontFamily = Theme.Display, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg, Text = "–" };
            var label = new TextBlock { FontSize = 11.5, Foreground = Theme.Dim, TextTrimming = TextTrimming.CharacterEllipsis };
            var cell = Ui.Stack(value, label);
            cell.Margin = new Thickness(0, 0, 8, i < 3 ? 12 : 0);
            Grid.SetColumn(cell, i % 3);
            Grid.SetRow(cell, i / 3);
            _stats.Children.Add(cell);
            _cells[i] = (value, label);
        }

        var packetsBox = new Border { BorderBrush = Theme.Stroke, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(0, 12, 0, 0), Child = Ui.Stack(_packets, _note) };

        var open = Ui.Btn("Open Laggy", () => (Application.Current as App)?.ShowMain(), "BtnSubtle");
        var stop = Ui.Btn("Close the game", () => _ = GameLaunch.StopAsync());
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(open);
        stop.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(stop);

        Content = new Border
        {
            Padding = new Thickness(20, 16, 20, 18),
            Child = Ui.Stack(head, _path, _place, _address, graphBox, _stats, packetsBox, buttons),
        };

        Live.Changed += OnChanged;
        GameLaunch.Changed += Draw;
        SourceInitialized += (_, _) =>
        {
            DarkTitleBar();
            Place();
        };
        Draw();
    }

    protected override void OnClosed(EventArgs e)
    {
        Live.Changed -= OnChanged;
        GameLaunch.Changed -= Draw;
        if (_current == this) _current = null;
        base.OnClosed(e);
    }

    // Live raises Changed on its own thread about once a second; draw at most once in that time.
    private void OnChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (DateTime.Now - _lastDraw < TimeSpan.FromMilliseconds(900) || WindowState == WindowState.Minimized) return;
        Draw();
    });

    private void Draw()
    {
        _lastDraw = DateTime.Now;
        var game = Live.Game;
        string name = game?.Name ?? (GameLaunch.Game?.Name ?? "eFootball");

        // Status line.
        if (Live.MatchStart is { } start)
        {
            var t = DateTime.Now - start;
            SetStatus(Theme.Good, $"{name}  ·  in a match  ·  {(int)t.TotalMinutes}:{t.Seconds:00}");
        }
        else if (game != null)
            SetStatus(Theme.Caution, Live.MatchEndedAt is { } at ? $"{name}  ·  match over at {at:HH:mm}, waiting for the next" : $"{name}  ·  open, waiting for a match");
        else SetStatus(Theme.Dim, GameLaunch.Active ? $"{name} is starting…" : $"{name} isn't running");

        // Server.
        if (Live.ServerAddress is { } address && (Live.InMatch || Live.MatchEndedAt != null))
        {
            var (preferred, inIt) = NetUi.ServerRegion(game?.Id, Live.ServerPlace);
            if (Live.ServerPath == Peers.Label(PeerKind.Player)) inIt = null; // an opponent's home isn't a server region
            _path.Text = Live.ServerPath ?? "Match server";
            _place.Text = Live.ServerPlace ?? "Finding the city…";
            _place.Foreground = inIt switch { true => Theme.Good, false => Theme.Caution, null => Theme.Fg };
            _address.Text = address + (Live.ServerTcp ? "  ·  TCP relay" : "  ·  UDP")
                + inIt switch { true => $"  ·  in {preferred}", false => $"  ·  not {preferred}", null => "" };
        }
        else
        {
            _path.Text = "Match server";
            _place.Text = "Not found yet";
            _place.Foreground = Theme.Dim;
            _address.Text = "Laggy sees the server about 3 seconds into a match.";
        }

        // Graph: router, ISP and the main target, the same lines as the Live tab.
        var targets = Live.Views;
        var colors = new Brush[] { Theme.Dim, Theme.Sub, Theme.Accent };
        var series = targets.Select((t, i) => new PingGraph.Series(colors[Math.Min(i + (3 - targets.Count), 2)], t.Recent.ToList())).ToList();
        double now = targets.SelectMany(t => t.Recent).Select(p => p.T).DefaultIfEmpty(0).Max();
        _graph.Update(series, now);
        var main = targets.LastOrDefault();
        _graphNote.Text = main == null ? "The graph starts with the game."
            : Live.ServerSilent ? $"Red line: {main.Name.ToLowerInvariant()}. The game server doesn't answer ping, so its delay can't be measured; game packets below show if the match stalls."
            : $"Red line: {main.Name.ToLowerInvariant()}. Grey lines: your router and your ISP.";

        // Numbers.
        var st = main == null ? null : Stats.Compute(main.All, main.Tcp);
        Cell(0, main?.Last is { } last ? NetUi.Ms(last) : main == null ? "–" : "lost", "Ping now", main?.Last == null && main != null ? Theme.Critical : Theme.Fg);
        Cell(1, st is { Received: > 0 } ? NetUi.Ms(st.Median) : "–", "Median");
        Cell(2, st is { Received: > 1 } ? NetUi.Ms(st.Jitter) : "–", "Jitter");
        // Lost pings to a server whose game packets arrive on time are the server dropping ping, not lag: no red then.
        var packets = Live.Packets;
        bool steady = packets is { Stalls.Count: 0 } && main?.Address.ToString() == Live.ServerAddress;
        Cell(3, st is { Sent: > 0 } ? NetUi.Pct(st.LossPercent) : "–", steady ? "Pings lost · packets fine" : "Pings lost",
            st is { Sent: > 0 } && !steady ? NetUi.LossBrush(st.LossPercent) : Theme.Fg);
        int spikes = Live.Spikes.Count;
        Cell(4, Live.InMatch || Live.MatchEndedAt != null ? spikes.ToString() : "–", "Spikes", spikes > 0 ? Theme.Caution : Theme.Fg);
        var fps = Live.Fps;
        Cell(5, fps is { } f ? f.Fps.ToString("0") : "–", fps is { } g ? $"FPS  ·  1% low {g.Low1:0}" : "FPS");

        // Game packets and the latest spike's cause.
        var p = packets;
        _packets.Text = p == null ? "Game packets: waiting for the game server."
            : $"Game packets: {p.InPerSec:0} in, {p.OutPerSec:0} out a second  ·  "
              + (p.Stalls.Count == 0 ? "no stalls" : $"{NetUi.Plural(p.Stalls.Count, "stall")}, longest {p.LongestGapMs:0} ms");
        var note = BoostRules.LagNote(Live.Spikes.LastOrDefault(), DateTime.Now);
        _note.Text = note ?? "";
        _note.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetStatus(Brush color, string text)
    {
        _dot.Background = color;
        _status.Text = text;
    }

    private void Cell(int i, string value, string label, Brush? color = null)
    {
        _cells[i].Value.Text = value;
        _cells[i].Value.Foreground = color ?? Theme.Fg;
        _cells[i].Label.Text = label;
    }

    /// <summary>Top right of a second screen when there is one (a full-screen game covers the main one), else of the main screen.</summary>
    private void Place()
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        var screen = screens.FirstOrDefault(s => !s.Primary) ?? System.Windows.Forms.Screen.PrimaryScreen;
        if (screen == null) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var area = screen.WorkingArea;
        double right = area.Right / dpi.DpiScaleX, top = area.Top / dpi.DpiScaleY;
        Left = right - Width - 16;
        Top = top + 16;
    }

    private void DarkTitleBar()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int on = 1;
        DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
