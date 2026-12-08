namespace GvRv.Core.Models;

/// <summary>
/// Live picture size: the largest the camera has (HI) or 320x240 (LOW). The server sends 320x240 unless a size is asked.
/// </summary>
public enum RemoteLiveStreamProfile
{
    /// <summary>HI: the largest size of the camera (704x576 on the cameras checked).</summary>
    Stream1 = 1,

    /// <summary>LOW: 320x240.</summary>
    Stream2 = 2
}

/// <summary>
/// Connection parameters for GeoVision Remote Live View (TCP ports 4550 and 5550).
/// </summary>
public sealed class RemoteLiveConnectionOptions
{
    public string Host { get; set; } = string.Empty;
    public int Port4550 { get; set; } = 4550;
    public int Port5550 { get; set; } = 5550;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public int ConnectTimeoutMs { get; set; } = 5000;
    public int ReadTimeoutMs { get; set; } = 5000;
}

/// <summary>
/// Camera entry returned by the GeoVision server over port 4550.
/// </summary>
public sealed class RemoteLiveCamera
{
    public int Index { get; init; }
    public string Name { get; init; } = string.Empty;

    public string DisplayName => string.IsNullOrWhiteSpace(Name)
        ? $"Camera {Index + 1}"
        : Name;

    public override string ToString() => $"{Index + 1}: {DisplayName}";
}

/// <summary>
/// Parsed compressed video frame from the 5550-VID live stream.
/// </summary>
public sealed class RemoteLiveFrame
{
    public DateTime Timestamp { get; init; }
    public uint FourCc { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public byte[] Payload { get; init; } = [];

    /// <summary>Frame header as received (for the probe).</summary>
    internal byte[] Header { get; init; } = [];
}
