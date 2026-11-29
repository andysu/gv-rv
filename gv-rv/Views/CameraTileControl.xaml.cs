using System.Windows;
using System.Windows.Controls;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Localization;

namespace GvRv.Views;

/// <summary>
/// Single camera playback tile wrapping a WPF MediaElement with seek-on-open, preloading, and auto-next support.
/// </summary>
public partial class CameraTileControl : UserControl
{
    private TimeSpan _pendingSeekOffset = TimeSpan.Zero;
    private double _speedRatio = 1.0;
    private bool _autoPlay = true;
    private string _statusKey = string.Empty;
    private string? _statusDetail;

    public CameraTileControl()
    {
        InitializeComponent();
        Loc.Instance.LanguageChanged += (_, _) => RefreshLocalizedText();
    }

    public int CameraId { get; private set; }

    public ArchiveSegment? CurrentSegment { get; private set; }

    public TimeSpan CurrentMediaPosition => Player.Position;

    public TimeSpan CurrentMediaDuration =>
        Player.NaturalDuration.HasTimeSpan
            ? Player.NaturalDuration.TimeSpan
            : (CurrentSegment?.Duration ?? TimeSpan.Zero);

    public event EventHandler<ArchiveSegment>? SegmentEnded;

    public event EventHandler<ArchiveSegment>? SegmentFailed;

    public void LoadSegment(int cameraId, ArchiveSegment? segment, TimeSpan offset, double speedRatio, bool autoPlay)
    {
        CameraId = cameraId;
        _speedRatio = speedRatio;
        _autoPlay = autoPlay;

        if (segment is null)
        {
            Clear(cameraId, "NoRecording");
            return;
        }

        if (!AviHeaderValidator.IsValidAviFile(segment.FilePath))
        {
            CurrentSegment = segment;
            Player.Stop();
            Player.Source = null;
            _statusKey = "InvalidAvi";
            _statusDetail = null;
            RefreshLocalizedText();
            SegmentFailed?.Invoke(this, segment);
            return;
        }

        CurrentSegment = segment;
        _pendingSeekOffset = offset > TimeSpan.Zero ? offset : TimeSpan.Zero;
        _statusKey = string.Empty;
        _statusDetail = null;
        RefreshLocalizedText();

        Player.Stop();
        Player.Source = new Uri(segment.FilePath, UriKind.Absolute);
        Player.SpeedRatio = _speedRatio;

        if (_autoPlay)
        {
            Player.Play();
        }
        else
        {
            Player.Play();
            Player.Pause();
        }
    }

    public void PreloadNext(ArchiveSegment? nextSegment)
    {
        PreloadPlayer.Stop();
        PreloadPlayer.Source = null;

        if (nextSegment is null || !AviHeaderValidator.IsValidAviFile(nextSegment.FilePath))
        {
            return;
        }

        PreloadPlayer.Source = new Uri(nextSegment.FilePath, UriKind.Absolute);
        PreloadPlayer.Pause();
    }

    public void Clear(int cameraId, string statusResourceKey = "")
    {
        CameraId = cameraId;
        CurrentSegment = null;
        _pendingSeekOffset = TimeSpan.Zero;
        _statusKey = statusResourceKey;
        _statusDetail = null;

        Player.Stop();
        Player.Source = null;
        PreloadPlayer.Stop();
        PreloadPlayer.Source = null;
        RefreshLocalizedText();
    }

    public void Play()
    {
        if (CurrentSegment is null)
        {
            return;
        }

        Player.SpeedRatio = _speedRatio;
        Player.Play();
    }

    public void Pause()
    {
        if (CurrentSegment is null)
        {
            return;
        }

        Player.Pause();
    }

    public void SetSpeedRatio(double speedRatio)
    {
        _speedRatio = speedRatio;
        if (CurrentSegment is not null)
        {
            Player.SpeedRatio = speedRatio;
        }
    }

    public void SeekWithinCurrent(TimeSpan position)
    {
        if (CurrentSegment is null)
        {
            return;
        }

        var max = CurrentMediaDuration;
        var clamped = position < TimeSpan.Zero
            ? TimeSpan.Zero
            : (max > TimeSpan.Zero && position > max ? max : position);
        Player.Position = clamped;
    }

    private void Player_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (_pendingSeekOffset > TimeSpan.Zero)
        {
            if (Player.NaturalDuration.HasTimeSpan && _pendingSeekOffset >= Player.NaturalDuration.TimeSpan)
            {
                _pendingSeekOffset = TimeSpan.Zero;
            }
            else
            {
                Player.Position = _pendingSeekOffset;
            }

            _pendingSeekOffset = TimeSpan.Zero;
        }

        Player.SpeedRatio = _speedRatio;
    }

    private void Player_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (CurrentSegment is not null)
        {
            SegmentEnded?.Invoke(this, CurrentSegment);
        }
    }

    private void Player_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        _statusKey = "DecodeErrorFormat";
        _statusDetail = e.ErrorException.Message;
        RefreshLocalizedText();

        if (CurrentSegment is not null)
        {
            SegmentFailed?.Invoke(this, CurrentSegment);
        }
    }

    private void RefreshLocalizedText()
    {
        if (CameraId > 0)
        {
            var camLabel = Loc.Instance.Format("CameraTileHeaderFormat", CameraId);
            HeaderText.Text = CurrentSegment is not null
                ? $"{camLabel} | {CurrentSegment.StartTime:HH:mm:ss}"
                : camLabel;
        }
        else
        {
            HeaderText.Text = Loc.Instance["CameraHeaderPlaceholder"];
        }

        if (string.IsNullOrWhiteSpace(_statusKey))
        {
            StatusText.Visibility = Visibility.Collapsed;
        }
        else
        {
            StatusText.Text = _statusDetail is not null
                ? Loc.Instance.Format(_statusKey, _statusDetail)
                : Loc.Instance[_statusKey];
            StatusText.Visibility = Visibility.Visible;
        }
    }
}
