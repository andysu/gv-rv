namespace GvRv.Imaging;

/// <summary>
/// Runs <see cref="RealtimeVideoFilter"/> for one video tile outside the UI thread (item 81). A submitted frame is
/// copied, so the caller may reuse its buffer at once. While a frame is being processed only the newest submitted
/// frame waits; older ones are dropped. A finished frame is announced through the callback (on a pool thread) and
/// taken on the UI thread with <see cref="TryTakeResult(out ReadOnlyMemory{byte}, out int, out int, out IReadOnlyList{MotionBox})"/>.
/// With <see cref="VideoAdjustOptions.MotionObjects"/> the source frame also goes through
/// <see cref="MotionObjectDetector"/> (item 79), and the boxes come with the filtered frame.
/// </summary>
public sealed class VideoFilterWorker
{
    private readonly object _lock = new();
    private readonly RealtimeVideoFilter _filter = new();
    private readonly MotionObjectDetector _detector = new();
    private readonly Action _resultReady;
    private readonly Action<Exception>? _failed;

    private byte[] _pending = [];
    private byte[] _input = [];
    private byte[] _working = [];
    private byte[] _ready = [];
    private byte[] _shown = [];
    private Job _pendingJob;
    private int _readyWidth;
    private int _readyHeight;
    private MotionBox[] _readyBoxes = [];
    private bool _hasPending;
    private bool _hasReady;
    private bool _running;
    private bool _resetRequested;
    private int _generation;

    /// <param name="resultReady">Called on a pool thread when a filtered frame can be taken.</param>
    /// <param name="failed">Called on a pool thread when the filter fails on a frame (the frame is dropped).</param>
    public VideoFilterWorker(Action resultReady, Action<Exception>? failed = null)
    {
        _resultReady = resultReady;
        _failed = failed;
    }

    /// <summary>
    /// True when <paramref name="options"/> use filters or the boxes of moving objects, which need the worker;
    /// shadows, brightness, contrast and smoothing alone are fast enough for the UI thread (<see cref="FramePixels"/>).
    /// </summary>
    public static bool IsNeeded(VideoAdjustOptions options) =>
        options.MotionObjects ||
        (options.Enabled && (options.Deinterlace || options.TemporalDnr > 1e-4 || options.LocalContrast > 1e-4 || options.Sharpness > 1e-4));

    /// <summary>Queues a top-down BGR24 frame. <paramref name="isNewFrame"/> as in <see cref="RealtimeVideoFilter.Process"/>.</summary>
    public void Submit(ReadOnlySpan<byte> source, int sourceStride, int width, int height, VideoAdjustOptions options, bool isNewFrame = true)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var rowBytes = width * 3;
        var start = false;
        lock (_lock)
        {
            if (_pending.Length != rowBytes * height)
            {
                _pending = new byte[rowBytes * height];
            }

            for (var y = 0; y < height; y++)
            {
                source.Slice(y * sourceStride, rowBytes).CopyTo(_pending.AsSpan(y * rowBytes, rowBytes));
            }

            // A redraw of a frame that was not processed yet is still that frame's first pass.
            var dropped = _hasPending && _pendingJob.IsNewFrame;
            _pendingJob = new Job(width, height, options, isNewFrame || dropped);
            _hasPending = true;
            if (!_running)
            {
                _running = true;
                start = true;
            }
        }

        if (start)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ => Run(), null);
        }
    }

    /// <summary>
    /// Forgets queued and finished frames and the temporal state (another camera, record or position, or the
    /// filters were switched off). A frame being processed now is not published.
    /// </summary>
    public void Reset()
    {
        lock (_lock)
        {
            _generation++;
            _hasPending = false;
            _hasReady = false;
            _resetRequested = true;
        }
    }

    /// <summary>
    /// Takes the newest filtered frame (BGRA8888, stride = width × 4). The buffer stays valid until the next call.
    /// </summary>
    public bool TryTakeResult(out ReadOnlyMemory<byte> pixels, out int width, out int height) =>
        TryTakeResult(out pixels, out width, out height, out _);

    /// <summary>As above, with the boxes of moving objects in frame pixels (empty when they are switched off).</summary>
    public bool TryTakeResult(out ReadOnlyMemory<byte> pixels, out int width, out int height, out IReadOnlyList<MotionBox> boxes)
    {
        lock (_lock)
        {
            if (!_hasReady)
            {
                pixels = default;
                width = 0;
                height = 0;
                boxes = [];
                return false;
            }

            (_shown, _ready) = (_ready, _shown);
            width = _readyWidth;
            height = _readyHeight;
            boxes = _readyBoxes;
            _hasReady = false;
        }

        pixels = _shown.AsMemory(0, width * height * 4);
        return true;
    }

    private void Run()
    {
        while (true)
        {
            Job job;
            int generation;
            bool reset;
            lock (_lock)
            {
                if (!_hasPending)
                {
                    _running = false;
                    return;
                }

                (_input, _pending) = (_pending, _input);
                job = _pendingJob;
                _hasPending = false;
                generation = _generation;
                reset = _resetRequested;
                _resetRequested = false;
            }

            if (reset)
            {
                _filter.ResetTemporalState();
                _detector.Reset();
            }

            var size = job.Width * job.Height * 4;
            if (_working.Length < size)
            {
                _working = new byte[size];
            }

            MotionBox[] boxes = [];
            try
            {
                _filter.Process(_input, job.Width * 3, _working, job.Width * 4, job.Width, job.Height, job.Options, job.IsNewFrame);
                if (job.Options.MotionObjects)
                {
                    // A redraw of the same frame keeps the boxes; only a new frame moves the background model.
                    if (job.IsNewFrame)
                    {
                        _detector.Process(_input, job.Width * 3, job.Width, job.Height);
                    }

                    boxes = [.. _detector.Boxes];
                }
                else
                {
                    _detector.Reset();
                }
            }
            catch (Exception ex)
            {
                _failed?.Invoke(ex);
                continue;
            }

            var publish = false;
            lock (_lock)
            {
                if (generation == _generation)
                {
                    (_ready, _working) = (_working, _ready);
                    _readyWidth = job.Width;
                    _readyHeight = job.Height;
                    _readyBoxes = boxes;
                    _hasReady = true;
                    publish = true;
                }
            }

            if (publish)
            {
                _resultReady();
            }
        }
    }

    private readonly record struct Job(int Width, int Height, VideoAdjustOptions Options, bool IsNewFrame);
}
