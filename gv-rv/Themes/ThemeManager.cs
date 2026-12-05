using System.ComponentModel;
using System.Windows;
using GvRv.Core.Models;

namespace GvRv.Themes;

/// <summary>
/// Manages Light (Day), Dark (Night), and ClassicViewLog resource dictionaries at runtime.
/// </summary>
public sealed class ThemeManager : INotifyPropertyChanged
{
    private static readonly Uri LightUri = new("Themes/LightTheme.xaml", UriKind.Relative);
    private static readonly Uri DarkUri = new("Themes/DarkTheme.xaml", UriKind.Relative);
    private static readonly Uri ClassicViewLogUri = new("Themes/ClassicViewLogTheme.xaml", UriKind.Relative);

    private AppThemeMode _currentTheme = AppThemeMode.Light;

    private ThemeManager()
    {
    }

    public static ThemeManager Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public AppThemeMode CurrentTheme
    {
        get => _currentTheme;
        private set
        {
            if (_currentTheme == value)
            {
                return;
            }

            _currentTheme = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentTheme)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDark)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsClassicViewLog)));
        }
    }

    public bool IsDark => CurrentTheme == AppThemeMode.Dark;

    public bool IsClassicViewLog => CurrentTheme == AppThemeMode.ClassicViewLog;

    public void ApplyTheme(bool isDark) =>
        ApplyTheme(isDark ? AppThemeMode.Dark : AppThemeMode.Light);

    public void ApplyTheme(AppThemeMode mode)
    {
        var app = Application.Current;
        if (app is null)
        {
            CurrentTheme = mode;
            return;
        }

        var merged = app.Resources.MergedDictionaries;
        var targetUri = mode switch
        {
            AppThemeMode.Dark => DarkUri,
            AppThemeMode.ClassicViewLog => ClassicViewLogUri,
            _ => LightUri
        };

        for (var i = merged.Count - 1; i >= 0; i--)
        {
            var src = merged[i].Source?.OriginalString;
            if (src is not null &&
                (src.EndsWith("LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                 src.EndsWith("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                 src.EndsWith("ClassicViewLogTheme.xaml", StringComparison.OrdinalIgnoreCase)))
            {
                merged.RemoveAt(i);
            }
        }

        merged.Insert(0, new ResourceDictionary { Source = targetUri });
        CurrentTheme = mode;
    }

    public void CycleTheme()
    {
        var next = CurrentTheme switch
        {
            AppThemeMode.Light => AppThemeMode.Dark,
            AppThemeMode.Dark => AppThemeMode.ClassicViewLog,
            _ => AppThemeMode.Light
        };
        ApplyTheme(next);
    }
}
