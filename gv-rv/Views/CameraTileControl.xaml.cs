using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GvRv.Core.Models;
using GvRv.Effects;
using GvRv.Localization;

namespace GvRv.Views;

/// <summary>
/// Single camera playback tile supporting zero-copy A/B MediaElement swapping for seamless single-view playback.
/// </summary>
public partial class CameraTileControl : UserControl
{
    private MediaElement _activePlayer;
    private MediaElement _standbyPlayer;
    private ArchiveSegment? _preloadedSegment;
    private string? _preloadedPath;
    private bool _preloadedReady;
    private TimeSpan _pendingSeekOffset = TimeSpan.Zero;
    private long _lastOverlaySecondStamp = -1;
    private double _speedRatio = 1.0;
    private bool _autoPlay = true;
    private string _statusKey = string.Empty;
    private string? _statusDetail;
    private VideoAdjustmentEffect? _videoEffect;
    private double _brightness;
    private double _contrast = 1.0;
    private double _smoothness;

    public CameraTileControl()
    {
        InitializeComponent();
        _activePlayer = Player;
        _standbyPlayer = PreloadPlayer;
        Loc.Instance.LanguageChanged += (_, _) => RefreshLocalizedText();
    }

    public int CameraId { get; private set; }

    public ArchiveSegment? CurrentSegment { get; private set; }

    public TimeSpan CurrentMediaPosition => _activePlayer.Position;

    public TimeSpan CurrentMediaDuration =>
        _activePlayer.NaturalDuration.HasTimeSpan
            ? _activePlayer.NaturalDuration.TimeSpan
            : (CurrentSegment?.Duration ?? TimeSpan.Zero);

    public event EventHandler<ArchiveSegment>? SegmentEnded;

    public event EventHandler<ArchiveSegment>? SegmentFailed;

    public void LoadSegment(
        int cameraId,
        ArchiveSegment? segment,
        TimeSpan offset,
        double speedRatio,
        bool autoPlay,
        string? resolvedFilePath = null)
    {
        CameraId = cameraId;
        _speedRatio = speedRatio;
        _autoPlay = autoPlay;
        HideLoading();

        if (segment is null)
        {
            Clear(cameraId, "NoRecording");
            return;
        }

        var playablePath = string.IsNullOrWhiteSpace(resolvedFilePath) ? segment.FilePath : resolvedFilePath;
        if (string.IsNullOrWhiteSpace(playablePath))
        {
            FailCurrentSegment(segment, "InvalidAvi", detail: null);
            return;
        }

        CurrentSegment = segment;
        _lastOverlaySecondStamp = -1;
        _statusKey = string.Empty;
        _statusDetail = null;
        RefreshLocalizedText();

        if (MatchesPreloaded(segment, playablePath) && _standbyPlayer.Source is not null)
        {
            _activePlayer.Stop();
            _activePlayer.Source = null;
            _activePlayer.Visibility = Visibility.Collapsed;
            _activePlayer.IsMuted = true;

            (_activePlayer, _standbyPlayer) = (_standbyPlayer, _activePlayer);
            _standbyPlayer.Effect = null;
            ApplyVideoEffectToActivePlayer();
            _activePlayer.IsMuted = false;
            _activePlayer.Visibility = Visibility.Visible;
            _activePlayer.SpeedRatio = _speedRatio;

            var targetOffset = offset > TimeSpan.Zero ? offset : TimeSpan.Zero;
            if (_preloadedReady)
            {
                if (targetOffset > TimeSpan.Zero)
                {
                    _activePlayer.Position = _activePlayer.NaturalDuration.HasTimeSpan && targetOffset >= _activePlayer.NaturalDuration.TimeSpan
                        ? TimeSpan.Zero
                        : targetOffset;
                }
                _pendingSeekOffset = TimeSpan.Zero;
            }
            else
            {
                _pendingSeekOffset = targetOffset;
            }

            ClearPreloadState();
            ApplyPlayState();
            RefreshPlaybackOverlay(forceTimestampOffset: targetOffset);
            return;
        }

        _pendingSeekOffset = offset > TimeSpan.Zero ? offset : TimeSpan.Zero;
        _activePlayer.Stop();
        ApplyVideoEffectToActivePlayer();
        _activePlayer.IsMuted = false;
        _activePlayer.Visibility = Visibility.Visible;
        _activePlayer.Source = new Uri(playablePath, UriKind.Absolute);
        _activePlayer.SpeedRatio = _speedRatio;

        ApplyPlayState();
        RefreshPlaybackOverlay(forceTimestampOffset: _pendingSeekOffset);
    }

    public void PreloadNext(ArchiveSegment? nextSegment, string? resolvedFilePath = null, bool enableDecoderPreload = true)
    {
        if (!enableDecoderPreload || nextSegment is null)
        {
            ResetStandbyPlayer();
            return;
        }

        var playablePath = string.IsNullOrWhiteSpace(resolvedFilePath) ? nextSegment.FilePath : resolvedFilePath;
        if (string.IsNullOrWhiteSpace(playablePath))
        {
            ResetStandbyPlayer();
            return;
        }

        if (MatchesPreloaded(nextSegment, playablePath))
        {
            return;
        }

        _preloadedSegment = nextSegment;
        _preloadedPath = playablePath;
        _preloadedReady = false;

        _standbyPlayer.Stop();
        _standbyPlayer.IsMuted = true;
        _standbyPlayer.Visibility = Visibility.Collapsed;
        _standbyPlayer.Source = new Uri(playablePath, UriKind.Absolute);
        _standbyPlayer.Play();
        _standbyPlayer.Pause();
    }

    public void Clear(int cameraId, string statusResourceKey = "")
    {
        HideLoading();
        CameraId = cameraId;
        CurrentSegment = null;
        _pendingSeekOffset = TimeSpan.Zero;
        _lastOverlaySecondStamp = -1;
        _statusKey = statusResourceKey;
        _statusDetail = null;

        _activePlayer.Stop();
        _activePlayer.Source = null;
        ResetStandbyPlayer();
        RefreshLocalizedText();
    }

    public void Play()
    {
        if (CurrentSegment is null)
        {
            return;
        }

        _activePlayer.SpeedRatio = _speedRatio;
        _activePlayer.Play();
    }

    public void Pause()
    {
        if (CurrentSegment is null)
        {
            return;
        }

        _activePlayer.Pause();
    }

    public void SetSpeedRatio(double speedRatio)
    {
        _speedRatio = speedRatio;
        if (CurrentSegment is not null)
        {
            _activePlayer.SpeedRatio = speedRatio;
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
        _activePlayer.Position = clamped;
        RefreshPlaybackOverlay(forceTimestampOffset: clamped);
    }

    public void RefreshPlaybackOverlay(TimeSpan? forceTimestampOffset = null)
    {
        if (CurrentSegment is null)
        {
            _lastOverlaySecondStamp = -1;
            TimestampBadge.Visibility = Visibility.Collapsed;
            return;
        }

        var pos = forceTimestampOffset ?? _activePlayer.Position;
        if (pos < TimeSpan.Zero)
        {
            pos = TimeSpan.Zero;
        }

        var wallTime = CurrentSegment.StartTime + pos;
        var secondStamp = wallTime.Ticks / TimeSpan.TicksPerSecond;
        if (secondStamp != _lastOverlaySecondStamp)
        {
            _lastOverlaySecondStamp = secondStamp;
            TimestampText.Text = wallTime.ToString("yyyy-MM-dd HH:mm:ss");
        }

        TimestampBadge.Visibility = Visibility.Visible;
    }

    public void SetVideoAdjustments(double brightness, double contrast, double smoothness)
    {
        _brightness = brightness;
        _contrast = contrast;
        _smoothness = smoothness;
        ApplyVideoEffectToActivePlayer();
    }

    private void ApplyVideoEffectToActivePlayer()
    {
        var isDefault = Math.Abs(_brightness) < 0.005 &&
                        Math.Abs(_contrast - 1.0) < 0.005 &&
                        _smoothness < 0.005;

        if (isDefault)
        {
            _activePlayer.Effect = null;
            _standbyPlayer.Effect = null;
            _videoEffect = null;
            return;
        }

        _videoEffect ??= new VideoAdjustmentEffect();
        _videoEffect.Brightness = _brightness;
        _videoEffect.Contrast = _contrast;
        _videoEffect.Smoothness = _smoothness;
        var w = _activePlayer.NaturalVideoWidth > 0 ? _activePlayer.NaturalVideoWidth : 704.0;
        var h = _activePlayer.NaturalVideoHeight > 0 ? _activePlayer.NaturalVideoHeight : 576.0;
        _videoEffect.TexelStep = new Point(1.0 / w, 1.0 / h);

        _standbyPlayer.Effect = null;
        if (!ReferenceEquals(_activePlayer.Effect, _videoEffect))
        {
            _activePlayer.Effect = _videoEffect;
        }
    }

    public void ShowLoading(int cameraId)
    {
        CameraId = cameraId;
        _statusKey = string.Empty;
        _statusDetail = null;
        StatusText.Visibility = Visibility.Collapsed;
        HeaderText.Text = Loc.Instance.Format("CameraItemFormat", cameraId);

        if (LoadingOverlay.Visibility != Visibility.Visible)
        {
            LoadingOverlay.Visibility = Visibility.Visible;
            var anim = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, anim);
        }
    }

    public void HideLoading()
    {
        if (LoadingOverlay.Visibility != Visibility.Collapsed)
        {
            SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }
    }

    public void FailCurrentSegment(ArchiveSegment segment, string statusResourceKey, string? detail = null)
    {
        HideLoading();
        CurrentSegment = segment;
        _lastOverlaySecondStamp = -1;
        _activePlayer.Stop();
        _activePlayer.Source = null;
        ResetStandbyPlayer();
        _statusKey = statusResourceKey;
        _statusDetail = detail;
        RefreshLocalizedText();
        SegmentFailed?.Invoke(this, segment);
    }

    private void ApplyPlayState()
    {
        if (_autoPlay)
        {
            _activePlayer.Play();
        }
        else
        {
            _activePlayer.Play();
            _activePlayer.Pause();
        }
    }

    private bool MatchesPreloaded(ArchiveSegment segment, string playablePath) =>
        _preloadedSegment is not null &&
        _preloadedSegment.StartTime == segment.StartTime &&
        string.Equals(_preloadedSegment.FilePath, segment.FilePath, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(_preloadedPath, playablePath, StringComparison.OrdinalIgnoreCase);

    private void ResetStandbyPlayer()
    {
        ClearPreloadState();
        _standbyPlayer.Stop();
        _standbyPlayer.Source = null;
        _standbyPlayer.Visibility = Visibility.Collapsed;
    }

    private void ClearPreloadState()
    {
        _preloadedSegment = null;
        _preloadedPath = null;
        _preloadedReady = false;
    }

    private void Player_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, _standbyPlayer))
        {
            _preloadedReady = true;
            return;
        }

        if (!ReferenceEquals(sender, _activePlayer))
        {
            return;
        }

        if (_pendingSeekOffset > TimeSpan.Zero)
        {
            if (_activePlayer.NaturalDuration.HasTimeSpan && _pendingSeekOffset >= _activePlayer.NaturalDuration.TimeSpan)
            {
                _pendingSeekOffset = TimeSpan.Zero;
            }
            else
            {
                _activePlayer.Position = _pendingSeekOffset;
            }

            _pendingSeekOffset = TimeSpan.Zero;
        }

        _activePlayer.SpeedRatio = _speedRatio;
        ApplyVideoEffectToActivePlayer();
        RefreshPlaybackOverlay();
    }

    private void Player_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, _activePlayer) && CurrentSegment is not null)
        {
            SegmentEnded?.Invoke(this, CurrentSegment);
        }
    }

    private void Player_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        if (ReferenceEquals(sender, _standbyPlayer))
        {
            ResetStandbyPlayer();
            return;
        }

        if (!ReferenceEquals(sender, _activePlayer))
        {
            return;
        }

        _statusKey = "DecodeErrorFormat";
        _statusDetail = IsGeoVisionCodecRegistered()
            ? e.ErrorException.Message
            : Loc.Instance["CodecMissingError"];
        RefreshLocalizedText();

        if (CurrentSegment is not null)
        {
            SegmentFailed?.Invoke(this, CurrentSegment);
        }
    }

    private static bool IsGeoVisionCodecRegistered()
    {
        try
        {
            using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(
                Microsoft.Win32.RegistryHive.LocalMachine,
                Microsoft.Win32.RegistryView.Registry32);
            using var driversKey = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Drivers32");
            if (driversKey is null)
            {
                return false;
            }

            foreach (var codecName in new[] { "vidc.GMP4", "vidc.G264", "vidc.GEOX" })
            {
                if (driversKey.GetValue(codecName) is string value && !string.IsNullOrWhiteSpace(value))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return true;
        }
    }

    private void RefreshLocalizedText()
    {
        HeaderText.Text = CameraId > 0
            ? Loc.Instance.Format("CameraTileHeaderFormat", CameraId)
            : Loc.Instance["CameraHeaderPlaceholder"];

        if (CurrentSegment is null || !string.IsNullOrWhiteSpace(_statusKey))
        {
            _lastOverlaySecondStamp = -1;
            TimestampBadge.Visibility = Visibility.Collapsed;
        }
        else
        {
            RefreshPlaybackOverlay();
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
