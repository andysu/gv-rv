using Avalonia;
using Avalonia.Media;
using GvRv.UI;

namespace GvRv.Avalonia;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new FontManagerOptions { DefaultFamilyName = Ui.FontFamily })
        // Window class: GNOME shows the icon and name of the matching .desktop file for the window.
        .With(new X11PlatformOptions { WmClass = AppIds.Archive })
        .LogToTrace();
}
