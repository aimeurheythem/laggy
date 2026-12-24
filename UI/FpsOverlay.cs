using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Laggy;

/// <summary>
/// A small FPS counter in the top-right corner of the main screen, above the game. It's its own window: click-through,
/// never focused, not in the taskbar. It only shows when a game (or the app in front) is drawing frames. A game in
/// exclusive fullscreen draws over every window, so there it stays hidden; borderless and "fullscreen optimized"
/// games show it. With the Mac dock on, the reading also goes to the dock (see <see cref="DockFps"/>), which a second
/// screen keeps showing.
/// </summary>
internal sealed class FpsOverlay : Window
{
    private static FpsOverlay? _current;
    private static readonly Brush Steady = Frozen(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)));
    private static Brush Frozen(Brush b) { b.Freeze(); return b; }
    private readonly FpsMonitor _monitor = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly TextBlock _fps, _unit, _note, _server;
    private readonly StackPanel _card;
    private long _lastLog, _lastDock;
    private bool _inDock;

    /// <summary>Shows or hides the counter to match the setting. Needs administrator rights (ETW).</summary>
    public static void Apply()
    {
        bool want = AppSettings.Current.FpsOverlay && !TweakEngine.ReadOnly;
        if (want && _current == null)
        {
            var o = new FpsOverlay();
            if (!o._monitor.Start())
            {
                Log.Write("FPS overlay: " + o._monitor.Error);
                o.Close();
                return;
            }
            _current = o;
            o._tick.Start();
        }
        else if (!want && _current != null)
        {
            _current.Close();
            _current = null;
        }
    }

    public static void Shutdown()
    {
        _current?.Close();
        _current = null;
    }

    private FpsOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        Title = "Laggy FPS";

        // Just the number, no box: a soft shadow keeps it readable over bright and dark scenes alike.
        _fps = new TextBlock { FontFamily = Theme.Display, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Steady, VerticalAlignment = VerticalAlignment.Bottom };
        _unit = new TextBlock { Text = "FPS", FontFamily = Theme.Display, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xF2, 0xF2, 0xF2)), Margin = new Thickness(3, 0, 0, 3), VerticalAlignment = VerticalAlignment.Bottom };
        // Shown for a few seconds after a ping spike in a match: whose side the lag is on.
        _note = new TextBlock { FontFamily = Theme.Display, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.Caution, HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed };
        // The match server's city from the moment Live sees the match (the accept screen): green in the game's chosen region.
        _server = new TextBlock { FontFamily = Theme.Display, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Steady, HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed };
        var number = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        number.Children.Add(_fps);
        number.Children.Add(_unit);
        _card = new StackPanel
        {
            Opacity = 0.9,
            Margin = new Thickness(4),
            Visibility = Visibility.Collapsed,
            Effect = new DropShadowEffect { Color = Colors.Black, ShadowDepth = 1, Direction = 270, BlurRadius = 4, Opacity = 0.8 },
        };
        _card.Children.Add(number);
        _card.Children.Add(_server);
        _card.Children.Add(_note);
        Content = _card;

        _tick.Tick += (_, _) => Update();
        SourceInitialized += (_, _) => MakeClickThrough();
        SizeChanged += (_, _) => PlaceTopRight();
        Show();
    }

    private void Update()
    {
        FpsReading? r = null;
        try
        {
            var game = Net.NetServices.Games.Find();
            r = _monitor.Read(game?.Pids, Net.ProcessTable.Names());
        }
        catch (Exception ex) { Log.Write("FPS overlay: " + ex.Message); }

        // Nothing drawing frames, or Laggy's own window in front: no counter.
        if (r == null || r.Fps < 1 || r.Pid == Environment.ProcessId)
        {
            _card.Visibility = Visibility.Collapsed;
            ClearDock();
            return;
        }
        ToDock(r.Fps);
        Net.NetServices.Live.NoteFps(r.Fps, r.Low1Fps); // for the match report
        _fps.Text = r.Fps.ToString("0");
        // White while frames are even; color only speaks up for stutter (amber some, red heavy).
        double steady = r.Low1Fps / Math.Max(1, r.Fps);
        _fps.Foreground = steady >= 0.8 ? Steady : steady >= 0.5 ? Theme.Caution : Theme.Critical;
        var note = Net.BoostRules.LagNote(Net.NetServices.Live.Spikes.LastOrDefault(), DateTime.Now);
        _note.Text = note ?? "";
        _note.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
        ShowServer();
        _card.Visibility = Visibility.Visible;
        StayOnTop();
        if (Environment.TickCount64 - _lastLog > 30_000)
        {
            _lastLog = Environment.TickCount64;
            Log.Write($"FPS: {r.Name} {r.Fps:0} FPS, {r.FrameMs:0.0} ms, 1% low {r.Low1Fps:0}");
        }
    }

    private void ShowServer()
    {
        var live = Net.NetServices.Live;
        if (!live.InMatch || live.ServerAddress is not { } address)
        {
            _server.Visibility = Visibility.Collapsed;
            return;
        }
        var place = live.ServerPlace;
        // The server's ping this second, when it answers ping (many don't; then only the place shows).
        var ms = live.Views.FirstOrDefault(v => v.Address.ToString() == address)?.Last;
        _server.Text = "Server: " + (place ?? address) + (ms is { } v ? $"  ·  {v:0} ms" : "");
        // Green when the server is in the region the game's config prefers (eFootball: Madrid), amber elsewhere.
        _server.Foreground = NetUi.ServerRegion(live.Game?.Id, place).InIt switch { true => Theme.Good, false => Theme.Caution, null => Steady };
        _server.Visibility = Visibility.Visible;
    }

    private void PlaceTopRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 12;
        Top = area.Top + 8;
    }

    /// <summary>
    /// Hands the reading to the Mac dock, about once a second, while the dock is on. The dock draws it inside the
    /// taskbar, so it stays visible on a second screen when a game in exclusive fullscreen covers this window.
    /// </summary>
    private void ToDock(double fps)
    {
        if (!Dock.Current.Enabled)
        {
            ClearDock();
            return;
        }
        if (Environment.TickCount64 - _lastDock < 1000) return;
        _lastDock = Environment.TickCount64;
        try
        {
            DockFps.Write(AppPaths.Data, (int)Math.Round(fps));
            _inDock = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the dock is reading it right now; the next second writes again
    }

    private void ClearDock()
    {
        if (!_inDock) return;
        _inDock = false;
        DockFps.Clear(AppPaths.Data);
    }

    protected override void OnClosed(EventArgs e)
    {
        ClearDock();
        _tick.Stop();
        _monitor.Dispose();
        base.OnClosed(e);
    }

    // Click-through (transparent to the mouse), never activated, no Alt+Tab entry.
    private void MakeClickThrough()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }

    /// <summary>Games often put themselves on top; put the counter back above them without taking focus.</summary>
    private void StayOnTop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
