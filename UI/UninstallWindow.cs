using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Laggy;

/// <summary>
/// The uninstall flow, in three steps: run the app's own uninstaller, find what it left behind,
/// remove the leftovers the user keeps ticked.
/// </summary>
internal sealed class UninstallWindow : Window
{
    private readonly List<InstalledApp> _apps;
    private readonly List<InstalledApp> _everyone;
    private readonly Border _content = new() { Padding = new Thickness(28, 8, 28, 20) };
    private readonly StackPanel _footer = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly (Border Circle, TextBlock Mark, TextBlock Label)[] _steps = new (Border, TextBlock, TextBlock)[3];
    private readonly ToggleButton _restore, _quiet, _force, _close, _recycle;
    private List<(uint Pid, string Path)> _running = [];
    private List<Leftover> _leftovers = [];
    private readonly List<InstalledApp> _targets = [];
    private bool _busy;
    private volatile bool _stopWaiting;

    public bool ChangedSomething { get; private set; }

    private string Label => _apps.Count == 1 ? _apps[0].Name : $"{_apps.Count} apps";

    public UninstallWindow(List<InstalledApp> apps, List<InstalledApp> everyone)
    {
        _apps = apps;
        _everyone = everyone;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Width = 820;
        Height = 700;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = Theme.Font;
        Foreground = Theme.Fg;
        Title = "Uninstall " + Label;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        _restore = Ui.Switch(true, _ => { });
        _quiet = Ui.Switch(false, _ => { });
        _force = Ui.Switch(false, _ => { });
        _close = Ui.Switch(true, _ => { });
        _recycle = Ui.Switch(true, _ => { });

        // Title bar
        var close = new Button { Content = "", Style = Ui.S("Caption"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        close.Click += (_, _) => Close();
        var titleBar = new Grid { Height = 40 };
        titleBar.Children.Add(new TextBlock { Text = Title, FontSize = 12, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        titleBar.Children.Add(close);
        titleBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                try { DragMove(); } catch { }
        };

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var stepBar = StepBar();
        var footer = new Border
        {
            Background = Theme.Bg,
            BorderBrush = Theme.Stroke,
            BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(0, 0, 8, 8),
            Padding = new Thickness(24, 16, 24, 16),
            Child = _footer,
        };
        Grid.SetRow(stepBar, 1);
        Grid.SetRow(_content, 2);
        Grid.SetRow(footer, 3);
        layout.Children.Add(titleBar);
        layout.Children.Add(stepBar);
        layout.Children.Add(_content);
        layout.Children.Add(footer);

        Content = new Border
        {
            Background = Theme.Layer,
            BorderBrush = Theme.Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(20),
            Effect = new DropShadowEffect { BlurRadius = 32, ShadowDepth = 8, Direction = 270, Opacity = 0.55, Color = Colors.Black },
            Child = layout,
        };

        Closing += OnClosing;
        Loaded += async (_, _) =>
        {
            ShowWork("Checking for running programs…");
            var dirs = _apps.Select(a => a.InstallLocation).OfType<string>().ToList();
            _running = await Task.Run(() => NativeFiles.RunningFrom(dirs));
            Confirm();
        };
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_busy) return;
        e.Cancel = true;
        Dialog.Info("Still working", "Wait until this step finishes. If an uninstaller is waiting, finish it in its own window or click \"Its uninstaller is done\".");
    }

    // ---------------------------------------------------------------- steps header (the flow really is a sequence)

    private Border StepBar()
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(28, 8, 28, 18) };
        string[] labels = ["Uninstall", "Find leftovers", "Remove leftovers"];
        for (int i = 0; i < 3; i++)
        {
            if (i > 0) line.Children.Add(new Border { Width = 40, Height = 1, Background = Theme.Stroke, Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center });
            var mark = new TextBlock { Text = (i + 1).ToString(), FontFamily = Theme.Display, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var circle = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1), BorderBrush = Theme.Stroke, Child = mark };
            var label = Ui.Txt(labels[i], 13.5, Theme.Sub, null, new Thickness(10, 0, 0, 0));
            label.VerticalAlignment = VerticalAlignment.Center;
            _steps[i] = (circle, mark, label);
            line.Children.Add(Ui.Line(circle, label));
        }
        return new Border { Child = line };
    }

    private void Step(int current)
    {
        for (int i = 0; i < 3; i++)
        {
            var (circle, mark, label) = _steps[i];
            bool done = i < current, now = i == current;
            circle.Background = done || now ? Theme.Accent : Brushes.Transparent;
            circle.BorderBrush = done || now ? Theme.Accent : Theme.Stroke;
            mark.Foreground = done || now ? Theme.OnAccent : Theme.Sub;
            mark.FontFamily = done ? Theme.Icons : Theme.Display;
            mark.Text = done ? "" : (i + 1).ToString();
            label.Foreground = now ? Theme.Fg : Theme.Sub;
        }
    }

    private void Footer(params Button[] buttons)
    {
        _footer.Children.Clear();
        foreach (var b in buttons)
        {
            b.MinWidth = 120;
            _footer.Children.Add(b);
        }
    }

    // ---------------------------------------------------------------- step 1: confirm

    private void Confirm()
    {
        Step(0);
        var stack = new StackPanel();
        stack.Children.Add(Ui.Display(_apps.Count == 1 ? $"Uninstall {_apps[0].Name}?" : $"Uninstall {_apps.Count} apps?", 22));
        stack.Children.Add(Ui.Sub("Laggy first runs each app's own uninstaller, then searches the disk and registry for what it left behind and shows you the list before removing anything.", new Thickness(0, 8, 0, 18)));

        stack.Children.Add(Ui.Group(_apps.Select(a =>
        {
            var note = a.HasUninstaller ? null : Ui.Txt("No uninstaller is registered. Laggy will remove its files and entries itself.", 12.5, Theme.Caution, null, new Thickness(0, 4, 0, 0));
            var row = Ui.Row(Ui.Line(AppIcon(a), Ui.Stack(Ui.Title(a.Name), Ui.Sub(string.Join("   ", new[] { a.Publisher, a.Version }.Where(s => s.Length > 0))), note ?? new TextBlock())));
            row.Padding = new Thickness(16, 12, 16, 12);
            return (UIElement)row;
        })));

        bool anyQuiet = _apps.Any(a => a.QuietUninstallString != null || a.MsiCode != null);
        _quiet.IsEnabled = anyQuiet;
        var options = new List<UIElement>
        {
            Ui.Row("Create a restore point first", "Takes about 30 seconds. Lets Windows roll the PC back if an uninstaller breaks something.", Ui.LabeledSwitch(_restore)),
            Ui.Row("Uninstall silently", anyQuiet ? "Skips the uninstaller's questions where the app allows it." : "None of these apps offers a silent uninstall.", Ui.LabeledSwitch(_quiet)),
            Ui.Row("Skip the app's own uninstaller", "For broken or missing uninstallers. Laggy deletes the app's files and entries itself.", Ui.LabeledSwitch(_force)),
        };
        if (_running.Count > 0)
        {
            var names = string.Join(", ", _running.Select(r => Path.GetFileName(r.Path)).Distinct(StringComparer.OrdinalIgnoreCase));
            options.Insert(0, Ui.Row("Close the running programs first", "Running now: " + names + ". Unsaved work in them is lost.", Ui.LabeledSwitch(_close)));
        }
        stack.Children.Add(Ui.Heading("Options"));
        stack.Children.Add(Ui.Group(options));

        _content.Child = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
        var cancel = Ui.Btn("Cancel", Close);
        var go = Ui.AsyncBtn("Uninstall", RunUninstallers, "BtnPrimary");
        go.IsDefault = true;
        Footer(go, cancel);
    }

    private static FrameworkElement AppIcon(InstalledApp a)
    {
        var icon = new Grid { Width = 32, Height = 32, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        if (a.Icon != null) icon.Children.Add(new Image { Source = a.Icon, Width = 32, Height = 32 });
        else icon.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = Theme.Control, Child = new TextBlock { Text = "", FontFamily = Theme.Icons, Foreground = Theme.Sub, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
        return icon;
    }

    // ---------------------------------------------------------------- running uninstallers

    private TextBlock _workText = null!;
    private StackPanel _workExtra = null!;

    private void ShowWork(string text)
    {
        _workText = Ui.Display(text, 18, FontWeights.Normal);
        _workExtra = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
        var track = new Grid { Height = 3, Margin = new Thickness(0, 22, 0, 0), ClipToBounds = true, Background = Theme.Control };
        var run = new Border { Width = 140, Height = 3, Background = Theme.Accent, HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = new TranslateTransform() };
        track.Children.Add(run);
        run.Loaded += (_, _) => run.RenderTransform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-140, Math.Max(track.ActualWidth, 500), TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
        _content.Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 40), Children = { _workText, track, _workExtra } };
        Footer();
    }

    private async Task RunUninstallers()
    {
        if (TweakEngine.ReadOnly) return;
        _busy = true;
        try
        {
            Step(0);
            if (_restore.IsChecked == true)
            {
                ShowWork("Creating a restore point…");
                await RestorePoint.CreateAsync("Before uninstalling " + Label);
            }
            if (_running.Count > 0 && _close.IsChecked == true)
            {
                ShowWork("Closing the running programs…");
                await Task.Run(() => { foreach (var (pid, _) in _running) NativeFiles.Kill(pid); });
            }

            var stillThere = new List<InstalledApp>();
            foreach (var app in _apps)
            {
                if (_force.IsChecked == true || !app.HasUninstaller)
                {
                    _targets.Add(app);
                    continue;
                }
                ShowWork(app.IsStore ? $"Removing {app.Name}…" : $"Waiting for {app.Name}'s uninstaller");
                if (!app.IsStore)
                {
                    _workExtra.Children.Add(Ui.Sub("It opens in its own window. Answer its questions there; Laggy continues by itself when it closes.", new Thickness(0)));
                    var done = Ui.Btn("Its uninstaller is done", () => _stopWaiting = true);
                    done.Margin = new Thickness(0, 16, 0, 0);
                    done.HorizontalAlignment = HorizontalAlignment.Left;
                    _workExtra.Children.Add(done);
                }
                _stopWaiting = false;
                var outcome = await UninstallRunner.RunAsync(app, _quiet.IsChecked == true, () => _stopWaiting);
                ChangedSomething = true;
                if (outcome.StillInstalled) stillThere.Add(app);
                else _targets.Add(app);
                if (outcome.Error != null && app.IsStore)
                    Dialog.Info($"Windows didn't remove {app.Name}", outcome.Error);
            }

            foreach (var app in stillThere)
            {
                if (Dialog.Ask($"{app.Name} is still installed",
                        "Its uninstaller finished without removing it, maybe because it was cancelled. Remove it anyway? Laggy then deletes its files and entries itself, after showing you the list.",
                        "Remove anyway", "Keep it", danger: true))
                    _targets.Add(app);
            }
        }
        finally { _busy = false; }

        if (_targets.Count == 0)
        {
            Close();
            return;
        }
        await Scan();
    }

    // ---------------------------------------------------------------- step 2: find leftovers

    private async Task Scan()
    {
        _busy = true;
        try
        {
            Step(1);
            ShowWork("Searching for leftovers…");
            var detail = Ui.Sub("", new Thickness(0));
            _workExtra.Children.Add(detail);
            _leftovers = await LeftoverScanner.ScanAsync(_targets, _everyone, s => Dispatcher.InvokeAsync(() => detail.Text = s));
        }
        catch (Exception ex)
        {
            Log.Write("Leftover scan failed: " + ex);
            _leftovers = [];
        }
        finally { _busy = false; }
        Review();
    }

    /// <summary>Self-test only: shows the review step with sample leftovers (read-only mode blocks removal).</summary>
    public void PreviewReview(List<Leftover> sample)
    {
        _targets.AddRange(_apps);
        _leftovers = sample;
        Review();
    }

    // ---------------------------------------------------------------- step 3: review and remove

    private TextBlock _summary = null!;
    private Button _removeButton = null!;

    private void Review()
    {
        Step(2);
        if (_leftovers.Count == 0)
        {
            _content.Child = Ui.Stack(
                Ui.Display("Nothing was left behind", 22),
                Ui.Sub($"{Label} {(_targets.Count == 1 ? "is" : "are")} fully removed. No files, folders or registry entries were found.", new Thickness(0, 8, 0, 0)));
            var finish = Ui.Btn("Done", Close, "BtnPrimary");
            finish.IsDefault = true;
            Footer(finish);
            return;
        }

        _summary = Ui.Txt("", 13.5, Theme.Sub);
        var head = new StackPanel();
        head.Children.Add(Ui.Display($"{_leftovers.Count} leftover{(_leftovers.Count == 1 ? "" : "s")} found", 22));
        head.Children.Add(Ui.Sub("\"Certain\" items point into the app's own folders. \"Likely\" items are named after it. \"Check first\" items only look similar, so they start unticked.", new Thickness(0, 8, 0, 12)));

        var select = Ui.Line(
            Small("Select all", () => Select(_ => true)),
            Small("Certain and likely", () => Select(l => l.Confidence != Confidence.Check)),
            Small("Select none", () => Select(_ => false)));
        head.Children.Add(Ui.TwoCol(_summary, select));

        var list = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var group in _leftovers.GroupBy(l => l.Kind))
        {
            list.Children.Add(Ui.Heading($"{KindLabel(group.Key)} ({group.Count()})"));
            list.Children.Add(Ui.Group(group.Select(LeftoverRow)));
        }
        list.Children.Add(Ui.Heading("How to remove"));
        list.Children.Add(Ui.Group(Ui.Row("Move files to the Recycle Bin",
            "Leave on to be able to restore files. Turn off to delete them for good. Registry entries are always saved as .reg files first.", Ui.LabeledSwitch(_recycle))));

        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(scroll, 1);
        layout.Children.Add(head);
        layout.Children.Add(scroll);
        _content.Child = layout;

        _removeButton = Ui.AsyncBtn("Remove selected", Remove, "BtnPrimary");
        Footer(_removeButton, Ui.Btn("Keep them", Close));
        foreach (var l in _leftovers) l.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Leftover.Selected)) UpdateSummary(); };
        UpdateSummary();
    }

    private static Button Small(string text, Action click)
    {
        var b = Ui.Btn(text, click, "BtnSubtle");
        b.Padding = new Thickness(10, 4, 10, 5);
        b.MinHeight = 28;
        b.FontSize = 13;
        return b;
    }

    private void Select(Func<Leftover, bool> rule)
    {
        foreach (var l in _leftovers) l.Selected = rule(l);
    }

    private void UpdateSummary()
    {
        var chosen = _leftovers.Where(l => l.Selected).ToList();
        long size = chosen.Sum(l => l.Size);
        _summary.Text = $"{chosen.Count} of {_leftovers.Count} selected" + (size > 0 ? $", {Ui.Size(size)}" : "");
        _removeButton.IsEnabled = chosen.Count > 0;
        _removeButton.Content = chosen.Count > 0 ? $"Remove {chosen.Count}" : "Remove selected";
    }

    private static string KindLabel(LeftoverKind kind) => kind switch
    {
        LeftoverKind.Folder => "Folders",
        LeftoverKind.File => "Files",
        LeftoverKind.Shortcut => "Shortcuts",
        LeftoverKind.RegistryKey => "Registry keys",
        LeftoverKind.RegistryValue => "Registry values and firewall rules",
        LeftoverKind.Service => "Services",
        _ => "Scheduled tasks",
    };

    private UIElement LeftoverRow(Leftover l)
    {
        var check = new CheckBox { Style = Ui.S("Check"), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top };
        check.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(Leftover.Selected)) { Source = l, Mode = BindingMode.TwoWay });

        var path = Ui.Txt(l.Display, 13);
        path.TextWrapping = TextWrapping.Wrap;
        var reason = Ui.Txt(_targets.Count > 1 ? $"{l.AppName}: {l.Reason}" : l.Reason, 12, Theme.Dim, null, new Thickness(0, 3, 0, 0));
        var result = Ui.Txt("", 12, Theme.Good, null, new Thickness(0, 3, 0, 0));
        result.SetBinding(TextBlock.TextProperty, new Binding(nameof(Leftover.Result)) { Source = l });
        result.SetBinding(VisibilityProperty, new Binding(nameof(Leftover.HasResult)) { Source = l, Converter = new BooleanToVisibilityConverter() });

        var tag = l.Confidence switch
        {
            Confidence.Certain => Ui.Tag("Certain", Theme.Good, new SolidColorBrush(Color.FromArgb(0x2A, 0x6C, 0xCB, 0x5F))),
            Confidence.Likely => Ui.Tag("Likely", Theme.Accent, Theme.AccentSoft),
            _ => Ui.Tag("Check first", Theme.Caution, Theme.CautionSoft),
        };
        tag.Margin = new Thickness(16, 0, 0, 0);
        var size = new TextBlock { Text = l.SizeText, FontFamily = Theme.Display, FontSize = 13, Foreground = Theme.Sub, Width = 70, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = Ui.Stack(path, reason, result);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(tag, 2);
        Grid.SetColumn(size, 3);
        grid.Children.Add(check);
        grid.Children.Add(text);
        grid.Children.Add(tag);
        grid.Children.Add(size);
        return new Border { BorderBrush = Theme.Hairline, Padding = new Thickness(16, 12, 16, 12), Child = grid };
    }

    private async Task Remove()
    {
        var chosen = _leftovers.Where(l => l.Selected).ToList();
        if (chosen.Count == 0 || TweakEngine.ReadOnly) return;
        bool permanent = _recycle.IsChecked != true;
        if (!Dialog.Ask($"Remove {chosen.Count} item{(chosen.Count == 1 ? "" : "s")}?",
                (permanent ? "Files are deleted for good, not moved to the Recycle Bin. " : "Files go to the Recycle Bin. ") +
                "Registry entries and scheduled tasks are saved to a backup folder first, so they can be put back.",
                "Remove", danger: permanent))
            return;

        _busy = true;
        string backup;
        try
        {
            ShowWork("Removing leftovers…");
            var detail = Ui.Sub("", new Thickness(0));
            _workExtra.Children.Add(detail);
            backup = await LeftoverRemover.RemoveAsync(chosen, !permanent, Label, s => Dispatcher.InvokeAsync(() => detail.Text = s));
            ChangedSomething = true;
        }
        finally { _busy = false; }
        Done(chosen, backup);
    }

    private void Done(List<Leftover> removed, string backup)
    {
        int later = removed.Count(l => l.Result?.Contains("restart", StringComparison.OrdinalIgnoreCase) == true);
        var failed = removed.Where(l => l.Result?.StartsWith("Couldn't", StringComparison.OrdinalIgnoreCase) == true || l.Result?.StartsWith("Skipped", StringComparison.OrdinalIgnoreCase) == true).ToList();
        int ok = removed.Count - failed.Count - later;

        var stack = new StackPanel();
        stack.Children.Add(Ui.Display(failed.Count == 0 ? $"{Label} is gone" : "Mostly removed", 22));
        var lines = new List<UIElement>
        {
            Count("Removed", ok, Theme.Good, ""),
        };
        if (later > 0) lines.Add(Count("Removed at the next restart (files in use)", later, Theme.Sub, ""));
        if (failed.Count > 0) lines.Add(Count("Not removed", failed.Count, Theme.Critical, ""));
        stack.Children.Add(new Border { Margin = new Thickness(0, 16, 0, 0), Child = Ui.Group(lines) });
        if (failed.Count > 0)
        {
            stack.Children.Add(Ui.Heading("Not removed"));
            stack.Children.Add(Ui.Group(failed.Take(30).Select(f => (UIElement)Ui.Row(f.Display, f.Result))));
        }
        stack.Children.Add(Ui.Note("Removed registry entries were saved as .reg files in the backup folder. Double-click one to put it back."));

        _content.Child = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
        var open = Ui.Btn("Open backup folder", () => Process.Start(new ProcessStartInfo("explorer.exe", "\"" + backup + "\"") { UseShellExecute = true }));
        var finish = Ui.Btn("Done", Close, "BtnPrimary");
        finish.IsDefault = true;
        Footer(finish, open);
        for (int i = 0; i < 3; i++) Step(3);
    }

    private static Border Count(string label, int count, Brush brush, string glyph)
    {
        var n = Ui.Display(count.ToString(), 18);
        var row = Ui.Row(Ui.Title(label), n, glyph);
        ((TextBlock)((Grid)row.Child).Children[0]).Foreground = brush;
        row.MinHeight = 52;
        row.Padding = new Thickness(18, 10, 18, 10);
        return row;
    }
}
