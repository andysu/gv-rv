using System.Globalization;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using GvRv.Core.Services;
using GvRv.Media.FFmpeg;

namespace GvRv.Probe;

/// <summary>
/// Item 77: decodes an H.264 recording frame by frame and prints for each frame the sizes before and after
/// <see cref="GeoVisionFrameNormalizer"/>, the NAL units, the slice header (type, frame_num, POC) and what the FFmpeg
/// decoder returned, so the first frame after which decoding stops can be found.
/// </summary>
internal static unsafe class H264Diag
{
    public static int Run(string path, string decoderName, string? csvPath, int verboseFrames)
    {
        var video = AviVideoReader.Read(path);
        if (!FfmpegLibraries.TryInitialize(out var error))
        {
            Console.WriteLine(error);
            return 1;
        }

        var codec = ffmpeg.avcodec_find_decoder_by_name(decoderName);
        if (codec is null)
        {
            Console.WriteLine($"FFmpeg has no decoder '{decoderName}'.");
            return 1;
        }

        var context = ffmpeg.avcodec_alloc_context3(codec);
        context->thread_count = 1;
        context->flags |= ffmpeg.AV_CODEC_FLAG_LOW_DELAY;
        var opened = ffmpeg.avcodec_open2(context, codec, null);
        if (opened < 0)
        {
            Console.WriteLine($"Cannot open '{decoderName}': {ErrorText(opened)}");
            return 1;
        }

        ffmpeg.av_log_set_level(verboseFrames > 0 ? ffmpeg.AV_LOG_VERBOSE : ffmpeg.AV_LOG_ERROR);
        var packet = ffmpeg.av_packet_alloc();
        var frame = ffmpeg.av_frame_alloc();
        var state = new H264State();
        var lines = new List<string> { "index;raw;normalized;nals;sliceType;frameNum;poc;refIdc;send;received" };
        int decoded = 0, firstLoss = -1;
        var input = Array.Empty<byte>();
        for (var i = 0; i < video.Frames.Count; i++)
        {
            if (verboseFrames > 0 && i == verboseFrames)
            {
                ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);
            }

            var raw = video.Frames[i];
            var needed = GeoVisionFrameNormalizer.MaxNormalizedLength(raw) + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE;
            if (input.Length < needed)
            {
                input = new byte[needed];
            }

            var length = GeoVisionFrameNormalizer.Normalize(raw, input);
            input.AsSpan(length, ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE).Clear();
            var info = state.Describe(input.AsSpan(0, length));

            int sent;
            fixed (byte* data = input)
            {
                packet->data = data;
                packet->size = length;
                sent = ffmpeg.avcodec_send_packet(context, packet);
                packet->data = null;
                packet->size = 0;
            }

            var received = 0;
            while (ffmpeg.avcodec_receive_frame(context, frame) >= 0)
            {
                received++;
                ffmpeg.av_frame_unref(frame);
            }

            decoded += received;
            if (received == 0 && firstLoss < 0)
            {
                firstLoss = i;
            }

            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"{i};{raw.Length};{length};{info.Nals};{info.SliceType};{info.FrameNum};{info.Poc};{info.RefIdc};{(sent < 0 ? ErrorText(sent) : "ok")};{received}"));
        }

        ffmpeg.av_frame_free(&frame);
        ffmpeg.av_packet_free(&packet);
        ffmpeg.avcodec_free_context(&context);

        Console.WriteLine($"{Path.GetFileName(path)}: {decoderName}, {state.Summary}, decoded {decoded}/{video.Frames.Count}, first frame without output {firstLoss}");
        if (csvPath is not null)
        {
            File.WriteAllLines(csvPath, lines);
        }
        else
        {
            foreach (var line in lines)
            {
                Console.WriteLine(line);
            }
        }

        return 0;
    }

    private static string ErrorText(int code)
    {
        const int size = 256;
        var buffer = stackalloc byte[size];
        ffmpeg.av_strerror(code, buffer, size);
        return Marshal.PtrToStringAnsi((IntPtr)buffer) ?? code.ToString(CultureInfo.InvariantCulture);
    }

    private readonly record struct FrameInfo(string Nals, string SliceType, string FrameNum, string Poc, string RefIdc);

    /// <summary>Parameter sets seen so far and a parser of the first slice header.</summary>
    private sealed class H264State
    {
        private int _log2MaxFrameNum = 4;
        private int _pocType;
        private int _log2MaxPocLsb = 4;
        private bool _frameMbsOnly = true;
        private bool _pocPresentInPps;
        private string _sps = "no SPS";
        private string _pps = "no PPS";

        public string Summary => $"{_sps}, {_pps}";

        public FrameInfo Describe(ReadOnlySpan<byte> stream)
        {
            var nals = new List<string>();
            string sliceType = "", frameNum = "", poc = "", refIdc = "";
            foreach (var (start, end) in NalUnits(stream))
            {
                var header = stream[start];
                var type = header & 0x1F;
                var nalRef = (header >> 5) & 3;
                nals.Add($"{type}/{nalRef}/{end - start}");
                var rbsp = RemoveEmulation(stream[(start + 1)..end]);
                try
                {
                    switch (type)
                    {
                        case 7:
                            ParseSps(rbsp);
                            break;
                        case 8:
                            ParsePps(rbsp);
                            break;
                        case 1 or 5 when sliceType.Length == 0:
                        {
                            var r = new BitReader(rbsp);
                            r.Ue(); // first_mb_in_slice
                            sliceType = (r.Ue() % 5) switch { 0 => "P", 1 => "B", 2 => "I", 3 => "SP", _ => "SI" };
                            r.Ue(); // pic_parameter_set_id
                            frameNum = r.Bits(_log2MaxFrameNum).ToString(CultureInfo.InvariantCulture);
                            if (!_frameMbsOnly && r.Bits(1) == 1)
                            {
                                r.Bits(1); // bottom_field_flag
                            }

                            if (type == 5)
                            {
                                r.Ue(); // idr_pic_id
                            }

                            if (_pocType == 0)
                            {
                                poc = r.Bits(_log2MaxPocLsb).ToString(CultureInfo.InvariantCulture);
                            }

                            refIdc = nalRef.ToString(CultureInfo.InvariantCulture);
                            break;
                        }
                    }
                }
                catch (IndexOutOfRangeException)
                {
                    nals[^1] += "(short)";
                }
            }

            return new FrameInfo(string.Join(' ', nals), sliceType, frameNum, poc, refIdc);
        }

        private void ParseSps(byte[] rbsp)
        {
            var r = new BitReader(rbsp);
            var profile = r.Bits(8);
            r.Bits(16); // constraint flags, level
            r.Ue(); // seq_parameter_set_id
            if (profile is 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128)
            {
                if (r.Ue() == 3)
                {
                    r.Bits(1);
                }

                r.Ue();
                r.Ue();
                r.Bits(1);
                if (r.Bits(1) == 1)
                {
                    throw new IndexOutOfRangeException(); // scaling matrices are not parsed
                }
            }

            _log2MaxFrameNum = r.Ue() + 4;
            _pocType = r.Ue();
            if (_pocType == 0)
            {
                _log2MaxPocLsb = r.Ue() + 4;
            }
            else if (_pocType == 1)
            {
                r.Bits(1);
                r.Se();
                r.Se();
                var cycle = r.Ue();
                for (var i = 0; i < cycle; i++)
                {
                    r.Se();
                }
            }

            var refFrames = r.Ue();
            var gaps = r.Bits(1);
            var width = (r.Ue() + 1) * 16;
            var height = r.Ue() + 1;
            _frameMbsOnly = r.Bits(1) == 1;
            height *= _frameMbsOnly ? 16 : 32;
            _sps = $"SPS profile {profile}, {width}x{height}, max frame_num 2^{_log2MaxFrameNum}, POC type {_pocType}, ref frames {refFrames}, gaps allowed {gaps}, frame_mbs_only {(_frameMbsOnly ? 1 : 0)}";
        }

        private void ParsePps(byte[] rbsp)
        {
            var r = new BitReader(rbsp);
            r.Ue();
            r.Ue();
            var cabac = r.Bits(1);
            _pocPresentInPps = r.Bits(1) == 1;
            var sliceGroups = r.Ue() + 1;
            _pps = $"PPS {(cabac == 1 ? "CABAC" : "CAVLC")}, slice groups {sliceGroups}, bottom_field_pic_order {(_pocPresentInPps ? 1 : 0)}";
        }

        private static IEnumerable<(int Start, int End)> NalUnits(ReadOnlySpan<byte> stream)
        {
            var result = new List<(int, int)>();
            var starts = new List<int>();
            for (var i = 0; i + 2 < stream.Length; i++)
            {
                if (stream[i] == 0 && stream[i + 1] == 0 && stream[i + 2] == 1)
                {
                    starts.Add(i + 3);
                    i += 2;
                }
            }

            for (var k = 0; k < starts.Count; k++)
            {
                var end = k + 1 < starts.Count ? starts[k + 1] - 3 : stream.Length;
                while (end > starts[k] && stream[end - 1] == 0)
                {
                    end--;
                }

                if (end > starts[k])
                {
                    result.Add((starts[k], end));
                }
            }

            return result;
        }

        private static byte[] RemoveEmulation(ReadOnlySpan<byte> nal)
        {
            var output = new List<byte>(nal.Length);
            var zeros = 0;
            foreach (var b in nal)
            {
                if (zeros >= 2 && b == 3)
                {
                    zeros = 0;
                    continue;
                }

                output.Add(b);
                zeros = b == 0 ? zeros + 1 : 0;
            }

            return [.. output];
        }
    }

    private sealed class BitReader(byte[] data)
    {
        private int _bit;

        public int Bits(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++, _bit++)
            {
                value = (value << 1) | ((data[_bit >> 3] >> (7 - (_bit & 7))) & 1);
            }

            return value;
        }

        public int Ue()
        {
            var zeros = 0;
            while (Bits(1) == 0)
            {
                zeros++;
            }

            return (1 << zeros) - 1 + Bits(zeros);
        }

        public int Se()
        {
            var k = Ue();
            return (k & 1) == 1 ? (k + 1) / 2 : -(k / 2);
        }
    }
}
