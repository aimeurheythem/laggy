using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Laggy.Community;
using Microsoft.Win32;

namespace Laggy;

/// <summary>
/// The Laggy community: a social feed where players share clips and screenshots, ask about lag, FPS and settings,
/// and help each other. Reading needs no account; posting, commenting, liking and reporting need Discord sign-in.
/// Everything lives on the community's Supabase project (Community/supabase-setup.sql), which enforces who may do
/// what. The page talks to the server only when it is opened, scrolled or clicked: no timers, no background polling.
/// </summary>
public sealed class CommunityPage(DashboardPage? home = null) : PageBase, ICommunityHost
{
    /// <summary>
    /// The page is Home: the community feed in the middle and the dashboard cards (<see cref="DashboardPage"/>) in the
    /// columns beside it. On a narrow window the cards fold into a "Your PC" panel above the feed.
    /// </summary>
    private readonly DashboardPage? _home = home;
    private FrameworkElement[]? _cards;
    private readonly StackPanel _toolsBody = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 12, 0, 0) };
    private readonly StackPanel _tools = new() { MaxWidth = 680, Margin = new Thickness(20, 20, 20, 0), Visibility = Visibility.Collapsed };
    private TextBlock? _toolsChevron;
    private const string NavTitle = "Home";
    private const double WideWidth = 900; // below this the right column folds into chips and a bell menu
    private const double HugeWidth = 1380; // from here: a column on each side of the feed
    private static CommunityClient Api => CommunityClient.Shared;

    private readonly Grid _root = new() { Background = Theme.Bg };
    private readonly Grid _overlay = new() { Visibility = Visibility.Collapsed };
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false,
    };
    private readonly ContentControl _bar = new() { Focusable = false };
    private readonly Grid _columns = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(20, 20, 20, 0) };
    private readonly StackPanel _main = new() { MaxWidth = 680 };
    private readonly StackPanel _side = new();
    private readonly StackPanel _left = new() { Visibility = Visibility.Collapsed };
    private readonly ColumnDefinition _sideColumn = new() { Width = new GridLength(300) };
    private readonly ColumnDefinition _gapColumn = new() { Width = new GridLength(28) };
    private readonly ColumnDefinition _leftColumn = new() { Width = new GridLength(0) };
    private readonly ColumnDefinition _leftGapColumn = new() { Width = new GridLength(0) };

    private enum Screen { None, Feed, Post, Queue }
    private Screen _view;
    private int _gen; // bumps on every navigation, so a late answer never draws over a newer view
    private bool _wide = true;
    private bool _huge;

    // Feed state.
    private string? _category;
    private string _query = "";
    private readonly List<Post> _posts = [];
    private readonly StackPanel _list = new();
    private readonly StackPanel _samples = new() { Margin = new Thickness(0, 0, 0, 40) }; // dev build only: example posts (SampleFeed)
    private readonly Border _footer = new() { Padding = new Thickness(0, 4, 0, 24) };
    private bool _more;
    private bool _loading;
    private long? _openPost;

    // Account state.
    private CancellationTokenSource? _signIn;
    private readonly List<Notice> _notices = [];
    private bool _noticesChecked;
    private DispatcherTimer? _searchDelay;
    private TextBox? _search;

    public override string Title => NavTitle;
    public override string Subtitle => _home?.Subtitle ?? "Share clips, ask about lag and FPS, and help other players.";
    public override bool ScrollsItself => true;
    public override bool Immersive => true;

    public CommunityUser? User => Api.SignedIn ? Api.User : null;
    public ScrollViewer Scroller => _scroll;

    protected override FrameworkElement Build()
    {
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition());
        _root.Children.Add(_bar);

        // Left column (big windows only), the feed, and the right column, centred together.
        _columns.ColumnDefinitions.Add(_leftColumn);
        _columns.ColumnDefinitions.Add(_leftGapColumn);
        _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _columns.ColumnDefinitions.Add(_gapColumn);
        _columns.ColumnDefinitions.Add(_sideColumn);
        _columns.Children.Add(_left);
        Grid.SetColumn(_main, 2);
        _columns.Children.Add(_main);
        Grid.SetColumn(_side, 4);
        _columns.Children.Add(_side);
        _left.VerticalAlignment = _side.VerticalAlignment = VerticalAlignment.Top;
        if (_home == null) _scroll.Content = _columns;
        else
        {
            // Home: the bar stays on top, the feed in the middle, the dashboard cards beside it (or folded above it).
            _ = _home.View; // builds the cards
            _cards = _home.HomeCards;
            BuildTools();
            var all = new StackPanel();
            all.Children.Add(_tools);
            all.Children.Add(_columns);
            _scroll.Content = all;
        }
        Grid.SetRow(_scroll, 1);
        _root.Children.Add(_scroll);
        _scroll.ScrollChanged += (_, e) =>
        {
            if (e.VerticalChange != 0 || e.ExtentHeightChange != 0) MaybeLoadMore();
            Pin(_left);
            Pin(_side);
        };
        _left.SizeChanged += (_, _) => Pin(_left);
        _side.SizeChanged += (_, _) => Pin(_side);
        _root.SizeChanged += (_, e) =>
        {
            bool huge = e.NewSize.Width >= HugeWidth;
            bool wide = e.NewSize.Width >= WideWidth;
            _columns.Width = Math.Max(0, Math.Min(e.NewSize.Width - 40, huge ? 1480 : wide ? 1028 : 680));
            _main.MaxWidth = huge ? 760 : 680;
            if (wide == _wide && huge == _huge) return;
            _wide = wide;
            _huge = huge;
            if (_view != Screen.None) Relayout();
            else
            {
                Rails();
                PlaceCards(null, null, null);
            }
        };

        Grid.SetRowSpan(_overlay, 2);
        _root.Children.Add(_overlay);
        return _root;
    }

    public override void Shown()
    {
        _home?.Shown();
        if (!CommunityConfig.Ready || App.SelfTest)
        {
            ShowOffline();
            return;
        }
        if (_view == Screen.None || (_view == Screen.Feed && _posts.Count == 0 && !_loading)) _ = ShowFeed();
    }

    public override void Hidden()
    {
        _home?.Hidden();
        _searchDelay?.Stop();
        VideoBox.PauseAll();
    }

    /// <summary>One check at startup for comments on the user's posts, shown as a dot on the sidebar item. Skipped while a game runs.</summary>
    internal static async Task CheckAtStartup(MainWindow window)
    {
        if (App.SelfTest || !CommunityConfig.Ready || !Api.SignedIn) return;
        try
        {
            if (await Task.Run(() => Net.NetServices.Games.Find()) != null) return;
            await Api.RefreshUser(); // name and picture may have changed on Discord; also feeds the sidebar picture
            if (!Api.SignedIn) return;
            var found = await Api.Notifications(AppSettings.Current.CommunitySeen);
            if (found.Count > 0) window.SetBadge(NavTitle, true);
        }
        catch (CommunityException) { }
        catch (Exception ex) { Log.Write("Community: startup notifications check failed: " + ex.Message); }
    }

    // ================================================================ layout

    private void Clear(Screen view)
    {
        _view = view;
        ShowTools();
        _gen++;
        _main.Children.Clear();
        CloseOverlay();
        VideoBox.PauseAll();
        _scroll.ScrollToTop();
    }

    /// <summary>Redraws the parts that depend on the account or the window width: top bar, right column, chips.</summary>
    private void Relayout()
    {
        _bar.Content = TopBar();
        Rails();
        BuildSide();

        if (_main.Children.Count > 0 && _main.Children[0] is FrameworkElement { Tag: "chips" }) _main.Children.RemoveAt(0);
        if (_view == Screen.Feed && !_wide) _main.Children.Insert(0, Chips());
    }

    private void ShowOffline()
    {
        _view = Screen.None;
        _bar.Content = null;
        _main.Children.Clear();
        Rails();
        PlaceCards(null, null, null);
        ShowTools();
        var text = App.SelfTest && CommunityConfig.Ready
            ? "The community stays offline in the self-test, which never goes on the internet."
            : "This build of Laggy isn't connected to the community server yet.";
        var panel = new StackPanel { Margin = new Thickness(28, 26, 28, 28) };
        var icon = Kit.Glyph(Kit.GComment, 28, Theme.Accent);
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(icon);
        var title = Ui.Display("Community is coming", 22);
        title.Margin = new Thickness(0, 14, 0, 6);
        panel.Children.Add(title);
        panel.Children.Add(Kit.Text(text, 14, Theme.Sub));
        if (Edition.Dev && !CommunityConfig.Ready)
            panel.Children.Add(Ui.Note("To connect it: create the Supabase project, run Community/supabase-setup.sql, then fill in Community/CommunityConfig.cs. The steps are in Community/SETUP.md."));
        _main.Children.Add(Kit.CardBox(panel));
    }

    // ---------------------------------------------------------------- top bar

    private UIElement TopBar()
    {
        var grid = new Grid { Height = 64, Margin = new Thickness(20, 0, 16, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 160 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MaxWidth = 460 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 160 });

        grid.Children.Add(Account());

        _search = new TextBox
        {
            Style = Ui.S("Pill"),
            Tag = "Search the community",
            Text = _query,
            MaxLength = 80,
            TextWrapping = TextWrapping.NoWrap,
            AcceptsReturn = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 12, 0),
        };
        Kit.AutomationName(_search, "Search the community");
        var search = _search;
        search.TextChanged += (_, _) =>
        {
            _searchDelay ??= NewSearchTimer();
            _searchDelay.Stop();
            _searchDelay.Start();
        };
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _searchDelay?.Stop();
                Search(search.Text.Trim());
            }
            else if (e.Key == Key.Escape && search.Text.Length > 0)
            {
                search.Clear();
                _searchDelay?.Stop();
                Search("");
            }
        };
        search.Padding = new Thickness(28, 0, 0, 0); // room for the magnifier
        // The hint is drawn by the template beside the text, not inside it: move it by the same padding, so the
        // caret starts where the hint does.
        search.Loaded += (_, _) =>
        {
            if (search.Template?.FindName("Hint", search) is TextBlock hint) hint.Margin = new Thickness(16 + search.Padding.Left, 0, 16, 1);
        };
        var searchHost = new Grid { VerticalAlignment = VerticalAlignment.Center };
        searchHost.Children.Add(search);
        var magnifier = Kit.Glyph(Kit.GSearch, 14, Theme.Dim);
        magnifier.HorizontalAlignment = HorizontalAlignment.Left;
        magnifier.Margin = new Thickness(30, 0, 0, 1);
        magnifier.IsHitTestVisible = false;
        searchHost.Children.Add(magnifier);
        Grid.SetColumn(searchHost, 1);
        grid.Children.Add(searchHost);

        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var user = User;
        if (user?.IsAdmin == true) right.Children.Add(Kit.IconButton(Kit.GShield, "Moderation", () => _ = ShowQueue(), 16));
        if (user != null && !_wide)
        {
            Button? bell = null;
            bell = Kit.IconButton(Kit.GBell, "Replies to you", () => ShowNoticesPopup(bell!), 16);
            right.Children.Add(bell);
        }
        var create = new Button
        {
            Style = Ui.S("BtnPrimary"),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { CreateIcon(), new TextBlock { Text = "Create post", Margin = new Thickness(8, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center } } },
            Margin = new Thickness(8, 0, 4, 0),
            MinHeight = 38,
            Padding = new Thickness(16, 6, 18, 7),
        };
        Round(create, 19);
        create.Click += (_, _) => { if (CanPost()) OpenComposer(null, false); };
        right.Children.Add(create);
        if (user != null)
        {
            Button? more = null;
            more = Kit.IconButton(Kit.GMore, "Account", () => Kit.Menu(more!, new Kit.MenuEntry?[]
            {
                new("Signed in as " + user.Name),
                new("Sign out", () => _ = SignOut(), Kit.GSignOut),
            }), 15);
            right.Children.Add(more);
        }
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);

        return new Border { Background = Theme.Bg, BorderBrush = Theme.LayerStroke, BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
    }

    private static readonly SolidColorBrush DiscordBlue = Frozen(Color.FromRgb(0x58, 0x65, 0xF2));

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>Discord's own blurple for the sign-in button, so people recognise what they sign in with.</summary>
    private static readonly Lazy<Style> DiscordStyle = new(() =>
    {
        static SolidColorBrush B(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
        var normal = B(0x58, 0x65, 0xF2);
        var hover = B(0x47, 0x52, 0xC4);
        var pressed = B(0x3C, 0x45, 0xA5);
        var style = new Style(typeof(Button), Ui.S("BtnPrimary"));
        style.Setters.Add(new Setter(Control.BackgroundProperty, normal));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, normal));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
        foreach (var (property, brush) in new[] { (UIElement.IsMouseOverProperty, hover), (ButtonBase.IsPressedProperty, pressed) })
        {
            var trigger = new Trigger { Property = property, Value = true };
            trigger.Setters.Add(new Setter(Control.BackgroundProperty, brush));
            trigger.Setters.Add(new Setter(Control.BorderBrushProperty, brush));
            trigger.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            style.Triggers.Add(trigger);
        }
        style.Seal();
        return style;
    });

    /// <summary>The "+" on the Create post button.</summary>
    private static FrameworkElement CreateIcon() => new TextBlock
    {
        Text = Kit.GAdd,
        FontFamily = Theme.Icons,
        FontSize = 14,
        FontWeight = FontWeights.Bold,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Gives a button template's border rounder corners (pills).</summary>
    private static void Round(Button b, double radius) =>
        b.Resources[typeof(Border)] = new Style(typeof(Border)) { Setters = { new Setter(Border.CornerRadiusProperty, new CornerRadius(radius)) } };

    /// <summary>Top left: the Discord avatar and name, or the sign-in button.</summary>
    private UIElement Account()
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (_signIn != null)
        {
            line.Children.Add(Kit.Text("Finish signing in in your browser…", 13.5, Theme.Sub));
            line.Children.Add(Ui.Btn("Cancel", () => _signIn?.Cancel(), "BtnSubtle"));
            return line;
        }
        var user = User;
        if (user == null)
        {
            var b = new Button
            {
                Style = DiscordStyle.Value,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { Kit.DiscordLogo(18, Brushes.White), new TextBlock { Text = "Sign in with Discord", Margin = new Thickness(9, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center } },
                },
                MinHeight = 38,
                Padding = new Thickness(14, 6, 16, 7),
            };
            Round(b, 19);
            b.Click += (_, _) => _ = SignIn();
            b.ToolTip = "Anyone can read. Sign in to post, comment and like. Posts show your Discord name and picture, nothing else.";
            line.Children.Add(b);
            return line;
        }
        line.Children.Add(Kit.Avatar(user.Name, user.AvatarUrl, 38));
        var who = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        who.Children.Add(new TextBlock { Text = user.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200 });
        who.Children.Add(new TextBlock
        {
            Text = user.Banned ? "Can't post (banned)" : user.IsAdmin ? "Moderator" : "Laggy community",
            FontSize = 12,
            Foreground = user.Banned ? Theme.Critical : Theme.Dim,
        });
        line.Children.Add(who);
        return line;
    }

    private DispatcherTimer NewSearchTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (_search != null && _search.Text.Trim() != _query) Search(_search.Text.Trim());
        };
        return t;
    }

    private void Search(string query)
    {
        if (query == _query && _view == Screen.Feed) return;
        _query = query;
        if (_view != Screen.Feed) _ = ShowFeed();
        else _ = Reload();
    }

    // ---------------------------------------------------------------- right column

    /// <summary>
    /// Big window: feeds and rules on the left, replies (or sign-in) on the right.
    /// Medium window: all of it in the right column.
    /// </summary>
    private void BuildSide()
    {
        if (!_wide)
        {
            PlaceCards(null, null, null);
            return;
        }
        var feeds = SideCard("Feeds", Feeds());
        var rules = SideCard("Before you post", Rules());
        var you = User != null ? SideCard("Replies to you", NoticeList(_huge ? 6 : 4)) : JoinCard();
        PlaceCards(feeds, rules, you);
    }

    /// <summary>Sets the side columns' widths for the window size and empties them.</summary>
    private void Rails()
    {
        _side.Children.Clear();
        _left.Children.Clear();
        _sideColumn.Width = new GridLength(_huge ? 340 : _wide ? 320 : 0);
        _gapColumn.Width = new GridLength(_wide ? 28 : 0);
        _leftColumn.Width = new GridLength(_huge ? 340 : 0);
        _leftGapColumn.Width = new GridLength(_huge ? 28 : 0);
        _side.Visibility = _wide ? Visibility.Visible : Visibility.Collapsed;
        _left.Visibility = _huge ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Fills the emptied side columns: the community cards (null when offline or narrow) and, on Home, the dashboard
    /// cards. Big window: the PC cards on the left, the account, feeds and the rest on the right. Medium: all in the
    /// right column. Narrow: the PC cards go in the folded "Your PC" panel above the feed.
    /// </summary>
    private void PlaceCards(Border? feeds, Border? rules, Border? you)
    {
        _toolsBody.Children.Clear();
        UIElement?[] left, right;
        var c = _cards;
        if (c == null)
        {
            left = _huge ? [feeds, rules] : [];
            right = _huge ? [you] : [feeds, you, rules];
        }
        else if (!_wide)
        {
            foreach (var card in c) _toolsBody.Children.Add(card);
            left = right = [];
        }
        else if (_huge)
        {
            left = [c[0], c[1], c[2], c[3], c[4], c[5]];
            right = [you, feeds, c[6], c[7], rules];
        }
        else
        {
            left = [];
            right = [c[0], c[1], you, c[2], c[3], feeds, c[4], c[5], c[6], c[7], rules];
        }
        foreach (var e in left) if (e != null) _left.Children.Add(e);
        foreach (var e in right) if (e != null) _side.Children.Add(e);
        ShowTools();
    }

    /// <summary>Narrow Home: the dashboard cards folded into one panel above the feed, opened on a click.</summary>
    private void BuildTools()
    {
        _toolsChevron = new TextBlock { Text = "", FontFamily = Theme.Icons, FontSize = 12, Foreground = Theme.Sub, VerticalAlignment = VerticalAlignment.Center };
        var text = Ui.Stack(
            new TextBlock { Text = "Your PC", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg },
            new TextBlock { Text = "Boost and play, RAM boost, timer, startup, storage, health check", FontSize = 12.5, Foreground = Theme.Dim, TextTrimming = TextTrimming.CharacterEllipsis });
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(text);
        Grid.SetColumn(_toolsChevron, 1);
        head.Children.Add(_toolsChevron);
        var toggle = new Button
        {
            Style = Ui.S("BtnSubtle"),
            Content = head,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(16, 10, 16, 10),
        };
        Kit.AutomationName(toggle, "Show your PC cards");
        // The button's template centres its content: size the row to the button so the text sits left and the chevron right.
        toggle.SizeChanged += (_, e) => head.Width = Math.Max(0, e.NewSize.Width - toggle.Padding.Left - toggle.Padding.Right - 2);
        toggle.Click += (_, _) =>
        {
            bool open = _toolsBody.Visibility != Visibility.Visible;
            _toolsBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _toolsChevron.Text = open ? "" : "";
            Kit.AutomationName(toggle, open ? "Hide your PC cards" : "Show your PC cards");
        };
        var card = Kit.CardBox(toggle);
        _tools.Children.Add(card);
        _tools.Children.Add(_toolsBody);
    }

    private void ShowTools() =>
        _tools.Visibility = _cards != null && !_wide && _view is Screen.Feed or Screen.None ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Keeps a side column in view while the feed scrolls, like the side bars of social apps.
    /// A column taller than the window scrolls with the feed until its bottom shows, then stays.
    /// </summary>
    private void Pin(FrameworkElement column)
    {
        if (column.Visibility != Visibility.Visible) return;
        double overflow = Math.Max(0, column.ActualHeight + 40 - _scroll.ViewportHeight);
        // On Home the columns start below the tiles and the bar: they stick only once scrolled that far.
        double start = _home != null && _scroll.Content is UIElement content ? _columns.TranslatePoint(new Point(), content).Y : 0;
        double y = Math.Max(0, _scroll.VerticalOffset - start - overflow);
        if (column.RenderTransform is TranslateTransform t) t.Y = y;
        else column.RenderTransform = new TranslateTransform(0, y);
    }

    /// <summary>Signed out: what joining gets you, with the sign-in button.</summary>
    private Border JoinCard()
    {
        var panel = new StackPanel { Margin = new Thickness(16, 0, 16, 16) };
        panel.Children.Add(Kit.Text("Post clips and screenshots, ask about lag and FPS, and like or answer other players. Anyone can read without an account.", 13, Theme.Sub));
        var b = new Button
        {
            Style = DiscordStyle.Value,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { Kit.DiscordLogo(16, Brushes.White), new TextBlock { Text = "Sign in with Discord", Margin = new Thickness(8, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center } },
            },
            MinHeight = 36,
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Round(b, 18);
        b.Click += (_, _) => _ = SignIn();
        panel.Children.Add(b);
        return SideCard("Join the community", panel);
    }

    private static Border SideCard(string title, UIElement content)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg, Margin = new Thickness(16, 14, 16, 8) });
        panel.Children.Add(content);
        var card = Kit.CardBox(panel);
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    private UIElement Feeds()
    {
        var panel = new StackPanel { Margin = new Thickness(6, 0, 6, 8) };
        panel.Children.Add(FeedRow(null, "All posts"));
        foreach (var c in CommunityConfig.Categories) panel.Children.Add(FeedRow(c.Id, c.Label));
        return panel;
    }

    private Button FeedRow(string? id, string label)
    {
        bool on = _view == Screen.Feed && _category == id;
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(8),
            Background = on ? Theme.Accent : Theme.Control,
            Child = new TextBlock { Text = Kit.CategoryGlyph(id), FontFamily = Theme.Icons, FontSize = 14, Foreground = on ? Theme.OnAccent : Theme.Sub, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        line.Children.Add(new TextBlock { Text = label, FontSize = 14, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Theme.Fg, Margin = new Thickness(12, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Style = Ui.S("Ghost"), Content = line, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6, 10, 6), Background = on ? Theme.Group : Brushes.Transparent };
        b.Click += (_, _) => PickCategory(id);
        return b;
    }

    /// <summary>Narrow window: the feeds as a row of chips over the feed.</summary>
    private FrameworkElement Chips()
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 10), Tag = "chips" };
        var options = new List<(string? Id, string Label)> { (null, "All") };
        options.AddRange(CommunityConfig.Categories.Select(c => ((string?)c.Id, c.Label)));
        foreach (var (id, label) in options)
        {
            bool on = _category == id;
            var b = new Button
            {
                Style = Ui.S("Ghost"),
                Content = label,
                Background = on ? Theme.Accent : Theme.Layer,
                Foreground = on ? Theme.OnAccent : Theme.Sub,
                Padding = new Thickness(14, 6, 14, 7),
                Margin = new Thickness(0, 0, 8, 8),
                FontWeight = FontWeights.SemiBold,
            };
            Round(b, 16);
            b.Click += (_, _) => PickCategory(id);
            wrap.Children.Add(b);
        }
        return wrap;
    }

    private void PickCategory(string? id)
    {
        _category = id;
        if (_view != Screen.Feed) _ = ShowFeed();
        else
        {
            Relayout();
            _ = Reload();
        }
    }

    private static UIElement Rules()
    {
        var panel = new StackPanel { Margin = new Thickness(16, 0, 16, 14) };
        foreach (var rule in new[]
                 {
                     "Say which game, what you see and what you already tried.",
                     "No cheats, cracks or account selling.",
                     "Never download tools or type passwords from links strangers post.",
                 })
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var check = Kit.Glyph(Kit.GCheck, 11, Theme.Good);
            check.VerticalAlignment = VerticalAlignment.Top;
            check.Margin = new Thickness(0, 4, 10, 0);
            row.Children.Add(check);
            var text = Kit.Text(rule, 13, Theme.Sub);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            panel.Children.Add(row);
        }
        return panel;
    }

    // ---------------------------------------------------------------- replies to you

    private UIElement NoticeList(int max)
    {
        var panel = new StackPanel { Margin = new Thickness(6, 0, 6, 8) };
        if (!_noticesChecked)
        {
            panel.Children.Add(Inset(Kit.Text("Checking…", 13, Theme.Dim)));
            return panel;
        }
        if (_notices.Count == 0)
        {
            panel.Children.Add(Inset(Kit.Text("When someone comments on your posts, it shows here.", 13, Theme.Dim)));
            return panel;
        }
        foreach (var n in _notices.Take(max)) panel.Children.Add(NoticeRow(n));
        return panel;
    }

    private static FrameworkElement Inset(FrameworkElement e)
    {
        e.Margin = new Thickness(10, 0, 10, 8);
        return e;
    }

    private Button NoticeRow(Notice n)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(Kit.Avatar(n.Author, n.AuthorAvatar, 34));
        var text = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Theme.Sub };
        line.Inlines.Add(new System.Windows.Documents.Run(n.Author) { FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg });
        line.Inlines.Add(new System.Windows.Documents.Run(" commented: " + Short(n.Text, 70)));
        text.Children.Add(line);
        text.Children.Add(new TextBlock { Text = PostText.Ago(n.CreatedAt), FontSize = 12, Foreground = Theme.Accent, Margin = new Thickness(0, 2, 0, 0) });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var b = new Button { Style = Ui.S("Ghost"), Content = grid, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 8, 10, 8), ToolTip = "On: " + Short(n.PostText, 80) };
        b.Click += (_, _) => OpenPost(n.PostId);
        return b;
    }

    private void ShowNoticesPopup(Button anchor)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = "Replies to you", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg, Margin = new Thickness(16, 14, 16, 8) });
        panel.Children.Add(NoticeList(8));
        var card = Kit.CardBox(panel);
        card.Width = 340;
        card.Background = Theme.Group;
        var popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, Child = card, HorizontalOffset = -280 };
        foreach (var b in FindButtons(panel)) b.Click += (_, _) => popup.IsOpen = false;
        popup.IsOpen = true;
    }

    private static IEnumerable<Button> FindButtons(Panel panel)
    {
        foreach (var child in panel.Children)
        {
            if (child is Button b) yield return b;
            else if (child is Panel p) foreach (var inner in FindButtons(p)) yield return inner;
        }
    }

    private static string Short(string s, int max)
    {
        s = s.ReplaceLineEndings(" ").Trim();
        return s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
    }

    private async Task LoadNotices()
    {
        if (!Api.SignedIn || _noticesChecked) return;
        try
        {
            var since = AppSettings.Current.CommunitySeen;
            var found = await Api.Notifications(since);
            _notices.InsertRange(0, found.Where(f => _notices.All(n => n.CommentId != f.CommentId)));
            AppSettings.Current.CommunitySeen = found.Count > 0 ? found.Max(r => r.CreatedAt) : since ?? DateTimeOffset.UtcNow;
            AppSettings.Current.Save();
            (Application.Current.MainWindow as MainWindow)?.SetBadge(NavTitle, false);
        }
        catch (CommunityException) { }
        _noticesChecked = true;
        if (_view != Screen.None) Relayout();
    }

    // ---------------------------------------------------------------- feed

    private async Task ShowFeed()
    {
        Clear(Screen.Feed);
        int gen = _gen;
        if (Api.SignedIn && Api.User == null)
        {
            try { await Api.RefreshUser(); }
            catch (CommunityException) { }
            if (gen != _gen) return;
        }
        _main.Children.Add(ComposerCard());
        _main.Children.Add(FeedHeading());
        _main.Children.Add(_list);
        _main.Children.Add(_footer);
        _main.Children.Add(_samples); // dev build examples go under the real posts, so a new post is always on top
        Relayout();
        _ = LoadNotices();
        await Reload();
    }

    private FrameworkElement FeedHeading()
    {
        string text = _query.Length > 0 ? $"Results for \"{_query}\""
            : _category != null ? CommunityConfig.CategoryLabel(_category) : "Latest";
        return new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Dim, Margin = new Thickness(4, 6, 0, 10), Tag = "heading" };
    }

    /// <summary>"What's going on with your game?" at the top of the feed, like every social app.</summary>
    private Border ComposerCard()
    {
        var user = User;
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        // Signed out, the avatar spot shows the Discord mark: that's who you'll post as.
        top.Children.Add(user != null ? Kit.Avatar(user.Name, user.AvatarUrl, 44) : new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(22),
            Background = DiscordBlue,
            Child = Kit.DiscordLogo(22, Brushes.White),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var prompt = new Button
        {
            Style = Ui.S("Ghost"),
            Background = Theme.Group,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = 46,
            Padding = new Thickness(18, 0, 8, 0),
            Margin = new Thickness(12, 0, 0, 0),
            Cursor = Cursors.IBeam,
        };
        var promptLine = new Grid();
        promptLine.ColumnDefinitions.Add(new ColumnDefinition());
        promptLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        promptLine.Children.Add(new TextBlock
        {
            Text = user == null ? "Sign in to share a clip or ask about lag" : $"What's going on with your game, {FirstName(user.Name)}?",
            FontSize = 15,
            Foreground = Theme.Sub,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var go = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Background = user == null ? DiscordBlue : Theme.Accent,
            Child = user == null ? Kit.DiscordLogo(16, Brushes.White) : Kit.Glyph(Kit.GAdd, 13, Theme.OnAccent),
        };
        if (go.Child is FrameworkElement goIcon) goIcon.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(go, 1);
        promptLine.Children.Add(go);
        prompt.Content = promptLine;
        Round(prompt, 23);
        Kit.AutomationName(prompt, user == null ? "Sign in to post" : "Create post");
        prompt.Click += (_, _) => { if (CanPost()) OpenComposer(null, false); };
        Grid.SetColumn(prompt, 1);
        top.Children.Add(prompt);

        // Quick starts, as tinted chips under the prompt.
        var chips = new WrapPanel { Margin = new Thickness(56, 12, 0, 0) };
        chips.Children.Add(StartChip(Kit.GPhoto, "Photo", Theme.Good, Theme.GoodSoft, () => OpenComposer(null, false, "photo")));
        chips.Children.Add(StartChip(Kit.GVideo, "Clip", Theme.Critical, Theme.CriticalSoft, () => OpenComposer(null, false, "video")));
        chips.Children.Add(StartChip(Kit.GQuestion, "Ask for help", Theme.Accent, Theme.AccentSoft, () => OpenComposer(null, true)));
        chips.Children.Add(StartChip(Kit.GPc, "Share my setup", Theme.Sub, Theme.Control, () => OpenComposer(null, false, "setup")));

        var panel = new StackPanel { Margin = new Thickness(16, 16, 16, 14) };
        panel.Children.Add(top);
        panel.Children.Add(chips);
        var card = Kit.CardBox(panel);
        card.Margin = new Thickness(0, 0, 0, 16);
        return card;
    }

    private Button StartChip(string glyph, string label, Brush fg, Brush bg, Action open)
    {
        var b = new Button
        {
            Style = Ui.S("Ghost"),
            Background = bg,
            Padding = new Thickness(12, 6, 14, 7),
            Margin = new Thickness(0, 0, 8, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { Kit.Glyph(glyph, 14, fg), new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg, Margin = new Thickness(8, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center } },
            },
        };
        Round(b, 16);
        b.Click += (_, _) => { if (CanPost()) open(); };
        return b;
    }

    private static string FirstName(string name)
    {
        var first = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
        return first.Length > 20 ? first[..20] : first;
    }

    /// <summary>New filter or search: reloads the list under the composer without rebuilding the top bar (keeps focus).</summary>
    private async Task Reload()
    {
        if (_view != Screen.Feed) return;
        _gen++;
        int gen = _gen;
        for (int i = 0; i < _main.Children.Count; i++)
            if (_main.Children[i] is TextBlock { Tag: "heading" })
            {
                _main.Children.RemoveAt(i);
                _main.Children.Insert(i, FeedHeading());
            }
        _posts.Clear();
        DrawSamples();
        _list.Children.Clear();
        _list.Children.Add(Skeleton());
        _list.Children.Add(Skeleton());
        _footer.Child = null;
        _more = false;
        _loading = true;
        try
        {
            var page = await Api.Feed(_category, _query.Length > 0 ? _query : null, null);
            if (gen != _gen) return;
            _list.Children.Clear();
            Append(page);
        }
        catch (CommunityException ex)
        {
            if (gen != _gen) return;
            _list.Children.Clear();
            _list.Children.Add(ErrorCard("Can't load the feed", ex.Message, () => _ = Reload()));
        }
        finally
        {
            if (gen == _gen) _loading = false;
        }
    }

    /// <summary>Dev build with a community-samples folder: example posts above the real feed, clearly labelled.</summary>
    private void DrawSamples()
    {
        _samples.Children.Clear();
        if (!SampleFeed.Enabled || _category != null || _query.Length > 0) return;
        var label = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 10, 0, 10) };
        label.Children.Add(Kit.Chip("Samples", Theme.Caution, Theme.CautionSoft));
        label.Children.Add(new TextBlock { Text = "Example posts, dev build only. Not on the server.", FontSize = 13, Foreground = Theme.Dim, Margin = new Thickness(10, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
        _samples.Children.Add(label);
        foreach (var post in SampleFeed.Posts()) _samples.Children.Add(new PostCard(post, this, false));
    }

    private void Append(List<Post> page)
    {
        foreach (var p in page.Where(p => _posts.All(x => x.Id != p.Id)))
        {
            _posts.Add(p);
            _list.Children.Add(new PostCard(p, this, false));
        }
        _more = page.Count >= CommunityClient.PageSize;
        if (_posts.Count == 0)
        {
            _list.Children.Add(EmptyCard());
            _footer.Child = null;
            return;
        }
        _footer.Child = _more ? null : new TextBlock
        {
            Text = "You're all caught up.",
            FontSize = 13,
            Foreground = Theme.Dim,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
    }

    private void MaybeLoadMore()
    {
        if (_view != Screen.Feed || !_more || _loading) return;
        if (_scroll.VerticalOffset + _scroll.ViewportHeight < _scroll.ExtentHeight - 900) return;
        _ = LoadMore();
    }

    private async Task LoadMore()
    {
        int gen = _gen;
        _loading = true;
        _footer.Child = Skeleton();
        try
        {
            var page = await Api.Feed(_category, _query.Length > 0 ? _query : null, _posts.Count > 0 ? _posts[^1] : null);
            if (gen != _gen) return;
            _footer.Child = null;
            Append(page);
        }
        catch (CommunityException ex)
        {
            if (gen != _gen) return;
            _more = false; // the Try again button loads them; scrolling doesn't keep retrying
            _footer.Child = ErrorCard("Can't load older posts", ex.Message, () => { _more = true; _ = LoadMore(); });
        }
        finally
        {
            if (gen == _gen) _loading = false;
        }
    }

    private Border EmptyCard()
    {
        string title = _query.Length > 0 ? $"Nothing matches \"{_query}\""
            : _category != null ? $"No posts in {CommunityConfig.CategoryLabel(_category)} yet" : "No posts yet";
        var panel = new StackPanel { Margin = new Thickness(28, 30, 28, 30), HorizontalAlignment = HorizontalAlignment.Center };
        var icon = Kit.Glyph(_query.Length > 0 ? Kit.GSearch : Kit.GComment, 30, Theme.Dim);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(icon);
        var t = Kit.Text(title, 17, Theme.Fg, FontWeights.SemiBold);
        t.TextAlignment = TextAlignment.Center;
        t.Margin = new Thickness(0, 14, 0, 6);
        panel.Children.Add(t);
        var s = Kit.Text(_query.Length > 0 ? "Try other words, or ask it as a question." : "Be the first: share a clip, a screenshot of your settings, or a problem you want fixed.", 13.5, Theme.Sub);
        s.TextAlignment = TextAlignment.Center;
        s.MaxWidth = 380;
        panel.Children.Add(s);
        var b = Ui.Btn("Create post", () => { if (CanPost()) OpenComposer(null, false); }, "BtnPrimary");
        b.Margin = new Thickness(0, 16, 0, 0);
        b.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(b);
        return Kit.CardBox(panel);
    }

    private static Border Skeleton()
    {
        static Border Bar(double w, double h, double top) => new() { Width = w, Height = h, CornerRadius = new CornerRadius(h / 2), Background = Theme.Group, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, top, 0, 0) };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = Theme.Group });
        head.Children.Add(new StackPanel { Margin = new Thickness(12, 4, 0, 0), Children = { Bar(140, 12, 0), Bar(90, 10, 8) } });
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(head);
        panel.Children.Add(Bar(420, 12, 18));
        panel.Children.Add(Bar(300, 12, 10));
        panel.Children.Add(new Border { Height = 200, CornerRadius = new CornerRadius(8), Background = Theme.Group, Margin = new Thickness(0, 16, 0, 0) });
        var card = Kit.CardBox(panel);
        card.Margin = new Thickness(0, 0, 0, 14);
        card.Opacity = 0.7;
        return card;
    }

    private static Border ErrorCard(string title, string message, Action retry)
    {
        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
        panel.Children.Add(Kit.Text(title, 15, Theme.Fg, FontWeights.SemiBold));
        var m = Kit.Text(message, 13.5, Theme.Sub);
        m.Margin = new Thickness(0, 4, 0, 12);
        panel.Children.Add(m);
        var b = Ui.Btn("Try again", retry);
        b.Margin = new Thickness(0);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(b);
        var card = Kit.CardBox(panel);
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    // ---------------------------------------------------------------- one post

    public void OpenPost(long id) => _ = ShowPost(id);

    private async Task ShowPost(long id)
    {
        Clear(Screen.Post);
        _openPost = id;
        int gen = _gen;
        Relayout();
        var back = new Button
        {
            Style = Ui.S("Ghost"),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Kit.Glyph(Kit.GBack, 13), new TextBlock { Text = "Back to the feed", Margin = new Thickness(10, 0, 0, 1) } } },
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(-6, 0, 0, 10),
        };
        back.Click += (_, _) => _ = ShowFeed();
        _main.Children.Add(back);
        var holder = new ContentControl { Focusable = false, Content = Skeleton() };
        _main.Children.Add(holder);
        try
        {
            if (Api.SignedIn && Api.User == null) await Api.RefreshUser();
            var post = await Api.GetPost(id);
            if (gen != _gen) return;
            holder.Content = new PostCard(post, this, true);
        }
        catch (CommunityException ex)
        {
            if (gen != _gen) return;
            holder.Content = ErrorCard("Can't open this post", ex.Message, () => _ = ShowPost(id));
        }
    }

    // ---------------------------------------------------------------- moderation

    private async Task ShowQueue()
    {
        Clear(Screen.Queue);
        int gen = _gen;
        Relayout();
        _main.Children.Add(Ui.Display("Moderation", 24));
        var note = Kit.Text("Reported posts and comments, and posts hidden after 3 reports. Hiding or showing marks their reports as reviewed.", 13.5, Theme.Sub);
        note.Margin = new Thickness(0, 4, 0, 16);
        _main.Children.Add(note);
        var list = new StackPanel();
        _main.Children.Add(list);
        list.Children.Add(Skeleton());
        try
        {
            var items = await Api.Queue();
            if (gen != _gen) return;
            list.Children.Clear();
            if (items.Count == 0)
            {
                list.Children.Add(Kit.CardBox(Kit.Text("Nothing to review. No open reports and no hidden posts.", 14, Theme.Sub), new Thickness(20, 18, 20, 18)));
                return;
            }
            foreach (var item in items) list.Children.Add(QueueCard(item));
        }
        catch (CommunityException ex)
        {
            if (gen != _gen) return;
            list.Children.Clear();
            list.Children.Add(ErrorCard("Can't load the moderation list", ex.Message, () => _ = ShowQueue()));
        }
    }

    private Border QueueCard(QueueItem item)
    {
        var panel = new StackPanel { Margin = new Thickness(16, 14, 16, 10) };
        var tags = new WrapPanel();
        tags.Children.Add(Kit.Chip(item.Kind == "thread" ? "Post" : "Comment", Theme.Sub, Theme.Control));
        if (item.Hidden) tags.Children.Add(Spaced(Kit.Chip("Hidden", Theme.Caution, Theme.CautionSoft)));
        if (item.AuthorBanned) tags.Children.Add(Spaced(Kit.Chip("Author banned", Theme.Critical, Theme.CriticalSoft)));
        if (item.MediaCount > 0) tags.Children.Add(Spaced(Kit.Chip(item.MediaCount == 1 ? "1 attachment" : $"{item.MediaCount} attachments", Theme.Sub, Theme.Control)));
        panel.Children.Add(tags);
        var text = Kit.Text(Short(item.Text, 280), 14, Theme.Fg);
        text.Margin = new Thickness(0, 10, 0, 4);
        panel.Children.Add(text);
        var reports = item.Reports == 1 ? "1 open report" : $"{item.Reports} open reports";
        panel.Children.Add(Kit.Text($"{item.Author}, {PostText.Ago(item.CreatedAt)}. {reports}.", 12.5, Theme.Dim));
        if (!string.IsNullOrWhiteSpace(item.Reasons)) panel.Children.Add(Kit.Text("Reasons: " + item.Reasons, 12.5, Theme.Dim));

        var actions = new WrapPanel { Margin = new Thickness(-10, 8, 0, 0) };
        void Add(string label, Func<bool>? confirm, Func<Task> run)
        {
            var b = new Button { Style = Ui.S("Ghost"), Content = label, FontWeight = FontWeights.SemiBold };
            b.Click += (_, _) => _ = Act(confirm, run, () => _ = ShowQueue());
            actions.Children.Add(b);
        }
        var open = new Button { Style = Ui.S("Ghost"), Content = "Open post", FontWeight = FontWeights.SemiBold };
        open.Click += (_, _) => OpenPost(item.ThreadId);
        actions.Children.Add(open);
        if (User?.Id != item.AuthorId)
        {
            Add(item.Hidden ? "Show to everyone" : "Hide", null, () => Api.SetHidden(item.Kind, item.Id, !item.Hidden));
            Add(item.AuthorBanned ? "Unban " + item.Author : "Ban " + item.Author,
                () => item.AuthorBanned
                    ? Dialog.Ask($"Unban {item.Author}?", $"{item.Author} can post, comment and like again.", "Unban")
                    : Dialog.Ask($"Ban {item.Author}?", $"{item.Author} can still read but can't post, comment, like or report. Their posts stay until you hide or delete them.", "Ban", danger: true),
                () => Api.Ban(item.AuthorId, !item.AuthorBanned));
        }
        Add("Delete",
            () => Dialog.Ask("Delete for everyone?", item.Kind == "thread" ? "The post, its pictures or video and all its comments are deleted. This can't be undone." : "The comment is deleted. This can't be undone.", "Delete", danger: true),
            () => item.Kind == "thread" ? Api.DeletePost(item.Id) : Api.DeleteComment(item.Id));
        panel.Children.Add(actions);
        var card = Kit.CardBox(panel);
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    private static FrameworkElement Spaced(FrameworkElement e)
    {
        e.Margin = new Thickness(6, 0, 0, 0);
        return e;
    }

    private static async Task Act(Func<bool>? confirm, Func<Task> action, Action after)
    {
        if (confirm != null && !confirm()) return;
        try
        {
            await action();
            after();
        }
        catch (CommunityException ex) { Dialog.Info("That didn't work", ex.Message); }
    }

    // ---------------------------------------------------------------- account

    private async Task SignIn()
    {
        if (_signIn != null) return;
        _signIn = new CancellationTokenSource();
        _bar.Content = TopBar();
        try { await Api.SignInWithDiscord(_signIn.Token); }
        catch (OperationCanceledException) { }
        catch (CommunityException ex) { Dialog.Info("Sign-in didn't work", ex.Message); }
        finally
        {
            _signIn.Dispose();
            _signIn = null;
        }
        AccountChanged();
    }

    private async Task SignOut()
    {
        await Api.SignOut();
        AccountChanged();
    }

    /// <summary>Signed in or out: per-user state (likes, "mine", replies to you) must be read again.</summary>
    private void AccountChanged()
    {
        _noticesChecked = false;
        _notices.Clear();
        if (_view == Screen.Post && _openPost is long open) _ = ShowPost(open);
        else if (_view == Screen.Queue && User?.IsAdmin == true) _ = ShowQueue();
        else _ = ShowFeed();
    }

    /// <summary>Asks to sign in before an action that needs it. True when the user is signed in and allowed to post.</summary>
    public bool CanPost()
    {
        var user = User;
        if (user == null)
        {
            if (_signIn == null && Dialog.Ask("Sign in to join in", "Posting, commenting and liking need a Discord sign-in. Your posts show your Discord name and picture. Laggy never sees your Discord password.", "Sign in with Discord"))
                _ = SignIn();
            return false;
        }
        if (user.Banned)
        {
            Dialog.Info("You can't post", "Your account is banned from posting in the Laggy community.");
            return false;
        }
        return true;
    }

    // ================================================================ overlays

    private void ShowOverlay(UIElement content)
    {
        _overlay.Children.Clear();
        _overlay.Children.Add(content);
        _overlay.Visibility = Visibility.Visible;
    }

    private void CloseOverlay()
    {
        _overlay.Children.Clear();
        _overlay.Visibility = Visibility.Collapsed;
    }

    public void ShowLightbox(IReadOnlyList<string> urls, int index) => ShowOverlay(new Lightbox(urls, index, CloseOverlay));

    public void EditPost(Post post) => OpenComposer(post, post.IsQuestion);

    public void Removed(PostCard card)
    {
        _posts.RemoveAll(p => p.Id == card.PostId);
        if (_view == Screen.Post) _ = ShowFeed();
        else _list.Children.Remove(card);
    }

    // ---------------------------------------------------------------- composer

    /// <summary>
    /// The "Create post" window: category, post or question, text, up to 4 pictures or one video, and the PC setup.
    /// Pictures are re-encoded before upload, which removes their EXIF data (camera, GPS position).
    /// </summary>
    private void OpenComposer(Post? editing, bool question, string? pick = null)
    {
        var user = User;
        if (user == null) return;
        string category = editing?.Category ?? _category ?? "general";
        bool isQuestion = question;
        var media = new List<PreparedMedia>();
        string? setup = editing?.Setup;
        CancellationTokenSource? upload = null;

        var scrim = new Grid { Background = Kit.Scrim, Focusable = true };
        var panel = new StackPanel();
        var card = new Border
        {
            Background = Theme.Layer,
            BorderBrush = Theme.Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Width = 600,
            MaxHeight = 760,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(20),
            Child = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false },
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = 0.5, Color = Color.FromRgb(0x08, 0x08, 0x08), Direction = 270 },
        };
        scrim.Children.Add(card);
        void Close()
        {
            upload?.Cancel();
            CloseOverlay();
        }
        bool CanClose() => upload == null || Dialog.Ask("Stop posting?", "The upload stops and nothing is posted.", "Stop");
        scrim.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == scrim && upload == null) Close(); };
        scrim.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (CanClose()) Close();
        };

        // Header.
        var head = new Grid { Margin = new Thickness(16, 12, 10, 12) };
        head.Children.Add(new TextBlock { Text = editing != null ? "Edit post" : "Create post", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        var close = Kit.IconButton(Kit.GClose, "Close", () => { if (CanClose()) Close(); }, 13);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        head.Children.Add(close);
        panel.Children.Add(head);
        panel.Children.Add(new Border { Height = 1, Background = Theme.LayerStroke });

        // Who and where.
        var who = new Grid { Margin = new Thickness(16, 14, 16, 0) };
        who.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        who.ColumnDefinitions.Add(new ColumnDefinition());
        who.Children.Add(Kit.Avatar(user.Name, user.AvatarUrl, 42));
        var whoText = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        whoText.Children.Add(new TextBlock { Text = user.Name, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg });
        // Category: a small pill that opens a dark menu, like the audience picker in social apps.
        if (CommunityConfig.Categories.All(c => c.Id != category)) category = "general";
        var categoryBox = new Button
        {
            Style = Ui.S("Ghost"),
            Background = Theme.Group,
            Foreground = Theme.Fg,
            Padding = new Thickness(10, 4, 10, 5),
            Margin = new Thickness(0, 5, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
        };
        Round(categoryBox, 14);
        void ShowCategory()
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(Kit.Glyph(Kit.CategoryGlyph(category), 12));
            line.Children.Add(new TextBlock { Text = CommunityConfig.CategoryLabel(category), Margin = new Thickness(7, 0, 8, 1), VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(Kit.Glyph(Kit.GChevronDown, 9, Theme.Sub));
            categoryBox.Content = line;
        }
        ShowCategory();
        categoryBox.Click += (_, _) => Kit.Menu(categoryBox,
            new Kit.MenuEntry?[] { new("Post in") }.Concat(CommunityConfig.Categories.Select(c => (Kit.MenuEntry?)new Kit.MenuEntry(c.Label, () =>
            {
                category = c.Id;
                ShowCategory();
            }, Kit.CategoryGlyph(c.Id), Selected: c.Id == category))),
            minWidth: 240, alignLeft: true);
        Kit.AutomationName(categoryBox, "Category");
        whoText.Children.Add(categoryBox);
        Grid.SetColumn(whoText, 1);
        who.Children.Add(whoText);
        panel.Children.Add(who);

        // Post or question.
        var kindRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 14, 16, 0) };
        var postKind = KindPill("Post", Kit.GComment);
        var questionKind = KindPill("Question", Kit.GQuestion);
        kindRow.Children.Add(postKind);
        kindRow.Children.Add(questionKind);
        if (editing == null) panel.Children.Add(kindRow);

        var title = new TextBox { Style = Ui.S("Input"), Tag = "Question title, e.g. \"Rubber-banding in Valorant since yesterday\"", MaxLength = PostText.TitleMax, TextWrapping = TextWrapping.NoWrap, Text = editing?.Title ?? "", FontSize = 15, Margin = new Thickness(16, 12, 16, 0) };
        Kit.AutomationName(title, "Question title");
        panel.Children.Add(title);

        var body = new TextBox
        {
            Text = editing?.Body ?? "",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxLength = PostText.BodyMax,
            MinHeight = 120,
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Theme.Fg,
            CaretBrush = Theme.Fg,
            SelectionBrush = Theme.Accent,
            FontSize = 17,
            FocusVisualStyle = null,
            Margin = new Thickness(12, 10, 16, 0),
        };
        var bodyHint = new TextBlock { FontSize = 17, Foreground = Theme.Dim, Margin = new Thickness(18, 10, 16, 0), IsHitTestVisible = false, TextWrapping = TextWrapping.Wrap };
        var bodyHost = new Grid();
        bodyHost.Children.Add(body);
        bodyHost.Children.Add(bodyHint);
        body.TextChanged += (_, _) => bodyHint.Visibility = body.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bodyHint.Visibility = body.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Kit.AutomationName(body, "Post text");
        panel.Children.Add(bodyHost);

        // Attachments.
        var strip = new WrapPanel { Margin = new Thickness(16, 8, 16, 0) };
        panel.Children.Add(strip);
        var setupBox = new Border
        {
            Background = Theme.Group,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(16, 8, 16, 0),
            Visibility = Visibility.Collapsed,
        };
        panel.Children.Add(setupBox);

        var tools = new Border
        {
            BorderBrush = Theme.Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(16, 12, 16, 0),
            Padding = new Thickness(12, 4, 6, 4),
            MinHeight = 48,
        };
        var toolsGrid = new Grid();
        toolsGrid.ColumnDefinitions.Add(new ColumnDefinition());
        toolsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolsGrid.Children.Add(new TextBlock { Text = editing != null ? "Pictures, videos and the setup can't be changed after posting." : "Add to your post", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Sub, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var error = new TextBlock { Foreground = Theme.Critical, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 10, 16, 0), Visibility = Visibility.Collapsed };
        var send = new Button { Style = Ui.S("BtnPrimary"), Content = editing != null ? "Save" : "Post", Margin = new Thickness(16, 12, 16, 16), MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Stretch };
        var toolButtons = new StackPanel { Orientation = Orientation.Horizontal };
        Button photoBtn = null!, videoBtn = null!, setupBtn = null!;
        photoBtn = Kit.IconButton(Kit.GPhoto, "Add pictures (up to 4)", () => _ = AddPhotos(), 18);
        videoBtn = Kit.IconButton(Kit.GVideo, "Add a video (MP4, up to 50 MB and 3 minutes)", () => _ = AddVideo(), 18);
        setupBtn = Kit.IconButton(Kit.GPc, "Attach my PC setup", () => _ = ToggleSetup(), 18);
        photoBtn.Foreground = Theme.Good;
        videoBtn.Foreground = Theme.Critical;
        setupBtn.Foreground = Theme.Accent;
        if (editing == null)
        {
            toolButtons.Children.Add(photoBtn);
            toolButtons.Children.Add(videoBtn);
            toolButtons.Children.Add(setupBtn);
        }
        Grid.SetColumn(toolButtons, 1);
        toolsGrid.Children.Add(toolButtons);
        tools.Child = toolsGrid;
        panel.Children.Add(tools);

        panel.Children.Add(error);
        panel.Children.Add(send);

        void SetKind(bool q)
        {
            isQuestion = q;
            PillLook(postKind, !q);
            PillLook(questionKind, q);
            title.Visibility = q ? Visibility.Visible : Visibility.Collapsed;
            bodyHint.Text = q ? "Describe the problem: which game, what you see, when it started, what you already tried."
                : $"What's going on with your game, {FirstName(user.Name)}?";
        }
        postKind.Click += (_, _) => SetKind(false);
        questionKind.Click += (_, _) => SetKind(true);
        SetKind(isQuestion);

        void ShowError(string? message)
        {
            error.Text = message ?? "";
            error.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        }

        void DrawStrip()
        {
            strip.Children.Clear();
            foreach (var m in media.ToList()) strip.Children.Add(Thumb(m, () => { media.Remove(m); DrawStrip(); }));
            bool hasVideo = media.Any(m => m.Type == "video");
            photoBtn.IsEnabled = !hasVideo && media.Count < PostText.MaxImages;
            videoBtn.IsEnabled = media.Count == 0;
        }

        async Task AddPhotos()
        {
            ShowError(null);
            var dialog = new OpenFileDialog { Title = "Add pictures", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.heic|All files|*.*", Multiselect = true };
            if (dialog.ShowDialog() != true) return;
            var files = dialog.FileNames.Take(PostText.MaxImages - media.Count).ToList();
            if (dialog.FileNames.Length > files.Count) ShowError($"A post can have {PostText.MaxImages} pictures. The first {files.Count} were added.");
            photoBtn.IsEnabled = false;
            foreach (var file in files)
            {
                try { media.Add(await MediaPrep.Image(file)); }
                catch (CommunityException ex) { ShowError(ex.Message); }
                DrawStrip();
            }
            DrawStrip();
        }

        async Task AddVideo()
        {
            ShowError(null);
            var dialog = new OpenFileDialog { Title = "Add a video", Filter = "MP4 video|*.mp4" };
            if (dialog.ShowDialog() != true) return;
            videoBtn.IsEnabled = photoBtn.IsEnabled = false;
            send.IsEnabled = false;
            var old = send.Content;
            send.Content = "Checking the video…";
            try { media.Add(await MediaPrep.Video(dialog.FileName)); }
            catch (CommunityException ex) { ShowError(ex.Message); }
            send.Content = old;
            send.IsEnabled = true;
            DrawStrip();
        }

        async Task ToggleSetup()
        {
            if (setup != null)
            {
                setup = null;
                setupBox.Visibility = Visibility.Collapsed;
                setupBtn.ToolTip = "Attach my PC setup";
                return;
            }
            setupBtn.IsEnabled = false;
            try
            {
                var text = await Task.Run(() => SetupCard.Format(SetupCard.Read()));
                setup = text;
                var preview = new StackPanel();
                var line = new Grid();
                line.ColumnDefinitions.Add(new ColumnDefinition());
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.Children.Add(Kit.Text("Your PC setup will be attached. Check it before posting: everyone can read it.", 12.5, Theme.Sub, FontWeights.SemiBold));
                var remove = Kit.IconButton(Kit.GClose, "Remove the setup", () => _ = ToggleSetup(), 11);
                remove.Width = remove.Height = 28;
                Grid.SetColumn(remove, 1);
                line.Children.Add(remove);
                preview.Children.Add(line);
                var shown = Kit.Text(text, 12.5, Theme.Fg);
                shown.Margin = new Thickness(0, 6, 0, 0);
                preview.Children.Add(shown);
                setupBox.Child = preview;
                setupBox.Visibility = Visibility.Visible;
                setupBtn.ToolTip = "Remove the PC setup";
            }
            catch (Exception ex)
            {
                Log.Write("Community: setup card failed: " + ex.Message);
                ShowError("Laggy couldn't read your PC setup.");
            }
            finally { setupBtn.IsEnabled = true; }
        }

        send.Click += async (_, _) =>
        {
            ShowError(null);
            var problem = PostText.PostProblem(isQuestion, title.Text, body.Text, editing?.Media.Count ?? media.Count);
            if (problem != null)
            {
                ShowError(problem);
                return;
            }
            send.IsEnabled = false;
            categoryBox.IsEnabled = title.IsEnabled = body.IsEnabled = tools.IsEnabled = kindRow.IsEnabled = false;
            var uploaded = new List<string>();
            upload = new CancellationTokenSource();
            var token = upload.Token;
            bool done = false;
            try
            {
                string? t = isQuestion ? title.Text.Trim() : null;
                if (editing != null)
                {
                    send.Content = "Saving…";
                    await Api.EditPost(editing.Id, category, t, body.Text.Trim());
                    var updated = await Api.GetPost(editing.Id);
                    done = true;
                    CloseOverlay();
                    Replace(updated);
                    return;
                }
                var items = new List<MediaItem>();
                int total = media.Count + media.Count(m => m.Poster != null);
                int sent = 0;
                foreach (var m in media)
                {
                    send.Content = $"Uploading {++sent} of {total}…";
                    bool isVideo = m.Type == "video";
                    var path = await Api.Upload(m.Data, isVideo ? "video/mp4" : "image/jpeg", isVideo ? "mp4" : "jpg", token);
                    uploaded.Add(path);
                    string? poster = null;
                    if (m.Poster != null)
                    {
                        send.Content = $"Uploading {++sent} of {total}…";
                        poster = await Api.Upload(m.Poster, "image/jpeg", "jpg", token);
                        uploaded.Add(poster);
                    }
                    items.Add(new MediaItem { Type = m.Type, Path = path, W = m.W, H = m.H, Poster = poster });
                }
                token.ThrowIfCancellationRequested();
                send.Content = "Posting…";
                long id = await Api.CreatePost(category, isQuestion ? "question" : "post", t, body.Text.Trim(), items, setup);
                uploaded.Clear();
                done = true;
                CloseOverlay();
                await Added(id);
            }
            catch (OperationCanceledException) { }
            catch (CommunityException ex) { ShowError(ex.Message); }
            finally
            {
                upload = null;
                if (uploaded.Count > 0) _ = CleanUp(uploaded);
                if (!done)
                {
                    send.IsEnabled = true;
                    send.Content = editing != null ? "Save" : "Post";
                    categoryBox.IsEnabled = title.IsEnabled = body.IsEnabled = tools.IsEnabled = kindRow.IsEnabled = true;
                }
            }
        };

        ShowOverlay(scrim);
        DrawStrip();
        scrim.Loaded += (_, _) =>
        {
            if (isQuestion && editing == null) title.Focus();
            else body.Focus();
            body.CaretIndex = body.Text.Length;
            if (pick == "photo") _ = AddPhotos();
            else if (pick == "video") _ = AddVideo();
            else if (pick == "setup") _ = ToggleSetup();
        };
    }

    /// <summary>Files uploaded for a post that was never made are removed again.</summary>
    private static async Task CleanUp(List<string> paths)
    {
        try { await Api.RemoveFiles(paths); }
        catch (Exception ex) { Log.Write("Community: couldn't remove unused uploads: " + ex.Message); }
    }

    private static Button KindPill(string label, string glyph)
    {
        var b = new Button
        {
            Style = Ui.S("Ghost"),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Kit.Glyph(glyph, 13), new TextBlock { Text = label, Margin = new Thickness(8, 0, 0, 1), FontWeight = FontWeights.SemiBold } } },
            Padding = new Thickness(14, 6, 16, 7),
            Margin = new Thickness(0, 0, 8, 0),
        };
        Round(b, 16);
        return b;
    }

    private static void PillLook(Button pill, bool on)
    {
        pill.Background = on ? Theme.AccentSoft : Theme.Group;
        pill.Foreground = on ? Theme.Accent : Theme.Sub;
    }

    private static Grid Thumb(PreparedMedia m, Action remove)
    {
        var grid = new Grid { Width = 112, Height = 112, Margin = new Thickness(0, 0, 8, 8) };
        var img = new Image { Source = m.Preview, Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        grid.Children.Add(new Border { Background = Kit.MediaBg, Child = img });
        grid.Clip = new RectangleGeometry(new Rect(0, 0, 112, 112), 10, 10);
        if (m.Type == "video")
        {
            grid.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x10, 0x10, 0x10)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 2, 7, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(6),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { Kit.Glyph(Kit.GPlay, 10, Brushes.White), new TextBlock { Text = Ui.Size(m.Data.Length), FontSize = 11, Foreground = Brushes.White, Margin = new Thickness(5, 0, 0, 0) } } },
            });
        }
        var x = Kit.IconButton(Kit.GClose, "Remove " + m.Name, remove, 10);
        x.Width = x.Height = 26;
        x.Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x20, 0x20, 0x20));
        x.Foreground = Brushes.White;
        x.HorizontalAlignment = HorizontalAlignment.Right;
        x.VerticalAlignment = VerticalAlignment.Top;
        x.Margin = new Thickness(0, 6, 6, 0);
        grid.Children.Add(x);
        return grid;
    }

    /// <summary>A new post goes on top of the feed straight away.</summary>
    private async Task Added(long id)
    {
        try
        {
            var post = await Api.GetPost(id);
            if (_view != Screen.Feed)
            {
                _ = ShowPost(id);
                return;
            }
            if (_query.Length > 0 || (_category != null && _category != post.Category))
            {
                // A filter that hides the new post: go back to all posts, where it's first.
                _query = "";
                if (_search != null) _search.Text = "";
                PickCategory(null);
                return;
            }
            if (_loading)
            {
                // A feed load is still running and would draw over it: load again, the new post comes first.
                _ = Reload();
                return;
            }
            if (_posts.Count == 0) _list.Children.Clear();
            _posts.Insert(0, post);
            _list.Children.Insert(0, new PostCard(post, this, false));
            _scroll.ScrollToTop();
        }
        catch (CommunityException)
        {
            _ = ShowFeed();
        }
    }

    /// <summary>An edited post is redrawn where it is.</summary>
    private void Replace(Post post)
    {
        int i = _posts.FindIndex(p => p.Id == post.Id);
        if (i >= 0) _posts[i] = post;
        FindCard(_main, post.Id)?.Update(post);
    }

    private static PostCard? FindCard(DependencyObject root, long id)
    {
        if (root is PostCard c && c.PostId == id) return c;
        if (root is Panel panel)
            foreach (var child in panel.Children.OfType<DependencyObject>())
                if (FindCard(child, id) is { } found) return found;
        if (root is ContentControl { Content: DependencyObject content }) return FindCard(content, id);
        return null;
    }
}
