using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Imaging;
using GvRv.UI;

namespace GvRv.Avalonia.Views;

/// <summary>
/// One camera of the archive grid. Plays a segment through a <see cref="RemotePlaybackSession"/> (local file or
/// server, the same pipeline) and shows camera number, resolution and the time of the shown frame.
/// </summary>
public partial class ArchiveTile : UserControl
{
    private readonly DispatcherTimer _renderTimer;
    private WriteableBitmap? _bitmap;
    private RemotePlaybackSession? _session;
    private int _loadGeneration;
    private string? _messageKey;
    private string? _messageDetail;
    private DateTime? _frameTime;
    // Time of the picture now in the bitmap: with the picture filter it comes later than the frame (item 105).
    private DateTime? _pictureTime;
    private DateTime? _pendingPictureTime;
    private bool _endReported;
    private bool _fullyReadReported;
    private RemotePlaybackSession? _prepared;
    private ArchiveSegment? _preparedSegment;
    private int _preparedSlot = -1;
    private Task? _preparedOpen;
    private double _preparedSpeed = 1.0;
    private CancellationTokenSource? _preparedCts;
    private bool _narrow;
    private VideoAdjustOptions _adjust = VideoAdjustOptions.Default;
    private PlaybackFrame? _lastFrame;
    private readonly VideoFilterWorker _filterWorker;
    private bool _filterWorkerUsed;
    private int _filteredQueued;
    private readonly MotionBoxOverlay _motionOverlay = new();
    private PlaybackMotionRecorder? _motionRecorder;
    private double _speed = 1.0;

    public ArchiveTile()
    {
        InitializeComponent();
        var videoGrid = (Panel)VideoImage.Parent!;
        videoGrid.Children.Insert(videoGrid.Children.IndexOf(VideoImage) + 1, _motionOverlay);
        _renderTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) => Render());
        _filterWorker = new VideoFilterWorker(
            () =>
            {
                if (Interlocked.Exchange(ref _filteredQueued, 1) == 0)
                {
                    Dispatcher.UIThread.Post(ShowFilteredFrame, DispatcherPriority.Render);
                }
            },
            ex => AppLog.Warn("tile", "Picture filter failed", ex));
        SizeChanged += (_, e) =>
        {
            _narrow = e.NewSize.Width < 260;
            UpdateTimeText();
        };
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                TileSelected?.Invoke(this, EventArgs.Empty);
            }
        };
        ApplyTexts();
    }

    /// <summary>The segment ended; the window opens the next one.</summary>
    public event EventHandler<ArchiveSegment>? SegmentEnded;

    /// <summary>The segment could not be opened or played.</summary>
    public event EventHandler<ArchiveSegment>? SegmentFailed;

    public event EventHandler? TileSelected;

    /// <summary>
    /// Motion of a server recording found from its shown frames; raised when the recording ends or is left.
    /// </summary>
    public event EventHandler<PlaybackMotionRecorder>? MotionRecorded;

    /// <summary>Raised once per session when every frame of the current recording has been read from the server.</summary>
    public event EventHandler<ArchiveSegment>? SessionFullyRead;

    /// <summary>The current recording has been read to the end (its connection is free for the next one).</summary>
    public bool IsFullyRead => _session?.IsFullyRead == true;

    public int? CameraId { get; private set; }

    public ArchiveSegment? Segment { get; private set; }

    /// <summary>Connection slot of the current server session (a new session takes the other one of the pair).</summary>
    public int SessionSlot { get; private set; } = -1;

    public bool HasSession => _session is not null;

    public bool IsOpen => _session?.IsOpen == true;

    public PlaybackState? State => _session?.State;

    /// <summary>Position in the current segment.</summary>
    public TimeSpan? Position => _session is { IsOpen: true } s ? s.Position : null;

    public TimeSpan? Duration => _session is { IsOpen: true } s ? s.Duration : null;

    /// <summary>Key frame interval measured in the current segment (a hint for the next session of the camera).</summary>
    public int? SessionKeyFrameInterval => _session?.KeyFrameInterval;

    /// <summary>Wall-clock time of the shown frame (from the recording's frame times when the file has them).</summary>
    public DateTime? WallClock => _session is { IsOpen: true } ? _frameTime : null;

    /// <summary>Time of the frame whose picture is shown now (it stays after a failure); null before a picture.</summary>
    public DateTime? PictureTime => _pictureTime;

    /// <summary>Shows the camera without playback (no recording at the selected time, or nothing selected yet).</summary>
    public void Assign(int? cameraId, string? messageKey = null)
    {
        StopSession();
        CameraId = cameraId;
        Segment = null;
        _frameTime = null;
        ShowMessage(messageKey);
        ClearPicture();
        ApplyTexts();
    }

    /// <summary>Plays <paramref name="segment"/> from <paramref name="offset"/> in a new session (the old one is closed).</summary>
    /// <summary>
    /// Plays <paramref name="session"/>; the tile owns it from now on. <paramref name="preparedOpen"/> is the open already
    /// started by <see cref="PrepareNext"/>: the previous picture stays until the first frame, which is then due at once.
    /// </summary>
    public async Task LoadAsync(
        int cameraId,
        ArchiveSegment segment,
        RemotePlaybackSession session,
        int slot,
        TimeSpan offset,
        bool autoPlay,
        Task? preparedOpen = null,
        double speed = 1.0)
    {
        StopSession(keepPrepared: preparedOpen is not null);
        var generation = ++_loadGeneration;
        CameraId = cameraId;
        Segment = segment;
        // Server recordings are not files to search: their motion is taken from the frames shown here.
        _motionRecorder = segment.IsRemote ? new PlaybackMotionRecorder(segment) : null;
        SessionSlot = slot;
        _session = session;
        _endReported = false;
        _fullyReadReported = false;
        if (!session.IsOpen)
        {
            ShowMessage("LoadingSegment");
        }

        ApplyTexts();
        try
        {
            if (preparedOpen is not null)
            {
                try
                {
                    await preparedOpen;
                }
                catch (Exception) when (generation == _loadGeneration)
                {
                    // Opened again below.
                }
            }

            if (!session.IsOpen && generation == _loadGeneration)
            {
                await session.OpenAsync(offset > TimeSpan.Zero ? offset : null);
            }

            if (generation != _loadGeneration)
            {
                return;
            }

            if (preparedOpen is not null)
            {
                // Prepared from the start at the speed of that moment: move to the requested place and speed.
                if (offset > TimeSpan.Zero)
                {
                    await session.SeekAsync(offset);
                }

                await session.SetSpeedAsync(speed);
                if (generation != _loadGeneration)
                {
                    return;
                }
            }

            if (autoPlay)
            {
                session.Play();
            }

            ResolutionText.Text = session.Width > 0 ? Osd.Resolution(session.Width, session.Height) : string.Empty;
            _renderTimer.Start();
        }
        catch (Exception ex) when (generation == _loadGeneration)
        {
            AppLog.Warn("tile", $"Open failed: cam {segment.CameraId} {segment.StartTime:yyyy-MM-dd HH:mm:ss}", ex);
            Fail(ex.Message);
        }
        catch
        {
            // A newer load replaced this one.
        }
    }

    /// <summary>Moves inside the current segment; false when the tile does not play it.</summary>
    public bool TrySeek(ArchiveSegment segment, TimeSpan offset)
    {
        if (_session is not { IsOpen: true } session || Segment != segment)
        {
            return false;
        }

        _endReported = false;
        _motionRecorder?.Interrupt();
        // Another moment: the background of the moving-object search is learned again.
        _filterWorker.Reset();
        _motionOverlay.Clear();
        _ = session.SeekAsync(offset);
        return true;
    }

    public void Play() => _session?.Play();

    public void Pause() => _session?.Pause();

    public Task SetSpeedAsync(double speed)
    {
        _speed = speed;
        if (_prepared is not null && IsKeyFramesOnly(speed) != IsKeyFramesOnly(_preparedSpeed))
        {
            // Switching to or from key frames only restarts reading and drops what was prepared: prepare it again.
            DiscardPrepared();
            _fullyReadReported = false;
        }

        return _session?.SetSpeedAsync(speed) ?? Task.CompletedTask;
    }

    private static bool IsKeyFramesOnly(double speed) => speed >= new RemotePlaybackOptions().KeyFramesOnlyFromSpeed;

    /// <summary>
    /// Opens (paused) the session of the next recording on the tile's other connection, so it follows the current one
    /// without a pause. Replaces a previously prepared one.
    /// </summary>
    public void PrepareNext(ArchiveSegment segment, RemotePlaybackSession session, int slot, double speed)
    {
        DiscardPrepared();
        _preparedSpeed = speed;
        var cts = new CancellationTokenSource();
        _preparedCts = cts;
        _prepared = session;
        _preparedSegment = segment;
        _preparedSlot = slot;
        _preparedOpen = session.OpenAsync(null, cts.Token);
        _preparedOpen.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>Connection slot of the prepared session, if there is one.</summary>
    public int? PreparedSlot => _prepared is null ? null : _preparedSlot;

    public bool HasPrepared(ArchiveSegment segment) => _prepared is not null && SameSegment(_preparedSegment, segment);

    /// <summary>Hands over the prepared session of <paramref name="segment"/>; the caller passes it to <see cref="LoadAsync"/>.</summary>
    public bool TryTakePrepared(ArchiveSegment segment, out RemotePlaybackSession session, out int slot, out Task openTask)
    {
        if (_prepared is { Error: null } prepared && SameSegment(_preparedSegment, segment) && _preparedOpen is { } open)
        {
            session = prepared;
            slot = _preparedSlot;
            openTask = open;
            _prepared = null;
            _preparedSegment = null;
            _preparedSlot = -1;
            _preparedOpen = null;
            _preparedCts?.Dispose();
            _preparedCts = null;
            return true;
        }

        session = null!;
        slot = -1;
        openTask = Task.CompletedTask;
        return false;
    }

    private void DiscardPrepared()
    {
        var prepared = _prepared;
        _preparedCts?.Cancel();
        _preparedCts?.Dispose();
        _preparedCts = null;
        _prepared = null;
        _preparedSegment = null;
        _preparedSlot = -1;
        _preparedOpen = null;
        if (prepared is not null)
        {
            _ = prepared.DisposeAsync().AsTask();
        }
    }

    private static bool SameSegment(ArchiveSegment? a, ArchiveSegment b) =>
        a is not null && a.CameraId == b.CameraId && a.StartTime == b.StartTime;

    /// <summary>Closes the session and keeps the camera number.</summary>
    public void Stop() => Assign(CameraId);

    public void ShowMessage(string? key, string? detail = null)
    {
        _messageKey = key;
        _messageDetail = detail;
        MessageText.Text = key is null ? string.Empty
            : detail is null ? Loc.Instance[key]
            : $"{Loc.Instance[key]}\n{detail}";
        MessageText.IsVisible = key is not null;
    }

    public void ApplyTexts()
    {
        TopBar.IsVisible = CameraId is not null;
        BottomBar.IsVisible = _frameTime is not null;
        CameraNumberText.Text = CameraId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        ToolTip.SetTip(CameraNumberText, CameraId is { } id ? Loc.Instance.Format("CameraItemFormat", id) : null);
        ShowMessage(_messageKey, _messageDetail);
        UpdateTimeText();
    }

    private void Render()
    {
        if (_session is not { } session)
        {
            _renderTimer.Stop();
            return;
        }

        var frame = session.Tick();
        if (frame is not null)
        {
            Blit(frame);
            _motionRecorder?.AddFrame(frame.IsKeyFrame, frame.MediaTime, frame.Pixels, frame.Width, frame.Height, frame.Stride);
            if (Segment is { } segment)
            {
                _frameTime = segment.StartTime + frame.MediaTime;
                UpdateTimeText();
                BottomBar.IsVisible = true;
            }

            if (_messageKey == "LoadingSegment")
            {
                ShowMessage(null);
            }
        }

        if (!_fullyReadReported && session.IsFullyRead && Segment is { } read)
        {
            _fullyReadReported = true;
            SessionFullyRead?.Invoke(this, read);
        }

        switch (session.State)
        {
            case PlaybackState.Ended when !_endReported && Segment is { } ended:
                _endReported = true;
                _motionRecorder?.MarkEnded();
                FinishMotion();
                SegmentEnded?.Invoke(this, ended);
                break;
            case PlaybackState.Failed when Segment is { } failed:
                AppLog.Warn("tile", $"Playback failed: cam {failed.CameraId} {failed.StartTime:yyyy-MM-dd HH:mm:ss}", session.Error);
                Fail(session.Error?.Message);
                break;
        }
    }

    private void Fail(string? detail)
    {
        var segment = Segment;
        StopSession();
        ShowMessage("InvalidAvi", detail);
        if (segment is not null)
        {
            SegmentFailed?.Invoke(this, segment);
        }
    }

    /// <summary>
    /// The shown frame as PNG, as on screen: with the picture filter and the boxes of moving objects, at the frame's
    /// own size; null before the first frame.
    /// </summary>
    public byte[]? EncodeShownFrame()
    {
        if (_bitmap is null || _pictureTime is null)
        {
            return null;
        }

        var size = _bitmap.PixelSize;
        using var target = new RenderTargetBitmap(size, new Vector(96, 96));
        using (var context = target.CreateDrawingContext())
        {
            var bounds = new Rect(0, 0, size.Width, size.Height);
            context.DrawImage(_bitmap, bounds);
            MotionBoxOverlay.Draw(context, MotionBoxOverlay.Layout(_motionOverlay.Boxes, _motionOverlay.FrameWidth, _motionOverlay.FrameHeight, bounds.Size));
        }

        using var stream = new MemoryStream();
        target.Save(stream, PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }

    public void SetVideoAdjustments(VideoAdjustOptions options)
    {
        _adjust = options;
        if (_lastFrame is { } last && _bitmap is not null)
        {
            Blit(last, isNewFrame: false);
        }
    }

    private void Blit(PlaybackFrame frame, bool isNewFrame = true)
    {
        _lastFrame = frame;
        EnsureBitmap(frame.Width, frame.Height);
        // A redraw of the same frame (new filter settings) keeps its time: the segment may have changed since.
        var time = !isNewFrame ? _pictureTime ?? _pendingPictureTime
            : Segment is { } segment ? segment.StartTime + frame.MediaTime : (DateTime?)null;

        // Deinterlacing, noise reduction, local contrast, sharpening and the moving-object search run outside the UI
        // thread. At 4x and 8x only key frames are shown, too far apart for the search.
        var adjust = _adjust with { MotionObjects = _adjust.MotionObjects && _speed <= 2.0 };
        if (VideoFilterWorker.IsNeeded(adjust))
        {
            _filterWorkerUsed = true;
            _pendingPictureTime = time;
            _filterWorker.Submit(frame.Pixels, frame.Stride, frame.Width, frame.Height, adjust, isNewFrame);
            return;
        }

        ResetFilter();
        _motionOverlay.Clear();
        using (var buffer = _bitmap!.Lock())
        {
            unsafe
            {
                var target = new Span<byte>((void*)buffer.Address, buffer.RowBytes * frame.Height);
                FramePixels.Bgr24ToBgra(frame.Pixels, frame.Stride, target, buffer.RowBytes, frame.Width, frame.Height, _adjust);
            }
        }

        _pictureTime = time;

        VideoImage.InvalidateVisual();
    }

    private void ShowFilteredFrame()
    {
        Interlocked.Exchange(ref _filteredQueued, 0);
        if (!_filterWorkerUsed || !_filterWorker.TryTakeResult(out var pixels, out var width, out var height, out var boxes))
        {
            return;
        }

        EnsureBitmap(width, height);
        _motionOverlay.SetBoxes(boxes, width, height);
        using (var buffer = _bitmap!.Lock())
        {
            unsafe
            {
                var target = new Span<byte>((void*)buffer.Address, buffer.RowBytes * height);
                for (var y = 0; y < height; y++)
                {
                    pixels.Span.Slice(y * width * 4, width * 4).CopyTo(target.Slice(y * buffer.RowBytes, width * 4));
                }
            }
        }

        _pictureTime = _pendingPictureTime;

        VideoImage.InvalidateVisual();
    }

    private void EnsureBitmap(int width, int height)
    {
        if (_bitmap is null || _bitmap.PixelSize.Width != width || _bitmap.PixelSize.Height != height)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            _pictureTime = null; // a new bitmap is black until a picture is written
            VideoImage.Source = _bitmap;
            ResolutionText.Text = Osd.Resolution(width, height);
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

    private void UpdateTimeText() =>
        TimestampText.Text = _frameTime is { } time ? Osd.Timestamp(time, _narrow) : string.Empty;

    /// <summary>Reports the motion seen in the recording that ends or is left.</summary>
    private void FinishMotion()
    {
        var recorder = _motionRecorder;
        _motionRecorder = null;
        if (recorder is { SampledFrames: > 1 })
        {
            MotionRecorded?.Invoke(this, recorder);
        }
    }

    private void StopSession(bool keepPrepared = false)
    {
        FinishMotion();
        if (!keepPrepared)
        {
            DiscardPrepared();
        }

        _filterWorker.Reset();
        _loadGeneration++;
        _renderTimer.Stop();
        var session = _session;
        _session = null;
        SessionSlot = -1;
        if (session is not null)
        {
            _ = session.DisposeAsync().AsTask();
        }
    }

    private void ClearPicture()
    {
        _filterWorker.Reset();
        _motionOverlay.Clear();
        _lastFrame = null;
        _pictureTime = null;
        _pendingPictureTime = null;
        VideoImage.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
        ResolutionText.Text = string.Empty;
        BottomBar.IsVisible = false;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopSession();
    }
}
