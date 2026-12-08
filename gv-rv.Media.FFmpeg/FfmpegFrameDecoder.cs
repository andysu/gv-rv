using System.Buffers.Binary;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using GvRv.Core.Services;

namespace GvRv.Media.FFmpeg;

/// <summary>
/// Decodes the frames of one AVI video stream with FFmpeg into top-down BGR24 of the size from the stream header.
/// GeoVision frames are passed through <see cref="GeoVisionFrameNormalizer"/> first; live H.264 frames
/// (<see cref="GeoVisionFrameVariant.H264Live"/>) are flipped vertically. Not thread-safe, like
/// <see cref="VfwFrameDecoder"/>.
/// </summary>
public sealed unsafe class FfmpegFrameDecoder : IVideoFrameDecoder
{
    private static readonly string[] Mpeg4FourCcs = ["GMP4", "XVID", "DIVX", "DX50", "MP4V", "FMP4"];
    private static readonly string[] H264FourCcs = ["GAVC", "G264", "H264", "X264", "AVC1"];

    private readonly AVCodecContext* _context;
    private readonly AVPacket* _packet;
    private readonly AVFrame* _frame;
    private SwsContext* _scaler;
    private int _scalerWidth;
    private int _scalerHeight;
    private AVPixelFormat _scalerFormat = AVPixelFormat.AV_PIX_FMT_NONE;
    private byte[] _input = [];
    private bool _disposed;

    private FfmpegFrameDecoder(AVCodecContext* context, AVPacket* packet, AVFrame* frame, int width, int height, string codecName)
    {
        _context = context;
        _packet = packet;
        _frame = frame;
        Width = width;
        Height = height;
        OutputStride = (width * 3 + 3) & ~3;
        CodecName = codecName;
    }

    public int Width { get; }

    public int Height { get; }

    public int OutputStride { get; }

    public int OutputSize => OutputStride * Height;

    /// <summary>FFmpeg decoder in use (<c>mpeg4</c>, <c>h264</c> or <c>libopenh264</c>).</summary>
    public string CodecName { get; }

    /// <summary>FFmpeg decoder names to try for a FourCC, or an empty list for an unsupported one.</summary>
    public static IReadOnlyList<string> DecoderNamesFor(string fourCc)
    {
        var code = fourCc.Trim().ToUpperInvariant();
        if (Mpeg4FourCcs.Contains(code))
        {
            return ["mpeg4"];
        }

        return H264FourCcs.Contains(code) ? ["h264", "libopenh264"] : [];
    }

    /// <summary>
    /// Creates a decoder for the stream described by a BITMAPINFOHEADER (AVI <c>strf</c>). Returns null with the reason
    /// in <paramref name="error"/> when the header is invalid, the codec is unsupported or FFmpeg is not available.
    /// </summary>
    public static FfmpegFrameDecoder? TryCreate(byte[] bitmapInfoHeader, out string? error)
    {
        if (bitmapInfoHeader is null || bitmapInfoHeader.Length < 40)
        {
            error = "BITMAPINFOHEADER is shorter than 40 bytes.";
            return null;
        }

        var width = BinaryPrimitives.ReadInt32LittleEndian(bitmapInfoHeader.AsSpan(4, 4));
        var height = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(bitmapInfoHeader.AsSpan(8, 4)));
        var fourCc = System.Text.Encoding.ASCII.GetString(bitmapInfoHeader, 16, 4);
        if (width <= 0 || height <= 0 || width > 8192 || height > 8192)
        {
            error = $"Invalid frame size {width}x{height}.";
            return null;
        }

        var names = DecoderNamesFor(fourCc);
        if (names.Count == 0)
        {
            error = $"Codec '{fourCc}' is not supported.";
            return null;
        }

        if (!FfmpegLibraries.TryInitialize(out error))
        {
            return null;
        }

        AVCodec* codec = null;
        foreach (var name in names)
        {
            codec = ffmpeg.avcodec_find_decoder_by_name(name);
            if (codec is not null)
            {
                break;
            }
        }

        if (codec is null)
        {
            error = $"FFmpeg has no decoder for '{fourCc}' ({string.Join(", ", names)}).";
            return null;
        }

        var context = ffmpeg.avcodec_alloc_context3(codec);
        context->width = width;
        context->height = height;
        context->thread_count = 1;
        context->flags |= ffmpeg.AV_CODEC_FLAG_LOW_DELAY;
        var result = ffmpeg.avcodec_open2(context, codec, null);
        if (result < 0)
        {
            ffmpeg.avcodec_free_context(&context);
            error = $"FFmpeg cannot open '{Marshal.PtrToStringAnsi((IntPtr)codec->name)}': {ErrorText(result)}.";
            return null;
        }

        error = null;
        return new FfmpegFrameDecoder(
            context,
            ffmpeg.av_packet_alloc(),
            ffmpeg.av_frame_alloc(),
            width,
            height,
            Marshal.PtrToStringAnsi((IntPtr)codec->name) ?? "?");
    }

    public bool TryDecode(ReadOnlySpan<byte> compressedFrame, Span<byte> output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (compressedFrame.IsEmpty || output.Length < OutputSize)
        {
            return false;
        }

        var flip = GeoVisionFrameNormalizer.Detect(compressedFrame) == GeoVisionFrameVariant.H264Live;
        var needed = GeoVisionFrameNormalizer.MaxNormalizedLength(compressedFrame) + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE;
        if (_input.Length < needed)
        {
            _input = new byte[needed];
        }

        var length = GeoVisionFrameNormalizer.Normalize(compressedFrame, _input);
        _input.AsSpan(length, ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE).Clear();

        fixed (byte* input = _input)
        {
            _packet->data = input;
            _packet->size = length;
            var sent = ffmpeg.avcodec_send_packet(_context, _packet);
            _packet->data = null;
            _packet->size = 0;
            if (sent < 0)
            {
                return false;
            }
        }

        var decoded = false;
        while (ffmpeg.avcodec_receive_frame(_context, _frame) >= 0)
        {
            decoded = Convert(output, flip);
            ffmpeg.av_frame_unref(_frame);
        }

        return decoded;
    }

    private bool Convert(Span<byte> output, bool flip)
    {
        var format = (AVPixelFormat)_frame->format;
        if (_scaler is null || _scalerWidth != _frame->width || _scalerHeight != _frame->height || _scalerFormat != format)
        {
            ffmpeg.sws_freeContext(_scaler);
            _scaler = ffmpeg.sws_getContext(
                _frame->width, _frame->height, format,
                Width, Height, AVPixelFormat.AV_PIX_FMT_BGR24,
                (int)SwsFlags.SWS_BILINEAR, null, null, null);
            _scalerWidth = _frame->width;
            _scalerHeight = _frame->height;
            _scalerFormat = format;
            if (_scaler is null)
            {
                return false;
            }
        }

        fixed (byte* target = output)
        {
            var destination = new byte_ptrArray4 { [0] = flip ? target + (long)OutputStride * (Height - 1) : target };
            var strides = new int_array4 { [0] = flip ? -OutputStride : OutputStride };
            var lines = ffmpeg.sws_scale(_scaler, _frame->data, _frame->linesize, 0, _frame->height, destination, strides);
            return lines == Height;
        }
    }

    private static string ErrorText(int code)
    {
        const int size = 256;
        var buffer = stackalloc byte[size];
        ffmpeg.av_strerror(code, buffer, size);
        return Marshal.PtrToStringAnsi((IntPtr)buffer) ?? code.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var context = _context;
        ffmpeg.avcodec_free_context(&context);
        var packet = _packet;
        ffmpeg.av_packet_free(&packet);
        var frame = _frame;
        ffmpeg.av_frame_free(&frame);
        ffmpeg.sws_freeContext(_scaler);
        _scaler = null;
    }
}
