using System.Buffers.Binary;

namespace GvRv.Core.Services;

/// <summary>
/// Reads the status records that the server sends on the second 5550 connection while live video plays: 64-byte
/// records; a record of type 1 carries the time and a mask of the cameras with motion (bit 0 — camera 1).
/// The server sends such a record when the set of cameras with motion changes.
/// </summary>
public sealed class RemoteLiveStatusReader
{
    public const int RecordSize = 64;
    private const uint MotionRecordType = 1;
    private const int TimeOffset = 4;
    private const int MotionMaskOffset = 20;

    private readonly byte[] _pending = new byte[RecordSize];
    private int _pendingCount;

    /// <summary>Takes received bytes and returns the motion masks of the complete records among them, in order.</summary>
    public IReadOnlyList<uint> Feed(ReadOnlySpan<byte> data)
    {
        List<uint>? masks = null;
        while (!data.IsEmpty)
        {
            var take = Math.Min(RecordSize - _pendingCount, data.Length);
            data[..take].CopyTo(_pending.AsSpan(_pendingCount));
            _pendingCount += take;
            data = data[take..];
            if (_pendingCount < RecordSize)
            {
                break;
            }

            _pendingCount = 0;
            if (TryReadMotionMask(_pending, out var mask))
            {
                (masks ??= []).Add(mask);
            }
        }

        return masks ?? (IReadOnlyList<uint>)[];
    }

    /// <summary>The camera mask of a motion record; other records (and records without a valid time) are skipped.</summary>
    public static bool TryReadMotionMask(ReadOnlySpan<byte> record, out uint mask)
    {
        mask = 0;
        if (record.Length < RecordSize || BinaryPrimitives.ReadUInt32LittleEndian(record) != MotionRecordType)
        {
            return false;
        }

        var year = BinaryPrimitives.ReadUInt16LittleEndian(record[TimeOffset..]);
        var month = BinaryPrimitives.ReadUInt16LittleEndian(record[(TimeOffset + 2)..]);
        if (year is < 2000 or > 2100 || month is < 1 or > 12)
        {
            return false;
        }

        mask = BinaryPrimitives.ReadUInt32LittleEndian(record[MotionMaskOffset..]);
        return true;
    }

    /// <summary>Whether the camera (0-based index) has motion in <paramref name="mask"/>.</summary>
    public static bool HasMotion(uint mask, int cameraIndexZeroBased) =>
        cameraIndexZeroBased is >= 0 and < 32 && (mask & (1u << cameraIndexZeroBased)) != 0;
}
