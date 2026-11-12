using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Laggy;

/// <summary>
/// A small FPS counter in the top-right corner of the main screen, above the game. It's its own window: click-through,
/// never focused, not in the taskbar. It only shows when a game (or the app in front) is drawing frames. A game in
/// exclusive fullscreen draws over every window, so there it stays hidden; borderless and "fullscreen optimized"
/// games show it.
/// </summary>
internal sealed class FpsOverlay : Window
{
    private static FpsOverlay? _current;
    private readonly FpsMonitor _monitor = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly TextBlock _fps, _unit, _detail;
    private readonly Border _card;
    private long _lastLog;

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

        _fps = new TextBlock { FontFamily = Theme.Display, FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Bottom };
        _unit = new TextBlock { Text = " FPS", FontFamily = Theme.Display, FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(2, 0, 0, 4), VerticalAlignment = VerticalAlignment.Bottom };
        _detail = new TextBlock { FontFamily = Theme.Display, FontSize = 11, Foreground = new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 1, 0, 0) };
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(_fps);
        top.Children.Add(_unit);
        var stack = new StackPanel();
        stack.Children.Add(top);
        stack.Children.Add(_detail);
        _card = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x10, 0x10, 0x12)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 4, 12, 6),
            Child = stack,
            Visibility = Visibility.Collapsed,
        };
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

        if (r == null || r.Fps < 1)
        {
            _card.Visibility = Visibility.Collapsed;
            return;
        }
        _fps.Text = r.Fps.ToString("0");
        // Green when the slowest frames keep up with the rest, amber for some stutter, red for heavy stutter.
        double steady = r.Low1Fps / Math.Max(1, r.Fps);
        _fps.Foreground = steady >= 0.8 ? Theme.Good : steady >= 0.5 ? Theme.Caution : Theme.Critical;
        _detail.Text = $"{r.FrameMs:0.0} ms   1% low {r.Low1Fps:0}" + (r.Name.Length > 0 ? "   " + r.Name : "");
        _card.Visibility = Visibility.Visible;
        StayOnTop();
        if (Environment.TickCount64 - _lastLog > 30_000)
        {
            _lastLog = Environment.TickCount64;
            Log.Write($"FPS: {r.Name} {r.Fps:0} FPS, {r.FrameMs:0.0} ms, 1% low {r.Low1Fps:0}");
        }
    }

    private void PlaceTopRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 16;
        Top = area.Top + 16;
    }

    protected override void OnClosed(EventArgs e)
    {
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
