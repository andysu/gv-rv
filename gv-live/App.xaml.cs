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
        new(Path.Combine(AppPaths.SettingsDirectory, "gv-live.settings.json"));

    public static AppSettings CurrentSettings { get; set; } = new();

    private IDisposable? _codecDialogSuppressor;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Closes the codec Defog/Stabilization dialog that otherwise stops tile decoding until OK is pressed.
        _codecDialogSuppressor = CodecDialogSuppressor.StartOnDedicatedThread();
        CurrentSettings = SettingsStore.Load();
        Loc.Instance.SetLanguage(CurrentSettings.Language);
        ThemeManager.ApplyTheme(CurrentSettings.ResolveThemeMode());
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _codecDialogSuppressor?.Dispose();
        _codecDialogSuppressor = null;
        base.OnExit(e);
    }

    public static void SaveSettings(AppSettings updated)
    {
        CurrentSettings = updated;
        SettingsStore.TrySave(updated);
    }
}
