using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace GvRv.Core.Services;

/// <summary>
/// Adaptive network timeout profile derived from measured round-trip latency to a remote GeoVision server.
/// </summary>
public sealed record RemoteTimeoutProfile(
    long? MeasuredRttMs,
    TimeSpan HttpRequestTimeout,
    TimeSpan WsFirstFrameTimeout,
    TimeSpan WsInterFrameTimeout)
{
    public static RemoteTimeoutProfile Default { get; } = FromRttMs(null);

    public static RemoteTimeoutProfile FromRttMs(long? rttMs)
    {
        if (!rttMs.HasValue || rttMs.Value < 0)
        {
            return new RemoteTimeoutProfile(
                null,
                TimeSpan.FromSeconds(35),
                TimeSpan.FromSeconds(35),
                TimeSpan.FromSeconds(8));
        }

        var rtt = rttMs.Value;
        if (rtt <= 20)
        {
            return new RemoteTimeoutProfile(
                rtt,
                TimeSpan.FromSeconds(15),
                TimeSpan.FromSeconds(15),
                TimeSpan.FromSeconds(3));
        }

        if (rtt <= 100)
        {
            return new RemoteTimeoutProfile(
                rtt,
                TimeSpan.FromSeconds(25),
                TimeSpan.FromSeconds(25),
                TimeSpan.FromSeconds(5));
        }

        var extra = rtt - 100;
        var httpSec = Math.Clamp(25 + (int)Math.Ceiling(extra / 15.0), 25, 60);
        var firstFrameSec = Math.Clamp(25 + (int)Math.Ceiling(extra / 12.0), 25, 60);
        var interFrameSec = Math.Clamp(5 + (int)Math.Ceiling(extra / 40.0), 5, 15);

        return new RemoteTimeoutProfile(
            rtt,
            TimeSpan.FromSeconds(httpSec),
            TimeSpan.FromSeconds(firstFrameSec),
            TimeSpan.FromSeconds(interFrameSec));
    }
}

/// <summary>
/// Measures network latency (ICMP ping with TCP connect fallback) to tune remote server timeouts.
/// </summary>
public static class RemoteLatencyProbe
{
    public static async Task<RemoteTimeoutProfile> MeasureAsync(
        string host,
        int port,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return RemoteTimeoutProfile.Default;
        }

        long? bestRtt = null;

        try
        {
            using var ping = new Ping();
            for (var i = 0; i < 2; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var reply = await ping.SendPingAsync(host.Trim(), 2000).ConfigureAwait(false);
                if (reply.Status == IPStatus.Success)
                {
                    var ms = Math.Max(1L, reply.RoundtripTime);
                    bestRtt = bestRtt.HasValue ? Math.Min(bestRtt.Value, ms) : ms;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // ICMP may be disabled by firewall/sandbox; fall back to TCP connect RTT.
        }

        if (!bestRtt.HasValue && port is >= 1 and <= 65535)
        {
            try
            {
                using var tcp = new TcpClient();
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(2500));

                var sw = Stopwatch.StartNew();
                await tcp.ConnectAsync(host.Trim(), port, timeoutCts.Token).ConfigureAwait(false);
                sw.Stop();
                bestRtt = Math.Max(1L, sw.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Keep null -> Default fallback profile.
            }
        }

        return RemoteTimeoutProfile.FromRttMs(bestRtt);
    }
}
