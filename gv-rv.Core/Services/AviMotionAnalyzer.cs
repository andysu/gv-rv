using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Analyzes GeoVision AVI segments by decoding sampled keyframes via Windows VFW (msvfw32.dll)
/// and caching detected motion intervals on disk.
/// </summary>
public sealed class AviMotionAnalyzer
{
    private const uint AviFlagKeyframe = 0x00000010u;

    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        WriteIndented = false
    };

    private readonly string _cacheDirectory;
    private readonly AviRepairService? _repairService;
    private readonly Func<AviVideoFormat, IVideoKeyframeSession?> _sessionFactory;

    public AviMotionAnalyzer(
        AviRepairService? repairService = null,
        string? cacheDirectory = null,
        Func<AviVideoFormat, IVideoKeyframeSession?>? sessionFactory = null)
    {
        _repairService = repairService;
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "gv-rv",
                "motion-cache")
            : cacheDirectory;
        _sessionFactory = sessionFactory ?? CreateDefaultVfwSession;
    }

    public readonly record struct AviVideoFormat(
        uint HandlerFourCc,
        uint CompressionFourCc,
        int Width,
        int Height,
        double Fps,
        byte[] StrfBytes);

    public readonly record struct AviKeyframeEntry(
        long PayloadOffset,
        int PayloadSize,
        double TimestampSeconds);

    public sealed record AviKeyframePlan(
        AviVideoFormat Format,
        IReadOnlyList<AviKeyframeEntry> Keyframes);

    public interface IVideoKeyframeSession : IDisposable
    {
        int OutputStride { get; }
        bool TryDecodeBgr24(ReadOnlySpan<byte> compressedFrame, Span<byte> outputBgr24);
    }

    public async Task<SegmentMotionResult> AnalyzeSegmentAsync(
        ArchiveSegment segment,
        DateTime effectiveEndTime,
        MotionDetectionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(segment);
        options ??= new MotionDetectionOptions();

        var sourcePath = segment.FilePath;
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            return new SegmentMotionResult(sourcePath, segment.CameraId, segment.StartTime, effectiveEndTime, Array.Empty<MotionInterval>(), 0);
        }

        var info = AviRepairService.ResolveRecording(sourcePath);
        if (TryLoadCache(sourcePath, info.Length, info.LastWriteTimeUtc.Ticks, segment, effectiveEndTime, out var cached))
        {
            return cached;
        }

        var playablePath = _repairService is not null
            ? await _repairService.EnsurePlayablePathAsync(sourcePath, cancellationToken).ConfigureAwait(false)
            : sourcePath;

        var result = await Task.Run(
            () => AnalyzeCore(playablePath, sourcePath, info.Length, info.LastWriteTimeUtc.Ticks, segment, effectiveEndTime, options, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        return result;
    }

    public static AviKeyframePlan? ReadKeyframePlan(Stream stream, long fileLength, double minSampleStepSeconds = 1.0)
    {
        if (fileLength < 24)
        {
            return null;
        }

        stream.Position = 0;
        var header12 = new byte[12];
        if (stream.Read(header12, 0, 12) < 12)
        {
            return null;
        }

        if (Encoding.ASCII.GetString(header12, 0, 4) != "RIFF" ||
            Encoding.ASCII.GetString(header12, 8, 4) != "AVI ")
        {
            return null;
        }

        uint usPerFrame = 40000;
        uint handler = 0;
        double fps = 25.0;
        byte[]? strfBytes = null;
        var isReadingVideoStream = false;
        long moviDataStart = 0;
        long idx1Offset = 0;
        int idx1Size = 0;

        var hdrBuf = new byte[8];
        var fourCcBuf = new byte[4];

        while (stream.Position + 8 <= fileLength)
        {
            if (stream.Read(hdrBuf, 0, 8) < 8)
            {
                break;
            }

            var chunkId = Encoding.ASCII.GetString(hdrBuf, 0, 4);
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(hdrBuf.AsSpan(4, 4));
            var payloadStart = stream.Position;

            if (chunkId == "LIST")
            {
                if (stream.Read(fourCcBuf, 0, 4) < 4)
                {
                    break;
                }

                var listType = Encoding.ASCII.GetString(fourCcBuf, 0, 4);
                if (listType is "hdrl" or "strl")
                {
                    if (listType == "strl")
                    {
                        isReadingVideoStream = false;
                    }
                    continue;
                }

                if (listType == "movi")
                {
                    moviDataStart = payloadStart + 4;
                }
            }
            else if (chunkId == "avih" && chunkSize >= 40)
            {
                var avih = new byte[40];
                if (stream.Read(avih, 0, 40) == 40)
                {
                    usPerFrame = BinaryPrimitives.ReadUInt32LittleEndian(avih.AsSpan(0, 4));
                    if (usPerFrame > 0)
                    {
                        fps = 1_000_000.0 / usPerFrame;
                    }
                }
            }
            else if (chunkId == "strh" && chunkSize >= 32)
            {
                var strh = new byte[32];
                if (stream.Read(strh, 0, 32) == 32)
                {
                    var fccType = Encoding.ASCII.GetString(strh, 0, 4);
                    isReadingVideoStream = fccType == "vids";
                    if (isReadingVideoStream && handler == 0)
                    {
                        handler = BinaryPrimitives.ReadUInt32LittleEndian(strh.AsSpan(4, 4));
                        var scale = BinaryPrimitives.ReadUInt32LittleEndian(strh.AsSpan(20, 4));
                        var rate = BinaryPrimitives.ReadUInt32LittleEndian(strh.AsSpan(24, 4));
                        if (scale > 0 && rate > 0)
                        {
                            fps = (double)rate / scale;
                        }
                    }
                }
            }
            else if (chunkId == "strf" && isReadingVideoStream && strfBytes is null && chunkSize >= 40 && chunkSize <= 65536)
            {
                strfBytes = new byte[chunkSize];
                if (stream.Read(strfBytes, 0, (int)chunkSize) != (int)chunkSize)
                {
                    strfBytes = null;
                }
            }
            else if (chunkId == "idx1" && chunkSize >= 16)
            {
                idx1Offset = payloadStart;
                idx1Size = (int)Math.Min(chunkSize, int.MaxValue);
            }

            var next = payloadStart + chunkSize + (chunkSize & 1);
            if (next <= payloadStart || next > fileLength)
            {
                break;
            }
            stream.Position = next;
        }

        if (strfBytes is null || strfBytes.Length < 40 || moviDataStart <= 0 || idx1Offset <= 0 || idx1Size < 16)
        {
            return null;
        }

        var width = BinaryPrimitives.ReadInt32LittleEndian(strfBytes.AsSpan(4, 4));
        var height = BinaryPrimitives.ReadInt32LittleEndian(strfBytes.AsSpan(8, 4));
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(strfBytes.AsSpan(16, 4));
        if (width <= 0 || height == 0 || fps <= 0)
        {
            return null;
        }

        var format = new AviVideoFormat(handler, compression, width, Math.Abs(height), fps, strfBytes);
        var entryCount = idx1Size / 16;
        var idxBytes = new byte[entryCount * 16];
        stream.Position = idx1Offset;
        var readTotal = stream.Read(idxBytes, 0, idxBytes.Length);
        entryCount = readTotal / 16;

        var keyframes = new List<AviKeyframeEntry>();
        var videoFrameIndex = 0;
        var lastSampledSec = double.NegativeInfinity;
        var moviBase = moviDataStart - 4;
        bool? usesRelativeOffset = null;

        for (var i = 0; i < entryCount; i++)
        {
            var e = idxBytes.AsSpan(i * 16, 16);
            if (e[0] != (byte)'0' || e[1] != (byte)'0' || (e[2] != (byte)'d' && e[3] != (byte)'c' && e[3] != (byte)'b'))
            {
                continue;
            }

            var isVideo = (e[2] == (byte)'d' && (e[3] == (byte)'c' || e[3] == (byte)'b'));
            if (!isVideo)
            {
                continue;
            }

            var flags = BinaryPrimitives.ReadUInt32LittleEndian(e.Slice(4, 4));
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(e.Slice(8, 4));
            var size = BinaryPrimitives.ReadInt32LittleEndian(e.Slice(12, 4));

            var timestampSec = videoFrameIndex / fps;
            videoFrameIndex++;

            if ((flags & AviFlagKeyframe) == 0 || size <= 0 || size > 16 * 1024 * 1024)
            {
                continue;
            }

            if (timestampSec - lastSampledSec < minSampleStepSeconds)
            {
                continue;
            }

            if (usesRelativeOffset is null)
            {
                usesRelativeOffset = DetectRelativeOffset(stream, fileLength, moviBase, offset);
            }

            var chunkHeaderPos = usesRelativeOffset.Value ? moviBase + offset : offset;
            var payloadPos = chunkHeaderPos + 8;
            if (payloadPos + size > fileLength)
            {
                continue;
            }

            keyframes.Add(new AviKeyframeEntry(payloadPos, size, timestampSec));
            lastSampledSec = timestampSec;
        }

        return new AviKeyframePlan(format, keyframes);
    }

    private static bool DetectRelativeOffset(Stream stream, long fileLength, long moviBase, uint offset)
    {
        Span<byte> tag = stackalloc byte[4];
        var relPos = moviBase + offset;
        if (relPos + 8 <= fileLength)
        {
            stream.Position = relPos;
            if (stream.Read(tag) == 4 && tag[0] == (byte)'0' && tag[1] == (byte)'0' && tag[2] == (byte)'d')
            {
                return true;
            }
        }

        if (offset + 8 <= fileLength)
        {
            stream.Position = offset;
            if (stream.Read(tag) == 4 && tag[0] == (byte)'0' && tag[1] == (byte)'0' && tag[2] == (byte)'d')
            {
                return false;
            }
        }

        return true;
    }

    private SegmentMotionResult AnalyzeCore(
        string playablePath,
        string originalPath,
        long fileLength,
        long lastWriteTicks,
        ArchiveSegment segment,
        DateTime effectiveEndTime,
        MotionDetectionOptions options,
        CancellationToken cancellationToken)
    {
        using var stream = new FileStream(playablePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var plan = ReadKeyframePlan(stream, stream.Length, options.SampleStepSeconds);
        if (plan is null || plan.Keyframes.Count < 2)
        {
            var empty = new SegmentMotionResult(originalPath, segment.CameraId, segment.StartTime, effectiveEndTime, Array.Empty<MotionInterval>(), plan?.Keyframes.Count ?? 0);
            SaveCache(originalPath, fileLength, lastWriteTicks, empty);
            return empty;
        }

        using var session = _sessionFactory(plan.Format);
        if (session is null)
        {
            return new SegmentMotionResult(originalPath, segment.CameraId, segment.StartTime, effectiveEndTime, Array.Empty<MotionInterval>(), 0);
        }

        var bgrBuffer = new byte[session.OutputStride * plan.Format.Height];
        var samples = new List<(DateTime Timestamp, double Score)>(plan.Keyframes.Count);
        byte[]? prevGrid = null;
        var decodedCount = 0;

        foreach (var kf in plan.Keyframes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frameBuf = new byte[kf.PayloadSize];
            stream.Position = kf.PayloadOffset;
            var read = stream.Read(frameBuf, 0, frameBuf.Length);
            if (read != frameBuf.Length)
            {
                continue;
            }

            if (!session.TryDecodeBgr24(frameBuf, bgrBuffer))
            {
                continue;
            }

            decodedCount++;
            var currGrid = MotionDetector.DownsampleBgr24ToLumaGrid(
                bgrBuffer,
                plan.Format.Width,
                plan.Format.Height,
                session.OutputStride,
                options.GridCols,
                options.GridRows);

            if (prevGrid is not null)
            {
                var score = MotionDetector.ComputeMotionScore(
                    prevGrid,
                    currGrid,
                    options.GridCols,
                    options.GridRows,
                    options.BlockDeltaThreshold,
                    options.IgnoreTopRows,
                    options.IgnoreBottomRows);
                samples.Add((segment.StartTime.AddSeconds(kf.TimestampSeconds), score));
            }

            prevGrid = currGrid;
        }

        var intervals = MotionDetector.ExtractIntervals(
            samples,
            segment.StartTime,
            effectiveEndTime,
            options.MinActiveBlockRatio,
            options.MaxActiveBlockRatio,
            options.MergeGapSeconds);

        var result = new SegmentMotionResult(originalPath, segment.CameraId, segment.StartTime, effectiveEndTime, intervals, decodedCount);
        SaveCache(originalPath, fileLength, lastWriteTicks, result);
        return result;
    }

    private string GetCacheFilePath(string sourcePath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sourcePath.ToUpperInvariant())));
        return Path.Combine(_cacheDirectory, $"{hash}.json");
    }

    private bool TryLoadCache(
        string sourcePath,
        long fileLength,
        long lastWriteTicks,
        ArchiveSegment segment,
        DateTime effectiveEndTime,
        out SegmentMotionResult result)
    {
        result = default!;
        try
        {
            var path = GetCacheFilePath(sourcePath);
            if (!File.Exists(path))
            {
                return false;
            }

            var payload = JsonSerializer.Deserialize<MotionCacheEntry>(File.ReadAllText(path), CacheJsonOptions);
            if (payload is null || payload.FileLength != fileLength || payload.LastWriteTicks != lastWriteTicks)
            {
                return false;
            }

            result = new SegmentMotionResult(
                sourcePath,
                segment.CameraId,
                segment.StartTime,
                effectiveEndTime,
                payload.Intervals ?? Array.Empty<MotionInterval>(),
                payload.SampledFrames);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void SaveCache(string sourcePath, long fileLength, long lastWriteTicks, SegmentMotionResult result)
    {
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            var entry = new MotionCacheEntry(fileLength, lastWriteTicks, result.SampledFrames, result.Intervals);
            File.WriteAllText(GetCacheFilePath(sourcePath), JsonSerializer.Serialize(entry, CacheJsonOptions));
        }
        catch
        {
            // Cache write failures should never break motion analysis.
        }
    }

    private sealed record MotionCacheEntry(
        long FileLength,
        long LastWriteTicks,
        int SampledFrames,
        IReadOnlyList<MotionInterval> Intervals);

    /// <summary>
    /// Session factory over any <see cref="IVideoFrameDecoder"/> created from the stream BITMAPINFOHEADER, for example
    /// the FFmpeg decoder on Linux and macOS. The default (no factory) is the VFW decoder on Windows.
    /// </summary>
    public static Func<AviVideoFormat, IVideoKeyframeSession?> DecoderSessionFactory(Func<byte[], IVideoFrameDecoder?> createDecoder)
    {
        ArgumentNullException.ThrowIfNull(createDecoder);
        return format => createDecoder(format.StrfBytes) is { } decoder ? new DecoderKeyframeSession(decoder) : null;
    }

    private sealed class DecoderKeyframeSession(IVideoFrameDecoder decoder) : IVideoKeyframeSession
    {
        public int OutputStride => decoder.OutputStride;

        public bool TryDecodeBgr24(ReadOnlySpan<byte> compressedFrame, Span<byte> outputBgr24) =>
            decoder.TryDecode(compressedFrame, outputBgr24);

        public void Dispose() => decoder.Dispose();
    }

    private static IVideoKeyframeSession? CreateDefaultVfwSession(AviVideoFormat format)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        return VfwVideoKeyframeSession.TryCreate(format);
    }

    private sealed class VfwVideoKeyframeSession : IVideoKeyframeSession
    {
        private const uint IcModeDecompress = 2;
        private const uint IcmDecompressBegin = 0x4000 + 12;
        private const uint IcmDecompressEnd = 0x4000 + 14;

        private readonly IntPtr _hic;
        private readonly IntPtr _pInFmt;
        private readonly IntPtr _pOutFmt;
        private readonly IntPtr _pOutData;
        private readonly int _outDataSize;
        private IntPtr _pInData;
        private int _inDataCapacity;
        private byte[] _scratchIn = Array.Empty<byte>();
        private byte[] _scratchOut;
        private bool _disposed;

        private VfwVideoKeyframeSession(IntPtr hic, IntPtr pInFmt, IntPtr pOutFmt, IntPtr pOutData, int outDataSize, int stride)
        {
            _hic = hic;
            _pInFmt = pInFmt;
            _pOutFmt = pOutFmt;
            _pOutData = pOutData;
            _outDataSize = outDataSize;
            _scratchOut = new byte[outDataSize];
            OutputStride = stride;
        }

        public int OutputStride { get; }

        public static VfwVideoKeyframeSession? TryCreate(AviVideoFormat format)
        {
            var vidc = (uint)('v' | ('i' << 8) | ('d' << 16) | ('c' << 24));
            var hic = ICOpen(vidc, format.HandlerFourCc, IcModeDecompress);
            if (hic == IntPtr.Zero && format.CompressionFourCc != 0 && format.CompressionFourCc != format.HandlerFourCc)
            {
                hic = ICOpen(vidc, format.CompressionFourCc, IcModeDecompress);
            }

            if (hic == IntPtr.Zero)
            {
                return null;
            }

            var stride = (format.Width * 3 + 3) & ~3;
            var outSize = (uint)(stride * format.Height);
            var inFmtBytes = (byte[])format.StrfBytes.Clone();
            var outFmtBytes = new byte[40];
            BinaryPrimitives.WriteUInt32LittleEndian(outFmtBytes.AsSpan(0, 4), 40);
            BinaryPrimitives.WriteInt32LittleEndian(outFmtBytes.AsSpan(4, 4), format.Width);
            BinaryPrimitives.WriteInt32LittleEndian(outFmtBytes.AsSpan(8, 4), format.Height);
            BinaryPrimitives.WriteUInt16LittleEndian(outFmtBytes.AsSpan(12, 2), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(outFmtBytes.AsSpan(14, 2), 24);
            BinaryPrimitives.WriteUInt32LittleEndian(outFmtBytes.AsSpan(16, 4), 0); // BI_RGB
            BinaryPrimitives.WriteUInt32LittleEndian(outFmtBytes.AsSpan(20, 4), outSize);

            var pIn = Marshal.AllocHGlobal(inFmtBytes.Length);
            var pOut = Marshal.AllocHGlobal(outFmtBytes.Length);
            Marshal.Copy(inFmtBytes, 0, pIn, inFmtBytes.Length);
            Marshal.Copy(outFmtBytes, 0, pOut, outFmtBytes.Length);

            var beginRes = ICSendMessage(hic, IcmDecompressBegin, pIn, pOut);
            if (beginRes != 0)
            {
                Marshal.FreeHGlobal(pIn);
                Marshal.FreeHGlobal(pOut);
                ICClose(hic);
                return null;
            }

            var pOutData = Marshal.AllocHGlobal((int)outSize);
            return new VfwVideoKeyframeSession(hic, pIn, pOut, pOutData, (int)outSize, stride);
        }

        public bool TryDecodeBgr24(ReadOnlySpan<byte> compressedFrame, Span<byte> outputBgr24)
        {
            if (_disposed || compressedFrame.IsEmpty || outputBgr24.Length < _outDataSize)
            {
                return false;
            }

            if (compressedFrame.Length > _inDataCapacity)
            {
                if (_pInData != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_pInData);
                }

                _inDataCapacity = Math.Max(compressedFrame.Length, 65536);
                _pInData = Marshal.AllocHGlobal(_inDataCapacity);
                _scratchIn = new byte[_inDataCapacity];
            }

            compressedFrame.CopyTo(_scratchIn);
            Marshal.Copy(_scratchIn, 0, _pInData, compressedFrame.Length);
            Marshal.WriteInt32(_pInFmt, 20, compressedFrame.Length);

            var res = ICDecompress(_hic, 0, _pInFmt, _pInData, _pOutFmt, _pOutData);
            if (res != 0)
            {
                return false;
            }

            Marshal.Copy(_pOutData, _scratchOut, 0, _outDataSize);
            _scratchOut.CopyTo(outputBgr24);
            return true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ICSendMessage(_hic, IcmDecompressEnd, IntPtr.Zero, IntPtr.Zero);
            if (_pInData != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_pInData);
                _pInData = IntPtr.Zero;
            }
            Marshal.FreeHGlobal(_pOutData);
            Marshal.FreeHGlobal(_pInFmt);
            Marshal.FreeHGlobal(_pOutFmt);
            ICClose(_hic);
        }

        [DllImport("msvfw32.dll")]
        private static extern IntPtr ICOpen(uint fccType, uint fccHandler, uint wMode);

        [DllImport("msvfw32.dll")]
        private static extern int ICClose(IntPtr hic);

        [DllImport("msvfw32.dll")]
        private static extern int ICSendMessage(IntPtr hic, uint msg, IntPtr dw1, IntPtr dw2);

        [DllImport("msvfw32.dll")]
        private static extern int ICDecompress(IntPtr hic, uint dwFlags, IntPtr lpbiFormat, IntPtr lpData, IntPtr lpbi, IntPtr lpBits);
    }
}
