using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Laggy;

public partial class MainWindow : Window
{
    private readonly List<(RadioButton Button, string Title, Border? Header, Func<PageBase> Create)> _nav = [];
    private readonly List<(RadioButton Button, Image Icon, TextBlock Label, FrameworkElement Badge, string Title)> _navParts = [];
    private readonly Dictionary<int, PageBase> _pages = [];
    private readonly Dictionary<string, FrameworkElement> _badges = [];
    private PageBase? _current;
    private Border? _group;
    private int _index = -1;
    private bool? _compact;
    private bool _navOpen;
    private bool? _rail;

    // Below this width the navigation pane folds away behind a menu button, as in Windows 11 Settings.
    private const double CompactWidth = 1000;
    private const double PaneWidth = 300;
    // Immersive pages (Community) shrink the sidebar to a rail of icons.
    private const double RailWidth = 64;

    public int PageCount => _nav.Count;
    public string CurrentTitle => _current?.Title ?? "";
    public PageBase? CurrentPage => _current;

    public MainWindow()
    {
        InitializeComponent();
        FontFamily = Theme.Font;
        if (Edition.Dev)
        {
            Title = Edition.DisplayName;
            DevBadge.Visibility = Visibility.Visible;
            DevBadge.ToolTip = $"Development build. Its own settings, backups and log are in {AppPaths.Data}; the installed Laggy keeps its own.";
            Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(Tray.AppIcon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        }
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        Add(NavIcons.Dashboard, "Home", () => new CommunityPage(new DashboardPage(this)));
        Group("Gaming");
        Add(NavIcons.Booster, "Game Booster", () => new BoosterPage());
        Add(NavIcons.Games, "My Games", () => new GamesPage());
        Add(NavIcons.NetworkOptimizer, "Network Optimizer", () => new NetworkPage());
        Group("Tweaks");
        foreach (var c in Enum.GetValues<Category>())
            Add(NavIcons.For(c), TweakPage.Name(c), () => new TweakPage(c));
        Group("Tools");
        Add(NavIcons.Cleanup, "Cleanup", () => new CleanupPage());
        Add(NavIcons.Startup, "Startup Apps", () => new StartupPage());
        Add(NavIcons.Processes, "Processes", () => new ProcessesPage());
        Add(NavIcons.Uninstall, "Uninstall Apps", () => new UninstallerPage());
        Group("System");
        Add(NavIcons.Customization, "Customization", () => new CustomizationPage());
        Add(NavIcons.Restore, "Backup & Restore", () => new RestorePage());
        Add(NavIcons.About, "About", () => new DashboardPage(this, about: true));

        ModeText.Text = TweakEngine.ReadOnly ? "Read-only, not running as administrator" : "";
        PcName.Text = Environment.MachineName;
        PcText.Text = $"{SystemInfo.WindowsShort} · {SystemInfo.CpuShort}";
        PcText.ToolTip = $"{SystemInfo.WindowsShort}\n{SystemInfo.CpuShort}";
        ShowAvatar();
        Laggy.Community.CommunityClient.Shared.UserChanged += () => Dispatcher.InvokeAsync(CommunityUserChanged);

        Hub.Banner += ShowBanner;
        StateChanged += (_, _) =>
        {
            bool max = WindowState == WindowState.Maximized;
            Root.Margin = new Thickness(max ? 7 : 0);
            Root.BorderThickness = new Thickness(max ? 0 : 1);
            MaxBtn.Content = max ? "" : "";
        };
        SizeChanged += (_, _) => Arrange();
        Loaded += async (_, _) =>
        {
            Arrange();
            Navigate(0);
            await Hub.RefreshAsync();
            await CommunityPage.CheckAtStartup(this);
        };
        Closed += (_, _) => Hub.Banner -= ShowBanner;
    }

    /// <summary>A small heading that starts a group of pages.</summary>
    private void Group(string title)
    {
        _group = new Border
        {
            Margin = new Thickness(26, 16, 20, 4),
            Child = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.Dim },
        };
        Nav.Children.Add(_group);
    }

    private void Add(ImageSource icon, string label, Func<PageBase> create)
    {
        int index = _nav.Count;
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var image = new Image
        {
            Source = icon,
            Width = 18,
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0),
        };
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(image);
        content.Children.Add(text);
        // A dot after the label when the page has something new (Community: replies to the user's posts).
        var badge = Ui.Dot(Theme.Accent, 7);
        badge.Margin = new Thickness(10, 1, 0, 0);
        badge.Visibility = Visibility.Collapsed;
        content.Children.Add(badge);
        _badges[label] = badge;
        var button = new RadioButton { Content = content, Style = Ui.S("Nav"), GroupName = "nav" };
        button.Checked += (_, _) => Navigate(index);
        button.Click += (_, _) => { if (_compact == true) ShowPane(false); };
        Nav.Children.Add(button);
        _nav.Add((button, label, _group, create));
        _navParts.Add((button, image, text, badge, label));
    }

    /// <summary>Shows or hides the dot after a sidebar item.</summary>
    public void SetBadge(string label, bool on)
    {
        if (_badges.TryGetValue(label, out var badge)) badge.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- responsive layout

    private void Arrange()
    {
        bool compact = ActualWidth < CompactWidth;
        bool rail = !compact && _current?.Immersive == true;
        if (rail != _rail)
        {
            _rail = rail;
            ShowRail(rail);
            if (_compact == false) NavColumn.Width = new GridLength(rail ? RailWidth : PaneWidth);
        }
        if (compact != _compact)
        {
            _compact = compact;
            NavColumn.Width = new GridLength(compact ? 0 : rail ? RailWidth : PaneWidth);
            Grid.SetColumnSpan(NavPane, compact ? 2 : 1);
            NavPane.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            NavPane.Width = compact ? PaneWidth : double.NaN;
            NavPane.BorderBrush = Theme.LayerStroke;
            NavPane.BorderThickness = new Thickness(0, compact ? 1 : 0, compact ? 1 : 0, 0);
            NavPane.CornerRadius = new CornerRadius(0, compact ? 8 : 0, 0, 0);
            NavPane.Effect = compact ? new DropShadowEffect { BlurRadius = 28, ShadowDepth = 0, Opacity = 0.55 } : null;
            MenuBtn.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
            ShowPane(!compact);
        }

        // Tighter margins when the page itself is narrow.
        double pageWidth = ActualWidth - (compact ? 0 : rail ? RailWidth : PaneWidth);
        bool narrow = pageWidth < 760;
        double pad = narrow ? 20 : 40;
        Header.Margin = new Thickness(pad, 14, pad, narrow ? 16 : 22);
        Banner.Margin = new Thickness(pad, 0, pad, 18);
        PageTitle.FontSize = narrow ? 24 : 28;
        Scroller.Padding = _current?.Immersive == true ? new Thickness(0)
            : _current?.ScrollsItself == true ? new Thickness(pad, 0, pad, 24) : new Thickness(pad, 0, pad - 8, 36);
    }

    /// <summary>The sidebar as a rail of icons (names in tooltips), or back to the full pane.</summary>
    private void ShowRail(bool rail)
    {
        PcCard.Visibility = NavSearch.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
        if (rail) NavSearch.Clear();
        foreach (var child in Nav.Children)
            if (child is Border header) header.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (button, icon, label, badge, title) in _navParts)
        {
            label.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
            icon.Margin = rail ? new Thickness(-3, 0, 0, 0) : new Thickness(0, 0, 14, 0);
            badge.Margin = rail ? new Thickness(-5, -16, 0, 0) : new Thickness(10, 1, 0, 0);
            button.ToolTip = rail ? title : null;
            button.Margin = rail ? new Thickness(12, 2, 12, 2) : new Thickness(12, 1, 12, 1);
        }
        Nav.Margin = new Thickness(0, rail ? 10 : 4, 0, 12);
        // The rail still scrolls with the wheel; a scroll bar would cover its icons.
        NavScroller.VerticalScrollBarVisibility = rail ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
    }

    private void ShowPane(bool open)
    {
        _navOpen = open;
        NavPane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        Scrim.Visibility = open && _compact == true ? Visibility.Visible : Visibility.Collapsed;
        if (open && _compact == true)
        {
            var slide = new TranslateTransform();
            NavPane.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(-PaneWidth * 0.4, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        else NavPane.RenderTransform = null;
    }

    /// <summary>Self-test: opens the navigation pane on a narrow window.</summary>
    public void OpenPane() => ShowPane(true);

    private void Menu_Click(object sender, RoutedEventArgs e) => ShowPane(!_navOpen);
    private void Scrim_Click(object sender, MouseButtonEventArgs e) => ShowPane(false);

    // ---------------------------------------------------------------- account picture

    private static string AvatarFile => System.IO.Path.Combine(AppPaths.Data, "avatar.img");

    /// <summary>The community (Discord) picture, kept so it shows at startup without going online.</summary>
    private static string DiscordAvatarFile => System.IO.Path.Combine(AppPaths.Data, "discord-avatar.png");

    private ImageSource? _discordAvatar;

    /// <summary>Signed in to the community with a Discord picture: keep a copy and show it. Signed out: forget it.</summary>
    private async void CommunityUserChanged()
    {
        var api = Laggy.Community.CommunityClient.Shared;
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
        // A picture the user picked here wins; then their community (Discord) picture; then the default person.
        ImageSource? photo = null, own = null;
        try { photo = own = LoadPicture(AvatarFile); }
        catch (Exception ex) { Log.Write("Avatar: " + ex.Message); }
        if (photo == null)
        {
            try { photo = _discordAvatar ?? LoadPicture(DiscordAvatarFile); }
            catch (Exception ex) { Log.Write("Avatar: Discord picture: " + ex.Message); }
        }
        AvatarPhoto.Fill = photo == null ? null : new ImageBrush(photo) { Stretch = Stretch.UniformToFill };
        AvatarPhoto.Visibility = photo == null ? Visibility.Collapsed : Visibility.Visible;
        RemoveAvatar.IsEnabled = own != null;
    }

    private void Avatar_Click(object sender, RoutedEventArgs e)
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

    private void RemoveAvatar_Click(object sender, RoutedEventArgs e)
    {
        try { System.IO.File.Delete(AvatarFile); }
        catch (Exception ex) { Log.Write("Avatar: " + ex.Message); }
        ShowAvatar();
    }

    // ---------------------------------------------------------------- page search

    private void NavSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        string q = NavSearch.Text.Trim();
        var groups = new Dictionary<Border, bool>();
        foreach (var (button, title, group, _) in _nav)
        {
            bool match = q.Length == 0 || title.Contains(q, StringComparison.OrdinalIgnoreCase);
            button.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (group != null) groups[group] = groups.GetValueOrDefault(group) || match;
        }
        foreach (var (group, any) in groups) group.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    private void NavSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) NavSearch.Clear();
        if (e.Key != Key.Enter) return;
        int first = _nav.FindIndex(n => n.Button.Visibility == Visibility.Visible);
        if (first < 0) return;
        Navigate(first);
        NavSearch.Clear();
        if (_compact == true) ShowPane(false);
    }

    /// <summary>Self-test: shows the bottom of the current page for a screenshot.</summary>
    // A page that scrolls itself (Home) is scrolled through its own scroller.
    private System.Windows.Controls.ScrollViewer PageScroller => (_current as CommunityPage)?.Scroller ?? Scroller;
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
        _nav[index].Button.IsChecked = true;

        PageTitle.Text = page.Title;
        PageSub.Text = page.Subtitle;
        Header.Visibility = page.Immersive ? Visibility.Collapsed : Visibility.Visible;
        Body.MaxWidth = page.Immersive ? double.PositiveInfinity : 1280;
        HeaderActions.Children.Clear();
        foreach (var a in page.HeaderActions) HeaderActions.Children.Add(a);
        // Pages with their own long list (the uninstaller) scroll inside themselves.
        Scroller.VerticalScrollBarVisibility = page.ScrollsItself ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        Arrange();
        Body.Content = page.View;
        Scroller.ScrollToTop();
        Dispatcher.BeginInvoke(() => Scroller.ScrollToVerticalOffset(0), System.Windows.Threading.DispatcherPriority.Loaded);
        page.Shown();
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
