using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using GvRv.Avalonia.Views;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.UI;

namespace GvRv.Avalonia;

public partial class App : Application
{
    public const string ApplicationName = "gv-rv";

    /// <summary>The same settings file as the WPF gv-rv (<c>gv-rv.settings.json</c> in <see cref="AppPaths.SettingsDirectory"/>).</summary>
    public static AppSettingsStore SettingsStore { get; } = AppSettingsStore.Default;

    public static AppSettings CurrentSettings { get; private set; } = new();

    /// <summary>Update check and window (GitHub releases); set when the desktop lifetime starts.</summary>
    public static UpdateFlow? Updates { get; private set; }

    public static string PasswordKey => SecretStores.RemotePasswordKey(ApplicationName);

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var firstRun = !File.Exists(SettingsStore.FilePath);
        CurrentSettings = SettingsStore.Load(Loc.Instance.CurrentLanguageCode);
        Loc.Instance.SetLanguage(CurrentSettings.Language);
        ApplyTheme(firstRun ? AppThemeMode.System : CurrentSettings.ResolveThemeMode());
        MacWindow.ApplyAppStyle(this);
        AccentPalette.Attach(this);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var updates = new UpdateFlow(
                UpdateAppKind.Archive,
                ApplicationName,
                () => Loc.Instance.CurrentLanguageCode,
                () => CurrentSettings.AutoCheckUpdates,
                enabled => SaveSettings(CurrentSettings with { AutoCheckUpdates = enabled }),
                () => desktop.Shutdown());
            Updates = updates;
            desktop.MainWindow = new MainWindow();
            if (OperatingSystem.IsMacOS())
            {
                var (aboutItem, updatesItem) = MacMenu.AttachAppMenu(this, ApplicationName, () => Loc.Instance.CurrentLanguageCode, () =>
                {
                    var dlg = MacMenu.CreateAboutDialog(ApplicationName, typeof(App).Assembly, Loc.Instance.CurrentLanguageCode);
                    if (desktop.MainWindow is { IsVisible: true } owner)
                    {
                        _ = dlg.ShowDialog(owner);
                    }
                    else
                    {
                        dlg.Show();
                    }
                }, () => _ = updates.CheckNowAsync(desktop.MainWindow is { IsVisible: true } window ? window : null));
                Loc.Instance.LanguageChanged += (_, _) =>
                {
                    aboutItem.Header = MacMenu.About(Loc.Instance.CurrentLanguageCode, ApplicationName);
                    updatesItem.Header = UpdateTexts.CheckMacMenu(Loc.Instance.CurrentLanguageCode);
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    public static AppThemeMode ThemeMode { get; private set; } = AppThemeMode.System;

    /// <summary>System (follows the OS), Day or Night; the WPF-only ViewLog theme falls back to Day.</summary>
    public static void ApplyTheme(AppThemeMode mode)
    {
        ThemeMode = mode is AppThemeMode.System or AppThemeMode.Dark ? mode : AppThemeMode.Light;
        if (Current is not null)
        {
            Current.RequestedThemeVariant = ThemeMode switch
            {
                AppThemeMode.System => ThemeVariant.Default,
                AppThemeMode.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Light
            };
        }
    }

    public static void SaveSettings(AppSettings updated)
    {
        CurrentSettings = updated;
        SettingsStore.TrySave(updated);
    }
}
