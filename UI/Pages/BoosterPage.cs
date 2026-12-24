using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.IO.Path;
using System.Windows.Threading;

namespace Laggy;

using Side = System.Windows.Controls.Dock;

/// <summary>
/// Live helpers as cards (memory, the 0.5 ms timer, the FPS counter), the ones that work by themselves under them, and the
/// chosen game's own boosts on the right. Windows applies those at every start of the game, even with Laggy closed.
/// </summary>
public sealed class BoosterPage : StagePage
{
    private static readonly GamePalette Memory = GamePalette.Of("bfe3d6 d3e9dc 9accbb 2c6a59 17453a 17453a 143029 3d6257");
    private static readonly GamePalette TimerColors = GamePalette.Of("fbd7ab f4c48f c98f4c 95540e 5c3307 5c3307 33200b 6e4a1f");
    private static readonly GamePalette Fps = GamePalette.Of("b4d6ee cddff1 7fa9c9 2d618a 173f5e 173f5e 12283a 3c5a72");

    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, bool[]> _boosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reading = new(StringComparer.OrdinalIgnoreCase);
    private System.Windows.Shapes.Path? _arc;
    private TextBlock? _percent, _left, _freed, _timer, _held, _cache, _smart;
    private ToggleButton? _startup;
    private string? _lastFreed;
    private bool _busy;
    private static AppSettings S => AppSettings.Current;

    public override string Title => "Game Booster";
    public override string Subtitle => "Helpers that run live. They keep working while Laggy is open or in the tray.";

    protected override FrameworkElement Build()
    {
        _tick.Tick += (_, _) => Update();
        return base.Build();
    }

    public override void Shown()
    {
        _boosts.Clear(); // My Games can change them too
        base.Shown();
        DrawTall();
        Update();
        _tick.Start();
        if (_startup != null) Ui.RefreshStartupSwitch(_startup);
    }

    public override void Hidden()
    {
        base.Hidden();
        _tick.Stop();
    }

    protected override void Draw()
    {
        var left = new Grid();
        foreach (var h in new[] { 54.0, 323, 95 }) left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(h) });
        left.RowDefinitions.Add(new RowDefinition { Height = double.IsNaN(Left.Height) ? new GridLength(340) : new GridLength(1, GridUnitType.Star) });
        void Put(FrameworkElement e, int row, Thickness margin = default)
        {
            Grid.SetRow(e, row);
            e.Margin = margin;
            left.Children.Add(e);
        }
        Put(Heading("Game Booster"), 0, new Thickness(0, 0, 0, 20));
        var cards = new Grid();
        FrameworkElement[] dials = [MemoryCard(), TimerCard(), FpsCard()];
        for (int i = 0; i < 3; i++)
        {
            cards.ColumnDefinitions.Add(new ColumnDefinition());
            dials[i].Margin = new Thickness(i * 14.0 / 3, 0, (2 - i) * 14.0 / 3, 0);
            Grid.SetColumn(dials[i], i);
            cards.Children.Add(dials[i]);
        }
        Put(cards, 1);
        Put(Heading("Works by itself"), 2, new Thickness(10, 34, 0, 27));
        Put(Helpers(), 3);
        Left.Child = left;
        DrawTall();
        Update();
    }

    // ---------------------------------------------------------------- the three dials

    private static NotchCard Dial(GamePalette p, Geometry icon, string name, string sub, UIElement middle, TextBlock value, TextBlock line, UIElement action, string tip)
    {
        var card = new NotchCard(31, 68, 14, NotchCard.Fade(p.Top, p.Bottom, 0.3, 0.72), shadow: true) { Height = 323, ToolTip = tip };
        var who = Ui.Stack(CardParts.Label(name, 15, p.Ink, FontWeights.Bold), CardParts.Label(sub, 12, p.Mute, FontWeights.Medium, -2));
        who.Margin = new Thickness(8, 0, 0, 0);
        who.VerticalAlignment = VerticalAlignment.Center;
        var top = new DockPanel { Height = 36, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(11, 18, 11, 0) };
        top.Children.Add(new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Background = p.Pill, Child = Ph.Icon(icon, 20, Brushes.White) });
        top.Children.Add(who);
        card.Body.Children.Add(top);
        if (middle is FrameworkElement m)
        {
            m.VerticalAlignment = VerticalAlignment.Top;
            m.Margin = new Thickness(0, 66, 0, 0);
            m.Height = 138;
            card.Body.Children.Add(m);
        }
        value.Margin = new Thickness(3, 0, 3, 0);
        line.Margin = new Thickness(3, -2, 3, 9);
        var bottom = Ui.Stack(value, line, action);
        bottom.VerticalAlignment = VerticalAlignment.Bottom;
        bottom.Margin = new Thickness(11, 0, 11, 12);
        card.Body.Children.Add(bottom);
        return card;
    }

    private static TextBlock Value(GamePalette p, string text = "") => CardParts.Label(text, 24, p.Ink, FontWeights.Bold);
    private static TextBlock Line(GamePalette p, string text = "") => CardParts.Label(text, 13, p.Mute, FontWeights.SemiBold);

    /// <summary>A card's bottom pill with a switch in it.</summary>
    private static Button SwitchPill(string text, GamePalette p, bool on, string? why, Action<bool> set)
    {
        Button b = null!;
        var row = new DockPanel();
        void Show()
        {
            row.Children.Clear();
            var knob = CardParts.Knob(on, p.End);
            DockPanel.SetDock(knob, Side.Right);
            row.Children.Add(knob);
            var label = CardParts.Label(text, 14, Brushes.White, FontWeights.Bold);
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
            AutomationProperties.SetName(b, $"{text}, {(on ? "on" : "off")}");
        }
        b = new Button { Style = Ui.S("Shape"), Tag = new CornerRadius(20), Height = 40, Background = p.Pill, Content = row, Padding = new Thickness(15, 0, 5, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch, FocusVisualStyle = Ui.S("Focus"), IsEnabled = why == null, ToolTip = why };
        Show();
        b.Click += (_, _) =>
        {
            on = !on;
            Show();
            set(on);
        };
        return b;
    }

    private const string NeedsAdmin = "This needs Laggy to run as administrator.";

    private NotchCard MemoryCard()
    {
        var p = Memory;
        var ring = new Grid { Width = 120, HorizontalAlignment = HorizontalAlignment.Center };
        ring.Children.Add(new Ellipse { Width = 120, Height = 120, Stroke = p.Soft, StrokeThickness = 16 });
        _arc = new System.Windows.Shapes.Path { Stroke = p.Pill, StrokeThickness = 16, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = 120, Height = 120 };
        ring.Children.Add(_arc);
        _percent = new TextBlock { FontSize = 28, FontWeight = FontWeights.Bold, Foreground = p.Ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        ring.Children.Add(_percent);
        _left = Value(p);
        _freed = Line(p, _lastFreed ?? "Free for your game");
        var boost = CardParts.Pill(_busy ? "Boosting" : "Boost", Ph.Bolt, 40, 14, 15, p.Pill, p.End, () => _ = BoostAsync());
        boost.IsEnabled = !TweakEngine.ReadOnly && !_busy;
        if (TweakEngine.ReadOnly) boost.ToolTip = NeedsAdmin;
        return Dial(p, Ph.Memory, "Memory", $"{Ui.Size(SystemInfo.Memory().Total)} in this PC", ring, _left, _freed, boost,
            "Boost frees memory that background programs aren't using and deletes old temporary files.");
    }

    private async Task BoostAsync()
    {
        if (_busy || TweakEngine.ReadOnly) return;
        _busy = true;
        Draw();
        try
        {
            var r = await PcHealth.BoostAsync();
            _lastFreed = r.MemoryFreed > 0 ? $"Last boost freed {Ui.Size(r.MemoryFreed)}" : r.TempFreed > 0 ? $"Deleted {Ui.Size(r.TempFreed)} of files" : "Nothing left to free";
        }
        finally
        {
            _busy = false;
            Draw();
        }
    }

    private NotchCard TimerCard()
    {
        var p = TimerColors;
        var t = TimerResolution.Query();
        var bars = new TickBars(p.Pill, p.Soft) { Margin = new Thickness(0) };
        var middle = new Grid();
        middle.Children.Add(bars);
        middle.Children.Add(Caption($"Windows, {t.Coarsest:0.#} ms", 2, p.Mute, FontWeights.SemiBold));
        middle.Children.Add(Caption($"Laggy, {t.Finest:0.##} ms", 56, p.Ink, FontWeights.Bold));
        _timer = Value(p);
        _held = Line(p);
        return Dial(p, Ph.Timer, "Timer", "Wakes on time", middle, _timer, _held,
            SwitchPill("Hold it", p, S.HoldTimer, TweakEngine.ReadOnly ? NeedsAdmin : null, on =>
            {
                S.HoldTimer = on;
                S.Save();
                Booster.Apply();
                Update();
            }),
            "Windows normally wakes up every 15.6 ms. With 0.5 ms, pauses in games, frame pacing and input polling end on time instead of up to 15 ms late. "
            + "Windows 10 (version 2004 and later) and 11 give each program the timer it asks for, and most games ask for 1 ms themselves. On Windows 11, also turn on \"Global timer resolution\" in Input & Latency so every program gets 0.5 ms.");
    }

    private static TextBlock Caption(string text, double top, Brush ink, FontWeight weight) => new()
    {
        Text = text, FontSize = 12.5, FontWeight = weight, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, top, 0, 0),
    };

    private static NotchCard FpsCard()
    {
        var p = Fps;
        var last = Library.LastFps;
        UIElement middle = last != null ? new FpsLine(last.Points, p.Pill)
            : new TextBlock { Text = "The line of your last match shows here", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = p.Mute, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Padding = new Thickness(20, 48, 20, 0) };
        return Dial(p, Ph.Speed, "FPS counter", last != null ? $"Last {last.GameName} session" : "Measured by Windows", middle,
            Value(p, last != null ? $"{last.Fps:0} fps" : "No match yet"), Line(p, last == null ? "Play once with it on" : last.Low is { } low ? $"1% low {low:0}" : "1% low not measured"),
            SwitchPill("Show in game", p, S.FpsOverlay, TweakEngine.ReadOnly ? NeedsAdmin : null, on =>
            {
                S.FpsOverlay = on;
                S.Save();
                FpsOverlay.Apply();
            }),
            "While Laggy runs, a small counter in the top-right corner shows the game's frames per second, the time per frame and the 1% low (the slowest frames: a low number means stutter). It is measured by Windows' own event tracing, like PresentMon: nothing is injected into the game. DirectX games only; hidden in exclusive fullscreen. Needs administrator rights.");
    }

    // ---------------------------------------------------------------- works by itself

    private FrameworkElement Helpers()
    {
        var box = PanelBox();
        var rows = new UniformGrid { Columns = 1 };
        void Row(string title, TextBlock sub, UIElement right, string? tip = null)
        {
            var text = Ui.Stack(CardParts.Label(title, 16, Theme.Fg, FontWeights.Bold), sub);
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Margin = new Thickness(0, 0, 16, 0);
            ((FrameworkElement)right).VerticalAlignment = VerticalAlignment.Center;
            var line = new DockPanel { Margin = new Thickness(36, 0, 28, 0) };
            DockPanel.SetDock(right, Side.Right);
            line.Children.Add(right);
            line.Children.Add(text);
            rows.Children.Add(new Border { Background = Brushes.Transparent, BorderBrush = Theme.Hairline, BorderThickness = new Thickness(0, rows.Children.Count == 0 ? 0 : 2, 0, 0), Child = line, ToolTip = tip });
        }
        TextBlock Sub(string text) => CardParts.Label(text, 13.5, Theme.Soft, FontWeights.Normal, 1);

        var smart = Ui.Switch(S.SmartBoost, on =>
        {
            S.SmartBoost = on;
            S.Save();
            Booster.Apply();
            // Turning it on boosts once right away, so it's plain that it works.
            if (on) _ = Task.Run(() => Booster.SmartBoostNow("just turned on"));
            Update();
        });
        var auto = Ui.Switch(S.AutoClean, on =>
        {
            S.AutoClean = on;
            S.Save();
            Booster.Apply();
        });
        AutomationProperties.SetName(smart, "Smart boost");
        AutomationProperties.SetName(auto, "Empty the memory cache by itself");
        var empty = Ui.AsyncBtn("Empty now", async () =>
        {
            bool ok = await Task.Run(() => Booster.Clean("manual"));
            if (!ok) Dialog.Info("The memory cache wasn't emptied", NeedsAdmin);
            Update();
        });
        empty.Height = 44;

        empty.Margin = new Thickness(0, 0, 18, 0);
        var size = Ui.Segmented(new[] { ("512 MB", 512), ("1 GB", 1024), ("2 GB", 2048), ("4 GB", 4096) }, S.CacheLimitMb, mb =>
        {
            S.CacheLimitMb = mb;
            S.Save();
        });
        _startup = Ui.StartupSwitch();
        AutomationProperties.SetName(_startup, "Start with Windows");
        Ui.RefreshStartupSwitch(_startup);
        if (TweakEngine.ReadOnly) smart.IsEnabled = auto.IsEnabled = empty.IsEnabled = false;

        _cache = Sub("");
        _smart = Sub("");
        Row("Smart boost", _smart, smart,
            $"Frees memory when its use stays above {Booster.HighMemory}% (at most every 10 minutes) and after a game closes. Also deletes temporary files once an hour when they pass 1 GB. Never while a game runs.");
        Row("Empty the memory cache", _cache, Ui.Line(empty, auto),
            "Windows keeps recently used files in memory as standby cache. Some games stutter when Windows has to empty it in the middle of a match; Laggy empties it when it passes your limit (at most once a minute), and each time one of your games starts. A PC with plenty of free memory may not feel a difference.");
        Row("Empty it when it passes", Sub("Checked every few seconds"), size);
        Row("Start with Windows", Sub("Laggy waits in the tray, so all of this stays on"), _startup,
            "Laggy starts hidden when you sign in, without an administrator prompt each time.");
        box.Body.Children.Add(rows);
        return box;
    }

    // ---------------------------------------------------------------- live numbers

    private void Update()
    {
        if (_arc == null) return;
        var (load, _, available) = SystemInfo.Memory();
        _percent!.Text = load + "%";
        _left!.Text = Ui.Size(available) + " left";
        double a = Math.Clamp(load, 1, 99.9) / 100 * 2 * Math.PI;
        var g = new PathGeometry([new PathFigure(new Point(60, 8), [new ArcSegment(new Point(60 + 52 * Math.Sin(a), 60 - 52 * Math.Cos(a)), new Size(52, 52), 0, a > Math.PI, SweepDirection.Clockwise, true)], false)]);
        g.Freeze();
        _arc.Data = g;

        var t = TimerResolution.Query();
        _timer!.Text = $"{t.Current:0.##} ms";
        _held!.Text = TimerResolution.Held ? "Held by Laggy" : t.Current < t.Coarsest - 1 ? "Held by another program" : "Windows default";

        var m = MemoryCleaner.Query();
        _cache!.Text = m is not { } q ? "The amounts need administrator rights"
            : $"{Ui.Size(q.Standby)} cached. " + (Booster.CleanCount == 0 ? "Not emptied yet" : $"Emptied {Booster.CleanCount} time{(Booster.CleanCount == 1 ? "" : "s")}, last at {Booster.LastClean:HH:mm}");
        _smart!.Text = Booster.LastSmart is { } b ? $"Last boost {b.At:HH:mm}, " + (b.Freed > 0 ? $"freed {Ui.Size(b.Freed)}" : "nothing to free")
            : S.SmartBoost ? $"Watching. Memory is at {load}%, it boosts above {Booster.HighMemory}%"
            : $"Boosts above {Booster.HighMemory}% memory and after a game";
    }

    // ---------------------------------------------------------------- the chosen game's boosts

    private static (string Name, string Why) Short(GameTweaks.Option o) => o.Title switch
    {
        "High CPU priority" => ("High CPU priority", "Background apps wait for the game"),
        "Slow-motion fix (Low CPU priority)" => ("Slow-motion fix", "Low CPU priority. Not proven, try it in training"),
        "Always use the fast graphics card" => ("Fast graphics card", "For PCs with two graphics cards"),
        "Real exclusive fullscreen" => ("Exclusive fullscreen", "Can feel more direct in older games"),
        "Skip antivirus scans of the game folder" => ("Skip antivirus scans", "Fewer loading hitches. Trusted stores only"),
        _ => (o.Title, ""),
    };

    private void DrawTall()
    {
        var game = Library.Selected;
        var card = TallCard(game);
        Tall.Child = card;
        if (game == null)
        {
            var empty = Ui.Stack(Ph.Icon(Ph.Gamepad, 84, Theme.Fg), new TextBlock { Text = "No games yet", FontSize = 30, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 6) },
                new TextBlock { Text = "Add a game to give it its own boosts.", FontSize = 16, Foreground = Theme.Sub, HorizontalAlignment = HorizontalAlignment.Center });
            empty.VerticalAlignment = VerticalAlignment.Center;
            card.Body.Children.Add(empty);
            return;
        }
        var p = game.Palette;
        card = new NotchCard(52, 150, 26, NotchCard.Fade(p.Top, p.Bottom, 0.2, 0.6));
        Tall.Child = card;
        if (BigArt.Of(game) is { } banner) BigArt.Follow(card.Art(banner, 0.10, 0.51, 0, 0.16, 0.62, 0.93), banner, game.Look.Wide);
        else if (game.Small != null) card.Art(new ImageBrush(game.Small) { Stretch = Stretch.UniformToFill }, 0.10, 0.51, 0, 0.16, 0.62, 0.93);
        else card.Body.Children.Add(new Ellipse { Width = 190, Height = 190, Fill = game.AvatarBrush, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 140, 0, 0) });

        var faces = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var g in Library.Games.OrderByDescending(g => g.HasSession))
        {
            bool chosen = g == game;
            var b = new Button
            {
                Style = Ui.S("Shape"), Tag = new CornerRadius(26), Width = 52, Height = 52, Background = chosen ? Brushes.White : p.Deep, Margin = new Thickness(3, 3, 3.7, 3), ToolTip = g.Name,
                Content = new Ellipse { Width = 46, Height = 46, Fill = g.AvatarBrush },
            };
            AutomationProperties.SetName(b, chosen ? g.Name + ", chosen" : g.Name);
            b.Click += (_, _) => Library.Select(g);
            faces.Children.Add(b);
        }
        var picker = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Content = faces, Margin = new Thickness(20, 42, 20, 0), VerticalAlignment = VerticalAlignment.Top };
        picker.PreviewMouseWheel += (_, e) =>
        {
            if (picker.ScrollableWidth <= 0) return;
            picker.ScrollToHorizontalOffset(picker.HorizontalOffset - e.Delta);
            e.Handled = true;
        };
        card.Body.Children.Add(picker);

        var options = GameTweaks.OptionsFor(game.Exe).ToArray();
        bool known = _boosts.TryGetValue(game.Exe, out var on);
        int count = known ? on!.Count(o => o) : 0;
        var body = Ui.Stack(CardParts.Label(game.Name, 32, p.Ink, FontWeights.Bold),
            CardParts.Label(!known ? "Reading its boosts" : count == 0 ? "No boosts on" : $"{count} of {options.Length} boosts on", 17, p.Mute, FontWeights.Bold, -2),
            new Border { Height = 11 });
        body.Margin = new Thickness(22, 0, 22, 22);
        body.VerticalAlignment = VerticalAlignment.Bottom;
        for (int i = 0; i < options.Length; i++) body.Children.Add(BoostPill(game, options, i, known && on![i], known));
        card.Body.Children.Add(body);
        if (!known) _ = ReadBoosts(game);
    }

    private async Task ReadBoosts(Game game)
    {
        if (!_reading.Add(game.Exe)) return;
        try
        {
            // Off the UI thread: one of them asks Windows Security.
            _boosts[game.Exe] = await Task.Run(() => GameTweaks.OptionsFor(game.Exe).Select(o =>
            {
                try { return o.IsOn(game.Exe); }
                catch (Exception ex)
                {
                    Log.Write($"{o.Title}: {ex.Message}");
                    return false;
                }
            }).ToArray());
        }
        finally { _reading.Remove(game.Exe); }
        if (Library.Selected == game) DrawTall();
    }

    private Button BoostPill(Game game, GameTweaks.Option[] options, int i, bool on, bool known)
    {
        var p = game.Palette;
        var option = options[i];
        var (name, why) = Short(option);
        var ink = on ? Brushes.White : (Brush)p.Ink;
        var text = Ui.Stack(CardParts.Label(name, 15.5, ink, FontWeights.Bold), CardParts.Label(why, 13, ink, FontWeights.Medium, -1));
        text.VerticalAlignment = VerticalAlignment.Center;
        var mark = new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(23), Background = on ? Brushes.White : Brushes.Transparent, BorderBrush = p.Pill, BorderThickness = new Thickness(on ? 0 : 2),
            Child = on ? Ph.Icon(Ph.Check, 22, p.Deep) : null,
        };
        var row = new DockPanel();
        DockPanel.SetDock(mark, Side.Right);
        row.Children.Add(mark);
        row.Children.Add(text);
        var b = new Button
        {
            Style = Ui.S("Shape"), Tag = new CornerRadius(29), Height = 58, Margin = new Thickness(0, 7, 0, 0), Padding = new Thickness(20, 0, 6, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = on ? p.Pill : new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)), Content = row, FocusVisualStyle = Ui.S("Focus"),
            ToolTip = TweakEngine.ReadOnly ? option.Description + " " + NeedsAdmin : option.Description, IsEnabled = known && !TweakEngine.ReadOnly,
        };
        AutomationProperties.SetName(b, $"{name}, {(on ? "on" : "off")}");
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            string? problem = null;
            try { await Task.Run(() => option.Set(game.Exe, !on)); }
            catch (Exception ex) { problem = ex.Message; }
            _boosts.Remove(game.Exe);
            await ReadBoosts(game); // turning on one CPU priority turns the other off
            bool now = _boosts.TryGetValue(game.Exe, out var all) && all[i];
            if (problem == null && now == on) problem = "Windows didn't accept the change.";
            Log.Write($"{Path.GetFileName(game.Exe)}: {option.Title} {(now ? "on" : "off")}" + (problem != null ? " (" + problem + ")" : ""));
            if (problem != null) Dialog.Info(name + " wasn't changed", problem);
        };
        return b;
    }
}

/// <summary>The timer card's drawing: two wake-ups 15.6 ms apart on top, the 0.5 ms ones under them, to the same scale.</summary>
internal sealed class TickBars(Brush ink, Brush dots) : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        double l = 12, w = ActualWidth - 24;
        if (w < 20) return;
        var t = TimerResolution.Query();
        int n = Math.Clamp((int)Math.Round(t.Coarsest / Math.Max(0.1, t.Finest)), 2, 40);
        void Bar(double x, double y, double h) => dc.DrawRoundedRectangle(ink, null, new Rect(x - 1.3, y, 2.6, h), 1.3, 1.3);
        Bar(l + 1.3, 22, 26);
        Bar(l + w - 1.3, 22, 26);
        dc.DrawLine(new Pen(dots, 2) { DashStyle = new DashStyle([1, 2.4], 0), DashCap = PenLineCap.Round }, new Point(l + 9, 35), new Point(l + w - 9, 35));
        for (int i = 0; i <= n; i++) Bar(l + 1.3 + (w - 2.6) * i / n, 78, 38);
    }
}

/// <summary>The FPS of the last recorded match as a line, from its start to its end.</summary>
internal sealed class FpsLine(double[] points, SolidColorBrush ink) : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        if (points.Length < 2 || ActualWidth < 10) return;
        double min = points.Min(), max = points.Max(), span = Math.Max(max - min, max * 0.05), w = ActualWidth;
        Point At(int i) => new(w * i / (points.Length - 1), 20 + 76 * (max - points[i]) / span);
        StreamGeometry Shape(bool close)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(close ? new Point(0, 138) : At(0), close, close);
                for (int i = close ? 0 : 1; i < points.Length; i++) c.LineTo(At(i), true, true);
                if (close) c.LineTo(new Point(w, 138), true, true);
            }
            g.Freeze();
            return g;
        }
        var c0 = ink.Color;
        dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(0x8C, c0.R, c0.G, c0.B), Color.FromArgb(0, c0.R, c0.G, c0.B), 90), null, Shape(true));
        dc.DrawGeometry(null, new Pen(ink, 3) { LineJoin = PenLineJoin.Round }, Shape(false));
    }
}
