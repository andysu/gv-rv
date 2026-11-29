using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace GvRv.Effects;

/// <summary>
/// GPU pixel-shader effect providing real-time brightness, contrast, and spatial smoothing for video playback.
/// </summary>
public sealed class VideoAdjustmentEffect : ShaderEffect
{
    private static readonly PixelShader SharedPixelShader = CreateShader();

    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty(nameof(Input), typeof(VideoAdjustmentEffect), 0);

    public static readonly DependencyProperty BrightnessProperty =
        DependencyProperty.Register(
            nameof(Brightness),
            typeof(double),
            typeof(VideoAdjustmentEffect),
            new UIPropertyMetadata(0.0, PixelShaderConstantCallback(0)));

    public static readonly DependencyProperty ContrastProperty =
        DependencyProperty.Register(
            nameof(Contrast),
            typeof(double),
            typeof(VideoAdjustmentEffect),
            new UIPropertyMetadata(1.0, PixelShaderConstantCallback(1)));

    public static readonly DependencyProperty SmoothnessProperty =
        DependencyProperty.Register(
            nameof(Smoothness),
            typeof(double),
            typeof(VideoAdjustmentEffect),
            new UIPropertyMetadata(0.0, PixelShaderConstantCallback(2)));

    public static readonly DependencyProperty TexelStepProperty =
        DependencyProperty.Register(
            nameof(TexelStep),
            typeof(Point),
            typeof(VideoAdjustmentEffect),
            new UIPropertyMetadata(new Point(1.0 / 704.0, 1.0 / 576.0), PixelShaderConstantCallback(3)));

    public VideoAdjustmentEffect()
    {
        PixelShader = SharedPixelShader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(BrightnessProperty);
        UpdateShaderValue(ContrastProperty);
        UpdateShaderValue(SmoothnessProperty);
        UpdateShaderValue(TexelStepProperty);
    }

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    public double Brightness
    {
        get => (double)GetValue(BrightnessProperty);
        set => SetValue(BrightnessProperty, value);
    }

    public double Contrast
    {
        get => (double)GetValue(ContrastProperty);
        set => SetValue(ContrastProperty, value);
    }

    public double Smoothness
    {
        get => (double)GetValue(SmoothnessProperty);
        set => SetValue(SmoothnessProperty, value);
    }

    public Point TexelStep
    {
        get => (Point)GetValue(TexelStepProperty);
        set => SetValue(TexelStepProperty, value);
    }

    private static PixelShader CreateShader()
    {
        var shader = new PixelShader();
        var assembly = typeof(VideoAdjustmentEffect).Assembly;
        using var stream = assembly.GetManifestResourceStream("GvRv.Shaders.VideoAdjust.ps");
        if (stream is null)
        {
            throw new InvalidOperationException("Embedded pixel shader resource 'GvRv.Shaders.VideoAdjust.ps' was not found.");
        }

        shader.SetStreamSource(stream);
        shader.Freeze();
        return shader;
    }
}
