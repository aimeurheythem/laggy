using System.ComponentModel;
using System.Security.Principal;
using System.Text;
using System.Windows;

namespace Laggy;

public partial class App : Application
{
    private Mutex? _mutex;
    private EventWaitHandle? _showSignal;
    private Tray? _tray;
    private MainWindow? _main;
    private bool _exiting;

    public static bool SelfTest { get; private set; }
    private static readonly List<string> SelfTestErrors = [];

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Write("Unhandled: " + ex.Exception);
            ex.Handled = true;
            if (SelfTest) SelfTestErrors.Add(ex.Exception.ToString());
            else Dialog.Info("Something went wrong", ex.Exception.Message);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log.Write("Fatal: " + ex.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            Log.Write("Task: " + ex.Exception);
            ex.SetObserved();
        };

        int st = Array.IndexOf(e.Args, "--selftest");
        if (st >= 0)
        {
            SelfTest = true;
            TweakEngine.ReadOnly = true;
            // Optional arguments: which pages, like 0-3, and which tabs of the Network page, like 1-4. Parts can run side by side, each with its own result file and LAGGY_DATA_DIR.
            (int From, int To) Part(int at) => at < e.Args.Length && e.Args[at].Split('-') is [var a, var b] && int.TryParse(a, out int from) && int.TryParse(b, out int to) ? (from, to) : (0, int.MaxValue);
            _ = RunSelfTest(st + 1 < e.Args.Length ? e.Args[st + 1] : Path.Combine(Path.GetTempPath(), "laggy-selftest.txt"), Part(st + 2), Part(st + 3));
            return;
        }

        // Read-only leftover scan of one app, for checking the scanner: --scantest <output file> <part of the app's name>
        int sc = Array.IndexOf(e.Args, "--scantest");
        if (sc >= 0 && sc + 2 < e.Args.Length)
        {
            SelfTest = true;
            TweakEngine.ReadOnly = true;
            _ = RunScanTest(e.Args[sc + 1], e.Args[sc + 2]);
            return;
        }

        // Network diagnostics without the window, read-only, for checking the measurements: --nettest <output file> [quick|full]
        int nt = Array.IndexOf(e.Args, "--nettest");
        if (nt >= 0 && nt + 1 < e.Args.Length)
        {
            SelfTest = true;
            TweakEngine.ReadOnly = true;
            var what = nt + 2 < e.Args.Length ? e.Args[nt + 2] : "quick";
            _ = Net.NetTest.RunAsync(e.Args[nt + 1], what).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(Shutdown)));
            return;
        }

        // Started by Laggy itself, without administrator rights, to load the dock plugin into Explorer: --dock-load <plugin dll>
        int dl = Array.IndexOf(e.Args, "--dock-load");
        if (dl >= 0 && dl + 1 < e.Args.Length)
        {
            Shutdown(Dock.LoadInto(e.Args[dl + 1]));
            return;
        }

        // Loads the dock exactly as the running app does, for checking it. Exit code 0 when the taskbar has the plugin.
        if (e.Args.Contains("--docktest"))
        {
            Dock.EnsureLoaded();
            Shutdown(Dock.IsLoaded ? 0 : 1);
            return;
        }

        // Started by the setup program before it removes Laggy (after closing the running copy), with no window:
        // --undo-all puts back every Windows change Laggy made, --undo-guard only what a cut-off Game Mode session left.
        // Exit code 0 when everything was put back.
        bool undoAll = e.Args.Contains("--undo-all");
        if (undoAll || e.Args.Contains("--undo-guard"))
        {
            _ = UndoBeforeUninstall(undoAll);
            return;
        }

        _mutex = new Mutex(true, $@"Global\{Edition.AppId}.Instance", out bool first);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Global\{Edition.AppId}.Show");
        if (!first)
        {
            _showSignal.Set(); // bring the running copy to the front
            Shutdown();
            return;
        }
        new Thread(() =>
        {
            try
            {
                while (_showSignal.WaitOne()) Dispatcher.BeginInvoke(new Action(ShowMain));
            }
            catch { }
        }) { IsBackground = true }.Start();

        TweakEngine.ReadOnly = !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        Log.Write(Edition.DisplayName + " started" + (TweakEngine.ReadOnly ? " (not administrator: read-only)" : ""));
        if (!TweakEngine.ReadOnly && !Edition.Dev) Task.Run(StartupTask.MigrateFromZeroLag);
        Booster.Apply();
        Dock.Apply();
        _tray = new Tray(ShowMain, ExitApp);
        Net.NetServices.Guard.Notify += Tray.Notify;
        _ = Task.Run(Net.NetServices.Guard.StartAsync); // leftover check runs PowerShell: keep it off the UI thread
        Net.NetServices.Live.MatchEnded += id => Dispatcher.InvokeAsync(() => ServerLockSync.AfterMatch(id));
        // Home shows the match that just ended. With the window in the tray, ShowMain reads it instead.
        Net.NetServices.Live.MatchEnded += _ => Dispatcher.InvokeAsync(() => { if (_main?.IsVisible == true) Library.Reload(); });
        Net.NetServices.Live.Apply();
        GameLaunch.Resume();
        ServerLockSync.RefreshStale(Dispatcher);
        Net.NetServices.Hourly.Apply();
        FpsOverlay.Apply();
        // Installed games go into My Games by themselves (list only; their boosts stay off until turned on).
        // The disk scan runs in the background; the settings change happens on the UI thread, like every other edit.
        Task.Run(GameScanner.Scan).ContinueWith(t =>
        {
            try
            {
                if (GameScanner.AddNew(t.Result).Count == 0) return;
                Booster.Apply();
                Library.Reload();
            }
            catch (Exception ex) { Log.Write("Game scan: " + ex.Message); }
        }, TaskScheduler.FromCurrentSynchronizationContext());
        if (!e.Args.Contains("--tray")) ShowMain();
    }

    public void ShowMain()
    {
        if (_main == null)
        {
            _main = new MainWindow();
            _main.Closing += Main_Closing;
            MainWindow = _main;
        }
        else if (!_main.IsVisible) Library.Reload(); // back from the tray: matches may have ended since
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    private void Main_Closing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        if (Booster.NeedsBackground || Net.NetSettings.Current.GuardEnabled || Net.NetSettings.Current.LiveEnabled || Net.NetSettings.Current.HourlyEnabled || (Dock.Current.Enabled && Dock.Supported))
        {
            // The timer and memory helpers only work while Laggy runs; the dock needs Laggy to come back after Explorer restarts.
            e.Cancel = true;
            _main!.Hide();
            _tray?.HintOnce();
            return;
        }
        _exiting = true;
        Cleanup();
        Dispatcher.BeginInvoke(new Action(Shutdown));
    }

    private void ExitApp()
    {
        _exiting = true;
        Cleanup();
        _main?.Close();
        Shutdown();
    }

    /// <summary>What Undo everything does, without its dialogs, for the setup program's uninstall.</summary>
    private async Task UndoBeforeUninstall(bool all)
    {
        int failed = 0;
        try
        {
            TweakEngine.ReadOnly = !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            if (TweakEngine.ReadOnly) failed++;
            else if (all)
            {
                foreach (var id in Backup.Ids)
                    if (Catalog.All.FirstOrDefault(t => t.Id == id) is { } tweak && await TweakEngine.SetAsync(tweak, false) is { } error)
                    {
                        failed++;
                        Log.Write($"Undo before uninstall: {id}: {error}");
                    }
                await Net.NetServices.Guard.RevertAllAsync();
                if (Net.NetSettings.Current.Profile != null)
                {
                    Net.NetSettings.Current.Profile = null; // everything it changed was just undone
                    Net.NetSettings.Current.Save();
                }
            }
            else await Net.NetServices.Guard.RecoverAsync();
        }
        catch (Exception ex)
        {
            failed++;
            Log.Write("Undo before uninstall: " + ex);
        }
        Log.Write($"Undo before uninstall ({(all ? "everything" : "Game Mode")}): " + (failed == 0 ? "done" : $"{failed} failed"));
        Shutdown(failed == 0 ? 0 : 1);
    }

    private void Cleanup()
    {
        Booster.Stop();
        Net.NetServices.Live.Stop();
        Net.NetServices.Hourly.Stop();
        FpsOverlay.Shutdown();
        Net.NetServices.Guard.Stop();
        Net.NetServices.Traffic.Dispose();
        _tray?.Dispose();
        _tray = null;
        Log.Write("Laggy closed");
    }

    private static void Snapshot(Window w, string file)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(w);
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(w.ActualWidth * dpi.DpiScaleX), (int)(w.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY,
            System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(w);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }

    /// <summary>Lists what the leftover scanner would offer for one app. Reads only; nothing is removed.</summary>
    private async Task RunScanTest(string outFile, string name)
    {
        var sb = new StringBuilder();
        try
        {
            var apps = await InstalledApps.LoadAsync();
            var app = apps.FirstOrDefault(a => a.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            if (app == null) sb.AppendLine("No app matches " + name);
            else
            {
                sb.AppendLine($"{app.Name} | location {app.InstallLocation} | uninstall {app.UninstallString}");
                var found = await LeftoverScanner.ScanAsync([app], apps, _ => { });
                foreach (var l in found)
                    sb.AppendLine($"{l.ConfidenceText,-12} {(l.Selected ? "ticked" : "      ")} {l.Kind,-14} {l.Display}  | {l.Reason}");
                sb.AppendLine($"{found.Count} items, {found.Count(l => l.Selected)} ticked");
            }
        }
        catch (Exception ex) { sb.AppendLine("SCANTEST FAIL " + ex); }
        File.WriteAllText(outFile, sb.ToString());
        Shutdown();
    }

    /// <summary>Read-only check run by the build: reads every tweak's state and opens every page, or only the given ones.</summary>
    private async Task RunSelfTest(string outFile, (int From, int To) pages, (int From, int To) tabs)
    {
        var sb = new StringBuilder();
        try
        {
            foreach (var t in Catalog.All)
            {
                string state;
                try { state = t.Changes.All(c => c.IsApplied()) ? "on" : "off"; }
                catch (Exception ex) { state = "ERR " + ex.Message; }
                sb.AppendLine($"{t.Id,-22} {t.WhyUnavailable() ?? "available",-28} {state}");
            }
            var w = new MainWindow();
            MainWindow = w;
            w.Show();
            await Task.Delay(2500);
            var shots = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outFile)) ?? ".", "shots");
            Directory.CreateDirectory(shots);
            for (int i = pages.From; i < w.PageCount && i <= pages.To; i++)
            {
                w.Navigate(i);
                await Task.Delay(w.CurrentTitle.StartsWith("Uninstall") ? 9000 : w.CurrentTitle is "Cleanup" or "Startup Apps" or "Processes" or "Home" or "This PC" ? 6000 : 1500);
                sb.AppendLine($"page {i}: {w.CurrentTitle}");
                Snapshot(w, Path.Combine(shots, $"{i:00}.png"));
                if (w.CurrentTitle is "Home" or "Game Booster")
                {
                    // Every game big once, then the page's own buttons that only look: the arrows and the settings popup.
                    var chosen = Library.Selected;
                    foreach (var (game, n) in Library.Games.Select((g, n) => (g, n)))
                    {
                        Library.Select(game);
                        await Task.Delay(700);
                        if (n is 1 or 5 or 7) Snapshot(w, Path.Combine(shots, $"{i:00}-game{n}.png"));
                    }
                    if (chosen != null) Library.Select(chosen);
                    foreach (var name in new[] { "Show more games", "Settings while you play", "Show the games before" })
                    {
                        w.UpdateLayout();
                        if (Find(w, name) is { } b) b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        await Task.Delay(500);
                        if (name == "Show more games" && i == 0) Snapshot(w, Path.Combine(shots, "00-more.png"));
                    }
                }
                if (i == 0)
                {
                    w.ScrollDown();
                    await Task.Delay(800);
                    Snapshot(w, Path.Combine(shots, "00-middle.png"));
                    w.ScrollToEnd();
                    await Task.Delay(800);
                    Snapshot(w, Path.Combine(shots, "00-bottom.png"));
                    w.WindowState = WindowState.Maximized;
                    await Task.Delay(1200);
                    w.ScrollToEnd();
                    await Task.Delay(300);
                    Snapshot(w, Path.Combine(shots, "00-max.png"));
                    w.WindowState = WindowState.Normal;
                    await Task.Delay(600);
                    w.PreviewSearch("e");
                    await Task.Delay(400);
                    Snapshot(w, Path.Combine(shots, "00-search.png"));
                    w.PreviewSearch("");
                    // Narrow window: Home becomes one column.
                    double width = w.Width;
                    w.Width = 640;
                    await Task.Delay(1200);
                    w.ScrollToTop();
                    await Task.Delay(300);
                    Snapshot(w, Path.Combine(shots, "00-narrow.png"));
                    w.Width = width;
                    await Task.Delay(800);
                }
                if (w.CurrentTitle == "Network Optimizer")
                {
                    for (int s = 1; s <= 4; s++)
                    {
                        w.ScrollDown();
                        await Task.Delay(500);
                        Snapshot(w, Path.Combine(shots, $"{i:00}-{s}.png"));
                    }
                    NetworkPage.Instance?.OpenAdvanced();
                    for (int tab = Math.Max(1, tabs.From); tab < (NetworkPage.Instance?.TabCount ?? 0) && tab <= tabs.To; tab++)
                    {
                        w.ScrollToTop();
                        NetworkPage.Instance!.SelectTab(tab);
                        await Task.Delay(1500);
                        Snapshot(w, Path.Combine(shots, $"{i:00}-tab{tab}.png"));
                        for (int s = 1; s <= 2; s++)
                        {
                            w.ScrollDown();
                            await Task.Delay(500);
                            Snapshot(w, Path.Combine(shots, $"{i:00}-tab{tab}-{s}.png"));
                        }
                        if (await NetworkPage.Instance.SelfTestAsync(tab))
                            for (int s = 0; s <= 2; s++)
                            {
                                if (s == 0) w.ScrollToTop(); else w.ScrollDown();
                                await Task.Delay(600);
                                Snapshot(w, Path.Combine(shots, $"{i:00}-tab{tab}-run{s}.png"));
                            }
                    }
                    // A second pass: each tab rebuilds on Shown, which must not re-parent kept elements.
                    for (int tab = 0; tab < (NetworkPage.Instance?.TabCount ?? 0); tab++)
                    {
                        NetworkPage.Instance!.SelectTab(tab);
                        await Task.Delay(400);
                    }
                    NetworkPage.Instance?.SelectTab(0);
                }
            }
            if (pages.To < w.PageCount)
            {
                Finish();
                return;
            }
            // The uninstall window, with no button pressed (read-only mode blocks every action anyway).
            var sample = await InstalledApps.LoadAsync();
            var app = sample.FirstOrDefault(a => !a.IsStore);
            if (app != null)
            {
                var u = new UninstallWindow([app], sample) { Owner = w };
                u.Show();
                await Task.Delay(2500);
                Snapshot(u, Path.Combine(shots, "u1.png"));
                var dir = app.InstallLocation ?? @"C:\Program Files\Example";
                u.PreviewReview(
                [
                    new Leftover { Kind = LeftoverKind.Folder, Confidence = Confidence.Certain, Path = dir, Display = dir, Reason = "The app's install folder", Size = 52_400_000, Selected = true },
                    new Leftover { Kind = LeftoverKind.Folder, Confidence = Confidence.Likely, Path = @"C:\Users\pc\AppData\Roaming\Example", Display = @"C:\Users\pc\AppData\Roaming\Example", Reason = "Named after the app", Size = 3_100_000, Selected = true },
                    new Leftover { Kind = LeftoverKind.Folder, Confidence = Confidence.Check, Path = @"C:\Users\pc\Documents\Example", Display = @"C:\Users\pc\Documents\Example", Reason = "Your documents or saved games for this app" },
                    new Leftover { Kind = LeftoverKind.RegistryKey, Confidence = Confidence.Likely, Key = @"Software\Example", Display = @"HKCU\Software\Example", Reason = "Settings key named after the app", Selected = true },
                    new Leftover { Kind = LeftoverKind.Service, Confidence = Confidence.Certain, ServiceName = "ExampleUpdate", Display = "Service: ExampleUpdate", Reason = "A background service that runs from the app's folder", Selected = true },
                ]);
                await Task.Delay(1500);
                Snapshot(u, Path.Combine(shots, "u2.png"));
                u.Close();
            }
            // The match window Boost and play opens, with no game running.
            var m = MatchWindow.Preview();
            await Task.Delay(1500);
            Snapshot(m, Path.Combine(shots, "match.png"));
            m.Close();
            await Task.Delay(1000);
            Finish();
        }
        catch (Exception ex)
        {
            sb.AppendLine("SELFTEST FAIL " + ex);
            Finish();
        }

        static System.Windows.Controls.Button? Find(DependencyObject root, string name)
        {
            for (int c = 0; c < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); c++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, c);
                if (child is System.Windows.Controls.Button b && System.Windows.Automation.AutomationProperties.GetName(b) == name) return b;
                if (Find(child, name) is { } found) return found;
            }
            return null;
        }

        void Finish()
        {
            sb.AppendLine(SelfTestErrors.Count == 0 ? sb.ToString().Contains("SELFTEST FAIL") ? "" : "SELFTEST OK" : "SELFTEST ERRORS:\n" + string.Join("\n", SelfTestErrors));
            File.WriteAllText(outFile, sb.ToString());
            Shutdown();
        }
    }
}
