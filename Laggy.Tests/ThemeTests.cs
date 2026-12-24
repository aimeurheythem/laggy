using System.Windows;
using System.Windows.Media;
using Xunit;

namespace Laggy.Tests;

public class ThemeTests
{
    [Theory]
    [InlineData(400)]
    [InlineData(500)]
    [InlineData(600)]
    [InlineData(700)]
    [InlineData(800)]
    public void The_app_font_is_the_shipped_Outfit_in_every_weight(int weight)
    {
        Application.ResourceAssembly ??= typeof(Theme).Assembly; // also sets up pack: resources, as a running app does
        var face = new Typeface(Theme.Font, FontStyles.Normal, FontWeight.FromOpenTypeWeight(weight), FontStretches.Normal);
        Assert.True(face.TryGetGlyphTypeface(out var glyphs));
        Assert.Contains("Outfit", glyphs.FamilyNames.Values.First());
        Assert.Equal(weight, glyphs.Weight.ToOpenTypeWeight());
        Assert.Equal(StyleSimulations.None, glyphs.StyleSimulations);
    }
}
