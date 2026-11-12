using System.Windows;
using System.Windows.Controls;

namespace Laggy;

/// <summary>The network optimizer: diagnostics, Bandwidth Guard, live match monitor, regions, DNS and reports, one tab each.</summary>
public sealed class NetworkPage : PageBase
{
    private readonly List<NetTab> _tabs = [new DiagnoseTab(), new GuardTab(), new LiveTab(), new RegionsTab(), new DnsTab(), new TweaksTab(), new ReportsTab()];
    private readonly ContentControl _body = new() { Focusable = false };
    private NetTab? _current;
    private bool _visible;
    private readonly List<RadioButton> _buttons = [];
    /// <summary>The page once built, so the self-test can open each tab.</summary>
    internal static NetworkPage? Instance { get; private set; }

    public override string Title => "Network Optimizer";
    public override string Subtitle => "Find where lag spikes come from and fix the part that's on your PC. Every number here is measured, never estimated.";

    protected override FrameworkElement Build()
    {
        var root = new StackPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
        foreach (var tab in _tabs)
        {
            var button = new RadioButton { Content = tab.Title, Style = Ui.S("Tab"), GroupName = "networkTabs", IsChecked = tab == _tabs[0] };
            button.Checked += (_, _) => Show(tab);
            bar.Children.Add(button);
            _buttons.Add(button);
        }
        root.Children.Add(bar);
        root.Children.Add(_body);
        Show(_tabs[0]);
        Instance = this;
        return root;
    }

    internal int TabCount => _tabs.Count;
    internal Task<bool> SelfTestAsync(int i) => _tabs[i].SelfTestAsync();
    internal void SelectTab(int i) => _buttons[i].IsChecked = true;

    private void Show(NetTab tab)
    {
        if (tab == _current) return;
        if (_visible) _current?.Hidden();
        _current = tab;
        _body.Content = tab.View;
        if (_visible) tab.Shown();
    }

    public override void Shown()
    {
        _visible = true;
        _current?.Shown();
    }

    public override void Hidden()
    {
        _visible = false;
        _current?.Hidden();
    }
}
