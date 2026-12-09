using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GvRv.Imaging;

namespace GvLive.Views;

/// <summary>
/// Picture filter panel: enable/disable, deinterlace, local contrast, 3D DNR, sharpness, shadows, brightness,
/// contrast, smoothing, the Night and Reset presets, and the boxes of moving objects. The same settings and
/// behaviour as the filter panel of the Avalonia applications.
/// </summary>
public partial class VideoAdjustPanel : UserControl
{
    private bool _suppressEvents;

    public VideoAdjustPanel()
    {
        InitializeComponent();

        foreach (var check in new[] { EnabledCheck, DeinterlaceCheck, MotionObjectsCheck })
        {
            check.Checked += (_, _) => OnToggleChanged();
            check.Unchecked += (_, _) => OnToggleChanged();
        }

        foreach (var slider in Sliders)
        {
            slider.ValueChanged += (_, _) => OnSliderChanged();
        }

        NightButton.Click += (_, _) => ApplyPresetAndCommit(VideoAdjustOptions.NightPreset);
        ResetButton.Click += (_, _) => ApplyPresetAndCommit(VideoAdjustOptions.Default);
        UpdateValueTexts();
    }

    /// <summary>Every change, also while a slider is moving: the tiles show it at once.</summary>
    public event EventHandler<VideoAdjustOptions>? Adjusted;

    /// <summary>A finished change (toggle, preset); slider changes are committed when the panel closes.</summary>
    public event EventHandler<VideoAdjustOptions>? Committed;

    public VideoAdjustOptions CurrentOptions => new(
        Brightness: BrightnessSlider.Value,
        Contrast: ContrastSlider.Value,
        Smoothness: SmoothnessSlider.Value,
        Enabled: EnabledCheck.IsChecked == true,
        Deinterlace: DeinterlaceCheck.IsChecked == true,
        Sharpness: SharpnessSlider.Value,
        Shadows: ShadowsSlider.Value,
        TemporalDnr: DnrSlider.Value,
        LocalContrast: LocalContrastSlider.Value,
        MotionObjects: MotionObjectsCheck.IsChecked == true);

    private Slider[] Sliders =>
    [
        LocalContrastSlider, DnrSlider, SharpnessSlider, ShadowsSlider, BrightnessSlider, ContrastSlider, SmoothnessSlider
    ];

    /// <summary>Moves keyboard focus into the panel, so Tab, Space and Esc work right after it opens.</summary>
    public void FocusFirst() => EnabledCheck.Focus();

    public void SetValues(VideoAdjustOptions options)
    {
        _suppressEvents = true;
        try
        {
            EnabledCheck.IsChecked = options.Enabled;
            DeinterlaceCheck.IsChecked = options.Deinterlace;
            MotionObjectsCheck.IsChecked = options.MotionObjects;
            LocalContrastSlider.Value = Math.Clamp(options.LocalContrast, 0.0, 1.0);
            DnrSlider.Value = Math.Clamp(options.TemporalDnr, 0.0, 1.0);
            SharpnessSlider.Value = Math.Clamp(options.Sharpness, 0.0, 1.0);
            ShadowsSlider.Value = Math.Clamp(options.Shadows, 0.0, 1.0);
            BrightnessSlider.Value = Math.Clamp(options.Brightness, -0.5, 0.5);
            ContrastSlider.Value = Math.Clamp(options.Contrast, 0.5, 2.0);
            SmoothnessSlider.Value = Math.Clamp(options.Smoothness, 0.0, 1.0);
            UpdateValueTexts();
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void ApplyPresetAndCommit(VideoAdjustOptions preset)
    {
        // Presets change the picture; the boxes of moving objects stay as they are.
        SetValues(preset with { MotionObjects = MotionObjectsCheck.IsChecked == true });
        var current = CurrentOptions;
        Adjusted?.Invoke(this, current);
        Committed?.Invoke(this, current);
    }

    private void OnToggleChanged()
    {
        if (_suppressEvents)
        {
            return;
        }

        var current = CurrentOptions;
        Adjusted?.Invoke(this, current);
        Committed?.Invoke(this, current);
    }

    private void OnSliderChanged()
    {
        // ValueChanged also fires while InitializeComponent sets Value from XAML, before the value texts exist.
        if (_suppressEvents || SmoothnessValue is null)
        {
            return;
        }

        UpdateValueTexts();
        Adjusted?.Invoke(this, CurrentOptions);
    }

    private void UpdateValueTexts()
    {
        LocalContrastValue.Text = Format(LocalContrastSlider.Value, "0.00");
        DnrValue.Text = Format(DnrSlider.Value, "0.00");
        SharpnessValue.Text = Format(SharpnessSlider.Value, "0.00");
        ShadowsValue.Text = Format(ShadowsSlider.Value, "0.00");
        BrightnessValue.Text = Format(BrightnessSlider.Value, "+0.00;-0.00;0.00");
        ContrastValue.Text = Format(ContrastSlider.Value, "0.00");
        SmoothnessValue.Text = Format(SmoothnessSlider.Value, "0.00");
    }

    private static string Format(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);
}
