using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class CodecDialogMatcherTests
{
    [Fact]
    public void IsGeoCodecDefogDialog_MatchesExactCodecPopupSignature()
    {
        var matched = CodecDialogMatcher.IsGeoCodecDefogDialog(
            "#32770",
            string.Empty,
            ["Ok", "Cancel", "Defog", "Stabilization"]);

        Assert.True(matched);
    }

    [Fact]
    public void IsGeoCodecDefogDialog_IgnoresTitledDialogsAndNonDialogs()
    {
        Assert.False(CodecDialogMatcher.IsGeoCodecDefogDialog(
            "#32770",
            "Application Update",
            ["Defog", "Stabilization"]));

        Assert.False(CodecDialogMatcher.IsGeoCodecDefogDialog(
            "Window",
            string.Empty,
            ["Defog", "Stabilization"]));

        Assert.False(CodecDialogMatcher.IsGeoCodecDefogDialog(
            "#32770",
            string.Empty,
            ["Defog", "Cancel"]));

        Assert.False(CodecDialogMatcher.IsGeoCodecDefogDialog(
            "#32770",
            null,
            null));
    }
}
