using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Laggy;

/// <summary>Live helpers: the 0.5 ms timer, the standby memory cleaner and starting with Windows.</summary>
public sealed class BoosterPage : PageBase
{
    private TextBlock _timerNow = null!, _free = null!, _standby = null!, _cleaned = null!;
    private ToggleButton _hold = null!, _startup = null!;
    private Border _startupRow = null!;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private static AppSettings S => AppSettings.Current;

    public override string Title => "Game Booster";
    public override string Subtitle => "Helpers that run live. They keep working while Laggy is open or in the tray.";

    protected override FrameworkElement Build()
    {
        _tick.Tick += (_, _) => Update();
        var root = new StackPanel();

        // Timer
        root.Children.Add(Ui.Heading("System timer", first: true));
        _timerNow = Ui.Display("", 15, FontWeights.Normal, Theme.Sub);
        _hold = Ui.Switch(S.HoldTimer, on =>
        {
            S.HoldTimer = on;
            S.Save();
            Booster.Apply();
            Update();
        });
        root.Children.Add(Ui.Group(
            Ui.Row("Hold the fastest timer (0.5 ms)",
                "Windows normally wakes up every 15.6 ms. With 0.5 ms, pauses in games, frame pacing and input polling end on time instead of up to 15 ms late.",
                Ui.LabeledSwitch(_hold), ""),
            Ui.Row("Timer right now", null, _timerNow, "")));
        root.Children.Add(Ui.Note("Windows 10 (version 2004 and later) and 11 give each program the timer it asks for, and most games ask for 1 ms themselves. On Windows 11, also turn on \"Global timer resolution\" in Input & Latency so every program gets 0.5 ms."));

        // FPS counter
        root.Children.Add(Ui.Heading("FPS counter"));
        var fps = Ui.Switch(S.FpsOverlay, on =>
        {
            S.FpsOverlay = on;
            S.Save();
            FpsOverlay.Apply();
        });
        fps.IsEnabled = !TweakEngine.ReadOnly;
        root.Children.Add(Ui.Group(
            Ui.Row("Show FPS in the top-right corner",
                "While Laggy runs, a small counter shows the game's frames per second, the time per frame and the 1% low (the slowest frames: a low number means stutter). It is measured by Windows' own event tracing, like PresentMon: nothing is injected into the game. DirectX games only; hidden in exclusive fullscreen. Needs administrator rights.",
                Ui.LabeledSwitch(fps), "")));

        // Memory
        root.Children.Add(Ui.Heading("Memory"));
        _free = Ui.Display("", 22);
        _standby = Ui.Display("", 22);
        _cleaned = Ui.Txt("", 12.5, Theme.Dim, null, new Thickness(0, 4, 0, 0));
        var auto = Ui.Switch(S.AutoClean, on =>
        {
            S.AutoClean = on;
            S.Save();
            Booster.Apply();
        });
        var threshold = Ui.Segmented(new[] { ("512 MB", 512), ("1 GB", 1024), ("2 GB", 2048), ("4 GB", 4096) }, S.CleanBelowMb, mb =>
        {
            S.CleanBelowMb = mb;
            S.Save();
        });
        var stats = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        stats.ColumnDefinitions.Add(new ColumnDefinition());
        var freeCol = Ui.Stack(_free, Ui.Txt("Free", 12.5, Theme.Sub));
        var standbyCol = Ui.Stack(_standby, Ui.Txt("Standby (cache)", 12.5, Theme.Sub));
        var clean = Ui.AsyncBtn("Empty standby now", async () =>
        {
            bool ok = await Task.Run(() => Booster.Clean("manual"));
            if (!ok) Dialog.Info("Standby memory wasn't emptied", "This needs Laggy to run as administrator.");
            Update();
        });
        clean.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(standbyCol, 1);
        Grid.SetColumn(clean, 2);
        stats.Children.Add(freeCol);
        stats.Children.Add(standbyCol);
        stats.Children.Add(clean);
        var statsRow = new Border { BorderBrush = Theme.Hairline, Padding = new Thickness(18, 16, 18, 14), Child = Ui.Stack(stats, _cleaned) };

        root.Children.Add(Ui.Group(
            Ui.Row("Empty standby memory automatically",
                "Windows keeps recently used files in memory as standby cache. Some games stutter when Windows has to empty it in the middle of a match; Laggy empties it before that, and each time one of your games starts.",
                Ui.LabeledSwitch(auto), ""),
            Ui.Row("Empty it when free memory drops below", null, threshold),
            statsRow));

        // Background
        root.Children.Add(Ui.Heading("Running in the background"));
        _startup = Ui.StartupSwitch();
        _startupRow = Ui.Row("Start with Windows, in the tray",
            "Laggy starts hidden when you sign in, so the helpers above are always on, without an administrator prompt each time.",
            Ui.LabeledSwitch(_startup), "");
        root.Children.Add(Ui.Group(
            _startupRow,
            Ui.Row("Per-game boosts", "High priority, the fast graphics card, real fullscreen and fewer antivirus scans for each game are in My Games. Windows applies those by itself, even with Laggy closed.", null, "")));

        if (TweakEngine.ReadOnly)
        {
            _hold.IsEnabled = auto.IsEnabled = false;
            clean.IsEnabled = false;
        }
        return root;
    }

    public override void Shown()
    {
        Update();
        _tick.Start();
        Ui.RefreshStartupSwitch(_startup);
    }

    public override void Hidden() => _tick.Stop();

    private void Update()
    {
        var t = TimerResolution.Query();
        _timerNow.Text = $"{t.Current:0.###} ms";
        var m = MemoryCleaner.Query();
        _free.Text = m is { } a ? Ui.Size(a.Free) : "–";
        _standby.Text = m is { } b ? Ui.Size(b.Standby) : "–";
        _cleaned.Text = m == null ? "Memory details need administrator rights." :
            Booster.CleanCount == 0 ? "Not emptied yet this session." :
            $"Emptied {Booster.CleanCount} time{(Booster.CleanCount == 1 ? "" : "s")} this session, last at {Booster.LastClean:HH:mm:ss}.";
    }
}
