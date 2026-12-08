using System.Globalization;
using System.Resources;

namespace GvRv.Avalonia;

/// <summary>English and Ukrainian strings, shared with the WPF gv-rv (<c>gv-rv/Resources/Strings*.resx</c>).</summary>
public sealed class Loc
{
    private readonly ResourceManager _resources = new("GvRv.Avalonia.Resources.Strings", typeof(Loc).Assembly);
    private CultureInfo _culture;

    private Loc()
    {
        _culture = CultureInfo.GetCultureInfo(
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("uk", StringComparison.OrdinalIgnoreCase) ? "uk" : "en");
    }

    public static Loc Instance { get; } = new();

    public event EventHandler? LanguageChanged;

    public string CurrentLanguageCode => _culture.TwoLetterISOLanguageName;

    public string this[string key] => _resources.GetString(key, _culture) ?? key;

    public string Format(string key, params object[] args) => string.Format(_culture, this[key], args);

    public void SetLanguage(string? languageCode)
    {
        var code = string.Equals(languageCode, "uk", StringComparison.OrdinalIgnoreCase) ? "uk" : "en";
        if (code == CurrentLanguageCode)
        {
            return;
        }

        _culture = CultureInfo.GetCultureInfo(code);
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }
}
