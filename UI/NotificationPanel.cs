using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Laggy.Community;

namespace Laggy;

/// <summary>The panel behind the bell: changes waiting for a restart, then likes, comments and replies from the community.</summary>
internal sealed class NotificationPanel : Border
{
    private readonly MainWindow _window;
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;
    /// <summary>What was new when the panel opened stays marked until it closes.</summary>
    private HashSet<Notice> _new = [];
    public bool IsOpen => Visibility == Visibility.Visible;
    /// <summary>The small point on the left edge, aimed at the bell. It covers the panel's own edge line behind it.</summary>
    private readonly System.Windows.Shapes.Path _beak = new()
    {
        Data = Geometry.Parse("M 11,0 C 11,6 0,8 0,12 C 0,16 11,18 11,24"), Width = 11, Height = 24, Fill = Theme.Layer, Stroke = Theme.LayerStroke, StrokeThickness = 1,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
    };

    public NotificationPanel(MainWindow window)
    {
        _window = window;
        Visibility = Visibility.Collapsed;
        Background = Theme.Layer;
        BorderBrush = Theme.LayerStroke;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(28);
        Padding = new Thickness(10, 0, 10, 10);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top; // Place sets where
        Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 10, Direction = 270, Opacity = 0.4, Color = Color.FromRgb(0x14, 0x0C, 0x1C) };
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = _list };
        var title = Ui.Txt("Notifications", 20, Theme.Fg, FontWeights.Bold, new Thickness(12, 18, 12, 12));
        DockPanel.SetDock(title, System.Windows.Controls.Dock.Top);
        Child = new Grid { Children = { new DockPanel { Children = { title, _scroll } }, _beak } };
        SizeChanged += (_, _) => Place(); // the list grew or shrank
        AutomationProperties.SetName(this, "Notifications");
        Notices.Changed += () => { if (IsOpen) Draw(); };
    }

    public void Open()
    {
        Visibility = Visibility.Visible;
        _new = [];
        Draw();
        _scroll.ScrollToTop();
        _window.UpdateLayout();
        Place();
        _ = Notices.CheckAsync(TimeSpan.FromSeconds(20));
    }

    public void Close() => Visibility = Visibility.Collapsed;

    /// <summary>Beside the bell and level with it, moved up only as far as the window's bottom edge asks for.</summary>
    public void Place()
    {
        if (!IsOpen || Parent is not Grid area || !_window.Bell.IsVisible || ActualHeight < 1) return;
        const double gap = 16, edge = 24;
        var bell = _window.Bell.TransformToAncestor(area).TransformBounds(new Rect(_window.Bell.RenderSize));
        double middle = bell.Top + bell.Height / 2, left = bell.Right + gap;
        Width = Math.Max(240, Math.Min(400, area.ActualWidth - left - edge));
        MaxHeight = Math.Clamp(area.ActualHeight - 2 * edge, 160, 640);
        double top = Math.Max(edge, Math.Min(middle - ActualHeight / 2, area.ActualHeight - edge - ActualHeight));
        Margin = new Thickness(Math.Round(left), Math.Round(top), 0, 0);
        double tip = Math.Clamp(middle - top, CornerRadius.TopLeft + 12, Math.Max(CornerRadius.TopLeft + 12, ActualHeight - CornerRadius.TopLeft - 12));
        _beak.Margin = new Thickness(-Padding.Left - 11, tip - 12 - BorderThickness.Top, 0, 0);
    }

    private void Draw()
    {
        foreach (var n in Notices.Items.Where(Notices.IsNew)) _new.Add(n);
        _list.Children.Clear();
        int restart = Hub.PendingRestart.Count;
        if (restart > 0)
            _list.Children.Add(Row(Round(Ph.Gear, Theme.Control), Line(null, restart == 1 ? "1 change is waiting for a restart" : $"{restart} changes are waiting for a restart"),
                "Open This PC to restart", null, true, () => _window.NavigateTo("This PC")));

        var api = CommunityClient.Shared;
        if (!CommunityConfig.Ready || (!api.SignedIn && !App.SelfTest))
        {
            Empty("Sign in to Community to see likes, comments and replies here.");
            var open = Ui.Btn("Open Community", () => Go(() => _window.NavigateTo(CommunityPage.NavTitle)), "BtnPrimary");
            open.HorizontalAlignment = HorizontalAlignment.Left;
            open.Margin = new Thickness(12, 0, 0, 10);
            _list.Children.Add(open);
            return;
        }
        if (!Notices.Checked) Empty("Checking for likes, comments and replies.");
        else if (Notices.Items.Count == 0) Empty("Nothing yet. When someone likes or comments on your posts, or replies to you, it shows here.");
        var fresh = Notices.Items.Where(_new.Contains).ToList();
        var seen = Notices.Items.Where(n => !_new.Contains(n)).ToList();
        if (fresh.Count > 0) Part("New", fresh);
        if (seen.Count > 0) Part(fresh.Count > 0 ? "Earlier" : null, seen);
        if (Notices.OldServer && api.User?.IsAdmin == true)
            Empty("Likes and replies on other posts are missing: the community database needs upgrade-notifications.sql once (see SETUP.md).");
        Notices.MarkSeen();
    }

    private void Part(string? name, List<Notice> items)
    {
        if (name != null) _list.Children.Add(Ui.Txt(name, 13, Theme.Dim, FontWeights.SemiBold, new Thickness(12, 10, 12, 4)));
        foreach (var n in items)
            _list.Children.Add(Row(Picture(n, 42), Line(n.Author, Notices.Verb(n.Kind)), Kit.OneLine(n.Text.Length > 0 ? n.Text : n.PostText, 90), PostText.Ago(n.CreatedAt), _new.Contains(n), () =>
            {
                _window.NavigateTo(CommunityPage.NavTitle);
                (_window.CurrentPage as CommunityPage)?.OpenPost(n.PostId);
            }));
    }

    private void Empty(string text) => _list.Children.Add(new TextBlock { Text = text, FontSize = 14, Foreground = Theme.Sub, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(12, 4, 12, 14) });

    private void Go(Action open)
    {
        Close();
        open();
    }

    private static TextBlock Line(string? name, string what)
    {
        var t = new TextBlock { FontSize = 14, Foreground = Theme.Sub, TextWrapping = TextWrapping.Wrap };
        if (name != null) t.Inlines.Add(new Run(name + " ") { FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg });
        t.Inlines.Add(new Run(what) { Foreground = name == null ? Theme.Fg : Theme.Sub });
        return t;
    }

    private static Border Round(Geometry icon, Brush back, double size = 42) =>
        new() { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = back, Child = Ph.Icon(icon, size * 0.5, Theme.Fg) };

    /// <summary>The person's picture with a small sign of what they did.</summary>
    internal static Grid Picture(Notice n, double size)
    {
        var (icon, back) = n.Kind switch
        {
            "post_like" or "comment_like" => (Ph.Heart, Theme.Alert),
            "reply" => (Ph.Reply, Theme.Stroke),
            _ => (Ph.Chat, Theme.Stroke),
        };
        double small = size * 0.48;
        var sign = new Border
        {
            Width = small, Height = small, CornerRadius = new CornerRadius(small / 2), Background = back, BorderBrush = Theme.Layer, BorderThickness = new Thickness(2), Child = Ph.Icon(icon, small * 0.52, Brushes.White),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -5, -4),
        };
        return new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Top, Children = { Kit.Avatar(n.Author, n.AuthorAvatar, size), sign } };
    }

    private Button Row(FrameworkElement picture, TextBlock line, string detail, string? when, bool isNew, Action open)
    {
        var text = new StackPanel { Margin = new Thickness(14, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(line);
        text.Children.Add(new TextBlock { Text = detail, FontSize = 13, Foreground = Theme.Dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
        if (when != null) text.Children.Add(new TextBlock { Text = when, FontSize = 12, Foreground = isNew ? Theme.Accent : Theme.Dim, Margin = new Thickness(0, 2, 0, 0) });
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        Grid.SetColumn(text, 1);
        grid.Children.Add(picture);
        grid.Children.Add(text);
        if (isNew)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Fill = Theme.Accent, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(dot, 2);
            grid.Children.Add(dot);
        }
        var b = new Button { Style = Ui.S("Ghost"), Content = grid, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 10, 12, 10) };
        AutomationProperties.SetName(b, $"{(isNew ? "New: " : "")}{new TextRange(line.ContentStart, line.ContentEnd).Text}. {detail}");
        b.Click += (_, _) => Go(open);
        return b;
    }
}
