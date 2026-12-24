using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Laggy;

/// <summary>
/// Measures, live, how late a 1 ms sleep really wakes up. With Windows' default 15.6 ms timer a
/// 1 ms sleep takes up to 15.6 ms; with the 0.5 ms timer it takes about 1 ms.
/// </summary>
internal static class TimerProbe
{
    private const int Capacity = 8192;
    private static readonly (long Tick, double Ms)[] Ring = new (long, double)[Capacity];
    private static readonly object Gate = new();
    private static int _head, _count, _users;
    private static volatile bool _run;

    public static void Start()
    {
        lock (Gate)
        {
            if (++_users != 1) return;
            _run = true;
            new Thread(Loop) { IsBackground = true, Name = "Timer probe", Priority = ThreadPriority.AboveNormal }.Start();
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            if (_users > 0 && --_users == 0) _run = false;
        }
    }

    private static void Loop()
    {
        var sw = new Stopwatch();
        while (_run)
        {
            sw.Restart();
            Thread.Sleep(1);
            double ms = sw.Elapsed.TotalMilliseconds;
            lock (Gate)
            {
                Ring[_head] = (Stopwatch.GetTimestamp(), ms);
                _head = (_head + 1) % Capacity;
                if (_count < Capacity) _count++;
            }
        }
    }

    /// <summary>Samples from the last <paramref name="seconds"/>, oldest first, with their age in seconds.</summary>
    public static List<(double Age, double Ms)> Recent(double seconds)
    {
        long now = Stopwatch.GetTimestamp();
        var list = new List<(double, double)>();
        lock (Gate)
        {
            for (int i = 0; i < _count; i++)
            {
                var (tick, ms) = Ring[(_head - _count + i + Capacity) % Capacity];
                double age = (now - tick) / (double)Stopwatch.Frequency;
                if (age <= seconds) list.Add((age, ms));
            }
        }
        return list;
    }
}

/// <summary>A live trace of <see cref="TimerProbe"/>: the last few seconds of sleep wake-up times.</summary>
internal sealed class LatencyScope : FrameworkElement
{
    private const double Window = 6;     // seconds shown
    private const double Top = 18;       // ms at the top edge
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Pen _grid, _trace;
    private readonly Brush _fill, _label;
    private readonly Typeface _face = new(new FontFamily("Bahnschrift"), FontStyles.Normal, FontWeights.Normal, FontStretches.SemiCondensed);

    /// <summary>Average wake-up time over the last two seconds, in ms (NaN before the first sample).</summary>
    public double Average { get; private set; } = double.NaN;
    public event Action? Updated;

    public LatencyScope()
    {
        Height = 128;
        SnapsToDevicePixels = true;
        _grid = new Pen(new SolidColorBrush(Color.FromRgb(0x3E, 0x3E, 0x3E)), 1) { DashStyle = new DashStyle([2, 3], 0) };
        _grid.Freeze();
        _trace = new Pen(Theme.Accent, 1.6) { LineJoin = PenLineJoin.Round };
        _trace.Freeze();
        var a = Theme.AccentColor;
        _fill = new LinearGradientBrush(Color.FromArgb(0x55, a.R, a.G, a.B), Color.FromArgb(0x00, a.R, a.G, a.B), 90);
        _fill.Freeze();
        _label = Theme.Dim;
        _tick.Tick += (_, _) => InvalidateVisual();
        Loaded += (_, _) =>
        {
            TimerProbe.Start();
            _tick.Start();
        };
        Unloaded += (_, _) =>
        {
            _tick.Stop();
            TimerProbe.Stop();
        };
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 50 || h < 30) return;
        double plotRight = w - 112;
        if (plotRight < 20) return; // a layout pass can be this narrow for a moment; nothing fits yet
        double Y(double ms) => h - 4 - Math.Min(ms, Top) / Top * (h - 12);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        foreach (var (ms, text) in new[] { (1.0, "1 ms: the goal"), (15.625, "15.6 ms: Windows default") })
        {
            double y = Math.Round(Y(ms)) + 0.5;
            dc.DrawLine(_grid, new Point(0, y), new Point(plotRight, y));
            var label = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _face, 11.5, _label, dpi);
            dc.DrawText(label, new Point(plotRight + 10, y - label.Height / 2));
        }

        var samples = TimerProbe.Recent(Window);
        if (samples.Count < 2) return;

        // One point per pixel column: the worst wake-up in that slice, so spikes stay visible.
        int columns = (int)plotRight;
        var worst = new double[columns];
        var seen = new bool[columns];
        foreach (var (age, ms) in samples)
        {
            int x = (int)((1 - age / Window) * (columns - 1));
            if (x < 0 || x >= columns) continue;
            if (!seen[x] || ms > worst[x]) worst[x] = ms;
            seen[x] = true;
        }
        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var g = line.Open())
        using (var f = area.Open())
        {
            bool started = false;
            double lastX = 0;
            for (int x = 0; x < columns; x++)
            {
                if (!seen[x]) continue;
                var p = new Point(x, Y(worst[x]));
                if (!started)
                {
                    g.BeginFigure(p, false, false);
                    f.BeginFigure(new Point(x, h), true, true);
                    f.LineTo(p, false, false);
                    started = true;
                }
                else
                {
                    g.LineTo(p, true, true);
                    f.LineTo(p, false, false);
                }
                lastX = x;
            }
            if (started) f.LineTo(new Point(lastX, h), false, false);
        }
        line.Freeze();
        area.Freeze();
        dc.DrawGeometry(_fill, null, area);
        dc.DrawGeometry(null, _trace, line);

        var recent = samples.Where(s => s.Age <= 2).Select(s => s.Ms).ToList();
        if (recent.Count > 0)
        {
            Average = recent.Average();
            Updated?.Invoke();
        }
    }
}
