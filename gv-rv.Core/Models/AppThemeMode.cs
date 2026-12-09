namespace GvRv.Core.Models;

/// <summary>
/// Supported UI visual themes for gv-rv.
/// </summary>
public enum AppThemeMode
{
    Light = 0,
    Dark = 1,
    ClassicViewLog = 2,

    /// <summary>Follow the operating system appearance (light or dark), also when it changes while the app runs.</summary>
    System = 3
}
