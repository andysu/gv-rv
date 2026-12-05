using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public sealed class AppSettingsStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"gv-rv-settings-{Guid.NewGuid():N}");

    public AppSettingsStoreTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void Default_UsesExecutableBaseDirectory()
    {
        var expected = Path.Combine(AppContext.BaseDirectory, AppSettingsStore.DefaultFileName);
        Assert.Equal(expected, AppSettingsStore.Default.FilePath);
    }

    [Fact]
    public void Load_MissingOrMalformedFile_ReturnsDefaultsSafely()
    {
        var path = Path.Combine(_tempDir, "gv-rv.settings.json");
        var store = new AppSettingsStore(path);

        var initial = store.Load(fallbackLanguage: "uk");
        Assert.Equal("uk", initial.Language);
        Assert.False(initial.IsDarkTheme);
        Assert.Null(initial.ArchiveDirectory);

        File.WriteAllText(path, "{ broken json");
        var malformed = store.Load(fallbackLanguage: "en");
        Assert.Equal("en", malformed.Language);
        Assert.False(malformed.IsDarkTheme);
        Assert.Null(malformed.ArchiveDirectory);
    }

    [Fact]
    public void TrySave_AndLoad_RoundTripsLanguageThemeAndArchiveDirectory()
    {
        var path = Path.Combine(_tempDir, "sub", "gv-rv.settings.json");
        var store = new AppSettingsStore(path);

        var input = new AppSettings(
            "uk",
            IsDarkTheme: true,
            ArchiveDirectory: @"  \\Mac\Home\Downloads\Record  ",
            VideoBrightness: 0.15,
            VideoContrast: 1.35,
            VideoSmoothness: 0.6,
            AutoCheckUpdates: false);
        Assert.True(store.TrySave(input));
        Assert.True(File.Exists(path));

        var loaded = store.Load();
        Assert.Equal("uk", loaded.Language);
        Assert.True(loaded.IsDarkTheme);
        Assert.Equal(@"\\Mac\Home\Downloads\Record", loaded.ArchiveDirectory);
        Assert.Equal(0.15, loaded.VideoBrightness, 3);
        Assert.Equal(1.35, loaded.VideoContrast, 3);
        Assert.Equal(0.6, loaded.VideoSmoothness, 3);
        Assert.False(loaded.AutoCheckUpdates);
    }

    [Fact]
    public void NormalizeLanguage_NormalizesUkAndFallbacksToEn()
    {
        Assert.Equal("uk", AppSettingsStore.NormalizeLanguage("UK"));
        Assert.Equal("en", AppSettingsStore.NormalizeLanguage("fr"));
        Assert.Equal("en", AppSettingsStore.NormalizeLanguage(null));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
