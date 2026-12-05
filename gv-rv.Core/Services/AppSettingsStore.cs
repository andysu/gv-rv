using System.Text.Json;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Loads and saves <see cref="AppSettings"/> to a JSON file in the application directory.
/// </summary>
public sealed class AppSettingsStore
{
    public const string DefaultFileName = "gv-rv.settings.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;

    public AppSettingsStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(AppContext.BaseDirectory, DefaultFileName)
            : filePath;
    }

    public static AppSettingsStore Default { get; } = new();

    public string FilePath => _filePath;

    public AppSettings Load(string? fallbackLanguage = null)
    {
        var defaultLang = NormalizeLanguage(fallbackLanguage);
        if (!File.Exists(_filePath))
        {
            return new AppSettings(Language: defaultLang);
        }

        try
        {
            var json = File.ReadAllText(_filePath);
            var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (parsed is null)
            {
                return new AppSettings(Language: defaultLang);
            }

            var lang = string.IsNullOrWhiteSpace(parsed.Language)
                ? defaultLang
                : NormalizeLanguage(parsed.Language);

            var dir = string.IsNullOrWhiteSpace(parsed.ArchiveDirectory)
                ? null
                : parsed.ArchiveDirectory.Trim();

            var resolvedTheme = parsed.ResolveThemeMode();
            if (!Enum.IsDefined(resolvedTheme))
            {
                resolvedTheme = parsed.IsDarkTheme ? AppThemeMode.Dark : AppThemeMode.Light;
            }

            return new AppSettings(
                lang,
                resolvedTheme == AppThemeMode.Dark,
                dir,
                ClampFinite(parsed.VideoBrightness, -0.5, 0.5, 0.0),
                ClampFinite(parsed.VideoContrast, 0.5, 2.0, 1.0),
                ClampFinite(parsed.VideoSmoothness, 0.0, 1.0, 0.0),
                parsed.AutoCheckUpdates,
                resolvedTheme);
        }
        catch (IOException)
        {
            return new AppSettings(Language: defaultLang);
        }
        catch (UnauthorizedAccessException)
        {
            return new AppSettings(Language: defaultLang);
        }
        catch (JsonException)
        {
            return new AppSettings(Language: defaultLang);
        }
    }

    public bool TrySave(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var resolvedTheme = settings.ResolveThemeMode();
        if (!Enum.IsDefined(resolvedTheme))
        {
            resolvedTheme = AppThemeMode.Light;
        }

        var normalized = new AppSettings(
            NormalizeLanguage(settings.Language),
            resolvedTheme == AppThemeMode.Dark,
            string.IsNullOrWhiteSpace(settings.ArchiveDirectory) ? null : settings.ArchiveDirectory.Trim(),
            ClampFinite(settings.VideoBrightness, -0.5, 0.5, 0.0),
            ClampFinite(settings.VideoContrast, 0.5, 2.0, 1.0),
            ClampFinite(settings.VideoSmoothness, 0.0, 1.0, 0.0),
            settings.AutoCheckUpdates,
            resolvedTheme);

        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(normalized, JsonOptions);
            File.WriteAllText(_filePath, json);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static string NormalizeLanguage(string? languageCode) =>
        string.Equals(languageCode?.Trim(), "uk", StringComparison.OrdinalIgnoreCase) ? "uk" : "en";

    private static double ClampFinite(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
