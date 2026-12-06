using System.Buffers.Binary;

namespace GvRv.Core.Services;

/// <summary>
/// Represents the 64-byte GeoVision GVNet packet header inside an IOCPLink frame.
/// </summary>
public readonly record struct GvNetHeader(
    byte Marker,
    byte Type,
    byte Command,
    byte Direction,
    uint ChannelId,
    uint PayloadLength,
    uint RequestId,
    uint Flags)
{
    public const int Size = 64;

    public static bool TryParse(ReadOnlySpan<byte> payload, out GvNetHeader header)
    {
        if (payload.Length < Size)
        {
            header = default;
            return false;
        }

        header = new GvNetHeader(
            Marker: payload[0],
            Type: payload[1],
            Command: payload[2],
            Direction: payload[3],
            ChannelId: BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4)),
            PayloadLength: BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(8, 4)),
            RequestId: BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(12, 4)),
            Flags: BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(16, 4)));
        return true;
    }

    public void WriteTo(Span<byte> destination)
    {
        if (destination.Length < Size)
        {
            throw new ArgumentException($"Destination span must be at least {Size} bytes.", nameof(destination));
        }

        destination.Slice(0, Size).Clear();
        destination[0] = Marker;
        destination[1] = Type;
        destination[2] = Command;
        destination[3] = Direction;
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(4, 4), ChannelId);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(8, 4), PayloadLength);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(12, 4), RequestId);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(16, 4), Flags);
    }
}

/// <summary>
/// Helpers for 16-byte Win32 SYSTEMTIME structures used in GeoVision binary packets.
/// </summary>
public static class GeoSystemTime
{
    public const int Size = 16;

    public static bool TryRead(ReadOnlySpan<byte> source, out DateTime value)
    {
        if (source.Length < Size)
        {
            value = default;
            return false;
        }

        var year = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(0, 2));
        var month = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(2, 2));
        // bytes 4..5: DayOfWeek
        var day = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(6, 2));
        var hour = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(8, 2));
        var minute = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(10, 2));
        var second = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(12, 2));
        var millisecond = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(14, 2));

        if (year is < 1970 or > 2200 ||
            month is < 1 or > 12 ||
            day is < 1 or > 31 ||
            hour > 23 ||
            minute > 59 ||
            second > 59 ||
            millisecond > 999)
        {
            value = default;
            return false;
        }

        try
        {
            value = new DateTime(year, month, day, hour, minute, second, millisecond, DateTimeKind.Local);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            value = default;
            return false;
        }
    }

    public static void Write(Span<byte> destination, DateTime value)
    {
        if (destination.Length < Size)
        {
            throw new ArgumentException($"Destination span must be at least {Size} bytes.", nameof(destination));
        }

        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0, 2), (ushort)value.Year);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), (ushort)value.Month);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4, 2), (ushort)value.DayOfWeek);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(6, 2), (ushort)value.Day);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(8, 2), (ushort)value.Hour);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(10, 2), (ushort)value.Minute);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(12, 2), (ushort)value.Second);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(14, 2), (ushort)value.Millisecond);
    }
}

/// <summary>
/// Framing codec for GeoVision IOCPLink packets: [0x00, uint32_le payloadLength, payload...].
/// </summary>
public static class IocpFrameCodec
{
    public const byte FrameMarker = 0x00;
    public const int HeaderSize = 5;
    public const int DefaultMaxFrameLength = 16 * 1024 * 1024;

    public static byte[] EncodeFrame(ReadOnlySpan<byte> payload)
    {
        var frame = new byte[HeaderSize + payload.Length];
        frame[0] = FrameMarker;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(1, 4), (uint)payload.Length);
        payload.CopyTo(frame.AsSpan(HeaderSize));
        return frame;
    }

    public static bool TryReadHeader(
        ReadOnlySpan<byte> header5,
        out int payloadLength,
        int maxFrameLength = DefaultMaxFrameLength)
    {
        payloadLength = 0;
        if (header5.Length < HeaderSize || header5[0] != FrameMarker)
        {
            return false;
        }

        var rawLen = BinaryPrimitives.ReadUInt32LittleEndian(header5.Slice(1, 4));
        if (rawLen == 0 || rawLen > (uint)maxFrameLength)
        {
            return false;
        }

        payloadLength = (int)rawLen;
        return true;
    }

    public static async Task<byte[]?> ReadPayloadAsync(
        Stream stream,
        int maxFrameLength = DefaultMaxFrameLength,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var header = new byte[HeaderSize];
        var read = await ReadExactOrZeroAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return null;
        }

        if (!TryReadHeader(header, out var payloadLen, maxFrameLength))
        {
            throw new InvalidDataException(
                $"Invalid IOCPLink frame header (marker=0x{header[0]:X2}, len={BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(1, 4))}).");
        }

        var payload = new byte[payloadLen];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return payload;
    }

    private static async Task<int> ReadExactOrZeroAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                if (offset == 0)
                {
                    return 0;
                }

                throw new EndOfStreamException("Unexpected end of stream while reading IOCPLink frame header.");
            }

            offset += n;
        }

        return offset;
    }
}
