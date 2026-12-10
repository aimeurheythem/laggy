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
    private readonly Dictionary<int, PageBase> _pages = [];
    private PageBase? _current;
    private Border? _group;
    private int _index = -1;
    private bool? _compact;
    private bool _navOpen;

    // Below this width the navigation pane folds away behind a menu button, as in Windows 11 Settings.
    private const double CompactWidth = 1000;
    private const double PaneWidth = 300;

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

        Add(NavIcons.Dashboard, "Dashboard", () => new DashboardPage(this));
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

        ModeText.Text = TweakEngine.ReadOnly ? "Read-only, not running as administrator" : "";
        PcName.Text = Environment.MachineName;
        PcText.Text = $"{SystemInfo.WindowsShort} · {SystemInfo.CpuShort}";
        PcText.ToolTip = $"{SystemInfo.WindowsShort}\n{SystemInfo.CpuShort}";
        ShowAvatar();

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
        content.Children.Add(new Image
        {
            Source = icon,
            Width = 18,
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0),
        });
        content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var button = new RadioButton { Content = content, Style = Ui.S("Nav"), GroupName = "nav" };
        button.Checked += (_, _) => Navigate(index);
        button.Click += (_, _) => { if (_compact == true) ShowPane(false); };
        Nav.Children.Add(button);
        _nav.Add((button, label, _group, create));
    }

    // ---------------------------------------------------------------- responsive layout

    private void Arrange()
    {
        bool compact = ActualWidth < CompactWidth;
        if (compact != _compact)
        {
            _compact = compact;
            NavColumn.Width = new GridLength(compact ? 0 : PaneWidth);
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
        double pageWidth = ActualWidth - (compact ? 0 : PaneWidth);
        bool narrow = pageWidth < 760;
        double pad = narrow ? 20 : 40;
        Header.Margin = new Thickness(pad, 14, pad, narrow ? 16 : 22);
        Banner.Margin = new Thickness(pad, 0, pad, 18);
        PageTitle.FontSize = narrow ? 24 : 28;
        Scroller.Padding = _current?.ScrollsItself == true ? new Thickness(pad, 0, pad, 24) : new Thickness(pad, 0, pad - 8, 36);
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

    private void ShowAvatar()
    {
        ImageSource? photo = null;
        try
        {
            if (System.IO.File.Exists(AvatarFile))
            {
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; // don't keep the file open
                bitmap.DecodePixelWidth = 160;
                bitmap.UriSource = new Uri(AvatarFile);
                bitmap.EndInit();
                bitmap.Freeze();
                photo = bitmap;
            }
        }
        catch (Exception ex) { Log.Write("Avatar: " + ex.Message); }
        AvatarPhoto.Fill = photo == null ? null : new ImageBrush(photo) { Stretch = Stretch.UniformToFill };
        AvatarPhoto.Visibility = photo == null ? Visibility.Collapsed : Visibility.Visible;
        RemoveAvatar.IsEnabled = photo != null;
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
    public void ScrollToEnd() => Scroller.ScrollToEnd();
    public void ScrollToTop() => Scroller.ScrollToTop();

    /// <summary>Self-test: scrolls down by most of a screen, to photograph the middle of a long page.</summary>
    public void ScrollDown() => Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + Scroller.ViewportHeight * 0.8);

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
