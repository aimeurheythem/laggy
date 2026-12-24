using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Laggy;

/// <summary>
/// The shape of every card: very round corners and a soft notch in the middle of the top edge, filled with a gradient.
/// Art goes behind the content and is cut to the same shape.
/// </summary>
internal class NotchCard : Grid
{
    private readonly System.Windows.Shapes.Path _shadow = new() { IsHitTestVisible = false }, _shape = new();
    private readonly Grid _art = new() { IsHitTestVisible = false };
    private readonly double _radius, _notch, _depth;
    /// <summary>What sits on the card.</summary>
    public Grid Body { get; } = new();

    public NotchCard(double radius, double notchWidth, double notchDepth, Brush fill, bool shadow = false)
    {
        (_radius, _notch, _depth) = (radius, notchWidth / 2, notchDepth);
        _shape.Fill = fill;
        if (shadow)
        {
            _shadow.Fill = Theme.Bg;
            _shadow.Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 9, Direction = 270, Opacity = 0.34, Color = Color.FromRgb(0x18, 0x10, 0x20) };
            Children.Add(_shadow);
        }
        Children.Add(_shape);
        Children.Add(_art);
        Children.Add(Body);
        SizeChanged += (_, e) => _shape.Data = _art.Clip = _shadow.Data = Outline(e.NewSize.Width, e.NewSize.Height, _radius, _notch, _depth);
    }

    /// <summary>Two colours from top to bottom, plain above the first stop and below the second.</summary>
    public static LinearGradientBrush Fade(SolidColorBrush top, SolidColorBrush bottom, double from, double to)
    {
        var b = new LinearGradientBrush(new GradientStopCollection { new(top.Color, from), new(bottom.Color, to) }, new Point(0, 0), new Point(0, 1));
        b.Freeze();
        return b;
    }

    /// <summary>Puts a picture on the card that fades out at its top and bottom.</summary>
    /// <param name="top">Where the picture starts and ends, as fractions of the card's height.</param>
    /// <param name="fade">Four stops: clear, solid, solid, clear, as fractions of the picture's height.</param>
    public Rectangle Art(Brush picture, double top, double bottom, params double[] fade)
    {
        var mask = new LinearGradientBrush(new GradientStopCollection
        {
            new(Colors.Transparent, fade[0]), new(Colors.Black, fade[1]), new(Colors.Black, fade[2]), new(Colors.Transparent, fade[3]),
        }, new Point(0, 0), new Point(0, 1));
        mask.Freeze();
        var art = new Rectangle { Fill = picture, OpacityMask = mask };
        RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
        _art.RowDefinitions.Clear();
        foreach (var part in new[] { top, bottom - top, 1 - bottom }) _art.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(0, part), GridUnitType.Star) });
        SetRow(art, 1);
        _art.Children.Add(art);
        return art;
    }

    /// <summary>The card's outline. Without a notch depth it is a rounded box with the same soft corners.</summary>
    internal static Geometry Outline(double w, double h, double r, double notch, double depth)
    {
        double k = r * 0.26, m = w / 2; // k: how close the corner's curve comes to the corner itself
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(0, r), true, true);
            c.BezierTo(new Point(0, k), new Point(k, 0), new Point(r, 0), true, true);
            if (depth > 0)
            {
                c.LineTo(new Point(m - notch, 0), true, true);
                c.BezierTo(new Point(m - notch * 0.54, 0), new Point(m - notch * 0.49, depth), new Point(m, depth), true, true);
                c.BezierTo(new Point(m + notch * 0.49, depth), new Point(m + notch * 0.54, 0), new Point(m + notch, 0), true, true);
            }
            c.LineTo(new Point(w - r, 0), true, true);
            c.BezierTo(new Point(w - k, 0), new Point(w, k), new Point(w, r), true, true);
            c.LineTo(new Point(w, h - r), true, true);
            c.BezierTo(new Point(w, h - k), new Point(w - k, h), new Point(w - r, h), true, true);
            c.LineTo(new Point(r, h), true, true);
            c.BezierTo(new Point(k, h), new Point(0, h - k), new Point(0, h - r), true, true);
        }
        g.Freeze();
        return g;
    }
}
