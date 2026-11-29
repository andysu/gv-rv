using System.Windows;
using System.Windows.Threading;
using GvRv.Core.Services;
using GvRv.Localization;
using GvRv.Themes;

namespace GvRv;

/// <summary>
/// Application entry point with global unhandled exception handling and persisted preferences bootstrap.
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        var settings = AppSettingsStore.Default.Load(Loc.Instance.CurrentLanguageCode);
        Loc.Instance.SetLanguage(settings.Language);
        ThemeManager.Instance.ApplyTheme(settings.IsDarkTheme);

        base.OnStartup(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            Loc.Instance.Format("UnhandledUiErrorFormat", e.Exception.Message),
            "gv-rv",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            MessageBox.Show(
                Loc.Instance.Format("CriticalErrorFormat", ex.Message),
                "gv-rv",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
