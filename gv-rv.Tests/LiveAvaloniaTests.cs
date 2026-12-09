using System.Globalization;
using System.Resources;
using GvLive.Avalonia;
using GvRv.Imaging;
using GvRv.UI;
using Xunit;

namespace GvRv.Tests;

public class LiveAvaloniaTests
{
    [Theory]
    [InlineData(0, 0, 4)]
    [InlineData(0, 3, 3)]
    [InlineData(0, 12, 8)]
    [InlineData(1, 9, 1)]
    [InlineData(6, 2, 6)]
    [InlineData(8, 0, 8)]
    public void VisibleTileCount_MatchesWpfRules(int mode, int cameras, int expected) =>
        Assert.Equal(expected, LiveGridLayout.VisibleTileCount(mode, cameras));

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(2, 1, 2)]
    [InlineData(3, 2, 2)]
    [InlineData(4, 2, 2)]
    [InlineData(5, 2, 3)]
    [InlineData(6, 2, 3)]
    [InlineData(8, 2, 4)]
    public void Shape_MatchesWpfRules(int tiles, int rows, int columns) =>
        Assert.Equal((rows, columns), LiveGridLayout.Shape(tiles));

    [Fact]
    public void Bgr24ToBgra_CopiesPixelsAndSetsOpaqueAlpha()
    {
        // 2x2, source stride 8 (6 bytes of pixels + 2 padding), destination stride 12 (8 + 4 padding).
        byte[] source = [1, 2, 3, 4, 5, 6, 0, 0, 7, 8, 9, 10, 11, 12, 0, 0];
        var destination = new byte[24];

        FramePixels.Bgr24ToBgra(source, 8, destination, 12, 2, 2);

        Assert.Equal(new byte[] { 1, 2, 3, 255, 4, 5, 6, 255, 0, 0, 0, 0, 7, 8, 9, 255, 10, 11, 12, 255, 0, 0, 0, 0 }, destination);
    }

    [Fact]
    public void Bgr24ToBgra_RejectsSmallBuffer() =>
        Assert.Throws<ArgumentException>(() => FramePixels.Bgr24ToBgra(new byte[6], 6, new byte[4], 4, 2, 1));

    /// <summary>The linked WPF resources load under the Avalonia names in both languages.</summary>
    [Fact]
    public void SharedStrings_LoadInEnglishAndUkrainian()
    {
        var resources = new ResourceManager("GvLive.Avalonia.Resources.Strings", typeof(Loc).Assembly);
        var en = resources.GetString("BtnConnect", CultureInfo.GetCultureInfo("en"));
        var uk = resources.GetString("BtnConnect", CultureInfo.GetCultureInfo("uk"));

        Assert.False(string.IsNullOrEmpty(en));
        Assert.False(string.IsNullOrEmpty(uk));
        Assert.NotEqual(en, uk);
    }

    [Theory]
    [InlineData("ThemeSystem")]
    [InlineData("ThemeDay")]
    [InlineData("ThemeNight")]
    [InlineData("BtnMore")]
    [InlineData("TileMotion")]
    [InlineData("TileQualityHiToolTip")]
    [InlineData("TileQualityLowToolTip")]
    [InlineData("LblLanguage")]
    [InlineData("LblConnection")]
    [InlineData("HintFullscreen")]
    public void MenuStrings_ExistInBothLanguages(string key)
    {
        var resources = new ResourceManager("GvLive.Avalonia.Resources.Strings", typeof(Loc).Assembly);
        var en = resources.GetString(key, CultureInfo.GetCultureInfo("en"));
        var uk = resources.GetString(key, CultureInfo.GetCultureInfo("uk"));
        Assert.False(string.IsNullOrEmpty(en));
        Assert.False(string.IsNullOrEmpty(uk));
        Assert.NotEqual(en, uk);
    }

    [Fact]
    public void Osd_ShowsNumberResolutionAndShortTime()
    {
        Assert.Equal("1", Osd.CameraNumber(0));
        Assert.Equal("9", Osd.CameraNumber(8));
        Assert.Equal("320×240", Osd.Resolution(320, 240));
        var time = new DateTime(2026, 12, 8, 10, 23, 57);
        Assert.Equal("08.12 10:23:57", Osd.Timestamp(time, narrow: false));
        Assert.Equal("10:23:57", Osd.Timestamp(time, narrow: true));
    }
}
