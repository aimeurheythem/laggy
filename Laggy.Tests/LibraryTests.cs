using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Laggy.Net;
using Xunit;

namespace Laggy.Tests;

public class LibraryTests
{
    [Theory]
    [InlineData("Madrid, ES (Google LLC)", "Madrid", "ES")]
    [InlineData("Frankfurt am Main, DE (OVH SAS)", "Frankfurt am Main", "DE")]
    [InlineData("Unknown", null, null)]
    [InlineData(null, null, null)]
    public void A_server_place_gives_its_city_and_country(string? place, string? city, string? country) =>
        Assert.Equal((city, country), Library.Place(place));

    /// <summary>The pictures once had the wrong country's name. Each flag is checked by the colours at its left, middle, right and top.</summary>
    [Theory]
    [InlineData("ES", "red yellow yellow red", 0.12, 0.5, 0.88)]
    [InlineData("FR", "blue white red white", 0.12, 0.5, 0.88)]
    [InlineData("DE", "red red red black", 0.12, 0.5, 0.88)]
    [InlineData("IT", "green white red white", 0.12, 0.5, 0.88)]
    [InlineData("DZ", "green * white *", 0.12, 0.5, 0.92)]
    [InlineData("NL", "white white white red", 0.12, 0.5, 0.88)]
    [InlineData("SE", "blue yellow yellow *", 0.02, 0.5, 0.88)]
    public void A_flag_shows_its_own_country(string country, string colours, double left, double middle, double right)
    {
        Application.ResourceAssembly ??= typeof(Theme).Assembly;
        var image = new FormatConvertedBitmap((BitmapSource)Library.Flag(country)!, PixelFormats.Bgra32, null, 0);
        string At(double x, double y)
        {
            var px = new byte[4];
            image.CopyPixels(new Int32Rect((int)(x * image.PixelWidth), (int)(y * image.PixelHeight), 1, 1), px, 4, 0);
            var (b, g, r) = (px[0], px[1], px[2]);
            return (r, g, b) switch
            {
                ( > 200, > 200, > 200) => "white",
                ( < 60, < 60, < 60) => "black",
                ( > 170, > 140, < 120) => "yellow",
                _ => r > g && r > b ? "red" : g > r && g > b ? "green" : "blue",
            };
        }
        // Spain's and Sweden's own rows: the left point of Spain sits on the red band, Sweden's on the blue field.
        string[] want = colours.Split(' '), got = [At(left, country is "ES" or "SE" ? 0.1 : 0.5), At(middle, 0.5), At(right, 0.5), At(0.5, 0.08)];
        if (country == "ES") got[1] = At(0.75, 0.5); // the middle holds the coat of arms
        for (int i = 0; i < 4; i++) if (want[i] != "*") Assert.Equal(want[i], got[i]);
    }

    [Theory]
    [InlineData(@"D:\Epic\FallGuys\FallGuys_client_game.exe", "Fall Guys")]
    [InlineData(@"D:\Games\Bin\thing.exe", "thing")]
    public void A_file_without_a_name_is_called_after_its_folder(string exe, string name) => Assert.Equal(name, Library.ProductName(exe));

    [Fact]
    public void Steam_play_times_come_from_the_apps_that_have_them()
    {
        var found = Library.PlayTimes("""
            "apps"
            {
                "730"
                {
                    "LastPlayed"    "1766500000"
                    "Playtime"      "113580"
                }
                "570"
                {
                    "cloud"  "1"
                }
                "10"
                {
                    "LastPlayed"    "0"
                }
            }
            """);
        Assert.Equal(113580, found[730].Minutes);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1766500000).LocalDateTime, found[730].Last);
        Assert.False(found.ContainsKey(570));
        Assert.Equal((null, null), found[10]);
    }

    [Fact]
    public void Card_colours_survive_the_way_to_hue_and_back()
    {
        foreach (var c in new[] { Color.FromRgb(0xE8, 0x9A, 0x3C), Color.FromRgb(0x2C, 0x6A, 0x59), Color.FromRgb(0x80, 0x80, 0x80), Color.FromRgb(0x4F, 0x43, 0xAE) })
        {
            var (h, s, l) = GamePalette.Hsl(c);
            var back = GamePalette.FromHsl(h, s, l);
            Assert.InRange(Math.Abs(c.R - back.R) + Math.Abs(c.G - back.G) + Math.Abs(c.B - back.B), 0, 3);
        }
    }
}
