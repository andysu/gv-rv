using System.Windows;
using Microsoft.Win32;

namespace GvRv.Wpf;

/// <summary>
/// Light or dark app mode of Windows (Settings → Personalization → Colors) for the "System" theme.
/// Shared by both WPF applications (gv-live owns the file, gv-rv links it).
/// </summary>
public static class WindowsAppTheme
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static EventHandler? _changed;
    private static bool _subscribed;

    /// <summary>True when Windows apps use the dark mode; false when the value cannot be read (older Windows).</summary>
    public static bool IsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Raised on the UI thread after Windows settings changed; the mode may be the same, so compare <see cref="IsDark"/>.
    /// </summary>
    public static event EventHandler? Changed
    {
        add
        {
            _changed += value;
            if (!_subscribed)
            {
                _subscribed = true;
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            }
        }
        remove => _changed -= value;
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        // Switching the app mode comes as a "General" change (WM_SETTINGCHANGE "ImmersiveColorSet").
        if (e.Category != UserPreferenceCategory.General)
        {
            return;
        }

        Application.Current?.Dispatcher.BeginInvoke(() => _changed?.Invoke(null, EventArgs.Empty));
    }
}
