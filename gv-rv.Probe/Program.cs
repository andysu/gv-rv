using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;

namespace GvRv.Probe;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("  dotnet run -- tcp <host> <port>");
            Console.WriteLine("  dotnet run -- ws <host> <port> <path>");
            Console.WriteLine("  dotnet run -- proxy <listenPort> <targetHost> <targetPort>");
            return 0;
        }

        var mode = args[0].ToLowerInvariant();
        switch (mode)
        {
            case "tcp":
            {
                var host = args.Length > 1 ? args[1] : "192.168.216.12";
                var port = args.Length > 2 && int.TryParse(args[2], out var p) ? p : 5552;
                await ProbeTcpAsync(host, port);
                break;
            }
            case "ws":
            {
                var host = args.Length > 1 ? args[1] : "192.168.216.12";
                var port = args.Length > 2 && int.TryParse(args[2], out var p) ? p : 80;
                var path = args.Length > 3 ? args[3] : "/rpb";
                await ProbeWebSocketAsync(host, port, path);
                break;
            }
            case "proxy":
            {
                var listenPort = args.Length > 1 && int.TryParse(args[1], out var lp) ? lp : 5552;
                var targetHost = args.Length > 2 ? args[2] : "192.168.216.12";
                var targetPort = args.Length > 3 && int.TryParse(args[3], out var tp) ? tp : 5552;
                await RunHexProxyAsync(listenPort, targetHost, targetPort);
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

    private static async Task RunHexProxyAsync(int listenPort, string targetHost, int targetPort)
    {
        var listener = new TcpListener(IPAddress.Loopback, listenPort);
        listener.Start();
        Console.WriteLine($"Hex proxy listening on 127.0.0.1:{listenPort} -> {targetHost}:{targetPort}");
        Console.WriteLine("Press Ctrl+C to stop.");

        var connId = 0;
        while (true)
        {
            var client = await listener.AcceptTcpClientAsync();
            var id = Interlocked.Increment(ref connId);
            _ = Task.Run(() => PumpConnectionAsync(id, client, targetHost, targetPort));
        }
    }

    private static async Task PumpConnectionAsync(int id, TcpClient client, string targetHost, int targetPort)
    {
        using (client)
        using (var upstream = new TcpClient())
        {
            await upstream.ConnectAsync(targetHost, targetPort);
            Console.WriteLine($"[{id}] Connected {client.Client.RemoteEndPoint} -> {targetHost}:{targetPort}");

            await using var cStream = client.GetStream();
            await using var uStream = upstream.GetStream();

            var c2u = ForwardWithHexLogAsync(id, "C->S", cStream, uStream);
            var u2c = ForwardWithHexLogAsync(id, "S->C", uStream, cStream);
            await Task.WhenAny(c2u, u2c);
            Console.WriteLine($"[{id}] Closed");
        }
    }

    private static async Task ForwardWithHexLogAsync(int id, string dir, NetworkStream src, NetworkStream dst)
    {
        var buf = new byte[16384];
        try
        {
            while (true)
            {
                var n = await src.ReadAsync(buf);
                if (n <= 0)
                {
                    break;
                }

                var previewLen = Math.Min(n, 96);
                Console.WriteLine($"[{id}] {dir} ({n} B): {BitConverter.ToString(buf, 0, previewLen)}");
                await dst.WriteAsync(buf.AsMemory(0, n));
                await dst.FlushAsync();
            }
        }
        catch
        {
            // Connection closed.
        }
    }
}
