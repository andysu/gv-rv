using System.IO;
using System.Runtime;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GvRv.Core.Services;
using GvRv.Localization;
using GvRv.Themes;

namespace GvRv;

/// <summary>
/// Application entry point with global unhandled exception handling, hardware GPU/CPU tuning, and persisted preferences.
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        // Ensure hardware Direct3D Tier-2 GPU rendering for MediaElement scaling and pixel shaders.
        RenderOptions.ProcessRenderMode = RenderMode.Default;

        try
        {
            var jitProfileDir = Path.Combine(Path.GetTempPath(), "gv-rv", "jit-profile");
            Directory.CreateDirectory(jitProfileDir);
            ProfileOptimization.SetProfileRoot(jitProfileDir);
            ProfileOptimization.StartProfile("gv-rv.jit");
        }
        catch
        {
            // Non-fatal if temp profile cannot be created.
        }

        var settings = AppSettingsStore.Default.Load(Loc.Instance.CurrentLanguageCode);
        Loc.Instance.SetLanguage(settings.Language);
        ThemeManager.Instance.ApplyTheme(settings.ResolveThemeMode());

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
