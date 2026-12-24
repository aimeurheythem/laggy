using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Laggy;

/// <summary>
/// A game's banner art, read from the player's own Steam library cache (nothing is downloaded or shipped with Laggy).
/// Steam keeps it as appcache\librarycache\&lt;appid&gt;\&lt;hash&gt;\library_hero.jpg on current clients and
/// &lt;appid&gt;_library_hero.jpg on older ones. Null when Steam or the file isn't there.
/// </summary>
internal static class GameArt
{
    public static BitmapImage? Hero(int appId)
    {
        try
        {
            if ((Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string)?.Replace('/', '\\') is not { } steam)
                return null;
            var cache = Path.Combine(steam, "appcache", "librarycache");
            var file = Find(Path.Combine(cache, appId.ToString()), "library_hero.jpg")
                ?? (File.Exists(Path.Combine(cache, $"{appId}_library_hero.jpg")) ? Path.Combine(cache, $"{appId}_library_hero.jpg") : null);
            if (file == null) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // the file isn't kept open
            image.DecodePixelWidth = 1600;                 // card width on a large screen; the full 3840 would waste memory
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException) { return null; }
    }

    private static string? Find(string folder, string name) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories).FirstOrDefault() : null;

    /// <summary>The Steam app id in a launch link like steam://rungameid/1665460, or null.</summary>
    public static int? AppId(string? link) =>
        link != null && link.LastIndexOf('/') is int i and >= 0 && int.TryParse(link[(i + 1)..], out var id) ? id : null;
}
