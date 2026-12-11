using GvRv.Core.Services;
using GvRv.UI;
using Xunit;

namespace GvRv.Tests;

public class UpdateTextsTests
{
    [Theory]
    [InlineData("en", "Updates", "Check for updates", "Check for Updates…", "Later", "Check for updates on startup")]
    [InlineData("uk", "Оновлення", "Перевірити оновлення", "Перевірити оновлення…", "Пізніше", "Перевіряти оновлення під час запуску")]
    public void Labels_LocalizeForEnglishAndUkrainian(
        string lang,
        string title,
        string menu,
        string macMenu,
        string later,
        string autoCheck)
    {
        Assert.Equal(title, UpdateTexts.Title(lang));
        Assert.Equal(menu, UpdateTexts.CheckMenu(lang));
        Assert.Equal(macMenu, UpdateTexts.CheckMacMenu(lang));
        Assert.Equal(later, UpdateTexts.Later(lang));
        Assert.Equal(lang == "uk" ? "Скасувати" : "Cancel", UpdateTexts.Cancel(lang));
        Assert.Equal(autoCheck, UpdateTexts.AutoCheck(lang));
    }

    [Theory]
    [InlineData(UpdateInstallMode.RunInstaller)]
    [InlineData(UpdateInstallMode.ReplaceAppBundle)]
    [InlineData(UpdateInstallMode.OpenPackage)]
    [InlineData(UpdateInstallMode.ReplaceAppImage)]
    [InlineData(UpdateInstallMode.OpenReleasePage)]
    public void Note_NamesTheApplicationInBothLanguages(UpdateInstallMode mode)
    {
        var en = UpdateTexts.Note("en", mode, "gv-live");
        var uk = UpdateTexts.Note("uk", mode, "gv-live");

        Assert.Contains("gv-live", en);
        Assert.Contains("gv-live", uk);
        Assert.NotEqual(en, uk);
    }

    [Fact]
    public void Note_DiffersByInstallMethod()
    {
        var replace = UpdateTexts.Note("en", UpdateInstallMode.ReplaceAppImage, "gv-rv");
        Assert.Equal(replace, UpdateTexts.Note("en", UpdateInstallMode.ReplaceAppBundle, "gv-rv"));
        Assert.NotEqual(replace, UpdateTexts.Note("en", UpdateInstallMode.OpenPackage, "gv-rv"));
        Assert.NotEqual(replace, UpdateTexts.Note("en", UpdateInstallMode.OpenReleasePage, "gv-rv"));
    }

    [Fact]
    public void UpdateButton_OpensReleasePageWhenTheAppCannotReplaceItself()
    {
        Assert.Equal("Update", UpdateTexts.Update("en", UpdateInstallMode.ReplaceAppImage));
        Assert.Equal("Оновити", UpdateTexts.Update("uk", UpdateInstallMode.ReplaceAppBundle));
        Assert.Equal("Open releases page", UpdateTexts.Update("en", UpdateInstallMode.OpenReleasePage));
        Assert.Equal("Відкрити сторінку релізів", UpdateTexts.Update("uk", UpdateInstallMode.OpenReleasePage));
    }

    [Theory]
    [InlineData(-0.5, "Downloading… 0%")]
    [InlineData(0.426, "Downloading… 43%")]
    [InlineData(1.0, "Downloading… 100%")]
    [InlineData(2.0, "Downloading… 100%")]
    public void Downloading_ShowsClampedPercent(double fraction, string expected)
    {
        Assert.Equal(expected, UpdateTexts.Downloading("en", fraction));
    }

    [Fact]
    public void Results_IncludeVersions()
    {
        Assert.Equal("gv-rv 1.0.38 is the latest version.", UpdateTexts.UpToDate("en", "gv-rv", "1.0.38"));
        Assert.Contains("1.0.40", UpdateTexts.PackagePending("uk", "1.0.40", "1.0.39"));
        Assert.Contains("1.0.39", UpdateTexts.PackagePending("uk", "1.0.40", "1.0.39"));
        Assert.Equal("Доступна нова версія gv-live 1.0.40", UpdateTexts.Available("uk", "gv-live", "1.0.40"));
        Assert.EndsWith("HTTP 503", UpdateTexts.CheckFailed("en", "HTTP 503"));
    }
}
