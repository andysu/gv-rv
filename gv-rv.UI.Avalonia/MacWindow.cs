using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;

namespace GvRv.UI;

/// <summary>Applies macOS-only Sequoia System Settings split-view styling without affecting Linux or Windows.</summary>
public static class MacWindow
{
    public static void ApplyAppStyle(Application app)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        app.Resources.MergedDictionaries.Add(
            new ResourceInclude(new Uri("avares://gv-rv.UI.Avalonia/MacTheme.axaml"))
            {
                Source = new Uri("avares://gv-rv.UI.Avalonia/MacTheme.axaml")
            });
        app.Styles.Add(
            new StyleInclude(new Uri("avares://gv-rv.UI.Avalonia/MacStyles.axaml"))
            {
                Source = new Uri("avares://gv-rv.UI.Avalonia/MacStyles.axaml")
            });
    }

    public static void ConfigureMainWindow(Window window, Border topToolbar, Border? sidebar = null, Border? bottomPanel = null)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        window.TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur];
        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaTitleBarHeightHint = 44;

        topToolbar.Background = Brushes.Transparent;
        topToolbar.MinHeight = 44;

        if (sidebar?.Parent is DockPanel rootDock)
        {
            // Move sidebar before topToolbar so it spans the full window height under the traffic lights (System Settings style).
            rootDock.Children.Remove(sidebar);
            rootDock.Children.Insert(0, sidebar);
            sidebar.Classes.Add("mac-sidebar");
            AttachAcrylicBackground(window, sidebar);

            void SyncToolbarPadding() =>
                topToolbar.Padding = sidebar.IsVisible
                    ? new Thickness(10, 6, 10, 6)
                    : new Thickness(78, 6, 10, 6);

            SyncToolbarPadding();
            sidebar.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.IsVisibleProperty)
                {
                    SyncToolbarPadding();
                }
            };
        }
        else
        {
            topToolbar.Padding = new Thickness(78, 6, 10, 6);
        }

        bottomPanel?.Classes.Add("mac-transport");
    }

    public static void ConfigureDialog(Window dialog)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        dialog.TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur];
    }

    private static void AttachAcrylicBackground(Window window, Border sidebar)
    {
        if (sidebar.Child is not Control content)
        {
            return;
        }

        var material = new ExperimentalAcrylicMaterial
        {
            BackgroundSource = AcrylicBackgroundSource.Digger,
            TintOpacity = 1,
            MaterialOpacity = 0.65
        };

        void UpdateTint()
        {
            var dark = window.ActualThemeVariant == ThemeVariant.Dark;
            material.TintColor = dark ? Color.FromRgb(28, 28, 32) : Color.FromRgb(236, 238, 242);
        }

        UpdateTint();
        window.ActualThemeVariantChanged += (_, _) => UpdateTint();

        var acrylic = new ExperimentalAcrylicBorder
        {
            Material = material,
            IsHitTestVisible = false
        };

        sidebar.Padding = new Thickness(0);
        sidebar.Child = null;
        sidebar.Background = Brushes.Transparent;
        content.Margin = new Thickness(8, 42, 8, 8);
        sidebar.Child = new Grid
        {
            Children = { acrylic, content }
        };
    }
}
