namespace GvRv.Core.Models;

/// <summary>
/// Supported UI visual themes for gv-rv.
/// </summary>
public enum AppThemeMode
{
    Light = 0,
    Dark = 1,
    ClassicViewLog = 2,

    /// <summary>Follow the operating system appearance (Avalonia apps); WPF apps treat it as <see cref="Light"/>.</summary>
    System = 3
}
