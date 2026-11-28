using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace GvRv.Localization;

/// <summary>
/// Runtime localization provider supporting English (en) and Ukrainian (uk) with live UI updates.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    private readonly ResourceManager _resourceManager =
        new("GvRv.Resources.Strings", typeof(Loc).Assembly);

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

    public string Format(string key, params object[] args) =>
        string.Format(_currentCulture, this[key], args);

    public void SetLanguage(string languageCode)
    {
        var normalized = languageCode.Equals("uk", StringComparison.OrdinalIgnoreCase) ? "uk" : "en";
        if (normalized.Equals(CurrentLanguageCode, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _currentCulture = CultureInfo.GetCultureInfo(normalized);
        CultureInfo.CurrentUICulture = _currentCulture;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguageCode)));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }
}
