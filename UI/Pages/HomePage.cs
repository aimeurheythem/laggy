using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Laggy;

using Side = System.Windows.Controls.Dock;

/// <summary>Home: your games as cards, your measured matches under them, and the chosen game big on the right with its start button.</summary>
public sealed class HomePage(MainWindow window) : StagePage
{
    private readonly DispatcherTimer _look = new() { Interval = TimeSpan.FromSeconds(5) };
    private int _first;
    private string? _filter;
    private string? _heroExe;
    private Button? _sliders;

    public override string Title => "Home";
    public override string Subtitle => "Your games, ready to start, and the matches Laggy measured.";

    protected override FrameworkElement Build()
    {
        _look.Tick += (_, _) => { if (window.IsVisible) _ = Library.CheckRunningAsync(); }; // not from the tray
        GameLaunch.Changed += Library.SessionChanged;
        return base.Build();
    }

    public override void Shown()
    {
        base.Shown();
        _look.Start();
    }

    public override void Hidden()
    {
        base.Hidden();
        _look.Stop();
    }

    protected override void Draw()
    {
        var left = new Grid();
        foreach (var h in new[] { new GridLength(54), new GridLength(323), new GridLength(95) }) left.RowDefinitions.Add(new RowDefinition { Height = h });
        left.RowDefinitions.Add(new RowDefinition { Height = double.IsNaN(Left.Height) ? new GridLength(340) : new GridLength(1, GridUnitType.Star) });
        void Put(UIElement e, int row)
        {
            Grid.SetRow(e, row);
            left.Children.Add(e);
        }

        // Your games: every game but the one shown big.
        var games = Library.Games.Where(g => g != Library.Selected).ToList();
        int fit = Math.Max(2, (int)((LeftWidth + 14) / 219));
        _first = Math.Clamp(_first, 0, Math.Max(0, games.Count - fit));
        var cards = new Grid();
        for (int i = 0; i < fit; i++)
        {
            cards.ColumnDefinitions.Add(new ColumnDefinition());
            FrameworkElement card = _first + i < games.Count ? Card(games[_first + i]) : i == games.Count - _first ? AddTile() : new Border();
            card.Margin = new Thickness(i == 0 ? 0 : 14.0 * i / fit, 0, i == fit - 1 ? 0 : 14.0 * (fit - 1 - i) / fit, 0);
            Grid.SetColumn(card, i);
            cards.Children.Add(card);
        }
        Put(Head("Your games", new Thickness(0, 0, 0, 20), Arrows(games.Count, fit, cards)), 0);
        Put(cards, 1);
        Put(Head("Match history", new Thickness(10, 34, 0, 27), Filters()), 2);
        Put(History(), 3);
        Left.Child = left;
        Tall.Child = Hero();
    }

    private static Grid Head(string text, Thickness margin, UIElement right)
    {
        var head = Ui.TwoCol(Heading(text), right);
        head.Margin = margin;
        return head;
    }

    // ---------------------------------------------------------------- your games

    private GameCard Card(Game game) => new(game, () =>
    {
        Library.Select(game);
        Tall.Dispatcher.BeginInvoke(() => { if (_sliders != null) SessionSwitches.Open(_sliders, game, window); }, DispatcherPriority.Loaded);
    });

    private UIElement Arrows(int count, int fit, Grid cards)
    {
        Button Arrow(double angle, string name, bool enabled, int step)
        {
            var b = CardParts.Round(Ph.Right, 44, 18, Theme.Control, Brushes.White, name, () =>
            {
                _first = Math.Clamp(_first + step, 0, Math.Max(0, count - fit));
                Draw();
                if (Left.Child is Grid g) foreach (var c in g.Children.OfType<Grid>().Where(c => Grid.GetRow(c) == 1)) CardParts.Slide(c, step > 0 ? 60 : -60);
            });
            ((FrameworkElement)b.Content).LayoutTransform = new RotateTransform(angle);
            b.IsEnabled = enabled;
            b.VerticalAlignment = VerticalAlignment.Top;
            return b;
        }
        var back = Arrow(180, "Show the games before", _first > 0, -fit);
        var next = Arrow(0, "Show more games", _first + fit < count, fit);
        next.Margin = new Thickness(8, 0, 0, 0);
        var line = Ui.Line(back, next);
        line.Margin = new Thickness(0, -6, 0, -10);
        if (count <= fit) line.Visibility = Visibility.Hidden;
        return line;
    }

    /// <summary>In the free place after the last game.</summary>
    private static NotchCard AddTile()
    {
        var card = new NotchCard(31, 68, 14, Theme.Control) { Height = 323 };
        var words = Ui.Stack(Ph.Icon(Ph.PlusCircle, 48, Theme.Fg), Center("Add a game", 18, Theme.Fg, 12), Center("For a game Laggy didn't find", 13, Theme.Sub, 3));
        var b = new Button { Style = Ui.S("Shape"), Tag = new CornerRadius(31), Background = Brushes.Transparent, Content = words, FocusVisualStyle = Ui.S("Focus") };
        AutomationProperties.SetName(b, "Add a game");
        b.Click += (_, _) => GamesPage.AddGame();
        card.Body.Children.Add(b);
        return card;
    }

    private static TextBlock Center(string text, double size, Brush ink, double top) => new()
    {
        Text = text, FontSize = size, Foreground = ink, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 340, Margin = new Thickness(10, top, 10, 0),
    };

    // ---------------------------------------------------------------- match history

    private UIElement Filters()
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var ids = Library.History.GroupBy(h => h.GameId).OrderByDescending(g => g.Count()).Take(3).Select(g => (Id: (string?)g.Key, Name: g.First().GameName)).ToList();
        if (ids.Count == 0) return line;
        if (ids.Count > 1) foreach (var (id, name) in ids.Prepend((null, "All matches")))
        {
            bool on = _filter == id;
            var b = new Button { Style = Ui.S("Shape"), Tag = new CornerRadius(12), Background = Brushes.Transparent, Foreground = on ? Theme.Fg : Theme.B("#B3A9BD"), FontSize = 15, FontWeight = on ? FontWeights.Bold : FontWeights.SemiBold, Content = name, Padding = new Thickness(4), Margin = new Thickness(18, 0, 0, 0), FocusVisualStyle = Ui.S("Focus") };
            AutomationProperties.SetName(b, on ? name + ", chosen" : name);
            b.Click += (_, _) =>
            {
                _filter = id;
                Draw();
            };
            line.Children.Add(b);
        }
        var all = new Button { Style = Ui.S("Shape"), Tag = new CornerRadius(19), Height = 38, Background = Theme.Control, Foreground = Theme.Fg, FontSize = 14, FontWeight = FontWeights.Bold, Content = $"See all {Library.History.Sum(h => h.Matches):#,0}", Padding = new Thickness(18, 0, 18, 1), Margin = new Thickness(20, -4, 0, -4), FocusVisualStyle = Ui.S("Focus") };
        AutomationProperties.SetName(all, "See every match");
        all.Click += (_, _) => window.NavigateTo(MatchHistoryPage.NavTitle);
        line.Children.Add(all);
        return line;
    }

    private FrameworkElement History()
    {
        var box = PanelBox();
        var rows = Library.History.Where(h => _filter == null || h.GameId == _filter).ToList();
        double height = double.IsNaN(Left.Height) ? 340 : StageHeight - 472;
        int max = Math.Max(1, (int)((height - 58 - 14) / 65));
        var table = new StackPanel();
        table.Children.Add(new Border
        {
            Height = 60, BorderBrush = Theme.Hairline, BorderThickness = new Thickness(0, 0, 0, 2),
            Child = Row(CardParts.Label("Game", 15, Theme.Soft, FontWeights.Medium), Head("Server"), Head("Matches"), Head("Ping"), Head("Date")),
        });
        foreach (var r in rows.Take(max)) table.Children.Add(MatchRow(r));
        if (table.Children.Count > 1) ((FrameworkElement)table.Children[1]).Margin = new Thickness(36, 6, 14, 0);
        box.Body.Children.Add(table);
        if (rows.Count == 0)
        {
            var live = Net.NetSettings.Current.LiveEnabled;
            var empty = Ui.Stack(
                Center(Library.Loaded ? "No matches measured yet" : "Reading your matches", 18, Theme.Fg, 0),
                Center(!Library.Loaded ? "" : live ? "Play an online match of eFootball or CS2 with Laggy open. It shows up here with its server and ping."
                    : "Turn on Watch my matches, then play an online match of eFootball or CS2. It shows up here with its server and ping.", 14, Theme.Sub, 6));
            if (Library.Loaded && !live)
            {
                var open = Ui.Btn("Open Network", () => window.NavigateTo("Network Optimizer"), "BtnPrimary");
                open.HorizontalAlignment = HorizontalAlignment.Center;
                open.Margin = new Thickness(0, 14, 0, 0);
                empty.Children.Add(open);
            }
            empty.VerticalAlignment = VerticalAlignment.Center;
            empty.Margin = new Thickness(0, 56, 0, 0);
            box.Body.Children.Add(empty);
        }
        return box;

        static UIElement Head(string text) => new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.Medium, Foreground = Theme.Soft, HorizontalAlignment = HorizontalAlignment.Center };
    }

    private static Grid Row(params UIElement[] cells)
    {
        var g = new Grid { Margin = new Thickness(36, 0, 14, 0) };
        double[] widths = [130, 172, 90, 92, 84];
        for (int i = 0; i < cells.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[i], GridUnitType.Star) });
            ((FrameworkElement)cells[i]).VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cells[i], i);
            g.Children.Add(cells[i]);
        }
        return g;
    }

    private static FrameworkElement MatchRow(HistoryRow r)
    {
        var game = Library.Games.FirstOrDefault(g => g.NetId == r.GameId);
        bool good = r.Ping is < 40;
        var arrow = Ph.Icon(Ph.Right, 17, r.Ping == null ? Theme.Dim : good ? Theme.Good : Theme.B("#FF9D92"));
        arrow.Margin = new Thickness(13, 0, 13, 0);
        UIElement flag = Library.Flag(r.Country) is { } picture
            ? CardParts.Face(new ImageBrush(picture) { Stretch = Stretch.UniformToFill }, 40)
            : new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = Theme.Control, Child = Ph.Icon(Ph.Wifi, 20, Theme.Sub) };
        var server = Ui.Line(CardParts.Face(game?.AvatarBrush ?? Theme.Control, 40), arrow, flag);
        server.HorizontalAlignment = HorizontalAlignment.Center;
        server.ToolTip = r.Place;
        server.Background = Brushes.Transparent;
        TextBlock Cell(string text) => new() { Text = text, FontSize = 15.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg, HorizontalAlignment = HorizontalAlignment.Center };
        var row = Row(CardParts.Label(r.GameName, 15.5, Theme.Fg, FontWeights.SemiBold), server, Cell(r.Matches.ToString()),
            Cell(r.Ping is { } ms ? $"{ms:0} ms" : "No reply"), Cell(r.Day.ToString("dd'/'MM")));
        row.Height = 65;
        AutomationProperties.SetName(row, $"{r.GameName}, {r.Place}, {r.Matches} matches, {r.Day:d MMMM}");
        return row;
    }

    // ---------------------------------------------------------------- the chosen game

    private NotchCard Hero()
    {
        var game = Library.Selected;
        var card = TallCard(game);
        if (game == null)
        {
            var empty = Ui.Stack(Ph.Icon(Ph.Gamepad, 84, Theme.Fg),
                Center(Library.Loaded ? "No games yet" : "Finding your games", 30, Theme.Fg, 14),
                Center(Library.Loaded ? "Laggy looks in Steam, Epic, GOG, EA, Ubisoft and Riot by itself. For a game from somewhere else, use Add game." : "Laggy reads them from Steam and the other launchers.", 16, Theme.Sub, 6));
            empty.VerticalAlignment = VerticalAlignment.Center;
            card.Body.Children.Add(empty);
            return card;
        }
        var p = game.Palette;
        var state = GameState.Of(game);
        if (BigArt.Of(game) is { } banner) BigArt.Follow(card.Art(banner, 0.08, 1, 0.05, 0.24, 0.56, 0.80), banner, game.Look.Tall);
        else if (game.Small != null) card.Art(new ImageBrush(game.Small) { Stretch = Stretch.UniformToFill }, 0.08, 1, 0.05, 0.24, 0.56, 0.80);
        else card.Body.Children.Add(new Ellipse { Width = 220, Height = 220, Fill = game.AvatarBrush, VerticalAlignment = VerticalAlignment.Center });

        bool on = Library.Boosted(game);
        var bolt = CardParts.Round(Ph.Bolt, 54, 27, on ? Brushes.White : p.End, on ? p.Deep : Brushes.White, GameState.BoltTip(game), () => Library.FlipBoost(game));
        var face = CardParts.Face(game.AvatarBrush, 54);
        var name = CardParts.Label(state.Status, 19, p.Ink, FontWeights.Bold);
        var seal = Ph.Icon(Ph.Seal, 19, p.Ink);
        seal.Margin = new Thickness(7, 2, 0, 0);
        seal.HorizontalAlignment = HorizontalAlignment.Left;
        var status = new DockPanel { Children = { name } };
        if (game.Installed) status.Children.Add(seal);
        var who = Ui.Stack(status, CardParts.Label(game.Played, 14, p.Mute, FontWeights.Medium));
        who.VerticalAlignment = VerticalAlignment.Center;
        who.Margin = new Thickness(10, 0, 10, 0);
        var top = new DockPanel { Margin = new Thickness(24, 44, 24, 0), Height = 54, VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(bolt, Side.Right);
        top.Children.Add(face);
        top.Children.Add(bolt);
        top.Children.Add(who);
        card.Body.Children.Add(top);

        Button sliders = null!;
        sliders = CardParts.Round(Ph.Sliders, 54, 27, p.Deep, Brushes.White, "Settings while you play", () => SessionSwitches.Open(sliders, game, window));
        sliders.HorizontalAlignment = HorizontalAlignment.Right;
        sliders.VerticalAlignment = VerticalAlignment.Top;
        sliders.Margin = new Thickness(0, 107, 24, 0);
        card.Body.Children.Add(sliders);
        _sliders = sliders;

        var fps = CardParts.Label(game.Fps is { } f ? $"{f:0} fps" : "No fps", 16, Brushes.White, FontWeights.Bold);
        fps.VerticalAlignment = VerticalAlignment.Center;
        var stat = new Border { Height = 54, CornerRadius = new CornerRadius(27), Background = p.Soft, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), ToolTip = GameState.FpsTip(game), Child = fps };
        var play = CardParts.Pill(state.Label, state.Icon, 54, 17, 20, p.Pill, p.End, () => _ = Library.PlayAsync(game));
        play.ToolTip = state.Tip;
        play.IsEnabled = state.Enabled;
        AutomationProperties.SetHelpText(play, state.Tip);
        var pin = CardParts.Round(Library.Pinned(game) ? Ph.Bookmark : Ph.BookmarkLine, 54, 27, Brushes.White, p.Deep, GameState.PinTip(game), () => Library.FlipPin(game));
        pin.Margin = new Thickness(8, 0, 0, 0);
        var row = new DockPanel();
        DockPanel.SetDock(stat, Side.Left);
        DockPanel.SetDock(pin, Side.Right);
        row.Children.Add(stat);
        row.Children.Add(pin);
        row.Children.Add(play);
        var bottom = Ui.Stack(
            CardParts.Label(game.Name, 32, p.Ink, FontWeights.Bold),
            CardParts.Label(game.Line, 19, p.Mute, FontWeights.Bold, -2),
            new Border { Height = 18 }, row);
        bottom.VerticalAlignment = VerticalAlignment.Bottom;
        bottom.Margin = new Thickness(24, 0, 24, 24);
        card.Body.Children.Add(bottom);
        if (_heroExe != null && _heroExe != game.Exe) CardParts.Slide(card, 40);
        _heroExe = game.Exe;
        return card;
    }
}
