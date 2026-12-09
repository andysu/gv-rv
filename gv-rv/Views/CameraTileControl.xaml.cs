using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Effects;
using GvRv.Imaging;
using GvRv.Localization;

namespace GvRv.Views;

/// <summary>
/// Single camera playback tile. Local and cached files play in A/B MediaElements (zero-copy swap for seamless
/// single-view playback); remote segments that are not cached play while they download through a
/// <see cref="RemotePlaybackSession"/> drawn into <c>FrameImage</c> on every render tick.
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
    private VideoAdjustOptions _adjust = VideoAdjustOptions.Default;
    private readonly VideoFilterWorker _filterWorker;
    private bool _filterWorkerUsed;
    private int _filteredQueued;
    private PlaybackFrame? _lastFrame;
    private byte[]? _bgraBuffer;
    private RemotePlaybackSession? _session;
    private CancellationTokenSource? _sessionCts;
    private RemotePlaybackSession? _preparedSession;
    private ArchiveSegment? _preparedSegment;
    private Task? _preparedOpen;
    private CancellationTokenSource? _preparedCts;
    private int _preparedSlot;
    private TimeSpan? _pendingSessionSeek;
    private readonly List<Task> _sessionDisposals = new();
    private WriteableBitmap? _frameBitmap;
    private bool _renderingHooked;
    private bool _sessionOutcomeRaised;
    private bool _sessionFullyReadRaised;

    public CameraTileControl()
    {
        InitializeComponent();
        _activePlayer = Player;
        _standbyPlayer = PreloadPlayer;
        Loc.Instance.LanguageChanged += (_, _) => RefreshLocalizedText();
        // Picture filters and the moving object search for session frames run outside the UI thread.
        _filterWorker = new VideoFilterWorker(
            () =>
            {
                if (Interlocked.Exchange(ref _filteredQueued, 1) == 0)
                {
                    Dispatcher.BeginInvoke(ShowFilteredFrame, DispatcherPriority.Render);
                }
            },
            ex => AppLog.Warn("tile", "Picture filter failed", ex));
    }

    public int CameraId { get; private set; }

    public ArchiveSegment? CurrentSegment { get; private set; }

    public TimeSpan CurrentMediaPosition => _session?.Position ?? _activePlayer.Position;

    public TimeSpan CurrentMediaDuration =>
        _session is { IsOpen: true } session
            ? session.Duration
            : _session is null && _activePlayer.NaturalDuration.HasTimeSpan
                ? _activePlayer.NaturalDuration.TimeSpan
                : (CurrentSegment?.Duration ?? TimeSpan.Zero);

    /// <summary>True while the tile plays a remote segment through a playback session.</summary>
    public bool IsSessionMode => _session is not null;

    /// <summary>Server connection slot of the current session (see <see cref="RemoteViewLogArchiveSource.CreatePlaybackSession"/>).</summary>
    public int SessionSlot { get; private set; }

    /// <summary>Key frame interval measured by the current session, if any.</summary>
    public int? SessionKeyFrameInterval => _session?.KeyFrameInterval;

    /// <summary>True when the current session has read every frame (its connection is free).</summary>
    public bool IsSessionFullyRead => _session?.IsFullyRead == true;

    public bool HasAnyPreparedSession => _preparedSession is not null;

    /// <summary>Connection slot of the prepared session; meaningful when <see cref="HasAnyPreparedSession"/>.</summary>
    public int PreparedSessionSlot => _preparedSlot;

    public event EventHandler<ArchiveSegment>? SegmentEnded;

    public event EventHandler<ArchiveSegment>? SegmentFailed;

    /// <summary>Raised once per session when every frame of the current segment has been read.</summary>
    public event EventHandler<ArchiveSegment>? SessionFullyRead;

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
        StopSession();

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

    /// <summary>Reason of the last failed segment (shown when the tile stops after failures).</summary>
    public string? LastFailureDetail { get; private set; }

    public void Clear(int cameraId, string statusResourceKey = "", string? statusDetail = null)
    {
        HideLoading();
        CameraId = cameraId;
        CurrentSegment = null;
        _pendingSeekOffset = TimeSpan.Zero;
        _lastOverlaySecondStamp = -1;
        _statusKey = statusResourceKey;
        _statusDetail = statusDetail;
        LastFailureDetail = null;

        StopSession();
        _activePlayer.Stop();
        _activePlayer.Source = null;
        ResetStandbyPlayer();
        RefreshLocalizedText();
    }

    /// <summary>
    /// Plays a remote segment while it downloads. The tile owns <paramref name="session"/> from now on;
    /// <paramref name="pendingOpen"/> is the open already started for a prepared session.
    /// </summary>
    public async Task LoadSessionAsync(
        int cameraId,
        ArchiveSegment segment,
        RemotePlaybackSession session,
        int connectionSlot,
        Task? pendingOpen,
        TimeSpan offset,
        double speedRatio,
        bool autoPlay)
    {
        CameraId = cameraId;
        _speedRatio = speedRatio;
        _autoPlay = autoPlay;
        StopSession();
        _activePlayer.Stop();
        _activePlayer.Source = null;
        _activePlayer.Visibility = Visibility.Collapsed;
        ResetStandbyPlayer();

        if (pendingOpen is null && !session.IsOpen)
        {
            // Not the prepared next segment: do not show the previous picture while this one opens.
            FrameImage.Source = null;
            _frameBitmap = null;
        }

        CurrentSegment = segment;
        _session = session;
        SessionSlot = connectionSlot;
        _pendingSessionSeek = null;
        _sessionOutcomeRaised = false;
        _sessionFullyReadRaised = false;
        _lastOverlaySecondStamp = -1;
        _statusKey = string.Empty;
        _statusDetail = null;
        RefreshLocalizedText();
        FrameImage.Visibility = Visibility.Visible;
        ApplyVideoEffectToActivePlayer();
        ShowLoading(cameraId);
        HookRendering();

        var cts = new CancellationTokenSource();
        _sessionCts = cts;
        try
        {
            if (pendingOpen is not null)
            {
                try
                {
                    await pendingOpen;
                }
                catch
                {
                    // Opened again below.
                }
            }

            var startAt = offset > TimeSpan.Zero ? offset : (TimeSpan?)null;
            if (!session.IsOpen)
            {
                await session.OpenAsync(startAt, cts.Token);
            }
            else if (startAt is { } position)
            {
                await session.SeekAsync(position);
            }

            if (!ReferenceEquals(_session, session))
            {
                return;
            }

            // Seek, speed and play/pause requested while the session was opening.
            if (_pendingSessionSeek is { } pendingSeek)
            {
                _pendingSessionSeek = null;
                await session.SeekAsync(pendingSeek);
                if (!ReferenceEquals(_session, session))
                {
                    return;
                }
            }

            await session.SetSpeedAsync(_speedRatio);
            if (!ReferenceEquals(_session, session))
            {
                return;
            }

            if (_autoPlay)
            {
                session.Play();
            }
            else
            {
                session.Pause();
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Replaced or cleared while opening.
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_session, session))
            {
                FailCurrentSegment(segment, "InvalidAvi", ex.Message);
            }
        }
    }

    /// <summary>Opens (paused) the session of the next segment and keeps it for a gapless switch.</summary>
    public void PrepareNextSession(ArchiveSegment segment, RemotePlaybackSession session, int connectionSlot)
    {
        DiscardPreparedSession();
        var cts = new CancellationTokenSource();
        _preparedCts = cts;
        _preparedSegment = segment;
        _preparedSession = session;
        _preparedSlot = connectionSlot;
        _preparedOpen = session.OpenAsync(null, cts.Token);
        Forget(_preparedOpen);
    }

    /// <summary>
    /// Seeks the current session when it already plays <paramref name="segment"/>, instead of opening a new one.
    /// </summary>
    public bool TrySeekCurrentSession(ArchiveSegment segment, TimeSpan offset, bool autoPlay)
    {
        if (_session is null || !IsSameSegment(CurrentSegment, segment))
        {
            return false;
        }

        _autoPlay = autoPlay;
        SeekWithinCurrent(offset);
        if (_session.IsOpen)
        {
            if (autoPlay)
            {
                _session.Play();
            }
            else
            {
                _session.Pause();
            }
        }

        return true;
    }

    /// <summary>Completes when the sessions this tile has released are disposed (connections back to idle).</summary>
    public Task WhenSessionsDisposedAsync()
    {
        _sessionDisposals.RemoveAll(static t => t.IsCompleted);
        return Task.WhenAll(_sessionDisposals.ToArray());
    }

    public bool HasPreparedSession(ArchiveSegment segment) =>
        _preparedSession is not null && IsSameSegment(_preparedSegment, segment);

    public bool TryTakePreparedSession(
        ArchiveSegment segment,
        [NotNullWhen(true)] out RemotePlaybackSession? session,
        out int connectionSlot,
        out Task? openTask)
    {
        if (_preparedSession is not null && IsSameSegment(_preparedSegment, segment) && _preparedSession.Error is null)
        {
            session = _preparedSession;
            connectionSlot = _preparedSlot;
            openTask = _preparedOpen;
            _preparedCts = null; // not disposed: the session's open may still use its token
            _preparedSession = null;
            _preparedSegment = null;
            _preparedOpen = null;
            return true;
        }

        session = null;
        connectionSlot = 0;
        openTask = null;
        return false;
    }

    public void Play()
    {
        if (CurrentSegment is null)
        {
            return;
        }

        if (_session is not null)
        {
            _autoPlay = true;
            _session.Play();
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

        if (_session is not null)
        {
            _autoPlay = false;
            _session.Pause();
            return;
        }

        _activePlayer.Pause();
    }

    public void SetSpeedRatio(double speedRatio)
    {
        _speedRatio = speedRatio;
        if (_session is { IsOpen: true } session)
        {
            Forget(session.SetSpeedAsync(speedRatio));
        }
        else if (CurrentSegment is not null && _session is null)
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
        if (_session is not null)
        {
            // Another moment: the background of the moving object search is learned again.
            ResetFilter();
            MotionOverlay.Clear();
            if (_session.IsOpen)
            {
                Forget(_session.SeekAsync(clamped));
            }
            else
            {
                _pendingSessionSeek = clamped; // applied when the session has opened
            }
        }
        else
        {
            _activePlayer.Position = clamped;
        }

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

        var pos = forceTimestampOffset ?? CurrentMediaPosition;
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

    /// <summary>
    /// Picture settings. Session frames (segments played while they download) go through the full filter and the
    /// moving object search; MediaElement playback gets brightness, contrast and smoothing through the GPU shader.
    /// </summary>
    public void SetVideoAdjustments(VideoAdjustOptions options)
    {
        _adjust = options;
        ApplyVideoEffectToActivePlayer();
        if (_session is not null && _lastFrame is { } last && _frameBitmap is not null)
        {
            DrawFrame(last, isNewFrame: false);
        }
    }

    private void ApplyVideoEffectToActivePlayer()
    {
        // Session frames are adjusted on the CPU (FramePixels / VideoFilterWorker), so the shader is only for MediaElement.
        FrameImage.Effect = null;
        var isDefault = _session is not null ||
                        !_adjust.Enabled ||
                        (Math.Abs(_adjust.Brightness) < 0.005 &&
                         Math.Abs(_adjust.Contrast - 1.0) < 0.005 &&
                         _adjust.Smoothness < 0.005);

        if (isDefault)
        {
            _activePlayer.Effect = null;
            _standbyPlayer.Effect = null;
            FrameImage.Effect = null;
            _videoEffect = null;
            return;
        }

        _videoEffect ??= new VideoAdjustmentEffect();
        _videoEffect.Brightness = _adjust.Brightness;
        _videoEffect.Contrast = _adjust.Contrast;
        _videoEffect.Smoothness = _adjust.Smoothness;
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
        StopSession();
        CurrentSegment = segment;
        _lastOverlaySecondStamp = -1;
        _activePlayer.Stop();
        _activePlayer.Source = null;
        ResetStandbyPlayer();
        _statusKey = statusResourceKey;
        _statusDetail = detail;
        LastFailureDetail = detail;
        AppLog.Warn("tile", $"Cam {segment.CameraId} {segment.StartTime:yyyy-MM-dd HH:mm:ss}: {statusResourceKey} {detail}");
        RefreshLocalizedText();
        SegmentFailed?.Invoke(this, segment);
    }

    private void HookRendering()
    {
        if (!_renderingHooked)
        {
            CompositionTarget.Rendering += OnRendering;
            _renderingHooked = true;
        }
    }

    private void UnhookRendering()
    {
        if (_renderingHooked)
        {
            CompositionTarget.Rendering -= OnRendering;
            _renderingHooked = false;
        }
    }

    /// <summary>Render tick in session mode: draws the due frame and turns session states into tile events.</summary>
    private void OnRendering(object? sender, EventArgs e)
    {
        var session = _session;
        if (session is null)
        {
            return;
        }

        var frame = session.Tick();
        if (frame is not null)
        {
            DrawFrame(frame);
        }

        var state = session.State;
        if (state is PlaybackState.Opening or PlaybackState.Buffering)
        {
            if (LoadingOverlay.Visibility != Visibility.Visible)
            {
                ShowLoading(CameraId);
            }
        }
        else
        {
            HideLoading();
        }

        var segment = CurrentSegment;
        if (segment is null || _sessionOutcomeRaised)
        {
            return;
        }

        if (state == PlaybackState.Failed)
        {
            _sessionOutcomeRaised = true;
            FailCurrentSegment(segment, "InvalidAvi", session.Error?.Message);
            return;
        }

        if (state == PlaybackState.Ended)
        {
            _sessionOutcomeRaised = true;
            SegmentEnded?.Invoke(this, segment);
            return;
        }

        if (!_sessionFullyReadRaised && session.IsFullyRead)
        {
            _sessionFullyReadRaised = true;
            SessionFullyRead?.Invoke(this, segment);
        }
    }

    private void DrawFrame(PlaybackFrame frame, bool isNewFrame = true)
    {
        _lastFrame = frame;

        // Deinterlacing, noise reduction, local contrast, sharpening and the moving object search run outside the UI
        // thread. At 4x and 8x only key frames are shown, too far apart for the search.
        var adjust = _adjust with { MotionObjects = _adjust.MotionObjects && _speedRatio <= 2.0 };
        if (VideoFilterWorker.IsNeeded(adjust))
        {
            EnsureFrameBitmap(frame.Width, frame.Height, PixelFormats.Bgr32);
            _filterWorkerUsed = true;
            _filterWorker.Submit(frame.Pixels, frame.Stride, frame.Width, frame.Height, adjust, isNewFrame);
            return;
        }

        ResetFilter();
        MotionOverlay.Clear();
        if (adjust.IsIdentity)
        {
            // No adjustment: the decoded frame is written as it is, without a pass over the pixels on the UI thread.
            EnsureFrameBitmap(frame.Width, frame.Height, PixelFormats.Bgr24);
            _frameBitmap!.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.Pixels, frame.Stride, 0);
            return;
        }

        EnsureFrameBitmap(frame.Width, frame.Height, PixelFormats.Bgr32);
        var size = frame.Width * frame.Height * 4;
        if (_bgraBuffer is null || _bgraBuffer.Length != size)
        {
            _bgraBuffer = new byte[size];
        }

        FramePixels.Bgr24ToBgra(frame.Pixels, frame.Stride, _bgraBuffer, frame.Width * 4, frame.Width, frame.Height, adjust);
        _frameBitmap!.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), _bgraBuffer, frame.Width * 4, 0);
    }

    private void ShowFilteredFrame()
    {
        Interlocked.Exchange(ref _filteredQueued, 0);
        if (_session is null || !_filterWorkerUsed || !_filterWorker.TryTakeResult(out var pixels, out var width, out var height, out var boxes))
        {
            return;
        }

        EnsureFrameBitmap(width, height, PixelFormats.Bgr32);
        MotionOverlay.SetBoxes(boxes, width, height);
        if (MemoryMarshal.TryGetArray(pixels, out var segment) && segment.Array is not null)
        {
            _frameBitmap!.WritePixels(new Int32Rect(0, 0, width, height), segment.Array, width * 4, segment.Offset);
        }
        else
        {
            _frameBitmap!.WritePixels(new Int32Rect(0, 0, width, height), pixels.ToArray(), width * 4, 0);
        }
    }

    /// <summary>Bgr24 for frames shown as decoded; Bgr32 for BGRA from FramePixels and the filter (no transparency).</summary>
    private void EnsureFrameBitmap(int width, int height, PixelFormat format)
    {
        if (_frameBitmap is null || _frameBitmap.PixelWidth != width || _frameBitmap.PixelHeight != height ||
            _frameBitmap.Format != format)
        {
            _frameBitmap = new WriteableBitmap(width, height, 96, 96, format, null);
            FrameImage.Source = _frameBitmap;
        }
    }

    private void ResetFilter()
    {
        if (_filterWorkerUsed)
        {
            _filterWorkerUsed = false;
            _filterWorker.Reset();
        }
    }

    /// <summary>Leaves session mode; the session (and the prepared one) are disposed in the background.</summary>
    private void StopSession()
    {
        _sessionCts?.Cancel();
        _sessionCts?.Dispose();
        _sessionCts = null;
        UnhookRendering();
        ResetFilter();
        MotionOverlay.Clear();
        _lastFrame = null;
        FrameImage.Visibility = Visibility.Collapsed;
        var session = _session;
        _session = null;
        if (session is not null)
        {
            DisposeInBackground(session);
        }

        DiscardPreparedSession();
    }

    private void DiscardPreparedSession()
    {
        var prepared = _preparedSession;
        _preparedCts?.Cancel();
        _preparedCts = null;
        _preparedSession = null;
        _preparedSegment = null;
        _preparedOpen = null;
        if (prepared is not null)
        {
            DisposeInBackground(prepared);
        }
    }

    private static bool IsSameSegment(ArchiveSegment? a, ArchiveSegment b) =>
        a is not null && a.CameraId == b.CameraId && a.StartTime == b.StartTime;

    private void DisposeInBackground(RemotePlaybackSession session)
    {
        _sessionDisposals.RemoveAll(static t => t.IsCompleted);
        _sessionDisposals.Add(Task.Run(async () =>
        {
            try
            {
                await session.DisposeAsync();
            }
            catch
            {
                // Best effort.
            }
        }));
    }

    private static void Forget(Task task) =>
        _ = task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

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
        LastFailureDetail = _statusDetail;
        AppLog.Warn("tile", $"Cam {CurrentSegment?.CameraId} {CurrentSegment?.StartTime:yyyy-MM-dd HH:mm:ss}: MediaElement failed: {e.ErrorException.Message}");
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
            // Messages without a {0} placeholder show the detail on the next line.
            var message = Loc.Instance[_statusKey];
            StatusText.Text = string.IsNullOrWhiteSpace(_statusDetail)
                ? message
                : message.Contains("{0}", StringComparison.Ordinal)
                    ? Loc.Instance.Format(_statusKey, _statusDetail)
                    : message + Environment.NewLine + _statusDetail;
            StatusText.Visibility = Visibility.Visible;
        }
    }
}
