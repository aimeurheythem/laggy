using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Laggy;

/// <summary>
/// A ring that fills with a percentage, the number in its middle (memory in use on the dashboard). Changes glide: the arc
/// eases to the new value and the number counts with it. A real drop (Boost freeing memory) also leaves the freed part of
/// the arc behind as a light trail that fades while the fill pulls back, so you see how much went. Windows' "Animation
/// effects" setting turns the motion off.
/// </summary>
internal sealed class RingGauge : FrameworkElement
{
    /// <summary>The value drawn right now, animated toward <see cref="Value"/>.</summary>
    private static readonly DependencyProperty ShownProperty = DependencyProperty.Register(nameof(Shown), typeof(double), typeof(RingGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>How visible the freed-memory trail is, 1 to 0.</summary>
    private static readonly DependencyProperty TrailProperty = DependencyProperty.Register(nameof(Trail), typeof(double), typeof(RingGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly IEasingFunction Glide = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 4 };
    /// <summary>A drop at least this big (percentage points) is a release, not the live reading wobbling.</summary>
    private const double Drop = 3;

    private double _value, _trailTo;
    private bool _first = true;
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

    private double Shown { get => (double)GetValue(ShownProperty); set => SetValue(ShownProperty, value); }
    private double Trail { get => (double)GetValue(TrailProperty); set => SetValue(TrailProperty, value); }

    /// <summary>0 to 100.</summary>
    public double Value
    {
        get => _value;
        set
        {
            double v = Math.Clamp(value, 0, 100), from = Shown;
            _value = v;
            if (!SystemParameters.ClientAreaAnimation || _first)
            {
                // The first reading, or animation off: straight there.
                _first = false;
                BeginAnimation(ShownProperty, null);
                Shown = v;
                InvalidateVisual();
                return;
            }
            bool release = from - v >= Drop;
            if (release)
            {
                _trailTo = Math.Max(from, _trailTo * Trail); // a second drop mid-trail keeps the longer trail
                BeginAnimation(TrailProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(1500)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } });
            }
            // A release takes its time so the eye can follow it; the once-a-second live reading just slides.
            var time = TimeSpan.FromMilliseconds(release ? 1200 : Math.Abs(v - from) >= Drop ? 700 : 400);
            BeginAnimation(ShownProperty, new DoubleAnimation(v, time) { EasingFunction = Glide });
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double r = size / 2 - 6;
        dc.DrawEllipse(null, _track, center, r, r);

        double shown = Shown, trail = Trail;
        Point At(double deg) => new(center.X + r * Math.Sin(deg * Math.PI / 180), center.Y - r * Math.Cos(deg * Math.PI / 180));
        StreamGeometry Arc(double fromPct, double toPct)
        {
            double a = Math.Min(fromPct, 99.9) / 100 * 360, b = Math.Min(toPct, 99.9) / 100 * 360;
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                g.BeginFigure(At(a), false, false);
                g.ArcTo(At(b), new Size(r, r), 0, b - a > 180, SweepDirection.Clockwise, true, false);
            }
            arc.Freeze();
            return arc;
        }

        // The freed part: from where the fill is now back to where it was, in the fill's colour, thinner and fading.
        if (trail > 0.01 && _trailTo - shown > 0.5)
        {
            var glow = new SolidColorBrush(Theme.AccentColor) { Opacity = 0.55 * trail };
            glow.Freeze();
            var pen = new Pen(glow, 9 * (0.55 + 0.45 * trail)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, Arc(shown, _trailTo));
        }
        if (shown > 0.5) dc.DrawGeometry(null, _fill, Arc(0, shown));

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var number = new FormattedText(Text ?? $"{shown:0}%", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _number, size * 0.22, Theme.Fg, dpi);
        var caption = new FormattedText(Caption, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _label, 11.5, Theme.Dim, dpi);
        double top = center.Y - (number.Height + caption.Height) / 2;
        dc.DrawText(number, new Point(center.X - number.Width / 2, top));
        dc.DrawText(caption, new Point(center.X - caption.Width / 2, top + number.Height - 2));
    }
}
