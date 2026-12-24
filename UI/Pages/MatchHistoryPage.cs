using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Laggy.Net;

namespace Laggy;

/// <summary>Every match Laggy ever recorded, one row each, newest first and grouped by day. A click shows the whole measurement.</summary>
public sealed class MatchHistoryPage(MainWindow window) : PageBase
{
    public const string NavTitle = "Match History";

    private readonly ContentControl _top = new() { Focusable = false }, _numbers = new() { Focusable = false };
    private readonly TextBlock _note = Ui.Txt("", 13, Theme.Dim, null, new Thickness(10, 12, 10, 0));
    private ListBox _list = null!;
    private StackPanel _empty = null!;
    private List<MatchSession> _all = [];
    private int _damaged;
    private string? _game;
    private bool _visible, _read, _compact;

    public override string Title => NavTitle;
    public override string Subtitle => "Every online match Laggy recorded, with its server, ping and spikes. Click a match for the details.";
    public override bool ScrollsItself => true;

    protected override FrameworkElement Build()
    {
        var root = new Grid();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) root.RowDefinitions.Add(new RowDefinition { Height = h });
        void Put(UIElement e, int row)
        {
            Grid.SetRow(e, row);
            root.Children.Add(e);
        }
        Put(_numbers, 0);
        Put(_top, 1);

        _list = new ListBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false, ItemContainerStyle = Ui.S("PlainRow"),
            ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(MatchLine)) },
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
        _empty = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 460, Margin = new Thickness(24) };
        Put(new Surface { Child = new Grid { Children = { _list, _empty } } }, 2);
        _note.TextWrapping = TextWrapping.Wrap;
        Put(_note, 3);
        root.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 820;
            if (compact == _compact) return;
            _compact = compact;
            if (_read) Draw();
        };
        NetServices.Live.MatchEnded += id => root.Dispatcher.InvokeAsync(() => { if (_visible) _ = Load(); });
        return root;
    }

    public override void Shown()
    {
        _visible = true;
        _ = Load();
    }

    public override void Hidden() => _visible = false;

    private async Task Load()
    {
        var (all, damaged) = await Task.Run(() => new SessionStore().All());
        if (_read && all.Count == _all.Count && all.FirstOrDefault()?.File == _all.FirstOrDefault()?.File) return; // keeps the place in the list
        (_all, _damaged, _read) = (all, damaged, true);
        if (_game != null && _all.All(s => s.GameId != _game)) _game = null;
        Draw();
    }

    private void Draw()
    {
        var shown = _all.Where(s => _game == null || s.GameId == _game).ToList();
        var games = _all.GroupBy(s => s.GameId).OrderByDescending(g => g.Count()).Select(g => (Library.NameOf(g.First()), (string?)g.Key)).ToList();
        var choice = games.Count > 1 ? Ui.Segmented(games.Prepend(("All games", null)), _game, id =>
        {
            _game = id;
            Draw();
            _list.ScrollIntoView(_list.Items.Count > 0 ? _list.Items[0] : null);
        }) : null;
        if (choice != null)
        {
            choice.HorizontalAlignment = HorizontalAlignment.Left;
            choice.Margin = new Thickness(0, 0, 0, 14);
        }
        _top.Content = choice;
        _numbers.Content = shown.Count == 0 ? null : Numbers(shown);

        var items = new List<object>();
        foreach (var day in shown.GroupBy(s => s.Start.Date).OrderByDescending(g => g.Key))
        {
            items.Add(new MatchDay(day.Key, [.. day]));
            items.AddRange(day.OrderByDescending(s => s.Start).Select(s => new MatchItem(s, _compact)));
        }
        _list.ItemsSource = items;

        _empty.Children.Clear();
        _empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (shown.Count == 0)
        {
            bool live = NetSettings.Current.LiveEnabled;
            _empty.Children.Add(new TextBlock { Text = "No matches yet", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Theme.Fg, HorizontalAlignment = HorizontalAlignment.Center });
            _empty.Children.Add(new TextBlock
            {
                Text = live ? "Play an online match of eFootball or CS2 with Laggy open. Each one is added here when it ends." : "Laggy records matches while Watch my matches is on. Turn it on in Network Optimizer, on the Live tab.",
                FontSize = 14, Foreground = Theme.Sub, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 14),
            });
            if (!live)
            {
                var open = Ui.Btn("Open Network", () => window.NavigateTo("Network Optimizer"), "BtnPrimary");
                open.HorizontalAlignment = HorizontalAlignment.Center;
                _empty.Children.Add(open);
            }
        }
        _note.Text = _all.Count == 0 ? "" : $"Laggy records matches of at least a minute, since {_all[^1].Start:d MMMM yyyy}. Matches played before that, or with Laggy closed, were never measured."
            + (_damaged > 0 ? $" {NetUi.Plural(_damaged, "saved match", "saved matches")} can't be read because the file is damaged." : "");
    }

    /// <summary>What the matches in the list add up to.</summary>
    private static UIElement Numbers(List<MatchSession> shown)
    {
        var pings = shown.Select(Library.ServerPing).OfType<double>().OrderBy(p => p).ToList();
        int calm = shown.Count(s => s.Spikes.Count == 0);
        (string Value, string Label)[] parts =
        [
            (shown.Count.ToString("#,0"), shown.Count == 1 ? "match" : "matches"),
            (Time(TimeSpan.FromTicks(shown.Sum(s => s.Length.Ticks))), "played"),
            (pings.Count == 0 ? "No reply" : $"{pings[pings.Count / 2]:0} ms", "typical ping"),
            ($"{100.0 * calm / shown.Count:0}%", "without a ping spike"),
        ];
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(14, 18, 14, 18) };
        foreach (var (value, label) in parts)
            grid.Children.Add(new StackPanel
            {
                Margin = new Thickness(12, 0, 8, 0),
                Children =
                {
                    new TextBlock { Text = value, FontSize = 26, FontWeight = FontWeights.Bold, Foreground = Theme.Fg, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = label, FontSize = 13, Foreground = Theme.Sub, TextTrimming = TextTrimming.CharacterEllipsis },
                },
            });
        return new Surface { Child = grid, Margin = new Thickness(0, 0, 0, 16) };
    }

    internal static string Time(TimeSpan t) => t.TotalHours >= 10 ? $"{t.TotalHours:#,0} h" : t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{Math.Max(1, t.TotalMinutes):0} min";
}

internal sealed record MatchDay(DateTime Day, IReadOnlyList<MatchSession> Matches);

internal sealed class MatchItem(MatchSession session, bool compact)
{
    public MatchSession Session => session;
    public bool Compact => compact;
    public bool Open { get; set; }
}

/// <summary>One line of the list: a day's heading or a match. The list reuses these while it scrolls.</summary>
internal sealed class MatchLine : ContentControl
{
    public MatchLine()
    {
        Focusable = false;
        DataContextChanged += (_, _) => Draw();
    }

    private void Draw() => Content = DataContext switch { MatchDay d => Day(d), MatchItem m => Match(m), _ => null };

    private static UIElement Day(MatchDay d)
    {
        string name = d.Day == DateTime.Today ? "Today" : d.Day == DateTime.Today.AddDays(-1) ? "Yesterday" : d.Day.ToString(d.Day.Year == DateTime.Today.Year ? "dddd d MMMM" : "dddd d MMMM yyyy");
        var sum = Ui.Txt($"{NetUi.Plural(d.Matches.Count, "match", "matches")}, {MatchHistoryPage.Time(TimeSpan.FromTicks(d.Matches.Sum(m => m.Length.Ticks)))}", 13, Theme.Dim);
        sum.VerticalAlignment = VerticalAlignment.Center;
        return new Border { Padding = new Thickness(26, 10, 26, 11), Child = Ui.TwoCol(Ui.Txt(name, 14, Theme.Fg, FontWeights.SemiBold), sum) };
    }

    private Button Match(MatchItem item)
    {
        var s = item.Session;
        var game = Library.Games.FirstOrDefault(g => g.NetId == s.GameId);
        var (city, country) = Library.Place(s.ServerPlace);
        var stats = s.Targets.FirstOrDefault(t => t.Address == s.Server)?.Stats;
        bool answered = stats is { Answered: true };

        var g = new Grid { Margin = new Thickness(26, 0, 18, 0), MinHeight = 64 };
        g.RowDefinitions.Add(new RowDefinition { MinHeight = 64 });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Cell(FrameworkElement e, double stars, double min = 0)
        {
            e.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(e, g.ColumnDefinitions.Count);
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = stars > 0 ? new GridLength(stars, GridUnitType.Star) : GridLength.Auto, MinWidth = min });
            g.Children.Add(e);
        }
        FrameworkElement Two(FrameworkElement picture, string top, string bottom)
        {
            var words = Ui.Stack(CardParts.Label(top, 14.5, Theme.Fg, FontWeights.SemiBold), CardParts.Label(bottom, 12.5, Theme.Dim, FontWeights.Medium, 1));
            words.Margin = new Thickness(12, 0, 10, 0);
            words.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(picture, System.Windows.Controls.Dock.Left);
            return new DockPanel { Children = { picture, words } };
        }
        FrameworkElement Value(string value, string label, Brush? ink = null) =>
            Ui.Stack(CardParts.Label(value, 14.5, ink ?? Theme.Fg, FontWeights.SemiBold), CardParts.Label(label, 12.5, Theme.Dim, FontWeights.Medium, 1));

        Cell(Two(CardParts.Face(game?.AvatarBrush ?? Theme.Control, 38), Library.NameOf(s), $"{s.Start:HH:mm} to {s.End:HH:mm}"), 2.1);
        FrameworkElement flag = Library.Flag(country) is { } picture
            ? CardParts.Face(new ImageBrush(picture) { Stretch = Stretch.UniformToFill }, 32)
            : new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = Theme.Control, Child = Ph.Icon(Ph.Wifi, 16, Theme.Sub) };
        Cell(Two(flag, city ?? s.ServerPlace ?? s.Server ?? "Server not found", (s.Tunnel ? "Through a VPN" : s.Path ?? "Game server")), 2.2);
        if (!item.Compact) Cell(Value(MatchHistoryPage.Time(s.Length), "length"), 1);
        Cell(Value(answered ? $"{stats!.Median:0} ms" : "No reply", "ping", !answered ? Theme.Dim : stats!.Median < 40 ? Theme.Good : stats.Median < 80 ? Theme.Fg : Theme.Caution), 1);
        if (!item.Compact)
        {
            Cell(Value(answered ? NetUi.Ms(stats!.Jitter) : "No reply", "jitter", answered ? null : Theme.Dim), 1);
            Cell(Value(answered ? NetUi.Pct(stats!.LossPercent) : "No reply", "lost", answered ? NetUi.LossBrush(stats!.LossPercent) : Theme.Dim), 0.8);
        }
        Cell(Value(s.Spikes.Count.ToString(), s.Spikes.Count == 1 ? "spike" : "spikes", s.Spikes.Count == 0 ? Theme.Good : Theme.Fg), 0.8);
        var arrow = Ph.Icon(Ph.Right, 14, Theme.Dim);
        arrow.RenderTransformOrigin = new Point(0.5, 0.5);
        arrow.RenderTransform = new RotateTransform(item.Open ? -90 : 90);
        Cell(arrow, 0, 26);
        if (item.Open)
        {
            string text = LiveTab.Summary(s);
            if (answered) text += $" Jitter {NetUi.Ms(stats!.Jitter)}, 95 of 100 pings under {NetUi.Ms(stats.P95)}, {NetUi.Pct(stats.LossPercent)} lost.";
            text += $" Length {MatchHistoryPage.Time(s.Length)}.";
            var more = new TextBlock { Text = text, FontSize = 13.5, Foreground = Theme.Sub, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(50, 0, 26, 16) };
            Grid.SetRow(more, 1);
            Grid.SetColumnSpan(more, g.ColumnDefinitions.Count);
            g.Children.Add(more);
        }
        var b = new Button { Style = Ui.S("Shape"), Tag = new CornerRadius(0), Background = Brushes.Transparent, Content = g, HorizontalContentAlignment = HorizontalAlignment.Stretch, FocusVisualStyle = Ui.S("Focus"), Cursor = Cursors.Hand, BorderThickness = new Thickness(0) };
        AutomationProperties.SetName(b, $"{Library.NameOf(s)}, {s.Start:d MMMM HH:mm}, {city ?? "unknown server"}, {(answered ? $"{stats!.Median:0} ms" : "no ping reply")}, {(item.Open ? "details shown" : "show details")}");
        b.Click += (_, _) =>
        {
            item.Open = !item.Open;
            Draw();
        };
        return b;
    }
}
