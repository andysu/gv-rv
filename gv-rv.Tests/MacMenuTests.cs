using Avalonia.Controls;
using Avalonia.Input;
using GvRv.UI;
using Xunit;

namespace GvRv.Tests;

public class MacMenuTests
{
    [Theory]
    [InlineData("en", "File", "View", "Playback", "Help", "About gv-rv")]
    [InlineData("uk", "Файл", "Вигляд", "Відтворення", "Довідка", "Про gv-rv")]
    public void MenuLabels_LocalizeForEnglishAndUkrainian(
        string lang,
        string file,
        string view,
        string playback,
        string help,
        string about)
    {
        Assert.Equal(file, MacMenu.File(lang));
        Assert.Equal(view, MacMenu.View(lang));
        Assert.Equal(playback, MacMenu.Playback(lang));
        Assert.Equal(help, MacMenu.Help(lang));
        Assert.Equal(about, MacMenu.About(lang, "gv-rv"));
        Assert.Equal(lang == "uk" ? "Вікно" : "Window", MacMenu.Window(lang));
        Assert.Equal(lang == "uk" ? "Згорнути" : "Minimize", MacMenu.Minimize(lang));
        Assert.Equal(lang == "uk" ? "Збільшити" : "Zoom", MacMenu.Zoom(lang));
    }

    [Fact]
    public void Helpers_CreateExpectedNativeMenuItemsAndSubmenus()
    {
        var clicked = false;
        var gesture = new KeyGesture(Key.O, KeyModifiers.Meta);
        var item = MacMenu.Item("Open", (_, _) => clicked = true, gesture);
        var radio = MacMenu.Radio("Single", (_, _) => { });
        var check = MacMenu.Check("Cameras", (_, _) => { });
        var submenu = MacMenu.Submenu("File", item, radio, check);

        Assert.Equal("Open", item.Header);
        Assert.Equal(gesture, item.Gesture);
        Assert.Equal(MenuItemToggleType.Radio, radio.ToggleType);
        Assert.Equal(MenuItemToggleType.CheckBox, check.ToggleType);
        Assert.NotNull(submenu.Menu);
        Assert.Equal(3, submenu.Menu.Items.Count);

        ((INativeMenuItemExporterEventsImplBridge)item).RaiseClicked();
        Assert.True(clicked);
    }
}
