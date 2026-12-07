using System.Buffers.Binary;
using System.Text;

namespace GvRv.Core.Services;

/// <summary>
/// Writes a single-stream video RIFF/AVI frame by frame: headers first with placeholders, frames appended to
/// <c>movi</c> as they arrive, then <c>idx1</c> and header sizes/counts patched in <see cref="Complete"/>.
/// The file is written to <c>&lt;output&gt;.part</c> and moved into place only on completion;
/// disposing an incomplete writer deletes the partial file.
/// </summary>
public sealed class ProgressiveAviWriter : IDisposable
{
    private const uint AviIfKeyFrame = 0x10;

    private readonly string _outputPath;
    private readonly string _tempPath;
    private readonly FileStream _fs;
    private readonly BinaryWriter _bw;
    private readonly List<(uint Offset, uint Size, bool IsKey)> _index = new();
    private readonly long _avihUsPerFramePos;
    private readonly long _avihMaxBytesPerSecPos;
    private readonly long _avihTotalFramesPos;
    private readonly long _avihSuggestedBufferPos;
    private readonly long _strhRatePos;
    private readonly long _strhLengthPos;
    private readonly long _strhSuggestedBufferPos;
    private readonly long _moviSizePos;
    private readonly long _moviListDataStart;
    private double _fps;
    private uint _maxFrameSize;
    private bool _completed;
    private bool _disposed;

    private ProgressiveAviWriter(string outputPath, ReadOnlySpan<byte> bitmapInfoHeader40, double fps)
    {
        _outputPath = outputPath;
        _tempPath = outputPath + ".part";
        _fps = SafeFps(fps);

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var width = BinaryPrimitives.ReadUInt32LittleEndian(bitmapInfoHeader40.Slice(4, 4));
        var height = BinaryPrimitives.ReadUInt32LittleEndian(bitmapInfoHeader40.Slice(8, 4));
        var fourCc = bitmapInfoHeader40.Slice(16, 4);

        _fs = new FileStream(_tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        _bw = new BinaryWriter(_fs, Encoding.ASCII, leaveOpen: true);
        try
        {
            // RIFF header (size patched on completion)
            WriteFourCc("RIFF");
            _bw.Write(0u);
            WriteFourCc("AVI ");

            // LIST 'hdrl'
            WriteFourCc("LIST");
            var hdrlSizePos = _fs.Position;
            _bw.Write(0u);
            var hdrlStart = _fs.Position;
            WriteFourCc("hdrl");

            // 'avih' (56 bytes)
            WriteFourCc("avih");
            _bw.Write(56u);
            _avihUsPerFramePos = _fs.Position;
            _bw.Write(0u);                 // dwMicroSecPerFrame (patched)
            _avihMaxBytesPerSecPos = _fs.Position;
            _bw.Write(0u);                 // dwMaxBytesPerSec (patched)
            _bw.Write(0u);                 // dwPaddingGranularity
            _bw.Write(0x10u);              // dwFlags (AVIF_HASINDEX)
            _avihTotalFramesPos = _fs.Position;
            _bw.Write(0u);                 // dwTotalFrames (patched)
            _bw.Write(0u);                 // dwInitialFrames
            _bw.Write(1u);                 // dwStreams
            _avihSuggestedBufferPos = _fs.Position;
            _bw.Write(0u);                 // dwSuggestedBufferSize (patched)
            _bw.Write(width);              // dwWidth
            _bw.Write(height);             // dwHeight
            _bw.Write(0u); _bw.Write(0u); _bw.Write(0u); _bw.Write(0u); // dwReserved[4]

            // LIST 'strl'
            WriteFourCc("LIST");
            var strlSizePos = _fs.Position;
            _bw.Write(0u);
            var strlStart = _fs.Position;
            WriteFourCc("strl");

            // 'strh' (56 bytes)
            WriteFourCc("strh");
            _bw.Write(56u);
            WriteFourCc("vids");           // fccType
            _bw.Write(fourCc);             // fccHandler
            _bw.Write(0u);                 // dwFlags
            _bw.Write((ushort)0);          // wPriority
            _bw.Write((ushort)0);          // wLanguage
            _bw.Write(0u);                 // dwInitialFrames
            _bw.Write(1000u);              // dwScale
            _strhRatePos = _fs.Position;
            _bw.Write(0u);                 // dwRate (patched)
            _bw.Write(0u);                 // dwStart
            _strhLengthPos = _fs.Position;
            _bw.Write(0u);                 // dwLength (patched)
            _strhSuggestedBufferPos = _fs.Position;
            _bw.Write(0u);                 // dwSuggestedBufferSize (patched)
            _bw.Write(0xFFFFFFFFu);        // dwQuality
            _bw.Write(0u);                 // dwSampleSize
            _bw.Write((short)0); _bw.Write((short)0);
            _bw.Write((short)width); _bw.Write((short)height);

            // 'strf' (40 bytes BITMAPINFOHEADER)
            WriteFourCc("strf");
            _bw.Write(40u);
            _bw.Write(bitmapInfoHeader40.Slice(0, 40));

            PatchUInt32(strlSizePos, (uint)(_fs.Position - strlStart));
            PatchUInt32(hdrlSizePos, (uint)(_fs.Position - hdrlStart));

            // LIST 'movi' (size patched on completion)
            WriteFourCc("LIST");
            _moviSizePos = _fs.Position;
            _bw.Write(0u);
            _moviListDataStart = _fs.Position;
            WriteFourCc("movi");
        }
        catch
        {
            DisposeStreams();
            TryDeleteTemp();
            throw;
        }
    }

    /// <summary>Number of frames written so far.</summary>
    public int FrameCount => _index.Count;

    /// <summary>Number of key frames written so far.</summary>
    public int KeyFrameCount { get; private set; }

    public static ProgressiveAviWriter Create(string outputPath, ReadOnlySpan<byte> bitmapInfoHeader40, double fps)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (bitmapInfoHeader40.Length < 40)
        {
            throw new ArgumentException("BITMAPINFOHEADER must be at least 40 bytes.", nameof(bitmapInfoHeader40));
        }

        return new ProgressiveAviWriter(outputPath, bitmapInfoHeader40, fps);
    }

    public void WriteFrame(ReadOnlySpan<byte> frameData, bool isKeyFrame)
    {
        ThrowIfFinished();
        var offset = (uint)(_fs.Position - _moviListDataStart);
        WriteFourCc("00dc");
        _bw.Write((uint)frameData.Length);
        _bw.Write(frameData);
        if ((frameData.Length & 1) != 0)
        {
            _bw.Write((byte)0);
        }

        _index.Add((offset, (uint)frameData.Length, isKeyFrame));
        _maxFrameSize = Math.Max(_maxFrameSize, (uint)frameData.Length);
        if (isKeyFrame)
        {
            KeyFrameCount++;
        }
    }

    /// <summary>
    /// Writes <c>idx1</c>, patches header sizes and counts and moves the file to its final path.
    /// <paramref name="fps"/> overrides the frame rate given at creation (e.g. recomputed from the actual frame count).
    /// </summary>
    public void Complete(double? fps = null)
    {
        ThrowIfFinished();
        if (_index.Count == 0)
        {
            throw new InvalidOperationException("At least one video frame is required.");
        }

        if (fps.HasValue)
        {
            _fps = SafeFps(fps.Value);
        }

        PatchUInt32(_moviSizePos, (uint)(_fs.Position - _moviListDataStart));

        WriteFourCc("idx1");
        _bw.Write((uint)(_index.Count * 16));
        foreach (var (offset, size, isKey) in _index)
        {
            WriteFourCc("00dc");
            _bw.Write(isKey ? AviIfKeyFrame : 0u);
            _bw.Write(offset);
            _bw.Write(size);
        }

        var count = (uint)_index.Count;
        PatchUInt32(_avihUsPerFramePos, (uint)Math.Round(1_000_000.0 / _fps));
        PatchUInt32(_avihMaxBytesPerSecPos, _maxFrameSize * (uint)_fps);
        PatchUInt32(_avihTotalFramesPos, count);
        PatchUInt32(_avihSuggestedBufferPos, _maxFrameSize);
        PatchUInt32(_strhRatePos, (uint)Math.Round(_fps * 1000.0));
        PatchUInt32(_strhLengthPos, count);
        PatchUInt32(_strhSuggestedBufferPos, _maxFrameSize);
        PatchUInt32(4, (uint)(_fs.Length - 8));

        DisposeStreams();
        File.Move(_tempPath, _outputPath, overwrite: true);
        _completed = true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_completed)
        {
            DisposeStreams();
            TryDeleteTemp();
        }
    }

    private static double SafeFps(double fps) =>
        double.IsFinite(fps) && fps > 0.1 ? Math.Clamp(fps, 1.0, 120.0) : 15.0;

    private void ThrowIfFinished()
    {
        if (_completed || _disposed)
        {
            throw new InvalidOperationException("The AVI writer is already completed or disposed.");
        }
    }

    private void WriteFourCc(string fourCc)
    {
        _bw.Write((byte)fourCc[0]);
        _bw.Write((byte)fourCc[1]);
        _bw.Write((byte)fourCc[2]);
        _bw.Write((byte)fourCc[3]);
    }

    private void PatchUInt32(long position, uint value)
    {
        _bw.Flush();
        var saved = _fs.Position;
        _fs.Position = position;
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
        _fs.Write(buf);
        _fs.Position = saved;
    }

    private void DisposeStreams()
    {
        try { _bw.Dispose(); } catch { }
        try { _fs.Dispose(); } catch { }
    }

    private void TryDeleteTemp()
    {
        try
        {
            if (File.Exists(_tempPath))
            {
                File.Delete(_tempPath);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
