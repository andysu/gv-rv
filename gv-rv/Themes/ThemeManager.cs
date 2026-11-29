using System.ComponentModel;
using System.Windows;

namespace GvRv.Themes;

/// <summary>
/// Manages Light (Day) and Dark (Night) Metro UI resource dictionaries at runtime.
/// </summary>
public sealed class ThemeManager : INotifyPropertyChanged
{
    private static readonly Uri LightUri = new("Themes/LightTheme.xaml", UriKind.Relative);
    private static readonly Uri DarkUri = new("Themes/DarkTheme.xaml", UriKind.Relative);

    private bool _isDark;

    private ThemeManager()
    {
    }

    public static ThemeManager Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsDark
    {
        get => _isDark;
        private set
        {
            if (_isDark == value)
            {
                return;
            }

            _isDark = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDark)));
        }
    }

    public void ApplyTheme(bool isDark)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var merged = app.Resources.MergedDictionaries;
        var targetUri = isDark ? DarkUri : LightUri;

        for (var i = merged.Count - 1; i >= 0; i--)
        {
            var src = merged[i].Source?.OriginalString;
            if (src is not null &&
                (src.EndsWith("LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                 src.EndsWith("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase)))
            {
                merged.RemoveAt(i);
            }
        }

        merged.Insert(0, new ResourceDictionary { Source = targetUri });
        IsDark = isDark;
    }

    public void ToggleTheme() => ApplyTheme(!IsDark);
}
