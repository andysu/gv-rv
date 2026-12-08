namespace GvRv.Core.Services;

/// <summary>Stream parameters of a segment opened for playback.</summary>
public sealed record RemoteFrameSourceInfo(byte[] BitmapInfoHeader, uint FrameCount, double Fps)
{
    /// <summary>
    /// Time of every frame from the start of the segment, when the source knows it (local recordings); otherwise
    /// frames are spaced evenly by <see cref="Fps"/>.
    /// </summary>
    public IReadOnlyList<TimeSpan>? FrameTimes { get; init; }
}

/// <summary>
/// Frame source of one remote segment for <see cref="RemotePlaybackSession"/>.
/// Implemented over VLSvr (<see cref="RemoteViewLogFrameSource"/>); tests use fakes.
/// </summary>
public interface IRemoteFrameSource : IAsyncDisposable
{
    Task<RemoteFrameSourceInfo> OpenAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Requests the frames lazily enumerated from <paramref name="frameIndices"/> (several requests may be in flight)
    /// and passes them to <paramref name="onFrame"/> in request order. Stops at the end of the file.
    /// After a failure or cancellation the next call must work again (the source reopens what it needs).
    /// </summary>
    /// <returns>The number of frames delivered.</returns>
    Task<int> ReadFramesAsync(
        IEnumerable<uint> frameIndices,
        Func<RemoteSegmentFrame, CancellationToken, ValueTask> onFrame,
        CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="IRemoteFrameSource"/> over a VLSvr connection (port 5552). A cancelled read keeps the connection and
/// the open file (the next read continues on them); a failed read resets the connection, which invalidates the file
/// handle, so the next read opens the segment again.
/// </summary>
public sealed class RemoteViewLogFrameSource : IRemoteFrameSource
{
    private readonly RemoteViewLogClient _client;
    private readonly int _cameraOneBased;
    private readonly DateTime _segmentStartLocal;
    private Remote5552OpenAviInfo? _file;

    public RemoteViewLogFrameSource(RemoteViewLogClient client, int cameraOneBased, DateTime segmentStartLocal)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _cameraOneBased = cameraOneBased;
        _segmentStartLocal = segmentStartLocal;
    }

    public async Task<RemoteFrameSourceInfo> OpenAsync(CancellationToken cancellationToken)
    {
        var file = await _client.OpenSegmentAsync(_cameraOneBased, _segmentStartLocal, cancellationToken).ConfigureAwait(false);
        _file = file;
        return new RemoteFrameSourceInfo(
            file.BitmapInfoHeader,
            file.FrameCount,
            RemoteViewLogClient.ComputeFps(file, file.FrameCount));
    }

    public async Task<int> ReadFramesAsync(
        IEnumerable<uint> frameIndices,
        Func<RemoteSegmentFrame, CancellationToken, ValueTask> onFrame,
        CancellationToken cancellationToken)
    {
        var file = _file is { } opened && _client.IsOpenOnCurrentConnection(opened)
            ? opened
            : await _client.OpenSegmentAsync(_cameraOneBased, _segmentStartLocal, cancellationToken).ConfigureAwait(false);
        _file = file;
        try
        {
            return await _client.ReadFramesAsync(
                file,
                frameIndices,
                onFrame,
                RemoteViewLogClient.DefaultFrameWindow,
                cancellationToken).ConfigureAwait(false);
        }
        catch when (!_client.IsOpenOnCurrentConnection(file))
        {
            _file = null; // the client has reset the connection; the next read opens the file again
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        var file = _file;
        _file = null;
        if (file is null || !_client.IsOpenOnCurrentConnection(file))
        {
            return;
        }

        try
        {
            await _client.CloseSegmentAsync(file).ConfigureAwait(false);
        }
        catch
        {
            // Best effort: the server drops the handle with the connection anyway.
        }
    }
}
