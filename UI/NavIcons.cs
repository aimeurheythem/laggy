using System.Windows;
using System.Windows.Media;

namespace Laggy;

/// <summary>
/// Full-colour navigation icons in the style of Windows 11 Settings: small filled shapes with a soft
/// top-to-bottom gradient, drawn on a 20 x 20 grid.
/// </summary>
internal static class NavIcons
{
    private static Brush G(string top, string bottom)
    {
        var brush = new LinearGradientBrush(C(top), C(bottom), new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }

    private static Brush S(string hex)
    {
        var brush = new SolidColorBrush(C(hex));
        brush.Freeze();
        return brush;
    }

    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static readonly Brush White = S("#FFFFFF");
    private static readonly Brush Soft = S("#66FFFFFF");

    /// <summary>Filled shapes, then optional strokes, drawn in order.</summary>
    private static DrawingImage Draw(params (string Data, Brush? Fill, Brush? Stroke, double Width)[] parts)
    {
        var group = new DrawingGroup();
        // A clear 20 x 20 frame keeps every icon the same size.
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 20, 20))));
        foreach (var (data, fill, stroke, width) in parts)
        {
            Pen? pen = stroke == null ? null : new Pen(stroke, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            group.Children.Add(new GeometryDrawing(fill, pen, Geometry.Parse(data)));
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static (string, Brush?, Brush?, double) F(string data, Brush fill) => (data, fill, null, 0);
    private static (string, Brush?, Brush?, double) L(string data, Brush stroke, double width) => (data, null, stroke, width);

    public static readonly ImageSource Dashboard = Draw(
        F("M10,1.6 L18.4,8.6 C18.8,8.9 19,9.4 19,9.9 V17 C19,17.9 18.3,18.6 17.4,18.6 H12.6 V12.8 H7.4 V18.6 H2.6 C1.7,18.6 1,17.9 1,17 V9.9 C1,9.4 1.2,8.9 1.6,8.6 Z", G("#5FD0FF", "#1A7FE0")),
        F("M7.4,12.8 H12.6 V18.6 H7.4 Z", G("#C8EEFF", "#86D3FF")));

    public static readonly ImageSource Booster = Draw(
        F("M11.8,0.8 L3.2,11.2 C2.9,11.6 3.2,12.1 3.6,12.1 H8.6 L7.4,19 C7.3,19.4 7.8,19.6 8.1,19.3 L16.8,8.8 C17.1,8.4 16.8,7.9 16.4,7.9 H11.4 L12.6,1.1 C12.7,0.7 12.1,0.5 11.8,0.8 Z", G("#FFD54A", "#FF8A00")));

    public static readonly ImageSource Games = Draw(
        F("M6,4.6 H14 C17,4.6 18.6,7.4 19.2,11.6 C19.6,14.6 18.6,16.4 16.8,16.4 C15.6,16.4 14.8,15.4 13.9,14.2 C13.6,13.8 13.2,13.6 12.7,13.6 H7.3 C6.8,13.6 6.4,13.8 6.1,14.2 C5.2,15.4 4.4,16.4 3.2,16.4 C1.4,16.4 0.4,14.6 0.8,11.6 C1.4,7.4 3,4.6 6,4.6 Z", G("#B9B9C6", "#6E6E80")),
        F("M5,7.6 H6.4 V9 H7.8 V10.4 H6.4 V11.8 H5 V10.4 H3.6 V9 H5 Z", White),
        F("M13.6,8.4 A0.95,0.95 0 1 1 13.59,8.4 Z M15.6,10.4 A0.95,0.95 0 1 1 15.59,10.4 Z", G("#7FD8FF", "#2E9BF0")));

    public static readonly ImageSource NetworkOptimizer = Draw(
        F("M10,18.6 L0.9,7.4 C5.9,2.4 14.1,2.4 19.1,7.4 Z", G("#4BE3E0", "#0E8FB8")),
        F("M10,18.6 L5.1,12.6 C7.8,10 12.2,10 14.9,12.6 Z", Soft));

    /// <summary>An "i" in a circle: this PC and its state.</summary>
    public static readonly ImageSource About = Draw(
        F("M10,1 A9,9 0 1 1 9.99,1 Z", G("#B9B9C6", "#6E6E80")),
        F("M10,4.6 A1.25,1.25 0 1 1 9.99,4.6 Z M8.9,8.4 H11.1 V15.4 H8.9 Z", White));

    /// <summary>Two speech bubbles: players talking.</summary>
    public static readonly ImageSource Community = Draw(
        F("M8.6,1.6 H16.4 C17.8,1.6 19,2.8 19,4.2 V8 C19,9.3 18.3,10.4 17.4,10.6 V13.4 C17.4,13.8 16.9,14 16.6,13.7 L13.6,10.6 H8.6 C7.2,10.6 6,9.4 6,8 V4.2 C6,2.8 7.2,1.6 8.6,1.6 Z", G("#9FD8FF", "#3A8EE6")),
        ("M3.6,6 H11.4 C12.8,6 14,7.2 14,8.6 V12.4 C14,13.8 12.8,15 11.4,15 H6.6 L3.4,18.2 C3.1,18.5 2.6,18.3 2.6,17.9 V15 C1.7,14.8 1,13.7 1,12.4 V8.6 C1,7.2 2.2,6 3.6,6 Z",
            G("#7FE6A8", "#1FA35C"), S("#202020"), 1.1),
        F("M4.6,9.6 A0.9,0.9 0 1 1 4.59,9.6 Z M7.5,9.6 A0.9,0.9 0 1 1 7.49,9.6 Z M10.4,9.6 A0.9,0.9 0 1 1 10.39,9.6 Z", White));

    public static readonly ImageSource Input = Draw(
        F("M10,1 C14,1 16.2,3.6 16.2,7.4 V12.6 C16.2,16.4 13.8,19 10,19 C6.2,19 3.8,16.4 3.8,12.6 V7.4 C3.8,3.6 6,1 10,1 Z", G("#D9D9E2", "#8C8C9C")),
        F("M9.4,1.05 C5.9,1.3 3.8,3.8 3.8,7.4 V8.6 H9.4 Z", G("#5FD0FF", "#1A7FE0")),
        L("M10,4 V6.4", S("#4A4A55"), 1.4));

    public static readonly ImageSource Gpu = Draw(
        F("M2.4,2.6 H17.6 C18.4,2.6 19,3.2 19,4 V13 C19,13.8 18.4,14.4 17.6,14.4 H2.4 C1.6,14.4 1,13.8 1,13 V4 C1,3.2 1.6,2.6 2.4,2.6 Z", G("#7FB2FF", "#3B5BDB")),
        F("M2.6,4.2 H17.4 V12.8 H2.6 Z", G("#9FE3FF", "#3D8BFF")),
        F("M7.4,15.6 H12.6 L13.2,17.8 H6.8 Z", G("#A9A9B6", "#6E6E80")));

    public static readonly ImageSource Power = Draw(
        F("M5.6,3 H14.4 C15.9,3 17,4.1 17,5.6 V14.4 C17,15.9 15.9,17 14.4,17 H5.6 C4.1,17 3,15.9 3,14.4 V5.6 C3,4.1 4.1,3 5.6,3 Z", G("#FFC46B", "#F07A1A")),
        F("M7,7 H13 V13 H7 Z", G("#FFE7B8", "#FFC46B")),
        L("M7,1 V3 M10,1 V3 M13,1 V3 M7,17 V19 M10,17 V19 M13,17 V19 M1,7 H3 M1,10 H3 M1,13 H3 M17,7 H19 M17,10 H19 M17,13 H19", S("#9A9AA8"), 1.2));

    public static readonly ImageSource Network = Draw(
        F("M10,1 A9,9 0 1 1 9.99,1 Z", G("#5FD0FF", "#1A6FD8")),
        L("M1.4,10 H18.6 M10,1.2 C6.8,4 6.8,16 10,18.8 M10,1.2 C13.2,4 13.2,16 10,18.8 M2.8,5.6 H17.2 M2.8,14.4 H17.2", S("#B3FFFFFF"), 1));

    public static readonly ImageSource Windows = Draw(
        F("M2.4,2 H8.6 C9.4,2 10,2.6 10,3.4 V16.6 C10,17.4 9.4,18 8.6,18 H2.4 C1.6,18 1,17.4 1,16.6 V3.4 C1,2.6 1.6,2 2.4,2 Z", G("#5FD0FF", "#1A7FE0")),
        F("M12.4,2 H17.6 C18.4,2 19,2.6 19,3.4 V8.6 C19,9.4 18.4,9.6 17.6,9.6 H12.4 C11.6,9.6 11,9.4 11,8.6 V3.4 C11,2.6 11.6,2 12.4,2 Z", G("#9EE6FF", "#4FB8FF")),
        F("M12.4,10.4 H17.6 C18.4,10.4 19,10.6 19,11.4 V16.6 C19,17.4 18.4,18 17.6,18 H12.4 C11.6,18 11,17.4 11,16.6 V11.4 C11,10.6 11.6,10.4 12.4,10.4 Z", G("#7FB2FF", "#3B5BDB")));

    public static readonly ImageSource Privacy = Draw(
        F("M10,0.9 L17.4,3.8 C17.8,4 18,4.3 18,4.7 V9.4 C18,14 14.8,17.6 10,19.2 C5.2,17.6 2,14 2,9.4 V4.7 C2,4.3 2.2,4 2.6,3.8 Z", G("#C9C9D4", "#7C7C8E")),
        L("M6.6,10 L9,12.4 L13.6,7.6", White, 1.8));

    public static readonly ImageSource Services = Draw(
        F(Gear(10, 10, 9.2, 6.8, 8), G("#C9C9D4", "#7C7C8E")),
        F("M10,7 A3,3 0 1 1 9.99,7 Z", S("#3A3A46")));

    public static readonly ImageSource Cleanup = Draw(
        F("M13.2,0.8 L15.2,1.8 L11.4,9.6 L9.4,8.6 Z", G("#C8A27A", "#8B6340")),
        F("M7.4,8 L13.6,11 C14,11.2 14.1,11.6 14,12 L11.4,18.6 C11.2,19.1 10.7,19.3 10.2,19.1 L1.8,15.4 C1.3,15.2 1.1,14.6 1.4,14.1 L5.6,8.6 C6,8.1 6.8,7.7 7.4,8 Z", G("#7EE07A", "#2E9E4A")),
        L("M5.2,13.2 L4,15.8 M8,14.4 L7,17 M10.8,15.4 L10,17.8", S("#99FFFFFF"), 1));

    public static readonly ImageSource Startup = Draw(
        F("M10,1 A9,9 0 1 1 9.99,1 Z", G("#FF9A8B", "#E5484D")),
        F("M8,6.2 L14,10 L8,13.8 Z", White));

    public static readonly ImageSource Processes = Draw(
        F("M3.4,2 H16.6 C17.9,2 19,3.1 19,4.4 V15.6 C19,16.9 17.9,18 16.6,18 H3.4 C2.1,18 1,16.9 1,15.6 V4.4 C1,3.1 2.1,2 3.4,2 Z", G("#5FD0FF", "#1A6FD8")),
        L("M3.6,11.4 H6.4 L8.2,7 L11,14.4 L12.8,9.6 H16.4", White, 1.5));

    public static readonly ImageSource Uninstall = Draw(
        F("M3.2,4.4 H16.8 L15.6,17.4 C15.5,18.4 14.7,19 13.8,19 H6.2 C5.3,19 4.5,18.4 4.4,17.4 Z", G("#FF8FA3", "#D63A5A")),
        F("M2,3 H18 C18.6,3 19,3.4 19,4 V4.6 H1 V4 C1,3.4 1.4,3 2,3 Z M7.4,1 H12.6 C13.1,1 13.4,1.3 13.4,1.8 V3 H6.6 V1.8 C6.6,1.3 6.9,1 7.4,1 Z", G("#C9C9D4", "#8C8C9C")),
        L("M8,8 V15.6 M12,8 V15.6", Soft, 1.4));

    public static readonly ImageSource Customization = Draw(
        F("M18.3,1.7 C19,2.4 19,3.4 18.3,4.1 L11.2,11.2 L8.8,8.8 L15.9,1.7 C16.6,1 17.6,1 18.3,1.7 Z", G("#C9C9D4", "#7C7C8E")),
        F("M8,9.6 L10.4,12 L9.4,13 L7,10.6 Z", G("#FFD54A", "#E0A800")),
        F("M6.4,11.4 L8.6,13.6 C8.6,17 5.6,19.2 1,18.8 C2.8,17.2 2,13.6 6.4,11.4 Z", G("#C3A0FF", "#7C4DFF")));

    public static readonly ImageSource Restore = Draw(
        L("M16.4,7 A7,7 0 0 0 3.4,7.8", G("#5FD0FF", "#1A7FE0"), 2.6),
        L("M3.6,13 A7,7 0 0 0 16.6,12.2", G("#5FD0FF", "#1A7FE0"), 2.6),
        F("M17.8,2.8 L17.6,8.4 L12.4,6.6 Z", G("#5FD0FF", "#1A7FE0")),
        F("M2.2,17.2 L2.4,11.6 L7.6,13.4 Z", G("#5FD0FF", "#1A7FE0")));

    /// <summary>
    /// The Laggy logo (the gauge from Assets/Laggy.ico) as vectors, so it stays sharp at any size and DPI.
    /// The gauge is Lucide's "gauge" icon on its 24-unit grid, placed on a 32-unit rounded tile.
    /// </summary>
    public static readonly ImageSource Logo = BuildLogo();

    private static DrawingImage BuildLogo()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(G("#2E2E2E", "#141414"), null, new RectangleGeometry(new Rect(0, 0, 32, 32), 7, 7)));
        var gauge = new DrawingGroup { Transform = new MatrixTransform(1.12, 0, 0, 1.12, 2.56, 4.2) };
        var arc = new Pen(S("#F2F2F2"), 2.1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        gauge.Children.Add(new GeometryDrawing(null, arc, Geometry.Parse("M3.34,19 A10,10 0 1 1 20.66,19")));
        var needle = new Pen(S("#FFD23F"), 2.3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        gauge.Children.Add(new GeometryDrawing(null, needle, Geometry.Parse("M12,14 L16,10")));
        gauge.Children.Add(new GeometryDrawing(S("#FFD23F"), null, new EllipseGeometry(new Point(12, 14), 1.9, 1.9)));
        group.Children.Add(gauge);
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    public static ImageSource For(Category c) => c switch
    {
        Category.Input => Input,
        Category.Gaming => Gpu,
        Category.Power => Power,
        Category.Network => Network,
        Category.Windows => Windows,
        Category.Privacy => Privacy,
        _ => Services,
    };

    /// <summary>Path data for a cog with the given number of teeth.</summary>
    private static string Gear(double cx, double cy, double outer, double inner, int teeth)
    {
        var sb = new System.Text.StringBuilder();
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        double step = Math.PI * 2 / teeth;
        for (int i = 0; i < teeth; i++)
        {
            double a = i * step;
            double[] angles = [a - step * 0.30, a - step * 0.18, a + step * 0.18, a + step * 0.30];
            double[] radii = [inner, outer, outer, inner];
            for (int k = 0; k < 4; k++)
            {
                double x = cx + radii[k] * Math.Cos(angles[k]), y = cy + radii[k] * Math.Sin(angles[k]);
                sb.Append(sb.Length == 0 ? "M" : " L").Append(x.ToString("0.##", ci)).Append(',').Append(y.ToString("0.##", ci));
            }
        }
        return sb.Append(" Z").ToString();
    }
}
