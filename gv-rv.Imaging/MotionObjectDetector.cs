namespace GvRv.Imaging;

/// <summary>A moving object found by <see cref="MotionObjectDetector"/>, in source frame pixels.</summary>
public readonly record struct MotionBox(int X, int Y, int Width, int Height);

/// <summary>
/// Finds moving objects in consecutive frames of one camera (item 79) and returns their boxes.
/// <list type="number">
/// <item>Luma at half size for frames wider than 400 px (2×2 mean, which also halves the noise).</item>
/// <item>Background model per pixel: mean and mean deviation, updated slowly; a pixel is foreground when it differs
/// from the mean by more than its own deviation and the noise of the frame allow. A change of light over the whole
/// frame (median difference) is subtracted first.</item>
/// <item>Foreground counted in blocks of 4×4; a block with at least a quarter of foreground pixels is active.
/// Active blocks joined through one block of gap form an object; objects of fewer than 6 blocks or filling less than
/// 30 % of their box (scattered changes of branches or snow) are dropped.</item>
/// <item>Objects are linked between frames by overlap; a box is shown after it was found in 4 frames and is kept for
/// 5 frames after it was last found, so snow, insects and night noise do not make boxes flash.</item>
/// </list>
/// The top and bottom twelfth of the frame (OSD text) are not analysed. An object that stops becomes background in
/// about 20 seconds.
/// </summary>
public sealed class MotionObjectDetector
{
    private const int Block = 4;
    private const int WarmUpFrames = 8;
    private const int MinBlocks = 6;
    private const int ShowAfterHits = 4;
    private const int DeviationRateMoving = 7;
    private const int MinFillPercent = 30;
    private const int HoldMisses = 5;
    private const double GlobalChangeRatio = 0.5;

    // Background mean in Q8 and mean deviation in Q4 (luma units).
    private ushort[] _mean = [];
    private ushort[] _deviation = [];
    private byte[] _luma = [];
    private byte[] _blocks = [];
    private int[] _labels = [];
    private int[] _blockCounts = [];
    private int[] _parent = [];
    private readonly int[] _shiftHistogram = new int[511];
    private readonly int[] _noiseHistogram = new int[256];
    private readonly List<Track> _tracks = [];
    private readonly List<MotionBox> _visible = [];
    private int _sourceWidth;
    private int _sourceHeight;
    private int _scale;
    private int _width;
    private int _height;
    private int _blocksX;
    private int _blocksY;
    private int _frames;

    /// <summary>Boxes of the last processed frame.</summary>
    public IReadOnlyList<MotionBox> Boxes => _visible;

    /// <summary>Forgets the background and the objects (another camera, record or position).</summary>
    public void Reset()
    {
        _frames = 0;
        _tracks.Clear();
        _visible.Clear();
    }

    /// <summary>Processes a top-down BGR24 frame and returns the boxes of moving objects in its pixels.</summary>
    public IReadOnlyList<MotionBox> Process(ReadOnlySpan<byte> bgr24, int stride, int width, int height)
    {
        if (width <= 0 || height <= 0 || stride < width * 3 || bgr24.Length < stride * (height - 1) + width * 3)
        {
            Reset();
            return _visible;
        }

        if (width != _sourceWidth || height != _sourceHeight)
        {
            Allocate(width, height);
        }

        Downscale(bgr24, stride);
        if (_frames < WarmUpFrames)
        {
            Learn(_frames == 0);
            _frames++;
            return _visible;
        }

        _frames++;
        var (shift, noise) = Statistics();
        var active = ClassifyAndUpdate(shift, noise);
        var analysed = _blocksX * (_blocksY - 2 * OsdBlockRows);
        if (analysed <= 0 || active > analysed * GlobalChangeRatio)
        {
            // The whole picture changed (light switched, camera moved, day/night mode): learn it again.
            _frames = 0;
            _tracks.Clear();
            _visible.Clear();
            Learn(true);
            _frames = 1;
            return _visible;
        }

        Follow(FindObjects());
        return _visible;
    }

    private int OsdBlockRows => Math.Max(0, (_blocksY + 11) / 12);

    private void Allocate(int width, int height)
    {
        _sourceWidth = width;
        _sourceHeight = height;
        _scale = width > 400 ? 2 : 1;
        _width = Math.Max(1, width / _scale);
        _height = Math.Max(1, height / _scale);
        var size = _width * _height;
        _mean = new ushort[size];
        _deviation = new ushort[size];
        _luma = new byte[size];
        _blocksX = (_width + Block - 1) / Block;
        _blocksY = (_height + Block - 1) / Block;
        _blocks = new byte[_blocksX * _blocksY];
        _labels = new int[_blocksX * _blocksY];
        _blockCounts = new int[_blocksX];
        _parent = new int[_blocksX * _blocksY + 1];
        Reset();
    }

    private void Downscale(ReadOnlySpan<byte> bgr, int stride)
    {
        if (_scale == 1)
        {
            for (var y = 0; y < _height; y++)
            {
                var row = bgr.Slice(y * stride, _width * 3);
                var o = y * _width;
                for (int x = 0, s = 0; x < _width; x++, s += 3)
                {
                    _luma[o + x] = (byte)((29 * row[s] + 150 * row[s + 1] + 77 * row[s + 2] + 128) >> 8);
                }
            }

            return;
        }

        for (var y = 0; y < _height; y++)
        {
            var row0 = bgr.Slice(2 * y * stride, _width * 6);
            var row1 = bgr.Slice((2 * y + 1) * stride, _width * 6);
            var o = y * _width;
            for (int x = 0, s = 0; x < _width; x++, s += 6)
            {
                var b = row0[s] + row0[s + 3] + row1[s] + row1[s + 3];
                var g = row0[s + 1] + row0[s + 4] + row1[s + 1] + row1[s + 4];
                var r = row0[s + 2] + row0[s + 5] + row1[s + 2] + row1[s + 5];
                _luma[o + x] = (byte)((29 * b + 150 * g + 77 * r + 512) >> 10);
            }
        }
    }

    /// <summary>Warm-up: the mean follows the frames quickly (running average of the first frames).</summary>
    private void Learn(bool first)
    {
        var weight = first ? 1 : _frames + 1;
        for (var i = 0; i < _luma.Length; i++)
        {
            var value = _luma[i] << 8;
            if (first)
            {
                _mean[i] = (ushort)value;
                _deviation[i] = 2 << 4;
                continue;
            }

            var difference = value - _mean[i];
            _mean[i] = (ushort)(_mean[i] + difference / weight);
            var absolute = Math.Abs(difference) >> 4;
            _deviation[i] = (ushort)(_deviation[i] + (absolute - _deviation[i]) / weight);
        }
    }

    /// <summary>Median change of the whole picture against the background and median remaining difference (noise).</summary>
    private (int Shift, int Noise) Statistics()
    {
        Array.Clear(_shiftHistogram);
        Array.Clear(_noiseHistogram);
        var samples = 0;
        for (var i = 0; i < _luma.Length; i += 3)
        {
            _shiftHistogram[_luma[i] - Math.Min(255, (_mean[i] + 128) >> 8) + 255]++;
            samples++;
        }

        var shift = Median(_shiftHistogram, samples) - 255;
        for (var i = 0; i < _luma.Length; i += 3)
        {
            _noiseHistogram[Math.Min(255, Math.Abs(_luma[i] - Math.Min(255, (_mean[i] + 128) >> 8) - shift))]++;
        }

        return (shift, Median(_noiseHistogram, samples));
    }

    private static int Median(int[] histogram, int count)
    {
        var half = count / 2;
        var sum = 0;
        for (var v = 0; v < histogram.Length; v++)
        {
            sum += histogram[v];
            if (sum > half)
            {
                return v;
            }
        }

        return 0;
    }

    /// <summary>
    /// One pass over the pixels: marks foreground, counts it per block and updates the background (quickly where the
    /// picture is background, very slowly under a moving object). Returns the number of active blocks outside the OSD.
    /// </summary>
    private int ClassifyAndUpdate(int shift, int noise)
    {
        // Threshold in Q4: 3 × own deviation, plus twice the frame noise and a floor of 6 levels.
        var floorQ4 = (2 * noise + 6) << 4;
        var shiftQ4 = shift << 4;
        var shiftQ8 = shift << 8;
        var luma = _luma.AsSpan();
        var mean = _mean.AsSpan();
        var deviation = _deviation.AsSpan();
        Span<int> counts = _blockCounts;
        counts.Clear();
        Array.Clear(_blocks);
        var osd = OsdBlockRows;
        var active = 0;
        for (var y = 0; y < _height; y++)
        {
            var o = y * _width;
            for (var x = 0; x < _width; x++)
            {
                var i = o + x;
                var value = luma[i] << 8;
                var m = mean[i];
                var d = deviation[i];
                var isForeground = Math.Abs((luma[i] << 4) - ((m + 8) >> 4) - shiftQ4) > 3 * d + floorQ4;
                var difference = value - m;
                // 1/512 of the difference per frame under motion, 1/32 elsewhere.
                mean[i] = (ushort)Math.Clamp(m + (difference >> (isForeground ? 9 : 5)) + Math.Sign(difference), 0, 255 << 8);
                // Under motion the deviation grows slowly too: places that keep moving (branches in the wind, water,
                // flicker) get a wide band and stop being foreground, while a passing object barely changes it.
                var absolute = Math.Abs(difference - shiftQ8) >> 4;
                deviation[i] = (ushort)Math.Clamp(d + ((absolute - d) >> (isForeground ? DeviationRateMoving : 5)), 1 << 4, 64 << 4);
                if (isForeground)
                {
                    counts[x / Block]++;
                }
            }

            if (y % Block == Block - 1 || y == _height - 1)
            {
                var by = y / Block;
                var rows = y - by * Block + 1;
                if (by >= osd && by < _blocksY - osd)
                {
                    for (var bx = 0; bx < _blocksX; bx++)
                    {
                        var columns = Math.Min(_width, (bx + 1) * Block) - bx * Block;
                        if (4 * counts[bx] >= rows * columns)
                        {
                            _blocks[by * _blocksX + bx] = 1;
                            active++;
                        }
                    }
                }

                counts.Clear();
            }
        }

        return active;
    }

    /// <summary>Joins active blocks that touch or are one block apart and returns the box of each object.</summary>
    private List<MotionBox> FindObjects()
    {
        var count = _blocksX * _blocksY;
        Array.Clear(_labels);
        var next = 0;
        for (var i = 0; i < count; i++)
        {
            if (_blocks[i] == 0)
            {
                continue;
            }

            var bx = i % _blocksX;
            var by = i / _blocksX;
            var label = 0;
            // Earlier blocks within 2 rows/columns (one block of gap allowed).
            for (var dy = -2; dy <= 0; dy++)
            {
                var y = by + dy;
                if (y < 0)
                {
                    continue;
                }

                for (var dx = -2; dx <= 2; dx++)
                {
                    var x = bx + dx;
                    if (x < 0 || x >= _blocksX || (dy == 0 && dx >= 0))
                    {
                        continue;
                    }

                    var other = _labels[y * _blocksX + x];
                    if (other == 0)
                    {
                        continue;
                    }

                    if (label == 0)
                    {
                        label = Find(other);
                    }
                    else
                    {
                        var a = Find(label);
                        var b = Find(other);
                        if (a != b)
                        {
                            _parent[Math.Max(a, b)] = Math.Min(a, b);
                            label = Math.Min(a, b);
                        }
                    }
                }
            }

            if (label == 0)
            {
                label = ++next;
                _parent[label] = label;
            }

            _labels[i] = label;
        }

        var boxes = new Dictionary<int, (int X0, int Y0, int X1, int Y1, int Count)>();
        for (var i = 0; i < count; i++)
        {
            if (_labels[i] == 0)
            {
                continue;
            }

            var root = Find(_labels[i]);
            var bx = i % _blocksX;
            var by = i / _blocksX;
            boxes[root] = boxes.TryGetValue(root, out var b)
                ? (Math.Min(b.X0, bx), Math.Min(b.Y0, by), Math.Max(b.X1, bx), Math.Max(b.Y1, by), b.Count + 1)
                : (bx, by, bx, by, 1);
        }

        var unit = Block * _scale;
        var result = new List<MotionBox>();
        foreach (var b in boxes.Values)
        {
            // A person or a car fills its box; scattered changes (branches, snow) joined into one box do not.
            var area = (b.X1 - b.X0 + 1) * (b.Y1 - b.Y0 + 1);
            if (b.Count < MinBlocks || b.Count * 100 < area * MinFillPercent)
            {
                continue;
            }

            var x = b.X0 * unit;
            var y = b.Y0 * unit;
            result.Add(new MotionBox(
                x,
                y,
                Math.Min(_sourceWidth, (b.X1 + 1) * unit) - x,
                Math.Min(_sourceHeight, (b.Y1 + 1) * unit) - y));
        }

        return result;
    }

    private int Find(int label)
    {
        while (_parent[label] != label)
        {
            _parent[label] = _parent[_parent[label]];
            label = _parent[label];
        }

        return label;
    }

    private void Follow(List<MotionBox> found)
    {
        var used = new bool[found.Count];
        foreach (var track in _tracks)
        {
            var best = -1;
            var bestOverlap = 0.0;
            for (var i = 0; i < found.Count; i++)
            {
                var overlap = Overlap(track.Box, found[i]);
                if (!used[i] && overlap > bestOverlap)
                {
                    best = i;
                    bestOverlap = overlap;
                }
            }

            if (best >= 0)
            {
                used[best] = true;
                track.Box = found[best];
                track.Hits++;
                track.Misses = 0;
            }
            else
            {
                track.Misses++;
            }
        }

        _tracks.RemoveAll(t => t.Misses > HoldMisses || (t.Misses > 0 && t.Hits < ShowAfterHits));
        for (var i = 0; i < found.Count; i++)
        {
            if (!used[i])
            {
                _tracks.Add(new Track { Box = found[i], Hits = 1 });
            }
        }

        _visible.Clear();
        foreach (var track in _tracks)
        {
            if (track.Hits >= ShowAfterHits)
            {
                _visible.Add(track.Box);
            }
        }
    }

    /// <summary>Intersection over the smaller box: a growing or shrinking object still matches its track.</summary>
    private static double Overlap(MotionBox a, MotionBox b)
    {
        var w = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
        var h = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        if (w <= 0 || h <= 0)
        {
            return 0;
        }

        return (double)w * h / Math.Min(a.Width * a.Height, b.Width * b.Height);
    }

    private sealed class Track
    {
        public MotionBox Box;
        public int Hits;
        public int Misses;
    }
}
