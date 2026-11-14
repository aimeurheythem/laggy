using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Path = System.IO.Path;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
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
    private static Timer? _debounce, _fpsPoll;
    private static int? _fps;
    /// <summary>The latest FPS from Laggy, or null when nothing draws frames.</summary>
    public static int? Fps => _fps;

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
        _fpsPoll = new Timer(_ => PollFps(), null, 1000, 1000);
    }

    /// <summary>
    /// Reads the FPS Laggy writes (dock-fps.txt) and hands it to every dock when it changes. A file read once a
    /// second, and only while the dock is on.
    /// </summary>
    private static void PollFps()
    {
        try
        {
            int? fps = Settings.Enabled ? DockFps.Read(Folder) : null;
            if (fps == _fps) return;
            _fps = fps;
            ForEachBar(b => b.RefreshFps());
        }
        catch (Exception ex) { Log.Write("FPS: " + ex.Message); }
    }

    /// <summary>Runs an action on every taskbar, each on its own thread.</summary>
    private static void ForEachBar(Action<DockBar> action)
    {
        DockBar[] bars;
        lock (Gate) bars = [.. Bars];
        foreach (var b in bars) b.Run(() => action(b));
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
            ForEachBar(b => b.Refresh());
#if DOCKTEST
            ForEachBar(b => b.TestHook());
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
    // Gap leaves room for the macOS-style separator between the app buttons and the tray.
    private const double Gap = 16, PadX = 8, Inset = 1, Radius = 17;
    // Running indicator: a small round dot under the icon, like macOS.
    private const double Dot = 4;
    // macOS dock proportions, measured from a Mac screenshot: icons about 58% of the dock's height, and an icon
    // every 1.22 icon widths. Windows draws 24 px icons in 44 px buttons. Square icons get small rounded corners.
    private const double IconSize = 28, StartSize = 23, Slot = 38, IconRadius = 6;
    // The magnifier spreads over this many pixels on each side of the pointer.
    private const double Reach = 120;
    // The FPS reading sits between the separator and the tray, in a fixed width so the dock doesn't twitch as it changes.
    private const double FpsWidth = 60;

    private readonly CoreDispatcher _dispatcher;
    private Grid? _container;
    private FrameworkElement? _tray, _repeater;
    private Shape? _fill, _stroke, _edge;
    private Canvas? _layer;
    private Grid? _pill;
    private Shape? _separator;
    private Grid? _fpsView;
    private TextBlock? _fpsNumber;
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

    // Explorer's own values on the parts restyled inside each app button, to put back when the dock turns off.
    // Keyed by element equality: Explorer's elements come back as a new wrapper on each lookup, but wrappers of
    // the same element are equal. Cleared when the dock turns off.
    private readonly Dictionary<FrameworkElement, Look> _looks = [];
    private sealed record Look(double MinWidth, double MaxWidth, double MinHeight, double MaxHeight, double RadiusX, double RadiusY, Brush? Fill, Visibility Visibility);
    // Explorer creates a button's running indicator only once its app runs; this restyles new ones.
    private DispatcherTimer? _restyle;
    // Sharp icons (see IconLoader), one bitmap per app on this taskbar's thread, and Explorer's own icons to put back.
    private readonly Dictionary<string, WriteableBitmap> _sharp = [];
    private readonly HashSet<string> _loading = [];
    private readonly Dictionary<Image, ImageSource?> _sources = [];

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
            _separator = Glass.Separator();
            _layer.Children.Add(_separator);
            (_fpsView, _fpsNumber) = Glass.Fps(FpsWidth);
            _layer.Children.Add(_fpsView);
            RefreshFps();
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
            _restyle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _restyle.Tick += (_, _) => StyleItems();
            _restyle.Start();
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
        _restyle?.Stop();
        _restyle = null;
        UnstyleItems();

        if (_layer != null) _container.Children.Remove(_layer);
        _layer = null;
        _pill = null;
        _separator = null;
        _fpsView = null;
        _fpsNumber = null;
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
        _left = Math.Max(PadX, Math.Round((c - (f + GapNow + t)) / 2));
        if (Math.Abs(frame.Margin.Left - _left) > 0.5)
            frame.Margin = new Thickness(_left, _frameMargin.Top, 0, _frameMargin.Bottom);
        StyleItems();
        Magnify();
    }

    /// <summary>
    /// macOS look inside each app button: a small round dot as the running indicator, and no hover or active
    /// highlight square behind the icon. Min and max sizes are used because Explorer's visual states animate Width.
    /// Runs on layout changes, so buttons of newly opened apps are styled too.
    /// </summary>
    private void StyleItems()
    {
        if (!_applied) return;
        foreach (var item in Items())
        {
            if (Find(item, "Icon") is { } icon)
            {
                // Only icon buttons get the narrow slot; others, like the search box, keep their own width.
                if (!_looks.ContainsKey(item))
                {
                    _looks.Add(item, Capture(item));
                    item.MinWidth = item.MaxWidth = Slot;
                }
                // The panel inside the button is 44 px wide; narrowed too, so the icon stays centred in its slot.
                if (Find(item, "IconPanel") is { } panel && !_looks.ContainsKey(panel))
                {
                    _looks.Add(panel, Capture(panel));
                    panel.MinWidth = panel.MaxWidth = Slot;
                }
                if (!_looks.ContainsKey(icon))
                {
                    _looks.Add(icon, Capture(icon));
                    // App icons are bitmaps with built-in padding; the Start logo is a vector that fills its box, so it is drawn smaller.
                    double size = icon is Image ? IconSize : StartSize;
                    icon.MinWidth = icon.MaxWidth = icon.MinHeight = icon.MaxHeight = size;
                    if (icon is Image) Round(icon);
                }
                if (icon is Image img) Sharpen(item, img);
            }
            if (Find(item, "RunningIndicator") is Rectangle dot && !_looks.ContainsKey(dot))
            {
                _looks.Add(dot, Capture(dot));
                dot.MinWidth = dot.MaxWidth = dot.MinHeight = dot.MaxHeight = Dot;
                dot.RadiusX = dot.RadiusY = Dot / 2;
                dot.Fill = Glass.DotBrush();
            }
            if (Find(item, "BackgroundElement") is { } back && !_looks.ContainsKey(back))
            {
                // Collapsed, not transparent: Explorer's hover and active states animate its opacity.
                _looks.Add(back, Capture(back));
                back.Visibility = Visibility.Collapsed;
            }
        }
    }

    /// <summary>Small rounded corners on the icon; icons that are already round or padded are not visibly changed.</summary>
    private static void Round(FrameworkElement icon)
    {
        var visual = ElementCompositionPreview.GetElementVisual(icon);
        var shape = visual.Compositor.CreateRoundedRectangleGeometry();
        shape.Size = new Vector2((float)IconSize);
        shape.CornerRadius = new Vector2((float)IconRadius);
        visual.Clip = visual.Compositor.CreateGeometricClip(shape);
    }

    /// <summary>Swaps Explorer's 24 px icon for the app's own icon at the drawn pixel size, once the shell has loaded it.</summary>
    private void Sharpen(FrameworkElement item, Image img)
    {
        if (IconLoader.AppId(item.GetValue(AutomationProperties.AutomationIdProperty) as string) is not { } id) return;
        if (!_sharp.TryGetValue(id, out var bitmap))
        {
            var task = IconLoader.Get(id, IconLoader.AppName(item.GetValue(AutomationProperties.NameProperty) as string), (int)Math.Round(IconSize * (frame.XamlRoot?.RasterizationScale ?? 1)));
            if (!task.IsCompleted)
            {
                if (_loading.Add(id)) task.ContinueWith(_ => Run(() => { _loading.Remove(id); StyleItems(); }));
                return;
            }
            if (task.Status != TaskStatus.RanToCompletion || task.Result is not { } pixels) return;
            bitmap = new WriteableBitmap(pixels.Width, pixels.Height);
            using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels.Bgra);
            bitmap.Invalidate();
            _sharp[id] = bitmap;
        }
        if (Equals(img.Source, bitmap)) return;
        _sources.TryAdd(img, img.Source);
        img.Source = bitmap;
    }

    private void UnstyleItems()
    {
        foreach (var (img, source) in _sources)
        {
            try { img.Source = source; } catch { }
        }
        _sources.Clear();
        foreach (var (part, o) in _looks)
        {
            try
            {
                part.MinWidth = o.MinWidth; part.MaxWidth = o.MaxWidth;
                part.MinHeight = o.MinHeight; part.MaxHeight = o.MaxHeight;
                part.Visibility = o.Visibility;
                if (part is Rectangle r) { r.RadiusX = o.RadiusX; r.RadiusY = o.RadiusY; r.Fill = o.Fill; }
                if (part is Image) ElementCompositionPreview.GetElementVisual(part).Clip = null;
            }
            catch { } // the button was closed meanwhile
        }
        _looks.Clear();
    }

    private static Look Capture(FrameworkElement e) => e is Rectangle r
        ? new Look(r.MinWidth, r.MaxWidth, r.MinHeight, r.MaxHeight, r.RadiusX, r.RadiusY, r.Fill, r.Visibility)
        : new Look(e.MinWidth, e.MaxWidth, e.MinHeight, e.MaxHeight, 0, 0, null, e.Visibility);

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
        // Icons grow upwards from their bottom edge. Explorer cuts off anything above the 48 px taskbar, so the
        // growth is capped to keep the magnified icon 2 px inside its top edge.
        double iconBottom = (_container.ActualHeight + IconSize) / 2;
        double fit = Math.Max(1, (iconBottom - 2) / IconSize);
        double extra = (Math.Min(DockEngine.Settings.MaxScale, fit) - 1) * _strength;
        double origin = _repeater.TransformToVisual(_container).TransformPoint(default).X;

        foreach (var item in Items())
        {
            if (!_touched.TryGetValue(item, out _)) _touched.Add(item, new Original(item.RenderTransform));
            if (item.RenderTransform is not CompositeTransform ct) item.RenderTransform = ct = new CompositeTransform();
            double w = item.ActualWidth, h = item.ActualHeight;
            double d = origin + item.ActualOffset.X + w / 2 - _pointerX;
            ct.CenterX = w / 2;
            ct.CenterY = (h + IconSize) / 2; // the icon's bottom edge, so it grows upwards like the macOS dock
            ct.ScaleX = ct.ScaleY = 1 + extra * Bell(Math.Abs(d));
            ct.TranslateX = Math.Sign(d) * extra * Spread(Math.Abs(d));
        }

        // The background and the tray follow the outer icons.
        // The tray keeps its own column at the right edge; it is drawn next to the buttons instead.
        double left = _left, right = left + frame.ActualWidth;
        double grow = Spread(Math.Max(0, right - _pointerX)) * extra;
        double growLeft = Spread(Math.Max(0, _pointerX - left)) * extra;
        _trayShift.X = Math.Round(left + frame.ActualWidth + GapNow - _tray.ActualOffset.X + grow);

        double x = left - PadX - growLeft;
        double width = frame.ActualWidth + GapNow + _tray.ActualWidth + 2 * PadX + grow + growLeft;
        double height = Math.Max(0, _container.ActualHeight - 2 * Inset);
        Canvas.SetLeft(_pill, x);
        Canvas.SetTop(_pill, Inset);
        _pill.Width = Math.Max(0, width);
        _pill.Height = height;

        // Separator between the app buttons and the tray, centred in the gap, about two thirds of the dock tall.
        if (_separator != null)
        {
            double sh = Math.Round(height * 0.62);
            _separator.Height = sh;
            Canvas.SetLeft(_separator, Math.Round(right + grow + Gap / 2));
            Canvas.SetTop(_separator, Math.Round(Inset + (height - sh) / 2));
        }
        if (_fpsView != null)
        {
            _fpsView.Height = height;
            Canvas.SetLeft(_fpsView, Math.Round(right + grow + Gap));
            Canvas.SetTop(_fpsView, Inset);
        }
    }

    /// <summary>The space between the app buttons and the tray: wider while the FPS reading is shown.</summary>
    private double GapNow => Gap + (_fpsView != null && DockEngine.Fps != null ? FpsWidth : 0);

    /// <summary>Shows Laggy's latest FPS reading (<see cref="DockEngine.Fps"/>), or hides it when there's none.</summary>
    public void RefreshFps()
    {
        if (_fpsView == null || _fpsNumber == null) return;
        int? fps = DockEngine.Fps;
        _fpsNumber.Text = fps?.ToString() ?? "";
        var vis = fps != null ? Visibility.Visible : Visibility.Collapsed;
        if (_fpsView.Visibility == vis) return;
        _fpsView.Visibility = vis;
        Layout(); // the dock widens or narrows by the reading's width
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
/// The dock background, styled after the macOS dock: smoky glass over Explorer's own taskbar acrylic, a thin rim
/// that is brightest along the top, and a faint dark hairline outside it.
/// </summary>
internal static class Glass
{
    // The taskbar's own acrylic is made neutral and clear; the dock's smoky glass is drawn by the layers in Build.
    public const double TintOpacity = 0, Luminosity = 0;
    private static readonly Windows.UI.Color Neutral = Windows.UI.Color.FromArgb(255, 128, 128, 128);

    // Both taskbars can share one brush: it is changed by the first dock and put back by the last.
    private sealed class Saved(double tint, double? luminosity, Windows.UI.Color color, Windows.UI.Color fallback)
    {
        public readonly double Tint = tint; public readonly double? Luminosity = luminosity;
        public readonly Windows.UI.Color Color = color, Fallback = fallback;
        public int Users;
    }
    private static readonly ConditionalWeakTable<AcrylicBrush, Saved> Thinned = new();
    private static readonly object Gate = new();

    public static void Thin(AcrylicBrush brush)
    {
        lock (Gate)
        {
            if (!Thinned.TryGetValue(brush, out var saved))
            {
                Thinned.Add(brush, saved = new Saved(brush.TintOpacity, brush.TintLuminosityOpacity, brush.TintColor, brush.FallbackColor));
                brush.TintColor = Neutral;
                // With transparency effects off Windows draws this colour instead of glass; keep it see-through too.
                brush.FallbackColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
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
            brush.TintColor = saved.Color;
            brush.FallbackColor = saved.Fallback;
            brush.TintOpacity = saved.Tint;
            brush.TintLuminosityOpacity = saved.Luminosity;
            Thinned.Remove(brush);
        }
    }

    /// <summary>
    /// The layers, measured from a macOS dock screenshot: smoky glass that greys the wallpaper at the top and darkens it
    /// towards the bottom, a faint dark outline, and a 1 px rim that is brightest along the top.
    /// </summary>
    public static Grid Build(Brush? native, double radius)
    {
        var corner = new CornerRadius(radius);
        var grid = new Grid { IsHitTestVisible = false };

        // 1. Backdrop: Explorer's own taskbar acrylic (blur when transparency effects are on), made clear by Thin.
        //    Acrylic brushes made here do not render inside Explorer's taskbar, but the taskbar's own brush does.
        if (native != null) grid.Children.Add(new Border { CornerRadius = corner, Background = native });

        // 2. Smoky glass: light grey over the top, near black over the bottom, each partly see-through.
        grid.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = Vertical(
                (0.00, Argb(135, 130, 130, 130)),
                (0.08, Argb(135, 130, 130, 130)),
                (0.23, Argb(120, 92, 92, 92)),
                (0.50, Argb(107, 35, 35, 35)),
                (0.69, Argb(90, 14, 14, 14)),
                (0.88, Argb(82, 3, 3, 3)),
                (1.00, Argb(82, 3, 3, 3))),
        });

        // 3. Faint dark outline just outside the rim.
        grid.Children.Add(new Border
        {
            CornerRadius = corner,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Argb(34, 0, 0, 0)),
        });

        // 4. Rim: brightest along the top, softer down the sides and along the bottom.
        grid.Children.Add(new Border
        {
            Margin = new Thickness(1),
            CornerRadius = new CornerRadius(Math.Max(0, radius - 1)),
            BorderThickness = new Thickness(1),
            BorderBrush = Vertical(
                (0.00, Argb(90, 255, 255, 255)),
                (0.50, Argb(42, 255, 255, 255)),
                (1.00, Argb(45, 255, 255, 255))),
        });
        return grid;
    }

    /// <summary>The thin light vertical line between the app buttons and the tray.</summary>
    public static Shape Separator() => new Rectangle
    {
        Width = 1,
        IsHitTestVisible = false,
        Fill = new SolidColorBrush(Argb(135, 255, 255, 255)),
    };

    /// <summary>"604 FPS" in the dock: the number in the dot's soft white, the unit smaller and dimmer, centred in a fixed width.</summary>
    public static (Grid View, TextBlock Number) Fps(double width)
    {
        var number = new TextBlock
        {
            FontSize = 14,
            FontWeight = Windows.UI.Text.FontWeights.SemiBold,
            Foreground = DotBrush(),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var unit = new TextBlock
        {
            Text = "FPS",
            FontSize = 9,
            FontWeight = Windows.UI.Text.FontWeights.SemiBold,
            Foreground = DotBrush(170),
            Margin = new Thickness(3, 3, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(number);
        row.Children.Add(unit);
        var view = new Grid { Width = width, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        view.Children.Add(row);
        return (view, number);
    }

    /// <summary>The running indicator dot: soft white, like the macOS dock.</summary>
    public static Brush DotBrush(byte alpha = 255) => new SolidColorBrush(Argb(alpha, 243, 243, 245));

    private static LinearGradientBrush Vertical(params (double Offset, Windows.UI.Color Color)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        foreach (var (offset, color) in stops) brush.GradientStops.Add(new GradientStop { Offset = offset, Color = color });
        return brush;
    }

    private static Windows.UI.Color Argb(byte a, byte r, byte g, byte b) => Windows.UI.Color.FromArgb(a, r, g, b);
}
