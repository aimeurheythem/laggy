using System.Windows.Media;

namespace Laggy;

/// <summary>
/// Colours and type. Plum surfaces, one yellow accent with dark ink on it, and Outfit for all text.
/// </summary>
public static class Theme
{
    private static SolidColorBrush B(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    internal static SolidColorBrush B(string hex) => B((Color)ColorConverter.ConvertFromString(hex));

    public static readonly Color AccentColor = Color.FromRgb(0xFF, 0xD2, 0x3F);

    // Surfaces, from the window down to a pressed row.
    public static readonly SolidColorBrush Bg = B("#372E41");
    public static readonly SolidColorBrush Layer = B("#3D3448");
    public static readonly SolidColorBrush LayerStroke = B("#48404F");
    public static readonly SolidColorBrush Group = B("#5A5364");
    public static readonly SolidColorBrush GroupHover = B("#645D6F");
    public static readonly SolidColorBrush Pressed = B("#4D4356");
    public static readonly SolidColorBrush Hairline = B("#48404F");
    public static readonly SolidColorBrush Stroke = B("#766C82");
    public static readonly SolidColorBrush Control = B("#433A4B");
    public static readonly SolidColorBrush ControlHover = B("#4F4559");

    // Text.
    public static readonly SolidColorBrush Fg = B("#FFFFFF");
    public static readonly SolidColorBrush Sub = B("#D9D2E1");
    public static readonly SolidColorBrush Dim = B("#CDC5D6");

    // Signal colours: success / caution / critical.
    public static readonly SolidColorBrush Accent = B(AccentColor);
    public static readonly SolidColorBrush AccentSoft = B(Color.FromArgb(0x2E, AccentColor.R, AccentColor.G, AccentColor.B));
    public static readonly SolidColorBrush OnAccent = B("#2B2333");
    // Accent buttons darken slightly on hover and more when pressed, as Windows 11's do.
    public static readonly SolidColorBrush AccentHover = B(Mix(AccentColor, Colors.Black, 0.10));
    public static readonly SolidColorBrush AccentPressed = B(Mix(AccentColor, Colors.Black, 0.22));
    // The main button and the chosen part of a strip: white with dark ink.
    public static readonly SolidColorBrush Primary = B("#FFFFFF");
    public static readonly SolidColorBrush PrimaryHover = B("#E9E2F0");
    public static readonly SolidColorBrush PrimaryPressed = B("#D3CBDC");
    /// <summary>A switch or check box that is on.</summary>
    public static readonly SolidColorBrush On = B("#F3DC74");
    public static readonly SolidColorBrush Good = B("#6FE0A8");
    public static readonly SolidColorBrush Caution = B("#FFB866");
    public static readonly SolidColorBrush Critical = B("#FFB5AC");
    public static readonly SolidColorBrush GoodSoft = B("#2E6FE0A8");
    public static readonly SolidColorBrush CautionSoft = B("#2EFFB866");
    public static readonly SolidColorBrush CriticalSoft = B("#2EFFB5AC");

    // Kept names used by older code paths.
    /// <summary>Quiet text on a grey panel: table headings and second lines.</summary>
    public static readonly SolidColorBrush Soft = B("#D3CBDC");
    /// <summary>The dot on a rail icon or the bell.</summary>
    public static readonly SolidColorBrush Alert = B("#FF6B5E");
    public static SolidColorBrush Red => Critical;
    public static SolidColorBrush Line => Stroke;

    /// <summary>Outfit, shipped inside Laggy (Assets/Fonts, SIL Open Font License), in weights 400 to 800.</summary>
    // PackUriHelper.Create also registers the pack: scheme, which plain code (unit tests) runs without.
    public static readonly FontFamily Font = new(System.IO.Packaging.PackUriHelper.Create(new Uri("application:///")), "/Laggy;component/Assets/Fonts/#Outfit, Segoe UI");
    public static readonly FontFamily Display = Font;
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
