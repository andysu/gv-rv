using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace GvRv.UI;

/// <summary>Shared EN/UK labels and helpers for the macOS top menu bar (<see cref="NativeMenu"/>).</summary>
public static class MacMenu
{
    public static string File(string lang) => IsUk(lang) ? "Файл" : "File";
    public static string View(string lang) => IsUk(lang) ? "Вигляд" : "View";
    public static string Playback(string lang) => IsUk(lang) ? "Відтворення" : "Playback";
    public static string Window(string lang) => IsUk(lang) ? "Вікно" : "Window";
    public static string Minimize(string lang) => IsUk(lang) ? "Згорнути" : "Minimize";
    public static string Zoom(string lang) => IsUk(lang) ? "Збільшити" : "Zoom";
    public static string Help(string lang) => IsUk(lang) ? "Довідка" : "Help";
    public static string Cameras(string lang) => IsUk(lang) ? "Камери" : "Cameras";
    public static string Grid(string lang) => IsUk(lang) ? "Сітка" : "Grid";
    public static string Back10s(string lang) => IsUk(lang) ? "Назад на 10 с" : "Back 10 s";
    public static string Forward10s(string lang) => IsUk(lang) ? "Вперед на 10 с" : "Forward 10 s";
    public static string About(string lang, string appName) => IsUk(lang) ? $"Про {appName}" : $"About {appName}";

    private static bool IsUk(string lang) => string.Equals(lang, "uk", StringComparison.OrdinalIgnoreCase);

    public static NativeMenuItem Item(string header, EventHandler onClick, KeyGesture? gesture = null)
    {
        var item = new NativeMenuItem(header) { Gesture = gesture };
        item.Click += onClick;
        return item;
    }

    public static NativeMenuItem Radio(string header, EventHandler onClick, KeyGesture? gesture = null)
    {
        var item = new NativeMenuItem(header)
        {
            ToggleType = MenuItemToggleType.Radio,
            Gesture = gesture
        };
        item.Click += onClick;
        return item;
    }

    public static NativeMenuItem Check(string header, EventHandler onClick, KeyGesture? gesture = null)
    {
        var item = new NativeMenuItem(header)
        {
            ToggleType = MenuItemToggleType.CheckBox,
            Gesture = gesture
        };
        item.Click += onClick;
        return item;
    }

    public static NativeMenuItem Submenu(string header, params NativeMenuItemBase[] items)
    {
        var menu = new NativeMenu();
        foreach (var child in items)
        {
            menu.Items.Add(child);
        }

        return new NativeMenuItem(header) { Menu = menu };
    }

    /// <summary>Registers the application-level macOS menu: About and Check for Updates.</summary>
    public static (NativeMenuItem About, NativeMenuItem CheckUpdates) AttachAppMenu(
        Application app,
        string appName,
        Func<string> getLang,
        Action onAbout,
        Action onCheckUpdates)
    {
        var aboutItem = Item(About(getLang(), appName), (_, _) => onAbout());
        var updatesItem = Item(UpdateTexts.CheckMacMenu(getLang()), (_, _) => onCheckUpdates());
        var menu = new NativeMenu();
        // HIG (the menu bar, App menu): About stands alone in its group.
        menu.Items.Add(aboutItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(updatesItem);
        NativeMenu.SetMenu(app, menu);
        return (aboutItem, updatesItem);
    }

    /// <summary>Builds a compact About dialog for macOS menu bar's About item.</summary>
    public static Window CreateAboutDialog(string appName, Assembly assembly, string lang)
    {
        var raw = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var plus = raw?.IndexOf('+') ?? -1;
        var version = plus > 0 ? raw![..plus] : raw ?? assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        var description = IsUk(lang)
            ? "Переглядач архівів та камер GeoVision (Avalonia / FFmpeg).\nЛіцензія: MIT (бібліотеки FFmpeg: LGPL 2.1+)."
            : "GeoVision archive and camera viewer (Avalonia / FFmpeg).\nLicense: MIT (FFmpeg libraries: LGPL 2.1+).";

        var okButton = new Button
        {
            Content = "OK",
            Classes = { "accent" },
            IsDefault = true,
            IsCancel = true,
            MinWidth = 90,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var dialog = new Window
        {
            Title = About(lang, appName),
            Width = 380,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = $"{appName} v{version}", FontSize = 18, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap },
                    okButton
                }
            }
        };
        okButton.Click += (_, _) => dialog.Close();
        return dialog;
    }
}
