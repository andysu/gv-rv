using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Imaging;
using GvRv.Media.FFmpeg;
using GvRv.UI;

namespace GvLive.Avalonia.Views;

/// <summary>One live camera: stream, FFmpeg decoding and OSD, as the WPF <c>LiveTileControl</c>.</summary>
public partial class LiveTile : UserControl
{
    private readonly object _frameLock = new();
    private CancellationTokenSource? _streamCts;
    private WriteableBitmap? _bitmap;
    private byte[]? _latestBgr24;
    private int _latestWidth;
    private int _latestHeight;
    private int _latestStride;
    private DateTime _latestTimestamp;
    private int _renderQueued;
    private string _statusKey = "StatusStopped";
    private string? _statusDetail;
    private bool _narrow;
    private RemoteLiveConnectionOptions? _options;
    private RemoteLiveStreamProfile _profile = RemoteLiveStreamProfile.Stream2;
    private readonly MotionHold _motion = new();
    private readonly DispatcherTimer _motionTimer = new();
    private VideoAdjustOptions _adjust = VideoAdjustOptions.Default;
    private readonly VideoFilterWorker _filterWorker;
    private bool _filterWorkerUsed;
    private readonly MotionBoxOverlay _motionOverlay = new();
    private int _filteredQueued;

    public LiveTile()
    {
        InitializeComponent();
        var videoGrid = (Panel)VideoImage.Parent!;
        videoGrid.Children.Insert(videoGrid.Children.IndexOf(VideoImage) + 1, _motionOverlay);
        _filterWorker = new VideoFilterWorker(
            () =>
            {
                if (Interlocked.Exchange(ref _filteredQueued, 1) == 0)
                {
                    Dispatcher.UIThread.Post(ShowFilteredFrame, DispatcherPriority.Render);
                }
            },
            ex => AppLog.Warn("tile", "Picture filter failed", ex));
        DoubleTapped += (_, _) => TileDoubleClicked?.Invoke(this, EventArgs.Empty);
        PointerPressed += (_, _) => TileSelected?.Invoke(this, EventArgs.Empty);
        // The close button shows only under the pointer, so the grid stays free of controls.
        PointerEntered += (_, _) => UpdateTileButtons(hovered: true);
        PointerExited += (_, _) => UpdateTileButtons(hovered: false);
        CloseTileButton.Content = Icons.Close;
        _motionTimer.Tick += (_, _) => ShowMotion(_motion.IsOn(DateTime.UtcNow));
        // Narrow tiles keep the camera name; size and FPS give way first.
        SizeChanged += (_, e) =>
        {
            _narrow = e.NewSize.Width < 260;
        };
        ApplyTexts();
    }

    public event EventHandler? TileDoubleClicked;

    public event EventHandler? TileSelected;

    public RemoteLiveCamera? AssignedCamera { get; private set; }

    public bool IsStreaming => _streamCts is { IsCancellationRequested: false };

    public void ApplyTexts()
    {
        StatusText.Text = _statusDetail is null ? Loc.Instance[_statusKey] : $"{Loc.Instance[_statusKey]}: {_statusDetail}";
        // A playing tile shows no status word; connecting, stopped and errors stay visible.
        StatusText.IsVisible = _statusKey != "StatusStreaming" || _statusDetail is not null;
        // The icon-only close button needs a name for screen readers and a tooltip.
        var stop = Loc.Instance["BtnStopLive"];
        AutomationProperties.SetName(CloseTileButton, stop);
        ToolTip.SetTip(CloseTileButton, stop);
        var hi = _profile == RemoteLiveStreamProfile.Stream1;
        QualityButton.Content = hi ? "HI" : "LOW";
        QualityButton.Classes.Set("hi", hi);
        AutomationProperties.SetItemStatus(this, MotionFrame.IsVisible ? Loc.Instance["TileMotion"] : string.Empty);
        var quality = Loc.Instance[hi ? "TileQualityHiToolTip" : "TileQualityLowToolTip"];
        AutomationProperties.SetName(QualityButton, quality);
        ToolTip.SetTip(QualityButton, quality);
    }

    /// <summary>HI (the largest picture of the camera) or LOW (320x240); a newly shown camera starts LOW.</summary>
    public RemoteLiveStreamProfile Profile => _profile;

    /// <summary>Shows <paramref name="camera"/>; the same camera keeps its HI / LOW choice, another one starts LOW.</summary>
    public void StartStream(RemoteLiveConnectionOptions options, RemoteLiveCamera camera)
    {
        if (AssignedCamera?.Index != camera.Index)
        {
            _profile = RemoteLiveStreamProfile.Stream2;
        }

        StopStream(clearCamera: false);
        AssignedCamera = camera;
        _options = options;
        var profile = _profile;
        CameraNameText.Text = Osd.CameraNumber(camera.Index);
        ToolTip.SetTip(CameraNameText, camera.DisplayName);
        TimestampText.Text = string.Empty;
        ResolutionText.Text = string.Empty;
        UpdateTileButtons(IsPointerOver);
        SetStatus("StatusConnecting");

        var cts = new CancellationTokenSource();
        _streamCts = cts;
        _ = Task.Run(() => RunStreamLoopAsync(options, camera, profile, cts.Token), cts.Token);
    }

    public void StopStream(bool clearCamera = true)
    {
        var cts = Interlocked.Exchange(ref _streamCts, null);
        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }

        _filterWorker.Reset();
        _motionOverlay.Clear();
        _motion.Reset();
        ShowMotion(false);

        if (clearCamera)
        {
            AssignedCamera = null;
            CameraNameText.Text = string.Empty;
            ToolTip.SetTip(CameraNameText, null);
            VideoImage.Source = null;
            _bitmap?.Dispose();
            _bitmap = null;
            _profile = RemoteLiveStreamProfile.Stream2;
            UpdateTileButtons(hovered: false);
            TimestampText.Text = string.Empty;
            ResolutionText.Text = string.Empty;
        }

        SetStatus("StatusStopped");
    }

    private async Task RunStreamLoopAsync(
        RemoteLiveConnectionOptions options,
        RemoteLiveCamera camera,
        RemoteLiveStreamProfile profile,
        CancellationToken ct)
    {
        FfmpegFrameDecoder? decoder = null;
        byte[]? decodeBuffer = null;
        try
        {
            await new RemoteLiveClient().StreamCameraAsync(
                options,
                camera.Index,
                onStreamHeader: bmi =>
                {
                    decoder?.Dispose();
                    decoder = FfmpegFrameDecoder.TryCreate(bmi, out var error);
                    if (decoder is null)
                    {
                        PostStatus("StatusCodecError", error, ct);
                        throw new InvalidOperationException(error);
                    }

                    decodeBuffer = new byte[decoder.OutputSize];
                    PostStatus("StatusStreaming", null, ct);
                    return ValueTask.CompletedTask;
                },
                onFrame: frame =>
                {
                    if (decoder is null || decodeBuffer is null || !decoder.TryDecode(frame.Payload, decodeBuffer))
                    {
                        return ValueTask.CompletedTask;
                    }

                    lock (_frameLock)
                    {
                        if (_latestBgr24 is null || _latestBgr24.Length != decodeBuffer.Length)
                        {
                            _latestBgr24 = new byte[decodeBuffer.Length];
                        }

                        Buffer.BlockCopy(decodeBuffer, 0, _latestBgr24, 0, decodeBuffer.Length);
                        _latestWidth = decoder.Width;
                        _latestHeight = decoder.Height;
                        _latestStride = decoder.OutputStride;
                        _latestTimestamp = frame.Timestamp;
                    }

                    if (Interlocked.Exchange(ref _renderQueued, 1) == 0)
                    {
                        Dispatcher.UIThread.Post(RenderLatestFrame, DispatcherPriority.Render);
                    }

                    return ValueTask.CompletedTask;
                },
                ct,
                profile,
                onMotionMask: mask => Dispatcher.UIThread.Post(() =>
                {
                    if (!ct.IsCancellationRequested)
                    {
                        ShowMotion(_motion.Update(RemoteLiveStatusReader.HasMotion(mask, camera.Index), DateTime.UtcNow));
                    }
                })).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            PostStatus("StatusStreamError", ex.Message, ct);
        }
        catch (Exception)
        {
        }
        finally
        {
            decoder?.Dispose();
        }
    }

    public void SetVideoAdjustments(VideoAdjustOptions options)
    {
        _adjust = options;
        if (_latestBgr24 is not null && _bitmap is not null)
        {
            RenderLatestFrame(isNewFrame: false);
        }
    }

    private void RenderLatestFrame() => RenderLatestFrame(isNewFrame: true);

    private void RenderLatestFrame(bool isNewFrame)
    {
        Interlocked.Exchange(ref _renderQueued, 0);
        if (!IsStreaming)
        {
            return;
        }

        DateTime timestamp;
        int width;
        int height;
        lock (_frameLock)
        {
            if (_latestBgr24 is null || _latestWidth <= 0 || _latestHeight <= 0)
            {
                return;
            }

            width = _latestWidth;
            height = _latestHeight;
            timestamp = _latestTimestamp;
            EnsureBitmap(width, height);

            // Deinterlacing, noise reduction, local contrast, sharpening and the moving-object search run outside the
            // UI thread.
            if (VideoFilterWorker.IsNeeded(_adjust))
            {
                _filterWorkerUsed = true;
                _filterWorker.Submit(_latestBgr24, _latestStride, width, height, _adjust, isNewFrame);
            }
            else
            {
                ResetFilter();
                _motionOverlay.Clear();
                using var buffer = _bitmap!.Lock();
                unsafe
                {
                    var target = new Span<byte>((void*)buffer.Address, buffer.RowBytes * height);
                    FramePixels.Bgr24ToBgra(_latestBgr24, _latestStride, target, buffer.RowBytes, width, height, _adjust);
                }
            }
        }

        if (!_filterWorkerUsed)
        {
            VideoImage.InvalidateVisual();
        }

        TimestampText.Text = Osd.Timestamp(timestamp, _narrow);
        ResolutionText.Text = Osd.Resolution(width, height);
    }

    private void ShowFilteredFrame()
    {
        Interlocked.Exchange(ref _filteredQueued, 0);
        if (!IsStreaming || !_filterWorkerUsed || !_filterWorker.TryTakeResult(out var pixels, out var width, out var height, out var boxes))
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

        VideoImage.InvalidateVisual();
    }

    private void EnsureBitmap(int width, int height)
    {
        if (_bitmap is null || _bitmap.PixelSize.Width != width || _bitmap.PixelSize.Height != height)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            VideoImage.Source = _bitmap;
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

    // A stream that was stopped or replaced must not overwrite the status of the next one.
    private void PostStatus(string key, string? detail, CancellationToken ct) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!ct.IsCancellationRequested)
            {
                SetStatus(key, detail);
            }
        });

    private void SetStatus(string key, string? detail = null)
    {
        _statusKey = key;
        _statusDetail = detail;
        ApplyTexts();
    }

    /// <summary>Shows or hides the motion frame and wakes up when a held frame has to go off.</summary>
    private void ShowMotion(bool on)
    {
        if (MotionFrame.IsVisible != on)
        {
            MotionFrame.IsVisible = on;
            // Screen readers hear "Motion" as the state of the tile.
            AutomationProperties.SetItemStatus(this, on ? Loc.Instance["TileMotion"] : string.Empty);
        }

        _motionTimer.Stop();
        if (on && _motion.OffAt is { } offAt)
        {
            _motionTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(50, (offAt - DateTime.UtcNow).TotalMilliseconds + 20));
            _motionTimer.Start();
        }
    }

    private void UpdateTileButtons(bool hovered)
    {
        CloseTileButton.IsVisible = hovered && AssignedCamera is not null;
        // The picture mode stays in sight, so every tile shows at a glance whether it is HI or LOW.
        QualityButton.IsVisible = AssignedCamera is not null;
    }

    private void OnQualityClick(object? sender, RoutedEventArgs e)
    {
        if (AssignedCamera is not { } camera || _options is not { } options)
        {
            return;
        }

        _profile = _profile == RemoteLiveStreamProfile.Stream1 ? RemoteLiveStreamProfile.Stream2 : RemoteLiveStreamProfile.Stream1;
        ApplyTexts();
        StartStream(options, camera);
    }

    private void OnStopTileClick(object? sender, RoutedEventArgs e) => StopStream();
}
