using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace Laggy;

/// <summary>Every installed app (programs, Store apps, hidden and system ones) with a full uninstall and leftover clean-up.</summary>
public sealed class UninstallerPage : PageBase
{
    private enum Show { Apps, Programs, Store, Extras, Hidden }

    private readonly List<InstalledApp> _apps = [];
    private ListBox _list = null!;
    private ICollectionView? _view;
    private TextBox _search = null!;
    private TextBlock _count = null!, _selection = null!, _empty = null!;
    private Border _selectionBar = null!;
    private Show _show = Show.Apps;
    private string _sort = "Name";
    private bool _loaded, _loading;
    private CancellationTokenSource? _details;

    public override string Title => "Uninstall Apps";
    public override string Subtitle => "Every app on this PC, hidden and system ones included. Laggy runs the app's own uninstaller, then finds and removes what it left behind.";
    public override bool ScrollsItself => true;

    protected override IEnumerable<UIElement> Actions()
    {
        yield return Ui.AsyncBtn("Refresh", Load);
    }

    protected override FrameworkElement Build()
    {
        InstalledApp.SelectionChanged += UpdateSelection;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Tabs
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, show) in new[] { ("Apps", Show.Apps), ("Programs", Show.Programs), ("Store apps", Show.Store), ("Preinstalled extras", Show.Extras), ("Hidden and system", Show.Hidden) })
        {
            var tab = new RadioButton { Content = label, Style = Ui.S("Tab"), GroupName = "uninstallTabs", IsChecked = show == _show };
            tab.Checked += (_, _) =>
            {
                _show = show;
                Refilter();
            };
            tabs.Children.Add(tab);
        }
        _count = Ui.Txt("", 13, Theme.Sub);
        _count.VerticalAlignment = VerticalAlignment.Center;
        var top = Ui.TwoCol(tabs, _count);
        top.Margin = new Thickness(0, 0, 0, 12);
        root.Children.Add(top);

        // Search and sort
        _search = new TextBox { Style = Ui.S("Search"), Tag = "Search by name or publisher", Width = 340, HorizontalAlignment = HorizontalAlignment.Left };
        _search.TextChanged += (_, _) => Refilter();
        var sortLabel = Ui.Txt("Sort by", 13, Theme.Sub, null, new Thickness(0, 0, 10, 0));
        sortLabel.VerticalAlignment = VerticalAlignment.Center;
        var sort = Ui.Line(sortLabel, Ui.Segmented(new[] { ("Name", "Name"), ("Size", "Size"), ("Date", "Date") }, _sort, s =>
        {
            _sort = s;
            ApplySort();
        }));
        var bar = Ui.TwoCol(_search, sort);
        bar.Margin = new Thickness(0, 0, 0, 14);
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);

        // The list, with column labels
        var header = new Grid { Height = 36 };
        foreach (var w in new[] { 52.0, 44, -1, 150, 112, 86, 128 })
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        void Label(string text, int col, bool right = false)
        {
            var t = Ui.Txt(text, 12, Theme.Dim);
            t.VerticalAlignment = VerticalAlignment.Center;
            if (right) t.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(t, col);
            header.Children.Add(t);
        }
        Label("Name", 2);
        Label("Version", 3);
        Label("Installed", 4);
        Label("Size", 5, right: true);

        _list = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ItemContainerStyle = Ui.S("AppRow"),
            ItemTemplate = (DataTemplate)Application.Current.FindResource("AppItem"),
            Focusable = false,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
        _list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is Button { Tag: "uninstall", DataContext: InstalledApp app })
                Uninstall([app]);
        }));

        _empty = Ui.Txt("Reading the list of installed apps…", 14, Theme.Sub);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;

        var listGrid = new Grid();
        listGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listGrid.RowDefinitions.Add(new RowDefinition());
        var headerBorder = new Border { Child = header, BorderBrush = Theme.Hairline, BorderThickness = new Thickness(0, 0, 0, 1) };
        Grid.SetRow(_list, 1);
        Grid.SetRow(_empty, 1);
        listGrid.Children.Add(headerBorder);
        listGrid.Children.Add(_list);
        listGrid.Children.Add(_empty);
        var group = new Border { Background = Theme.Group, CornerRadius = new CornerRadius(8), Child = listGrid, ClipToBounds = true };
        Grid.SetRow(group, 2);
        root.Children.Add(group);

        // Selection bar
        _selection = Ui.Txt("", 14);
        _selection.VerticalAlignment = VerticalAlignment.Center;
        var clear = Ui.Btn("Clear selection", () =>
        {
            foreach (var a in _apps) a.Selected = false;
        });
        var go = Ui.Btn("Uninstall selected", () => Uninstall(_apps.Where(a => a.Selected).ToList()), "BtnPrimary");
        _selectionBar = new Border
        {
            Background = Theme.Group,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 10, 14, 10),
            Margin = new Thickness(0, 12, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = Ui.TwoCol(_selection, Ui.Line(clear, go)),
        };
        Grid.SetRow(_selectionBar, 3);
        root.Children.Add(_selectionBar);
        return root;
    }

    public override void Shown()
    {
        if (!_loaded) _ = Load();
    }

    private async Task Load()
    {
        if (_loading) return;
        _loading = true;
        _loaded = true;
        _details?.Cancel();
        _empty.Text = "Reading the list of installed apps…";
        _empty.Visibility = Visibility.Visible;
        try
        {
            var apps = await InstalledApps.LoadAsync();
            _apps.Clear();
            _apps.AddRange(apps);
            _view = CollectionViewSource.GetDefaultView(_apps);
            _view.Filter = o => Visible((InstalledApp)o);
            _list.ItemsSource = _view;
            ApplySort();
            Refilter();
            UpdateSelection();
            _details = new CancellationTokenSource();
            InstalledApps.FillDetails(_apps, _list.Dispatcher, _details.Token);
        }
        catch (Exception ex)
        {
            _empty.Text = "The app list couldn't be read: " + ex.Message;
        }
        finally { _loading = false; }
    }

    private bool Visible(InstalledApp a)
    {
        bool tab = _show switch
        {
            Show.Programs => !a.IsStore && !a.IsHidden,
            Show.Store => a.IsStore && !a.IsHidden,
            Show.Extras => a.IsExtra,
            Show.Hidden => a.IsHidden,
            _ => !a.IsHidden,
        };
        if (!tab) return false;
        var q = _search.Text.Trim().ToLowerInvariant();
        return q.Length == 0 || a.SearchText.Contains(q);
    }

    private void Refilter()
    {
        if (_view == null) return;
        _view.Refresh();
        var shown = _view.Cast<InstalledApp>().ToList();
        long size = shown.Sum(a => a.Size);
        _count.Text = $"{shown.Count} app{(shown.Count == 1 ? "" : "s")}" + (size > 0 ? $", {Ui.Size(size)}" : "");
        _empty.Text = _search.Text.Length > 0 ? "No app matches this search." : "Nothing in this list.";
        _empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplySort()
    {
        if (_view == null) return;
        using (_view.DeferRefresh())
        {
            _view.SortDescriptions.Clear();
            switch (_sort)
            {
                case "Size": _view.SortDescriptions.Add(new SortDescription(nameof(InstalledApp.Size), ListSortDirection.Descending)); break;
                case "Date": _view.SortDescriptions.Add(new SortDescription(nameof(InstalledApp.InstallDate), ListSortDirection.Descending)); break;
            }
            _view.SortDescriptions.Add(new SortDescription(nameof(InstalledApp.Name), ListSortDirection.Ascending));
        }
    }

    private void UpdateSelection()
    {
        int n = _apps.Count(a => a.Selected);
        _selectionBar.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        _selection.Text = n == 1 ? "1 app selected" : $"{n} apps selected";
    }

    private async void Uninstall(List<InstalledApp> apps)
    {
        apps = apps.Where(a => a.CanUninstall).ToList();
        if (apps.Count == 0) return;
        if (TweakEngine.ReadOnly)
        {
            Dialog.Info("Administrator rights needed", "Start Laggy as administrator to uninstall apps.");
            return;
        }
        var window = new UninstallWindow(apps, _apps.ToList()) { Owner = Application.Current.MainWindow };
        window.ShowDialog();
        foreach (var a in _apps) a.Selected = false;
        if (window.ChangedSomething) await Load();
    }
}
