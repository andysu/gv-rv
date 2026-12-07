using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GvLive.Localization;
using GvRv.Core.Models;
using GvRv.Core.Services;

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

    public LiveTileControl()
    {
        InitializeComponent();
        StatusText.Text = Loc.Instance["StatusStopped"];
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
                streamProfile).ConfigureAwait(false);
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

    private void RenderLatestFrame()
    {
        Interlocked.Exchange(ref _renderQueued, 0);
        if (_streamCts is null || _streamCts.IsCancellationRequested)
        {
            return;
        }

        byte[]? frameCopy = null;
        int w;
        int h;
        int stride;
        DateTime ts;

        lock (_frameLock)
        {
            if (_latestBgr24 is null || _latestWidth <= 0 || _latestHeight <= 0)
            {
                return;
            }

            w = _latestWidth;
            h = _latestHeight;
            stride = _latestStride;
            ts = _latestTimestamp;
            frameCopy = new byte[_latestBgr24.Length];
            Buffer.BlockCopy(_latestBgr24, 0, frameCopy, 0, _latestBgr24.Length);
        }

        if (_bitmap is null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
        {
            _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr24, null);
            VideoImage.Source = _bitmap;
        }

        _bitmap.Lock();
        try
        {
            var dstStride = _bitmap.BackBufferStride;
            var copyRowBytes = Math.Min(stride, dstStride);
            var backBuffer = _bitmap.BackBuffer;
            for (var y = 0; y < h; y++)
            {
                Marshal.Copy(frameCopy, y * stride, IntPtr.Add(backBuffer, y * dstStride), copyRowBytes);
            }

            _bitmap.AddDirtyRect(new Int32Rect(0, 0, w, h));
        }
        finally
        {
            _bitmap.Unlock();
        }

        TimestampText.Text = ts.ToString("yyyy-MM-dd HH:mm:ss");
        FpsText.Text = _currentFps > 0.1
            ? $"{w}x{h} · {_currentFps:0.0} fps"
            : $"{w}x{h}";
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
