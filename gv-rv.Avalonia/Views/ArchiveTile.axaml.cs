using System.Globalization;
using Avalonia.Controls;

namespace GvRv.Avalonia.Views;

/// <summary>One camera of the archive grid. Item 64a shows the assigned camera; playback follows in item 64b.</summary>
public partial class ArchiveTile : UserControl
{
    public ArchiveTile()
    {
        InitializeComponent();
        ApplyTexts();
    }

    public int? CameraId { get; private set; }

    public void Assign(int? cameraId)
    {
        CameraId = cameraId;
        ApplyTexts();
    }

    public void ApplyTexts()
    {
        TopBar.IsVisible = CameraId is not null;
        CameraNumberText.Text = CameraId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        ToolTip.SetTip(CameraNumberText, CameraId is { } id ? Loc.Instance.Format("CameraItemFormat", id) : null);
        MessageText.Text = string.Empty;
    }
}
