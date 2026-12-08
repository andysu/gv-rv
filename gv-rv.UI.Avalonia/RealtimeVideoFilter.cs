namespace GvRv.UI;

/// <summary>
/// Stateful realtime CCTV luminance-channel enhancement pipeline:
/// 1. Row-wise banding removal + adaptive deinterlacing (horizontal stripes).
/// 2. Temporal 3D DNR + exposure deflicker (inter-frame noise and flicker reduction).
/// 3. Fast 8x8 CLAHE local contrast + global shadow/contrast/brightness LUT.
/// 4. Post-CLAHE contour sharpening with edge gate (sharpens edges, ignores flat noise).
/// </summary>
public sealed class RealtimeVideoFilter
{
    private const int ClaheGrid = 8;
    private const int ClaheBins = 256;

    private byte[] _origLuma = [];
    private byte[] _luma = [];
    private byte[] _workLuma = [];
    private byte[] _prevLuma = [];
    private int[] _rowMean = [];
    private int[] _rowPrefix = [];
    private int[] _claheX0 = [];
    private int[] _claheX1 = [];
    private int[] _claheFxQ8 = [];
    private readonly byte[] _claheLuts = new byte[ClaheGrid * ClaheGrid * ClaheBins];
    private readonly int[] _hist = new int[ClaheBins];
    private readonly byte[] _globalLut = new byte[256];

    private int _lastWidth;
    private int _lastHeight;
    private bool _hasPrev;
    private int _emaMean = -1;

    public void ResetTemporalState()
    {
        _hasPrev = false;
        _emaMean = -1;
    }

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
        if (options.IsIdentity)
        {
            if (isNewFrame)
            {
                ResetTemporalState();
            }

            FramePixels.Bgr24ToBgra(source, sourceStride, destination, destinationStride, width, height);
            return;
        }

        if (width <= 0 || height <= 0)
        {
            return;
        }

        var useAdvancedPipeline =
            options.Deinterlace ||
            options.TemporalDnr > 1e-4 ||
            options.LocalContrast > 1e-4 ||
            options.Sharpness > 1e-4;

        if (!useAdvancedPipeline)
        {
            if (isNewFrame)
            {
                ResetTemporalState();
            }

            FramePixels.Bgr24ToBgra(source, sourceStride, destination, destinationStride, width, height, options);
            return;
        }

        EnsureBuffers(width, height);
        var pixelCount = width * height;

        ExtractLuma(source, sourceStride, width, height, _origLuma);
        Buffer.BlockCopy(_origLuma, 0, _luma, 0, pixelCount);

        if (options.Deinterlace)
        {
            RemoveHorizontalBandingAndDeinterlace(_luma, _workLuma, width, height);
            (_luma, _workLuma) = (_workLuma, _luma);
        }

        if (options.TemporalDnr > 1e-4)
        {
            ApplyTemporalDnrAndDeflicker(_luma, pixelCount, options.TemporalDnr, isNewFrame);
        }
        else if (isNewFrame)
        {
            ResetTemporalState();
        }

        if (options.LocalContrast > 1e-4)
        {
            ApplyClahe(_luma, _workLuma, width, height, options.LocalContrast);
            (_luma, _workLuma) = (_workLuma, _luma);
        }

        BuildGlobalLut(options);
        for (var i = 0; i < pixelCount; i++)
        {
            _luma[i] = _globalLut[_luma[i]];
        }

        if (options.Smoothness > 1e-4)
        {
            ApplySmooth(_luma, _workLuma, width, height, options.Smoothness);
            (_luma, _workLuma) = (_workLuma, _luma);
        }

        if (options.Sharpness > 1e-4)
        {
            ApplyContourSharpening(_luma, _workLuma, width, height, options.Sharpness);
            (_luma, _workLuma) = (_workLuma, _luma);
        }

        ReconstructBgra(source, sourceStride, destination, destinationStride, width, height, _origLuma, _luma);
    }

    private void EnsureBuffers(int width, int height)
    {
        var pixelCount = width * height;
        if (_luma.Length < pixelCount)
        {
            _origLuma = new byte[pixelCount];
            _luma = new byte[pixelCount];
            _workLuma = new byte[pixelCount];
            _prevLuma = new byte[pixelCount];
        }

        if (_rowMean.Length < height)
        {
            _rowMean = new int[height];
            _rowPrefix = new int[height + 1];
        }

        if (_claheX0.Length < width)
        {
            _claheX0 = new int[width];
            _claheX1 = new int[width];
            _claheFxQ8 = new int[width];
        }

        if (width != _lastWidth || height != _lastHeight)
        {
            _lastWidth = width;
            _lastHeight = height;
            ResetTemporalState();
        }
    }

    private static void ExtractLuma(ReadOnlySpan<byte> source, int sourceStride, int width, int height, byte[] luma)
    {
        var idx = 0;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 3);
            for (int x = 0, s = 0; x < width; x++, s += 3)
            {
                luma[idx++] = (byte)((29 * row[s] + 150 * row[s + 1] + 77 * row[s + 2] + 128) >> 8);
            }
        }
    }

    private void RemoveHorizontalBandingAndDeinterlace(byte[] src, byte[] dst, int width, int height)
    {
        // 1. Row-wise mean banding removal (fixes 50Hz hum / analog horizontal stripes of 1..12 px height).
        _rowPrefix[0] = 0;
        for (var y = 0; y < height; y++)
        {
            var sum = 0;
            var rowStart = y * width;
            for (var x = 0; x < width; x++)
            {
                sum += src[rowStart + x];
            }

            var mean = sum / width;
            _rowMean[y] = mean;
            _rowPrefix[y + 1] = _rowPrefix[y] + mean;
        }

        const int BandRadius = 10;
        const int MaxBandCorrection = 28;
        const int DeinterlaceThreshold = 6;

        for (var y = 0; y < height; y++)
        {
            var y0 = Math.Max(0, y - BandRadius);
            var y1 = Math.Min(height - 1, y + BandRadius);
            var smoothMean = (_rowPrefix[y1 + 1] - _rowPrefix[y0]) / (y1 - y0 + 1);
            var bandOffset = Math.Clamp(_rowMean[y] - smoothMean, -MaxBandCorrection, MaxBandCorrection);

            var rowStart = y * width;
            var upStart = (y > 0 ? y - 1 : 0) * width;
            var downStart = (y + 1 < height ? y + 1 : height - 1) * width;

            var upBand = Math.Clamp(_rowMean[y > 0 ? y - 1 : 0] - smoothMean, -MaxBandCorrection, MaxBandCorrection);
            var downBand = Math.Clamp(_rowMean[y + 1 < height ? y + 1 : height - 1] - smoothMean, -MaxBandCorrection, MaxBandCorrection);

            for (var x = 0; x < width; x++)
            {
                var c = ClampByte(src[rowStart + x] - bandOffset);
                var u = ClampByte(src[upStart + x] - upBand);
                var d = ClampByte(src[downStart + x] - downBand);

                // 2. Motion-adaptive vertical combing check on band-corrected rows.
                var avgV = (u + d + 1) >> 1;
                var diffCenter = c - avgV;
                if (diffCenter < 0) diffCenter = -diffCenter;
                var diffVert = u - d;
                if (diffVert < 0) diffVert = -diffVert;
                if (diffCenter > DeinterlaceThreshold && diffCenter > diffVert)
                {
                    c = (byte)avgV;
                }

                dst[rowStart + x] = c;
            }
        }
    }

    private void ApplyTemporalDnrAndDeflicker(byte[] luma, int pixelCount, double strength, bool isNewFrame)
    {
        var sum = 0L;
        for (var i = 0; i < pixelCount; i++)
        {
            sum += luma[i];
        }

        var frameMean = (int)(sum / pixelCount);

        if (!_hasPrev)
        {
            if (isNewFrame)
            {
                Buffer.BlockCopy(luma, 0, _prevLuma, 0, pixelCount);
                _emaMean = frameMean;
                _hasPrev = true;
            }

            return;
        }

        // Deflicker: stabilize global illumination jumps across frames.
        var targetMean = _emaMean < 0 ? frameMean : (_emaMean * 3 + frameMean + 2) >> 2;
        var flickerDelta = Math.Clamp(targetMean - frameMean, -20, 20);
        var motionThreshold = 10 + (int)Math.Round(strength * 22.0);
        var blendMaxQ8 = (int)Math.Round(strength * 200.0); // up to ~78% temporal weight for static noise
        Span<int> weightByDiff = stackalloc int[motionThreshold + 1];
        for (var d = 0; d <= motionThreshold; d++)
        {
            weightByDiff[d] = blendMaxQ8 * (motionThreshold - d) / motionThreshold;
        }

        for (var i = 0; i < pixelCount; i++)
        {
            var curr = ClampByte(luma[i] + flickerDelta);
            var prev = _prevLuma[i];
            var diff = curr - prev;
            if (diff < 0) diff = -diff;

            if (diff <= motionThreshold)
            {
                var wPrevQ8 = weightByDiff[diff];
                curr = (byte)((prev * wPrevQ8 + curr * (256 - wPrevQ8) + 128) >> 8);
            }

            luma[i] = curr;
            if (isNewFrame)
            {
                _prevLuma[i] = curr;
            }
        }

        if (isNewFrame)
        {
            _emaMean = targetMean;
        }
    }

    private void ApplyClahe(byte[] src, byte[] dst, int width, int height, double strength)
    {
        var tileW = Math.Max(1, (width + ClaheGrid - 1) / ClaheGrid);
        var tileH = Math.Max(1, (height + ClaheGrid - 1) / ClaheGrid);
        var clipFactor = 1.5 + strength * 2.5; // 1.5x .. 4.0x histogram clip limit

        for (var ty = 0; ty < ClaheGrid; ty++)
        {
            var y0 = ty * tileH;
            var y1 = Math.Min(height, y0 + tileH);
            for (var tx = 0; tx < ClaheGrid; tx++)
            {
                var x0 = tx * tileW;
                var x1 = Math.Min(width, x0 + tileW);
                var count = Math.Max(1, (x1 - x0) * (y1 - y0));

                Array.Clear(_hist);
                for (var y = y0; y < y1; y++)
                {
                    var rowStart = y * width;
                    for (var x = x0; x < x1; x++)
                    {
                        _hist[src[rowStart + x]]++;
                    }
                }

                var clipLimit = Math.Max(1, (int)Math.Round(clipFactor * count / ClaheBins));
                var excess = 0;
                for (var i = 0; i < ClaheBins; i++)
                {
                    if (_hist[i] > clipLimit)
                    {
                        excess += _hist[i] - clipLimit;
                        _hist[i] = clipLimit;
                    }
                }

                var redist = excess / ClaheBins;
                var rem = excess % ClaheBins;
                for (var i = 0; i < ClaheBins; i++)
                {
                    _hist[i] += redist + (i < rem ? 1 : 0);
                }

                var lutBase = (ty * ClaheGrid + tx) * ClaheBins;
                var cdf = 0;
                var cdfMin = -1;
                for (var i = 0; i < ClaheBins; i++)
                {
                    cdf += _hist[i];
                    if (cdf > 0 && cdfMin < 0)
                    {
                        cdfMin = cdf;
                    }

                    var denom = Math.Max(1, count - Math.Max(0, cdfMin));
                    var mapped = cdf <= 0 ? 0 : (int)Math.Round((cdf - cdfMin) * 255.0 / denom);
                    _claheLuts[lutBase + i] = (byte)Math.Clamp(mapped, 0, 255);
                }
            }
        }

        var mixQ8 = (int)Math.Round(Math.Clamp(strength, 0.0, 1.0) * 256.0);
        var invMixQ8 = 256 - mixQ8;
        for (var x = 0; x < width; x++)
        {
            var gx = ((x + 0.5) / tileW) - 0.5;
            var tx0 = Math.Clamp((int)Math.Floor(gx), 0, ClaheGrid - 1);
            _claheX0[x] = tx0;
            _claheX1[x] = Math.Min(ClaheGrid - 1, tx0 + 1);
            _claheFxQ8[x] = Math.Clamp((int)Math.Round((gx - tx0) * 256.0), 0, 256);
        }

        for (var y = 0; y < height; y++)
        {
            var gy = ((y + 0.5) / tileH) - 0.5;
            var ty0 = Math.Clamp((int)Math.Floor(gy), 0, ClaheGrid - 1);
            var ty1 = Math.Min(ClaheGrid - 1, ty0 + 1);
            var fyQ8 = Math.Clamp((int)Math.Round((gy - ty0) * 256.0), 0, 256);
            var invFyQ8 = 256 - fyQ8;

            var rowBase0 = ty0 * ClaheGrid;
            var rowBase1 = ty1 * ClaheGrid;
            var rowStart = y * width;

            for (var x = 0; x < width; x++)
            {
                var tx0 = _claheX0[x];
                var tx1 = _claheX1[x];
                var fxQ8 = _claheFxQ8[x];
                var invFxQ8 = 256 - fxQ8;

                var v = src[rowStart + x];
                var c00 = _claheLuts[(rowBase0 + tx0) * ClaheBins + v];
                var c10 = _claheLuts[(rowBase0 + tx1) * ClaheBins + v];
                var c01 = _claheLuts[(rowBase1 + tx0) * ClaheBins + v];
                var c11 = _claheLuts[(rowBase1 + tx1) * ClaheBins + v];

                var top = (c00 * invFxQ8 + c10 * fxQ8) >> 8;
                var bot = (c01 * invFxQ8 + c11 * fxQ8) >> 8;
                var claheVal = (top * invFyQ8 + bot * fyQ8) >> 8;

                dst[rowStart + x] = (byte)((v * invMixQ8 + claheVal * mixQ8 + 128) >> 8);
            }
        }
    }

    private void BuildGlobalLut(VideoAdjustOptions options)
    {
        var contrast = Math.Clamp(options.Contrast, 0.5, 2.0);
        var brightness = Math.Clamp(options.Brightness, -0.5, 0.5);
        var shadows = Math.Clamp(options.Shadows, 0.0, 1.0);
        var gamma = 1.0 / (1.0 + shadows * 1.35);

        for (var i = 0; i < 256; i++)
        {
            var v = i / 255.0;
            if (shadows > 1e-4 && v > 0.0)
            {
                v = Math.Pow(v, gamma);
            }

            var normalized = (v - 0.5) * contrast + 0.5 + brightness;
            _globalLut[i] = (byte)Math.Clamp(Math.Round(normalized * 255.0), 0, 255);
        }
    }

    private static void ApplySmooth(byte[] src, byte[] dst, int width, int height, double smoothness)
    {
        var wCenter = (int)Math.Round((1.0 - 0.60 * Math.Clamp(smoothness, 0.0, 1.0)) * 256.0);
        var wNeighbor = 256 - wCenter;

        for (var y = 0; y < height; y++)
        {
            var rowStart = y * width;
            var upStart = (y > 0 ? y - 1 : 0) * width;
            var downStart = (y + 1 < height ? y + 1 : height - 1) * width;

            for (var x = 0; x < width; x++)
            {
                var l = src[rowStart + (x > 0 ? x - 1 : 0)];
                var r = src[rowStart + (x + 1 < width ? x + 1 : width - 1)];
                var u = src[upStart + x];
                var d = src[downStart + x];
                var avg4 = (l + r + u + d + 2) >> 2;
                dst[rowStart + x] = (byte)((src[rowStart + x] * wCenter + avg4 * wNeighbor + 128) >> 8);
            }
        }
    }

    private static void ApplyContourSharpening(byte[] src, byte[] dst, int width, int height, double sharpness)
    {
        // Edge-gated unsharp mask on enhanced luminance: amplifies real object contours without boosting flat noise.
        var gainQ8 = (int)Math.Round(Math.Clamp(sharpness, 0.0, 1.0) * 280.0);
        const int EdgeGate = 14;

        for (var y = 0; y < height; y++)
        {
            var rowStart = y * width;
            var upStart = (y > 0 ? y - 1 : 0) * width;
            var downStart = (y + 1 < height ? y + 1 : height - 1) * width;

            for (var x = 0; x < width; x++)
            {
                var c = src[rowStart + x];
                var l = src[rowStart + (x > 0 ? x - 1 : 0)];
                var r = src[rowStart + (x + 1 < width ? x + 1 : width - 1)];
                var u = src[upStart + x];
                var d = src[downStart + x];

                var edge = (l >= r ? l - r : r - l) + (u >= d ? u - d : d - u);
                if (edge <= EdgeGate)
                {
                    dst[rowStart + x] = (byte)c;
                    continue;
                }

                var lap = (c << 2) - (l + r + u + d);
                dst[rowStart + x] = ClampByte(c + ((lap * gainQ8) >> 8));
            }
        }
    }

    private static void ReconstructBgra(
        ReadOnlySpan<byte> source,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        int width,
        int height,
        byte[] oldLuma,
        byte[] newLuma)
    {
        var idx = 0;
        for (var y = 0; y < height; y++)
        {
            var src = source.Slice(y * sourceStride, width * 3);
            var dst = destination.Slice(y * destinationStride, width * 4);
            for (int x = 0, s = 0, d = 0; x < width; x++, s += 3, d += 4, idx++)
            {
                int oldY = oldLuma[idx];
                int newY = newLuma[idx];

                if (oldY < 8)
                {
                    var delta = newY - oldY;
                    dst[d] = ClampByte(src[s] + delta);
                    dst[d + 1] = ClampByte(src[s + 1] + delta);
                    dst[d + 2] = ClampByte(src[s + 2] + delta);
                }
                else
                {
                    var scaleQ8 = Math.Min(768, (newY << 8) / oldY);
                    var residual = newY - ((oldY * scaleQ8) >> 8);
                    dst[d] = ClampByte(((src[s] * scaleQ8) >> 8) + residual);
                    dst[d + 1] = ClampByte(((src[s + 1] * scaleQ8) >> 8) + residual);
                    dst[d + 2] = ClampByte(((src[s + 2] * scaleQ8) >> 8) + residual);
                }

                dst[d + 3] = 0xFF;
            }
        }
    }

    private static byte ClampByte(int value) => (uint)value <= 255u ? (byte)value : value < 0 ? (byte)0 : (byte)255;
}
