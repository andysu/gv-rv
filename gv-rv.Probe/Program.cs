using GvRv.Core.Models;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;

namespace GvRv.Probe;

internal static class Program
{
    private static readonly object LogLock = new();

    private static async Task<int> Main(string[] args)
    {
        args = ProbeEnv.Apply(args);
        if (args.Length == 0)
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("  dotnet run -- tcp <host> <port>");
            Console.WriteLine("  dotnet run -- ws <host> <port> <path>");
            Console.WriteLine("  dotnet run -- proxy <listenPort> <targetHost> <targetPort> [logFile]");
            Console.WriteLine("  dotnet run -- http-index <host> <port> <user> <pwd> [yyyy-MM-dd] [cam1Based]");
            Console.WriteLine("  dotnet run -- ws-rpb <host> <port> [cam1Based] [yyyy-MM-ddTHH:mm:ss]");
            Console.WriteLine("  dotnet run -- vl5552 <host> <port> <user> <pwd> [cam1Based] [yyyy-MM-ddTHH:mm:ss]");
            Console.WriteLine("  dotnet run -- par5552 <host> <port> <user> <pwd> [cam1Based] [yyyy-MM-dd] [HH:mm:ss]");
            Console.WriteLine("  dotnet run -- avikeys <file.avi | directory>");
            Console.WriteLine("  dotnet run -- decode <file.avi> [outDir] [saveEveryN]");
            Console.WriteLine("  dotnet run -- filtercompare <file.avi> [frames] [outDir] [savedFrame]");
            Console.WriteLine("  dotnet run -- motionboxes <file.avi> [frames] [outDir] [saveEveryN]");
            Console.WriteLine("  dotnet run -- h264diag <file.avi> [decoder: libopenh264 | h264] [out.csv | -] [verboseFrames]");
            Console.WriteLine("  dotnet run -- bench5552 <host> <port> <user> <pwd> [cam1Based] [count] [yyyy-MM-dd]");
            Console.WriteLine("  dotnet run -- play5552 <host> <port> <user> <pwd> [cam1Based] [yyyy-MM-dd]");
            Console.WriteLine("  dotnet run -- find5552 <host> <port> <user> <pwd> [cam1Based] [yyyy-MM-dd] [HH:mm:ss]");
            Console.WriteLine("  dotnet run -- get5552 <host> <port> <user> <pwd> [cams: 1,5,9 | 1-16] [yyyy-MM-dd | -] [frames] [outDir] [middle | last | HH:mm:ss]");
            Console.WriteLine("  dotnet run -- live5550 <host> <port> <user> <pwd> [cams: 1,5,9 | 1-16] [frames] [1 | 2 stream] [outDir] [variant, e.g. size:704x576+no3e]");
            Console.WriteLine();
            Console.WriteLine("With a .env file (GVRV_HOST, GVRV_PORT, GVRV_USER, GVRV_PASSWORD) in the project folder,");
            Console.WriteLine("<host> <port> <user> <pwd> may be omitted (play5552 9 2026-12-07) or given as '-'.");
            return 0;
        }

        var mode = args[0].ToLowerInvariant();
        switch (mode)
        {
            case "tcp":
            {
                var host = args.Length > 1 ? args[1] : "127.0.0.1";
                var port = args.Length > 2 && int.TryParse(args[2], out var p) ? p : 5552;
                await ProbeTcpAsync(host, port);
                break;
            }
            case "ws":
            {
                var host = args.Length > 1 ? args[1] : "127.0.0.1";
                var port = args.Length > 2 && int.TryParse(args[2], out var p) ? p : 80;
                var path = args.Length > 3 ? args[3] : "/rpb";
                await ProbeWebSocketAsync(host, port, path);
                break;
            }
            case "proxy":
            {
                var listenPort = args.Length > 1 && int.TryParse(args[1], out var lp) ? lp : 5552;
                var targetHost = args.Length > 2 ? args[2] : "127.0.0.1";
                var targetPort = args.Length > 3 && int.TryParse(args[3], out var tp) ? tp : 5552;
                var logFile = args.Length > 4 ? args[4] : null;
                await RunHexProxyAsync(listenPort, targetHost, targetPort, logFile);
                break;
            }
            case "http-index":
            {
                if (args.Length < 5)
                {
                    Console.WriteLine("Usage: http-index <host> <port> <user> <pwd> [yyyy-MM-dd] [cam1Based]");
                    return 1;
                }

                var host = args[1];
                var port = int.TryParse(args[2], out var p) ? p : 80;
                var user = args[3];
                var pwd = args[4];
                var day = args.Length > 5 && DateOnly.TryParse(args[5], out var d)
                    ? d
                    : DateOnly.FromDateTime(DateTime.Today);
                int? cam = args.Length > 6 && int.TryParse(args[6], out var c) ? c : null;

                var from = day.ToDateTime(TimeOnly.MinValue);
                var to = day.ToDateTime(new TimeOnly(23, 59, 59));
                await GeoHttpIndexClient.RunAsync(host, port, user, pwd, from, to, cam);
                break;
            }
            case "ws-rpb":
            {
                var host = args.Length > 1 ? args[1] : "127.0.0.1";
                var port = args.Length > 2 && int.TryParse(args[2], out var p) ? p : 80;
                var cam = args.Length > 3 && int.TryParse(args[3], out var c) ? c : 1;
                var start = args.Length > 4 && DateTime.TryParse(args[4], out var dt)
                    ? dt
                    : new DateTime(2026, 12, 6, 0, 1, 39);
                await GeoWsStreamClient.RunPlaybackProbeAsync(host, port, cam, start, 15);
                break;
            }
            case "vl5552":
            {
                if (args.Length < 5)
                {
                    Console.WriteLine("Usage: vl5552 <host> <port> <user> <pwd> [cam1Based] [yyyy-MM-ddTHH:mm:ss]");
                    return 1;
                }

                var host = args[1];
                var port = int.TryParse(args[2], out var p) ? p : 5552;
                var user = args[3];
                var pwd = args[4];
                var cam = args.Length > 5 && int.TryParse(args[5], out var c) ? c : 1;
                DateTime? seek = args.Length > 6 && DateTime.TryParseExact(args[6], "yyyy-MM-ddTHH:mm:ss", null, System.Globalization.DateTimeStyles.None, out var st)
                    ? st.AddMilliseconds(1)
                    : null;
                await GeoTcp5552Client.RunAsync(host, port, user, pwd, cam, seek);
                break;
            }
            case "bench5552":
            {
                if (args.Length < 5)
                {
                    Console.WriteLine("Usage: bench5552 <host> <port> <user> <pwd> [cam1Based] [count] [yyyy-MM-dd]");
                    return 1;
                }

                var host = args[1];
                var port = int.TryParse(args[2], out var p) ? p : 5552;
                var cam = args.Length > 5 && int.TryParse(args[5], out var c) ? c : 1;
                var count = args.Length > 6 && int.TryParse(args[6], out var n) ? Math.Clamp(n, 1, 50) : 5;
                DateOnly? day = args.Length > 7 && DateOnly.TryParseExact(args[7], "yyyy-MM-dd", out var d) ? d : null;
                await Bench5552.RunAsync(host, port, args[3], args[4], cam, count, day);
                break;
            }
            case "play5552":
            {
                if (args.Length < 5)
                {
                    Console.WriteLine("Usage: play5552 <host> <port> <user> <pwd> [cam1Based] [yyyy-MM-dd]");
                    return 1;
                }

                var host = args[1];
                var port = int.TryParse(args[2], out var p) ? p : 5552;
                var cam = args.Length > 5 && int.TryParse(args[5], out var c) ? c : 1;
                DateOnly? day = args.Length > 6 && DateOnly.TryParseExact(args[6], "yyyy-MM-dd", out var d) ? d : null;
                await Play5552.RunAsync(host, port, args[3], args[4], cam, day);
                break;
            }
            case "find5552":
            {
                if (args.Length < 5)
                {
                    Console.WriteLine("Usage: find5552 <host> <port> <user> <pwd> [cam1Based] [yyyy-MM-dd] [HH:mm:ss]");
                    return 1;
                }

                var host = args[1];
                var port = int.TryParse(args[2], out var p) ? p : 5552;
                var cam = args.Length > 5 && int.TryParse(args[5], out var c) ? c : 1;
                DateOnly? day = args.Length > 6 && DateOnly.TryParseExact(args[6], "yyyy-MM-dd", out var d) ? d : null;
                TimeOnly? time = args.Length > 7 && TimeOnly.TryParseExact(args[7], "HH:mm:ss", out var t) ? t : null;
                await Find5552.RunAsync(host, port, args[3], args[4], cam, day, time);
                break;
            }
            case "live5550":
            {
                if (args.Length < 5)
                {
                    Console.WriteLine("Usage: live5550 <host> <port> <user> <pwd> [cams: 1,5,9 | 1-16] [frames] [1 | 2 stream] [outDir] [variant, e.g. size:704x576+no3e]");
                    return 1;
                }

                // <port> keeps the common server argument layout (.env); live uses the default ports 4550 and 5550.
                var cams = ParseCameraList(args.Length > 5 ? args[5] : "1");
                var frames = args.Length > 6 && int.TryParse(args[6], out var f) && f > 0 ? f : 300;
                var stream = args.Length > 7 && args[7] == "1" ? RemoteLiveStreamProfile.Stream1 : RemoteLiveStreamProfile.Stream2;
                var outDir = args.Length > 8 ? args[8] : Path.Combine(Path.GetTempPath(), "gv-rv-live5550");
                await Live5550.RunAsync(args[1], args[3], args[4], cams, frames, stream, outDir, args.Length > 9 ? args[9] : "");
                break;
            }
            case "livemotion":
            {
                if (args.Length < 5)
                {
                    Console.WriteLine("Usage: livemotion <host> <port> <user> <pwd> [cam] [seconds] [hi | low] [outDir]");
                    return 1;
                }

                var cam = args.Length > 5 && int.TryParse(args[5], out var c) ? c : 1;
                var seconds = args.Length > 6 && int.TryParse(args[6], out var sec) ? sec : 60;
                var hi = args.Length > 7 && args[7] == "hi";
                var outDir = args.Length > 8 ? args[8] : Path.Combine(Path.GetTempPath(), "gv-rv-livemotion");
                await LiveMotion.RunAsync(args[1], args[3], args[4], cam, seconds, hi, outDir);
                break;
            }
            case "get5552":
            {
                if (args.Length < 5)
                {
                    Console.WriteLine("Usage: get5552 <host> <port> <user> <pwd> [cams: 1,5,9 | 1-16] [yyyy-MM-dd | -] [frames] [outDir] [middle | last | HH:mm:ss]");
                    return 1;
                }

                var host = args[1];
                var port = int.TryParse(args[2], out var p) ? p : 5552;
                var cams = ParseCameraList(args.Length > 5 ? args[5] : "1");
                DateOnly? day = args.Length > 6 && DateOnly.TryParseExact(args[6], "yyyy-MM-dd", out var d) ? d : null;
                var frames = args.Length > 7 && int.TryParse(args[7], out var f) && f > 0 ? f : 300;
                var outDir = args.Length > 8 ? args[8] : Path.Combine(Path.GetTempPath(), "gv-rv-get5552");
                var choice = args.Length > 9 ? args[9] : "middle";
                await Get5552.RunAsync(host, port, args[3], args[4], cams, day, frames, outDir, choice);
                break;
            }
            case "par5552":
            {
                if (args.Length < 5)
                {
                    Console.WriteLine("Usage: par5552 <host> <port> <user> <pwd> [cam1Based] [yyyy-MM-dd] [HH:mm:ss]");
                    return 1;
                }

                var host = args[1];
                var port = int.TryParse(args[2], out var p) ? p : 5552;
                var cam = args.Length > 5 && int.TryParse(args[5], out var c) ? c : 1;
                DateOnly? day = args.Length > 6 && DateOnly.TryParseExact(args[6], "yyyy-MM-dd", out var d) ? d : null;
                TimeOnly? time = args.Length > 7 && TimeOnly.TryParseExact(args[7], "HH:mm:ss", out var t) ? t : null;
                await Parallel5552.RunAsync(host, port, args[3], args[4], cam, day, time);
                break;
            }
            case "avikeys":
            {
                if (args.Length < 2)
                {
                    Console.WriteLine("Usage: avikeys <file.avi | directory>");
                    return 1;
                }

                AviKeys.Run(args[1]);
                break;
            }
            case "motionboxes":
            {
                if (args.Length < 2)
                {
                    Console.WriteLine("Usage: motionboxes <file.avi> [frames] [outDir] [saveEveryN]");
                    return 1;
                }

                var count = args.Length > 2 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 100000;
                var outDir = args.Length > 3 ? args[3] : Path.Combine(Path.GetTempPath(), "gv-rv-motionboxes");
                var every = args.Length > 4 ? int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture) : 25;
                return MotionBoxes.Run(args[1], count, outDir, every);
            }
            case "h264diag":
            {
                if (args.Length < 2)
                {
                    Console.WriteLine("Usage: h264diag <file.avi> [decoder: libopenh264 | h264] [out.csv | -] [verboseFrames]");
                    return 1;
                }

                var decoderName = args.Length > 2 ? args[2] : "libopenh264";
                var csv = args.Length > 3 && args[3] != "-" ? args[3] : null;
                var verbose = args.Length > 4 ? int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture) : 0;
                return H264Diag.Run(args[1], decoderName, csv, verbose);
            }
            case "filtercompare":
            {
                if (args.Length < 2)
                {
                    Console.WriteLine("Usage: filtercompare <file.avi> [frames] [outDir] [savedFrame]");
                    return 1;
                }

                var frames = args.Length > 2 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 60;
                var outDir = args.Length > 3 ? args[3] : Path.Combine(Path.GetTempPath(), "gv-rv-filtercompare");
                var saved = args.Length > 4 ? int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture) : 40;
                return FilterCompare.Run(args[1], frames, outDir, saved);
            }
            case "decode":
            {
                if (args.Length < 2)
                {
                    Console.WriteLine("Usage: decode <file.avi> [outDir] [saveEveryN]");
                    return 1;
                }

                var every = args.Length > 3 && int.TryParse(args[3], out var n) ? n : 100;
                return DecodeAvi.Run(args[1], args.Length > 2 ? args[2] : "decoded", every);
            }
            case "live4550":
            {
                if (args.Length < 4)
                {
                    Console.WriteLine("Usage: live4550 <host> <user> <pwd> [cam0Based] [seconds]");
                    return 1;
                }

                var host = args[1];
                var user = args[2];
                var pwd = args[3];
                var cam0 = args.Length > 4 && int.TryParse(args[4], out var c) ? c : 0;
                var sec = args.Length > 5 && int.TryParse(args[5], out var s) ? s : 5;
                await GeoLive4550Client.RunAsync(host, 4550, 5550, user, pwd, cam0, sec);
                break;
            }
            default:
                Console.WriteLine($"Unknown mode: {mode}");
                return 1;
        }

        return 0;
    }

    private static async Task ProbeTcpAsync(string host, int port)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(host, port);
        Console.WriteLine($"TCP connected to {host}:{port}");
        using var stream = client.GetStream();
        stream.ReadTimeout = 3000;
        var buf = new byte[4096];
        try
        {
            var n = await stream.ReadAsync(buf);
            Console.WriteLine($"Received {n} bytes: {BitConverter.ToString(buf, 0, n)}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"No server-first banner ({ex.GetType().Name}: {ex.Message})");
        }
    }

    private static async Task ProbeWebSocketAsync(string host, int port, string path)
    {
        using var ws = new ClientWebSocket();
        ws.Options.AddSubProtocol("binary");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var uri = new Uri($"ws://{host}:{port}{path}");
        await ws.ConnectAsync(uri, cts.Token);
        Console.WriteLine($"WS connected to {uri} (SubProtocol={ws.SubProtocol})");

        var buf = new byte[4096];
        var seg = new ArraySegment<byte>(buf);
        var res = await ws.ReceiveAsync(seg, cts.Token);
        Console.WriteLine($"Received {res.Count} bytes: {BitConverter.ToString(buf, 0, res.Count)}");
    }

    private static async Task RunHexProxyAsync(int listenPort, string targetHost, int targetPort, string? logFile)
    {
        StreamWriter? logWriter = null;
        if (!string.IsNullOrWhiteSpace(logFile))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(logFile));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            logWriter = new StreamWriter(logFile, append: false, Encoding.UTF8) { AutoFlush = true };
        }

        var listener = new TcpListener(IPAddress.Loopback, listenPort);
        listener.Start();
        WriteLog(logWriter, $"Hex proxy listening on 127.0.0.1:{listenPort} -> {targetHost}:{targetPort}");

        var connId = 0;
        while (true)
        {
            var client = await listener.AcceptTcpClientAsync();
            var id = Interlocked.Increment(ref connId);
            _ = Task.Run(() => PumpConnectionAsync(id, client, targetHost, targetPort, logWriter));
        }
    }

    private static async Task PumpConnectionAsync(int id, TcpClient client, string targetHost, int targetPort, StreamWriter? logWriter)
    {
        using (client)
        using (var upstream = new TcpClient())
        {
            try
            {
                await upstream.ConnectAsync(targetHost, targetPort);
                WriteLog(logWriter, $"[{id}] Connected {client.Client.RemoteEndPoint} -> {targetHost}:{targetPort}");

                await using var cStream = client.GetStream();
                await using var uStream = upstream.GetStream();

                var c2u = ForwardAndLogFramesAsync(id, "C->S", cStream, uStream, logWriter);
                var u2c = ForwardAndLogFramesAsync(id, "S->C", uStream, cStream, logWriter);
                await Task.WhenAny(c2u, u2c);
                WriteLog(logWriter, $"[{id}] Closed");
            }
            catch (Exception ex)
            {
                WriteLog(logWriter, $"[{id}] Error: {ex.Message}");
            }
        }
    }

    private static async Task ForwardAndLogFramesAsync(int id, string dir, NetworkStream src, NetworkStream dst, StreamWriter? logWriter)
    {
        var buf = new byte[32768];
        var frameAcc = new List<byte>(4096);
        try
        {
            while (true)
            {
                var n = await src.ReadAsync(buf);
                if (n <= 0)
                {
                    break;
                }

                await dst.WriteAsync(buf.AsMemory(0, n));
                await dst.FlushAsync();

                frameAcc.AddRange(buf.AsSpan(0, n));
                ParseAndLogFrames(id, dir, frameAcc, logWriter);
            }
        }
        catch
        {
            // Connection closed.
        }
    }

    private static void ParseAndLogFrames(int id, string dir, List<byte> acc, StreamWriter? logWriter)
    {
        while (acc.Count > 0)
        {
            if (acc[0] != 0x00)
            {
                // Not standard IOCPLink framing: dump raw chunk immediately (even 1-4 bytes) and clear.
                var raw = acc.ToArray();
                acc.Clear();
                LogPacket(id, dir, "RAW", raw, logWriter);
                return;
            }

            if (acc.Count < 5)
            {
                return;
            }

            var payloadLen = BinaryPrimitives.ReadUInt32LittleEndian(acc.GetRange(1, 4).ToArray());
            if (payloadLen == 0 || payloadLen > 16 * 1024 * 1024)
            {
                var raw = acc.ToArray();
                acc.Clear();
                LogPacket(id, dir, "RAW", raw, logWriter);
                return;
            }

            var totalLen = 5 + (int)payloadLen;
            if (acc.Count < totalLen)
            {
                return;
            }

            var frame = acc.GetRange(0, totalLen).ToArray();
            acc.RemoveRange(0, totalLen);
            LogPacket(id, dir, "IOCP", frame, logWriter);
        }
    }

    private static void LogPacket(int id, string dir, string kind, byte[] data, StreamWriter? logWriter)
    {
        var hexLen = Math.Min(data.Length, data.Length > 2048 ? 256 : data.Length);
        var hex = BitConverter.ToString(data, 0, hexLen);
        var ascii = ExtractPrintableAscii(data, Math.Min(data.Length, 1024));
        var header = $"[{DateTime.Now:HH:mm:ss.fff}] [{id}] {dir} {kind} ({data.Length} B): {hex}";
        if (data.Length > hexLen)
        {
            header += $" ... (+{data.Length - hexLen} B)";
        }

        if (!string.IsNullOrEmpty(ascii))
        {
            header += $"\n    ASCII: {ascii}";
        }

        WriteLog(logWriter, header);
    }

    private static string ExtractPrintableAscii(byte[] data, int maxLen)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < maxLen; i++)
        {
            var b = data[i];
            sb.Append(b is >= 32 and <= 126 ? (char)b : '.');
        }

        return sb.ToString();
    }

    private static void WriteLog(StreamWriter? logWriter, string line)
    {
        lock (LogLock)
        {
            Console.WriteLine(line);
            logWriter?.WriteLine(line);
        }
    }

    /// <summary>Camera numbers like <c>1,5,9</c> or <c>1-16</c> (1-based).</summary>
    private static List<int> ParseCameraList(string value)
    {
        var result = new List<int>();
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var range = part.Split('-', 2);
            if (range.Length == 2 && int.TryParse(range[0], out var from) && int.TryParse(range[1], out var to))
            {
                for (var i = from; i <= to; i++)
                {
                    result.Add(i);
                }
            }
            else if (int.TryParse(part, out var single))
            {
                result.Add(single);
            }
        }

        return result.Count > 0 ? result : [1];
    }
}
