using System.Windows;
using System.Windows.Threading;

namespace GvRv;

/// <summary>
/// Application entry point with global unhandled exception handling.
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        base.OnStartup(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"Непередбачена помилка інтерфейсу: {e.Exception.Message}",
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
                $"Критична помилка: {ex.Message}",
                "gv-rv",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
