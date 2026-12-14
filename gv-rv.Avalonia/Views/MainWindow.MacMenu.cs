using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GvRv.Core.Models;
using GvRv.UI;

namespace GvRv.Avalonia.Views;

public partial class MainWindow
{
    private NativeMenuItem? _macFileMenu;
    private NativeMenuItem? _macOpenFolderItem;
    private NativeMenuItem? _macOpenServerItem;
    private NativeMenuItem? _macSaveClipItem;
    private NativeMenuItem? _macSaveFrameItem;
    private NativeMenuItem? _macViewMenu;
    private NativeMenuItem? _macCamerasItem;
    private NativeMenuItem? _macGridMenu;
    private NativeMenuItem? _macGrid1Item;
    private NativeMenuItem? _macGrid4Item;
    private NativeMenuItem? _macGrid8Item;
    private NativeMenuItem? _macThemeMenu;
    private NativeMenuItem? _macThemeSystemItem;
    private NativeMenuItem? _macThemeDayItem;
    private NativeMenuItem? _macThemeNightItem;
    private NativeMenuItem? _macLanguageMenu;
    private NativeMenuItem? _macLangEnItem;
    private NativeMenuItem? _macLangUkItem;
    private NativeMenuItem? _macPlaybackMenu;
    private NativeMenuItem? _macPlayPauseItem;
    private NativeMenuItem? _macStopItem;
    private NativeMenuItem? _macBackItem;
    private NativeMenuItem? _macForwardItem;
    private NativeMenuItem? _macMotionItem;
    private NativeMenuItem? _macNextMotionItem;
    private NativeMenuItem? _macWindowMenu;
    private NativeMenuItem? _macMinimizeItem;
    private NativeMenuItem? _macZoomItem;
    private NativeMenuItem? _macHelpMenu;
    private NativeMenuItem? _macHelpItem;

    private void InitializeMacMenu()
    {
        if (!OperatingSystem.IsMacOS() || _macFileMenu is not null)
        {
            return;
        }

        _macOpenFolderItem = MacMenu.Item(string.Empty, (_, _) => OnOpenFolderClick(this, new RoutedEventArgs()), new KeyGesture(Key.O, KeyModifiers.Meta));
        _macOpenServerItem = MacMenu.Item(string.Empty, (_, _) => OnOpenServerClick(this, new RoutedEventArgs()), new KeyGesture(Key.K, KeyModifiers.Meta));
        _macSaveClipItem = MacMenu.Item(string.Empty, (_, _) => SaveClip(), new KeyGesture(Key.S, KeyModifiers.Meta));
        _macSaveFrameItem = MacMenu.Item(string.Empty, (_, _) => SaveFrame());
        _macFileMenu = MacMenu.Submenu(string.Empty, _macOpenFolderItem, _macOpenServerItem, new NativeMenuItemSeparator(), _macSaveClipItem, _macSaveFrameItem);

        _macCamerasItem = MacMenu.Check(string.Empty, (_, _) => ToggleSidebar(), new KeyGesture(Key.B, KeyModifiers.Meta));
        _macGrid1Item = MacMenu.Radio("1", (_, _) => SetLayout(GridLayoutMode.Single), new KeyGesture(Key.D1, KeyModifiers.Meta));
        _macGrid4Item = MacMenu.Radio("4", (_, _) => SetLayout(GridLayoutMode.Quad), new KeyGesture(Key.D4, KeyModifiers.Meta));
        _macGrid8Item = MacMenu.Radio("8", (_, _) => SetLayout(GridLayoutMode.Octa), new KeyGesture(Key.D8, KeyModifiers.Meta));
        _macGridMenu = MacMenu.Submenu(string.Empty, _macGrid1Item, _macGrid4Item, _macGrid8Item);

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

        _macPlayPauseItem = MacMenu.Item(string.Empty, (_, _) => TogglePlay());
        _macStopItem = MacMenu.Item(string.Empty, (_, _) => StopAll(), new KeyGesture(Key.OemPeriod, KeyModifiers.Meta));
        _macBackItem = MacMenu.Item(string.Empty, (_, _) => SeekRelative(TimeSpan.FromSeconds(-10)));
        _macForwardItem = MacMenu.Item(string.Empty, (_, _) => SeekRelative(TimeSpan.FromSeconds(10)));
        _macMotionItem = MacMenu.Item(string.Empty, (_, _) => OnMotionClick(this, new RoutedEventArgs()));
        _macNextMotionItem = MacMenu.Item(string.Empty, (_, _) => OnNextMotionClick(this, new RoutedEventArgs()));
        _macPlaybackMenu = MacMenu.Submenu(
            string.Empty,
            _macPlayPauseItem,
            _macStopItem,
            new NativeMenuItemSeparator(),
            _macBackItem,
            _macForwardItem,
            new NativeMenuItemSeparator(),
            _macMotionItem,
            _macNextMotionItem);

        _macHelpItem = MacMenu.Item(string.Empty, (_, _) => ShowHelp(), new KeyGesture(Key.OemQuestion, KeyModifiers.Meta));
        _macHelpMenu = MacMenu.Submenu(string.Empty, _macHelpItem);

        _macMinimizeItem = MacMenu.Item(string.Empty, (_, _) => WindowState = WindowState.Minimized, new KeyGesture(Key.M, KeyModifiers.Meta));
        _macZoomItem = MacMenu.Item(string.Empty, (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        _macWindowMenu = MacMenu.Submenu(string.Empty, _macMinimizeItem, _macZoomItem);

        var menu = new NativeMenu();
        menu.Items.Add(_macFileMenu);
        menu.Items.Add(_macViewMenu);
        menu.Items.Add(_macPlaybackMenu);
        menu.Items.Add(_macWindowMenu);
        menu.Items.Add(_macHelpMenu);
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

        _macFileMenu.Header = MacMenu.File(lang);
        _macOpenFolderItem!.Header = loc["OpenFolderMenu"];
        _macOpenServerItem!.Header = loc["OpenServerMenu"];
        _macSaveClipItem!.Header = loc["SaveClip"];
        // Enabled while nothing is being saved: the tile may open after this update; without a recording the command says so.
        _macSaveClipItem.IsEnabled = !_savingClip;
        _macSaveFrameItem!.Header = loc["SaveFrame"];
        _macSaveFrameItem.IsEnabled = !_savingFrame;

        _macViewMenu!.Header = MacMenu.View(lang);
        _macCamerasItem!.Header = MacMenu.Cameras(lang);
        _macCamerasItem.IsChecked = Sidebar.IsVisible;
        _macGridMenu!.Header = MacMenu.Grid(lang);
        _macGrid1Item!.IsChecked = _controller.LayoutMode == GridLayoutMode.Single;
        _macGrid4Item!.IsChecked = _controller.LayoutMode == GridLayoutMode.Quad;
        _macGrid8Item!.IsChecked = _controller.LayoutMode == GridLayoutMode.Octa;

        _macThemeMenu!.Header = loc["ThemeLabel"];
        _macThemeSystemItem!.Header = loc["ThemeSystem"];
        _macThemeDayItem!.Header = loc["MenuThemeDay"];
        _macThemeNightItem!.Header = loc["MenuThemeNight"];
        _macThemeSystemItem.IsChecked = App.ThemeMode == AppThemeMode.System;
        _macThemeDayItem.IsChecked = App.ThemeMode == AppThemeMode.Light;
        _macThemeNightItem.IsChecked = App.ThemeMode == AppThemeMode.Dark;

        _macLanguageMenu!.Header = loc["MenuLanguage"];
        _macLangEnItem!.IsChecked = lang == "en";
        _macLangUkItem!.IsChecked = lang == "uk";

        _macPlaybackMenu!.Header = MacMenu.Playback(lang);
        _macPlayPauseItem!.Header = _playing ? loc["ActionPause"] : loc["ActionPlay"];
        _macStopItem!.Header = loc["ActionStop"];
        _macBackItem!.Header = MacMenu.Back10s(lang);
        _macForwardItem!.Header = MacMenu.Forward10s(lang);
        _macMotionItem!.Header = MotionText.Text ?? loc["AnalyzeMotion"];
        _macMotionItem.IsEnabled = MotionButton.IsEnabled;
        _macNextMotionItem!.Header = loc["NextMotionLabel"];
        _macNextMotionItem.IsEnabled = NextMotionButton.IsVisible && NextMotionButton.IsEnabled;

        _macWindowMenu!.Header = MacMenu.Window(lang);
        _macMinimizeItem!.Header = MacMenu.Minimize(lang);
        _macZoomItem!.Header = MacMenu.Zoom(lang);

        _macHelpMenu!.Header = MacMenu.Help(lang);
        _macHelpItem!.Header = loc["HelpMenu"];
    }
}
