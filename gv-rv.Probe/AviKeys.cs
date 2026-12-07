using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using GvRv.Core.Services;

namespace GvRv.Probe;

/// <summary>
/// Offline AVI analysis for item 52.1: key frames from the bitstream vs idx1 flags, key frame interval,
/// VFW decode time per frame, and whether a key frame decodes identically with a fresh decoder.
/// </summary>
internal static class AviKeys
{
    private const uint AviIfKeyFrame = 0x10;

    private sealed record VideoChunk(int DataPos, int Size);

    public static void Run(string path)
    {
        // Closes the codec Defog/Stabilization dialog that otherwise blocks decoding until OK is pressed.
        using var codecDialogSuppressor = CodecDialogSuppressor.StartOnDedicatedThread();
        var files = Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*.avi", SearchOption.TopDirectoryOnly).OrderBy(static f => f).ToList()
            : new List<string> { path };

        foreach (var file in files)
        {
            Console.WriteLine($"=== {file}");
            try
            {
                Analyze(file);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"ERROR: {ex.GetType().Name}: {ex.Message}");
            }

            Console.WriteLine();
        }
    }

    private static void Analyze(string file)
    {
        var bytes = File.ReadAllBytes(file);
        if (bytes.Length < 12 || Ascii(bytes, 0) != "RIFF" || Ascii(bytes, 8) != "AVI ")
        {
            Console.WriteLine("Not a RIFF/AVI file.");
            return;
        }

        byte[]? bih = null;
        double fps = 0;
        var chunks = new List<VideoChunk>();
        var idxKeyFlags = new List<bool>();
        WalkTopLevel(bytes, ref bih, ref fps, chunks, idxKeyFlags);

        if (bih is null || chunks.Count == 0)
        {
            Console.WriteLine($"No video stream format or frames (bih={(bih is null ? "missing" : "ok")}, frames={chunks.Count}).");
            return;
        }

        var width = BinaryPrimitives.ReadInt32LittleEndian(bih.AsSpan(4, 4));
        var height = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(bih.AsSpan(8, 4)));
        var fourCc = Encoding.ASCII.GetString(bih, 16, 4);
        var totalMb = chunks.Sum(static c => (long)c.Size) / 1024.0 / 1024.0;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Format: {fourCc} {width}x{height}, frames={chunks.Count}, fps={fps:F2}, duration={(fps > 0 ? chunks.Count / fps : 0):F1} s, video={totalMb:F2} MB"));

        // 1. Bitstream classification.
        var kinds = chunks.Select(c => VideoKeyFrameDetector.Classify(bytes.AsSpan(c.DataPos, c.Size), fourCc)).ToList();
        var histogram = kinds.GroupBy(static k => k).OrderBy(static g => g.Key)
            .Select(static g => $"{g.Key}={g.Count()}");
        Console.WriteLine($"Bitstream frame kinds: {string.Join(", ", histogram)}");

        var keyIdx = Enumerable.Range(0, kinds.Count).Where(i => kinds[i] == VideoFrameKind.Intra).ToList();
        Console.WriteLine($"Key frames (bitstream): {keyIdx.Count}; first indices: [{string.Join(", ", keyIdx.Take(20))}]");
        if (keyIdx.Count >= 2)
        {
            var gaps = keyIdx.Zip(keyIdx.Skip(1), static (a, b) => b - a).ToList();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Key interval (frames): min={gaps.Min()}, avg={gaps.Average():F1}, max={gaps.Max()}, constant={(gaps.Distinct().Count() == 1 ? "yes" : "no")}"));
        }

        var keySizes = keyIdx.Select(i => chunks[i].Size).DefaultIfEmpty(0);
        var otherSizes = Enumerable.Range(0, chunks.Count).Where(i => kinds[i] != VideoFrameKind.Intra).Select(i => chunks[i].Size).DefaultIfEmpty(0);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Avg size: key={keySizes.Average() / 1024:F1} KB, other={otherSizes.Average() / 1024:F1} KB"));

        // 2. Container flags vs bitstream.
        if (idxKeyFlags.Count == 0)
        {
            Console.WriteLine("idx1: missing");
        }
        else
        {
            var n = Math.Min(idxKeyFlags.Count, kinds.Count);
            var idxKeys = Enumerable.Range(0, idxKeyFlags.Count).Count(i => idxKeyFlags[i]);
            var mismatches = Enumerable.Range(0, n).Where(i => idxKeyFlags[i] != (kinds[i] == VideoFrameKind.Intra)).ToList();
            Console.WriteLine($"idx1: entries={idxKeyFlags.Count}, key flags={idxKeys}, mismatches vs bitstream={mismatches.Count}; first: [{string.Join(", ", mismatches.Take(10))}]");
        }

        // 3. VFW decode timing and key frame independence.
        using var decoder = VfwFrameDecoder.TryCreate(bih);
        if (decoder is null)
        {
            Console.WriteLine($"VFW decoder for {fourCc}: not available (codec not installed?).");
            return;
        }

        var checkKeys = keyIdx.Where(i => i > 0 && i + 2 < chunks.Count).Take(3).ToList();
        var watched = new HashSet<int>(checkKeys.SelectMany(static k => new[] { k, k + 2 }));
        var snapshots = new Dictionary<int, byte[]>();
        var outBuf = new byte[decoder.OutputSize];
        var failures = 0;
        var perFrameMs = new List<double>(chunks.Count);
        var sw = new Stopwatch();
        for (var i = 0; i < chunks.Count; i++)
        {
            sw.Restart();
            var ok = decoder.TryDecodeBgr24(bytes.AsSpan(chunks[i].DataPos, chunks[i].Size), outBuf);
            sw.Stop();
            perFrameMs.Add(sw.Elapsed.TotalMilliseconds);
            if (!ok)
            {
                failures++;
            }
            else if (watched.Contains(i))
            {
                snapshots[i] = (byte[])outBuf.Clone();
            }
        }

        var avg = perFrameMs.Average();
        var p95 = perFrameMs.OrderBy(static x => x).ElementAt((int)Math.Floor(perFrameMs.Count * 0.95));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Decode (sequential): avg={avg:F2} ms, p95={p95:F2} ms, max={perFrameMs.Max():F2} ms, failures={failures}, max decode fps={(avg > 0 ? 1000 / avg : 0):F0} (needed at 8x: {fps * 8:F0})"));

        foreach (var k in checkKeys)
        {
            using var fresh = VfwFrameDecoder.TryCreate(bih);
            if (fresh is null)
            {
                break;
            }

            var results = new List<string>();
            for (var i = k; i <= k + 2; i++)
            {
                var ok = fresh.TryDecodeBgr24(bytes.AsSpan(chunks[i].DataPos, chunks[i].Size), outBuf);
                if (i == k || i == k + 2)
                {
                    results.Add(!ok
                        ? $"#{i}: decode failed"
                        : snapshots.TryGetValue(i, out var snap)
                            ? $"#{i}: {(snap.AsSpan().SequenceEqual(outBuf) ? "identical" : $"differs ({CountDiff(snap, outBuf)} bytes)")}"
                            : $"#{i}: no sequential snapshot");
                }
            }

            Console.WriteLine($"Fresh decoder from key #{k}: {string.Join("; ", results)}");
        }

        // Control: a non-key frame with a fresh decoder should not match the sequential result.
        var control = Enumerable.Range(1, chunks.Count - 1).FirstOrDefault(i => kinds[i] != VideoFrameKind.Intra && watched.Contains(i));
        if (control > 0)
        {
            using var fresh = VfwFrameDecoder.TryCreate(bih);
            if (fresh is not null)
            {
                var ok = fresh.TryDecodeBgr24(bytes.AsSpan(chunks[control].DataPos, chunks[control].Size), outBuf);
                var verdict = !ok
                    ? "decode failed"
                    : !snapshots.TryGetValue(control, out var snap)
                        ? "no sequential snapshot"
                        : snap.AsSpan().SequenceEqual(outBuf)
                            ? "identical (frame is independent)"
                            : $"differs ({CountDiff(snap, outBuf)} bytes, depends on previous frames)";
                Console.WriteLine($"Control: non-key #{control} with fresh decoder: {verdict}");
            }
        }

        // RemotePlaybackSession after a seek or a key-frames-only jump: the key frame is decoded twice, the second output is shown.
        // "after a jump" continues the decoder that has just decoded other frames (end of file or the previous key frame).
        foreach (var k in checkKeys)
        {
            if (!snapshots.TryGetValue(k, out var expected))
            {
                continue;
            }

            using var fresh = VfwFrameDecoder.TryCreate(bih);
            if (fresh is null)
            {
                break;
            }

            var keyData = bytes.AsSpan(chunks[k].DataPos, chunks[k].Size);
            var freshFirst = fresh.TryDecodeBgr24(keyData, outBuf) ? Compare(expected, outBuf) : "decode failed";
            var freshSecond = fresh.TryDecodeBgr24(keyData, outBuf) ? Compare(expected, outBuf) : "decode failed";
            var jumpFirst = decoder.TryDecodeBgr24(keyData, outBuf) ? Compare(expected, outBuf) : "decode failed";
            var jumpSecond = decoder.TryDecodeBgr24(keyData, outBuf) ? Compare(expected, outBuf) : "decode failed";
            Console.WriteLine($"Key #{k} decoded twice: fresh decoder 1st {freshFirst}, 2nd {freshSecond}; after a jump 1st {jumpFirst}, 2nd {jumpSecond}");
        }
    }

    private static string Compare(byte[] expected, byte[] actual)
    {
        long sum = 0;
        var max = 0;
        var differing = 0;
        for (var i = 0; i < expected.Length; i++)
        {
            var d = Math.Abs(expected[i] - actual[i]);
            if (d == 0)
            {
                continue;
            }

            differing++;
            sum += d;
            max = Math.Max(max, d);
        }

        return differing == 0
            ? "identical"
            : string.Create(CultureInfo.InvariantCulture, $"differs ({differing} bytes, mean |d|={sum / (double)expected.Length:F2}, max |d|={max})");
    }

    private static void WalkTopLevel(byte[] b, ref byte[]? bih, ref double fps, List<VideoChunk> chunks, List<bool> idxKeyFlags)
    {
        var pos = 12;
        while (pos + 8 <= b.Length)
        {
            var id = Ascii(b, pos);
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(pos + 4, 4)), (uint)(b.Length - pos - 8));
            if (id == "LIST" && size >= 4)
            {
                var listType = Ascii(b, pos + 8);
                var end = pos + 8 + size;
                if (listType == "hdrl")
                {
                    WalkHeaders(b, pos + 12, end, ref bih, ref fps);
                }
                else if (listType == "movi")
                {
                    // Unfinalized files may have movi size 0: then read to the end of the file.
                    WalkMovi(b, pos + 12, size > 4 ? end : b.Length, chunks);
                }
            }
            else if (id == "idx1")
            {
                for (var e = pos + 8; e + 16 <= pos + 8 + size; e += 16)
                {
                    var ckid = Ascii(b, e);
                    if (ckid.Length == 4 && ckid[0] == '0' && ckid[1] == '0' && (ckid.EndsWith("dc", StringComparison.Ordinal) || ckid.EndsWith("db", StringComparison.Ordinal)))
                    {
                        idxKeyFlags.Add((BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(e + 4, 4)) & AviIfKeyFrame) != 0);
                    }
                }
            }

            pos += 8 + size + (size & 1);
        }
    }

    private static void WalkHeaders(byte[] b, int start, int end, ref byte[]? bih, ref double fps)
    {
        var pos = start;
        var inVideoStream = false;
        while (pos + 8 <= end)
        {
            var id = Ascii(b, pos);
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(pos + 4, 4)), (uint)(end - pos - 8));
            if (id == "LIST" && size >= 4)
            {
                WalkHeaders(b, pos + 12, pos + 8 + size, ref bih, ref fps);
            }
            else if (id == "strh" && size >= 32)
            {
                inVideoStream = Ascii(b, pos + 8) == "vids";
                if (inVideoStream && fps <= 0)
                {
                    var scale = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(pos + 8 + 20, 4));
                    var rate = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(pos + 8 + 24, 4));
                    fps = scale > 0 ? rate / (double)scale : 0;
                }
            }
            else if (id == "strf" && inVideoStream && bih is null && size >= 40)
            {
                bih = b.AsSpan(pos + 8, 40).ToArray();
            }

            pos += 8 + size + (size & 1);
        }
    }

    private static void WalkMovi(byte[] b, int start, int end, List<VideoChunk> chunks)
    {
        var pos = start;
        while (pos + 8 <= end)
        {
            var id = Ascii(b, pos);
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(pos + 4, 4)), (uint)Math.Max(0, end - pos - 8));
            if (id == "LIST" && size >= 4)
            {
                WalkMovi(b, pos + 12, pos + 8 + size, chunks); // 'rec ' groups
            }
            else if (id.Length == 4 && id[0] == '0' && id[1] == '0' && (id.EndsWith("dc", StringComparison.Ordinal) || id.EndsWith("db", StringComparison.Ordinal)) && size > 0)
            {
                chunks.Add(new VideoChunk(pos + 8, size));
            }

            pos += 8 + size + (size & 1);
        }
    }

    private static int CountDiff(byte[] a, byte[] b)
    {
        var n = 0;
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            if (a[i] != b[i])
            {
                n++;
            }
        }

        return n;
    }

    private static string Ascii(byte[] b, int pos) =>
        pos + 4 <= b.Length ? Encoding.ASCII.GetString(b, pos, 4) : string.Empty;
}
