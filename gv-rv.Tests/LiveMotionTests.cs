using System.Buffers.Binary;
using GvLive.Avalonia;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class LiveMotionTests
{
    private static byte[] Record(uint type, uint mask, ushort year = 2026, ushort month = 12)
    {
        var record = new byte[RemoteLiveStatusReader.RecordSize];
        BinaryPrimitives.WriteUInt32LittleEndian(record, type);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), year);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), month);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(10), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(20), mask);
        record[40] = 0xAB; // the rest of a record is not used
        return record;
    }

    [Fact]
    public void StatusReader_ReturnsMasksOfMotionRecordsAcrossReads()
    {
        var data = Record(2, 0xFFFF).Concat(Record(1, 0x40)).Concat(Record(1, 0x120)).Concat(Record(1, 0x7, year: 0)).Concat(Record(1, 0)).ToArray();
        var reader = new RemoteLiveStatusReader();

        // Pieces that cut records in the middle.
        var masks = new List<uint>();
        foreach (var size in new[] { 10, 60, 100, 3, 147 })
        {
            masks.AddRange(reader.Feed(data.AsSpan(0, Math.Min(size, data.Length))));
            data = data[Math.Min(size, data.Length)..];
        }

        Assert.Empty(data);
        // The record of type 2 and the one without a valid time are skipped.
        Assert.Equal(new uint[] { 0x40, 0x120, 0 }, masks);
    }

    [Theory]
    [InlineData(0x40u, 6, true)]
    [InlineData(0x40u, 5, false)]
    [InlineData(0x100u, 8, true)]
    [InlineData(0x1u, 0, true)]
    [InlineData(0xFFFFFFFFu, 32, false)]
    [InlineData(0xFFFFFFFFu, -1, false)]
    public void StatusReader_MaskBitIsTheCamera(uint mask, int cameraIndex, bool expected) =>
        Assert.Equal(expected, RemoteLiveStatusReader.HasMotion(mask, cameraIndex));

    [Fact]
    public void MotionHold_StaysOnShortlyAfterMotionEnds()
    {
        var hold = new MotionHold(TimeSpan.FromSeconds(2));
        var t = new DateTime(2026, 12, 8, 17, 0, 0, DateTimeKind.Utc);

        Assert.False(hold.Update(false, t));
        Assert.True(hold.Update(true, t));
        Assert.Null(hold.OffAt);
        Assert.True(hold.Update(false, t.AddSeconds(1)));
        Assert.Equal(t.AddSeconds(3), hold.OffAt);
        Assert.True(hold.IsOn(t.AddSeconds(2.9)));
        Assert.False(hold.IsOn(t.AddSeconds(3)));
    }

    [Fact]
    public void MotionHold_MotionAgainWithinTheHoldKeepsItOn()
    {
        var hold = new MotionHold(TimeSpan.FromSeconds(2));
        var t = new DateTime(2026, 12, 8, 17, 0, 0, DateTimeKind.Utc);

        hold.Update(true, t);
        hold.Update(false, t.AddSeconds(1));
        Assert.True(hold.Update(true, t.AddSeconds(2)));
        Assert.True(hold.IsOn(t.AddSeconds(10)));
        hold.Reset();
        Assert.False(hold.IsOn(t.AddSeconds(10)));
    }
}
