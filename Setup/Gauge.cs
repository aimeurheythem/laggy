using System.Windows;
using System.Windows.Media;

namespace LaggySetup;

/// <summary>Laggy's logo, a gauge with its needle, which also shows how far a job is.</summary>
internal sealed class Gauge : FrameworkElement
{
    /// <summary>Where the needle rests in the logo, from 0 (left end) to 1 (right end).</summary>
    public const double Rest = 0.6875;

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(Gauge),
        new FrameworkPropertyMetadata(Rest, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MeasuringProperty = DependencyProperty.Register(nameof(Measuring), typeof(bool), typeof(Gauge),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    /// <summary>The arc fills up to the needle, instead of being whole as in the logo.</summary>
    public bool Measuring { get => (bool)GetValue(MeasuringProperty); set => SetValue(MeasuringProperty, value); }
    public required Brush Arc { get; init; }
    public required Brush Needle { get; init; }

    // The logo's own numbers: a 24 x 24 grid, 240 degrees of a circle of 10 around (12, 13), lines 3 wide.
    private static readonly Point Center = new(12, 13);
    private static Point At(double part, double radius)
    {
        double a = (part * 240 - 120) * Math.PI / 180;
        return new(Center.X + radius * Math.Sin(a), Center.Y - radius * Math.Cos(a));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double s = Math.Min(ActualWidth, ActualHeight) / 24, v = Math.Clamp(Value, 0, 1);
        if (s <= 0) return;
        dc.PushTransform(new ScaleTransform(s, s));
        if (Measuring)
        {
            dc.PushOpacity(0.22);
            DrawArc(dc, 1);
            dc.Pop();
        }
        if (!Measuring || v > 0.002) DrawArc(dc, Measuring ? v : 1);
        dc.DrawLine(Line(Needle), Center, At(v, 5.66));
        dc.DrawEllipse(Needle, null, Center, 2.4, 2.4);
        dc.Pop();
    }

    private void DrawArc(DrawingContext dc, double to)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(At(0, 10), false, false);
            c.ArcTo(At(to, 10), new Size(10, 10), 0, to * 240 > 180, SweepDirection.Clockwise, true, true);
        }
        dc.DrawGeometry(null, Line(Arc), g);
    }

    private static Pen Line(Brush brush) => new(brush, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
}
