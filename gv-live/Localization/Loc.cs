using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace GvLive.Localization;

/// <summary>
/// Runtime localization provider supporting English (en) and Ukrainian (uk).
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    private readonly ResourceManager _resourceManager =
        new("GvLive.Resources.Strings", typeof(Loc).Assembly);

    private CultureInfo _currentCulture;

    private Loc()
    {
        var defaultLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            .Equals("uk", StringComparison.OrdinalIgnoreCase)
            ? "uk"
            : "en";
        _currentCulture = CultureInfo.GetCultureInfo(defaultLang);
        CultureInfo.CurrentUICulture = _currentCulture;
    }

    public static Loc Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? LanguageChanged;

    public string CurrentLanguageCode => _currentCulture.TwoLetterISOLanguageName;

    public string this[string key] => _resourceManager.GetString(key, _currentCulture) ?? key;

    public void SetLanguage(string languageCode)
    {
        var normalized = string.Equals(languageCode, "uk", StringComparison.OrdinalIgnoreCase)
            ? "uk"
            : "en";
        if (string.Equals(_currentCulture.TwoLetterISOLanguageName, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _currentCulture = CultureInfo.GetCultureInfo(normalized);
        CultureInfo.CurrentUICulture = _currentCulture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }
}
