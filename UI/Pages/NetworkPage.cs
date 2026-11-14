using System.Windows;
using System.Windows.Controls;

namespace Laggy;

/// <summary>The network optimizer: diagnostics, Bandwidth Guard, live match monitor, regions, DNS and reports, one tab each.</summary>
public sealed class NetworkPage : PageBase
{
    private readonly List<NetTab> _tabs = [new DiagnoseTab(), new GuardTab(), new LiveTab(), new RegionsTab(), new ServersTab(), new DnsTab(), new TweaksTab(), new ReportsTab()];
    private readonly ContentControl _body = new() { Focusable = false };
    private NetTab? _current;
    private bool _visible, _advancedOpen;
    /// <summary>Tabs only run (timers, live views) while the page is on screen and Advanced tools is open.</summary>
    private bool TabsVisible => _visible && _advancedOpen;
    private readonly List<RadioButton> _buttons = [];
    private Button? _toggle;
    /// <summary>The page once built, so the self-test can open each tab.</summary>
    internal static NetworkPage? Instance { get; private set; }

    public override string Title => "Network Optimizer";
    public override string Subtitle => "One Boost sets your connection up for online games. Every number here is measured, never estimated.";

    protected override FrameworkElement Build()
    {
        // Boost first; the detailed tools stay one click away for people who want them.
        var root = new StackPanel();
        root.Children.Add(new BoostView().View);
        var advanced = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 18, 0, 0) };
        _toggle = Ui.Btn("Advanced tools", () => { }, "BtnSubtle");
        _toggle.Click += (_, _) =>
        {
            bool open = advanced.Visibility != Visibility.Visible;
            advanced.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _toggle.Content = open ? "Hide advanced tools" : "Advanced tools";
            if (_visible) { if (open) _current?.Shown(); else _current?.Hidden(); }
            _advancedOpen = open;
        };
        _toggle.HorizontalAlignment = HorizontalAlignment.Left;
        _toggle.Margin = new Thickness(0, 24, 0, 0);
        root.Children.Add(_toggle);
        root.Children.Add(advanced);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
        foreach (var tab in _tabs)
        {
            var button = new RadioButton { Content = tab.Title, Style = Ui.S("Tab"), GroupName = "networkTabs", IsChecked = tab == _tabs[0] };
            button.Checked += (_, _) => Show(tab);
            bar.Children.Add(button);
            _buttons.Add(button);
        }
        advanced.Children.Add(bar);
        advanced.Children.Add(_body);
        Show(_tabs[0]);
        Instance = this;
        return root;
    }

    internal int TabCount => _tabs.Count;
    internal Task<bool> SelfTestAsync(int i) => _tabs[i].SelfTestAsync();
    internal void SelectTab(int i) => _buttons[i].IsChecked = true;
    /// <summary>The self-test opens Advanced tools so each tab renders.</summary>
    internal void OpenAdvanced() { if (!_advancedOpen) _toggle?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }

    private void Show(NetTab tab)
    {
        if (tab == _current) return;
        if (TabsVisible) _current?.Hidden();
        _current = tab;
        _body.Content = tab.View;
        if (TabsVisible) tab.Shown();
    }

    public override void Shown()
    {
        _visible = true;
        if (TabsVisible) _current?.Shown();
    }

    public override void Hidden()
    {
        if (TabsVisible) _current?.Hidden();
        _visible = false;
    }
}
