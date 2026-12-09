namespace GvRv.Core.Models;

/// <summary>
/// Persistent application preferences stored alongside the executable.
/// </summary>
public sealed record AppSettings(
    string Language = "en",
    bool IsDarkTheme = false,
    string? ArchiveDirectory = null,
    double VideoBrightness = 0.0,
    double VideoContrast = 1.0,
    double VideoSmoothness = 0.0,
    bool AutoCheckUpdates = true,
    AppThemeMode? ThemeMode = null,
    string? RemoteHost = null,
    int? RemoteHttpPort = null,
    int? RemoteViewLogPort = null,
    int? RemoteDaysToLoad = null,
    string? RemoteUsername = null,
    string? RemoteEncryptedPassword = null,
    bool VideoFilterEnabled = true,
    bool VideoDeinterlace = false,
    double VideoSharpness = 0.0,
    double VideoShadows = 0.0,
    double VideoTemporalDnr = 0.0,
    double VideoLocalContrast = 0.0,
    bool VideoMotionObjects = false)
{
    public AppThemeMode ResolveThemeMode() =>
        ThemeMode ?? (IsDarkTheme ? AppThemeMode.Dark : AppThemeMode.Light);
}
