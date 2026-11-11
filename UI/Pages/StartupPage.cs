using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace Laggy;

/// <summary>Programs that start with Windows, each with an on/off switch (the same switch Task Manager uses).</summary>
public sealed class StartupPage : PageBase
{
    private readonly StackPanel _list = new();
    private TextBlock _summary = null!;
    private List<StartupApp> _apps = [];

    public override string Title => "Startup Apps";
    public override string Subtitle => "Programs that start when you sign in. Each one you turn off makes Windows ready sooner and leaves more memory for games.";

    protected override IEnumerable<UIElement> Actions()
    {
        yield return Ui.AsyncBtn("Refresh", Load);
    }

    protected override FrameworkElement Build()
    {
        _summary = Ui.Txt("", 13.5, Theme.Sub, null, new Thickness(2, 0, 0, 10));
        return Ui.Stack(_summary, _list,
            Ui.Note("Turning an app off doesn't uninstall or change it; it only stops it from starting with Windows, the same way Task Manager's Startup tab does. Store apps that start with Windows are in Settings > Apps > Startup."));
    }

    public override void Shown() => _ = Load();

    private async Task Load()
    {
        _apps = await Task.Run(StartupApps.Load);
        _list.Children.Clear();
        UpdateSummary();
        if (_apps.Count == 0)
        {
            _list.Children.Add(Ui.Group(Ui.Row("No programs start with Windows", "Nothing is listed in the Run keys or Startup folders.")));
            return;
        }
        _list.Children.Add(Ui.Group(_apps.Select(Row)));
        var dispatcher = _list.Dispatcher;
        var apps = _apps;
        _ = Task.Run(() => StartupApps.FillDetails(apps, dispatcher));
    }

    private void UpdateSummary()
    {
        int on = _apps.Count(a => a.Enabled);
        _summary.Text = $"{on} of {_apps.Count} start with Windows";
    }

    private UIElement Row(StartupApp app)
    {
        var icon = new Image { Width = 28, Height = 28, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetBinding(Image.SourceProperty, new Binding(nameof(StartupApp.Icon)) { Source = app });
        var memory = Ui.Txt("", 12, Theme.Dim);
        memory.SetBinding(TextBlock.TextProperty, new Binding(nameof(StartupApp.MemoryText)) { Source = app });
        var details = string.Join("     ", new[] { app.Publisher, app.Location }.Where(s => s.Length > 0));
        var text = Ui.Stack(Ui.Title(app.Name), Ui.Sub(details), memory);
        text.ToolTip = app.Command;

        var toggle = new ToggleButton { Style = Ui.S("Switch"), VerticalAlignment = VerticalAlignment.Center };
        toggle.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(StartupApp.Enabled)) { Source = app, Mode = BindingMode.OneWay });
        toggle.IsEnabled = !TweakEngine.ReadOnly;
        toggle.Click += async (_, _) =>
        {
            bool on = toggle.IsChecked == true;
            toggle.IsEnabled = false;
            try { await Task.Run(() => StartupApps.SetEnabled(app, on)); }
            catch (Exception ex) { Dialog.Info("Not changed", ex.Message); }
            toggle.IsChecked = app.Enabled;
            toggle.IsEnabled = true;
            UpdateSummary();
        };
        var folder = Ui.Btn("Open file location", () =>
        {
            if (app.ExePath != null && File.Exists(app.ExePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{app.ExePath}\"") { UseShellExecute = true });
        }, "BtnSubtle");
        folder.IsEnabled = app.ExePath != null && File.Exists(app.ExePath);
        folder.Margin = new Thickness(0, 0, 16, 0);
        return Ui.Row(Ui.Line(icon, text), Ui.Line(folder, Ui.LabeledSwitch(toggle)));
    }
}

/// <summary>Running programs by memory use, with End task.</summary>
public sealed class ProcessesPage : PageBase
{
    private readonly ProcessMonitor _monitor = new();
    private readonly Dictionary<string, ProcessGroup> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.ObjectModel.ObservableCollection<ProcessGroup> _items = [];
    private readonly System.Windows.Threading.DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(2) };
    private ListCollectionView _view = null!;
    private TextBox _search = null!;
    private TextBlock _summary = null!;
    private bool _sampling;

    public override string Title => "Processes";
    public override string Subtitle => "Programs running right now, heaviest first. End the ones you don't need before you play.";
    public override bool ScrollsItself => true;

    protected override FrameworkElement Build()
    {
        _tick.Tick += async (_, _) => await Sample();
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());

        _search = new TextBox { Style = Ui.S("Search"), Tag = "Search programs", Width = 340, HorizontalAlignment = HorizontalAlignment.Left };
        _search.TextChanged += (_, _) => _view.Refresh();
        _summary = Ui.Txt("", 13, Theme.Sub);
        var top = Ui.TwoCol(_search, _summary);
        top.Margin = new Thickness(0, 0, 0, 14);
        root.Children.Add(top);

        var header = new Grid { Height = 36 };
        foreach (var w in new[] { 60.0, -1, 130, 90, 110, 130 })
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        void Label(string text, int col, bool right = false)
        {
            var t = Ui.Txt(text, 12, Theme.Dim);
            t.VerticalAlignment = VerticalAlignment.Center;
            if (right) t.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(t, col);
            header.Children.Add(t);
        }
        Label("Name", 1);
        Label("Processor", 3, right: true);
        Label("Memory", 4, right: true);

        _view = new ListCollectionView(_items) { IsLiveSorting = true, Filter = o => Matches((ProcessGroup)o) };
        _view.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(ProcessGroup.Memory), System.ComponentModel.ListSortDirection.Descending));
        _view.LiveSortingProperties.Add(nameof(ProcessGroup.Memory));
        var list = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ItemContainerStyle = Ui.S("AppRow"),
            ItemTemplate = (DataTemplate)Application.Current.FindResource("ProcessItem"),
            ItemsSource = _view,
            Focusable = false,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
        list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is Button { Tag: "end", DataContext: ProcessGroup g }) EndTask(g);
        }));

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var headerBorder = new Border { Child = header, BorderBrush = Theme.Hairline, BorderThickness = new Thickness(0, 0, 0, 1) };
        Grid.SetRow(list, 1);
        grid.Children.Add(headerBorder);
        grid.Children.Add(list);
        var group = new Border { Background = Theme.Group, CornerRadius = new CornerRadius(8), Child = grid, ClipToBounds = true };
        Grid.SetRow(group, 1);
        root.Children.Add(group);
        return root;
    }

    public override async void Shown()
    {
        await Sample();
        _tick.Start();
    }

    public override void Hidden() => _tick.Stop();

    private bool Matches(ProcessGroup g)
    {
        var q = _search.Text.Trim();
        return q.Length == 0 || g.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || (g.Path?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private async Task Sample()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var samples = await Task.Run(_monitor.Take);
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in samples)
            {
                keys.Add(s.Key);
                if (!_groups.TryGetValue(s.Key, out var g))
                {
                    g = new ProcessGroup { Key = s.Key, Name = s.Name, Path = s.Path, Protected = s.Protected };
                    _groups[s.Key] = g;
                    _items.Add(g);
                    var path = s.Path;
                    if (path != null) _ = Task.Run(() => NativeFiles.Icon(path)).ContinueWith(t => g.Icon = t.Result, TaskScheduler.FromCurrentSynchronizationContext());
                }
                g.Pids = s.Pids;
                g.Count = s.Pids.Count;
                g.Memory = s.Memory;
                g.Cpu = s.Cpu;
            }
            foreach (var gone in _groups.Keys.Where(k => !keys.Contains(k)).ToList())
            {
                _items.Remove(_groups[gone]);
                _groups.Remove(gone);
            }
            var (load, total, _) = SystemInfo.Memory();
            _summary.Text = $"{_items.Count} programs, memory {load}% used of {Ui.Size(total)}";
        }
        finally { _sampling = false; }
    }

    private async void EndTask(ProcessGroup g)
    {
        if (!g.CanEnd || TweakEngine.ReadOnly) return;
        if (!Dialog.Ask($"End {g.Name}?", (g.Count > 1 ? $"All {g.Count} of its processes close. " : "") + "Anything not saved in it is lost.", "End task", danger: true)) return;
        int failed = await Task.Run(() => ProcessMonitor.End(g.Pids));
        Log.Write($"Ended {g.Name} ({g.Count} processes)" + (failed > 0 ? $", {failed} refused" : ""));
        if (failed > 0) Dialog.Info("Some processes didn't end", $"{failed} of them refused. They may belong to Windows or another administrator.");
        await Sample();
    }
}
