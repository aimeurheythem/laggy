using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Laggy;

/// <summary>A ring that fills with a percentage, the number in its middle (memory in use on the dashboard).</summary>
internal sealed class RingGauge : FrameworkElement
{
    private double _value;
    private readonly Pen _track, _fill;
    private readonly Typeface _number = new(new FontFamily("Bahnschrift"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private readonly Typeface _label = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public string Caption { get; set; } = "";
    /// <summary>Shown in the middle instead of the percentage (the network grade letter), when set.</summary>
    public string? Text { get; set { field = value; InvalidateVisual(); } }

    public RingGauge()
    {
        Width = Height = 112;
        _track = new Pen(new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A)), 9);
        _track.Freeze();
        _fill = new Pen(Theme.Accent, 9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        _fill.Freeze();
    }

    /// <summary>0 to 100.</summary>
    public double Value
    {
        get => _value;
        set { _value = Math.Clamp(value, 0, 100); InvalidateVisual(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double r = size / 2 - 6;
        dc.DrawEllipse(null, _track, center, r, r);

        if (_value > 0.5)
        {
            double angle = Math.Min(_value, 99.9) / 100 * 360;
            Point At(double deg) => new(center.X + r * Math.Sin(deg * Math.PI / 180), center.Y - r * Math.Cos(deg * Math.PI / 180));
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                g.BeginFigure(At(0), false, false);
                g.ArcTo(At(angle), new Size(r, r), 0, angle > 180, SweepDirection.Clockwise, true, false);
            }
            arc.Freeze();
            dc.DrawGeometry(null, _fill, arc);
        }

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var number = new FormattedText(Text ?? $"{_value:0}%", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _number, size * 0.22, Theme.Fg, dpi);
        var caption = new FormattedText(Caption, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _label, 11.5, Theme.Dim, dpi);
        double top = center.Y - (number.Height + caption.Height) / 2;
        dc.DrawText(number, new Point(center.X - number.Width / 2, top));
        dc.DrawText(caption, new Point(center.X - caption.Width / 2, top + number.Height - 2));
    }
}
