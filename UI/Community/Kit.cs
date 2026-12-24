using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Laggy.Community;

namespace Laggy;

/// <summary>
/// Building blocks of the Community page: avatars, icon buttons, cards, pictures that load in place, the picture
/// viewer and the video player. One look throughout: graphite cards with 12 px corners, pills for small controls,
/// the Windows accent for the one thing that matters on each control.
/// </summary>
internal static class Kit
{
    // Segoe Fluent Icons code points.
    public const string GHeart = "", GHeartFill = "", GComment = "", GPhoto = "", GVideo = "",
        GQuestion = "", GMore = "", GSearch = "", GSend = "", GClose = "", GPlay = "",
        GPause = "", GMute = "", GVolume = "", GLink = "", GShield = "", GBell = "",
        GPc = "", GCheck = "", GBack = "", GNext = "", GAdd = "", GHome = "",
        GFullScreen = "";

    public static readonly SolidColorBrush Card = Theme.Layer;          // #242424
    public static readonly SolidColorBrush CardStroke = Theme.LayerStroke; // #2E2E2E
    public static readonly SolidColorBrush Bubble = Theme.Group;          // #2D2D2D
    public static readonly SolidColorBrush MediaBg = Freeze(new SolidColorBrush(Color.FromRgb(0x24, 0x1C, 0x2C)));
    public static readonly SolidColorBrush Scrim = Freeze(new SolidColorBrush(Color.FromArgb(0xD0, 0x1E, 0x16, 0x26)));

    private static SolidColorBrush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    public static string CategoryGlyph(string? id) => id switch
    {
        "network" => "",
        "fps" => "",
        "settings" => "",
        "games" => "",
        "general" => "",
        _ => GHome,
    };

    // Discord's logo mark (Simple Icons, CC0), for the "Sign in with Discord" button. 24 x 24 units.
    private static readonly Geometry DiscordMark = Freeze(Geometry.Parse("F1 M 20.317 4.3698 a 19.7913 19.7913 0 0 0 -4.8851 -1.5152 .0741 .0741 0 0 0 -.0785 .0371 c -.211 .3753 -.4447 .8648 -.6083 1.2495 -1.8447 -.2762 -3.68 -.2762 -5.4868 0 -.1636 -.3933 -.4058 -.8742 -.6177 -1.2495 a .077 .077 0 0 0 -.0785 -.037 19.7363 19.7363 0 0 0 -4.8852 1.515 .0699 .0699 0 0 0 -.0321 .0277 C .5334 9.0458 -.319 13.5799 .0992 18.0578 a .0824 .0824 0 0 0 .0312 .0561 c 2.0528 1.5076 4.0413 2.4228 5.9929 3.0294 a .0777 .0777 0 0 0 .0842 -.0276 c .4616 -.6304 .8731 -1.2952 1.226 -1.9942 a .076 .076 0 0 0 -.0416 -.1057 c -.6528 -.2476 -1.2743 -.5495 -1.8722 -.8923 a .077 .077 0 0 1 -.0076 -.1277 c .1258 -.0943 .2517 -.1923 .3718 -.2914 a .0743 .0743 0 0 1 .0776 -.0105 c 3.9278 1.7933 8.18 1.7933 12.0614 0 a .0739 .0739 0 0 1 .0785 .0095 c .1202 .099 .246 .1981 .3728 .2924 a .077 .077 0 0 1 -.0066 .1276 12.2986 12.2986 0 0 1 -1.873 .8914 .0766 .0766 0 0 0 -.0407 .1067 c .3604 .698 .7719 1.3628 1.225 1.9932 a .076 .076 0 0 0 .0842 .0286 c 1.961 -.6067 3.9495 -1.5219 6.0023 -3.0294 a .077 .077 0 0 0 .0313 -.0552 c .5004 -5.177 -.8382 -9.6739 -3.5485 -13.6604 a .061 .061 0 0 0 -.0312 -.0286 z M 8.02 15.3312 c -1.1825 0 -2.1569 -1.0857 -2.1569 -2.419 0 -1.3332 .9555 -2.4189 2.157 -2.4189 1.2108 0 2.1757 1.0952 2.1568 2.419 0 1.3332 -.9555 2.4189 -2.1569 2.4189 z m 7.9748 0 c -1.1825 0 -2.1569 -1.0857 -2.1569 -2.419 0 -1.3332 .9554 -2.4189 2.1569 -2.4189 1.2108 0 2.1757 1.0952 2.1568 2.419 0 1.3332 -.946 2.4189 -2.1568 2.4189 Z"));

    private static Geometry Freeze(Geometry g)
    {
        g.Freeze();
        return g;
    }

    /// <summary>The Discord logo at the given width, in the given colour.</summary>
    public static FrameworkElement DiscordLogo(double width, Brush fill) => new Viewbox
    {
        Width = width,
        Height = width,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new System.Windows.Shapes.Path { Data = DiscordMark, Fill = fill, Width = 24, Height = 24 },
    };

    /// <summary>An icon from Segoe Fluent Icons. Without a colour it takes the text colour of what holds it.</summary>
    public static TextBlock Glyph(string glyph, double size = 16, Brush? fg = null)
    {
        var t = new TextBlock { Text = glyph, FontFamily = Theme.Icons, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        // Setting Foreground to null would make it invisible instead of inherited.
        if (fg != null) t.Foreground = fg;
        return t;
    }

    public static TextBlock Text(string text, double size = 14, Brush? fg = null, FontWeight? weight = null) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = fg ?? Theme.Fg,
        FontWeight = weight ?? FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A graphite card with 12 px corners.</summary>
    public static Border CardBox(UIElement child, Thickness? padding = null) => new()
    {
        Background = Card,
        BorderBrush = CardStroke,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(26),
        Padding = padding ?? new Thickness(0),
        Child = child,
    };

    public static Button IconButton(string glyph, string tip, Action click, double size = 16)
    {
        var b = new Button { Style = Ui.S("GhostRound"), Content = Glyph(glyph, size), ToolTip = tip };
        AutomationName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Icon and label in a borderless button (like, comment, add photo).</summary>
    public static Button GhostButton(string glyph, string label, Action click, Brush? glyphColor = null)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(Glyph(glyph, 16, glyphColor));
        line.Children.Add(new TextBlock { Text = label, Margin = new Thickness(8, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold });
        var b = new Button { Style = Ui.S("Ghost"), Content = line, HorizontalContentAlignment = HorizontalAlignment.Center };
        b.Click += (_, _) => click();
        return b;
    }

    public static void AutomationName(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);

    /// <summary>A small rounded label ("Question", "Solved", "Hidden").</summary>
    public static Border Chip(string text, Brush fg, Brush bg, string? glyph = null)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != null) line.Children.Add(new TextBlock { Text = glyph, FontFamily = Theme.Icons, FontSize = 10, Foreground = fg, Margin = new Thickness(0, 1, 5, 0), VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = fg, VerticalAlignment = VerticalAlignment.Center });
        return new Border { Background = bg, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 3), Child = line, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>A round avatar: the Discord picture, or the first letter on a colour picked from the name.</summary>
    /// <summary>
    /// Discord's stand-in picture for accounts without one (its blue logo, ".../embed/avatars/0.png").
    /// Shown as the player's coloured initial instead, so people without a picture still look different.
    /// </summary>
    public static bool IsDiscordDefault(string url) => url.Contains("cdn.discordapp.com/embed/avatars/", StringComparison.OrdinalIgnoreCase);

    public static Grid Avatar(string name, string? url, double size)
    {
        var grid = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Top };
        var hue = Hue(name);
        grid.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(size / 2),
            Background = hue,
            Child = new TextBlock
            {
                Text = Initial(name),
                FontSize = size * 0.42,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, size * 0.04),
            },
        });
        if (PictureUrl(url, size) is { } sized)
        {
            var photo = new Ellipse(size);
            grid.Children.Add(photo);
            _ = LoadInto(sized, (int)(size * 2), image => photo.Fill = new ImageBrush(image) { Stretch = Stretch.UniformToFill });
        }
        return grid;
    }

    /// <summary>
    /// The address to load a profile picture from at about this size, or null when there is none to show
    /// (no picture, Discord's stand-in logo, or an address Laggy doesn't load from).
    /// </summary>
    public static string? PictureUrl(string? url, double size)
    {
        if (url == null || IsDiscordDefault(url) || !ImageCache.Allowed(url)) return null;
        // Discord serves avatars at a size: ask for one close to what is drawn.
        return url.Contains('?') ? url : url + "?size=" + (size > 48 ? 128 : 64);
    }

    private sealed class Ellipse : Border
    {
        public Ellipse(double size)
        {
            Width = Height = size;
            CornerRadius = new CornerRadius(size / 2);
        }

        public Brush? Fill { set => Background = value; }
    }

    private static string Initial(string name)
    {
        var t = name.Trim();
        return t.Length == 0 ? "?" : char.ToUpperInvariant(t[0]).ToString();
    }

    private static readonly Color[] Hues =
    [
        Color.FromRgb(0x5B, 0x8D, 0xEF), Color.FromRgb(0x2E, 0xA0, 0x7B), Color.FromRgb(0xC2, 0x5B, 0x9C), Color.FromRgb(0xD9, 0x7C, 0x2B),
        Color.FromRgb(0x7A, 0x6A, 0xD8), Color.FromRgb(0x3A, 0x9C, 0xB0), Color.FromRgb(0xB8, 0x55, 0x4E), Color.FromRgb(0x6C, 0x8F, 0x3E),
    ];

    private static SolidColorBrush Hue(string name)
    {
        int h = 0;
        foreach (var c in name) h = h * 31 + c;
        return Freeze(new SolidColorBrush(Hues[Math.Abs(h % Hues.Length)]));
    }

    /// <summary>Loads a picture from the cache and hands it over on the UI thread, fading it in.</summary>
    public static async Task LoadInto(string url, int decodeWidth, Action<BitmapImage> show)
    {
        var image = await ImageCache.Get(url, decodeWidth);
        if (image != null) show(image);
    }

    /// <summary>A picture box that shows a placeholder, then the picture when it arrives.</summary>
    public static Border Picture(string url, int decodeWidth, Stretch stretch, double? height, Action? click)
    {
        var img = new Image { Stretch = stretch, Opacity = 0, StretchDirection = StretchDirection.Both };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var box = new Border { Background = MediaBg, Child = img, ClipToBounds = true };
        if (height != null) box.Height = height.Value;
        if (click != null)
        {
            box.Cursor = Cursors.Hand;
            box.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        }
        _ = LoadInto(url, decodeWidth, image =>
        {
            img.Source = image;
            img.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        });
        return box;
    }

    /// <summary>The page scrolls even when the mouse is over a control that would swallow the wheel.</summary>
    public static void PassWheel(UIElement element, ScrollViewer to)
    {
        element.PreviewMouseWheel += (_, e) =>
        {
            if (element is TextBox box && box.ExtentHeight > box.ViewportHeight + 1) return;
            e.Handled = true;
            to.ScrollToVerticalOffset(to.VerticalOffset - e.Delta);
        };
    }

    /// <summary>Opens a menu of actions under a button.</summary>
    public const string GCopy = "\uE8C8", GEdit = "\uE70F", GDelete = "\uE74D", GFlag = "\uE7C1", GHide = "\uED1A",
        GView = "\uE890", GSignOut = "\uF3B1", GChevronDown = "\uE70D";

    /// <summary>One line of a <see cref="Menu"/>. No action makes it a small heading; null in the list draws a divider.</summary>
    public sealed record MenuEntry(string Label, Action? Run = null, string? Glyph = null, bool Danger = false, bool Selected = false);

    /// <summary>
    /// A dark rounded menu under the anchor, right edges lined up so it opens toward the inside of the window
    /// (above the anchor when there's no room below). Click outside or Esc closes it.
    /// </summary>
    public static Popup? Menu(FrameworkElement anchor, IEnumerable<MenuEntry?> entries, double minWidth = 220, bool alignLeft = false)
    {
        const double shadow = 14; // transparent room around the card for its shadow
        var popup = new Popup
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Custom,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
        };
        popup.CustomPopupPlacementCallback = (size, target, _) =>
        {
            double x = alignLeft ? -shadow : target.Width - size.Width + shadow;
            return
            [
                new CustomPopupPlacement(new Point(x, target.Height + 6 - shadow), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(x, -size.Height - 6 + shadow), PopupPrimaryAxis.Horizontal),
            ];
        };

        var list = new StackPanel { Margin = new Thickness(6) };
        foreach (var e in entries)
        {
            if (e == null)
            {
                if (list.Children.Count > 0) list.Children.Add(new Border { Height = 1, Background = Theme.LayerStroke, Margin = new Thickness(6, 5, 6, 5) });
                continue;
            }
            if (e.Run == null)
            {
                list.Children.Add(new TextBlock { Text = e.Label, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.Dim, Margin = new Thickness(10, 6, 10, 4), TextTrimming = TextTrimming.CharacterEllipsis });
                continue;
            }
            var fg = e.Danger ? Theme.Critical : e.Selected ? Theme.Accent : Theme.Fg;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (e.Glyph != null) row.Children.Add(Glyph(e.Glyph, 15, e.Danger ? Theme.Critical : e.Selected ? Theme.Accent : Theme.Sub));
            var label = new TextBlock { Text = e.Label, FontSize = 14, Foreground = fg, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = e.Selected ? FontWeights.SemiBold : FontWeights.Normal };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            if (e.Selected)
            {
                var check = Glyph(GCheck, 12, Theme.Accent);
                check.Margin = new Thickness(12, 0, 0, 0);
                Grid.SetColumn(check, 2);
                row.Children.Add(check);
            }
            var item = new Button
            {
                Style = Ui.S("Ghost"),
                Content = row,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 8, 12, 8),
                Foreground = fg,
            };
            AutomationName(item, e.Label);
            var run = e.Run;
            item.Click += (_, _) =>
            {
                popup.IsOpen = false;
                run();
            };
            list.Children.Add(item);
        }
        if (list.Children.Count == 0) return null;

        var card = new Border
        {
            Background = Theme.Control,
            BorderBrush = Theme.Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(26),
            MinWidth = minWidth,
            MaxWidth = 340,
            Child = list,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.45, Direction = 270, Color = Color.FromRgb(0x14, 0x0C, 0x1C) },
        };
        popup.Child = new Border { Padding = new Thickness(shadow), Background = Brushes.Transparent, Child = card };
        popup.KeyDown += (_, k) => { if (k.Key == Key.Escape) popup.IsOpen = false; };
        popup.Opened += (_, _) => list.Children.OfType<Button>().FirstOrDefault()?.Focus();
        popup.IsOpen = true;
        return popup;
    }

    /// <summary>The text on one line, cut with dots when it is longer.</summary>
    public static string OneLine(string s, int max)
    {
        s = s.ReplaceLineEndings(" ").Trim();
        return s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
    }

    public static string Duration(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
}

/// <summary>Full-window picture viewer: arrows or the side buttons step through a post's pictures, Esc closes.</summary>
internal sealed class Lightbox : Grid
{
    private readonly IReadOnlyList<string> _urls;
    private readonly Image _image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly TextBlock _count = Kit.Text("", 13, Theme.Sub);
    private int _index;
    private readonly Action _close;

    public Lightbox(IReadOnlyList<string> urls, int index, Action close)
    {
        _urls = urls;
        _index = index;
        _close = close;
        Background = Kit.Scrim;
        Focusable = true;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _image.Margin = new Thickness(72, 64, 72, 48);
        Children.Add(_image);
        MouseLeftButtonUp += (_, e) => { if (e.OriginalSource == this) _close(); };

        var closeBtn = Kit.IconButton(Kit.GClose, "Close", _close, 15);
        closeBtn.HorizontalAlignment = HorizontalAlignment.Right;
        closeBtn.VerticalAlignment = VerticalAlignment.Top;
        closeBtn.Margin = new Thickness(0, 14, 18, 0);
        closeBtn.Foreground = Theme.Fg;
        Children.Add(closeBtn);

        if (urls.Count > 1)
        {
            var prev = Kit.IconButton(Kit.GBack, "Previous picture", () => Step(-1), 15);
            prev.HorizontalAlignment = HorizontalAlignment.Left;
            prev.Margin = new Thickness(18, 0, 0, 0);
            var next = Kit.IconButton(Kit.GNext, "Next picture", () => Step(1), 15);
            next.HorizontalAlignment = HorizontalAlignment.Right;
            next.Margin = new Thickness(0, 0, 18, 0);
            prev.Foreground = next.Foreground = Theme.Fg;
            prev.Background = next.Background = Kit.Card;
            Children.Add(prev);
            Children.Add(next);
            _count.HorizontalAlignment = HorizontalAlignment.Center;
            _count.VerticalAlignment = VerticalAlignment.Bottom;
            _count.Margin = new Thickness(0, 0, 0, 18);
            Children.Add(_count);
        }
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) _close();
            else if (e.Key == Key.Left) Step(-1);
            else if (e.Key == Key.Right) Step(1);
            else return;
            e.Handled = true;
        };
        Loaded += (_, _) => Focus();
        Show();
    }

    private void Step(int by)
    {
        _index = (_index + by + _urls.Count) % _urls.Count;
        Show();
    }

    private void Show()
    {
        int at = _index;
        _count.Text = $"{at + 1} of {_urls.Count}";
        _image.Source = null;
        _ = Kit.LoadInto(_urls[at], 0, image => { if (at == _index) _image.Source = image; });
    }
}

/// <summary>
/// A video in a post: the poster frame with a play button until clicked, then Windows' own player with play/pause,
/// a seek bar and mute. Nothing downloads before the click.
/// </summary>
internal sealed class VideoBox : Grid
{
    private static readonly List<VideoBox> Playing = [];
    private readonly string _url;
    private readonly MediaItem _item;
    private readonly Border _play;
    private MediaElement? _player;
    private CancellationTokenSource? _download;
    private readonly Border _bar;
    private readonly TextBlock _time = Kit.Text("0:00", 12, Theme.Fg);
    private readonly Button _playButton;
    private readonly Button _muteButton;
    private readonly Border _track = new() { Height = 4, Background = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _fill = new() { Height = 4, Background = Theme.Accent, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private System.Windows.Threading.DispatcherTimer? _tick;
    private bool _paused;

    public VideoBox(MediaItem item, double height)
    {
        _url = CommunityClient.MediaUrl(item.Path);
        _item = item;
        Height = height;
        Background = Brushes.Black;
        ClipToBounds = true;
        _play = new Border
        {
            Width = 68,
            Height = 68,
            CornerRadius = new CornerRadius(34),
            Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x2B, 0x23, 0x33)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = Kit.Glyph(Kit.GPlay, 24, Brushes.White),
            Cursor = Cursors.Hand,
        };
        ((TextBlock)_play.Child).HorizontalAlignment = HorizontalAlignment.Center;
        ((TextBlock)_play.Child).Margin = new Thickness(4, 0, 0, 0);
        MouseLeftButtonUp += (_, e) =>
        {
            if (_player != null) Toggle();
            else if (_download == null) _ = Start();
            e.Handled = true;
        };

        _playButton = Kit.IconButton(Kit.GPause, "Pause", Toggle, 14);
        _muteButton = Kit.IconButton(Kit.GVolume, "Mute", ToggleMute, 14);
        _playButton.Foreground = _muteButton.Foreground = Brushes.White;
        var seek = new Grid { Margin = new Thickness(10, 0, 12, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent, Height = 20 };
        seek.Children.Add(_track);
        seek.Children.Add(_fill);
        seek.MouseLeftButtonDown += (_, e) =>
        {
            if (_player?.NaturalDuration.HasTimeSpan != true) return;
            double at = Math.Clamp(e.GetPosition(seek).X / Math.Max(1, seek.ActualWidth), 0, 1);
            _player.Position = TimeSpan.FromSeconds(_player.NaturalDuration.TimeSpan.TotalSeconds * at);
            e.Handled = true;
        };
        var bar = new Grid();
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(_playButton);
        Grid.SetColumn(seek, 1);
        bar.Children.Add(seek);
        Grid.SetColumn(_time, 2);
        bar.Children.Add(_time);
        Grid.SetColumn(_muteButton, 3);
        _muteButton.Margin = new Thickness(6, 0, 0, 0);
        bar.Children.Add(_muteButton);
        _bar = new Border
        {
            Child = bar,
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(8, 6, 8, 6),
            Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0xCC, 0, 0, 0), 90),
            Visibility = Visibility.Collapsed,
        };
        _bar.MouseLeftButtonUp += (_, e) => e.Handled = true;
        Unloaded += (_, _) => Stop();
        Idle();
    }

    /// <summary>Not playing: the poster with a play button on it, and a line under the button when there is something to say.</summary>
    private void Idle(UIElement? below = null)
    {
        Children.Clear();
        if (_item.Poster != null) Children.Add(Kit.Picture(CommunityClient.MediaUrl(_item.Poster), 900, Stretch.Uniform, null, null));
        Children.Add(_play);
        if (below == null) return;
        Children.Add(new Border
        {
            Child = below, Background = Kit.Scrim, CornerRadius = new CornerRadius(16), Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(16),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
        });
    }

    /// <summary>Downloads the video (the player can't open web addresses), then plays it.</summary>
    private async Task Start()
    {
        foreach (var other in Playing.ToList()) other.Pause();
        var download = _download = new CancellationTokenSource();
        var line = Kit.Text("Loading the video", 13, Theme.Fg);
        Idle(line);
        _play.Visibility = Visibility.Collapsed;
        try
        {
            var file = await VideoCache.Get(_url, new Progress<double>(p => line.Text = $"Loading the video, {p * 100:0}%"), download.Token);
            // The page may have been left while it loaded: then it waits for another press.
            if (!download.IsCancellationRequested && (IsVisible || App.SelfTest)) Play(file);
            else Idle();
        }
        catch (OperationCanceledException) when (download.IsCancellationRequested) { Idle(); }
        catch (Exception ex)
        {
            Log.Write("Community: video download failed: " + ex.Message);
            if (!download.IsCancellationRequested) Idle(Kit.Text("The video didn't load. Check your connection, then press play again.", 13, Theme.Fg));
        }
        finally
        {
            if (_download == download) _download = null;
            _play.Visibility = Visibility.Visible;
            download.Dispose();
        }
    }

    private void Play(string file)
    {
        foreach (var other in Playing.ToList()) other.Pause();
        Children.Clear();
        _player = new MediaElement
        {
            Source = new Uri(file),
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            Stretch = Stretch.Uniform,
            Volume = 0.8,
        };
        _player.MediaEnded += (_, _) =>
        {
            if (_player == null) return;
            _player.Position = TimeSpan.Zero;
            Pause();
        };
        _player.MediaFailed += (_, e) =>
        {
            Log.Write("Community: video failed: " + e.ErrorException?.Message);
            Stop();
            bool broken = !MediaTasks.PlaybackKnown();
            if (!broken) VideoCache.Forget(file);
            var text = Kit.Text(broken ? "This PC's Windows is missing a part it needs to play videos. Laggy can put it back." : "Windows can't play this video in Laggy.", 13, Theme.Fg);
            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 2) };
            if (broken) buttons.Children.Add(Ui.AsyncBtn("Repair playback", Repair, "BtnPrimary"));
            buttons.Children.Add(Ui.Btn("Open in browser", () => CommunityClient.OpenInBrowser(_url)));
            Idle(Ui.Stack(text, buttons));
        };
        Children.Add(_player);
        Children.Add(_bar);
        _bar.Visibility = Visibility.Visible;
        _player.Play();
        _paused = false;
        Playing.Add(this);
        _tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _tick.Tick += (_, _) => Update();
        _tick.Start();
    }

    /// <summary>Turns on the undoable repair, then plays; Windows may need a restart first.</summary>
    private async Task Repair()
    {
        if (TweakEngine.ReadOnly || Hub.Find(MediaTasks.TweakId) is not { } repair)
        {
            Dialog.Info("Start Laggy as administrator", "Repairing playback changes a Windows setting, and Laggy is running without administrator rights.");
            return;
        }
        await Hub.Toggle(repair, true);
        if (!repair.IsOn) Dialog.Info("Playback wasn't repaired", "Windows didn't accept the change. Laggy's log has the details.");
        else if (MediaTasks.PlaybackKnown()) await Start();
        else Dialog.Info("Restart your PC", "The missing part is back. Windows loads it when the PC restarts, then videos play here.");
    }

    private void Update()
    {
        if (_player == null || !_player.NaturalDuration.HasTimeSpan) return;
        var total = _player.NaturalDuration.TimeSpan;
        var at = _player.Position;
        _time.Text = $"{Kit.Duration(at)} / {Kit.Duration(total)}";
        var track = (FrameworkElement)_fill.Parent;
        _fill.Width = total.TotalSeconds > 0 ? track.ActualWidth * Math.Clamp(at.TotalSeconds / total.TotalSeconds, 0, 1) : 0;
    }

    private void Toggle()
    {
        if (_player == null) return;
        if (_paused)
        {
            foreach (var other in Playing.Where(p => p != this).ToList()) other.Pause();
            _player.Play();
            _paused = false;
            _tick?.Start();
        }
        else Pause();
        _playButton.Content = Kit.Glyph(_paused ? Kit.GPlay : Kit.GPause, 14);
        _playButton.ToolTip = _paused ? "Play" : "Pause";
    }

    public void Pause()
    {
        if (_player == null || _paused) return;
        _player.Pause();
        _paused = true;
        _tick?.Stop();
        Update();
        _playButton.Content = Kit.Glyph(Kit.GPlay, 14);
        _playButton.ToolTip = "Play";
    }

    private void ToggleMute()
    {
        if (_player == null) return;
        _player.IsMuted = !_player.IsMuted;
        _muteButton.Content = Kit.Glyph(_player.IsMuted ? Kit.GMute : Kit.GVolume, 14);
        _muteButton.ToolTip = _player.IsMuted ? "Unmute" : "Mute";
    }

    private void Stop()
    {
        _download?.Cancel();
        _tick?.Stop();
        Playing.Remove(this);
        if (_player == null) return;
        _player.Close();
        _player = null;
        _playButton.Content = Kit.Glyph(Kit.GPause, 14);
        Idle();
    }

    /// <summary>Leaving the Community page pauses every video.</summary>
    public static void PauseAll()
    {
        foreach (var v in Playing.ToList()) v.Pause();
    }

    /// <summary>Self-test: plays a file from this PC, without the download.</summary>
    internal void PlayForTest(string file) => Play(file);
    internal string PlayState => _player == null ? "not playing" : $"{_player.NaturalVideoWidth}x{_player.NaturalVideoHeight} at {_player.Position.TotalSeconds:0.0} s";
}
