using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using GvLive.Avalonia.Views;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvLive.Avalonia;

public partial class App : Application
{
    public const string ApplicationName = "gv-live";

    /// <summary>Noto Sans bundled from Google Fonts, the same text on Linux and macOS.</summary>
    public const string UiFontFamily = "avares://gv-live/Assets/Fonts#Noto Sans";

    public static AppSettingsStore SettingsStore { get; } =
        new(Path.Combine(AppPaths.SettingsDirectory, "gv-live.settings.json"));

    public static AppSettings CurrentSettings { get; private set; } = new();

    public static string PasswordKey => SecretStores.RemotePasswordKey(ApplicationName);

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var firstRun = !File.Exists(SettingsStore.FilePath);
        CurrentSettings = SettingsStore.Load();
        Loc.Instance.SetLanguage(CurrentSettings.Language);
        ThemeMode = firstRun ? AppThemeMode.System : CurrentSettings.ResolveThemeMode();
        ApplyTheme(ThemeMode);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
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
