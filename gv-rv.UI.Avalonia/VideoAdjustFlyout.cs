using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace GvRv.UI;

/// <summary>Shared Brightness / Contrast / Smoothness flyout for Avalonia video players.</summary>
public sealed class VideoAdjustFlyout
{
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, FontSize = 13 };
    private readonly TextBlock _brightnessLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _brightnessValue = new() { Width = 42, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _brightnessSlider = new() { Minimum = -0.5, Maximum = 0.5, SmallChange = 0.02, LargeChange = 0.1, Width = 170 };

    private readonly TextBlock _contrastLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _contrastValue = new() { Width = 42, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _contrastSlider = new() { Minimum = 0.5, Maximum = 2.0, Value = 1.0, SmallChange = 0.05, LargeChange = 0.15, Width = 170 };

    private readonly TextBlock _smoothnessLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _smoothnessValue = new() { Width = 42, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _smoothnessSlider = new() { Minimum = 0.0, Maximum = 1.0, SmallChange = 0.05, LargeChange = 0.2, Width = 170 };

    private readonly Button _resetButton = new() { HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 90 };
    private bool _suppressEvents;

    public VideoAdjustFlyout()
    {
        var panel = new StackPanel
        {
            Width = 236,
            Spacing = 8,
            Margin = new Thickness(4)
        };
        panel.Children.Add(_title);
        panel.Children.Add(Row(_brightnessLabel, _brightnessValue, _brightnessSlider));
        panel.Children.Add(Row(_contrastLabel, _contrastValue, _contrastSlider));
        panel.Children.Add(Row(_smoothnessLabel, _smoothnessValue, _smoothnessSlider));
        panel.Children.Add(_resetButton);

        Flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = panel
        };

        _brightnessSlider.PropertyChanged += (_, e) => OnSliderPropertyChanged(e);
        _contrastSlider.PropertyChanged += (_, e) => OnSliderPropertyChanged(e);
        _smoothnessSlider.PropertyChanged += (_, e) => OnSliderPropertyChanged(e);
        _resetButton.Click += (_, _) =>
        {
            SetValues(VideoAdjustOptions.Default);
            var current = CurrentOptions;
            Adjusted?.Invoke(this, current);
            Committed?.Invoke(this, current);
        };
        Flyout.Closed += (_, _) => Committed?.Invoke(this, CurrentOptions);
        UpdateValueTexts();
    }

    public Flyout Flyout { get; }

    public VideoAdjustOptions CurrentOptions =>
        new(_brightnessSlider.Value, _contrastSlider.Value, _smoothnessSlider.Value);

    public event EventHandler<VideoAdjustOptions>? Adjusted;

    public event EventHandler<VideoAdjustOptions>? Committed;

    public void ApplyTexts(string title, string brightness, string contrast, string smoothness, string reset)
    {
        _title.Text = title;
        _brightnessLabel.Text = brightness;
        _contrastLabel.Text = contrast;
        _smoothnessLabel.Text = smoothness;
        _resetButton.Content = reset;
    }

    public void SetValues(VideoAdjustOptions options)
    {
        _suppressEvents = true;
        try
        {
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
        _brightnessValue.Text = _brightnessSlider.Value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
        _contrastValue.Text = _contrastSlider.Value.ToString("0.00", CultureInfo.InvariantCulture);
        _smoothnessValue.Text = _smoothnessSlider.Value.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private static StackPanel Row(TextBlock label, TextBlock value, Slider slider)
    {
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
