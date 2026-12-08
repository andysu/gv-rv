using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GvRv.Core.Services;

/// <summary>
/// Positions of the video frames of an AVI file, read from the chunk headers of its <c>movi</c> lists (the
/// <c>idx1</c> index is not needed, so files cut off while recording open too). The text stream of the
/// recording, when present, gives the time of every frame.
/// </summary>
public sealed partial class AviFrameIndex
{
    private const int MaxTextChunk = 256;

    private AviFrameIndex(
        byte[] bitmapInfoHeader,
        double fps,
        IReadOnlyList<(long Offset, int Size)> frames,
        IReadOnlyList<TimeSpan>? frameTimes)
    {
        BitmapInfoHeader = bitmapInfoHeader;
        Fps = fps;
        Frames = frames;
        FrameTimes = frameTimes;
    }

    public byte[] BitmapInfoHeader { get; }

    /// <summary>Frame rate from the stream header (<c>rate / scale</c>).</summary>
    public double Fps { get; }

    /// <summary>File offset and size of the data of every video frame, in file order.</summary>
    public IReadOnlyList<(long Offset, int Size)> Frames { get; }

    /// <summary>Time of every frame from the start of the file, or null when the file has no usable frame times.</summary>
    public IReadOnlyList<TimeSpan>? FrameTimes { get; }

    public string FourCc => BitmapInfoHeader.Length >= 20
        ? Encoding.ASCII.GetString(BitmapInfoHeader, 16, 4)
        : string.Empty;

    public static AviFrameIndex Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, FileOptions.SequentialScan);
        return Read(stream);
    }

    public static AviFrameIndex Read(Stream stream)
    {
        var state = new ScanState();
        Span<byte> header = stackalloc byte[12];
        long position = 0;
        var length = stream.Length;

        // Top level: RIFF 'AVI ' and, in large files, further RIFF 'AVIX' parts.
        while (position + 12 <= length)
        {
            stream.Position = position;
            if (!ReadExactly(stream, header))
            {
                break;
            }

            var size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            if (!header[..4].SequenceEqual("RIFF"u8))
            {
                break;
            }

            var end = Math.Min(length, position + 8 + size);
            ScanList(stream, position + 12, end, state, depth: 1);
            position = position + 8 + size + (size & 1);
        }

        if (state.VideoFormat is null)
        {
            throw new InvalidDataException("No video stream format (strh/strf).");
        }

        var fps = state.Scale > 0 && state.Rate > 0 ? state.Rate / (double)state.Scale : 0;
        return new AviFrameIndex(state.VideoFormat, fps, state.Frames, ParseFrameTimes(state.Texts, state.Frames.Count));
    }

    /// <summary>
    /// Frame times from the text stream: one entry per video frame, <c>#1-HH:mm:ss.fff</c> (the first one may carry
    /// only seconds). Null unless there is a time for every frame and the times do not go back.
    /// </summary>
    public static IReadOnlyList<TimeSpan>? ParseFrameTimes(IReadOnlyList<string> texts, int frameCount)
    {
        if (frameCount < 2 || texts.Count != frameCount)
        {
            return null;
        }

        var clock = new TimeSpan[frameCount];
        var hasMilliseconds = new bool[frameCount];
        for (var i = 0; i < frameCount; i++)
        {
            var match = FrameTimeRegex().Match(texts[i]);
            if (!match.Success)
            {
                return null;
            }

            var ms = match.Groups[4].Success ? int.Parse(match.Groups[4].Value.PadRight(3, '0'), CultureInfo.InvariantCulture) : 0;
            hasMilliseconds[i] = match.Groups[4].Success;
            clock[i] = new TimeSpan(0,
                int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture),
                ms);
        }

        var times = new TimeSpan[frameCount];
        var dayOffset = TimeSpan.Zero;
        for (var i = 1; i < frameCount; i++)
        {
            var step = clock[i] - clock[i - 1];
            if (step < TimeSpan.FromHours(-12))
            {
                dayOffset += TimeSpan.FromDays(1); // recording across midnight
                step += TimeSpan.FromDays(1);
            }

            if (step < TimeSpan.Zero && hasMilliseconds[i - 1])
            {
                return null;
            }

            times[i] = clock[i] + dayOffset;
        }

        times[0] = clock[0];
        if (!hasMilliseconds[0])
        {
            // The first entry has whole seconds only: place frame 0 one typical frame step before frame 1.
            var steps = new List<TimeSpan>(frameCount);
            for (var i = 2; i < frameCount; i++)
            {
                steps.Add(times[i] - times[i - 1]);
            }

            steps.Sort();
            var typical = steps.Count > 0 ? steps[steps.Count / 2] : TimeSpan.Zero;
            times[0] = times[1] - typical < clock[0] ? clock[0] : times[1] - typical;
        }

        var start = times[0];
        for (var i = 0; i < frameCount; i++)
        {
            times[i] -= start;
            if (i > 0 && times[i] < times[i - 1])
            {
                return null;
            }
        }

        return times;
    }

    // Lists in a recording are nested a few levels deep; a damaged file must not nest them until the stack runs out.
    private const int MaxListDepth = 8;

    private static void ScanList(Stream stream, long start, long end, ScanState state, int depth)
    {
        Span<byte> header = stackalloc byte[12];
        var position = start;
        while (position + 8 <= end)
        {
            stream.Position = position;
            if (!ReadExactly(stream, header[..8]))
            {
                return;
            }

            var id = header[..4];
            var size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            var dataStart = position + 8;
            var isList = id.SequenceEqual("LIST"u8);
            if (size > end - dataStart)
            {
                // Cut off while recording: a list is read up to the end of the file, a chunk is dropped.
                if (!isList)
                {
                    return;
                }

                size = (uint)(end - dataStart);
            }

            if (isList)
            {
                if (size >= 4 && ReadExactly(stream, header.Slice(8, 4)))
                {
                    var type = header.Slice(8, 4);
                    if (type.SequenceEqual("strl"u8))
                    {
                        state.StreamCount++;
                    }

                    if (depth < MaxListDepth)
                    {
                        ScanList(stream, dataStart + 4, dataStart + size, state, depth + 1);
                    }
                }
            }
            else if (id.SequenceEqual("strh"u8))
            {
                ReadStreamHeader(stream, (int)Math.Min(size, 64), state);
            }
            else if (id.SequenceEqual("strf"u8))
            {
                if (state.CurrentStreamIsVideo && state.VideoFormat is null && size >= 40)
                {
                    var format = new byte[size];
                    if (ReadExactly(stream, format))
                    {
                        state.VideoFormat = format;
                    }
                }
            }
            else if (IsStreamChunk(id, state.VideoStream))
            {
                if (size > 0)
                {
                    state.Frames.Add((dataStart, (int)size));
                }
            }
            else if (state.TextStream >= 0 && IsStreamChunk(id, state.TextStream) && size <= MaxTextChunk)
            {
                var text = new byte[size];
                if (ReadExactly(stream, text))
                {
                    state.Texts.Add(Encoding.ASCII.GetString(text).TrimEnd('\0'));
                }
            }

            position = dataStart + size + (size & 1);
        }
    }

    private static void ReadStreamHeader(Stream stream, int size, ScanState state)
    {
        var data = new byte[size];
        if (size < 32 || !ReadExactly(stream, data))
        {
            return;
        }

        var stream0 = state.StreamCount - 1;
        var type = data.AsSpan(0, 4);
        state.CurrentStreamIsVideo = false;
        if (type.SequenceEqual("vids"u8) && state.VideoStream < 0)
        {
            state.VideoStream = stream0;
            state.CurrentStreamIsVideo = true;
            state.Scale = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(20));
            state.Rate = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(24));
        }
        else if (type.SequenceEqual("txts"u8) && state.TextStream < 0)
        {
            state.TextStream = stream0;
        }
    }

    // Chunk ids of stream NN: 'NNdc', 'NNdb' (video) and the same for the text stream of these recordings.
    private static bool IsStreamChunk(ReadOnlySpan<byte> id, int stream) =>
        stream is >= 0 and < 100 &&
        id[0] == (byte)('0' + stream / 10) && id[1] == (byte)('0' + stream % 10) &&
        id[2] == (byte)'d' && (id[3] == (byte)'c' || id[3] == (byte)'b');

    private static bool ReadExactly(Stream stream, Span<byte> buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = stream.Read(buffer[read..]);
            if (n <= 0)
            {
                return false;
            }

            read += n;
        }

        return true;
    }

    [GeneratedRegex(@"#\d+-(\d{1,2}):(\d{2}):(\d{2})(?:\.(\d{1,3}))?")]
    private static partial Regex FrameTimeRegex();

    private sealed class ScanState
    {
        public int StreamCount;
        public int VideoStream = -1;
        public int TextStream = -1;
        public bool CurrentStreamIsVideo;
        public uint Scale;
        public uint Rate;
        public byte[]? VideoFormat;
        public List<(long Offset, int Size)> Frames { get; } = new();
        public List<string> Texts { get; } = new();
    }
}
