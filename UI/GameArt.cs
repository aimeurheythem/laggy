using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Laggy;

/// <summary>
/// A game's art, read from the player's own Steam library cache (nothing is downloaded or shipped with Laggy).
/// Steam keeps it as appcache\librarycache\&lt;appid&gt;\&lt;hash&gt;\library_hero.jpg on current clients and
/// &lt;appid&gt;_library_hero.jpg on older ones. Null when Steam or the file isn't there.
/// </summary>
internal static class GameArt
{
    /// <summary>The wide banner, 1920 x 620.</summary>
    public static BitmapImage? Hero(int appId) => Load(appId, 1920, "library_hero.jpg");

    /// <summary>The tall box art, 300 x 450.</summary>
    public static BitmapImage? Capsule(int appId) => Load(appId, 300, "library_600x900.jpg", "library_capsule.jpg");

    public static string? SteamFolder() =>
        (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string)?.Replace('/', '\\');

    private static BitmapImage? Load(int appId, int width, params string[] names)
    {
        try
        {
            if (SteamFolder() is not { } steam) return null;
            var cache = Path.Combine(steam, "appcache", "librarycache");
            var file = names.Select(n => Find(Path.Combine(cache, appId.ToString()), n) ?? Old(Path.Combine(cache, $"{appId}_{n}"))).FirstOrDefault(f => f != null);
            if (file == null) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // the file isn't kept open
            image.DecodePixelWidth = width;
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException) { return null; }
    }

    private static string? Old(string file) => File.Exists(file) ? file : null;

    private static string? Find(string folder, string name) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories).FirstOrDefault() : null;

    /// <summary>The Steam app id in a launch link like steam://rungameid/1665460, or null.</summary>
    public static int? AppId(string? link) =>
        link != null && link.LastIndexOf('/') is int i and >= 0 && int.TryParse(link[(i + 1)..], out var id) ? id : null;
}

/// <summary>
/// How a game's art is cut for its cards: where the main figure stands in the banner, which part of the box art fits the
/// small card, and where the face for the round picture is. Hand-measured for the known games, centred for the rest.
/// </summary>
/// <param name="HeroX">Left edge of the figure's 480 px window in the 1920 px banner, as a fraction.</param>
/// <param name="FocusY">How far down the wide crop on Game Booster sits, 0 top to 1 bottom.</param>
/// <param name="SmallCut">Left, top and width of the small card's part of the box art; null uses the banner.</param>
/// <param name="Face">Left, top and width of the round picture, in the box art or, with <paramref name="FaceInHero"/>, the banner.</param>
internal sealed record GameLook(double HeroX, double FocusY, (double X, double Y, double W)? SmallCut, (double X, double Y, double W) Face, bool FaceInHero = false, GamePalette? Palette = null)
{
    public static readonly GameLook Default = new(0.375, 0.4, (0.05, 0.02, 0.9), (0.2, 0.12, 0.6));

    private static readonly Dictionary<int, GameLook> Known = new()
    {
        [1665460] = new(.5687, 0, null, (.08, .027, .293), Palette: GamePalette.Of("c9c6ef d9c6ee 7a6cc8 5446a8 3f3389 2b2165 231c40 5a4f7c")),
        [730] = new(.5938, .22, null, (.453, .188, .373), Palette: GamePalette.Of("eaa040 f0b264 ab6a20 95540e 74400a 4d2904 2b1a08 6b4310")),
        [2483190] = new(.4437, .78, (.187, .277, .8), (.509, .243, .156), true, GamePalette.Of("eef0f3 dfe1e6 7c7e89 63656f 474953 2c2d34 23242a 5c5e68")),
        [4262460] = new(.0219, .70, (.093, .286, .827), (.333, .313, .347), Palette: GamePalette.Of("8fbfe0 dcb88a a0733f 80562b 5f3f1d 3f280f 2a1d10 5f4224")),
        [578080] = new(.3969, .40, (.08, 0, .827), (.333, .196, .373), Palette: GamePalette.Of("cfc4cf bdb2ae 81768a 655b6c 4a4151 2f2934 241f26 4f464d")),
        [1659040] = new(.6031, .12, (.133, 0, .72), (.678, .039, .100), true, GamePalette.Of("c9b4b6 cbb0b1 a5454d 8c2b33 671b22 430d12 2a1316 643c40")),
        [1938090] = new(.3125, .45, (.027, 0, .907), (.013, .134, .453), Palette: GamePalette.Of("cbbd94 d2c294 8f7836 765e24 574414 372a09 272009 5a4d22")),
        [814380] = new(.3844, .62, (.16, .027, .8), (.573, .054, .320), Palette: GamePalette.Of("b9bccb e0bc98 a5663f 8a4b28 642f14 421c09 26190f 5f412c")),
    };

    public static GameLook Of(int? appId) => appId is { } id && Known.TryGetValue(id, out var look) ? look : Default;

    /// <summary>The small card's picture, 404 x 520.</summary>
    public BitmapSource? SmallArt(BitmapSource? capsule, BitmapSource? hero)
    {
        if (SmallCut is { } c && capsule != null)
            return Cut(capsule, c.X * capsule.PixelWidth, c.Y * capsule.PixelHeight, c.W * capsule.PixelWidth, c.W * capsule.PixelWidth * 520 / 404, 404);
        if (hero != null) return Cut(hero, HeroX * hero.PixelWidth, 0, hero.PixelHeight * 404.0 / 520, hero.PixelHeight, 404);
        return capsule == null ? null : Cut(capsule, 0, 0, capsule.PixelWidth, capsule.PixelWidth * 520.0 / 404, 404);
    }

    public Brush Avatar(BitmapSource? capsule, BitmapSource? hero, BitmapSource? icon)
    {
        var source = FaceInHero ? hero : capsule;
        BitmapSource? face = source != null
            ? Cut(source, Face.X * source.PixelWidth, Face.Y * source.PixelHeight, Face.W * source.PixelWidth, Face.W * source.PixelWidth, 144)
            : hero != null ? Cut(hero, HeroX * hero.PixelWidth, 0, 480, 480, 144) : icon;
        if (face == null) return Theme.Control;
        var brush = new ImageBrush(face) { Stretch = Stretch.UniformToFill };
        brush.Freeze();
        return brush;
    }

    /// <summary>The part of the banner that fills a tall box: the full height, the figure where the design puts it.</summary>
    public Rect Tall(double aspect)
    {
        double w = Math.Min(1920, 620 * aspect), x = HeroX * 1920 + (480 - w) * 0.6;
        return new Rect(Math.Clamp(x, 0, 1920 - w) / 1920, 0, w / 1920, 1);
    }

    /// <summary>The part of the banner that fills a wide box: the figure's face, centred.</summary>
    public Rect Wide(double aspect)
    {
        double h = Math.Min(620, 480 / 1.6), w = Math.Min(1920, h * aspect), x = HeroX * 1920 + 240 - w / 2;
        return new Rect(Math.Clamp(x, 0, 1920 - w) / 1920, (620 - h) * FocusY / 620, w / 1920, h / 620);
    }

    private static BitmapSource Cut(BitmapSource image, double x, double y, double w, double h, int width)
    {
        int left = (int)Math.Clamp(x, 0, image.PixelWidth - 1), top = (int)Math.Clamp(y, 0, image.PixelHeight - 1);
        var rect = new Int32Rect(left, top, Math.Max(1, (int)Math.Min(w, image.PixelWidth - left)), Math.Max(1, (int)Math.Min(h, image.PixelHeight - top)));
        BitmapSource cut = new CroppedBitmap(image, rect);
        if (rect.Width > width) cut = new TransformedBitmap(cut, new ScaleTransform((double)width / rect.Width, (double)width / rect.Width));
        // Copied, so the full banner behind the cut can be freed.
        var copy = new CachedBitmap(cut, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        copy.Freeze();
        return copy;
    }
}
