using System.Buffers.Binary;

namespace GvRv.Core.Services;

/// <summary>
/// Reads the first video stream of a whole AVI file held in memory: its BITMAPINFOHEADER (<c>strf</c>) and the
/// payloads of its <c>00dc</c>/<c>00db</c> chunks in file order. For tools and tests; playback uses the index instead.
/// </summary>
public static class AviVideoReader
{
    public sealed record AviVideo(byte[] BitmapInfoHeader, IReadOnlyList<byte[]> Frames);

    public static AviVideo Read(string path) => Read(File.ReadAllBytes(path));

    public static AviVideo Read(byte[] avi)
    {
        var data = avi.AsSpan();
        var strh = FindVideoStreamHeader(data);
        if (strh < 0)
        {
            throw new InvalidDataException("No video stream header (strh/vids).");
        }

        var strfOffset = data[strh..].IndexOf("strf"u8);
        if (strfOffset < 0)
        {
            throw new InvalidDataException("No video stream format (strf).");
        }

        var strf = strh + strfOffset;
        var strfSize = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(strf + 4, 4));
        if (strfSize < 40 || strf + 8 + strfSize > data.Length)
        {
            throw new InvalidDataException("Video stream format (strf) is shorter than BITMAPINFOHEADER.");
        }

        var header = data.Slice(strf + 8, strfSize).ToArray();
        var movi = data.IndexOf("movi"u8);
        if (movi < 4)
        {
            throw new InvalidDataException("No movi list.");
        }

        var frames = new List<byte[]>();
        var moviSize = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(movi - 4, 4));
        var end = moviSize > 0 ? Math.Min(data.Length, movi + moviSize) : data.Length;
        var position = movi + 4;
        while (position + 8 <= end)
        {
            var id = data.Slice(position, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(position + 4, 4));
            if (id.SequenceEqual("LIST"u8))
            {
                position += 12;
                continue;
            }

            if (size < 0 || position + 8 + size > data.Length)
            {
                break;
            }

            if ((id.SequenceEqual("00dc"u8) || id.SequenceEqual("00db"u8)) && size > 0)
            {
                frames.Add(data.Slice(position + 8, size).ToArray());
            }

            position += 8 + size + (size & 1);
        }

        return new AviVideo(header, frames);
    }

    // "strh", chunk size, then fccType "vids".
    private static int FindVideoStreamHeader(ReadOnlySpan<byte> data)
    {
        var position = 0;
        while (true)
        {
            var found = data[position..].IndexOf("strh"u8);
            if (found < 0)
            {
                return -1;
            }

            var strh = position + found;
            if (strh + 12 <= data.Length && data.Slice(strh + 8, 4).SequenceEqual("vids"u8))
            {
                return strh;
            }

            position = strh + 4;
        }
    }
}
