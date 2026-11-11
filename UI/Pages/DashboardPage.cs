using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Laggy;

/// <summary>The live timer measurement, a health check with fixes, one-click setups and the PC's details.</summary>
public sealed class DashboardPage(MainWindow window) : PageBase
{
    private TextBlock _reading = null!, _verdict = null!;
    private ToggleButton _hold = null!;
    private StackPanel _health = null!, _setup = null!, _areas = null!;
    private Border _restart = null!, _scope = null!, _healthTile = null!, _setupTile = null!, _areasTile = null!, _pcTile = null!, _winsTile = null!;
    private Border[] _wins = [];
    private Grid _bento = null!, _winsGrid = null!;
    private bool _wide;
    private TextBlock _restartText = null!;
    private bool _checking, _again;
    private static AppSettings S => AppSettings.Current;

    public override string Title => "Dashboard";
    public override string Subtitle => "What Windows is doing to your input right now, and what to fix first.";

    protected override FrameworkElement Build()
    {
        Hub.Changed += () =>
        {
            UpdateSetup();
            UpdateAreas();
            UpdateRestart();
            _ = UpdateHealth();
        };

        _scope = Scope();
        _scope.Margin = new Thickness(6);
        _restart = RestartBar();

        _health = new StackPanel();
        _healthTile = Tile("Health check", _health);
        _setup = new StackPanel();
        _setupTile = Tile("Setup", _setup);
        _areas = new StackPanel();
        _areasTile = Tile("Tweaks by area", _areas);
        _pcTile = Tile("This PC", Facts(
            ("Processor", $"{SystemInfo.Cpu}, {SystemInfo.Cores} threads"),
            ("Graphics", string.Join("\n", SystemInfo.Gpus().DefaultIfEmpty("Unknown"))),
            ("Memory", $"{SystemInfo.RamGb:0} GB"),
            ("Windows", SystemInfo.Windows)));

        _wins =
        [
            Ui.Row("Turn on NVIDIA Reflex or AMD Anti-Lag in each game",
                "This empties the render queue, the largest source of input lag when the graphics card runs at 99%. Without it, cap FPS a few frames below what the card can hold.", null, "\uE7FC"),
            Ui.Row("Set the mouse to 1000 Hz polling or higher",
                "In the mouse's own software. At 125 Hz the mouse alone adds up to 8 ms.", null, "\uE962"),
            Ui.Row("Use a cable for the network",
                "Wi-Fi adds jitter and packet loss that no Windows setting can remove.", null, "\uE839"),
            Ui.Row("Turn on XMP or EXPO in the BIOS",
                "Without it, memory runs at its slowest speed, often costing 10 to 20% FPS in games limited by the processor.", null, "\uE950"),
        ];
        _winsGrid = new Grid();
        _winsTile = Tile("Bigger wins outside Windows", _winsGrid);

        _bento = new Grid { Margin = new Thickness(-6) };
        _bento.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        _bento.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        for (int i = 0; i < 7; i++) _bento.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var tile in new FrameworkElement[] { _restart, _scope, _healthTile, _setupTile, _areasTile, _pcTile, _winsTile })
            _bento.Children.Add(tile);
        Arrange(wide: true);
        // Two columns when there's room; one column on a narrow window.
        _bento.SizeChanged += (_, e) =>
        {
            bool wide = e.NewSize.Width >= 860;
            if (wide != _wide) Arrange(wide);
        };
        return _bento;
    }

    public override void Shown()
    {
        UpdateSetup();
        UpdateAreas();
        UpdateRestart();
        _hold.IsChecked = S.HoldTimer;
        _ = UpdateHealth();
    }

    // ---------------------------------------------------------------- the live measurement

    private Border Scope()
    {
        var scope = new LatencyScope { Margin = new Thickness(0, 18, 0, 6) };
        _reading = Ui.Display("–", 46);
        _reading.TextAlignment = TextAlignment.Right;
        _verdict = Ui.Txt("", 12.5, Theme.Sub);
        _verdict.TextAlignment = TextAlignment.Right;
        scope.Updated += () =>
        {
            var ms = scope.Average;
            _reading.Text = ms.ToString(ms < 10 ? "0.00" : "0.0") + " ms";
            _verdict.Text = ms < 2 ? "Sleeps wake up on time" : ms < 6 ? "Sleeps wake up a little late" : "Sleeps wake up up to 15 ms late";
        };

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = Ui.Stack(
            Ui.Txt("How late Windows wakes up", 16, Theme.Fg, FontWeights.SemiBold),
            Ui.Sub("Laggy asks Windows for a 1 ms pause, again and again, and measures how long it really takes. Games pause like this between frames and input checks, so a late wake-up is lag you can feel.", new Thickness(0, 6, 0, 0)));
        text.MaxWidth = 560;
        text.HorizontalAlignment = HorizontalAlignment.Left;
        var reading = Ui.Stack(_reading, _verdict);
        reading.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(reading, 1);
        head.Children.Add(text);
        head.Children.Add(reading);

        _hold = Ui.Switch(S.HoldTimer, on =>
        {
            S.HoldTimer = on;
            S.Save();
            Booster.Apply();
        });
        _hold.IsEnabled = !TweakEngine.ReadOnly;
        var control = Ui.TwoCol(
            Ui.Stack(Ui.Title("Hold the 0.5 ms timer"),
                Ui.Sub("The trace drops to about 1 ms. Windows 10 and 11 give the fine timer only to programs that ask for it; games that ask get the same result.")),
            Ui.LabeledSwitch(_hold));
        control.Margin = new Thickness(0, 10, 0, 0);

        return new Border
        {
            Background = Theme.Group,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(24, 22, 24, 20),
            Child = Ui.Stack(head, scope, new Border { Height = 1, Background = Theme.Hairline, Margin = new Thickness(-24, 4, -24, 0) }, control),
        };
    }

    // ---------------------------------------------------------------- restart

    private Border RestartBar()
    {
        _restartText = Ui.Txt("", 14, Theme.Fg, FontWeights.SemiBold);
        var button = Ui.Btn("Restart now", () =>
        {
            if (Dialog.Ask("Restart the PC?", "Save your work first. Windows restarts in 5 seconds.", "Restart"))
                Shell.Run(Shell.Sys("shutdown.exe"), "/r /t 5 /c \"Laggy: restarting to finish your changes\"");
        }, "BtnPrimary");
        var icon = Ui.Icon("", 16, Theme.Caution);
        icon.Margin = new Thickness(0, 0, 14, 0);
        var row = Ui.Row(Ui.Stack(_restartText, Ui.Sub("These changes start working after Windows starts again.")), button);
        ((Grid)row.Child).Children.Add(icon);
        row.Background = Theme.CautionSoft;
        row.CornerRadius = new CornerRadius(8);
        row.Margin = new Thickness(6);
        row.Visibility = Visibility.Collapsed;
        return row;
    }

    private void UpdateRestart()
    {
        int n = Hub.PendingRestart.Count;
        _restart.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        _restartText.Text = n == 1 ? "1 change is waiting for a restart" : $"{n} changes are waiting for a restart";
    }

    // ---------------------------------------------------------------- setup and areas

    private void UpdateSetup()
    {
        int Missing(bool competitive) => Hub.All.Count(v => v.Reason == null && !v.IsOn && v.Tweak.InPreset(competitive));
        int recommended = Missing(false), competitive = Missing(true), changed = Backup.Ids.Length;

        UIElement Action(int count, string label, bool competitiveSet) => count == 0
            ? Ui.Txt("All on", 13, Theme.Sub)
            : Ui.AsyncBtn($"{label} ({count})", () => Hub.RunPreset(competitiveSet), competitiveSet ? "Btn" : "BtnPrimary");

        _setup.Children.Clear();
        AddRow(_setup, Stacked("Recommended setup", "Safe changes with a real effect, right for every PC including laptops.", Action(recommended, "Turn on", false)));
        AddRow(_setup, Stacked("Competitive setup", "Recommended plus the advanced latency changes, for dedicated gaming desktops.", Action(competitive, "Turn on", true)));
        AddRow(_setup, Stacked("Undo everything", changed == 0 ? "Laggy hasn't changed anything yet." : $"Puts the {changed} settings Laggy changed back exactly as they were.",
            changed == 0 ? null : Ui.AsyncBtn("Undo everything", Hub.UndoAll, "BtnDanger")));
    }

    /// <summary>A row with its button under the text instead of beside it.</summary>
    private static Border Stacked(string title, string description, UIElement? action)
    {
        var stack = Ui.Stack(Ui.Title(title), Ui.Sub(description));
        if (action is FrameworkElement fe)
        {
            fe.Margin = new Thickness(0, 10, 0, 0);
            fe.HorizontalAlignment = HorizontalAlignment.Left;
            stack.Children.Add(fe);
        }
        return new Border { BorderBrush = Theme.Hairline, Padding = new Thickness(18, 14, 18, 14), Child = stack };
    }

    private void UpdateAreas()
    {
        _areas.Children.Clear();
        foreach (var c in Enum.GetValues<Category>())
        {
            var pool = Hub.All.Where(v => v.Tweak.Category == c && v.Reason == null).ToList();
            int on = pool.Count(v => v.IsOn);
            var meter = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) };
            foreach (var v in pool)
                meter.Children.Add(new Border { Width = 6, Height = 14, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 0, 3, 0), Background = v.IsOn ? Theme.Accent : new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A)) });
            var right = Ui.Line(meter, new TextBlock { Text = $"{on} of {pool.Count}", FontFamily = Theme.Display, FontSize = 14, Foreground = Theme.Sub, Width = 56, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center },
                Ui.Icon("", 12, Theme.Dim));
            ((TextBlock)right.Children[^1]).Margin = new Thickness(14, 0, 0, 0);
            var row = Ui.Row(Ui.Title(TweakPage.Name(c)), right, TweakPage.Glyph(c));
            row.MinHeight = 52;
            row.Padding = new Thickness(18, 10, 18, 10);
            Clickable(row, () => window.NavigateTo(TweakPage.Name(c)));
            AddRow(_areas, row);
        }
    }

    private static void AddRow(StackPanel panel, Border row)
    {
        if (panel.Children.Count > 0) row.BorderThickness = new Thickness(0, 1, 0, 0);
        panel.Children.Add(row);
    }

    private static void Clickable(Border row, Action click)
    {
        row.Background = Brushes.Transparent;
        row.Cursor = Cursors.Hand;
        row.MouseEnter += (_, _) => row.Background = Theme.GroupHover;
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) => click();
    }

    private static StackPanel Facts(params (string Label, string Value)[] facts)
    {
        var panel = new StackPanel();
        foreach (var (label, value) in facts)
        {
            var row = new Border
            {
                BorderBrush = Theme.Hairline,
                Padding = new Thickness(18, 10, 18, 10),
                Child = Ui.Stack(Ui.Txt(label, 12, Theme.Dim), Ui.Txt(value, 13.5, Theme.Fg, null, new Thickness(0, 2, 0, 0))),
            };
            AddRow(panel, row);
        }
        return panel;
    }

    /// <summary>A bento tile: a heading and its rows on one rounded surface.</summary>
    private static Border Tile(string heading, UIElement body) => new()
    {
        Background = Theme.Group,
        CornerRadius = new CornerRadius(8),
        Margin = new Thickness(6),
        Child = Ui.Stack(
            new TextBlock { Text = heading, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg, Margin = new Thickness(18, 16, 18, 4) },
            body),
    };

    /// <summary>
    /// Wide: timer and setup side by side, health check beside tweaks by area and this PC, the tips
    /// as a two-by-two block. Narrow: everything in one column, in the same order as before.
    /// </summary>
    private void Arrange(bool wide)
    {
        _wide = wide;
        void Place(FrameworkElement tile, int row, int col, int colSpan = 1, int rowSpan = 1)
        {
            Grid.SetRow(tile, row);
            Grid.SetColumn(tile, col);
            Grid.SetColumnSpan(tile, colSpan);
            Grid.SetRowSpan(tile, rowSpan);
        }
        if (wide)
        {
            Place(_restart, 0, 0, 2);
            Place(_scope, 1, 0);
            Place(_setupTile, 1, 1);
            Place(_healthTile, 2, 0, 1, 2);
            Place(_areasTile, 2, 1);
            Place(_pcTile, 3, 1);
            Place(_winsTile, 4, 0, 2);
        }
        else
        {
            Place(_restart, 0, 0, 2);
            Place(_scope, 1, 0, 2);
            Place(_healthTile, 2, 0, 2);
            Place(_setupTile, 3, 0, 2);
            Place(_areasTile, 4, 0, 2);
            Place(_pcTile, 5, 0, 2);
            Place(_winsTile, 6, 0, 2);
        }
        // Tiles in the right column fill their cell, so the two columns end level.
        _setupTile.VerticalAlignment = _areasTile.VerticalAlignment = _pcTile.VerticalAlignment = VerticalAlignment.Stretch;

        _winsGrid.Children.Clear();
        _winsGrid.ColumnDefinitions.Clear();
        _winsGrid.RowDefinitions.Clear();
        int columns = wide ? 2 : 1;
        for (int c = 0; c < columns; c++) _winsGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < _wins.Length; i++)
        {
            int row = i / columns, col = i % columns;
            if (col == 0) _winsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tip = _wins[i];
            tip.BorderThickness = new Thickness(col == 1 ? 1 : 0, row > 0 || !wide ? (i == 0 ? 0 : 1) : 0, 0, 0);
            Grid.SetRow(tip, row);
            Grid.SetColumn(tip, col);
            _winsGrid.Children.Add(tip);
        }
    }

    // ---------------------------------------------------------------- health check

    private async Task UpdateHealth()
    {
        if (_checking)
        {
            _again = true;
            return;
        }
        _checking = true;
        try
        {
            var displays = await Task.Run(SystemInfo.Displays);
            var scheme = await Task.Run(() => Power.SchemeName(Power.ActiveScheme()) ?? "Unknown");
            bool hvci = await Task.Run(() => Reg.Get(Reg.Machine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled") is int v && v == 1);

            _health.Children.Clear();
            foreach (var d in displays)
            {
                if (d.Hz >= d.MaxHz)
                    Check(true, $"{d.Name} runs at {d.Hz} Hz", $"The highest refresh rate it offers at {d.Width} × {d.Height}.");
                else
                    Check(false, $"{d.Name} runs at {d.Hz} Hz but can do {d.MaxHz} Hz",
                        "Windows is running this screen slower than it can go. This is the biggest free upgrade on this page.",
                        $"Switch to {d.MaxHz} Hz", () => SwitchRefresh(d));
            }
            TweakCheck("power.plan", "Power plan: " + scheme, "The CPU stays at full speed.", "This plan slows the CPU down between frames.", "Use Laggy Ultimate");
            TweakCheck("gaming.hags", "Hardware-accelerated GPU scheduling", "On.", "Off, so the processor schedules the graphics card's work.", "Turn on");
            TweakCheck("gaming.dvr", "Background game recording", "Off.", "On: Game Bar records every game in the background.", "Turn off");
            TweakCheck("input.mouse", "Mouse acceleration", "Off: one-to-one aim.", "On: the pointer speeds up with fast movements, which breaks muscle memory.", "Turn off");
            TweakCheck("gaming.gamemode", "Game Mode", "On.", "Off: Windows Update can install while you play.", "Turn on");
            if (hvci && Hub.Find("gaming.vbs") is { IsOn: false })
                Check(null, "Memory Integrity is on", "It costs some FPS in certain games. It is a security trade-off; read about it in Gaming & GPU first.",
                    "Open Gaming & GPU", () => { window.NavigateTo(TweakPage.Name(Category.Gaming)); return Task.CompletedTask; });
        }
        finally { _checking = false; }
        if (_again)
        {
            _again = false;
            await UpdateHealth();
        }
    }

    private void TweakCheck(string id, string title, string good, string bad, string fix)
    {
        var vm = Hub.Find(id);
        if (vm == null || vm.Reason != null) return;
        if (vm.IsOn) Check(true, title, good);
        else Check(false, title, bad, fix, async () => await Hub.Toggle(vm, true));
    }

    /// <param name="ok">true: fine, false: worth fixing, null: worth knowing.</param>
    private void Check(bool? ok, string title, string detail, string? fix = null, Func<Task>? action = null)
    {
        var glyph = ok == true ? "" : ok == false ? "" : "";
        var brush = ok == true ? Theme.Good : ok == false ? Theme.Caution : Theme.Sub;
        UIElement? button = fix != null && action != null ? Ui.AsyncBtn(fix, action, ok == false ? "BtnPrimary" : "Btn") : null;
        var row = Ui.Row(title, detail, button);
        var icon = Ui.Icon(glyph, 16, brush);
        icon.Margin = new Thickness(0, 0, 18, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 18, 0);
        ((Grid)row.Child).Children.Add(icon);
        AddRow(_health, row);
    }

    private async Task SwitchRefresh(DisplayInfo d)
    {
        if (TweakEngine.ReadOnly) return;
        if (!SystemInfo.SetRefresh(d.Device, d.MaxHz))
        {
            Dialog.Info("Windows refused this refresh rate", "Set it in Settings > System > Display > Advanced display instead.");
            return;
        }
        Log.Write($"{d.Device}: refresh rate {d.Hz} -> {d.MaxHz} Hz");
        if (!Dialog.KeepChanges($"The screen now runs at {d.MaxHz} Hz. Does everything look right?", 15))
        {
            SystemInfo.SetRefresh(d.Device, d.Hz);
            Log.Write($"{d.Device}: refresh rate back to {d.Hz} Hz");
        }
        await UpdateHealth();
    }
}
