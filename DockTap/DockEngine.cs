using System.Runtime.CompilerServices;
using System.Text.Json;
using Path = System.IO.Path;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;

namespace Laggy.Dock;

/// <summary>Finds every taskbar in explorer and turns it into a dock.</summary>
internal static class DockEngine
{
    /// <summary>Laggy's data folder (%ProgramData%\Laggy), where it writes dock.json.</summary>
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Laggy");

    private static readonly List<DockBar> Bars = [];
    private static readonly object Gate = new();
    private static FileSystemWatcher? _watcher;
    private static Timer? _debounce;

    public static DockSettings Settings { get; private set; } = DockSettings.Read(Folder);

    public static void OnTaskbarFrame(TapSite site, ulong handle)
    {
        if (site.FromHandle(handle) is not { } frame) { Log.Write("Taskbar frame not readable"); return; }
        Log.Write("Taskbar found");
        StartWatching();
        DockBar bar;
        lock (Gate)
        {
            // The same frame can be reported again; it already has its bar.
            if (Bars.Any(b => b.Handle == handle)) return;
            bar = new DockBar(frame, handle);
            Bars.Add(bar);
        }
        bar.Run(bar.Attach);
    }

    /// <summary>Applies new settings from Laggy to every taskbar, on each taskbar's own thread.</summary>
    private static void StartWatching()
    {
        if (_watcher != null) return;
        Directory.CreateDirectory(Folder);
#if DOCKTEST
        const string filter = "dock*.json"; // also dock-test.json
#else
        const string filter = DockSettings.FileName;
#endif
        _watcher = new FileSystemWatcher(Folder, filter) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
        _watcher.Changed += (_, _) => Changed();
        _watcher.Created += (_, _) => Changed();
        _watcher.Renamed += (_, _) => Changed();
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>Forgets a taskbar Explorer removed (a screen was unplugged or the taskbar was rebuilt).</summary>
    public static void Remove(DockBar bar)
    {
        lock (Gate) Bars.Remove(bar);
    }

    private static void Changed()
    {
        // One save raises several events; read once they stop.
        lock (Gate)
        {
            _debounce?.Dispose();
            _debounce = new Timer(_ =>
        {
            Settings = DockSettings.Read(Folder, Settings);
            Log.Write($"Settings: {Settings}");
            DockBar[] bars;
            lock (Gate) bars = [.. Bars];
            foreach (var b in bars) b.Run(b.Refresh);
#if DOCKTEST
            foreach (var b in bars) b.Run(b.TestHook);
#endif
        }, null, 150, Timeout.Infinite);
        }
    }
}

/// <summary>One taskbar (one per screen): the app buttons frame and the system tray, grouped into a floating dock.</summary>
internal sealed class DockBar
{
    private readonly FrameworkElement frame;

    // Inset 1 lets the dock fill almost the whole 48 px taskbar; Explorer fixes the window height.
    private const double Gap = 2, PadX = 10, Inset = 1, Radius = 16;
    // The magnifier spreads over this many pixels on each side of the pointer.
    private const double Reach = 120;

    private readonly CoreDispatcher _dispatcher;
    private Grid? _container;
    private FrameworkElement? _tray, _repeater;
    private Shape? _fill, _stroke, _edge;
    private Canvas? _layer;
    private Grid? _pill;
    private bool _applied, _rendering;
    private int _findAttempts;
    private readonly PointerEventHandler _moved, _exited;

    // Values Explorer had before the dock, to put back when it is turned off.
    private HorizontalAlignment _frameAlign;
    private Thickness _frameMargin;
    private double _frameWidth;
    private Transform? _trayTransform;
    private Visibility _fillVis, _strokeVis, _edgeVis;
    private readonly TranslateTransform _trayShift = new();
    private readonly ConditionalWeakTable<UIElement, Original> _touched = new();
    private sealed record Original(Transform? Transform);

    // Magnifier state. _left is where the app buttons start once centred.
    private double _pointerX, _strength, _target, _left;

    /// <summary>The frame's XAML diagnostics handle, the same each time Explorer reports this frame.</summary>
    public ulong Handle { get; }

    public DockBar(FrameworkElement frame, ulong handle)
    {
        this.frame = frame;
        Handle = handle;
        frame.Unloaded += (_, _) =>
        {
            if (VisualTreeHelper.GetParent(frame) == null) DockEngine.Remove(this);
        };
        _dispatcher = frame.Dispatcher;
        _moved = OnPointerMoved;
        _exited = OnPointerExited;
    }

    public void Run(Action action)
    {
        void Safe()
        {
            try { action(); }
            catch (Exception ex) { Log.Write("Dock: " + ex); }
        }
        if (_dispatcher.HasThreadAccess) Safe();
        else
        {
            try { _ = _dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => Safe()); }
            catch (Exception ex) { Log.Write("RunAsync: " + ex.Message); }
        }
    }

    public void Attach()
    {
        if (frame.IsLoaded && TryFind()) Refresh();
        else
        {
            // The tray and the buttons are created after the frame; try again once layout ran.
            void Retry(object? s, object e)
            {
                bool found = TryFind();
                if (!found && ++_findAttempts < 300) return;
                frame.LayoutUpdated -= Retry;
                if (found) Refresh();
                else Log.Write("This taskbar has an unknown layout; it stays as it is.");
            }
            frame.LayoutUpdated += Retry;
        }
    }

    private bool TryFind()
    {
        _container ??= VisualTreeHelper.GetParent(frame) as Grid;
        if (_container == null) return false;
        _tray = null;
        foreach (var child in _container.Children)
            if (Fe(child) is { } fe && fe != frame && fe != _layer && Find(fe, "SystemTrayFrameGrid") != null) _tray = fe;
        _repeater = Find(frame, "TaskbarFrameRepeater");
        _fill = Find(frame, "BackgroundFill") as Shape;
        _stroke = Find(frame, "BackgroundStroke") as Shape;
        _edge = Find(frame, "ScreenEdgeStroke") as Shape;
        return _tray != null && _repeater != null && _fill != null;
    }

    public void Refresh()
    {
        if (_container == null && !TryFind()) return;
        if (DockEngine.Settings.Enabled) Apply();
        else Revert();
    }

    private void Apply()
    {
        if (_container == null || _tray == null || _fill == null) return;
        if (!DockEngine.Settings.Magnify) ResetMagnifier();
        if (!_applied)
        {
            _frameAlign = frame.HorizontalAlignment;
            _frameMargin = frame.Margin;
            _frameWidth = frame.Width;
            _trayTransform = _tray.RenderTransform;
            _fillVis = _fill.Visibility;
            _strokeVis = _stroke?.Visibility ?? Visibility.Visible;
            _edgeVis = _edge?.Visibility ?? Visibility.Visible;

            // Liquid Glass is clearer than Windows' taskbar: thin out the taskbar's acrylic while the dock is on.
            if (_fill.Fill is AcrylicBrush glass) Glass.Thin(glass);
            _pill = Glass.Build(_fill.Fill, Radius);
            // A canvas measures as zero, so the dock background never changes the taskbar's own layout.
            _layer = new Canvas { IsHitTestVisible = false };
            _layer.Children.Add(_pill);
            Grid.SetColumnSpan(_layer, Math.Max(1, _container.ColumnDefinitions.Count));
            Grid.SetRowSpan(_layer, Math.Max(1, _container.RowDefinitions.Count));
            _container.Children.Insert(0, _layer);

            frame.HorizontalAlignment = HorizontalAlignment.Left;
            frame.Width = double.NaN;
            _tray.RenderTransform = _trayShift;
            _fill.Visibility = Visibility.Collapsed;
            if (_stroke != null) _stroke.Visibility = Visibility.Collapsed;
            if (_edge != null) _edge.Visibility = Visibility.Collapsed;

            _container.SizeChanged += OnSize;
            frame.SizeChanged += OnSize;
            _tray.SizeChanged += OnSize;
            _container.AddHandler(UIElement.PointerMovedEvent, _moved, true);
            _container.AddHandler(UIElement.PointerExitedEvent, _exited, true);
            _applied = true;
            Log.Write("Dock on");
        }
        Layout();
    }

    private void Revert()
    {
        if (!_applied || _container == null || _tray == null || _fill == null) return;
        _container.SizeChanged -= OnSize;
        frame.SizeChanged -= OnSize;
        _tray.SizeChanged -= OnSize;
        _container.RemoveHandler(UIElement.PointerMovedEvent, _moved);
        _container.RemoveHandler(UIElement.PointerExitedEvent, _exited);
        ResetMagnifier();
        foreach (var item in Items())
            if (_touched.TryGetValue(item, out var o)) { item.RenderTransform = o.Transform; _touched.Remove(item); }

        if (_layer != null) _container.Children.Remove(_layer);
        _layer = null;
        _pill = null;
        frame.HorizontalAlignment = _frameAlign;
        frame.Margin = _frameMargin;
        frame.Width = _frameWidth;
        _tray.RenderTransform = _trayTransform;
        _fill.Visibility = _fillVis;
        if (_fill.Fill is AcrylicBrush glass) Glass.Restore(glass);
        if (_stroke != null) _stroke.Visibility = _strokeVis;
        if (_edge != null) _edge.Visibility = _edgeVis;
        _applied = false;
        Log.Write("Dock off");
    }

    private void OnSize(object sender, SizeChangedEventArgs e) => Layout();

    /// <summary>Centres app buttons and tray as one group and fits the dock background around them.</summary>
    private void Layout()
    {
        if (!_applied || _container == null || _tray == null) return;
        double c = _container.ActualWidth, f = frame.ActualWidth, t = _tray.ActualWidth;
        if (c <= 0 || f <= 0) return;
        _left = Math.Max(PadX, Math.Round((c - (f + Gap + t)) / 2));
        if (Math.Abs(frame.Margin.Left - _left) > 0.5)
            frame.Margin = new Thickness(_left, _frameMargin.Top, 0, _frameMargin.Bottom);
        Magnify();
    }

    // ---- Magnifier ----

    private IEnumerable<FrameworkElement> Items()
    {
        if (_repeater == null) yield break;
        int n = VisualTreeHelper.GetChildrenCount(_repeater);
        for (int i = 0; i < n; i++)
            if (Fe(VisualTreeHelper.GetChild(_repeater, i)) is { } fe && fe.Visibility == Visibility.Visible && fe.ActualWidth > 0)
                yield return fe;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!DockEngine.Settings.Magnify || _container == null) return;
        _pointerX = e.GetCurrentPoint(_container).Position.X;
        // Only over the app buttons, not the tray.
        SetTarget(_pointerX > _left + frame.ActualWidth ? 0 : 1);
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e) => SetTarget(0);

    /// <summary>Eases towards the new strength frame by frame; once there, a pointer move redraws only once.</summary>
    private void SetTarget(double target)
    {
        _target = target;
        if (_strength != _target) StartRendering();
        else if (!_rendering) Magnify();
    }

    private void ResetMagnifier()
    {
        StopRendering();
        _strength = _target = 0;
        Magnify();
    }

    private void StartRendering()
    {
        if (_rendering) return;
        _rendering = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        _strength += (_target - _strength) * 0.22;
        if (Math.Abs(_target - _strength) < 0.005) _strength = _target;
        Magnify();
        if (_strength == _target) StopRendering();
    }

    /// <summary>
    /// macOS-style magnification. Each icon grows by a cosine bell around the pointer, and icons are pushed
    /// apart by the integral of that growth, so the row stretches smoothly and the icon under the pointer stays put.
    /// </summary>
    private void Magnify()
    {
        if (!_applied || _container == null || _repeater == null || _tray == null || _pill == null) return;
        double extra = (DockEngine.Settings.MaxScale - 1) * _strength;
        double origin = _repeater.TransformToVisual(_container).TransformPoint(default).X;

        foreach (var item in Items())
        {
            if (!_touched.TryGetValue(item, out _)) _touched.Add(item, new Original(item.RenderTransform));
            if (item.RenderTransform is not CompositeTransform ct) item.RenderTransform = ct = new CompositeTransform();
            double w = item.ActualWidth, h = item.ActualHeight;
            double d = origin + item.ActualOffset.X + w / 2 - _pointerX;
            ct.CenterX = w / 2;
            ct.CenterY = h - 8; // grow upwards from near the bottom, like the macOS dock, staying inside the 48 px taskbar
            ct.ScaleX = ct.ScaleY = 1 + extra * Bell(Math.Abs(d));
            ct.TranslateX = Math.Sign(d) * extra * Spread(Math.Abs(d));
        }

        // The background and the tray follow the outer icons.
        // The tray keeps its own column at the right edge; it is drawn next to the buttons instead.
        double left = _left, right = left + frame.ActualWidth;
        double grow = Spread(Math.Max(0, right - _pointerX)) * extra;
        double growLeft = Spread(Math.Max(0, _pointerX - left)) * extra;
        _trayShift.X = Math.Round(left + frame.ActualWidth + Gap - _tray.ActualOffset.X + grow);

        double x = left - PadX - growLeft;
        double width = frame.ActualWidth + Gap + _tray.ActualWidth + 2 * PadX + grow + growLeft;
        double height = Math.Max(0, _container.ActualHeight - 2 * Inset);
        Canvas.SetLeft(_pill, x);
        Canvas.SetTop(_pill, Inset);
        _pill.Width = Math.Max(0, width);
        _pill.Height = height;
    }

#if DOCKTEST
    private static int _shot;
    /// <summary>Test only: dock-test.json {"TestPointer": x or -1, "Snap": n} fakes the pointer and renders the taskbar to %TEMP%.</summary>
    public void TestHook()
    {
        try
        {
            var test = new Dictionary<string, int>();
            try { test = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(Path.Combine(DockEngine.Folder, "dock-test.json"))) ?? test; }
            catch (Exception ex) { Log.Write("Test file: " + ex.Message); }
            Log.Write($"TestHook {string.Join(",", test.Select(kv => kv.Key + "=" + kv.Value))}");
            if (test.TryGetValue("TestPointer", out int x))
            {
                if (x < 0) { _target = 0; _strength = 0; }
                else { _pointerX = x; _target = _strength = 1; }
                Magnify();
            }
            if (test.TryGetValue("Snap", out int snap) && snap != 0 && _container != null)
            {
                // WinRT completions arrive on a worker thread; each XAML step goes back to the taskbar's thread.
                var rtb = new Windows.UI.Xaml.Media.Imaging.RenderTargetBitmap();
                var container = _container;
                rtb.RenderAsync(container).Completed = (_, _) => Run(() =>
                    rtb.GetPixelsAsync().Completed = (op, _) =>
                    {
                        var pixels = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(op.GetResults());
                        var file = Path.Combine(Path.GetTempPath(), $"laggy-dock-{_dispatcher.GetHashCode():x}-{_shot++}.bgra");
                        File.WriteAllBytes(file, pixels);
                        Run(() => Log.Write($"Snap {rtb.PixelWidth}x{rtb.PixelHeight} {file} frame {frame.ActualOffset.X:0}+{frame.ActualWidth:0} tray {_tray?.ActualOffset.X:0}+{_tray?.ActualWidth:0} shift {_trayShift.X:0} container {container.ActualWidth:0}x{container.ActualHeight:0}"));
                    });
            }
        }
        catch (Exception ex) { Log.Write("TestHook: " + ex); }
    }
#endif

    private static double Bell(double d) => d >= Reach ? 0 : (1 + Math.Cos(Math.PI * d / Reach)) / 2;

    private static double Spread(double d) => d >= Reach ? Reach / 2 : d / 2 + Reach / (2 * Math.PI) * Math.Sin(Math.PI * d / Reach);

    /// <summary>
    /// Explorer's own element classes (Taskbar.*, SystemTray.*) and WinUI 2 controls have no projection here,
    /// so they arrive as plain DependencyObjects and are viewed through their FrameworkElement interface.
    /// </summary>
    private static FrameworkElement? Fe(DependencyObject? o)
    {
        if (o is FrameworkElement fe) return fe;
        if (o == null) return null;
        try { return o is WinRT.IWinRTObject w ? FrameworkElement.FromAbi(w.NativeObject.ThisPtr) : null; }
        catch { return null; }
    }

    private static FrameworkElement? Find(DependencyObject root, string name)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (Fe(child) is { } fe && fe.Name == name) return fe;
            if (Find(child, name) is { } hit) return hit;
        }
        return null;
    }
}

/// <summary>
/// The dock background: an approximation of macOS Liquid Glass with system XAML. A blurred, lightly tinted
/// backdrop, a soft sheen across the top, a bright rim that catches light at the top edge, and a thin dark outline
/// so the glass stays visible on light wallpapers. Follows the Windows light or dark mode at the time the dock turns on.
/// </summary>
internal static class Glass
{
    public const double TintOpacity = 0.15, Luminosity = 0.45;

    // Both taskbars can share one brush: it is thinned by the first dock and put back by the last.
    private sealed class Saved(double tint, double? luminosity) { public readonly double Tint = tint; public readonly double? Luminosity = luminosity; public int Users; }
    private static readonly ConditionalWeakTable<AcrylicBrush, Saved> Thinned = new();
    private static readonly object Gate = new();

    public static void Thin(AcrylicBrush brush)
    {
        lock (Gate)
        {
            if (!Thinned.TryGetValue(brush, out var saved))
            {
                Thinned.Add(brush, saved = new Saved(brush.TintOpacity, brush.TintLuminosityOpacity));
                brush.TintOpacity = TintOpacity;
                brush.TintLuminosityOpacity = Luminosity;
            }
            saved.Users++;
        }
    }

    public static void Restore(AcrylicBrush brush)
    {
        lock (Gate)
        {
            if (!Thinned.TryGetValue(brush, out var saved) || --saved.Users > 0) return;
            brush.TintOpacity = saved.Tint;
            brush.TintLuminosityOpacity = saved.Luminosity;
            Thinned.Remove(brush);
        }
    }

    public static Grid Build(Brush? native, double radius)
    {
        bool light = UsesLightTheme();
        var corner = new CornerRadius(radius);
        var grid = new Grid { IsHitTestVisible = false };

        // 1. Frosted backdrop: Explorer's own taskbar acrylic. Acrylic brushes made here do not render inside
        //    Explorer's taskbar, but the taskbar's own brush does, with the real blur behind the taskbar.
        grid.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = native ?? new SolidColorBrush(light ? Argb(235, 236, 236, 240) : Argb(235, 38, 38, 42)),
        });

        // 2. Sheen: light falls on the upper half of the glass and fades out before the middle.
        grid.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = Vertical(
                (0.00, Argb(light ? (byte)110 : (byte)52, 255, 255, 255)),
                (0.48, Argb(light ? (byte)26 : (byte)10, 255, 255, 255)),
                (1.00, Argb(light ? (byte)18 : (byte)14, 255, 255, 255))),
        });

        // 3. Dark outline just outside the rim, for contrast on bright wallpapers.
        grid.Children.Add(new Border
        {
            CornerRadius = corner,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(light ? Argb(40, 0, 0, 0) : Argb(110, 0, 0, 0)),
        });

        // 4. Rim: bright at the top edge, dimmer down the sides, a faint return at the bottom, like refracted light.
        grid.Children.Add(new Border
        {
            Margin = new Thickness(1),
            CornerRadius = new CornerRadius(Math.Max(0, radius - 1)),
            BorderThickness = new Thickness(1),
            BorderBrush = Vertical(
                (0.00, Argb(light ? (byte)220 : (byte)150, 255, 255, 255)),
                (0.35, Argb(light ? (byte)70 : (byte)34, 255, 255, 255)),
                (0.80, Argb(light ? (byte)40 : (byte)18, 255, 255, 255)),
                (1.00, Argb(light ? (byte)120 : (byte)70, 255, 255, 255))),
        });
        return grid;
    }

    private static LinearGradientBrush Vertical(params (double Offset, Windows.UI.Color Color)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        foreach (var (offset, color) in stops) brush.GradientStops.Add(new GradientStop { Offset = offset, Color = color });
        return brush;
    }

    private static Windows.UI.Color Rgb(byte r, byte g, byte b) => Argb(255, r, g, b);
    private static Windows.UI.Color Argb(byte a, byte r, byte g, byte b) => Windows.UI.Color.FromArgb(a, r, g, b);

    private static bool UsesLightTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
        }
        catch { return false; }
    }
}
