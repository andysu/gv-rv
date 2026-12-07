using System.IO;
using System.Windows;
using GvLive.Localization;
using GvLive.Themes;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvLive;

public partial class App : Application
{
    public static AppSettingsStore SettingsStore { get; } =
        new(Path.Combine(AppContext.BaseDirectory, "gv-live.settings.json"));

    public static AppSettings CurrentSettings { get; set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CurrentSettings = SettingsStore.Load();
        Loc.Instance.SetLanguage(CurrentSettings.Language);
        ThemeManager.ApplyTheme(CurrentSettings.ResolveThemeMode());
    }

    public static void SaveSettings(AppSettings updated)
    {
        CurrentSettings = updated;
        SettingsStore.TrySave(updated);
    }
}
