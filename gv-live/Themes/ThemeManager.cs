using System.Windows;
using GvRv.Core.Models;

namespace GvLive.Themes;

/// <summary>
/// Switches between Light and Dark resource dictionaries at runtime.
/// </summary>
public static class ThemeManager
{
    private static readonly Uri LightUri = new("Themes/LightTheme.xaml", UriKind.Relative);
    private static readonly Uri DarkUri = new("Themes/DarkTheme.xaml", UriKind.Relative);

    public static AppThemeMode CurrentTheme { get; private set; } = AppThemeMode.Dark;

    public static void ApplyTheme(AppThemeMode mode)
    {
        CurrentTheme = mode == AppThemeMode.Light ? AppThemeMode.Light : AppThemeMode.Dark;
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
}
