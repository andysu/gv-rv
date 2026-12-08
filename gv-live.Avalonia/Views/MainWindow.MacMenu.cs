using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GvRv.Core.Models;
using GvRv.UI;

namespace GvLive.Avalonia.Views;

public partial class MainWindow
{
    private NativeMenuItem? _macFileMenu;
    private NativeMenuItem? _macConnectItem;
    private NativeMenuItem? _macDisconnectItem;
    private NativeMenuItem? _macStopAllItem;
    private NativeMenuItem? _macViewMenu;
    private NativeMenuItem? _macCamerasItem;
    private NativeMenuItem? _macGridMenu;
    private NativeMenuItem? _macGridAutoItem;
    private NativeMenuItem? _macGrid1Item;
    private NativeMenuItem? _macGrid4Item;
    private NativeMenuItem? _macGrid6Item;
    private NativeMenuItem? _macGrid8Item;
    private NativeMenuItem? _macThemeMenu;
    private NativeMenuItem? _macThemeSystemItem;
    private NativeMenuItem? _macThemeDayItem;
    private NativeMenuItem? _macThemeNightItem;
    private NativeMenuItem? _macLanguageMenu;
    private NativeMenuItem? _macLangEnItem;
    private NativeMenuItem? _macLangUkItem;
    private NativeMenuItem? _macWindowMenu;
    private NativeMenuItem? _macMinimizeItem;
    private NativeMenuItem? _macZoomItem;

    private void InitializeMacMenu()
    {
        if (!OperatingSystem.IsMacOS() || _macFileMenu is not null)
        {
            return;
        }

        _macConnectItem = MacMenu.Item(string.Empty, (_, _) => OnConnectClick(this, new RoutedEventArgs()), new KeyGesture(Key.K, KeyModifiers.Meta));
        _macDisconnectItem = MacMenu.Item(string.Empty, (_, _) => Disconnect());
        _macStopAllItem = MacMenu.Item(string.Empty, (_, _) => StopAllStreams(), new KeyGesture(Key.OemPeriod, KeyModifiers.Meta));
        _macFileMenu = MacMenu.Submenu(
            string.Empty,
            _macConnectItem,
            _macDisconnectItem,
            new NativeMenuItemSeparator(),
            _macStopAllItem);

        _macCamerasItem = MacMenu.Check(string.Empty, (_, _) => ToggleSidebar(), new KeyGesture(Key.B, KeyModifiers.Meta));
        _macGridAutoItem = MacMenu.Radio(string.Empty, (_, _) => SetGridMode(0), new KeyGesture(Key.D0, KeyModifiers.Meta));
        _macGrid1Item = MacMenu.Radio("1", (_, _) => SetGridMode(1), new KeyGesture(Key.D1, KeyModifiers.Meta));
        _macGrid4Item = MacMenu.Radio("4", (_, _) => SetGridMode(4), new KeyGesture(Key.D4, KeyModifiers.Meta));
        _macGrid6Item = MacMenu.Radio("6", (_, _) => SetGridMode(6), new KeyGesture(Key.D6, KeyModifiers.Meta));
        _macGrid8Item = MacMenu.Radio("8", (_, _) => SetGridMode(8), new KeyGesture(Key.D8, KeyModifiers.Meta));
        _macGridMenu = MacMenu.Submenu(string.Empty, _macGridAutoItem, _macGrid1Item, _macGrid4Item, _macGrid6Item, _macGrid8Item);

        _macThemeSystemItem = MacMenu.Radio(string.Empty, (_, _) => ApplyThemeAndSave(AppThemeMode.System));
        _macThemeDayItem = MacMenu.Radio(string.Empty, (_, _) => ApplyThemeAndSave(AppThemeMode.Light));
        _macThemeNightItem = MacMenu.Radio(string.Empty, (_, _) => ApplyThemeAndSave(AppThemeMode.Dark));
        _macThemeMenu = MacMenu.Submenu(string.Empty, _macThemeSystemItem, _macThemeDayItem, _macThemeNightItem);

        _macLangEnItem = MacMenu.Radio("English", (_, _) => SetLanguageAndSave("en"));
        _macLangUkItem = MacMenu.Radio("Українська", (_, _) => SetLanguageAndSave("uk"));
        _macLanguageMenu = MacMenu.Submenu(string.Empty, _macLangEnItem, _macLangUkItem);

        _macViewMenu = MacMenu.Submenu(
            string.Empty,
            _macCamerasItem,
            new NativeMenuItemSeparator(),
            _macGridMenu,
            _macThemeMenu,
            _macLanguageMenu);

        _macMinimizeItem = MacMenu.Item(string.Empty, (_, _) => WindowState = WindowState.Minimized, new KeyGesture(Key.M, KeyModifiers.Meta));
        _macZoomItem = MacMenu.Item(string.Empty, (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        _macWindowMenu = MacMenu.Submenu(string.Empty, _macMinimizeItem, _macZoomItem);

        var menu = new NativeMenu();
        menu.Items.Add(_macFileMenu);
        menu.Items.Add(_macViewMenu);
        menu.Items.Add(_macWindowMenu);
        NativeMenu.SetMenu(this, menu);
    }

    private void UpdateMacMenu()
    {
        if (_macFileMenu is null)
        {
            return;
        }

        var loc = Loc.Instance;
        var lang = loc.CurrentLanguageCode;
        var connected = _activeOptions is not null;

        _macFileMenu.Header = MacMenu.File(lang);
        _macConnectItem!.Header = loc["BtnConnect"];
        _macConnectItem.IsEnabled = !connected;
        _macDisconnectItem!.Header = loc["BtnDisconnect"];
        _macDisconnectItem.IsEnabled = connected;
        _macStopAllItem!.Header = loc["BtnStopLive"];

        _macViewMenu!.Header = MacMenu.View(lang);
        _macCamerasItem!.Header = MacMenu.Cameras(lang);
        _macCamerasItem.IsChecked = CameraSidebar.IsVisible;
        _macGridMenu!.Header = MacMenu.Grid(lang);
        _macGridAutoItem!.Header = loc["BtnGridAuto"];
        _macGridAutoItem.IsChecked = _gridMode == 0;
        _macGrid1Item!.IsChecked = _gridMode == 1;
        _macGrid4Item!.IsChecked = _gridMode == 4;
        _macGrid6Item!.IsChecked = _gridMode == 6;
        _macGrid8Item!.IsChecked = _gridMode == 8;

        _macThemeMenu!.Header = loc["BtnTheme"];
        _macThemeSystemItem!.Header = loc["ThemeSystem"];
        _macThemeDayItem!.Header = loc["ThemeDay"];
        _macThemeNightItem!.Header = loc["ThemeNight"];
        _macThemeSystemItem.IsChecked = App.ThemeMode == AppThemeMode.System;
        _macThemeDayItem.IsChecked = App.ThemeMode == AppThemeMode.Light;
        _macThemeNightItem.IsChecked = App.ThemeMode == AppThemeMode.Dark;

        _macLanguageMenu!.Header = loc["LblLanguage"];
        _macLangEnItem!.IsChecked = lang == "en";
        _macLangUkItem!.IsChecked = lang == "uk";

        _macWindowMenu!.Header = MacMenu.Window(lang);
        _macMinimizeItem!.Header = MacMenu.Minimize(lang);
        _macZoomItem!.Header = MacMenu.Zoom(lang);
    }
}
