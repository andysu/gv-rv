using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GvLive.Localization;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Imaging;

namespace GvLive.Views;

public partial class LiveTileControl : UserControl, IDisposable
{
    private readonly object _frameLock = new();
    private CancellationTokenSource? _streamCts;
    private Task? _streamTask;
    private WriteableBitmap? _bitmap;
    private byte[]? _latestBgr24;
    private int _latestWidth;
    private int _latestHeight;
    private int _latestStride;
    private DateTime _latestTimestamp;
    private int _renderQueued;
    private int _fpsFrameCount;
    private readonly Stopwatch _fpsWatch = new();
    private double _currentFps;
    private byte[]? _bgraBuffer;
    private VideoAdjustOptions _adjust = VideoAdjustOptions.Default;
    private readonly VideoFilterWorker _filterWorker;
    private bool _filterWorkerUsed;
    private int _filteredQueued;
    private readonly MotionHold _motion = new();
    private readonly DispatcherTimer _motionTimer = new();

    public LiveTileControl()
    {
        InitializeComponent();
        StatusText.Text = Loc.Instance["StatusStopped"];
        // Picture filters and the moving object search run outside the UI thread; the newest result is shown.
        _filterWorker = new VideoFilterWorker(
            () =>
            {
                if (Interlocked.Exchange(ref _filteredQueued, 1) == 0)
                {
                    Dispatcher.BeginInvoke(ShowFilteredFrame, DispatcherPriority.Render);
                }
            },
            ex => AppLog.Warn("tile", "Picture filter failed", ex));
        _motionTimer.Tick += (_, _) => ShowMotion(_motion.IsOn(DateTime.UtcNow));
        // The "Motion" state for screen readers follows the interface language.
        Loc.Instance.LanguageChanged += (_, _) =>
        {
            if (MotionFrame.Visibility == Visibility.Visible)
            {
                AutomationProperties.SetItemStatus(this, Loc.Instance["TileMotion"]);
            }
        };
    }

    public RemoteLiveCamera? AssignedCamera { get; private set; }
    public bool IsStreaming => _streamCts is not null && !_streamCts.IsCancellationRequested;

    public event EventHandler? TileDoubleClicked;
    public event EventHandler? TileStopped;

    public void StartStream(
        RemoteLiveConnectionOptions options,
        RemoteLiveCamera camera,
        RemoteLiveStreamProfile streamProfile = RemoteLiveStreamProfile.Stream2)
    {
        StopStream(clearCamera: false);

        AssignedCamera = camera;
        CameraNameText.Text = camera.DisplayName;
        StatusText.Text = Loc.Instance["StatusConnecting"];
        TimestampText.Text = string.Empty;
        FpsText.Text = string.Empty;
        CloseTileButton.Visibility = Visibility.Visible;

        _fpsFrameCount = 0;
        _currentFps = 0;
        _fpsWatch.Restart();

        var cts = new CancellationTokenSource();
        _streamCts = cts;
        _streamTask = Task.Run(() => RunStreamLoopAsync(options, camera, streamProfile, cts.Token), cts.Token);
    }

    public void StopStream(bool clearCamera = true)
    {
        var cts = Interlocked.Exchange(ref _streamCts, null);
        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }

        ResetFilter();
        MotionOverlay.Clear();
        _motion.Reset();
        ShowMotion(false);

        if (clearCamera)
        {
            AssignedCamera = null;
            CameraNameText.Text = string.Empty;
            VideoImage.Source = null;
            _bitmap = null;
            CloseTileButton.Visibility = Visibility.Collapsed;
            TimestampText.Text = string.Empty;
            FpsText.Text = string.Empty;
        }

        StatusText.Text = Loc.Instance["StatusStopped"];
    }

    private async Task RunStreamLoopAsync(
        RemoteLiveConnectionOptions options,
        RemoteLiveCamera camera,
        RemoteLiveStreamProfile streamProfile,
        CancellationToken ct)
    {
        VfwFrameDecoder? decoder = null;
        byte[]? decodeBuffer = null;

        try
        {
            var client = new RemoteLiveClient();
            await client.StreamCameraAsync(
                options,
                camera.Index,
                onStreamHeader: bmi =>
                {
                    decoder?.Dispose();
                    decoder = VfwFrameDecoder.TryCreate(bmi);
                    if (decoder is null)
                    {
                        SetStatusOnUi(Loc.Instance["StatusCodecError"]);
                        throw new InvalidOperationException("VFW codec initialization failed.");
                    }

                    decodeBuffer = new byte[decoder.OutputSize];
                    SetStatusOnUi(Loc.Instance["StatusStreaming"]);
                    return ValueTask.CompletedTask;
                },
                onFrame: frame =>
                {
                    if (decoder is null || decodeBuffer is null)
                    {
                        return ValueTask.CompletedTask;
                    }

                    if (!decoder.TryDecodeBgr24(frame.Payload, decodeBuffer, topDown: true))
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

                    _fpsFrameCount++;
                    var elapsedSec = _fpsWatch.Elapsed.TotalSeconds;
                    if (elapsedSec >= 1.0)
                    {
                        _currentFps = _fpsFrameCount / elapsedSec;
                        _fpsFrameCount = 0;
                        _fpsWatch.Restart();
                    }

                    if (Interlocked.Exchange(ref _renderQueued, 1) == 0)
                    {
                        Dispatcher.BeginInvoke(RenderLatestFrame);
                    }

                    return ValueTask.CompletedTask;
                },
                ct,
                streamProfile,
                onMotionMask: mask => Dispatcher.BeginInvoke(() =>
                {
                    if (!ct.IsCancellationRequested)
                    {
                        ShowMotion(_motion.Update(RemoteLiveStatusReader.HasMotion(mask, camera.Index), DateTime.UtcNow));
                    }
                })).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on stop
        }
        catch (Exception ex)
        {
            SetStatusOnUi($"{Loc.Instance["StatusStreamError"]}: {ex.Message}");
        }
        finally
        {
            decoder?.Dispose();
        }
    }

    /// <summary>Applies the picture filter settings; the shown frame is redrawn at once.</summary>
    public void SetVideoAdjustments(VideoAdjustOptions options)
    {
        _adjust = options;
        if (_bitmap is not null)
        {
            RenderLatestFrame(isNewFrame: false);
        }
    }

    private void RenderLatestFrame() => RenderLatestFrame(isNewFrame: true);

    private void RenderLatestFrame(bool isNewFrame)
    {
        Interlocked.Exchange(ref _renderQueued, 0);
        if (_streamCts is null || _streamCts.IsCancellationRequested)
        {
            return;
        }

        int w;
        int h;
        DateTime ts;

        lock (_frameLock)
        {
            if (_latestBgr24 is null || _latestWidth <= 0 || _latestHeight <= 0)
            {
                return;
            }

            w = _latestWidth;
            h = _latestHeight;
            ts = _latestTimestamp;
            EnsureBitmap(w, h);

            if (VideoFilterWorker.IsNeeded(_adjust))
            {
                // The worker copies the frame; the result comes back through ShowFilteredFrame.
                _filterWorkerUsed = true;
                _filterWorker.Submit(_latestBgr24, _latestStride, w, h, _adjust, isNewFrame);
            }
            else
            {
                ResetFilter();
                MotionOverlay.Clear();
                var size = w * h * 4;
                if (_bgraBuffer is null || _bgraBuffer.Length != size)
                {
                    _bgraBuffer = new byte[size];
                }

                FramePixels.Bgr24ToBgra(_latestBgr24, _latestStride, _bgraBuffer, w * 4, w, h, _adjust);
                _bitmap!.WritePixels(new Int32Rect(0, 0, w, h), _bgraBuffer, w * 4, 0);
            }
        }

        TimestampText.Text = ts.ToString("yyyy-MM-dd HH:mm:ss");
        FpsText.Text = _currentFps > 0.1
            ? $"{w}x{h} · {_currentFps:0.0} fps"
            : $"{w}x{h}";
    }

    private void ShowFilteredFrame()
    {
        Interlocked.Exchange(ref _filteredQueued, 0);
        if (!IsStreaming || !_filterWorkerUsed || !_filterWorker.TryTakeResult(out var pixels, out var width, out var height, out var boxes))
        {
            return;
        }

        EnsureBitmap(width, height);
        MotionOverlay.SetBoxes(boxes, width, height);
        if (MemoryMarshal.TryGetArray(pixels, out var segment) && segment.Array is not null)
        {
            _bitmap!.WritePixels(new Int32Rect(0, 0, width, height), segment.Array, width * 4, segment.Offset);
        }
        else
        {
            _bitmap!.WritePixels(new Int32Rect(0, 0, width, height), pixels.ToArray(), width * 4, 0);
        }
    }

    private void EnsureBitmap(int width, int height)
    {
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            // BGRA from FramePixels and the filter; the fourth byte is not used as transparency.
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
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

    /// <summary>Shows or hides the motion frame and wakes up when a held frame has to go off.</summary>
    private void ShowMotion(bool on)
    {
        var visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (MotionFrame.Visibility != visibility)
        {
            MotionFrame.Visibility = visibility;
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

    private void SetStatusOnUi(string text)
    {
        Dispatcher.BeginInvoke(() =>
        {
            StatusText.Text = text;
        });
    }

    private void OnTileMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            TileDoubleClicked?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnStopTileClick(object sender, RoutedEventArgs e)
    {
        StopStream();
        TileStopped?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        StopStream();
    }
}
