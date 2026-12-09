using System.ComponentModel;
using System.Windows;
using GvRv.Core.Models;
using GvRv.Wpf;

namespace GvRv.Themes;

/// <summary>
/// Manages Light (Day), Dark (Night), and ClassicViewLog resource dictionaries at runtime; System follows the app
/// mode of Windows (Light or Dark) and changes with it.
/// </summary>
public sealed class ThemeManager : INotifyPropertyChanged
{
    private static readonly Uri LightUri = new("Themes/LightTheme.xaml", UriKind.Relative);
    private static readonly Uri DarkUri = new("Themes/DarkTheme.xaml", UriKind.Relative);
    private static readonly Uri ClassicViewLogUri = new("Themes/ClassicViewLogTheme.xaml", UriKind.Relative);

    private AppThemeMode _currentTheme = AppThemeMode.Light;
    private AppThemeMode _effectiveTheme = AppThemeMode.Light;
    private bool _followingWindows;

    private ThemeManager()
    {
    }

    public static ThemeManager Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The chosen theme, including System.</summary>
    public AppThemeMode CurrentTheme => _currentTheme;

    /// <summary>The theme shown: Light, Dark or ClassicViewLog.</summary>
    public AppThemeMode EffectiveTheme => _effectiveTheme;

    public bool IsDark => EffectiveTheme == AppThemeMode.Dark;

    public bool IsClassicViewLog => EffectiveTheme == AppThemeMode.ClassicViewLog;

    public void ApplyTheme(bool isDark) =>
        ApplyTheme(isDark ? AppThemeMode.Dark : AppThemeMode.Light);

    public void ApplyTheme(AppThemeMode mode)
    {
        if (mode == AppThemeMode.System && !_followingWindows)
        {
            _followingWindows = true;
            WindowsAppTheme.Changed += (_, _) =>
            {
                if (_currentTheme == AppThemeMode.System && Resolve(AppThemeMode.System) != _effectiveTheme)
                {
                    ApplyTheme(AppThemeMode.System);
                }
            };
        }

        var effective = Resolve(mode);
        var app = Application.Current;
        if (app is null)
        {
            SetState(mode, effective);
            return;
        }

        var merged = app.Resources.MergedDictionaries;
        var targetUri = effective switch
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
        SetState(mode, effective);
    }

    private static AppThemeMode Resolve(AppThemeMode mode) => mode switch
    {
        AppThemeMode.System => WindowsAppTheme.IsDark() ? AppThemeMode.Dark : AppThemeMode.Light,
        AppThemeMode.Dark or AppThemeMode.ClassicViewLog => mode,
        _ => AppThemeMode.Light
    };

    private void SetState(AppThemeMode mode, AppThemeMode effective)
    {
        if (_currentTheme == mode && _effectiveTheme == effective)
        {
            return;
        }

        _currentTheme = mode;
        _effectiveTheme = effective;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentTheme)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EffectiveTheme)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDark)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsClassicViewLog)));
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
