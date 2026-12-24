using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Laggy.Community;

namespace Laggy;

public partial class MainWindow : Window
{
    /// <summary>One round icon in the rail and the pages behind it.</summary>
    private sealed class Section(string name, Geometry icon)
    {
        public string Name => name;
        public Geometry Icon => icon;
        public List<int> Pages { get; } = [];
        public int Last { get; set; } = -1;
        public RadioButton Button { get; set; } = null!;
        public Ellipse Dot { get; } = new()
        {
            Width = 11, Height = 11, Fill = Theme.Alert, Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 9, 0),
        };
    }

    private readonly List<(string Title, string Short, Section Section, Func<PageBase> Create)> _nav = [];
    private readonly List<Section> _sections = [];
    private readonly Dictionary<int, PageBase> _pages = [];
    private readonly HashSet<string> _badges = [];
    private PageBase? _current;
    private int _index = -1;

    public int PageCount => _nav.Count;
    public string CurrentTitle => _current?.Title ?? "";
    public PageBase? CurrentPage => _current;

    public MainWindow()
    {
        InitializeComponent();
        FontFamily = Theme.Font;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width - 24);
        Height = Math.Min(Height, area.Height - 24);
        if (Edition.Dev)
        {
            Title = Edition.DisplayName;
            DevBadge.Visibility = Visibility.Visible;
            DevBadge.ToolTip = $"Development build. Its own settings, backups and log are in {AppPaths.Data}; the installed Laggy keeps its own.";
            Icon = Imaging.CreateBitmapSourceFromHIcon(Tray.AppIcon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        }
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        var section = Add("Home", Ph.House);
        Add(section, "Home", "Home", () => new HomePage(this));
        section = Add("Community", Ph.Chats);
        Add(section, "Community", "Community", () => new CommunityPage());
        section = Add("Game Booster", Ph.Bolt);
        Add(section, "Game Booster", "Game Booster", () => new BoosterPage());
        Add(section, "My Games", "My Games", () => new GamesPage());
        section = Add("Network", Ph.Wifi);
        Add(section, "Network Optimizer", "Network", () => new NetworkPage());
        section = Add("Tweaks", Ph.Sliders);
        foreach (var c in Enum.GetValues<Category>()) Add(section, TweakPage.Name(c), TweakPage.ShortName(c), () => new TweakPage(c));
        section = Add("Tools", Ph.Wrench);
        Add(section, "Cleanup", "Cleanup", () => new CleanupPage());
        Add(section, "Startup Apps", "Startup", () => new StartupPage());
        Add(section, "Processes", "Processes", () => new ProcessesPage());
        Add(section, "Uninstall Apps", "Uninstall", () => new UninstallerPage());
        section = Add("Settings", Ph.Gear);
        Add(section, "This PC", "This PC", () => new DashboardPage(this));
        Add(section, "Customization", "Customization", () => new CustomizationPage());
        Add(section, "Backup & Restore", "Backup", () => new RestorePage());
        section = Add("Match History", Ph.History, at: 1);
        Add(section, MatchHistoryPage.NavTitle, "Matches", () => new MatchHistoryPage(this));

        if (TweakEngine.ReadOnly)
        {
            ModeText.Text = "Read-only";
            ModeText.ToolTip = "Laggy isn't running as administrator, so it can show everything but change nothing.";
            ModeText.Visibility = Visibility.Visible;
        }
        ShowAvatar();
        Laggy.Community.CommunityClient.Shared.UserChanged += () => Dispatcher.InvokeAsync(CommunityUserChanged);

        Hub.Banner += ShowBanner;
        Hub.Changed += UpdateBell;
        Notices.Changed += UpdateBell;
        _panel = new NotificationPanel(this);
        Grid.SetColumnSpan(_panel, 2);
        Grid.SetRowSpan(_panel, 2);
        Panel.SetZIndex(_panel, 50);
        ((Panel)Results.Parent).Children.Add(_panel);
        UpdateBell();
        // New likes and replies: looked for now and then while the window is on screen, never while a game runs.
        _news.Tick += (_, _) => CheckNews();
        Activated += (_, _) => CheckNews();
        _news.Start();
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(Hook);
        StateChanged += (_, _) =>
        {
            bool max = WindowState == WindowState.Maximized;
            Root.CornerRadius = new CornerRadius(max ? 0 : 44);
            Root.BorderThickness = new Thickness(max ? 0 : 1);
            MaxIcon.Icon = max ? Ph.Restore : Ph.Square;
            MaxBtn.ToolTip = max ? "Restore" : "Maximise";
            Trim();
        };
        SizeChanged += (_, _) => Arrange();
        ((FrameworkElement)Root.Child).SizeChanged += (_, _) => Trim();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !_panel.IsOpen) return;
            _panel.Close();
            e.Handled = true;
        };
        PreviewMouseDown += (_, e) =>
        {
            if (Results.Visibility == Visibility.Visible && !Results.IsMouseOver && !NavSearch.IsMouseOver) Results.Visibility = Visibility.Collapsed;
            if (_panel.IsOpen && !_panel.IsMouseOver && !Bell.IsMouseOver) _panel.Close();
        };
        ContentRendered += (_, _) => StartClock.Mark("window");
        Loaded += async (_, _) =>
        {
            Library.WaitForFirst(TimeSpan.FromMilliseconds(500)); // so the first picture already has the games
            Navigate(0);
            await Hub.RefreshAsync();
            await CommunityPage.CheckAtStartup();
        };
        Closed += (_, _) =>
        {
            Hub.Banner -= ShowBanner;
            Hub.Changed -= UpdateBell;
            Notices.Changed -= UpdateBell;
            _news.Stop();
        };
    }

    private readonly NotificationPanel _panel;
    private readonly System.Windows.Threading.DispatcherTimer _news = new() { Interval = TimeSpan.FromMinutes(3) };

    private void CheckNews()
    {
        if (IsVisible && WindowState != WindowState.Minimized && !Booster.Playing) _ = Notices.CheckAsync(TimeSpan.FromMinutes(2.5));
    }

    /// <param name="at">Where its icon goes in the rail; at the end when left out.</param>
    private Section Add(string name, Geometry icon, int at = -1)
    {
        var section = new Section(name, icon);
        var content = new Grid { Children = { Ph.Icon(icon, 27), section.Dot } };
        section.Button = new RadioButton { Content = content, Style = Ui.S("Rail"), GroupName = "nav", ToolTip = name };
        AutomationProperties.SetName(section.Button, name);
        section.Button.Click += (_, _) => Navigate(section.Last >= 0 ? section.Last : section.Pages[0]);
        Nav.Children.Insert(at < 0 ? Nav.Children.Count : at, section.Button);
        _sections.Add(section);
        return section;
    }

    private void Add(Section section, string title, string shortName, Func<PageBase> create)
    {
        section.Pages.Add(_nav.Count);
        _nav.Add((title, shortName, section, create));
    }

    /// <summary>Shows or hides the dot on a page's rail icon.</summary>
    public void SetBadge(string title, bool on)
    {
        if (on) _badges.Add(title);
        else _badges.Remove(title);
        foreach (var s in _sections) s.Dot.Visibility = s.Pages.Any(p => _badges.Contains(_nav[p].Title)) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The bell counts new likes, comments and replies, plus one when changes wait for a restart.</summary>
    private void UpdateBell()
    {
        int news = Notices.Unread, n = news + (Hub.PendingRestart.Count > 0 ? 1 : 0);
        BellDot.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        BellCount.Text = n > 9 ? "9+" : n.ToString();
        Bell.ToolTip = n == 0 ? "Notifications" : n == 1 ? "1 new notification" : $"{n} new notifications";
        AutomationProperties.SetName(Bell, (string)Bell.ToolTip);
        SetBadge(CommunityPage.NavTitle, news > 0);
    }

    private void Bell_Click(object sender, RoutedEventArgs e)
    {
        if (_panel.IsOpen) _panel.Close();
        else _panel.Open();
    }

    /// <summary>Self-test: opens the panel for a screenshot.</summary>
    public void PreviewNotifications(bool open)
    {
        if (open) _panel.Open();
        else _panel.Close();
    }

    // ---------------------------------------------------------------- maximise to the work area

    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MinMax { public Pt Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }
    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Box Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    /// <summary>A window with no frame of its own would cover the taskbar when maximised: this keeps it to the monitor's work area.</summary>
    private static IntPtr Hook(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message != 0x24 /* WM_GETMINMAXINFO */) return IntPtr.Zero;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* nearest */), ref info)) return IntPtr.Zero;
        var m = Marshal.PtrToStructure<MinMax>(l);
        m.MaxPosition = new Pt { X = info.Work.Left - info.Monitor.Left, Y = info.Work.Top - info.Monitor.Top };
        m.MaxSize = new Pt { X = info.Work.Right - info.Work.Left, Y = info.Work.Bottom - info.Work.Top };
        Marshal.StructureToPtr(m, l, false);
        return IntPtr.Zero; // not handled: WPF still applies the minimum size
    }

    // ---------------------------------------------------------------- responsive layout

    /// <summary>The space right of the page. Pages that scroll themselves put it inside their own scroller.</summary>
    public const double Edge = 32;

    /// <summary>Cuts everything in the window to its round corners: a border rounds only itself, not what a page draws there.</summary>
    private void Trim()
    {
        double r = Math.Max(0, Root.CornerRadius.TopLeft - Root.BorderThickness.Left);
        var size = Root.Child.RenderSize;
        Root.Child.Clip = r == 0 ? null : new RectangleGeometry(new Rect(size), r, r);
    }

    private void Arrange()
    {
        if (ActualWidth < 1) return;
        bool narrow = ActualWidth < 1000;
        double rail = ActualWidth >= 1280 ? 160 : narrow ? 92 : 122;
        RailColumn.Width = new GridLength(rail);
        double scale = Math.Clamp(ActualHeight / 880, 0.58, 1);
        RailScale.ScaleX = RailScale.ScaleY = scale;
        Rail.Height = Math.Max(0, (ActualHeight - 2) / scale);
        double edge = narrow ? 22 : Edge;
        if (_panel.IsOpen) Dispatcher.BeginInvoke(_panel.Place, System.Windows.Threading.DispatcherPriority.Loaded); // once the bell has moved
        TopBar.Margin = new Thickness(0, narrow ? 22 : 34, edge, 0);
        TopRow.Height = new GridLength(narrow ? 92 : 118);
        Header.Margin = new Thickness(0, 6, edge, narrow ? 18 : 24);
        Banner.Margin = new Thickness(0, 0, edge, 18);
        PageTitle.FontSize = narrow ? 26 : 30;
        bool own = _current?.ScrollsItself == true;
        Scroller.Padding = _current?.Immersive == true ? new Thickness(0) : own ? new Thickness(0, 0, edge, 24) : new Thickness(0, 0, edge - 8, 36);

        // The strip gets the room it needs first, the search field what is left (at most the width it has in the design).
        double room = ActualWidth - rail - edge;
        double buttons = 18 + 34 * 3 + 14;
        AddGame.Visibility = _current?.Launcher == true && room > 620 ? Visibility.Visible : Visibility.Collapsed;
        if (AddGame.Visibility == Visibility.Visible) buttons += 16 + 152;
        Strip.Measure(new Size(double.PositiveInfinity, 50));
        double strip = Strip.Children.Count == 0 ? 0 : Strip.DesiredSize.Width + 6;
        NavSearch.Width = Math.Clamp(room - buttons - strip - 20, 120, 362);
        StripBox.MaxWidth = Math.Max(90, room - buttons - NavSearch.Width - 20);
        Results.Margin = new Thickness(0, TopBar.Margin.Top + 58, edge + buttons, 0);
        Results.Width = Math.Max(300, NavSearch.Width);
    }

    private void Strip_Wheel(object sender, MouseWheelEventArgs e)
    {
        StripScroller.ScrollToHorizontalOffset(StripScroller.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    /// <summary>The strip at the top: Boosted or Normal on the game pages, otherwise the pages behind the chosen icon.</summary>
    private void BuildStrip()
    {
        Strip.Children.Clear();
        if (_current!.Launcher)
        {
            Part("Boosted", !Library.NormalLaunch, () => Library.NormalLaunch = false).ToolTip = "Games start with Laggy's boost: memory is freed first, and eFootball gets its whole session boost.";
            Part("Normal", Library.NormalLaunch, () => Library.NormalLaunch = true).ToolTip = "Games start as they are, with nothing changed.";
        }
        else if (_nav[_index].Section is { Pages.Count: > 1 } section)
            foreach (var p in section.Pages)
                Part(_nav[p].Short, p == _index, () => Navigate(p));
        StripBox.Visibility = Strip.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        RadioButton Part(string text, bool on, Action pick)
        {
            var b = new RadioButton { Content = text, Style = Ui.S("Strip"), GroupName = "strip", IsChecked = on };
            b.Click += (_, _) => pick();
            Strip.Children.Add(b);
            if (on) b.Loaded += (_, _) => b.BringIntoView();
            return b;
        }
    }

    // ---------------------------------------------------------------- account picture

    private static string AvatarFile => System.IO.Path.Combine(AppPaths.Data, "avatar.img");

    /// <summary>The community (Discord) picture, kept so it shows at startup without going online.</summary>
    private static string DiscordAvatarFile => System.IO.Path.Combine(AppPaths.Data, "discord-avatar.png");

    private ImageSource? _discordAvatar;

    /// <summary>Signed in to the community with a Discord picture: keep a copy and show it. Signed out: forget it.</summary>
    private async void CommunityUserChanged()
    {
        var api = Laggy.Community.CommunityClient.Shared;
        if (!api.SignedIn && Notices.Checked && !App.SelfTest) Notices.Clear();
        try
        {
            var url = Kit.PictureUrl(api.User?.AvatarUrl, 64);
            if (url == null)
            {
                // Forget it on a real sign-out or a removed picture, not while the account is still loading.
                if (!api.SignedIn || api.User != null) DeleteDiscordAvatar();
                return;
            }
            var image = await Laggy.Community.ImageCache.Get(url, 160);
            // Signed out or switched account while it downloaded: a newer call handles that.
            if (image == null || Kit.PictureUrl(api.User?.AvatarUrl, 64) != url) return;
            _discordAvatar = image;
            try
            {
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                using var file = System.IO.File.Create(DiscordAvatarFile);
                png.Save(file);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { } // read-only run: show it, don't keep it
        }
        catch (Exception ex) { Log.Write("Avatar: Discord picture: " + ex.Message); }
        finally { ShowAvatar(); }
    }

    private void DeleteDiscordAvatar()
    {
        _discordAvatar = null;
        try { System.IO.File.Delete(DiscordAvatarFile); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
    }

    private static ImageSource? LoadPicture(string file)
    {
        if (!System.IO.File.Exists(file)) return null;
        var bitmap = new System.Windows.Media.Imaging.BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; // don't keep the file open
        bitmap.DecodePixelWidth = 160;
        bitmap.UriSource = new Uri(file);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private void ShowAvatar()
    {
        // A picture the user picked here wins; then their community (Discord) picture; then the game controller.
        ImageSource? photo = null;
        try { photo = LoadPicture(AvatarFile); }
        catch (Exception ex) { Log.Write("Avatar: " + ex.Message); }
        if (photo == null)
        {
            try { photo = _discordAvatar ?? LoadPicture(DiscordAvatarFile); }
            catch (Exception ex) { Log.Write("Avatar: Discord picture: " + ex.Message); }
        }
        AvatarPhoto.Fill = photo == null ? null : new ImageBrush(photo) { Stretch = Stretch.UniformToFill };
        AvatarPhoto.Visibility = photo == null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The menu under the round picture: this PC, and the picture itself.</summary>
    private void Avatar_Click(object sender, RoutedEventArgs e)
    {
        bool own = System.IO.File.Exists(AvatarFile);
        Kit.Menu(Avatar,
        [
            new(Environment.MachineName),
            new($"{SystemInfo.WindowsShort}, {SystemInfo.CpuShort}"),
            null,
            new("This PC", () => NavigateTo("This PC"), "\uE7F8"),
            new("Change picture", ChangePicture, "\uE70F"),
            own ? new("Use the default picture", RemovePicture, "\uE74D") : null,
        ], alignLeft: true);
    }

    private void ChangePicture()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a picture",
            Filter = "Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            System.IO.File.Copy(dialog.FileName, AvatarFile, overwrite: true);
            ShowAvatar();
        }
        catch (Exception ex) { Dialog.Info("Couldn't use that picture", ex.Message); }
    }

    private void RemovePicture()
    {
        try { System.IO.File.Delete(AvatarFile); }
        catch (Exception ex) { Log.Write("Avatar: " + ex.Message); }
        ShowAvatar();
    }

    // ---------------------------------------------------------------- search: games and pages

    private void NavSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        string q = NavSearch.Text.Trim();
        ResultList.Children.Clear();
        Results.Visibility = q.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (q.Length == 0) return;
        foreach (var game in Library.Games.Where(g => g.Matches(q)).Take(5))
        {
            var picture = new Ellipse { Width = 34, Height = 34, Fill = game.AvatarBrush };
            Result(picture, game.Name, () =>
            {
                Library.Select(game);
                if (_current?.Launcher != true) NavigateTo("Home");
            });
        }
        foreach (var (title, shortName, section, _) in _nav.Where(n => n.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || n.Section.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(6))
        {
            var icon = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Theme.GroupHover, Child = Ph.Icon(section.Icon, 18, Theme.Fg) };
            Result(icon, title, () => NavigateTo(title));
        }
        if (ResultList.Children.Count == 0)
            ResultList.Children.Add(Ui.Txt("No game or page with that name. Use Add game for a game Laggy didn't find.", 14, Theme.Sub, null, new Thickness(14, 10, 14, 12)));

        void Result(UIElement picture, string text, Action open)
        {
            var label = Ui.Txt(text, 15, null, FontWeights.SemiBold, new Thickness(12, 0, 0, 0));
            label.VerticalAlignment = VerticalAlignment.Center;
            var b = new Button { Style = Ui.S("Ghost"), Content = Ui.Line(picture, label), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 6, 14, 6), Foreground = Theme.Fg };
            AutomationProperties.SetName(b, text);
            b.Click += (_, _) =>
            {
                NavSearch.Clear();
                open();
            };
            ResultList.Children.Add(b);
        }
    }

    private void NavSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) NavSearch.Clear();
        if (e.Key == Key.Enter && ResultList.Children.OfType<Button>().FirstOrDefault() is { } first)
            first.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    /// <summary>Self-test: shows what a search finds.</summary>
    public void PreviewSearch(string text) => NavSearch.Text = text;

    private void AddGame_Click(object sender, RoutedEventArgs e) => GamesPage.AddGame();

    // ---------------------------------------------------------------- pages

    // A page that scrolls itself is scrolled through its own scroller.
    private ScrollViewer PageScroller => _current?.OwnScroller ?? Scroller;
    /// <summary>Self-test: shows the bottom of the current page for a screenshot.</summary>
    public void ScrollToEnd() => PageScroller.ScrollToEnd();
    public void ScrollToTop() => PageScroller.ScrollToTop();

    /// <summary>Self-test: scrolls down by most of a screen, to photograph the middle of a long page.</summary>
    public void ScrollDown() => PageScroller.ScrollToVerticalOffset(PageScroller.VerticalOffset + PageScroller.ViewportHeight * 0.8);

    public void NavigateTo(string title)
    {
        int i = _nav.FindIndex(n => n.Title == title);
        if (i >= 0) Navigate(i);
    }

    public void Navigate(int index)
    {
        if (index == _index) return;
        _index = index;
        _current?.Hidden();
        if (!_pages.TryGetValue(index, out var page)) _pages[index] = page = _nav[index].Create();
        _current = page;
        var section = _nav[index].Section;
        section.Last = index;
        section.Button.IsChecked = true;

        PageTitle.Text = page.Title;
        PageSub.Text = page.Subtitle;
        Header.Visibility = page.Immersive ? Visibility.Collapsed : Visibility.Visible;
        HeaderActions.Children.Clear();
        foreach (var a in page.HeaderActions) HeaderActions.Children.Add(a);
        // Pages with their own long list (the uninstaller) scroll inside themselves.
        Scroller.VerticalScrollBarVisibility = page.ScrollsItself ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        BuildStrip();
        Arrange();
        Body.Content = page.View;
        Scroller.ScrollToTop();
        Dispatcher.BeginInvoke(() => Scroller.ScrollToVerticalOffset(0), System.Windows.Threading.DispatcherPriority.Loaded);
        if (SystemParameters.ClientAreaAnimation && !App.SelfTest)
            Body.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(180)));
        page.Shown();
    }

    /// <summary>Builds Home and lays it out without showing the window, so showing it later is quick.</summary>
    public void Prepare()
    {
        new WindowInteropHelper(this).EnsureHandle();
        Navigate(0);
        if (Content is not UIElement content) return;
        var size = new Size(Width, Height);
        content.Measure(size);
        content.Arrange(new Rect(size));
    }

    private void ShowBanner(string? text)
    {
        if (text == null)
        {
            Banner.Visibility = Visibility.Collapsed;
            BarShift.BeginAnimation(TranslateTransform.XProperty, null);
            return;
        }
        BannerText.Text = text;
        if (Banner.Visibility == Visibility.Visible) return;
        Banner.Visibility = Visibility.Visible;
        Banner.UpdateLayout();
        double width = Math.Max(BarTrack.ActualWidth, 400);
        BarShift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-160, width, TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
    }

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
