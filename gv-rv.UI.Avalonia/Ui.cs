using Avalonia.Automation;
using Avalonia.Controls;

namespace GvRv.UI;

public static class Ui
{
    /// <summary>Noto Sans bundled from Google Fonts, the same text on Linux and macOS.</summary>
    public const string FontFamily = "avares://gv-rv.UI.Avalonia/Assets/Fonts#Noto Sans";

    /// <summary>Icon-only controls get a tooltip and a name for screen readers.</summary>
    public static void SetAccessibleName(Control control, string name)
    {
        AutomationProperties.SetName(control, name);
        ToolTip.SetTip(control, name);
    }

    public static void SetIcon(Button button, string glyph, string name)
    {
        button.Content = glyph;
        SetAccessibleName(button, name);
    }

    public static TextBlock MenuIcon(string glyph) => new() { Text = glyph, Classes = { "icon" } };
}
