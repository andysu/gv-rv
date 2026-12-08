using Avalonia.Media;
using GvRv.UI;
using Xunit;

namespace GvRv.Tests;

public class AccentPaletteTests
{
    private static readonly Color LightSurface = Color.Parse("#F5F6F8");
    private static readonly Color DarkSurface = Color.Parse("#1E1E1E");

    // GNOME accent colours (Settings → Appearance) and the Fluent default.
    public static TheoryData<string> Accents => new()
    {
        "#3584E4", "#2190A4", "#3A944A", "#C88800", "#ED5B00", "#E62D42", "#D56199", "#9141AC", "#6F8396", "#0078D7"
    };

    [Theory]
    [MemberData(nameof(Accents))]
    public void Compute_ButtonTextAndMarkAreReadableInBothThemes(string hex)
    {
        var accent = Color.Parse(hex);
        foreach (var (surface, dark) in new[] { (LightSurface, false), (DarkSurface, true) })
        {
            var colors = AccentPalette.Compute(accent, surface, dark);

            Assert.True(AccentPalette.Contrast(colors.Button, Colors.White) >= AccentPalette.TextContrast);
            Assert.True(AccentPalette.Contrast(colors.ButtonPointerOver, Colors.White) >= AccentPalette.TextContrast);
            Assert.True(AccentPalette.Contrast(colors.ButtonPressed, Colors.White) >= AccentPalette.TextContrast);
            Assert.True(AccentPalette.Contrast(colors.Mark, surface) >= AccentPalette.GraphicContrast);
            // The hue of the system colour stays.
            Assert.InRange(HueDistance(accent, colors.Button), 0, 6);
            Assert.InRange(HueDistance(accent, colors.Mark), 0, 6);
        }
    }

    [Fact]
    public void Compute_ReadableColourStaysAsItIs()
    {
        var purple = Color.Parse("#9141AC");

        var colors = AccentPalette.Compute(purple, LightSurface, dark: false);

        Assert.Equal(purple, colors.Button);
        Assert.Equal(purple, colors.Mark);
    }

    [Fact]
    public void Compute_GnomeBlueGetsDarkerForWhiteText()
    {
        var blue = Color.Parse("#3584E4");

        var button = AccentPalette.Compute(blue, LightSurface, dark: false).Button;

        Assert.True(AccentPalette.Contrast(blue, Colors.White) < AccentPalette.TextContrast);
        Assert.True(AccentPalette.ToHsl(button).L < AccentPalette.ToHsl(blue).L);
    }

    private static double HueDistance(Color a, Color b)
    {
        var d = Math.Abs(AccentPalette.ToHsl(a).H - AccentPalette.ToHsl(b).H) % 360;
        return Math.Min(d, 360 - d);
    }
}
