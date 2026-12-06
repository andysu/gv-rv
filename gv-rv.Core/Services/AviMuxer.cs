using System.Buffers.Binary;
using System.Text;

namespace GvRv.Core.Services;

/// <summary>
/// Single video frame received from GeoVision VLSvr /rpb stream.
/// </summary>
public readonly record struct RemoteVideoFrame(byte[] Data, bool IsKeyFrame, DateTime Timestamp);

/// <summary>
/// Writes raw GeoVision video frames and a 40-byte BITMAPINFOHEADER into a playable RIFF/AVI file.
/// </summary>
public static class AviMuxer
{
    public static void WriteAvi(
        string outputPath,
        ReadOnlySpan<byte> bitmapInfoHeader40,
        IReadOnlyList<RemoteVideoFrame> frames,
        double fps = 15.0)
    {
        if (bitmapInfoHeader40.Length < 40)
        {
            throw new ArgumentException("BITMAPINFOHEADER must be at least 40 bytes.", nameof(bitmapInfoHeader40));
        }

        if (frames.Count == 0)
        {
            throw new ArgumentException("At least one video frame is required.", nameof(frames));
        }

        var safeFps = double.IsFinite(fps) && fps > 0.1 ? Math.Clamp(fps, 1.0, 120.0) : 15.0;
        var width = BinaryPrimitives.ReadUInt32LittleEndian(bitmapInfoHeader40.Slice(4, 4));
        var height = BinaryPrimitives.ReadUInt32LittleEndian(bitmapInfoHeader40.Slice(8, 4));
        var fourCc = bitmapInfoHeader40.Slice(16, 4);
        var maxFrameSize = frames.Max(f => (uint)f.Data.Length);
        var usPerFrame = (uint)Math.Round(1_000_000.0 / safeFps);

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = outputPath + ".part";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
            using (var bw = new BinaryWriter(fs, Encoding.ASCII, leaveOpen: false))
            {
                // RIFF header (size patched at end)
                WriteFourCc(bw, "RIFF");
                bw.Write(0u);
                WriteFourCc(bw, "AVI ");

                // LIST 'hdrl'
                WriteFourCc(bw, "LIST");
                var hdrlSizePos = fs.Position;
                bw.Write(0u);
                var hdrlStart = fs.Position;
                WriteFourCc(bw, "hdrl");

                // 'avih' (56 bytes)
                WriteFourCc(bw, "avih");
                bw.Write(56u);
                bw.Write(usPerFrame);                  // dwMicroSecPerFrame
                bw.Write(maxFrameSize * (uint)safeFps); // dwMaxBytesPerSec
                bw.Write(0u);                          // dwPaddingGranularity
                bw.Write(0x10u);                       // dwFlags (AVIF_HASINDEX)
                bw.Write((uint)frames.Count);          // dwTotalFrames
                bw.Write(0u);                          // dwInitialFrames
                bw.Write(1u);                          // dwStreams
                bw.Write(maxFrameSize);                // dwSuggestedBufferSize
                bw.Write(width);                       // dwWidth
                bw.Write(height);                      // dwHeight
                bw.Write(0u); bw.Write(0u); bw.Write(0u); bw.Write(0u); // dwReserved[4]

                // LIST 'strl'
                WriteFourCc(bw, "LIST");
                var strlSizePos = fs.Position;
                bw.Write(0u);
                var strlStart = fs.Position;
                WriteFourCc(bw, "strl");

                // 'strh' (56 bytes)
                WriteFourCc(bw, "strh");
                bw.Write(56u);
                WriteFourCc(bw, "vids");               // fccType
                bw.Write(fourCc);                      // fccHandler
                bw.Write(0u);                          // dwFlags
                bw.Write((ushort)0);                   // wPriority
                bw.Write((ushort)0);                   // wLanguage
                bw.Write(0u);                          // dwInitialFrames
                bw.Write(1000u);                       // dwScale
                bw.Write((uint)Math.Round(safeFps * 1000.0)); // dwRate
                bw.Write(0u);                          // dwStart
                bw.Write((uint)frames.Count);          // dwLength
                bw.Write(maxFrameSize);                // dwSuggestedBufferSize
                bw.Write(0xFFFFFFFFu);                 // dwQuality
                bw.Write(0u);                          // dwSampleSize
                bw.Write((short)0); bw.Write((short)0);
                bw.Write((short)width); bw.Write((short)height);

                // 'strf' (40 bytes BITMAPINFOHEADER)
                WriteFourCc(bw, "strf");
                bw.Write(40u);
                bw.Write(bitmapInfoHeader40.Slice(0, 40));

                PatchSize(fs, strlSizePos, (uint)(fs.Position - strlStart));
                PatchSize(fs, hdrlSizePos, (uint)(fs.Position - hdrlStart));

                // LIST 'movi'
                WriteFourCc(bw, "LIST");
                var moviSizePos = fs.Position;
                bw.Write(0u);
                var moviListDataStart = fs.Position;
                WriteFourCc(bw, "movi");

                var indexOffsets = new uint[frames.Count];
                for (var i = 0; i < frames.Count; i++)
                {
                    indexOffsets[i] = (uint)(fs.Position - moviListDataStart);
                    var frameData = frames[i].Data;
                    WriteFourCc(bw, "00dc");
                    bw.Write((uint)frameData.Length);
                    bw.Write(frameData);
                    if ((frameData.Length & 1) != 0)
                    {
                        bw.Write((byte)0);
                    }
                }

                PatchSize(fs, moviSizePos, (uint)(fs.Position - moviListDataStart));

                // 'idx1'
                WriteFourCc(bw, "idx1");
                bw.Write((uint)(frames.Count * 16));
                for (var i = 0; i < frames.Count; i++)
                {
                    WriteFourCc(bw, "00dc");
                    bw.Write(frames[i].IsKeyFrame ? 0x10u : 0x00u);
                    bw.Write(indexOffsets[i]);
                    bw.Write((uint)frames[i].Data.Length);
                }

                // Patch RIFF size
                PatchSize(fs, 4, (uint)(fs.Length - 8));
            }

            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }

            throw;
        }
    }

    private static void WriteFourCc(BinaryWriter bw, string fourCc)
    {
        bw.Write((byte)fourCc[0]);
        bw.Write((byte)fourCc[1]);
        bw.Write((byte)fourCc[2]);
        bw.Write((byte)fourCc[3]);
    }

    private static void PatchSize(FileStream fs, long position, uint size)
    {
        var saved = fs.Position;
        fs.Position = position;
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, size);
        fs.Write(buf);
        fs.Position = saved;
    }
}
