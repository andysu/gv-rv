using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace GvRv.Core.Services;

/// <summary>
/// Inspects GeoVision AVI files and transparently repairs truncated or unindexed containers into a temp cache
/// without altering original archive files.
/// </summary>
public sealed class AviRepairService
{
    private const int HeaderScanBufferSize = 65536;
    private const int StreamCopyBufferSize = 65536;
    private const uint AviFlagKeyframe = 0x00000010u;

    private readonly string _cacheDirectory;
    private readonly long _maxCacheBytes;
    private readonly SemaphoreSlim[] _stripedLocks = CreateStripedLocks(16);
    private long _approxCacheBytes;

    public AviRepairService(string? cacheDirectory = null, long maxCacheBytes = 256L * 1024 * 1024)
    {
        if (maxCacheBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCacheBytes), "Cache limit must be positive.");
        }

        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(Path.GetTempPath(), "gv-rv", "repaired-avi")
            : cacheDirectory;
        _maxCacheBytes = maxCacheBytes;
    }

    public readonly record struct AviInspectionResult(bool IsHealthy, TimeSpan? Duration);

    public string CacheDirectory => _cacheDirectory;

    /// <summary>
    /// Inspects an AVI container's integrity and header-reported duration without reading frame payloads.
    /// </summary>
    public static AviInspectionResult InspectAvi(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return default;
        }

        try
        {
            var info = ResolveRecording(filePath);
            if (!info.Exists || info.Length < 12)
            {
                return default;
            }

            using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var scan = ScanHeader(stream, info.Length);
            var healthy = scan.IsAviWithMovi && !scan.NeedsRepair;
            return new AviInspectionResult(healthy, healthy ? scan.HeaderDuration : null);
        }
        catch (IOException)
        {
            return default;
        }
        catch (UnauthorizedAccessException)
        {
            return default;
        }
    }

    /// <summary>
    /// The file a recording path points to. A symbolic link reports its own size, not the size of the recording, so
    /// it is resolved; only reparse points are asked (other files need no extra call), and a link that cannot be
    /// resolved is used as it is.
    /// </summary>
    public static FileInfo ResolveRecording(string path)
    {
        var info = new FileInfo(path);
        try
        {
            if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                info.ResolveLinkTarget(returnFinalTarget: true) is FileInfo target)
            {
                return target;
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return info;
    }

    /// <summary>
    /// Checks quickly whether the AVI container has matching RIFF/movi sizes and an intact idx1 chunk.
    /// </summary>
    public static bool IsHealthyAvi(string filePath) => InspectAvi(filePath).IsHealthy;

    /// <summary>
    /// Returns either the original file path (if healthy or unrecoverable) or a repaired cached copy path.
    /// </summary>
    public async Task<string> EnsurePlayablePathAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            return sourcePath;
        }

        return await Task.Run(() => EnsurePlayablePathCore(sourcePath, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    public void ClearCache()
    {
        Interlocked.Exchange(ref _approxCacheBytes, 0);
        try
        {
            if (Directory.Exists(_cacheDirectory))
            {
                Directory.Delete(_cacheDirectory, recursive: true);
            }
        }
        catch
        {
            // Ignore locked or in-use cache files during cleanup.
        }
    }

    private string EnsurePlayablePathCore(string sourcePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        FileInfo sourceInfo;
        FileStream? inspectStream = null;
        HeaderScanResult scan;
        try
        {
            sourceInfo = ResolveRecording(sourcePath);
            if (!sourceInfo.Exists || sourceInfo.Length < 12)
            {
                return sourcePath;
            }

            inspectStream = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                StreamCopyBufferSize,
                FileOptions.SequentialScan);
            scan = ScanHeader(inspectStream, sourceInfo.Length);

            if (!scan.IsAviWithMovi || !scan.NeedsRepair)
            {
                return sourcePath;
            }

            var cachePath = BuildCachePath(sourcePath, sourceInfo.Length, sourceInfo.LastWriteTimeUtc.Ticks);
            var lockIdx = Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(cachePath)) % _stripedLocks.Length;
            var gate = _stripedLocks[lockIdx];
            gate.Wait(cancellationToken);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0)
                {
                    TryTouchAccessTime(cachePath);
                    return cachePath;
                }

                Directory.CreateDirectory(_cacheDirectory);
                var tmpPath = $"{cachePath}.tmp.{Guid.NewGuid():N}";
                try
                {
                    inspectStream.Seek(0, SeekOrigin.Begin);
                    var repairedFrames = RepairToTempFile(inspectStream, tmpPath, scan, sourceInfo.Length, cancellationToken, out var writtenBytes);
                    if (repairedFrames <= 0)
                    {
                        DeleteQuietly(tmpPath);
                        return sourcePath;
                    }

                    File.Move(tmpPath, cachePath, overwrite: true);
                    var newTotal = Interlocked.Add(ref _approxCacheBytes, writtenBytes);
                    if (newTotal > _maxCacheBytes)
                    {
                        PruneCacheIfNeeded(preservePath: cachePath);
                    }

                    return cachePath;
                }
                catch
                {
                    DeleteQuietly(tmpPath);
                    throw;
                }
            }
            finally
            {
                gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (IOException)
        {
            return sourcePath;
        }
        catch (UnauthorizedAccessException)
        {
            return sourcePath;
        }
        finally
        {
            inspectStream?.Dispose();
        }
    }

    private static HeaderScanResult ScanHeader(FileStream stream, long fileLength)
    {
        var scanLen = (int)Math.Min(HeaderScanBufferSize, fileLength);
        var buf = new byte[scanLen];
        var bytesRead = ReadExactUpTo(stream, buf, scanLen);
        if (bytesRead < 12)
        {
            return default;
        }

        if (buf[0] != (byte)'R' || buf[1] != (byte)'I' || buf[2] != (byte)'F' || buf[3] != (byte)'F' ||
            buf[8] != (byte)'A' || buf[9] != (byte)'V' || buf[10] != (byte)'I' || buf[11] != (byte)' ')
        {
            return default;
        }

        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(4, 4));
        var strhLengthOffsets = new List<int>(4);
        var avihFramesOffset = -1;
        var moviOffset = -1;
        uint moviDeclaredSize = 0;
        uint avihMicroSecPerFrame = 0;
        uint avihTotalFrames = 0;
        uint vidsScale = 0;
        uint vidsRate = 0;
        uint vidsLength = 0;
        var foundVidsStream = false;

        var pos = 12;
        while (pos + 8 <= bytesRead)
        {
            var sz = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos + 4, 4));
            if (MatchesFourCc(buf, pos, "LIST"))
            {
                if (pos + 12 > bytesRead)
                {
                    break;
                }

                if (MatchesFourCc(buf, pos + 8, "movi"))
                {
                    moviOffset = pos;
                    moviDeclaredSize = sz;
                    break;
                }

                pos += 12;
                continue;
            }

            if (MatchesFourCc(buf, pos, "avih") && pos + 8 + 20 <= bytesRead)
            {
                avihMicroSecPerFrame = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos + 8, 4));
                avihFramesOffset = pos + 8 + 16;
                avihTotalFrames = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(avihFramesOffset, 4));
            }
            else if (MatchesFourCc(buf, pos, "strh") && pos + 8 + 36 <= bytesRead)
            {
                strhLengthOffsets.Add(pos + 8 + 32);
                if (!foundVidsStream && MatchesFourCc(buf, pos + 8, "vids"))
                {
                    foundVidsStream = true;
                    vidsScale = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos + 8 + 20, 4));
                    vidsRate = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos + 8 + 24, 4));
                    vidsLength = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos + 8 + 32, 4));
                }
            }

            var step = 8L + sz + (sz & 1u);
            if (step <= 8 || pos + step > bytesRead)
            {
                break;
            }

            pos += (int)step;
        }

        if (moviOffset < 0)
        {
            return default;
        }

        TimeSpan? headerDuration = null;
        if (foundVidsStream && vidsScale > 0 && vidsRate > 0 && vidsLength > 0)
        {
            var seconds = (double)vidsLength * vidsScale / vidsRate;
            if (seconds > 0 && seconds < 86400 * 7)
            {
                headerDuration = TimeSpan.FromSeconds(seconds);
            }
        }
        else if (avihMicroSecPerFrame > 0 && avihTotalFrames > 0)
        {
            var seconds = (double)avihTotalFrames * avihMicroSecPerFrame / 1_000_000.0;
            if (seconds > 0 && seconds < 86400 * 7)
            {
                headerDuration = TimeSpan.FromSeconds(seconds);
            }
        }

        var expectedRiffEnd = 8L + riffSize;
        var expectedMoviEnd = moviOffset + 8L + moviDeclaredSize + (moviDeclaredSize & 1u);
        var hasSizeMismatch = expectedRiffEnd != fileLength || expectedMoviEnd > fileLength;
        var hasIdx1 = !hasSizeMismatch && CheckIdx1Present(stream, expectedMoviEnd, fileLength);

        return new HeaderScanResult(
            IsAviWithMovi: true,
            NeedsRepair: hasSizeMismatch || !hasIdx1,
            MoviOffset: moviOffset,
            AvihFramesOffset: avihFramesOffset,
            StrhLengthOffsets: strhLengthOffsets,
            HeaderDuration: headerDuration);
    }

    private static bool CheckIdx1Present(FileStream stream, long offsetAfterMovi, long fileLength)
    {
        var tagBuf = new byte[8];
        var pos = offsetAfterMovi;
        for (var hops = 0; hops < 4 && pos + 8 <= fileLength; hops++)
        {
            stream.Seek(pos, SeekOrigin.Begin);
            if (ReadExactUpTo(stream, tagBuf, 8) < 8)
            {
                return false;
            }

            if (MatchesFourCc(tagBuf, 0, "idx1"))
            {
                return true;
            }

            if (!MatchesFourCc(tagBuf, 0, "JUNK"))
            {
                return false;
            }

            var junkSize = BinaryPrimitives.ReadUInt32LittleEndian(tagBuf.AsSpan(4, 4));
            pos += 8L + junkSize + (junkSize & 1u);
        }

        return false;
    }

    private static int RepairToTempFile(
        FileStream src,
        string dstPath,
        HeaderScanResult scan,
        long fileLength,
        CancellationToken cancellationToken,
        out long writtenBytes)
    {
        writtenBytes = 0;
        using var dst = new FileStream(dstPath, FileMode.Create, FileAccess.Write, FileShare.None, StreamCopyBufferSize);

        var copyBuf = new byte[StreamCopyBufferSize];
        var headerPrefixLen = scan.MoviOffset + 12;
        CopyBytes(src, dst, headerPrefixLen, copyBuf, cancellationToken);

        var entries = new List<Idx1Entry>(256);
        var streamFrameCounts = new Dictionary<int, uint>();
        var chunkHdr = new byte[8];
        long cursor = headerPrefixLen;
        long lastValidEnd = cursor;
        var hasAnyDbChunk = false;

        while (cursor + 8 <= fileLength)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var hdrRead = ReadExactUpTo(src, chunkHdr, 8);
            if (hdrRead < 8 || !IsPrintableAsciiFourCc(chunkHdr))
            {
                break;
            }

            if (MatchesFourCc(chunkHdr, 0, "idx1"))
            {
                break;
            }

            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(chunkHdr.AsSpan(4, 4));
            var pad = chunkSize & 1u;
            var payloadPlusPad = (long)chunkSize + pad;
            if (chunkSize > int.MaxValue || cursor + 8 + payloadPlusPad > fileLength)
            {
                break;
            }

            dst.Write(chunkHdr, 0, 8);
            CopyBytes(src, dst, payloadPlusPad, copyBuf, cancellationToken);

            var fourCc = BinaryPrimitives.ReadUInt32LittleEndian(chunkHdr.AsSpan(0, 4));
            var isKeyframe = (chunkHdr[2] == (byte)'d' && chunkHdr[3] == (byte)'b') ||
                             (chunkHdr[2] == (byte)'w' && chunkHdr[3] == (byte)'b');
            if (chunkHdr[2] == (byte)'d' && chunkHdr[3] == (byte)'b')
            {
                hasAnyDbChunk = true;
            }

            var relOffset = checked((uint)(cursor - (scan.MoviOffset + 8)));
            entries.Add(new Idx1Entry(fourCc, isKeyframe ? AviFlagKeyframe : 0u, relOffset, chunkSize));

            if (chunkHdr[0] >= (byte)'0' && chunkHdr[0] <= (byte)'9' &&
                chunkHdr[1] >= (byte)'0' && chunkHdr[1] <= (byte)'9')
            {
                var streamIdx = (chunkHdr[0] - (byte)'0') * 10 + (chunkHdr[1] - (byte)'0');
                streamFrameCounts[streamIdx] = streamFrameCounts.GetValueOrDefault(streamIdx) + 1;
            }

            cursor += 8 + payloadPlusPad;
            lastValidEnd = cursor;
        }

        var primaryVideoFrames = streamFrameCounts.GetValueOrDefault(0);
        if (primaryVideoFrames == 0 || lastValidEnd <= headerPrefixLen)
        {
            return 0;
        }

        // If a stream used only '00dc' chunks without any '00db' marker, mark the very first video frame as a keyframe.
        if (!hasAnyDbChunk && entries.Count > 0)
        {
            entries[0] = entries[0] with { Flags = AviFlagKeyframe };
        }

        var idx1Size = checked((uint)(entries.Count * 16));
        Span<byte> idxHdr = stackalloc byte[8];
        idxHdr[0] = (byte)'i';
        idxHdr[1] = (byte)'d';
        idxHdr[2] = (byte)'x';
        idxHdr[3] = (byte)'1';
        BinaryPrimitives.WriteUInt32LittleEndian(idxHdr.Slice(4, 4), idx1Size);
        dst.Write(idxHdr);

        Span<byte> idxRecord = stackalloc byte[16];
        foreach (var entry in entries)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(idxRecord.Slice(0, 4), entry.FourCc);
            BinaryPrimitives.WriteUInt32LittleEndian(idxRecord.Slice(4, 4), entry.Flags);
            BinaryPrimitives.WriteUInt32LittleEndian(idxRecord.Slice(8, 4), entry.RelOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(idxRecord.Slice(12, 4), entry.Size);
            dst.Write(idxRecord);
        }

        var totalLen = lastValidEnd + 8L + idx1Size;
        var moviListSize = lastValidEnd - (scan.MoviOffset + 8L);
        if (totalLen - 8 > uint.MaxValue || moviListSize > uint.MaxValue)
        {
            return 0;
        }

        Span<byte> u32Buf = stackalloc byte[4];
        WritePatchedUInt32(dst, 4, (uint)(totalLen - 8), u32Buf);
        WritePatchedUInt32(dst, scan.MoviOffset + 4, (uint)moviListSize, u32Buf);

        if (scan.AvihFramesOffset >= 0)
        {
            WritePatchedUInt32(dst, scan.AvihFramesOffset, primaryVideoFrames, u32Buf);
        }

        for (var i = 0; i < scan.StrhLengthOffsets.Count; i++)
        {
            WritePatchedUInt32(dst, scan.StrhLengthOffsets[i], streamFrameCounts.GetValueOrDefault(i), u32Buf);
        }

        dst.Flush();
        writtenBytes = totalLen;
        return (int)primaryVideoFrames;
    }

    private string BuildCachePath(string sourcePath, long length, long lastWriteTicksUtc)
    {
        var keyMaterial = $"{sourcePath}|{length}|{lastWriteTicksUtc}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keyMaterial)))[..16];
        var fileName = Path.GetFileName(sourcePath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = "clip.avi";
        }

        return Path.Combine(_cacheDirectory, $"{hash}_{fileName}");
    }

    private void PruneCacheIfNeeded(string preservePath)
    {
        try
        {
            var dirInfo = new DirectoryInfo(_cacheDirectory);
            if (!dirInfo.Exists)
            {
                return;
            }

            var files = dirInfo.GetFiles("*.avi")
                .OrderBy(static f => f.LastAccessTimeUtc)
                .ToList();

            var totalBytes = files.Sum(static f => f.Length);
            foreach (var file in files)
            {
                if (totalBytes <= _maxCacheBytes)
                {
                    break;
                }

                if (string.Equals(file.FullName, preservePath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    var len = file.Length;
                    file.Delete();
                    totalBytes -= len;
                }
                catch
                {
                    // Skip files currently held open by MediaElement.
                }
            }

            Interlocked.Exchange(ref _approxCacheBytes, totalBytes);
        }
        catch
        {
            // Cache pruning failure is non-fatal.
        }
    }

    private static void WritePatchedUInt32(FileStream stream, long offset, uint value, Span<byte> scratch)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(scratch, value);
        stream.Seek(offset, SeekOrigin.Begin);
        stream.Write(scratch);
    }

    private static void CopyBytes(Stream src, Stream dst, long count, byte[] buffer, CancellationToken cancellationToken)
    {
        var remaining = count;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var toRead = (int)Math.Min(buffer.Length, remaining);
            var read = src.Read(buffer, 0, toRead);
            if (read <= 0)
            {
                throw new EndOfStreamException("Unexpected end of stream while reading AVI data.");
            }

            dst.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    private static int ReadExactUpTo(Stream stream, byte[] buffer, int count)
    {
        var total = 0;
        while (total < count)
        {
            var read = stream.Read(buffer, total, count - total);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static bool MatchesFourCc(byte[] buf, int offset, string fourCc) =>
        buf[offset] == (byte)fourCc[0] &&
        buf[offset + 1] == (byte)fourCc[1] &&
        buf[offset + 2] == (byte)fourCc[2] &&
        buf[offset + 3] == (byte)fourCc[3];

    private static bool IsPrintableAsciiFourCc(byte[] buf) =>
        buf[0] >= 0x20 && buf[0] <= 0x7E &&
        buf[1] >= 0x20 && buf[1] <= 0x7E &&
        buf[2] >= 0x20 && buf[2] <= 0x7E &&
        buf[3] >= 0x20 && buf[3] <= 0x7E;

    private static SemaphoreSlim[] CreateStripedLocks(int count)
    {
        var locks = new SemaphoreSlim[count];
        for (var i = 0; i < count; i++)
        {
            locks[i] = new SemaphoreSlim(1, 1);
        }

        return locks;
    }

    private static void TryTouchAccessTime(string path)
    {
        try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch { }
    }

    private static void DeleteQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private readonly record struct HeaderScanResult(
        bool IsAviWithMovi,
        bool NeedsRepair,
        int MoviOffset,
        int AvihFramesOffset,
        List<int> StrhLengthOffsets,
        TimeSpan? HeaderDuration);

    private readonly record struct Idx1Entry(uint FourCc, uint Flags, uint RelOffset, uint Size);
}
