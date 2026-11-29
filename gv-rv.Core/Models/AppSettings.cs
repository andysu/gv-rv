namespace GvRv.Core.Models;

/// <summary>
/// Persistent application preferences stored alongside the executable.
/// </summary>
public sealed record AppSettings(
    string Language = "en",
    bool IsDarkTheme = false,
    string? ArchiveDirectory = null);
