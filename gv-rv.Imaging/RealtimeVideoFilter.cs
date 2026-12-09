using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace GvRv.Imaging;

/// <summary>
/// Picture filters for a video tile, frame after frame (item 81). Order:
/// <list type="number">
/// <item>Deinterlacing: one field is kept; lines of the other field are rebuilt from it only where they form
/// line-to-line stripes stronger than the noise of the frame.</item>
/// <item>Temporal noise reduction: each pixel is blended with the previous result while its 3×3 neighbourhood does
/// not change more than the noise; all three colour channels, so colour noise drops too.</item>
/// <item>Local contrast (CLAHE 8×8 on luma); the tile curves are smoothed over time so they do not flicker with
/// the noise. Colour follows the luma change with at most 1.6× more saturation.</item>
/// <item>Sharpening of luma detail above the noise level of the frame, with a small overshoot past the 3×3
/// range, so edges get no wide halo.</item>
/// <item>Shadows, brightness, contrast and smoothing — the same per-channel conversion as
/// <see cref="FramePixels.Bgr24ToBgra(ReadOnlySpan{byte}, int, Span{byte}, int, int, int, VideoAdjustOptions)"/>,
/// so a setting that is 0 does not change the colours of the others.</item>
/// </list>
/// The frame is split into B, G, R and luma planes; the stages work on 16 pixels at a time (<see cref="Vector128"/>,
/// x86 and ARM). One instance per tile; <see cref="Process"/> is not thread-safe.
/// </summary>
public sealed class RealtimeVideoFilter
{
    private const int ClaheGrid = 8;
    private const int ClaheBins = 256;
    private const int NoiseFloor = 1;

    /// <summary>Sharpening gain at <see cref="VideoAdjustOptions.Sharpness"/> 1, Q6 (3×).</summary>
    private const int MaxSharpenGainQ6 = 192;

    // Plane rows: Margin bytes on the left, the width rounded up to 16, Margin bytes on the right. The two bytes
    // next to each end repeat the edge pixel, so neighbours of x − 1 … x + 1 can be loaded without checks.
    private const int Margin = 16;
    private const int PlaneB = 0;
    private const int PlaneG = 1;
    private const int PlaneR = 2;
    private const int PlaneY = 3;
    private const int Planes = 4;

    // Byte shuffles that take plane c of 16 BGR pixels out of the 3 vectors that hold them (index 0x80 gives 0).
    private static readonly Vector128<byte>[] SplitMasks = BuildSplitMasks();

    // i & 255 for the 8 CLAHE curves of a row.
    private static readonly byte[] Identity = BuildIdentity();

    private byte[] _planes = [];
    private byte[] _previous = [];
    private byte[] _beforePrevious = [];
    private byte[] _bgr = [];
    private int[] _product = [];
    private byte[] _byteRow = [];
    private ushort[][] _sumRows = [];
    private ushort[][] _blurRows = [];
    private byte[][] _minRows = [];
    private byte[][] _maxRows = [];
    private int[] _claheOffset0 = [];
    private int[] _claheOffset1 = [];
    private ushort[] _claheFx = [];
    private byte[] _rightRow = [];
    private readonly byte[] _claheRowLut = new byte[ClaheGrid * ClaheBins];
    private readonly byte[] _claheLuts = new byte[ClaheGrid * ClaheGrid * ClaheBins];
    private readonly int[] _claheSmoothQ8 = new int[ClaheGrid * ClaheGrid * ClaheBins];
    private readonly int[] _hist = new int[ClaheBins];
    private readonly int[] _noiseHist = new int[512];
    private readonly byte[] _toneLut = new byte[256];

    private int _width;
    private int _height;
    private int _vectorWidth;
    private int _stride;
    private int _planeSize;
    private bool _hasPrevious;
    private bool _hasBeforePrevious;
    private bool _hasClahe;

    /// <summary>Forgets the previous frames (another camera, record or position).</summary>
    public void ResetTemporalState()
    {
        _hasPrevious = false;
        _hasBeforePrevious = false;
        _hasClahe = false;
    }

    /// <summary>
    /// Converts a top-down BGR24 frame to BGRA8888 with the filters of <paramref name="options"/>.
    /// <paramref name="isNewFrame"/> is false when the same frame is drawn again (paused, settings changed):
    /// the result is then computed against the same earlier frames and the temporal state does not move.
    /// </summary>
    public void Process(
        ReadOnlySpan<byte> source,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        int width,
        int height,
        VideoAdjustOptions options,
        bool isNewFrame = true)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var deinterlace = options.Enabled && options.Deinterlace;
        var dnr = options.Enabled ? Math.Clamp(options.TemporalDnr, 0.0, 1.0) : 0.0;
        var clahe = options.Enabled ? Math.Clamp(options.LocalContrast, 0.0, 1.0) : 0.0;
        var sharpness = options.Enabled ? Math.Clamp(options.Sharpness, 0.0, 1.0) : 0.0;
        var tone = options with { Deinterlace = false, TemporalDnr = 0, LocalContrast = 0, Sharpness = 0 };
        var useDnr = dnr > 1e-4;
        var useClahe = clahe > 1e-4;
        var useSharpen = sharpness > 1e-4;

        if (!deinterlace && !useDnr && !useClahe && !useSharpen)
        {
            if (isNewFrame)
            {
                ResetTemporalState();
            }

            FramePixels.Bgr24ToBgra(source, sourceStride, destination, destinationStride, width, height, tone);
            return;
        }

        FramePixels.ValidateBuffers(source, sourceStride, destination, destinationStride, width, height);
        EnsureBuffers(width, height);
        LoadPlanes(source, sourceStride);

        var sigma = deinterlace || useDnr ? EstimateNoise() : NoiseFloor;
        if (deinterlace)
        {
            Deinterlace(sigma);
        }

        if (useDnr)
        {
            Denoise(dnr, sigma, isNewFrame);
        }
        else if (isNewFrame)
        {
            _hasPrevious = false;
            _hasBeforePrevious = false;
        }

        if (useClahe)
        {
            ApplyClahe(clahe, isNewFrame);
        }
        else if (isNewFrame)
        {
            _hasClahe = false;
        }

        if (useSharpen)
        {
            Sharpen(sharpness);
        }

        if (tone.Smoothness > 1e-4)
        {
            StorePlanes();
            FramePixels.Bgr24ToBgra(_bgr, width * 3, destination, destinationStride, width, height, tone);
        }
        else
        {
            FramePixels.BuildToneLut(tone, _toneLut);
            StoreBgra(destination, destinationStride);
        }
    }

    private void EnsureBuffers(int width, int height)
    {
        if (width == _width && height == _height && _planes.Length != 0)
        {
            return;
        }

        _width = width;
        _height = height;
        _vectorWidth = (width + 15) & ~15;
        _stride = Margin + _vectorWidth + Margin;
        _planeSize = _stride * height;
        _planes = new byte[Planes * _planeSize];
        _previous = new byte[_planes.Length];
        _beforePrevious = new byte[_planes.Length];
        _bgr = new byte[width * height * 3];
        _product = new int[_stride];
        _byteRow = new byte[_stride];
        _sumRows = [new ushort[_stride], new ushort[_stride], new ushort[_stride]];
        _blurRows = new ushort[3 * Planes][];
        for (var i = 0; i < _blurRows.Length; i++)
        {
            _blurRows[i] = new ushort[_stride];
        }

        _minRows = [new byte[_stride], new byte[_stride], new byte[_stride]];
        _maxRows = [new byte[_stride], new byte[_stride], new byte[_stride]];
        _claheOffset0 = new int[width];
        _claheOffset1 = new int[width];
        _claheFx = new ushort[_stride];
        _rightRow = new byte[_stride];
        ResetTemporalState();
    }

    private static Vector128<byte>[] BuildSplitMasks()
    {
        var masks = new Vector128<byte>[9];
        Span<byte> lanes = stackalloc byte[16];
        for (var channel = 0; channel < 3; channel++)
        {
            for (var part = 0; part < 3; part++)
            {
                for (var i = 0; i < 16; i++)
                {
                    var at = 3 * i + channel;
                    lanes[i] = at / 16 == part ? (byte)(at % 16) : (byte)0x80;
                }

                masks[channel * 3 + part] = Vector128.Create<byte>(lanes);
            }
        }

        return masks;
    }

    private static byte[] BuildIdentity()
    {
        var table = new byte[ClaheGrid * ClaheBins];
        for (var i = 0; i < table.Length; i++)
        {
            table[i] = (byte)i;
        }

        return table;
    }

    /// <summary>Offset of pixel 0 of row <paramref name="y"/> in plane <paramref name="plane"/>.</summary>
    private int Row(int plane, int y) => plane * _planeSize + y * _stride + Margin;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<T> Load<T>(T[] array, int index) =>
        Vector128.LoadUnsafe(ref MemoryMarshal.GetArrayDataReference(array), (nuint)index);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store<T>(Vector128<T> value, T[] array, int index) =>
        value.StoreUnsafe(ref MemoryMarshal.GetArrayDataReference(array), (nuint)index);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> AbsDiff(Vector128<byte> a, Vector128<byte> b) =>
        Vector128.Max(a, b) - Vector128.Min(a, b);

    /// <summary>(a + b + 1) / 2 per byte.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Average(Vector128<byte> a, Vector128<byte> b) =>
        (a | b) - Vector128.ShiftRightLogical(a ^ b, 1);

    /// <summary>(a·(256 − w) + b·w + 128) / 256 per byte, w in 0…256.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Blend(Vector128<byte> a, Vector128<byte> b, Vector128<ushort> wLow, Vector128<ushort> wHigh)
    {
        var (a0, a1) = Vector128.Widen(a);
        var (b0, b1) = Vector128.Widen(b);
        var full = Vector128.Create((ushort)256);
        var round = Vector128.Create((ushort)128);
        var r0 = Vector128.ShiftRightLogical(a0 * (full - wLow) + b0 * wLow + round, 8);
        var r1 = Vector128.ShiftRightLogical(a1 * (full - wHigh) + b1 * wHigh + round, 8);
        return Vector128.Narrow(r0, r1);
    }

    /// <summary>Clamps to 0…255 and packs 16 values.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> PackClamped(Vector128<short> low, Vector128<short> high)
    {
        var zero = Vector128<short>.Zero;
        var max = Vector128.Create((short)255);
        low = Vector128.Min(Vector128.Max(low, zero), max);
        high = Vector128.Min(Vector128.Max(high, zero), max);
        return Vector128.Narrow(low.AsUInt16(), high.AsUInt16());
    }

    private void LoadPlanes(ReadOnlySpan<byte> source, int sourceStride)
    {
        var planes = _planes;
        for (var y = 0; y < _height; y++)
        {
            var row = source.Slice(y * sourceStride, _width * 3);
            var b = Row(PlaneB, y);
            var g = b + _planeSize;
            var r = g + _planeSize;
            var x = 0;
            ref var start = ref MemoryMarshal.GetReference(row);
            for (; x + 16 <= _width; x += 16)
            {
                var v0 = Vector128.LoadUnsafe(ref start, (nuint)(x * 3));
                var v1 = Vector128.LoadUnsafe(ref start, (nuint)(x * 3 + 16));
                var v2 = Vector128.LoadUnsafe(ref start, (nuint)(x * 3 + 32));
                Store(Split(v0, v1, v2, 0), planes, b + x);
                Store(Split(v0, v1, v2, 1), planes, g + x);
                Store(Split(v0, v1, v2, 2), planes, r + x);
            }

            for (var s = x * 3; x < _width; x++, s += 3)
            {
                planes[b + x] = row[s];
                planes[g + x] = row[s + 1];
                planes[r + x] = row[s + 2];
            }

            ComputeLuma(y);
        }

        PadEdges(0, _height, PlaneR);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Split(Vector128<byte> v0, Vector128<byte> v1, Vector128<byte> v2, int channel)
    {
        var masks = SplitMasks;
        return Vector128.Shuffle(v0, masks[channel * 3])
            | Vector128.Shuffle(v1, masks[channel * 3 + 1])
            | Vector128.Shuffle(v2, masks[channel * 3 + 2]);
    }

    /// <summary>Planes to BGRA through the tone curve.</summary>
    private void StoreBgra(Span<byte> destination, int destinationStride)
    {
        ref var planes = ref MemoryMarshal.GetArrayDataReference(_planes);
        ref var lut = ref MemoryMarshal.GetArrayDataReference(_toneLut);
        for (var y = 0; y < _height; y++)
        {
            var dst = MemoryMarshal.Cast<byte, uint>(destination.Slice(y * destinationStride, _width * 4));
            var b = Row(PlaneB, y);
            var g = b + _planeSize;
            var r = g + _planeSize;
            for (var x = 0; x < dst.Length; x++)
            {
                uint vb = Unsafe.Add(ref lut, Unsafe.Add(ref planes, b + x));
                uint vg = Unsafe.Add(ref lut, Unsafe.Add(ref planes, g + x));
                uint vr = Unsafe.Add(ref lut, Unsafe.Add(ref planes, r + x));
                dst[x] = vb | (vg << 8) | (vr << 16) | 0xFF000000u;
            }
        }
    }

    private void StorePlanes()
    {
        var planes = _planes;
        var bgr = _bgr;
        for (var y = 0; y < _height; y++)
        {
            var b = Row(PlaneB, y);
            var g = b + _planeSize;
            var r = g + _planeSize;
            for (int x = 0, d = y * _width * 3; x < _width; x++, d += 3)
            {
                bgr[d] = planes[b + x];
                bgr[d + 1] = planes[g + x];
                bgr[d + 2] = planes[r + x];
            }
        }
    }

    /// <summary>Luma row from the colour planes: (29B + 150G + 77R + 128) / 256, as in the rest of the app.</summary>
    private void ComputeLuma(int y)
    {
        var planes = _planes;
        var b = Row(PlaneB, y);
        var g = b + _planeSize;
        var r = g + _planeSize;
        var l = r + _planeSize;
        var round = Vector128.Create((ushort)128);
        for (var x = 0; x < _vectorWidth; x += 16)
        {
            var (b0, b1) = Vector128.Widen(Load(planes, b + x));
            var (g0, g1) = Vector128.Widen(Load(planes, g + x));
            var (r0, r1) = Vector128.Widen(Load(planes, r + x));
            var l0 = Vector128.ShiftRightLogical(b0 * (ushort)29 + g0 * (ushort)150 + r0 * (ushort)77 + round, 8);
            var l1 = Vector128.ShiftRightLogical(b1 * (ushort)29 + g1 * (ushort)150 + r1 * (ushort)77 + round, 8);
            Store(Vector128.Narrow(l0, l1), planes, l + x);
        }
    }

    /// <summary>Repeats the edge pixels into the two bytes next to each row end, planes 0…<paramref name="lastPlane"/> and luma.</summary>
    private void PadEdges(int y0, int y1, int lastPlane)
    {
        var planes = _planes;
        for (var p = 0; p < Planes; p++)
        {
            if (p > lastPlane && p != PlaneY)
            {
                continue;
            }

            for (var y = y0; y < y1; y++)
            {
                var o = Row(p, y);
                var first = planes[o];
                var last = planes[o + _width - 1];
                planes[o - 1] = first;
                planes[o - 2] = first;
                planes[o + _width] = last;
                planes[o + _width + 1] = last;
            }
        }
    }

    /// <summary>
    /// Noise of the luma plane (standard deviation estimate): median of |2c − l − r| over a sample of pixels,
    /// scaled for Gaussian noise. Horizontal only, so line-to-line stripes do not count as noise.
    /// </summary>
    private int EstimateNoise()
    {
        Array.Clear(_noiseHist);
        var planes = _planes;
        var count = 0;
        for (var y = 2; y < _height - 1; y += 4)
        {
            var o = Row(PlaneY, y);
            for (var x = 1; x < _width - 1; x += 3)
            {
                var i = o + x;
                var d = 2 * planes[i] - planes[i - 1] - planes[i + 1];
                _noiseHist[d < 0 ? -d : d]++;
                count++;
            }
        }

        var half = count / 2;
        var acc = 0;
        for (var v = 0; v < _noiseHist.Length; v++)
        {
            acc += _noiseHist[v];
            if (acc > half)
            {
                // sigma ≈ 1.4826 · median / sqrt(6)
                return Math.Max(NoiseFloor, (v * 155 + 128) >> 8);
            }
        }

        return NoiseFloor;
    }

    /// <summary>
    /// Keeps the even lines; an odd line is rebuilt from its neighbours where it lies outside both of them by more
    /// than about twice the noise over 5 pixels in a row (line-to-line stripes of an interlaced picture). The
    /// rebuilt pixel follows the edge direction (−1, 0, +1) with the smallest difference between the lines, and
    /// is blended in gradually between one and two times the threshold, so the decision does not flicker.
    /// </summary>
    private void Deinterlace(int sigma)
    {
        // Mean of (c − u)(c − d) is σ² for noise and A² for stripes of amplitude A; 5 pixels, A > 2σ.
        var threshold = 20 * sigma * sigma + 80;
        var scaleQ16 = (int)(((256L << 16) + threshold - 1) / threshold); // rounded up: twice the threshold gives 256
        var planes = _planes;
        var product = _product;
        var zeroInt = Vector128<int>.Zero;
        var thresholdV = Vector128.Create(threshold);
        var scaleV = Vector128.Create(scaleQ16);
        var fullV = Vector128.Create(256);

        for (var y = 1; y + 1 < _height; y += 2)
        {
            var lu = Row(PlaneY, y - 1);
            var lc = Row(PlaneY, y);
            var ld = Row(PlaneY, y + 1);
            for (var x = 0; x < _vectorWidth; x += 16)
            {
                var (c0, c1) = Vector128.Widen(Load(planes, lc + x));
                var (u0, u1) = Vector128.Widen(Load(planes, lu + x));
                var (d0, d1) = Vector128.Widen(Load(planes, ld + x));
                var (a00, a01) = Vector128.Widen(c0.AsInt16() - u0.AsInt16());
                var (b00, b01) = Vector128.Widen(c0.AsInt16() - d0.AsInt16());
                var (a10, a11) = Vector128.Widen(c1.AsInt16() - u1.AsInt16());
                var (b10, b11) = Vector128.Widen(c1.AsInt16() - d1.AsInt16());
                Store(a00 * b00, product, Margin + x);
                Store(a01 * b01, product, Margin + x + 4);
                Store(a10 * b10, product, Margin + x + 8);
                Store(a11 * b11, product, Margin + x + 12);
            }

            product[Margin - 2] = 0;
            product[Margin - 1] = 0;
            product[Margin + _width] = 0;
            product[Margin + _width + 1] = 0;

            var changed = false;
            for (var x = 0; x < _vectorWidth; x += 16)
            {
                var w0 = Weight(Margin + x);
                var w1 = Weight(Margin + x + 4);
                var w2 = Weight(Margin + x + 8);
                var w3 = Weight(Margin + x + 12);
                var wLow = Vector128.Narrow(w0, w1).AsUInt16();
                var wHigh = Vector128.Narrow(w2, w3).AsUInt16();
                if ((wLow | wHigh) == Vector128<ushort>.Zero)
                {
                    continue;
                }

                // Edge direction: the upper line shifted by +d against the lower line shifted by −d.
                var cost0 = AbsDiff(Load(planes, lu + x), Load(planes, ld + x));
                var costA = AbsDiff(Load(planes, lu + x - 1), Load(planes, ld + x + 1));
                var costB = AbsDiff(Load(planes, lu + x + 1), Load(planes, ld + x - 1));
                var useA = Vector128.LessThan(costA, cost0);
                var useB = Vector128.LessThan(costB, Vector128.Min(cost0, costA));
                for (var p = PlaneB; p <= PlaneR; p++)
                {
                    var up = Row(p, y - 1) + x;
                    var cur = Row(p, y) + x;
                    var down = Row(p, y + 1) + x;
                    var straight = Average(Load(planes, up), Load(planes, down));
                    var left = Average(Load(planes, up - 1), Load(planes, down + 1));
                    var right = Average(Load(planes, up + 1), Load(planes, down - 1));
                    var rebuilt = Vector128.ConditionalSelect(useB, right, Vector128.ConditionalSelect(useA, left, straight));
                    Store(Blend(Load(planes, cur), rebuilt, wLow, wHigh), planes, cur);
                }

                changed = true;
            }

            if (changed)
            {
                ComputeLuma(y);
                PadEdges(y, y + 1, PlaneR);
            }
        }

        return;

        // Weight of the rebuilt pixel, 0…256, for 4 pixels: 0 up to the threshold, 256 at twice the threshold.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        Vector128<int> Weight(int i)
        {
            var window = Load(product, i - 2) + Load(product, i - 1) + Load(product, i) + Load(product, i + 1) + Load(product, i + 2);
            var excess = Vector128.Min(Vector128.Max(window - thresholdV, zeroInt), thresholdV);
            return Vector128.Min(Vector128.ShiftRightArithmetic(excess * scaleV, 16), fullV);
        }
    }

    /// <summary>
    /// Recursive blend with the previous result. With m the median |luma change| of the frame, the weight of the
    /// previous result is <c>max</c> while the mean |luma change| over 3×3 stays within 1.8m + 2 and falls to 0 at
    /// 4m + 6, so moving objects keep no trail. Where the weight drops, the pixel is blended with its 3×3 blur, so
    /// a place an object has just left is not noisier than the still picture around it.
    /// </summary>
    private void Denoise(double strength, int sigma, bool isNewFrame)
    {
        if (isNewFrame)
        {
            if (!_hasPrevious)
            {
                Buffer.BlockCopy(_planes, 0, _previous, 0, _planes.Length);
                _hasPrevious = true;
                _hasBeforePrevious = false;
                return;
            }

            // The previous result becomes the reference; it is kept for redrawing this frame.
            (_beforePrevious, _previous) = (_previous, _beforePrevious);
            _hasBeforePrevious = true;
        }
        else if (!_hasBeforePrevious)
        {
            return;
        }

        var reference = _beforePrevious;
        var planes = _planes;
        var maxQ8 = (int)Math.Round(Math.Min(0.88, 0.9 * Math.Sqrt(strength)) * 256);
        // Change between frames of a still picture: median |Δ| (codec noise is larger in time than within a frame).
        // At most 3σ + 3, so a sudden change of light is not blended with the previous picture.
        var change = Math.Min(MedianChange(reference), 3 * sigma + 3);
        var t0 = 9 * ((18 * change + 5) / 10 + 2); // sum of |Δ| over 3×3
        var t1 = 9 * (4 * change + 6);
        var span = Math.Max(1, t1 - t0);
        // weight = (t1 − sum) · maxQ8 / span; the factor is Q8 so the product stays within 16 bits.
        var slopeQ8 = (ushort)Math.Max(1, Math.Round(maxQ8 * 256.0 / span));
        var t1V = Vector128.Create((short)t1);
        var spanV = Vector128.Create((short)span);
        var maxV = Vector128.Create((ushort)maxQ8);

        // Where the picture moves the temporal weight drops; there the pixel is blended with its 3×3 blur
        // (1 2 1) instead, up to 0.6·√strength, less when the frame has little noise.
        var spatialMax = 0.6 * Math.Sqrt(strength) * Math.Min(1.0, change / 4.0);
        var spatialFactor = (ushort)Math.Round(spatialMax * 256.0 * 256.0 / Math.Max(1, maxQ8));
        var useSpatial = spatialFactor > 0;
        var eight = Vector128.Create((ushort)8);

        // Horizontal 3-sums of |Δ| for the rows above, at and below the current one.
        var above = _sumRows[0];
        var current = _sumRows[1];
        var below = _sumRows[2];
        RowDiffSums(0, reference, current);
        Array.Copy(current, above, current.Length);
        int[] slot = [0, 1, 2];
        if (useSpatial)
        {
            RowBlurSums(0, 1);
            for (var p = 0; p < Planes; p++)
            {
                Array.Copy(_blurRows[1 * Planes + p], _blurRows[p], _stride);
            }
        }

        for (var y = 0; y < _height; y++)
        {
            var next = Math.Min(_height - 1, y + 1);
            RowDiffSums(next, reference, below);
            if (useSpatial)
            {
                RowBlurSums(next, slot[2]);
            }

            for (var x = 0; x < _vectorWidth; x += 16)
            {
                var wLow = Weight(Margin + x);
                var wHigh = Weight(Margin + x + 8);
                var sLow = Vector128.ShiftRightLogical((maxV - wLow) * spatialFactor, 8);
                var sHigh = Vector128.ShiftRightLogical((maxV - wHigh) * spatialFactor, 8);
                var spatial = useSpatial && (sLow | sHigh) != Vector128<ushort>.Zero;
                for (var p = 0; p < Planes; p++)
                {
                    var i = Row(p, y) + x;
                    var result = Blend(Load(planes, i), Load(reference, i), wLow, wHigh);
                    if (spatial)
                    {
                        ushort[] a = _blurRows[slot[0] * Planes + p], b = _blurRows[slot[1] * Planes + p], c = _blurRows[slot[2] * Planes + p];
                        var j = Margin + x;
                        var blur0 = Vector128.ShiftRightLogical(Load(a, j) + Load(b, j) + Load(b, j) + Load(c, j) + eight, 4);
                        var blur1 = Vector128.ShiftRightLogical(Load(a, j + 8) + Load(b, j + 8) + Load(b, j + 8) + Load(c, j + 8) + eight, 4);
                        result = Blend(result, Vector128.Narrow(blur0, blur1), sLow, sHigh);
                    }

                    Store(result, planes, i);
                }
            }

            (above, current, below) = (current, below, above);
            (slot[0], slot[1], slot[2]) = (slot[1], slot[2], slot[0]);
        }

        PadEdges(0, _height, PlaneR);
        if (isNewFrame)
        {
            Buffer.BlockCopy(planes, 0, _previous, 0, planes.Length);
        }

        return;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        Vector128<ushort> Weight(int i)
        {
            var sum = Load(above, i) + Load(current, i) + Load(below, i);
            var rest = Vector128.Min(Vector128.Max(t1V - sum.AsInt16(), Vector128<short>.Zero), spanV);
            return Vector128.Min(Vector128.ShiftRightLogical(rest.AsUInt16() * slopeQ8, 8), maxV);
        }
    }

    /// <summary>Horizontal 1-2-1 sums of row <paramref name="y"/> of every plane, into rotating slot <paramref name="slot"/>.</summary>
    private void RowBlurSums(int y, int slot)
    {
        var planes = _planes;
        for (var p = 0; p < Planes; p++)
        {
            var sums = _blurRows[slot * Planes + p];
            var o = Row(p, y);
            for (var x = 0; x < _vectorWidth; x += 16)
            {
                var (l0, l1) = Vector128.Widen(Load(planes, o + x - 1));
                var (c0, c1) = Vector128.Widen(Load(planes, o + x));
                var (r0, r1) = Vector128.Widen(Load(planes, o + x + 1));
                Store(l0 + c0 + c0 + r0, sums, Margin + x);
                Store(l1 + c1 + c1 + r1, sums, Margin + x + 8);
            }
        }
    }

    /// <summary>Median |luma − reference luma| over a sample of pixels.</summary>
    private int MedianChange(byte[] reference)
    {
        var hist = _noiseHist;
        Array.Clear(hist);
        var planes = _planes;
        var count = 0;
        for (var y = 1; y < _height; y += 4)
        {
            var o = Row(PlaneY, y);
            for (var x = 0; x < _width; x += 3)
            {
                hist[Math.Abs(planes[o + x] - reference[o + x])]++;
                count++;
            }
        }

        var acc = 0;
        for (var v = 0; v < 256; v++)
        {
            acc += hist[v];
            if (acc > count / 2)
            {
                return v;
            }
        }

        return 0;
    }

    /// <summary>Sums of 3 horizontal neighbours of |luma − reference luma| for row <paramref name="y"/>.</summary>
    private void RowDiffSums(int y, byte[] reference, ushort[] sums)
    {
        var planes = _planes;
        var diff = _byteRow;
        var o = Row(PlaneY, y);
        for (var x = 0; x < _vectorWidth; x += 16)
        {
            Store(AbsDiff(Load(planes, o + x), Load(reference, o + x)), diff, Margin + x);
        }

        diff[Margin - 1] = diff[Margin];
        diff[Margin + _width] = diff[Margin + _width - 1];
        for (var x = 0; x < _vectorWidth; x += 16)
        {
            var (l0, l1) = Vector128.Widen(Load(diff, Margin + x - 1));
            var (c0, c1) = Vector128.Widen(Load(diff, Margin + x));
            var (r0, r1) = Vector128.Widen(Load(diff, Margin + x + 1));
            Store(l0 + c0 + r0, sums, Margin + x);
            Store(l1 + c1 + r1, sums, Margin + x + 8);
        }
    }

    /// <summary>
    /// CLAHE 8×8 on luma: per tile a clipped cumulative histogram, bilinear between tile centres, mixed with the
    /// original by <paramref name="strength"/>. Curves are averaged over frames (new frame weight 1/4). Colour
    /// differences from luma scale with the luma ratio, at most 1.6×.
    /// </summary>
    private void ApplyClahe(double strength, bool isNewFrame)
    {
        var planes = _planes;
        int width = _width, height = _height;
        var tileW = Math.Max(1, (width + ClaheGrid - 1) / ClaheGrid);
        var tileH = Math.Max(1, (height + ClaheGrid - 1) / ClaheGrid);
        if (isNewFrame || !_hasClahe)
        {
            BuildClaheCurves(tileW, tileH, 1.2 + strength * 2.3);
        }

        for (var x = 0; x < width; x++)
        {
            var gx = (x + 0.5) / tileW - 0.5;
            var tx0 = Math.Clamp((int)Math.Floor(gx), 0, ClaheGrid - 1);
            _claheOffset0[x] = tx0 * ClaheBins;
            _claheOffset1[x] = Math.Min(ClaheGrid - 1, tx0 + 1) * ClaheBins;
            _claheFx[Margin + x] = (ushort)Math.Clamp((int)Math.Round((gx - tx0) * 256.0), 0, 256);
        }

        var mixQ8 = (ushort)Math.Round(strength * 256.0);
        var keepQ8 = (ushort)(256 - mixQ8);
        var luts = _claheLuts;
        var rowLut = _claheRowLut;
        var left = _byteRow;
        var right = _rightRow;
        var fxQ8 = _claheFx;
        var round = Vector128.Create((ushort)128);
        var builtFor = -1;
        for (var y = 0; y < height; y++)
        {
            // The curves change little from one row to the next: they are built for pairs of rows.
            var pair = y & ~1;
            var gy = (pair + 1.0) / tileH - 0.5;
            var ty0 = Math.Clamp((int)Math.Floor(gy), 0, ClaheGrid - 1);
            var ty1 = Math.Min(ClaheGrid - 1, ty0 + 1);
            var fy = (ushort)Math.Clamp((int)Math.Round((gy - ty0) * 256.0), 0, 256);
            var fy0 = (ushort)(256 - fy);
            var base0 = ty0 * ClaheGrid * ClaheBins;
            var base1 = ty1 * ClaheGrid * ClaheBins;

            // The 8 curves of this row: vertical blend of two tile rows, mixed with the original by strength.
            for (var i = builtFor == pair ? rowLut.Length : 0; i < rowLut.Length; i += 16)
            {
                var (a0, a1) = Vector128.Widen(Load(luts, base0 + i));
                var (b0, b1) = Vector128.Widen(Load(luts, base1 + i));
                var (v0, v1) = Vector128.Widen(Load(Identity, i));
                var m0 = Vector128.ShiftRightLogical(a0 * fy0 + b0 * fy + round, 8);
                var m1 = Vector128.ShiftRightLogical(a1 * fy0 + b1 * fy + round, 8);
                m0 = Vector128.ShiftRightLogical(v0 * keepQ8 + m0 * mixQ8 + round, 8);
                m1 = Vector128.ShiftRightLogical(v1 * keepQ8 + m1 * mixQ8 + round, 8);
                Store(Vector128.Narrow(m0, m1), rowLut, i);
            }

            builtFor = pair;

            // The two neighbouring curves for each pixel (the only per-pixel table reads), then the rest 16 at a time.
            var o = Row(PlaneY, y);
            ref var luma = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(planes), o);
            ref var lut = ref MemoryMarshal.GetArrayDataReference(rowLut);
            ref var offset0 = ref MemoryMarshal.GetArrayDataReference(_claheOffset0);
            ref var offset1 = ref MemoryMarshal.GetArrayDataReference(_claheOffset1);
            ref var leftRow = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(left), Margin);
            ref var rightRow = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(right), Margin);
            for (var x = 0; x < width; x++)
            {
                int v = Unsafe.Add(ref luma, x);
                Unsafe.Add(ref leftRow, x) = Unsafe.Add(ref lut, Unsafe.Add(ref offset0, x) + v);
                Unsafe.Add(ref rightRow, x) = Unsafe.Add(ref lut, Unsafe.Add(ref offset1, x) + v);
            }

            for (var x = 0; x < _vectorWidth; x += 16)
            {
                var j = Margin + x;
                var luma16 = Load(planes, o + x);
                var t = Blend(Load(left, j), Load(right, j), Load(fxQ8, j), Load(fxQ8, j + 8));
                var (v0, v1) = Vector128.Widen(luma16);
                var (t0, t1) = Vector128.Widen(t);
                var s0 = ColourScale(t0, v0);
                var s1 = ColourScale(t1, v1);
                for (var p = PlaneB; p <= PlaneR; p++)
                {
                    var i = Row(p, y) + x;
                    var (c0, c1) = Vector128.Widen(Load(planes, i));
                    var r0 = t0.AsInt16() + Vector128.ShiftRightArithmetic((c0.AsInt16() - v0.AsInt16()) * s0, 6);
                    var r1 = t1.AsInt16() + Vector128.ShiftRightArithmetic((c1.AsInt16() - v1.AsInt16()) * s1, 6);
                    Store(PackClamped(r0, r1), planes, i);
                }

                Store(t, planes, o + x);
            }
        }

        PadEdges(0, height, PlaneR);
    }

    /// <summary>(to + 16) / (from + 16) in Q6, at most 1.6 (102).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> ColourScale(Vector128<ushort> to, Vector128<ushort> from)
    {
        var sixteen = Vector128.Create(16);
        var (to0, to1) = Vector128.Widen(to);
        var (from0, from1) = Vector128.Widen(from);
        var r0 = Vector128.ConvertToSingle((to0.AsInt32() + sixteen) * 64) / Vector128.ConvertToSingle(from0.AsInt32() + sixteen);
        var r1 = Vector128.ConvertToSingle((to1.AsInt32() + sixteen) * 64) / Vector128.ConvertToSingle(from1.AsInt32() + sixteen);
        var max = Vector128.Create(102f);
        var s0 = Vector128.ConvertToInt32(Vector128.Min(r0, max));
        var s1 = Vector128.ConvertToInt32(Vector128.Min(r1, max));
        return Vector128.Narrow(s0, s1);
    }

    private void BuildClaheCurves(int tileW, int tileH, double clipFactor)
    {
        var planes = _planes;
        for (var ty = 0; ty < ClaheGrid; ty++)
        {
            var y0 = ty * tileH;
            var y1 = Math.Min(_height, y0 + tileH);
            for (var tx = 0; tx < ClaheGrid; tx++)
            {
                var x0 = tx * tileW;
                var x1 = Math.Min(_width, x0 + tileW);
                Array.Clear(_hist);

                // Every second pixel of every second row: the curves are averaged over frames anyway.
                var count = 0;
                for (var y = y0; y < y1; y += 2)
                {
                    var o = Row(PlaneY, y);
                    for (var x = x0; x < x1; x += 2)
                    {
                        _hist[planes[o + x]]++;
                        count++;
                    }
                }

                count = Math.Max(1, count);
                var clip = Math.Max(1, (int)Math.Round(clipFactor * count / ClaheBins));
                var excess = 0;
                for (var i = 0; i < ClaheBins; i++)
                {
                    if (_hist[i] > clip)
                    {
                        excess += _hist[i] - clip;
                        _hist[i] = clip;
                    }
                }

                var add = excess / ClaheBins;
                var rest = excess % ClaheBins;
                var lutBase = (ty * ClaheGrid + tx) * ClaheBins;
                var cdf = 0;
                for (var i = 0; i < ClaheBins; i++)
                {
                    cdf += _hist[i] + add + (i < rest ? 1 : 0);
                    var mappedQ8 = (int)((long)cdf * 255 * 256 / count);
                    var k = lutBase + i;
                    _claheSmoothQ8[k] = _hasClahe ? _claheSmoothQ8[k] + ((mappedQ8 - _claheSmoothQ8[k]) >> 2) : mappedQ8;
                    _claheLuts[k] = (byte)Math.Clamp((_claheSmoothQ8[k] + 128) >> 8, 0, 255);
                }
            }
        }

        _hasClahe = true;
    }

    /// <summary>
    /// Unsharp mask on luma: detail = luma − 3×3 blur (1 2 1); the part above 1.5σ + 1 is added with a gain up to
    /// 3, and the result may pass the 3×3 range by at most a quarter of it. The same change goes to B, G and R.
    /// </summary>
    private void Sharpen(double sharpness)
    {
        var sigma = EstimateNoise();
        var core = Vector128.Create((short)(3 * sigma / 2 + 1));
        var gain = (ushort)Math.Round(sharpness * MaxSharpenGainQ6);
        var planes = _planes;
        var eight = Vector128.Create((ushort)8);
        var zero = Vector128<short>.Zero;

        // Per row: horizontal 1-2-1 sum, minimum and maximum of 3 — for the rows above, at and below.
        int[] index = [0, 1, 2];
        RowShape(0, 1);
        Array.Copy(_sumRows[1], _sumRows[0], _stride);
        Array.Copy(_minRows[1], _minRows[0], _stride);
        Array.Copy(_maxRows[1], _maxRows[0], _stride);
        for (var y = 0; y < _height; y++)
        {
            RowShape(Math.Min(_height - 1, y + 1), index[2]);
            ushort[] sumA = _sumRows[index[0]], sumB = _sumRows[index[1]], sumC = _sumRows[index[2]];
            byte[] minA = _minRows[index[0]], minB = _minRows[index[1]], minC = _minRows[index[2]];
            byte[] maxA = _maxRows[index[0]], maxB = _maxRows[index[1]], maxC = _maxRows[index[2]];
            var o = Row(PlaneY, y);
            for (var x = 0; x < _vectorWidth; x += 16)
            {
                var i = Margin + x;
                var min = Vector128.Min(Load(minA, i), Vector128.Min(Load(minB, i), Load(minC, i)));
                var max = Vector128.Max(Load(maxA, i), Vector128.Max(Load(maxB, i), Load(maxC, i)));
                var overshoot = Vector128.ShiftRightLogical(max - min, 2);
                var (min0, min1) = Vector128.Widen(min);
                var (max0, max1) = Vector128.Widen(max);
                var (over0, over1) = Vector128.Widen(overshoot);
                var (e0, e1) = Vector128.Widen(Load(planes, o + x));
                var delta0 = Delta(e0.AsInt16(), Load(sumA, i), Load(sumB, i), Load(sumC, i),
                    (min0 - over0).AsInt16(), (max0 + over0).AsInt16());
                var delta1 = Delta(e1.AsInt16(), Load(sumA, i + 8), Load(sumB, i + 8), Load(sumC, i + 8),
                    (min1 - over1).AsInt16(), (max1 + over1).AsInt16());
                for (var p = PlaneB; p <= PlaneR; p++)
                {
                    var c = Row(p, y) + x;
                    var (c0, c1) = Vector128.Widen(Load(planes, c));
                    Store(PackClamped(c0.AsInt16() + delta0, c1.AsInt16() + delta1), planes, c);
                }
            }

            (index[0], index[1], index[2]) = (index[1], index[2], index[0]);
        }

        return;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        Vector128<short> Delta(Vector128<short> e, Vector128<ushort> a, Vector128<ushort> b, Vector128<ushort> c,
            Vector128<short> low, Vector128<short> high)
        {
            var blur = Vector128.ShiftRightLogical(a + b + b + c + eight, 4).AsInt16();
            var detail = e - blur;
            var excess = Vector128.Max(Vector128.Abs(detail) - core, zero);
            var boost = Vector128.ShiftRightLogical(excess.AsUInt16() * gain, 6).AsInt16();
            boost = Vector128.ConditionalSelect(Vector128.LessThan(detail, zero), zero - boost, boost);
            // e is inside low…high, so the limit never moves a pixel the wrong way.
            return Vector128.Min(Vector128.Max(e + boost, low), high) - e;
        }
    }

    private void RowShape(int y, int slot)
    {
        var planes = _planes;
        var sum = _sumRows[slot];
        var min = _minRows[slot];
        var max = _maxRows[slot];
        var o = Row(PlaneY, y);
        for (var x = 0; x < _vectorWidth; x += 16)
        {
            var l = Load(planes, o + x - 1);
            var c = Load(planes, o + x);
            var r = Load(planes, o + x + 1);
            Store(Vector128.Min(l, Vector128.Min(c, r)), min, Margin + x);
            Store(Vector128.Max(l, Vector128.Max(c, r)), max, Margin + x);
            var (l0, l1) = Vector128.Widen(l);
            var (c0, c1) = Vector128.Widen(c);
            var (r0, r1) = Vector128.Widen(r);
            Store(l0 + c0 + c0 + r0, sum, Margin + x);
            Store(l1 + c1 + c1 + r1, sum, Margin + x + 8);
        }
    }
}
