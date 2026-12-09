using System.Windows;
using GvRv.Core.Models;
using GvRv.Wpf;

namespace GvLive.Themes;

/// <summary>
/// Switches between Light and Dark resource dictionaries at runtime; "System" follows the app mode of Windows.
/// </summary>
public static class ThemeManager
{
    private static readonly Uri LightUri = new("Themes/LightTheme.xaml", UriKind.Relative);
    private static readonly Uri DarkUri = new("Themes/DarkTheme.xaml", UriKind.Relative);
    private static bool _followingWindows;

    /// <summary>The chosen theme: System, Light or Dark.</summary>
    public static AppThemeMode SelectedTheme { get; private set; } = AppThemeMode.Dark;

    /// <summary>The theme shown: Light or Dark.</summary>
    public static AppThemeMode CurrentTheme { get; private set; } = AppThemeMode.Dark;

    public static void ApplyTheme(AppThemeMode mode)
    {
        SelectedTheme = mode switch
        {
            AppThemeMode.System => AppThemeMode.System,
            AppThemeMode.Light => AppThemeMode.Light,
            _ => AppThemeMode.Dark
        };

        if (SelectedTheme == AppThemeMode.System && !_followingWindows)
        {
            _followingWindows = true;
            WindowsAppTheme.Changed += (_, _) =>
            {
                if (SelectedTheme == AppThemeMode.System && Resolve(AppThemeMode.System) != CurrentTheme)
                {
                    ApplyTheme(AppThemeMode.System);
                }
            };
        }

        CurrentTheme = Resolve(SelectedTheme);
        var merged = Application.Current?.Resources.MergedDictionaries;
        if (merged is null)
        {
            return;
        }

        var targetUri = CurrentTheme == AppThemeMode.Dark ? DarkUri : LightUri;
        for (var i = 0; i < merged.Count; i++)
        {
            var src = merged[i].Source?.OriginalString ?? string.Empty;
            if (src.Contains("LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                src.Contains("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase))
            {
                merged[i] = new ResourceDictionary { Source = targetUri };
                return;
            }
        }

        merged.Insert(0, new ResourceDictionary { Source = targetUri });
    }

    private static AppThemeMode Resolve(AppThemeMode selected) => selected == AppThemeMode.System
        ? (WindowsAppTheme.IsDark() ? AppThemeMode.Dark : AppThemeMode.Light)
        : selected;
}
