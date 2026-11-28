using System.Windows;
using System.Windows.Controls;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvRv.Views;

/// <summary>
/// Single camera playback tile wrapping a WPF MediaElement with seek-on-open, preloading, and auto-next support.
/// </summary>
public partial class CameraTileControl : UserControl
{
    private TimeSpan _pendingSeekOffset = TimeSpan.Zero;
    private double _speedRatio = 1.0;
    private bool _autoPlay = true;

    public CameraTileControl()
    {
        InitializeComponent();
    }

    public int CameraId { get; private set; }

    public ArchiveSegment? CurrentSegment { get; private set; }

    public TimeSpan CurrentMediaPosition => Player.Position;

    public event EventHandler<ArchiveSegment>? SegmentEnded;

    public event EventHandler<ArchiveSegment>? SegmentFailed;

    public void LoadSegment(int cameraId, ArchiveSegment? segment, TimeSpan offset, double speedRatio, bool autoPlay)
    {
        CameraId = cameraId;
        _speedRatio = speedRatio;
        _autoPlay = autoPlay;

        if (segment is null)
        {
            Clear(cameraId, "Немає запису");
            return;
        }

        if (!AviHeaderValidator.IsValidAviFile(segment.FilePath))
        {
            CurrentSegment = segment;
            Player.Stop();
            Player.Source = null;
            HeaderText.Text = $"Cam {cameraId:D2} | {segment.StartTime:HH:mm:ss}";
            StatusText.Text = "Пошкоджений або недоступний AVI";
            StatusText.Visibility = Visibility.Visible;
            SegmentFailed?.Invoke(this, segment);
            return;
        }

        CurrentSegment = segment;
        _pendingSeekOffset = offset > TimeSpan.Zero ? offset : TimeSpan.Zero;
        HeaderText.Text = $"Cam {cameraId:D2} | {segment.StartTime:HH:mm:ss}";
        StatusText.Visibility = Visibility.Collapsed;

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

    public void Clear(int cameraId, string statusMessage = "")
    {
        CameraId = cameraId;
        CurrentSegment = null;
        _pendingSeekOffset = TimeSpan.Zero;

        Player.Stop();
        Player.Source = null;
        PreloadPlayer.Stop();
        PreloadPlayer.Source = null;
        HeaderText.Text = $"Cam {cameraId:D2}";

        if (string.IsNullOrWhiteSpace(statusMessage))
        {
            StatusText.Visibility = Visibility.Collapsed;
        }
        else
        {
            StatusText.Text = statusMessage;
            StatusText.Visibility = Visibility.Visible;
        }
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
        StatusText.Text = $"Помилка декодування\n({e.ErrorException.Message})";
        StatusText.Visibility = Visibility.Visible;

        if (CurrentSegment is not null)
        {
            SegmentFailed?.Invoke(this, CurrentSegment);
        }
    }
}
