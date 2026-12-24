using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Laggy;

using Side = System.Windows.Controls.Dock;

/// <summary>
/// The shape of every card: very round corners and a soft notch in the middle of the top edge, filled with a gradient.
/// Art goes behind the content and is cut to the same shape.
/// </summary>
internal class NotchCard : Grid
{
    private readonly System.Windows.Shapes.Path _shadow = new() { IsHitTestVisible = false }, _shape = new();
    private readonly Grid _art = new() { IsHitTestVisible = false };
    private readonly double _radius, _notch, _depth;
    /// <summary>What sits on the card.</summary>
    public Grid Body { get; } = new();

    public NotchCard(double radius, double notchWidth, double notchDepth, Brush fill, bool shadow = false)
    {
        (_radius, _notch, _depth) = (radius, notchWidth / 2, notchDepth);
        _shape.Fill = fill;
        if (shadow)
        {
            _shadow.Fill = Theme.Bg;
            _shadow.Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 9, Direction = 270, Opacity = 0.34, Color = Color.FromRgb(0x18, 0x10, 0x20) };
            Children.Add(_shadow);
        }
        Children.Add(_shape);
        Children.Add(_art);
        Children.Add(Body);
        SizeChanged += (_, e) => _shape.Data = _art.Clip = _shadow.Data = Outline(e.NewSize.Width, e.NewSize.Height, _radius, _notch, _depth);
    }

    /// <summary>Two colours from top to bottom, plain above the first stop and below the second.</summary>
    public static LinearGradientBrush Fade(SolidColorBrush top, SolidColorBrush bottom, double from, double to)
    {
        var b = new LinearGradientBrush(new GradientStopCollection { new(top.Color, from), new(bottom.Color, to) }, new Point(0, 0), new Point(0, 1));
        b.Freeze();
        return b;
    }

    /// <summary>Puts a picture on the card that fades out at its top and bottom.</summary>
    /// <param name="top">Where the picture starts and ends, as fractions of the card's height.</param>
    /// <param name="fade">Four stops: clear, solid, solid, clear, as fractions of the picture's height.</param>
    public Rectangle Art(Brush picture, double top, double bottom, params double[] fade)
    {
        var mask = new LinearGradientBrush(new GradientStopCollection
        {
            new(Colors.Transparent, fade[0]), new(Colors.Black, fade[1]), new(Colors.Black, fade[2]), new(Colors.Transparent, fade[3]),
        }, new Point(0, 0), new Point(0, 1));
        mask.Freeze();
        var art = new Rectangle { Fill = picture, OpacityMask = mask };
        RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
        _art.RowDefinitions.Clear();
        foreach (var part in new[] { top, bottom - top, 1 - bottom }) _art.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(0, part), GridUnitType.Star) });
        SetRow(art, 1);
        _art.Children.Add(art);
        return art;
    }

    /// <summary>The card's outline. Without a notch depth it is a rounded box with the same soft corners.</summary>
    internal static Geometry Outline(double w, double h, double r, double notch, double depth)
    {
        double k = r * 0.26, m = w / 2; // k: how close the corner's curve comes to the corner itself
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(0, r), true, true);
            c.BezierTo(new Point(0, k), new Point(k, 0), new Point(r, 0), true, true);
            if (depth > 0)
            {
                c.LineTo(new Point(m - notch, 0), true, true);
                c.BezierTo(new Point(m - notch * 0.54, 0), new Point(m - notch * 0.49, depth), new Point(m, depth), true, true);
                c.BezierTo(new Point(m + notch * 0.49, depth), new Point(m + notch * 0.54, 0), new Point(m + notch, 0), true, true);
            }
            c.LineTo(new Point(w - r, 0), true, true);
            c.BezierTo(new Point(w - k, 0), new Point(w, k), new Point(w, r), true, true);
            c.LineTo(new Point(w, h - r), true, true);
            c.BezierTo(new Point(w, h - k), new Point(w - k, h), new Point(w - r, h), true, true);
            c.LineTo(new Point(r, h), true, true);
            c.BezierTo(new Point(k, h), new Point(0, h - k), new Point(0, h - r), true, true);
        }
        g.Freeze();
        return g;
    }
}

/// <summary>The small parts the cards share.</summary>
internal static class CardParts
{
    public static bool Motion => SystemParameters.ClientAreaAnimation && !App.SelfTest;

    public static Button Round(Geometry icon, double size, double iconSize, Brush bg, Brush ink, string tip, Action click)
    {
        var b = new Button
        {
            Style = Ui.S("Shape"), Tag = new CornerRadius(size / 2), Width = size, Height = size, Background = bg, Foreground = ink,
            Content = Ph.Icon(icon, iconSize), ToolTip = tip,
        };
        AutomationProperties.SetName(b, tip);
        b.Click += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return b;
    }

    /// <summary>A pill with its words on the left and a round end with an icon on the right.</summary>
    public static Button Pill(string text, Geometry? icon, double height, double font, double padding, Brush bg, Brush end, Action click)
    {
        double gap = height >= 60 ? 6 : height >= 40 ? 5 : 4, circle = height - 2 * gap;
        var row = new DockPanel { LastChildFill = true };
        if (icon != null)
        {
            var round = new Border { Width = circle, Height = circle, CornerRadius = new CornerRadius(circle / 2), Background = end, Child = Ph.Icon(icon, circle * 0.45, Brushes.White) };
            DockPanel.SetDock(round, Side.Right);
            row.Children.Add(round);
        }
        var label = Label(text, font, Brushes.White, FontWeights.Bold);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        var b = new Button
        {
            Style = Ui.S("Shape"), Tag = new CornerRadius(height / 2), Height = height, Background = bg, Content = row, FocusVisualStyle = Ui.S("Focus"),
            Padding = new Thickness(padding, 0, icon != null ? gap : padding, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(b, text);
        b.Click += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return b;
    }

    /// <summary>One line of text that is cut with dots when it doesn't fit.</summary>
    public static TextBlock Label(string text, double size, Brush ink, FontWeight weight, double top = 0) => new()
    {
        Text = text, FontSize = size, Foreground = ink, FontWeight = weight, FontFamily = Theme.Font,
        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, top, 0, 0),
    };

    public static Ellipse Face(Brush picture, double size) => new() { Width = size, Height = size, Fill = picture, VerticalAlignment = VerticalAlignment.Center };

    public static void Slide(FrameworkElement e, double from)
    {
        if (!Motion) return;
        var t = new TranslateTransform();
        e.RenderTransform = t;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(220)));
    }

    /// <summary>A switch in the card's own colours, for a coloured card.</summary>
    public static Border Knob(bool on, Brush track, double width = 52, double height = 30)
    {
        double knob = height - 8;
        return new Border
        {
            Width = width, Height = height, CornerRadius = new CornerRadius(height / 2), Background = track,
            Child = new Ellipse
            {
                Width = knob, Height = knob, Fill = on ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(4, 0, 4, 0),
            },
        };
    }
}

/// <summary>What a game's card says and does right now, the same on the small card and the big one.</summary>
internal sealed record GameState(string Status, string Action, Geometry Icon, bool Enabled, string Tip)
{
    public static GameState Of(Game game)
    {
        bool boosted = Library.Boosted(game);
        if (game.HasSession && Net.NetSettings.Current.Launched is { } session)
        {
            if (session.StopRequested)
                return new("Closing", "Closing", Ph.Stop, true, "Laggy asked eFootball to close, like pressing Alt+F4. If the game asks you to confirm, answer it in the game. Stop asks again.");
            return session.SeenRunning
                ? new("In game", "Stop", Ph.Stop, true, "The boost stays on until the game closes, then goes back to how it was. Stop asks the game to close.")
                : new("Starting", "Stop", Ph.Stop, true, "Steam is starting eFootball. The boost stays on until the game closes. Launched it by mistake? Stop turns it all back off.");
        }
        if (!game.Installed) return new("Not found", "Play", Ph.Play, false, "The game's file isn't at " + game.Exe + " any more.");
        if (Library.Starting(game)) return new("Starting", "Starting", Ph.Play, false, "Windows is starting the game.");
        if (Library.Running(game) && !game.HasSession) return new("In game", "Playing", Ph.Play, false, "The game is already running.");
        string status = Library.Running(game) ? "In game" : "Ready to play";
        if (!boosted) return new(status, "Play", Ph.Play, true, "Starts the game as it is, with nothing changed.");
        if (TweakEngine.ReadOnly) return new(status, "Play", Ph.Play, true, "Laggy isn't running as administrator, so the game starts without the boost.");
        if (!game.HasSession) return new(status, "Boost and play", Ph.Play, true, "Frees memory and deletes old temporary files, then starts the game (not as administrator).");
        int first = GameLaunch.ProfileToTurnOn().Count;
        return new(status, "Boost and play", Ph.Play, true,
            "One click turns on Bandwidth Guard, the live match check, the timer hold and the game overlay, starts eFootball through Steam (not as administrator) and closes Laggy to the tray. "
            + (first > 0
                ? $"The first time it also turns on {first} setting{(first == 1 ? "" : "s")} from the eFootball profile, Madrid lock included (Undo profile on the Optimize tab)."
                : "Every match is recorded in a match report."));
    }

    public static string BoltTip(Game game) => Library.Boosted(game) ? "Boost is on when this game starts. Click to start it as it is." : "Boost is off for this game. Click to turn it on.";
    public static string PinTip(Game game) => Library.Pinned(game) ? "Kept first in your games. Click to let go." : "Keep this game first";
    public static string FpsTip(Game game) => game.Fps != null ? "Typical FPS in your last recorded match" : "Laggy has not measured this game yet";
}

/// <summary>One game in "Your games". A click on the card shows the game big.</summary>
internal sealed class GameCard : NotchCard
{
    public GameCard(Game game, Action settings) : base(31, 68, 14, Fade(game.Palette.Top, game.Palette.Bottom, 0.3, 0.72), shadow: true)
    {
        var p = game.Palette;
        var state = GameState.Of(game);
        Height = 323;
        if (game.Small != null) Art(new ImageBrush(game.Small) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center }, 0.08, 1, 0.07, 0.26, 0.46, 0.71);
        else Body.Children.Add(new Ellipse { Width = 84, Height = 84, Fill = game.AvatarBrush, Margin = new Thickness(0, 0, 0, 20), VerticalAlignment = VerticalAlignment.Center });

        // The whole card picks the game; the buttons on it do their own thing.
        var pick = new Button { Style = Ui.S("Shape"), Background = Brushes.Transparent, Tag = new CornerRadius(31), Focusable = true, ToolTip = null, FocusVisualStyle = Ui.S("Focus") };
        AutomationProperties.SetName(pick, "Show " + game.Name);
        pick.Click += (_, _) => Library.Select(game);
        Body.Children.Add(pick);

        var status = new DockPanel { Height = 16 };
        var seal = Ph.Icon(Ph.Seal, 11, p.Ink);
        seal.Margin = new Thickness(4, 1, 0, 0);
        seal.HorizontalAlignment = HorizontalAlignment.Left;
        var name = CardParts.Label(state.Status, 12, p.Ink, FontWeights.Bold);
        status.Children.Add(name);
        if (game.Installed) status.Children.Add(seal);
        var who = Ui.Stack(status, CardParts.Label(game.Played, 11, p.Mute, FontWeights.Medium));
        who.Margin = new Thickness(5, 0, 4, 0);
        who.VerticalAlignment = VerticalAlignment.Center;
        bool on = Library.Boosted(game);
        var bolt = CardParts.Round(Ph.Bolt, 36, 18, on ? Brushes.White : p.End, on ? p.Deep : Brushes.White, GameState.BoltTip(game), () => Library.FlipBoost(game));
        var top = new DockPanel { Margin = new Thickness(10, 18, 10, 0), Height = 36, VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(bolt, Side.Right);
        var face = CardParts.Face(game.AvatarBrush, 32);
        DockPanel.SetDock(face, Side.Left);
        top.Children.Add(face);
        top.Children.Add(bolt);
        top.Children.Add(who);
        who.IsHitTestVisible = face.IsHitTestVisible = false;
        Body.Children.Add(top);

        var sliders = CardParts.Round(Ph.Sliders, 36, 18, p.Deep, Brushes.White, "Settings while you play", settings);
        sliders.HorizontalAlignment = HorizontalAlignment.Right;
        sliders.VerticalAlignment = VerticalAlignment.Top;
        sliders.Margin = new Thickness(0, 59, 10, 0);
        Body.Children.Add(sliders);

        var words = Ui.Stack(CardParts.Label(game.Name, 20, p.Ink, FontWeights.Bold), CardParts.Label(game.Line, 13, p.Mute, FontWeights.SemiBold, -1));
        words.Margin = new Thickness(3, 0, 3, 9);
        words.IsHitTestVisible = false;
        var stat = new Border
        {
            Height = 36, CornerRadius = new CornerRadius(18), Background = p.Soft, Padding = new Thickness(6, 0, 6, 0), MinWidth = 51, Margin = new Thickness(0, 0, 5, 0),
            ToolTip = GameState.FpsTip(game), Child = new TextBlock { Text = game.Fps is { } f ? $"{f:0} fps" : "No fps", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center },
        };
        var play = CardParts.Pill(state.Action == "Boost and play" ? "Play" : state.Action, state.Icon, 36, 13, 11, p.Pill, p.End, () => _ = Library.PlayAsync(game));
        play.ToolTip = state.Tip;
        play.IsEnabled = state.Enabled;
        var pinned = Library.Pinned(game);
        var pin = CardParts.Round(pinned ? Ph.Bookmark : Ph.BookmarkLine, 36, 18, Brushes.White, p.Deep, GameState.PinTip(game), () => Library.FlipPin(game));
        pin.Margin = new Thickness(5, 0, 0, 0);
        var row = new DockPanel();
        DockPanel.SetDock(stat, Side.Left);
        DockPanel.SetDock(pin, Side.Right);
        row.Children.Add(stat);
        row.Children.Add(pin);
        row.Children.Add(play);
        var bottom = Ui.Stack(words, row);
        bottom.VerticalAlignment = VerticalAlignment.Bottom;
        bottom.Margin = new Thickness(11, 0, 11, 12);
        Body.Children.Add(bottom);

        // The card lifts under the pointer.
        var lift = new TranslateTransform();
        RenderTransform = lift;
        void Lift(double y)
        {
            if (CardParts.Motion) lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            else lift.Y = y;
        }
        MouseEnter += (_, _) => Lift(-6);
        MouseLeave += (_, _) => Lift(0);
    }
}

/// <summary>The banner art of the game shown big. Only the last game's full banner is kept in memory.</summary>
internal static class BigArt
{
    private static (int Id, System.Windows.Media.Imaging.BitmapSource? Image) _last;

    public static ImageBrush? Of(Game game)
    {
        if (game.AppId is not { } id) return null;
        if (_last.Id != id) _last = (id, GameArt.Hero(id));
        return _last.Image == null ? null : new ImageBrush(_last.Image) { Stretch = Stretch.UniformToFill };
    }

    /// <summary>Keeps the figure in the picture whatever shape the box has.</summary>
    public static void Follow(Rectangle box, ImageBrush brush, Func<double, Rect> crop) =>
        box.SizeChanged += (_, e) => { if (e.NewSize is { Width: > 1, Height: > 1 } s) brush.Viewbox = crop(s.Width / s.Height); };
}

/// <summary>The three helpers that run while a game is open, as switches under a card's sliders button.</summary>
internal static class SessionSwitches
{
    private static Net.NetSettings N => Net.NetSettings.Current;
    private static AppSettings S => AppSettings.Current;

    public static Popup Open(FrameworkElement anchor, Game game, MainWindow window)
    {
        var popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, VerticalOffset = 10, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade };
        var ink = Theme.OnAccent;
        var list = new StackPanel();
        void Row(string name, string tip, bool on, Func<bool, Task> set)
        {
            var toggle = Ui.Switch(on, _ => { });
            toggle.IsHitTestVisible = false;
            toggle.Focusable = false;
            var line = Ui.TwoCol(CardParts.Label(name, 16, ink, FontWeights.Bold), toggle);
            var b = new Button { Style = Ui.S("Shape"), Tag = new CornerRadius(18), Height = 50, Background = Brushes.Transparent, Content = line, Padding = new Thickness(10, 0, 10, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = tip, FocusVisualStyle = Ui.S("Focus"), IsEnabled = !TweakEngine.ReadOnly };
            AutomationProperties.SetName(b, name);
            b.Click += async (_, _) =>
            {
                bool want = toggle.IsChecked != true;
                toggle.IsChecked = want;
                await set(want);
            };
            list.Children.Add(b);
        }
        Row("Bandwidth Guard", "Keeps other apps from filling your upload while a game runs.", N.GuardEnabled, GuardAsync);
        Row("Live match check", "Pings the router, your provider and the game server during a match, and records it.", N.LiveEnabled, on =>
        {
            N.LiveEnabled = on;
            N.Save();
            Net.NetServices.Live.Apply();
            Log.Write("Live monitor " + (on ? "enabled" : "disabled"));
            return Task.CompletedTask;
        });
        Row("Timer hold", "Windows wakes up every 0.5 ms instead of 15.6 ms.", S.HoldTimer, on =>
        {
            S.HoldTimer = on;
            S.Save();
            Booster.Apply();
            return Task.CompletedTask;
        });
        var more = new Button { Style = Ui.S("Shape"), Tag = new CornerRadius(22), Height = 44, Background = ink, Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.Bold, Content = "Boosts for " + game.Name, Margin = new Thickness(0, 8, 0, 0), FocusVisualStyle = Ui.S("Focus") };
        more.Click += (_, _) =>
        {
            popup.IsOpen = false;
            Library.Select(game);
            window.NavigateTo("Game Booster");
        };
        list.Children.Add(more);
        popup.Child = new Border
        {
            Width = 292, Padding = new Thickness(12), Margin = new Thickness(20), CornerRadius = new CornerRadius(32), Background = Brushes.White, Child = list,
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 10, Direction = 270, Opacity = 0.4, Color = Color.FromRgb(0x14, 0x0C, 0x1C) },
        };
        TextElement.SetFontFamily(popup.Child, Theme.Font);
        popup.IsOpen = true;
        return popup;
    }

    private static async Task GuardAsync(bool on)
    {
        if (on)
        {
            await Hub.SafetyNet();
            if (Net.GuardCheckResult.Load() is not { Mode: not Net.GuardMode.Unknown })
                Dialog.Info("Run the Guard check once",
                    "The Guard is on, but Laggy hasn't tested yet how Windows limits upload on this PC. Run the Guard check in Network Optimizer, on the Guard tab, once with no game open (about 40 seconds).");
        }
        N.GuardEnabled = on;
        N.Save();
        Net.NetServices.Guard.Apply();
        Log.Write("Bandwidth Guard " + (on ? "enabled" : "disabled"));
    }
}

/// <summary>
/// Home and Game Booster: a column of cards on the left and one tall card on the right, drawn at the size they were
/// designed (1200 x 812) and scaled to the window. A narrow window puts the tall card under the column.
/// </summary>
public abstract class StagePage : PageBase
{
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    private readonly Grid _stage = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly ScaleTransform _scale = new();
    protected readonly Border Left = new(), Tall = new();
    private bool _shown, _stale = true;

    public override bool ScrollsItself => true;
    public override bool Immersive => true;
    public override bool Launcher => true;
    public override ScrollViewer? OwnScroller => _scroll;

    /// <summary>The left column's width and height in design units.</summary>
    protected double LeftWidth { get; private set; } = 610;
    protected double StageHeight { get; private set; } = 812;

    protected override FrameworkElement Build()
    {
        _stage.LayoutTransform = _scale;
        _stage.Children.Add(Left);
        _stage.Children.Add(Tall);
        _scroll.Content = _stage;
        _scroll.SizeChanged += (_, _) => Fit();
        Library.Changed += () =>
        {
            _stale = true;
            if (_shown) Redraw();
        };
        return _scroll;
    }

    public override void Shown()
    {
        _shown = true;
        if (_stale) Redraw();
        Library.Refresh();
    }

    public override void Hidden() => _shown = false;

    private void Redraw()
    {
        _stale = false;
        Draw();
    }

    /// <summary>Draws both parts again from <see cref="Library"/> and the current size.</summary>
    protected abstract void Draw();

    private void Fit()
    {
        const double top = 13, bottom = 25;
        double w = _scroll.ActualWidth, h = _scroll.ActualHeight;
        if (w < 50 || h < 50) return;
        double edge = w < 900 ? 22 : MainWindow.Edge;
        w -= edge;
        double s = Math.Clamp((h - top - bottom - 1) / 812, 0.72, 1.4), width = w / s;
        if (width < 1090)
        {
            s = Math.Max(w / 1090, 0.72);
            width = w / s;
        }
        bool one = width < 1000;
        if (one)
        {
            s = Math.Clamp(w / 610, 0.72, 1.1);
            width = w / s;
        }
        double left = one ? width : 610 + (width - 1200) * 0.5, height = one ? 812 : Math.Max(812, Math.Floor((h - top - bottom) / s) - 1);
        _scale.ScaleX = _scale.ScaleY = s;
        _stage.Margin = new Thickness(0, top / s, 0, bottom / s);
        _stage.Width = width;
        _stage.ColumnDefinitions.Clear();
        _stage.RowDefinitions.Clear();
        if (one)
        {
            _stage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _stage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _stage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(Tall, 0);
            Grid.SetRow(Tall, 1);
            Tall.Margin = new Thickness(0, 40, 0, 0);
            Tall.Height = 812;
            Left.Height = double.NaN;
        }
        else
        {
            _stage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(left) });
            _stage.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(Tall, 1);
            Grid.SetRow(Tall, 0);
            Tall.Margin = new Thickness(55, 0, 0, 0);
            Tall.Height = Left.Height = height;
        }
        if (Math.Abs(left - LeftWidth) < 0.5 && Math.Abs(height - StageHeight) < 0.5 && !_stale) return;
        (LeftWidth, StageHeight) = (left, height);
        if (_shown) Redraw();
        else _stale = true;
    }

    protected static TextBlock Heading(string text) => new() { Text = text, FontSize = 30, FontWeight = FontWeights.Bold, Foreground = Theme.Fg, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>The grey panel under the cards.</summary>
    private protected static NotchCard PanelBox(double height = double.NaN) => new(44, 0, 0, Theme.Group) { Height = height };

    private protected static NotchCard TallCard(Game? game) => new(62, 188, 31, game == null ? Theme.Group : NotchCard.Fade(game.Palette.Top, game.Palette.Bottom, 0.3, 0.72));
}
