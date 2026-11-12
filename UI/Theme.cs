using System.Windows.Media;

namespace Laggy;

/// <summary>
/// Colours and type. Neutral Windows graphite surfaces, the user's own Windows accent colour, Bahnschrift
/// (Windows' DIN-style face) for headings and measurements and Segoe UI for text.
/// </summary>
public static class Theme
{
    private static SolidColorBrush B(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush B(string hex) => B((Color)ColorConverter.ConvertFromString(hex));

    public static readonly Color AccentColor = ReadAccent();

    // Surfaces, from the window down to a pressed row.
    public static readonly SolidColorBrush Bg = B("#1C1C1C");
    public static readonly SolidColorBrush Layer = B("#242424");
    public static readonly SolidColorBrush LayerStroke = B("#2E2E2E");
    public static readonly SolidColorBrush Group = B("#2D2D2D");
    public static readonly SolidColorBrush GroupHover = B("#343434");
    public static readonly SolidColorBrush Pressed = B("#3A3A3A");
    public static readonly SolidColorBrush Hairline = B("#252525");
    public static readonly SolidColorBrush Stroke = B("#3D3D3D");
    public static readonly SolidColorBrush Control = B("#363636");
    public static readonly SolidColorBrush ControlHover = B("#3E3E3E");

    // Text.
    public static readonly SolidColorBrush Fg = B("#F3F3F3");
    public static readonly SolidColorBrush Sub = B("#B8B8B8");
    public static readonly SolidColorBrush Dim = B("#8A8A8A");

    // Signal colours (Windows 11's own success / caution / critical).
    public static readonly SolidColorBrush Accent = B(AccentColor);
    public static readonly SolidColorBrush AccentSoft = B(Color.FromArgb(0x2E, AccentColor.R, AccentColor.G, AccentColor.B));
    public static readonly SolidColorBrush OnAccent = B("#111111");
    // Accent buttons darken slightly on hover and more when pressed, as Windows 11's do.
    public static readonly SolidColorBrush AccentHover = B(Mix(AccentColor, Colors.Black, 0.10));
    public static readonly SolidColorBrush AccentPressed = B(Mix(AccentColor, Colors.Black, 0.22));
    public static readonly SolidColorBrush Good = B("#6CCB5F");
    public static readonly SolidColorBrush Caution = B("#FCE100");
    public static readonly SolidColorBrush Critical = B("#FF99A4");
    public static readonly SolidColorBrush GoodSoft = B("#2E6CCB5F");
    public static readonly SolidColorBrush CautionSoft = B("#2EFCE100");
    public static readonly SolidColorBrush CriticalSoft = B("#2EFF99A4");

    // Kept names used by older code paths.
    public static SolidColorBrush Amber => Caution;
    public static SolidColorBrush Red => Critical;
    public static SolidColorBrush Line => Stroke;

    public static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily Display = new("Bahnschrift, Segoe UI");
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    /// <summary>The Windows accent colour, in the lighter shade Windows itself uses on dark backgrounds.</summary>
    private static Color ReadAccent()
    {
        var fallback = Color.FromRgb(0x60, 0xCD, 0xFF);
        try
        {
            if (Reg.Get(Reg.User, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette") is byte[] p && p.Length >= 32)
            {
                var c = Color.FromRgb(p[4], p[5], p[6]); // entry 1: "light 2"
                double luminance = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
                return luminance < 0.35 ? Mix(c, Colors.White, 0.35) : c;
            }
        }
        catch { }
        return fallback;
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
