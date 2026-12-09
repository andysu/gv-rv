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
    public void Default_UsesSettingsDirectory()
    {
        var expected = Path.Combine(AppPaths.SettingsDirectory, AppSettingsStore.DefaultFileName);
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
        Assert.Equal(AppThemeMode.Dark, loaded.ResolveThemeMode());
    }

    [Fact]
    public void TrySave_AndLoad_RoundTripsPictureFiltersAndMotionBoxes()
    {
        // Items 78–79: the filter panel settings and the boxes of moving objects survive a restart.
        var path = Path.Combine(_tempDir, "filters.settings.json");
        var store = new AppSettingsStore(path);
        var input = new AppSettings(
            VideoFilterEnabled: false,
            VideoDeinterlace: true,
            VideoSharpness: 0.4,
            VideoShadows: 0.45,
            VideoTemporalDnr: 0.9,
            VideoLocalContrast: 0.35,
            VideoMotionObjects: true);

        Assert.True(store.TrySave(input));
        var loaded = store.Load();

        Assert.False(loaded.VideoFilterEnabled);
        Assert.True(loaded.VideoDeinterlace);
        Assert.Equal(0.4, loaded.VideoSharpness);
        Assert.Equal(0.45, loaded.VideoShadows);
        Assert.Equal(0.9, loaded.VideoTemporalDnr);
        Assert.Equal(0.35, loaded.VideoLocalContrast);
        Assert.True(loaded.VideoMotionObjects);

        Assert.True(store.TrySave(input with { VideoSharpness = double.NaN, VideoTemporalDnr = 5 }));
        loaded = store.Load();
        Assert.Equal(0.0, loaded.VideoSharpness);
        Assert.Equal(1.0, loaded.VideoTemporalDnr);
    }

    [Fact]
    public void Load_LegacyJsonWithoutThemeMode_MigratesFromIsDarkTheme_AndRoundTripsClassicTheme()
    {
        var path = Path.Combine(_tempDir, "legacy.settings.json");
        File.WriteAllText(path, """{"Language":"uk","IsDarkTheme":true}""");
        var store = new AppSettingsStore(path);

        var migrated = store.Load();
        Assert.Equal(AppThemeMode.Dark, migrated.ResolveThemeMode());

        Assert.True(store.TrySave(migrated with { ThemeMode = AppThemeMode.ClassicViewLog }));
        var classic = store.Load();
        Assert.Equal(AppThemeMode.ClassicViewLog, classic.ResolveThemeMode());
        Assert.False(classic.IsDarkTheme);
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
