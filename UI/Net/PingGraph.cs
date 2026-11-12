using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Laggy;

/// <summary>Live ping lines for the last two minutes, one per target. Lost replies are marked at the top.</summary>
internal sealed class PingGraph : FrameworkElement
{
    public sealed record Series(Brush Brush, IReadOnlyList<(double T, double? Ms)> Points);

    private IReadOnlyList<Series> _series = [];
    private double _now;
    private const double Window = 120;

    public PingGraph()
    {
        Height = 160;
        SnapsToDevicePixels = true;
    }

    public void Update(IReadOnlyList<Series> series, double now)
    {
        _series = series;
        _now = now;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, left = 44, top = 8, bottom = h - 18;
        if (w <= left + 10) return;
        var all = _series.SelectMany(s => s.Points).Where(p => p.Ms != null).Select(p => p.Ms!.Value).OrderBy(v => v).ToList();
        double max = all.Count == 0 ? 50 : Math.Max(50, Net.Stats.Percentile(all, 98) * 1.25);
        max = Math.Ceiling(max / 25) * 25;

        var grid = new Pen(Theme.Hairline, 1);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = 0; i <= 4; i++)
        {
            double y = Math.Round(top + (bottom - top) * i / 4) + 0.5;
            dc.DrawLine(grid, new Point(left, y), new Point(w, y));
            var label = new FormattedText($"{max * (4 - i) / 4:0} ms", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(Theme.Display, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 11, Theme.Dim, dpi);
            dc.DrawText(label, new Point(left - 8 - label.Width, y - label.Height / 2));
        }
        var axis = new FormattedText("last 2 minutes", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Theme.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 11, Theme.Dim, dpi);
        dc.DrawText(axis, new Point(w - axis.Width, bottom + 3));

        double X(double t) => left + (w - left) * (1 - (_now - t) / Window);
        double Y(double ms) => bottom - (bottom - top) * Math.Min(1, ms / max);
        foreach (var s in _series)
        {
            var pen = new Pen(s.Brush, 1.5) { LineJoin = PenLineJoin.Round };
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                bool open = false;
                foreach (var (t, ms) in s.Points)
                {
                    if (t < _now - Window) continue;
                    if (ms is not { } v)
                    {
                        open = false;
                        dc.DrawRectangle(Theme.Critical, null, new Rect(X(t) - 1, top - 6, 2, 5));
                        continue;
                    }
                    var p = new Point(X(t), Y(v));
                    if (!open) ctx.BeginFigure(p, false, false);
                    else ctx.LineTo(p, true, true);
                    open = true;
                }
            }
            geometry.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }
    }
}
