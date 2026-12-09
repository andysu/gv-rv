using System.Text.Json;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Loads and saves <see cref="AppSettings"/> to a JSON file in <see cref="AppPaths.SettingsDirectory"/>.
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
            ? Path.Combine(AppPaths.SettingsDirectory, DefaultFileName)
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

            return NormalizeSettings(parsed, defaultLang);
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

        var normalized = NormalizeSettings(settings, "en");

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

    private static AppSettings NormalizeSettings(AppSettings source, string fallbackLanguage)
    {
        var lang = string.IsNullOrWhiteSpace(source.Language)
            ? NormalizeLanguage(fallbackLanguage)
            : NormalizeLanguage(source.Language);

        var dir = string.IsNullOrWhiteSpace(source.ArchiveDirectory)
            ? null
            : source.ArchiveDirectory.Trim();

        var resolvedTheme = source.ResolveThemeMode();
        if (!Enum.IsDefined(resolvedTheme))
        {
            resolvedTheme = source.IsDarkTheme ? AppThemeMode.Dark : AppThemeMode.Light;
        }

        var remoteHost = string.IsNullOrWhiteSpace(source.RemoteHost) ? null : source.RemoteHost.Trim();
        var remoteHttpPort = source.RemoteHttpPort is >= 1 and <= 65535 ? source.RemoteHttpPort : null;
        var remoteViewLogPort = source.RemoteViewLogPort is >= 1 and <= 65535 ? source.RemoteViewLogPort : null;
        var remoteDays = source.RemoteDaysToLoad is >= 1 and <= 90 ? source.RemoteDaysToLoad : null;
        var remoteUsername = string.IsNullOrWhiteSpace(source.RemoteUsername) ? null : source.RemoteUsername.Trim();
        var remoteEncryptedPassword = string.IsNullOrWhiteSpace(source.RemoteEncryptedPassword)
            ? null
            : source.RemoteEncryptedPassword.Trim();

        return new AppSettings(
            Language: lang,
            IsDarkTheme: resolvedTheme == AppThemeMode.Dark,
            ArchiveDirectory: dir,
            VideoBrightness: ClampFinite(source.VideoBrightness, -0.5, 0.5, 0.0),
            VideoContrast: ClampFinite(source.VideoContrast, 0.5, 2.0, 1.0),
            VideoSmoothness: ClampFinite(source.VideoSmoothness, 0.0, 1.0, 0.0),
            AutoCheckUpdates: source.AutoCheckUpdates,
            ThemeMode: resolvedTheme,
            RemoteHost: remoteHost,
            RemoteHttpPort: remoteHttpPort,
            RemoteViewLogPort: remoteViewLogPort,
            RemoteDaysToLoad: remoteDays,
            RemoteUsername: remoteUsername,
            RemoteEncryptedPassword: remoteEncryptedPassword,
            VideoFilterEnabled: source.VideoFilterEnabled,
            VideoDeinterlace: source.VideoDeinterlace,
            VideoSharpness: ClampFinite(source.VideoSharpness, 0.0, 1.0, 0.0),
            VideoShadows: ClampFinite(source.VideoShadows, 0.0, 1.0, 0.0),
            VideoTemporalDnr: ClampFinite(source.VideoTemporalDnr, 0.0, 1.0, 0.0),
            VideoLocalContrast: ClampFinite(source.VideoLocalContrast, 0.0, 1.0, 0.0),
            VideoMotionObjects: source.VideoMotionObjects);
    }

    public static string NormalizeLanguage(string? languageCode) =>
        string.Equals(languageCode?.Trim(), "uk", StringComparison.OrdinalIgnoreCase) ? "uk" : "en";

    private static double ClampFinite(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
