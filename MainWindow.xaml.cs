using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Laggy;

public partial class MainWindow : Window
{
    private readonly List<(RadioButton Button, Func<PageBase> Create)> _nav = [];
    private readonly Dictionary<int, PageBase> _pages = [];
    private PageBase? _current;
    private int _index = -1;

    public int PageCount => _nav.Count;
    public string CurrentTitle => _current?.Title ?? "";
    public PageBase? CurrentPage => _current;

    public MainWindow()
    {
        InitializeComponent();
        FontFamily = Theme.Font;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        Add("", "Dashboard", () => new DashboardPage(this));
        Add("", "Game Booster", () => new BoosterPage());
        Add("", "My Games", () => new GamesPage());
        Add("", "Network Optimizer", () => new NetworkPage());
        Separator();
        foreach (var c in Enum.GetValues<Category>())
            Add(TweakPage.Glyph(c), TweakPage.Name(c), () => new TweakPage(c));
        Separator();
        Add("\uE771", "Customization", () => new CustomizationPage());
        Add("\uEDA2", "Cleanup", () => new CleanupPage());
        Add("\uE768", "Startup Apps", () => new StartupPage());
        Add("\uE9D9", "Processes", () => new ProcessesPage());
        Add("", "Uninstall Apps", () => new UninstallerPage());
        Add("", "Backup & Restore", () => new RestorePage());

        ModeText.Text = TweakEngine.ReadOnly ? "Read-only, not running as administrator" : "";
        PcText.Text = $"{SystemInfo.WindowsShort}\n{SystemInfo.CpuShort}";

        Hub.Banner += ShowBanner;
        StateChanged += (_, _) =>
        {
            bool max = WindowState == WindowState.Maximized;
            Root.Margin = new Thickness(max ? 7 : 0);
            Root.BorderThickness = new Thickness(max ? 0 : 1);
            MaxBtn.Content = max ? "" : "";
        };
        Loaded += async (_, _) =>
        {
            Navigate(0);
            await Hub.RefreshAsync();
        };
        Closed += (_, _) => Hub.Banner -= ShowBanner;
    }

    private void Separator() =>
        Nav.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)), Margin = new Thickness(20, 8, 20, 8) });

    private void Add(string glyph, string label, Func<PageBase> create)
    {
        int index = _nav.Count;
        var button = new RadioButton { Content = label, Tag = glyph, Style = Ui.S("Nav"), GroupName = "nav" };
        button.Checked += (_, _) => Navigate(index);
        Nav.Children.Add(button);
        _nav.Add((button, create));
    }

    /// <summary>Self-test: shows the bottom of the current page for a screenshot.</summary>
    public void ScrollToEnd() => Scroller.ScrollToEnd();
    public void ScrollToTop() => Scroller.ScrollToTop();

    /// <summary>Self-test: scrolls down by most of a screen, to photograph the middle of a long page.</summary>
    public void ScrollDown() => Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + Scroller.ViewportHeight * 0.8);

    public void NavigateTo(string title)
    {
        int i = _nav.FindIndex(n => (string)n.Button.Content == title);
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
        Scroller.Padding = page.ScrollsItself ? new Thickness(40, 0, 40, 24) : new Thickness(40, 0, 32, 36);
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
