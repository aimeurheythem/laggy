using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Laggy;

/// <summary>
/// Two pages from one set of tiles. Home (shown above the community feed, see <see cref="CommunityPage"/>): the eFootball
/// card, memory Boost, the live timer measurement, startup apps, storage, the health check and tweaks by area. About:
/// this PC's details, protection, the one-click setups, processes and the bigger wins outside Windows.
/// </summary>
public sealed class DashboardPage(MainWindow window, bool about = false) : PageBase
{
    private readonly bool _about = about;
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

    public override string Title => _about ? "About" : "Home";
    public override string Subtitle => _about
        ? "This PC, its protection, the one-click setups and what's using memory."
        : "What Windows is doing to your input right now, and what to fix first.";

    protected override FrameworkElement Build()
    {
        Hub.Changed += () =>
        {
            if (_about)
            {
                UpdateSetup();
                return;
            }
            UpdateAreas();
            UpdateRestart();
            _ = UpdateHealth();
        };

        if (!_about)
        {
            _scope = Scope();
            _scope.Margin = new Thickness(6);
            _restart = RestartBar();
            _launchTile = new LaunchCard();
            GameLaunch.Changed += _launchTile.Update;
        }

        _health = new StackPanel();
        _healthTile = Tile("Health check", _health);
        _setup = new StackPanel();
        _setupTile = Tile("Setup", _setup);
        _areas = new StackPanel();
        _areasTile = Tile("Tweaks by area", _areas);
        if (_about) _pcTile = Tile("This PC", Facts(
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

        BuildPcManager();

        if (!_about)
        {
            // Home places these cards itself, in the columns beside the community feed.
            foreach (var card in HomeCards) card.Margin = new Thickness(0, 0, 0, 14);
            return new Border();
        }

        _bento = new Grid { Margin = new Thickness(-6) };
        _bento.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        _bento.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        for (int i = 0; i < 10; i++) _bento.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _pcRow1 = new Grid();
        _pcRow2 = new Grid();
        foreach (var t in new[] { _pcTile, _protectTile }) _pcRow1.Children.Add(t);
        foreach (var t in new[] { _setupTile, _procTile }) _pcRow2.Children.Add(t);
        foreach (var tile in new FrameworkElement[] { _pcRow1, _pcRow2, _winsTile }) _bento.Children.Add(tile);
        Arrange(wide: true);
        // Two columns when there's room; one column on a narrow window.
        _bento.SizeChanged += (_, e) =>
        {
            bool wide = e.NewSize.Width >= 860;
            if (wide != _wide) Arrange(wide);
        };
        return _bento;
    }

    /// <summary>Home's cards, in order: Boost and play, the restart bar, RAM boost, the timer, startup, storage, health check, tweaks by area.</summary>
    public FrameworkElement[] HomeCards => [_launchTile, _restart, _boostTile, _scope, _startupTile, _storageTile, _healthTile, _areasTile];

    public override void Shown()
    {
        if (_about)
        {
            UpdateSetup();
            _ = UpdateProtection();
        }
        else
        {
            _launchTile.Update();
            UpdateAreas();
            UpdateRestart();
            _hold.IsChecked = S.HoldTimer;
            _ = UpdateHealth();
            _ = UpdateStorage();
            _ = UpdateStartup();
        }
        UpdateLive();
        _live.Start();
    }

    public override void Hidden() => _live.Stop();

    // ---------------------------------------------------------------- PC Manager style tiles

    private Grid _pcRow1 = null!, _pcRow2 = null!;
    private TextBlock _diskTitle = null!, _tempLabel = null!;
    private string _drive = SystemDrive;
    private Border _boostTile = null!, _storageTile = null!, _protectTile = null!, _startupTile = null!, _procTile = null!;
    private RingGauge _ring = null!;
    private TextBlock _boostResult = null!, _diskText = null!, _tempText = null!, _startupText = null!, _memoryText = null!;
    private ColumnDefinition _diskUsed = null!, _diskFree = null!;
    private StackPanel _protect = null!, _startupList = null!, _procList = null!;
    private readonly ProcessMonitor _procMonitor = new();
    private readonly System.Windows.Threading.DispatcherTimer _live = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _sampling;

    private static string Amount(long bytes) => bytes > 0 ? Ui.Size(bytes) : "0 MB";

    private static string Age(DateTime when)
    {
        int days = (int)(DateTime.Today - when.Date).TotalDays;
        return days <= 0 ? "Today" : days == 1 ? "Yesterday" : $"{days} days ago";
    }

    private static Border Padded(UIElement child) => new() { Padding = new Thickness(18, 6, 18, 16), Child = child };

    private void BuildPcManager()
    {
        _live.Tick += (_, _) => UpdateLive();

        // Boost: memory ring and one button.
        _ring = new RingGauge { Caption = "memory used", Margin = new Thickness(0, 0, 22, 0), VerticalAlignment = VerticalAlignment.Center };
        _memoryText = Ui.Txt("", 12.5, Theme.Dim, null, new Thickness(0, 4, 0, 0));
        _boostResult = Ui.Txt("", 12.5, Theme.Good, null, new Thickness(0, 8, 0, 0));
        _boostResult.Visibility = Visibility.Collapsed;
        var boost = Ui.AsyncBtn("Boost", Boost, "BtnPrimary");
        boost.Margin = new Thickness(0, 12, 0, 0);
        boost.HorizontalAlignment = HorizontalAlignment.Left;
        boost.MinWidth = 110;
        var smart = Ui.Switch(S.SmartBoost, on =>
        {
            S.SmartBoost = on;
            S.Save();
            Booster.Apply();
        });
        var smartLabel = Ui.Txt("Smart boost", 13, Theme.Sub, null, new Thickness(0, 0, 12, 0));
        smartLabel.VerticalAlignment = VerticalAlignment.Center;
        var smartRow = Ui.Line(smartLabel, smart);
        smartRow.Margin = new Thickness(0, 12, 0, 0);
        smartRow.ToolTip = "Boosts by itself when memory stays above 90%, and deletes temporary files once an hour when they pass 1 GB. Never while one of your games runs.";
        if (TweakEngine.ReadOnly) boost.IsEnabled = smart.IsEnabled = false;
        var boostText = Ui.Stack(
            Ui.Sub("Frees memory that background programs aren't using and deletes old temporary files.", new Thickness(0)),
            _memoryText, boost, _boostResult, smartRow);
        var boostBody = new Grid();
        boostBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        boostBody.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(boostText, 1);
        boostBody.Children.Add(_ring);
        boostBody.Children.Add(boostText);
        _boostTile = Tile("Boost", Padded(boostBody));

        // Storage: system drive and temporary files.
        _diskText = Ui.Txt("", 12.5, Theme.Sub, null, new Thickness(0, 2, 0, 0));
        var bar = new Grid { Height = 6, Margin = new Thickness(0, 8, 0, 14) };
        _diskUsed = new ColumnDefinition { Width = new GridLength(0.001, GridUnitType.Star) };
        _diskFree = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        bar.ColumnDefinitions.Add(_diskUsed);
        bar.ColumnDefinitions.Add(_diskFree);
        var track = new Border { Background = Theme.Control, CornerRadius = new CornerRadius(3) };
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        bar.Children.Add(new Border { Background = Theme.Accent, CornerRadius = new CornerRadius(3) });
        _tempText = new TextBlock { FontFamily = Theme.Display, FontSize = 14, Foreground = Theme.Fg, Text = "…" };
        var deep = Ui.Btn("Deep cleanup", () => window.NavigateTo("Cleanup"));
        deep.Margin = new Thickness(0, 14, 8, 0);
        var large = Ui.Btn("Large files", () =>
        {
            window.NavigateTo("Cleanup");
            if (window.CurrentPage is CleanupPage cleanup)
                Application.Current.Dispatcher.BeginInvoke(cleanup.ShowLargeFiles, System.Windows.Threading.DispatcherPriority.Loaded);
        });
        large.Margin = new Thickness(0, 14, 0, 0);
        _diskTitle = Ui.Title("");
        _tempLabel = Ui.Txt("Temporary files", 13.5);
        // A drive picker at the top right when the PC has more than one disk.
        var drives = Cleanup.FixedDrives().ToList();
        UIElement? picker = drives.Count > 1
            ? Ui.Segmented(drives.Select(d => (d.TrimEnd('\\'), d)), _drive, d =>
            {
                _drive = d;
                _ = UpdateStorage();
            })
            : null;
        _storageTile = Tile("Storage", Padded(Ui.Stack(
            _diskTitle, _diskText, bar,
            Ui.TwoCol(_tempLabel, _tempText),
            Ui.Line(deep, large))), picker);

        // Protection
        _protect = new StackPanel();
        _protect.Children.Add(Ui.Sub("Checking…", new Thickness(18, 0, 18, 16)));
        _protectTile = Tile("Protection", _protect);

        // Startup apps
        _startupText = Ui.Sub("", new Thickness(0));
        _startupList = new StackPanel();
        var manageStartup = Ui.Btn("Manage", () => window.NavigateTo("Startup Apps"), "BtnSubtle");
        _startupTile = Tile("Startup apps", Ui.Stack(Padded(Ui.TwoCol(_startupText, manageStartup)), _startupList));
        _startupTile.Padding = new Thickness(0, 0, 0, 6);

        // Processes
        _procList = new StackPanel();
        var manageProcesses = Ui.Btn("Manage", () => window.NavigateTo("Processes"), "BtnSubtle");
        _procTile = Tile("Processes", Ui.Stack(Padded(Ui.TwoCol(Ui.Sub("Using the most memory now", new Thickness(0)), manageProcesses)), _procList));
        _procTile.Padding = new Thickness(0, 0, 0, 6);

    }

    private static string SystemDrive => Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";

    /// <summary>Tiles side by side with the given widths, or stacked on a narrow window.</summary>
    private static void ArrangeRow(Grid row, Border[] tiles, double[] widths, bool wide)
    {
        row.ColumnDefinitions.Clear();
        row.RowDefinitions.Clear();
        for (int i = 0; i < tiles.Length; i++)
        {
            if (wide) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[i], GridUnitType.Star) });
            else row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(tiles[i], wide ? i : 0);
            Grid.SetRow(tiles[i], wide ? 0 : i);
        }
    }

    private void UpdateLive()
    {
        if (_about)
        {
            _ = UpdateProcesses();
            return;
        }
        var (load, total, available) = SystemInfo.Memory();
        _ring.Value = load;
        _memoryText.Text = $"{Ui.Size(total - available)} of {Ui.Size(total)} in use";
    }

    private async Task Boost()
    {
        if (TweakEngine.ReadOnly) return;
        var result = await PcHealth.BoostAsync();
        _boostResult.Text = $"Freed {Amount(result.MemoryFreed)} of memory and {Amount(result.TempFreed)} of temporary files.";
        _boostResult.Visibility = Visibility.Visible;
        UpdateLive();
        await UpdateStorage();
    }

    private async Task UpdateStorage()
    {
        try
        {
            var drive = new DriveInfo(_drive);
            var letter = drive.Name.TrimEnd('\\');
            _diskTitle.Text = $"{(string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local disk" : drive.VolumeLabel)} ({letter})";
            // Temporary files live on the Windows drive whichever disk is shown.
            _tempLabel.Text = _drive.Equals(SystemDrive, StringComparison.OrdinalIgnoreCase)
                ? "Temporary files" : $"Temporary files on {SystemDrive.TrimEnd('\\')}";
            long used = drive.TotalSize - drive.AvailableFreeSpace;
            _diskText.Text = $"{Ui.Size(used)} used of {Ui.Size(drive.TotalSize)}, {Ui.Size(drive.AvailableFreeSpace)} free";
            double p = drive.TotalSize > 0 ? used * 100.0 / drive.TotalSize : 0;
            _diskUsed.Width = new GridLength(Math.Max(p, 0.001), GridUnitType.Star);
            _diskFree.Width = new GridLength(Math.Max(100 - p, 0.001), GridUnitType.Star);
        }
        catch { _diskText.Text = ""; }
        long temp = await Task.Run(Cleanup.TempSize);
        _tempText.Text = Amount(temp);
    }

    private async Task UpdateProtection()
    {
        var p = await PcHealth.ProtectionAsync();
        _protect.Children.Clear();
        void Row(bool ok, string title, string value, string? fix = null, Func<Task>? action = null)
        {
            var icon = Ui.Icon(ok ? "\uE73E" : "\uE7BA", 14, ok ? Theme.Good : Theme.Caution);
            icon.Margin = new Thickness(0, 0, 12, 0);
            var v = Ui.Txt(value, 12.5, Theme.Sub);
            v.VerticalAlignment = VerticalAlignment.Center;
            var right = Ui.Line(v);
            if (fix != null && action != null && !TweakEngine.ReadOnly)
            {
                var b = Ui.AsyncBtn(fix, action, "BtnSubtle");
                b.Padding = new Thickness(10, 3, 10, 4);
                b.MinHeight = 26;
                b.FontSize = 12.5;
                right.Children.Add(b);
            }
            var line = Ui.TwoCol(Ui.Line(icon, Ui.Txt(title, 13.5)), right);
            _protect.Children.Add(new Border
            {
                BorderBrush = Theme.Hairline,
                BorderThickness = new Thickness(0, _protect.Children.Count == 0 ? 0 : 1, 0, 0),
                Padding = new Thickness(18, 9, 14, 9),
                Child = line,
            });
        }

        Row(p.AntivirusOn, "Antivirus", p.AntivirusOn ? "On" : "Off",
            p.AntivirusOn ? null : "Open", () => { PcHealth.Open("windowsdefender:"); return Task.CompletedTask; });
        Row(p.FirewallOn, "Firewall", p.FirewallOn ? "On" : "Off",
            p.FirewallOn ? null : "Open", () => { PcHealth.Open("windowsdefender://network"); return Task.CompletedTask; });
        bool updateOk = p.LastUpdate is { } u && DateTime.Now - u < TimeSpan.FromDays(35);
        Row(updateOk, "Updates", p.LastUpdate is { } lu ? Age(lu) : "Unknown",
            updateOk ? null : "Check", () => { PcHealth.Open("ms-settings:windowsupdate"); return Task.CompletedTask; });
        bool pointOk = p.LastRestorePoint is { } rp && DateTime.Now - rp < TimeSpan.FromDays(7);
        Row(pointOk, "Restore point", p.LastRestorePoint is { } r ? Age(r) : "None", pointOk ? null : "Create", async () =>
        {
            Hub.ShowBanner("Creating a Windows restore point. This takes about 30 seconds.");
            await RestorePoint.CreateAsync("Laggy restore point");
            Hub.ShowBanner(null);
            await PcHealth.ProtectionAsync(fresh: true);
            await UpdateProtection();
        });
    }

    private async Task UpdateStartup()
    {
        var apps = await Task.Run(() =>
        {
            var list = StartupApps.Load();
            var memory = StartupApps.MemoryByPath();
            foreach (var a in list)
            {
                a.MemoryNow = a.ExePath != null ? memory.GetValueOrDefault(a.ExePath) : 0;
                a.Icon = NativeFiles.Icon(a.ExePath);
            }
            return list;
        });
        int on = apps.Count(a => a.Enabled);
        _startupText.Text = apps.Count == 0 ? "Nothing starts with Windows" : $"{on} of {apps.Count} apps start with Windows";
        _startupList.Children.Clear();
        foreach (var app in apps.OrderByDescending(a => a.Enabled).ThenByDescending(a => a.MemoryNow).Take(4))
        {
            var icon = new Image { Source = app.Icon, Width = 20, Height = 20, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var name = Ui.Txt(app.Name, 13.5);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.TextWrapping = TextWrapping.NoWrap;
            var toggle = new ToggleButton { Style = Ui.S("Switch"), IsChecked = app.Enabled, IsEnabled = !TweakEngine.ReadOnly };
            toggle.Click += async (_, _) =>
            {
                bool want = toggle.IsChecked == true;
                toggle.IsEnabled = false;
                try { await Task.Run(() => StartupApps.SetEnabled(app, want)); } catch { }
                toggle.IsChecked = app.Enabled;
                toggle.IsEnabled = true;
                _ = UpdateStartup();
            };
            var memory = Ui.Txt(app.MemoryNow > 0 ? Ui.Size(app.MemoryNow) : "", 12.5, Theme.Dim, null, new Thickness(0, 0, 14, 0));
            memory.VerticalAlignment = VerticalAlignment.Center;
            _startupList.Children.Add(new Border
            {
                BorderBrush = Theme.Hairline,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(18, 8, 18, 8),
                Child = Ui.TwoCol(Ui.Line(icon, name), Ui.Line(memory, toggle)),
            });
        }
    }

    private async Task UpdateProcesses()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var top = await Task.Run(() => _procMonitor.Take().OrderByDescending(s => s.Memory).Take(4).ToList());
            _procList.Children.Clear();
            foreach (var s in top)
            {
                var name = Ui.Txt(s.Name + (s.Pids.Count > 1 ? $"  ({s.Pids.Count})" : ""), 13.5);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                name.TextWrapping = TextWrapping.NoWrap;
                var size = new TextBlock { Text = Ui.Size(s.Memory), FontFamily = Theme.Display, FontSize = 13.5, Foreground = Theme.Fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                var end = Ui.AsyncBtn("End task", async () =>
                {
                    if (!Dialog.Ask($"End {s.Name}?", (s.Pids.Count > 1 ? $"All {s.Pids.Count} of its processes close. " : "") + "Anything not saved in it is lost.", "End task", danger: true)) return;
                    int failed = await Task.Run(() => ProcessMonitor.End(s.Pids));
                    Log.Write($"Ended {s.Name} from the dashboard" + (failed > 0 ? $", {failed} refused" : ""));
                    UpdateLive();
                }, "BtnSubtle");
                end.Padding = new Thickness(10, 3, 10, 4);
                end.MinHeight = 26;
                end.FontSize = 12.5;
                end.IsEnabled = s.Protected == null && !TweakEngine.ReadOnly;
                if (s.Protected != null) end.ToolTip = s.Protected;
                _procList.Children.Add(new Border
                {
                    BorderBrush = Theme.Hairline,
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(18, 6, 14, 6),
                    Child = Ui.TwoCol(name, Ui.Line(size, end)),
                });
            }
        }
        finally { _sampling = false; }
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
        head.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        head.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        head.Children.Add(text);
        head.Children.Add(reading);
        // Beside the text on a wide card; under it in Home's side column.
        void Fit(double width)
        {
            bool tight = width < 440;
            Grid.SetColumn(reading, tight ? 0 : 1);
            Grid.SetRow(reading, tight ? 1 : 0);
            reading.Margin = new Thickness(0, tight ? 14 : 0, 0, 0);
            _reading.TextAlignment = _verdict.TextAlignment = tight ? TextAlignment.Left : TextAlignment.Right;
        }
        Fit(1000);
        head.SizeChanged += (_, e) => { if (e.WidthChanged) Fit(e.NewSize.Width); };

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

    /// <summary>The eFootball launch card at the top of the page.</summary>
    private LaunchCard _launchTile = null!;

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
            var meter = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0) }; // slim enough for Home's side column
            foreach (var v in pool)
                meter.Children.Add(new Border { Width = 4, Height = 14, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 0, 2, 0), Background = v.IsOn ? Theme.Accent : new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A)) });
            var right = Ui.Line(meter, new TextBlock { Text = $"{on} of {pool.Count}", FontFamily = Theme.Display, FontSize = 14, Foreground = Theme.Sub, Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center },
                Ui.Icon("", 12, Theme.Dim));
            ((TextBlock)right.Children[^1]).Margin = new Thickness(10, 0, 0, 0);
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
    /// <param name="right">An optional control at the top right of the tile, beside the heading.</param>
    private static Border Tile(string heading, UIElement body, UIElement? right = null)
    {
        var title = new TextBlock { Text = heading, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fg, VerticalAlignment = VerticalAlignment.Center };
        FrameworkElement header = title;
        if (right != null)
        {
            title.Margin = new Thickness(0, 0, 12, 0);
            header = Ui.TwoCol(title, right);
        }
        header.Margin = new Thickness(18, right == null ? 16 : 12, right == null ? 18 : 14, 4);
        return new Border
        {
            Background = Theme.Group,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(6),
            Child = Ui.Stack(header, body),
        };
    }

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
        // The rows span the whole width; inside them the tiles sit side by side or stack.
        Place(_pcRow1, 0, 0, 2);
        Place(_pcRow2, 1, 0, 2);
        Place(_winsTile, 2, 0, 2);
        ArrangeRow(_pcRow1, [_pcTile, _protectTile], [1, 1], wide);
        ArrangeRow(_pcRow2, [_setupTile, _procTile], [1, 1], wide);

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
