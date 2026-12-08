using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace GvRv.UI;

/// <summary>
/// The system accent colour (GNOME, macOS, Windows) made readable: buttons with white text keep its hue, with the
/// lightness changed until the text reaches 4.5:1; the shown-frame mark on the timeline reaches 3:1 against the
/// surface around it. A colour that is readable already stays as it is.
/// </summary>
public static class AccentPalette
{
    public const double TextContrast = 4.5;
    public const double GraphicContrast = 3.0;

    /// <summary>Accent button states and the timeline mark (<c>AccentBrush</c>).</summary>
    public readonly record struct Colors(Color Button, Color ButtonPointerOver, Color ButtonPressed, Color Mark);

    public static Colors Compute(Color accent, Color surface, bool dark)
    {
        var button = UntilContrast(accent, Avalonia.Media.Colors.White, TextContrast, lighter: false);
        var (h, s, l) = ToHsl(button);
        // Pointer over and pressed go darker, so the white text only gains contrast.
        var pointerOver = FromHsl(h, s, Math.Max(0, l - 0.05));
        var pressed = FromHsl(h, s, Math.Max(0, l - 0.10));
        var mark = UntilContrast(accent, surface, GraphicContrast, lighter: dark);
        return new Colors(button, pointerOver, pressed, mark);
    }

    /// <summary>Follows the system accent and the theme of <paramref name="app"/> from now on.</summary>
    public static void Attach(Application app)
    {
        void Apply() => ApplyTo(app);
        app.ActualThemeVariantChanged += (_, _) => Apply();
        if (app.PlatformSettings is { } settings)
        {
            settings.ColorValuesChanged += (_, _) => Apply();
        }

        Apply();
    }

    private static void ApplyTo(Application app)
    {
        var accent = app.PlatformSettings?.GetColorValues().AccentColor1 ?? Color.Parse("#0078D7");
        var variant = app.ActualThemeVariant;
        var surface = app.TryGetResource("SurfaceBgBrush", variant, out var value) && value is ISolidColorBrush brush
            ? brush.Color
            : variant == ThemeVariant.Dark ? Color.Parse("#1E1E1E") : Color.Parse("#F5F6F8");
        var colors = Compute(accent, surface, variant == ThemeVariant.Dark);

        // Keys set on the application itself come before the theme dictionaries.
        var resources = app.Resources;
        resources["AccentButtonBackground"] = new SolidColorBrush(colors.Button);
        resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(colors.ButtonPointerOver);
        resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(colors.ButtonPressed);
        resources["AccentButtonForeground"] = Brushes.White;
        resources["AccentButtonForegroundPointerOver"] = Brushes.White;
        resources["AccentButtonForegroundPressed"] = Brushes.White;
        resources["AccentBrush"] = new SolidColorBrush(colors.Mark);
    }

    /// <summary>WCAG contrast ratio of two opaque colours.</summary>
    public static double Contrast(Color a, Color b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static Color UntilContrast(Color color, Color against, double ratio, bool lighter)
    {
        var (h, s, l) = ToHsl(color);
        var result = color;
        while (Contrast(result, against) < ratio && (lighter ? l < 1 : l > 0))
        {
            l = Math.Clamp(l + (lighter ? 0.01 : -0.01), 0, 1);
            result = FromHsl(h, s, l);
        }

        return result;
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var x = v / 255.0;
            return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    public static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        if (max == min)
        {
            return (0, 0, l);
        }

        var d = max - min;
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        var h = max == r ? (g - b) / d + (g < b ? 6 : 0)
            : max == g ? (b - r) / d + 2
            : (r - g) / d + 4;
        return (h * 60, s, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        static byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return Color.FromRgb(B(r + m), B(g + m), B(b + m));
    }
}
