namespace GvRv.Core.Services;

/// <summary>
/// <see cref="IRemoteFrameSource"/> over a local AVI file, so that local and server segments play through the same
/// <see cref="RemotePlaybackSession"/>. Frames are read by their offsets (<see cref="AviFrameIndex"/>); the frame
/// times of the recording are passed on when the file has them.
/// </summary>
public sealed class LocalAviFrameSource : IRemoteFrameSource
{
    private readonly string _path;
    private AviFrameIndex? _index;

    public LocalAviFrameSource(string path)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
    }

    public AviFrameIndex? Index => _index;

    public async Task<RemoteFrameSourceInfo> OpenAsync(CancellationToken cancellationToken)
    {
        var index = await Task.Run(() => AviFrameIndex.Read(_path), cancellationToken).ConfigureAwait(false);
        if (index.Frames.Count == 0)
        {
            throw new InvalidDataException("The file has no video frames.");
        }

        _index = index;
        return new RemoteFrameSourceInfo(index.BitmapInfoHeader, (uint)index.Frames.Count, index.Fps)
        {
            FrameTimes = index.FrameTimes
        };
    }

    public async Task<int> ReadFramesAsync(
        IEnumerable<uint> frameIndices,
        Func<RemoteSegmentFrame, CancellationToken, ValueTask> onFrame,
        CancellationToken cancellationToken)
    {
        var index = _index ?? throw new InvalidOperationException("The source is not open.");
        var fourCc = index.FourCc;
        var delivered = 0;
        await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, useAsync: true);
        foreach (var frameIndex in frameIndices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (frameIndex >= index.Frames.Count)
            {
                break;
            }

            var (offset, size) = index.Frames[(int)frameIndex];
            var data = new byte[size];
            stream.Position = offset;
            await stream.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);
            await onFrame(new RemoteSegmentFrame(frameIndex, data, VideoKeyFrameDetector.IsKeyFrame(data, fourCc)), cancellationToken)
                .ConfigureAwait(false);
            delivered++;
        }

        return delivered;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
