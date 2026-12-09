using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using GvRv.Imaging;

namespace GvRv.UI;

/// <summary>Shared realtime video filter flyout (enable/disable, deinterlace, sharpness, shadows, brightness, contrast, smoothness) and the boxes of moving objects.</summary>
public sealed class VideoAdjustFlyout
{
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, FontSize = 13 };
    private readonly CheckBox _enabledCheck = new() { IsChecked = true };
    private readonly CheckBox _deinterlaceCheck = new();
    private readonly CheckBox _motionObjectsCheck = new();

    private readonly TextBlock _localContrastLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _localContrastValue = new() { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _localContrastSlider = new() { Minimum = 0.0, Maximum = 1.0, SmallChange = 0.05, LargeChange = 0.2, Width = 190 };

    private readonly TextBlock _dnrLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _dnrValue = new() { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _dnrSlider = new() { Minimum = 0.0, Maximum = 1.0, SmallChange = 0.05, LargeChange = 0.2, Width = 190 };

    private readonly TextBlock _sharpnessLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _sharpnessValue = new() { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _sharpnessSlider = new() { Minimum = 0.0, Maximum = 1.0, SmallChange = 0.05, LargeChange = 0.2, Width = 190 };

    private readonly TextBlock _shadowsLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _shadowsValue = new() { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _shadowsSlider = new() { Minimum = 0.0, Maximum = 1.0, SmallChange = 0.05, LargeChange = 0.2, Width = 190 };

    private readonly TextBlock _brightnessLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _brightnessValue = new() { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _brightnessSlider = new() { Minimum = -0.5, Maximum = 0.5, SmallChange = 0.02, LargeChange = 0.1, Width = 190 };

    private readonly TextBlock _contrastLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _contrastValue = new() { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _contrastSlider = new() { Minimum = 0.5, Maximum = 2.0, Value = 1.0, SmallChange = 0.05, LargeChange = 0.15, Width = 190 };

    private readonly TextBlock _smoothnessLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _smoothnessValue = new() { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _smoothnessSlider = new() { Minimum = 0.0, Maximum = 1.0, SmallChange = 0.05, LargeChange = 0.2, Width = 190 };

    private readonly Button _nightButton = new() { MinWidth = 86 };
    private readonly Button _resetButton = new() { MinWidth = 86 };
    private bool _suppressEvents;

    public VideoAdjustFlyout()
    {
        var actions = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(_nightButton, Dock.Left);
        DockPanel.SetDock(_resetButton, Dock.Right);
        actions.Children.Add(_nightButton);
        actions.Children.Add(_resetButton);

        var panel = new StackPanel
        {
            Width = 256,
            Spacing = 7,
            Margin = new Thickness(4)
        };
        panel.Children.Add(_title);
        panel.Children.Add(_enabledCheck);
        panel.Children.Add(_deinterlaceCheck);
        panel.Children.Add(Row(_localContrastLabel, _localContrastValue, _localContrastSlider));
        panel.Children.Add(Row(_dnrLabel, _dnrValue, _dnrSlider));
        panel.Children.Add(Row(_sharpnessLabel, _sharpnessValue, _sharpnessSlider));
        panel.Children.Add(Row(_shadowsLabel, _shadowsValue, _shadowsSlider));
        panel.Children.Add(Row(_brightnessLabel, _brightnessValue, _brightnessSlider));
        panel.Children.Add(Row(_contrastLabel, _contrastValue, _contrastSlider));
        panel.Children.Add(Row(_smoothnessLabel, _smoothnessValue, _smoothnessSlider));
        panel.Children.Add(actions);
        panel.Children.Add(new Separator { Margin = new Thickness(0, 2) });
        panel.Children.Add(_motionObjectsCheck);

        Flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = panel
        };

        _enabledCheck.IsCheckedChanged += (_, _) => OnToggleChanged();
        _deinterlaceCheck.IsCheckedChanged += (_, _) => OnToggleChanged();
        _motionObjectsCheck.IsCheckedChanged += (_, _) => OnToggleChanged();
        _localContrastSlider.PropertyChanged += (_, e) => OnSliderPropertyChanged(e);
        _dnrSlider.PropertyChanged += (_, e) => OnSliderPropertyChanged(e);
        _sharpnessSlider.PropertyChanged += (_, e) => OnSliderPropertyChanged(e);
        _shadowsSlider.PropertyChanged += (_, e) => OnSliderPropertyChanged(e);
        _brightnessSlider.PropertyChanged += (_, e) => OnSliderPropertyChanged(e);
        _contrastSlider.PropertyChanged += (_, e) => OnSliderPropertyChanged(e);
        _smoothnessSlider.PropertyChanged += (_, e) => OnSliderPropertyChanged(e);

        _nightButton.Click += (_, _) => ApplyPresetAndCommit(VideoAdjustOptions.NightPreset);
        _resetButton.Click += (_, _) => ApplyPresetAndCommit(VideoAdjustOptions.Default);
        Flyout.Closed += (_, _) => Committed?.Invoke(this, CurrentOptions);
        UpdateValueTexts();
    }

    public Flyout Flyout { get; }

    public VideoAdjustOptions CurrentOptions => new(
        Brightness: _brightnessSlider.Value,
        Contrast: _contrastSlider.Value,
        Smoothness: _smoothnessSlider.Value,
        Enabled: _enabledCheck.IsChecked == true,
        Deinterlace: _deinterlaceCheck.IsChecked == true,
        Sharpness: _sharpnessSlider.Value,
        Shadows: _shadowsSlider.Value,
        TemporalDnr: _dnrSlider.Value,
        LocalContrast: _localContrastSlider.Value,
        MotionObjects: _motionObjectsCheck.IsChecked == true);

    public event EventHandler<VideoAdjustOptions>? Adjusted;

    public event EventHandler<VideoAdjustOptions>? Committed;

    public void ApplyTexts(string title, string brightness, string contrast, string smoothness, string reset, string lang = "en")
    {
        var uk = string.Equals(lang, "uk", StringComparison.OrdinalIgnoreCase);
        _title.Text = title;
        _enabledCheck.Content = uk ? "Увімкнути фільтр" : "Enable filter";
        _deinterlaceCheck.Content = uk ? "Прибрати полоси через рядок (Deinterlace)" : "Remove line-by-line stripes (Deinterlace)";
        _localContrastLabel.Text = uk ? "Локальний контраст (CLAHE)" : "Local contrast (CLAHE)";
        _dnrLabel.Text = uk ? "Шумодав / Анти-флікер (3D DNR)" : "Denoise / Deflicker (3D DNR)";
        _sharpnessLabel.Text = uk ? "Різкість по контурах" : "Contour sharpness";
        _shadowsLabel.Text = uk ? "Висвітлення тіней" : "Shadow lift";
        _brightnessLabel.Text = brightness;
        _contrastLabel.Text = contrast;
        _smoothnessLabel.Text = smoothness;
        _nightButton.Content = uk ? "Ніч" : "Night";
        _motionObjectsCheck.Content = uk ? "Рамки рухомих об'єктів" : "Boxes around moving objects";
        _resetButton.Content = reset;
    }

    public void SetValues(VideoAdjustOptions options)
    {
        _suppressEvents = true;
        try
        {
            _enabledCheck.IsChecked = options.Enabled;
            _deinterlaceCheck.IsChecked = options.Deinterlace;
            _motionObjectsCheck.IsChecked = options.MotionObjects;
            _localContrastSlider.Value = Math.Clamp(options.LocalContrast, 0.0, 1.0);
            _dnrSlider.Value = Math.Clamp(options.TemporalDnr, 0.0, 1.0);
            _sharpnessSlider.Value = Math.Clamp(options.Sharpness, 0.0, 1.0);
            _shadowsSlider.Value = Math.Clamp(options.Shadows, 0.0, 1.0);
            _brightnessSlider.Value = Math.Clamp(options.Brightness, -0.5, 0.5);
            _contrastSlider.Value = Math.Clamp(options.Contrast, 0.5, 2.0);
            _smoothnessSlider.Value = Math.Clamp(options.Smoothness, 0.0, 1.0);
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
        SetValues(preset with { MotionObjects = _motionObjectsCheck.IsChecked == true });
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

    private void OnSliderPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Slider.ValueProperty || _suppressEvents)
        {
            return;
        }

        UpdateValueTexts();
        Adjusted?.Invoke(this, CurrentOptions);
    }

    private void UpdateValueTexts()
    {
        _localContrastValue.Text = _localContrastSlider.Value.ToString("0.00", CultureInfo.InvariantCulture);
        _dnrValue.Text = _dnrSlider.Value.ToString("0.00", CultureInfo.InvariantCulture);
        _sharpnessValue.Text = _sharpnessSlider.Value.ToString("0.00", CultureInfo.InvariantCulture);
        _shadowsValue.Text = _shadowsSlider.Value.ToString("0.00", CultureInfo.InvariantCulture);
        _brightnessValue.Text = _brightnessSlider.Value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
        _contrastValue.Text = _contrastSlider.Value.ToString("0.00", CultureInfo.InvariantCulture);
        _smoothnessValue.Text = _smoothnessSlider.Value.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private static StackPanel Row(TextBlock label, TextBlock value, Slider slider)
    {
        // A long label (Ukrainian «Шумодав / Анти-флікер (3D DNR)») goes on to a second line instead of being cut off.
        label.TextWrapping = TextWrapping.Wrap;
        value.VerticalAlignment = VerticalAlignment.Top;
        var header = new DockPanel();
        DockPanel.SetDock(value, Dock.Right);
        header.Children.Add(value);
        header.Children.Add(label);
        return new StackPanel
        {
            Spacing = 2,
            Children = { header, slider }
        };
    }
}
