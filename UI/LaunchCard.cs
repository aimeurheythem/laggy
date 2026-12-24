using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Laggy.Net;

namespace Laggy;

/// <summary>
/// The Dashboard's eFootball card: one click gets the PC ready and starts the game (see <see cref="GameLaunch"/>), and the
/// same button turns into Stop while the game starts or runs. Three chips show the session settings, lit while they're on.
/// While the game runs, the card turns into a mown football pitch.
/// Motion, almost all inside the button: a sheen crosses it while it waits. A click fills it with light while Laggy gets
/// the PC ready; when the game starts, a shockwave and a flash spread, sparks burst from the play icon, speed lines cross,
/// the icon shoots off to the right and Stop slides in, then the chips light up one after another. When the game appears,
/// the pitch wipes in from the left. Every loop stops while the card isn't on screen, nothing moves during a match, and
/// Windows' "Animation effects" setting turns all of it off.
/// </summary>
internal sealed class LaunchCard : Border
{
    private enum State { None, Ready, Starting, Running, Closing, Blocked }

    private const double ButtonWidth = 232, ButtonHeight = 54;
    private const string Play = "", Spinner = "", StopGlyph = "";
    private static readonly IEasingFunction Out = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 };
    private static readonly IEasingFunction In = new QuadraticEase { EasingMode = EasingMode.EaseIn };
    private static readonly Color White = Colors.White;
    private static readonly Color OnAccent = Theme.OnAccent.Color;
    private static readonly Color PitchInk = Color.FromRgb(0x0E, 0x3B, 0x1E);
    private static readonly Color StopRed = Color.FromRgb(0xC4, 0x2B, 0x1C);

    private readonly TextBlock _title, _status, _text, _label, _icon, _ghostIcon, _ghostLabel;
    private readonly Ellipse _dot, _ripple, _shock;
    private readonly Ellipse[] _sparks;
    private readonly Rectangle _charge;
    private readonly Rectangle[] _streaks;
    private readonly StackPanel _content;
    private readonly Canvas _fx;
    private readonly Border _pitch;
    private readonly GradientStop _wipeEdge = new(Colors.Black, 1), _wipeFade = new(Colors.Transparent, 1.2);
    private readonly Button _button;
    private readonly SolidColorBrush _faceBg = new(Theme.AccentColor), _faceFg = new(OnAccent), _iconFg = new(OnAccent),
        _titleFg = new(Theme.Fg.Color), _textFg = new(Theme.Sub.Color), _dotBrush = new(Theme.Dim.Color), _pillBg = new(Theme.Control.Color);
    private readonly TranslateTransform _sheenMove = new(-120, 0), _iconMove = new(), _contentMove = new(), _ghostIconMove = new(), _ghostLabelMove = new();
    private readonly RotateTransform _iconTurn = new();
    private readonly ScaleTransform _press = new(1, 1), _chargeFill = new(0, 1), _rippleScale = new(0, 0), _shockScale = new(0, 0),
        _ghostStretch = new(1, 1), _titlePop = new(1, 1);
    private readonly Chip[] _chips;
    private Color _faceBase = Theme.AccentColor;
    private DateTime _armedAt;
    private State _state;

    public LaunchCard()
    {
        Background = Theme.Group;
        CornerRadius = new CornerRadius(8);
        Margin = new Thickness(6);

        // Left: name and status, what one click does, and the session settings.
        _title = new TextBlock
        {
            Text = "eFootball", FontFamily = Theme.Display, FontSize = 28, FontWeight = FontWeights.SemiBold,
            Foreground = _titleFg, VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = _titlePop, RenderTransformOrigin = new Point(0, 0.5),
        };
        _dot = new Ellipse { Width = 7, Height = 7, Fill = _dotBrush, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        _status = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = _titleFg, VerticalAlignment = VerticalAlignment.Center };
        var pill = new Border
        {
            Background = _pillBg, CornerRadius = new CornerRadius(11), Padding = new Thickness(9, 3, 11, 4),
            Margin = new Thickness(14, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = Row(_dot, _status),
        };
        _text = new TextBlock
        {
            FontSize = 13, Foreground = _textFg, TextWrapping = TextWrapping.Wrap, LineHeight = 19,
            Margin = new Thickness(0, 6, 0, 0), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left,
        };
        _chips =
        [
            new Chip("", "Bandwidth Guard"),
            new Chip("", "Live match check"),
            new Chip("", "Timer hold"),
        ];
        var chips = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        foreach (var c in _chips) chips.Children.Add(c);
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
        left.Children.Add(Row(_title, pill));
        left.Children.Add(_text);
        left.Children.Add(chips);

        // Right: the button. Everything it draws stays inside its own rounded face.
        _icon = new TextBlock
        {
            FontFamily = Theme.Icons, FontSize = 15, Foreground = _iconFg, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 11, 0), RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { _iconTurn, _iconMove } },
        };
        _label = new TextBlock
        {
            FontFamily = Theme.Display, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = _faceFg,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _content = Row(_icon, _label);
        _content.HorizontalAlignment = HorizontalAlignment.Center;
        _content.VerticalAlignment = VerticalAlignment.Center;
        _content.RenderTransform = _contentMove;

        _charge = new Rectangle
        {
            IsHitTestVisible = false, RenderTransform = _chargeFill, RenderTransformOrigin = new Point(0, 0.5), Opacity = 0,
            Fill = new LinearGradientBrush([new GradientStop(Alpha(White, 0x0C), 0), new GradientStop(Alpha(White, 0x34), 0.9), new GradientStop(Alpha(White, 0x90), 1)], new Point(0, 0.5), new Point(1, 0.5)),
        };
        var sheen = new Rectangle
        {
            Width = 64, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false,
            Fill = new LinearGradientBrush([new GradientStop(Alpha(White, 0), 0), new GradientStop(Alpha(White, 0x5C), 0.5), new GradientStop(Alpha(White, 0), 1)], new Point(0, 0.5), new Point(1, 0.5)),
            RenderTransform = new TransformGroup { Children = { new SkewTransform(-22, 0), _sheenMove } },
        };
        _ripple = Centered(new Ellipse { Width = ButtonWidth * 1.3, Height = ButtonWidth * 1.3, Fill = new SolidColorBrush(Alpha(White, 0x80)) }, _rippleScale);
        _shock = Centered(new Ellipse { Width = ButtonWidth * 1.1, Height = ButtonWidth * 1.1, Stroke = new SolidColorBrush(White), StrokeThickness = 3 }, _shockScale);

        // The effects layer: speed lines, sparks, and the outgoing icon and label, placed where the real ones were.
        _fx = new Canvas { IsHitTestVisible = false };
        _streaks = [Streak(9, 44), Streak(18, 70), Streak(27, 96), Streak(36, 58), Streak(45, 38)];
        foreach (var s in _streaks) _fx.Children.Add(s);
        _sparks = Enumerable.Range(0, 12).Select(i => new Ellipse
        {
            Width = i % 3 == 0 ? 6 : 4, Height = i % 3 == 0 ? 6 : 4, Fill = new SolidColorBrush(White), Opacity = 0,
            RenderTransform = new TranslateTransform(),
        }).ToArray();
        foreach (var s in _sparks) _fx.Children.Add(s);
        _ghostIcon = new TextBlock
        {
            Text = Play, FontFamily = Theme.Icons, FontSize = 15, Foreground = new SolidColorBrush(OnAccent), Opacity = 0,
            RenderTransformOrigin = new Point(0, 0.5), RenderTransform = new TransformGroup { Children = { _ghostStretch, _ghostIconMove } },
        };
        _ghostLabel = new TextBlock
        {
            FontFamily = Theme.Display, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(OnAccent), Opacity = 0,
            RenderTransform = _ghostLabelMove,
        };
        _fx.Children.Add(_ghostIcon);
        _fx.Children.Add(_ghostLabel);

        var inside = new Grid { Clip = new RectangleGeometry(new Rect(0, 0, ButtonWidth, ButtonHeight), 6, 6) };
        foreach (var layer in new UIElement[] { _charge, sheen, _ripple, _shock, _fx, _content }) inside.Children.Add(layer);
        var face = new Border
        {
            Width = ButtonWidth, Height = ButtonHeight, CornerRadius = new CornerRadius(6), Background = _faceBg,
            Child = inside, RenderTransform = _press, RenderTransformOrigin = new Point(0.5, 0.5),
        };
        _button = LaunchButton(face);
        _button.HorizontalAlignment = HorizontalAlignment.Center;
        _button.VerticalAlignment = VerticalAlignment.Center;

        var grid = new Grid { MinHeight = 118, Margin = new Thickness(24, 20, 24, 20) };
        var side = new ColumnDefinition { Width = new GridLength(272) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(side);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(_button, 1);
        grid.Children.Add(left);
        grid.Children.Add(_button);

        // The in-game background: a mown pitch, green with light and dark stripes. Still once it's in, so nothing redraws during a match.
        _pitch = new Border
        {
            CornerRadius = new CornerRadius(8), Opacity = 0, IsHitTestVisible = false,
            Background = new LinearGradientBrush(Color.FromRgb(0x2A, 0x93, 0x48), Color.FromRgb(0x14, 0x62, 0x2C), new Point(0, 0), new Point(1, 1)),
            Child = new Rectangle
            {
                RadiusX = 8, RadiusY = 8,
                Fill = new LinearGradientBrush([new GradientStop(Alpha(White, 0x12), 0), new GradientStop(Alpha(White, 0x12), 0.5), new GradientStop(Colors.Transparent, 0.5), new GradientStop(Colors.Transparent, 1)],
                    new Point(0, 0), new Point(112, 0)) { MappingMode = BrushMappingMode.Absolute, SpreadMethod = GradientSpreadMethod.Repeat },
            },
            OpacityMask = new LinearGradientBrush([_wipeEdge, _wipeFade], new Point(0, 0.5), new Point(1, 0.5)),
        };
        var layers = new Grid();
        if (Art() is { } art) layers.Children.Add(art);
        layers.Children.Add(_pitch);
        layers.Children.Add(grid);
        Child = layers;

        // Side by side when there's room; on a narrow window the button goes under the text, on the left.
        bool? narrow = null;
        SizeChanged += (_, e) =>
        {
            bool n = e.NewSize.Width < 640;
            if (n == narrow) return;
            narrow = n;
            side.Width = new GridLength(n ? 0 : 272);
            left.Margin = new Thickness(0, 0, n ? 0 : 20, 0);
            Grid.SetRow(_button, n ? 1 : 0);
            Grid.SetColumn(_button, n ? 0 : 1);
            Grid.SetColumnSpan(_button, n ? 2 : 1);
            _button.HorizontalAlignment = n ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            _button.Margin = new Thickness(0, n ? 18 : 0, 0, 0);
        };

        IsVisibleChanged += (_, _) => Loops();
    }

    private static bool Motion => SystemParameters.ClientAreaAnimation;

    /// <summary>
    /// The game's own banner (from the player's Steam cache) behind the card, cropped to its rounded corners. It sits to the
    /// right, under the button; a scrim in the card's colour keeps the left half solid so the text reads as before. The pitch
    /// still wipes over it when the game runs. Null without the art: the card stays plain.
    /// </summary>
    private static UIElement? Art()
    {
        if (GameArt.AppId(GameLaunch.Game?.Launch) is not { } id || GameArt.Hero(id) is not { } hero) return null;
        var bg = Theme.Group.Color;
        var art = new Grid { IsHitTestVisible = false };
        art.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new ImageBrush(hero) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Right, AlignmentY = AlignmentY.Center },
        });
        art.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new LinearGradientBrush(
                [new GradientStop(bg, 0), new GradientStop(bg, 0.5), new GradientStop(Alpha(bg, 0xC8), 0.64), new GradientStop(Alpha(bg, 0x38), 1)],
                new Point(0, 0.5), new Point(1, 0.5)),
        });
        // A soft floor so the chips and the button's edge sit on the card, not on the art's brightest pixels.
        art.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new LinearGradientBrush([new GradientStop(Alpha(bg, 0), 0.45), new GradientStop(Alpha(bg, 0x90), 1)], new Point(0.5, 0), new Point(0.5, 1)),
        });
        if (Motion)
        {
            art.Opacity = 0;
            art.Loaded += (_, _) => art.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(700)) { EasingFunction = Out });
        }
        return art;
    }

    /// <summary>Shows the current state: call when the page is shown and when a launch starts, changes or ends.</summary>
    public void Update()
    {
        var session = NetSettings.Current.Launched;
        string? blocked = GameLaunch.Blocked;
        var state = blocked != null ? State.Blocked
            : session == null ? State.Ready
            : session.StopRequested ? State.Closing
            : session.SeenRunning ? State.Running
            : State.Starting;
        bool animate = Motion && IsVisible && _state != State.None;
        bool launched = animate && _state is State.Ready && state is State.Starting or State.Running;
        bool pitch = session is { SeenRunning: true };
        if (_state is State.Ready && state is State.Starting) _armedAt = DateTime.Now.AddSeconds(1.2); // a double click doesn't stop it

        // The chips show what is on right now, whoever turned it on.
        var n = NetSettings.Current;
        bool[] on = [n.GuardEnabled, n.LiveEnabled, AppSettings.Current.HoldTimer];
        for (int i = 0; i < _chips.Length; i++)
            _chips[i].Set(on[i], pitch, animate, launched ? TimeSpan.FromMilliseconds(480 + 110 * i) : TimeSpan.Zero);

        // Before the label changes: the outgoing icon and label are copied where they stand.
        if (launched) KickOff();
        Pitch(pitch, animate);

        switch (state)
        {
            case State.Blocked:
                Status("Unavailable", Theme.Caution.Color, pitch);
                _text.Text = blocked;
                Face("Boost and play", Play, Theme.Control.Color, Theme.Dim.Color, Theme.Dim.Color, clickable: false, animate);
                break;
            case State.Ready:
                int first = GameLaunch.ProfileToTurnOn().Count;
                Status("Ready", Theme.Good.Color, pitch);
                _text.Text = "One click turns on everything below and the game overlay, starts eFootball through Steam (not as administrator) and closes Laggy to the tray. "
                    + (first > 0
                        ? $"The first time it also turns on {first} setting{(first == 1 ? "" : "s")} from the eFootball profile, Madrid lock included (Undo profile on the Optimize tab)."
                        : "Every match is recorded in a match report.");
                Face("Boost and play", Play, Theme.AccentColor, OnAccent, OnAccent, clickable: true, animate);
                break;
            case State.Starting:
                Status("Starting", Theme.Caution.Color, pitch);
                _text.Text = "Steam is starting eFootball. Everything below stays on until the game closes. Launched it by mistake? Stop turns it all back off.";
                Face("Stop", StopGlyph, Theme.Control.Color, Theme.Fg.Color, Theme.Critical.Color, clickable: true, animate);
                break;
            case State.Running:
                Status("In game", White, pitch);
                _text.Text = "Everything below stays on until the game closes, then goes back to how it was. "
                    + "The Live tab shows whether each match is peer to peer, a relay or a Konami server.";
                Face("Stop", StopGlyph, White, PitchInk, StopRed, clickable: true, animate);
                break;
            case State.Closing:
                Status("Closing", pitch ? White : Theme.Caution.Color, pitch);
                _text.Text = "Laggy asked eFootball to close, like pressing Alt+F4. If the game asks you to confirm, answer it in the game. Stop asks again.";
                Face("Closing…", Spinner, pitch ? White : Theme.Control.Color, pitch ? PitchInk : Theme.Fg.Color, pitch ? PitchInk : Theme.Fg.Color, clickable: true, animate);
                break;
        }
        AutomationProperties.SetHelpText(_button, _text.Text);

        _state = state;
        Loops();
    }

    private void Status(string text, Color dot, bool pitch)
    {
        bool animate = Motion && IsVisible;
        _status.Text = text;
        Paint(_dotBrush, dot, animate);
        Paint(_pillBg, pitch ? Alpha(White, 0x2E) : Alpha(dot, 0x29), animate);
    }

    private void Face(string label, string glyph, Color bg, Color fg, Color icon, bool clickable, bool animate)
    {
        _label.Text = label;
        _icon.Text = glyph;
        AutomationProperties.SetName(_button, label == "Stop" ? "Stop eFootball" : label);
        _faceBase = bg;
        Paint(_faceBg, _button.IsMouseOver && clickable ? Lighter(bg) : bg, animate);
        Paint(_faceFg, fg, animate);
        Paint(_iconFg, icon, animate);
        _button.IsHitTestVisible = clickable;
        _button.Focusable = clickable;
        _button.Cursor = clickable ? Cursors.Hand : null;
    }

    /// <summary>The pitch background: wipes in from the left when the game appears, fades out when it closes.</summary>
    private void Pitch(bool show, bool animate)
    {
        var ms = (double v) => TimeSpan.FromMilliseconds(v);
        bool shown = _pitch.Opacity > 0.5;
        Paint(_titleFg, show ? White : Theme.Fg.Color, animate);
        Paint(_textFg, show ? Alpha(White, 0xE6) : Theme.Sub.Color, animate);
        if (show == shown) return;
        if (!animate)
        {
            _pitch.BeginAnimation(OpacityProperty, null);
            _pitch.Opacity = show ? 1 : 0;
            _wipeEdge.BeginAnimation(GradientStop.OffsetProperty, null);
            _wipeFade.BeginAnimation(GradientStop.OffsetProperty, null);
            return;
        }
        if (show)
        {
            _pitch.BeginAnimation(OpacityProperty, null);
            _pitch.Opacity = 1;
            _wipeEdge.BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(-0.25, 1, ms(950)) { EasingFunction = Out });
            _wipeFade.BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(0, 1.25, ms(950)) { EasingFunction = Out });
            var pop = new DoubleAnimation(1.08, 1, ms(600)) { BeginTime = ms(250), EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } };
            _titlePop.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            _titlePop.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }
        else _pitch.BeginAnimation(OpacityProperty, new DoubleAnimation(0, ms(450)) { EasingFunction = Out });
    }

    /// <summary>While Laggy gets the PC ready (a restore point can take a while): light fills the button and glints run through it.</summary>
    private void Charge()
    {
        _charge.BeginAnimation(OpacityProperty, null);
        _charge.Opacity = 1;
        _chargeFill.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0, 0.9, TimeSpan.FromSeconds(1.8))
            { EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 3 } });
        _sheenMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-120, ButtonWidth + 40, TimeSpan.FromMilliseconds(650))
            { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } });
    }

    /// <summary>The fill finishes and fades when the game was started, or drains back when the launch was cancelled.</summary>
    private void Discharge(bool launched)
    {
        if (launched)
        {
            _chargeFill.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)) { EasingFunction = Out });
            _charge.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(500)) { BeginTime = TimeSpan.FromMilliseconds(160), EasingFunction = Out });
        }
        else _chargeFill.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(320)) { EasingFunction = Out });
        Loops();
    }

    /// <summary>
    /// The kick-off, inside the button: a shockwave and a flash spread from the centre, sparks burst from the play icon,
    /// speed lines cross, the icon shoots off to the right while the label lifts away, the button springs back, and the
    /// new label slides in from below.
    /// </summary>
    private void KickOff()
    {
        static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

        // Copies of the outgoing icon and label, exactly where the real ones stand.
        var iconAt = _icon.TranslatePoint(new Point(0, 0), _fx);
        var labelAt = _label.TranslatePoint(new Point(0, 0), _fx);
        _ghostLabel.Text = _label.Text;
        Canvas.SetLeft(_ghostIcon, iconAt.X);
        Canvas.SetTop(_ghostIcon, iconAt.Y);
        Canvas.SetLeft(_ghostLabel, labelAt.X);
        Canvas.SetTop(_ghostLabel, labelAt.Y);
        _ghostIcon.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, Ms(380)) { EasingFunction = In });
        _ghostIconMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, ButtonWidth, Ms(380)) { EasingFunction = In });
        _ghostStretch.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 2.8, Ms(380)) { EasingFunction = In });
        _ghostLabel.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, Ms(200)));
        _ghostLabelMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -18, Ms(260)) { EasingFunction = Out });

        // Shockwave and flash.
        _shock.BeginAnimation(OpacityProperty, new DoubleAnimation(0.9, 0, Ms(620)) { EasingFunction = Out });
        _shockScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.08, 1, Ms(620)) { EasingFunction = Out });
        _shockScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.08, 1, Ms(620)) { EasingFunction = Out });
        _ripple.BeginAnimation(OpacityProperty, new DoubleAnimation(0.6, 0, Ms(700)) { EasingFunction = Out });
        _rippleScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.05, 1, Ms(700)) { EasingFunction = Out });
        _rippleScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.05, 1, Ms(700)) { EasingFunction = Out });

        // Sparks: out from the icon in a ring, each its own distance.
        var center = new Point(iconAt.X + 7, iconAt.Y + 9);
        for (int i = 0; i < _sparks.Length; i++)
        {
            var spark = _sparks[i];
            double angle = i * Math.PI * 2 / _sparks.Length + (i % 2 == 0 ? 0.15 : -0.1);
            double dist = 34 + (i * 37 % 5) * 9;
            Canvas.SetLeft(spark, center.X - spark.Width / 2);
            Canvas.SetTop(spark, center.Y - spark.Height / 2);
            var move = (TranslateTransform)spark.RenderTransform;
            var d = Ms(520 + i % 3 * 60);
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, Math.Cos(angle) * dist * 1.6, d) { EasingFunction = Out });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, Math.Sin(angle) * dist * 0.7, d) { EasingFunction = Out });
            spark.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, d) { EasingFunction = In });
        }

        // Speed lines, staggered.
        for (int i = 0; i < _streaks.Length; i++)
            ((TranslateTransform)_streaks[i].RenderTransform).BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0, ButtonWidth + 140, Ms(340 + i % 2 * 80)) { BeginTime = Ms(30 + 45 * i), EasingFunction = In });

        // The spring back from the press.
        var spring = new DoubleAnimation(0.94, 1, Ms(560)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.7 } };
        _press.BeginAnimation(ScaleTransform.ScaleXProperty, spring);
        _press.BeginAnimation(ScaleTransform.ScaleYProperty, spring);

        // The new label: hidden until the old one is gone, then up from below.
        _content.BeginAnimation(OpacityProperty, Delayed(0, 1, 300, 760));
        _contentMove.BeginAnimation(TranslateTransform.YProperty, Delayed(20, 0, 300, 760));
    }

    /// <summary>Holds <paramref name="from"/> until <paramref name="delay"/> ms, then eases to <paramref name="to"/> by <paramref name="end"/> ms.</summary>
    private static DoubleAnimationUsingKeyFrames Delayed(double from, double to, double delay, double end)
    {
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(end) };
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(end)), Out));
        return a;
    }

    /// <summary>Starts the loop the current state has (sheen, spinner, pulse) and stops the others.</summary>
    private void Loops()
    {
        bool run = Motion && IsVisible;

        if (run && _state == State.Ready)
        {
            var sweep = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(4.2), RepeatBehavior = RepeatBehavior.Forever };
            sweep.KeyFrames.Add(new DiscreteDoubleKeyFrame(-120, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            sweep.KeyFrames.Add(new DiscreteDoubleKeyFrame(-120, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.6))));
            sweep.KeyFrames.Add(new EasingDoubleKeyFrame(ButtonWidth + 40, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.5)),
                new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
            _sheenMove.BeginAnimation(TranslateTransform.XProperty, sweep);
        }
        else _sheenMove.BeginAnimation(TranslateTransform.XProperty, null);

        // Not while the game runs: nothing redraws during a match.
        if (run && _state is State.Starting or State.Closing && !(NetSettings.Current.Launched?.SeenRunning ?? false))
        {
            var pulse = new DoubleAnimation(1, 0.3, TimeSpan.FromSeconds(0.9)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
            Timeline.SetDesiredFrameRate(pulse, 30);
            _dot.BeginAnimation(OpacityProperty, pulse);
        }
        else _dot.BeginAnimation(OpacityProperty, null);

        if (run && _state == State.Closing && !(NetSettings.Current.Launched?.SeenRunning ?? false))
            _iconTurn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
        else _iconTurn.BeginAnimation(RotateTransform.AngleProperty, null);
    }

    private Button LaunchButton(Border face)
    {
        // A plain template: the face draws every state itself.
        var template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        var button = new Button
        {
            Template = template, Content = face, Cursor = Cursors.Hand,
            FocusVisualStyle = (Style)Application.Current.FindResource("Focus"),
        };
        button.Click += async (_, _) =>
        {
            if (_state is State.Starting or State.Running or State.Closing)
            {
                if (DateTime.Now >= _armedAt) await GameLaunch.StopAsync();
                return;
            }
            bool fresh = Motion && _state == State.Ready;
            if (fresh) Charge();
            try { await GameLaunch.LaunchAsync(); }
            finally { if (fresh) Discharge(GameLaunch.Active); }
        };
        button.MouseEnter += (_, _) => Hover(true);
        button.MouseLeave += (_, _) => { Hover(false); Press(1); };
        button.PreviewMouseLeftButtonDown += (_, _) => Press(0.95);
        button.PreviewMouseLeftButtonUp += (_, _) => Press(1);
        return button;

        void Hover(bool over)
        {
            if (!button.IsHitTestVisible) return;
            Paint(_faceBg, over ? Lighter(_faceBase) : _faceBase, Motion);
            if (Motion) _iconMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(over ? 3 : 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = Out });
        }

        void Press(double scale)
        {
            if (!Motion) return;
            var d = TimeSpan.FromMilliseconds(scale < 1 ? 90 : 260);
            _press.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale, d) { EasingFunction = Out });
            _press.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale, d) { EasingFunction = Out });
        }
    }

    /// <summary>An effect centred on the button and allowed to be larger than it (the face's rounded clip still cuts it).</summary>
    private static Ellipse Centered(Ellipse e, ScaleTransform scale)
    {
        e.Opacity = 0;
        e.IsHitTestVisible = false;
        e.HorizontalAlignment = HorizontalAlignment.Center;
        e.VerticalAlignment = VerticalAlignment.Center;
        e.Margin = new Thickness(-ButtonWidth);
        e.RenderTransform = scale;
        e.RenderTransformOrigin = new Point(0.5, 0.5);
        return e;
    }

    /// <summary>A speed line: a thin streak waiting off the button's left edge.</summary>
    private static Rectangle Streak(double y, double width)
    {
        var r = new Rectangle
        {
            Width = width, Height = 2, RadiusX = 1, RadiusY = 1, RenderTransform = new TranslateTransform(),
            Fill = new LinearGradientBrush(Alpha(White, 0), Alpha(White, 0xC0), 0),
        };
        Canvas.SetLeft(r, -width - 20);
        Canvas.SetTop(r, y);
        return r;
    }

    private static StackPanel Row(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    private static Color Alpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    private static Color Lighter(Color c) => Color.FromRgb(
        (byte)(c.R + (255 - c.R) * 0.12), (byte)(c.G + (255 - c.G) * 0.12), (byte)(c.B + (255 - c.B) * 0.12));

    private static void Paint(SolidColorBrush brush, Color color, bool animate, TimeSpan delay = default)
    {
        if (animate)
            brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(color, TimeSpan.FromMilliseconds(260)) { BeginTime = delay, EasingFunction = Out });
        else
        {
            brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            brush.Color = color;
        }
    }

    /// <summary>One session setting: icon and name, lit while on; white on the pitch.</summary>
    private sealed class Chip : Border
    {
        private readonly string _name;
        private readonly SolidColorBrush _bg = new(Theme.Control.Color), _fg = new(Theme.Dim.Color), _iconFg = new(Theme.Dim.Color);
        private readonly ScaleTransform _scale = new(1, 1);
        private (bool On, bool Pitch)? _shown;

        public Chip(string glyph, string name)
        {
            _name = name;
            Background = _bg;
            CornerRadius = new CornerRadius(13);
            Padding = new Thickness(10, 4, 12, 5);
            Margin = new Thickness(0, 0, 8, 6);
            RenderTransform = _scale;
            RenderTransformOrigin = new Point(0.5, 0.5);
            var icon = new TextBlock { Text = glyph, FontFamily = Theme.Icons, FontSize = 12, Foreground = _iconFg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) };
            var text = new TextBlock { Text = name, FontSize = 12, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center };
            Child = Row(icon, text);
        }

        public void Set(bool on, bool pitch, bool animate, TimeSpan delay)
        {
            if (_shown == (on, pitch)) return;
            animate &= _shown != null;
            bool lit = on && _shown?.On == false;
            _shown = (on, pitch);
            ToolTip = $"{_name}: {(on ? "on" : "off")}";
            AutomationProperties.SetName(this, (string)ToolTip);
            var (bg, fg, icon) = (on, pitch) switch
            {
                (true, true) => (Alpha(White, 0x33), White, White),
                (false, true) => (Alpha(White, 0x14), Alpha(White, 0xB0), Alpha(White, 0xB0)),
                (true, false) => (Theme.AccentSoft.Color, Theme.Fg.Color, Theme.AccentColor),
                _ => (Theme.Control.Color, Theme.Dim.Color, Theme.Dim.Color),
            };
            Paint(_bg, bg, animate, delay);
            Paint(_fg, fg, animate, delay);
            Paint(_iconFg, icon, animate, delay);
            if (animate && lit)
            {
                var pop = new DoubleAnimation(0.88, 1, TimeSpan.FromMilliseconds(460)) { BeginTime = delay, EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 } };
                _scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }
        }
    }
}
