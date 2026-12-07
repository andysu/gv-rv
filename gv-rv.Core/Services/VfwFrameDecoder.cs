using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace GvRv.Core.Services;

/// <summary>
/// Streaming Video for Windows (VFW) frame decoder (msvfw32.dll) for GeoVision and standard AVI codecs.
/// </summary>
public sealed class VfwFrameDecoder : IVideoFrameDecoder
{
    private const uint IcModeDecompress = 2;
    private const uint IcmUser = 0x4000;
    private const uint IcmDecompressBegin = IcmUser + 12;
    private const uint IcmDecompressEnd = IcmUser + 14;

    private readonly IntPtr _hic;
    private readonly IntPtr _pInFmt;
    private readonly IntPtr _pOutFmt;
    private readonly IntPtr _pOutData;
    private readonly int _outDataSize;
    private readonly byte[] _scratchOut;
    private IntPtr _pInData;
    private int _inDataCapacity;
    private byte[] _scratchIn = [];
    private bool _disposed;

    private VfwFrameDecoder(
        IntPtr hic,
        IntPtr pInFmt,
        IntPtr pOutFmt,
        IntPtr pOutData,
        int outDataSize,
        int width,
        int height,
        int outputStride)
    {
        _hic = hic;
        _pInFmt = pInFmt;
        _pOutFmt = pOutFmt;
        _pOutData = pOutData;
        _outDataSize = outDataSize;
        Width = width;
        Height = height;
        OutputStride = outputStride;
        _scratchOut = new byte[outDataSize];
    }

    public int Width { get; }

    public int Height { get; }

    public int OutputStride { get; }

    public int OutputSize => _outDataSize;

    public static VfwFrameDecoder? TryCreate(byte[] bitmapInfoHeader, uint handlerFourCc = 0)
    {
        if (bitmapInfoHeader is null || bitmapInfoHeader.Length < 40)
        {
            return null;
        }

        var width = BinaryPrimitives.ReadInt32LittleEndian(bitmapInfoHeader.AsSpan(4, 4));
        var height = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(bitmapInfoHeader.AsSpan(8, 4)));
        var compressionFourCc = BinaryPrimitives.ReadUInt32LittleEndian(bitmapInfoHeader.AsSpan(16, 4));
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        if (handlerFourCc == 0)
        {
            handlerFourCc = compressionFourCc;
        }

        var vidc = (uint)('v' | ('i' << 8) | ('d' << 16) | ('c' << 24));
        var hic = ICOpen(vidc, handlerFourCc, IcModeDecompress);
        if (hic == IntPtr.Zero && compressionFourCc != 0 && compressionFourCc != handlerFourCc)
        {
            hic = ICOpen(vidc, compressionFourCc, IcModeDecompress);
        }

        if (hic == IntPtr.Zero)
        {
            return null;
        }

        var stride = (width * 3 + 3) & ~3;
        var outSize = (uint)(stride * height);
        var inFmtBytes = (byte[])bitmapInfoHeader.Clone();
        var outFmtBytes = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(outFmtBytes.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(outFmtBytes.AsSpan(4, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(outFmtBytes.AsSpan(8, 4), height);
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
        return new VfwFrameDecoder(hic, pIn, pOut, pOutData, (int)outSize, width, height, stride);
    }

    /// <summary>Top-down BGR24 decode (<see cref="IVideoFrameDecoder"/>).</summary>
    public bool TryDecode(ReadOnlySpan<byte> compressedFrame, Span<byte> output) =>
        TryDecodeBgr24(compressedFrame, output, topDown: true);

    public bool TryDecodeBgr24(ReadOnlySpan<byte> compressedFrame, Span<byte> outputBgr24, bool topDown = false)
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
        if (!topDown)
        {
            _scratchOut.CopyTo(outputBgr24);
            return true;
        }

        // VFW BI_RGB output is bottom-up; flip scanlines for top-down WPF WriteableBitmap.
        var stride = OutputStride;
        for (var y = 0; y < Height; y++)
        {
            var srcRow = _scratchOut.AsSpan((Height - 1 - y) * stride, stride);
            var dstRow = outputBgr24.Slice(y * stride, stride);
            srcRow.CopyTo(dstRow);
        }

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
