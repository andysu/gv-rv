namespace GvRv.Core.Models;

/// <summary>
/// Connection parameters for querying a GeoVision Remote ViewLog server (default TCP port 5552).
/// </summary>
public sealed record RemoteViewLogConnectionOptions
{
    public const int DefaultPort = 5552;
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DefaultReadTimeout = TimeSpan.FromSeconds(15);

    public RemoteViewLogConnectionOptions(
        string host,
        int port = DefaultPort,
        string username = "",
        string password = "",
        TimeSpan? connectTimeout = null,
        TimeSpan? readTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new ArgumentException("Server host or IP address must not be empty.", nameof(host));
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "TCP port must be between 1 and 65535.");
        }

        var connTimeout = connectTimeout ?? DefaultConnectTimeout;
        if (connTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(connectTimeout), "Connect timeout must be positive.");
        }

        var ioTimeout = readTimeout ?? DefaultReadTimeout;
        if (ioTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(readTimeout), "Read timeout must be positive.");
        }

        Host = host.Trim();
        Port = port;
        Username = username ?? string.Empty;
        Password = password ?? string.Empty;
        ConnectTimeout = connTimeout;
        ReadTimeout = ioTimeout;
    }

    public string Host { get; }

    public int Port { get; }

    public string Username { get; }

    public string Password { get; }

    public TimeSpan ConnectTimeout { get; }

    public TimeSpan ReadTimeout { get; }
}
