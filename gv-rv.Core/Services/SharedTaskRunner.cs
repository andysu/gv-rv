namespace GvRv.Core.Services;

/// <summary>
/// Runs one task per key and lets later callers with the same key wait for it instead of starting another one
/// (for example, two requests to download the same segment). The work is cancelled only when every waiting
/// caller has cancelled; a caller that arrives after that starts the work again.
/// </summary>
public sealed class SharedTaskRunner
{
    private readonly Dictionary<string, Entry> _running;
    private readonly object _sync = new();

    public SharedTaskRunner(IEqualityComparer<string>? comparer = null) =>
        _running = new Dictionary<string, Entry>(comparer ?? StringComparer.Ordinal);

    /// <summary>Number of keys whose work is still running (for tests and diagnostics).</summary>
    public int RunningCount
    {
        get { lock (_sync) { return _running.Count; } }
    }

    public async Task RunAsync(string key, Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(work);
        cancellationToken.ThrowIfCancellationRequested();

        Entry entry;
        lock (_sync)
        {
            if (!_running.TryGetValue(key, out var existing) || existing.Cts.IsCancellationRequested)
            {
                // A cancelled run may still be finishing: the new one waits for it, then starts its own work.
                var previous = existing?.Task ?? Task.CompletedTask;
                entry = new Entry();
                _running[key] = entry;
                var started = entry;
                entry.Task = Task.Run(() => RunEntryAsync(key, started, previous, work));
            }
            else
            {
                entry = existing;
            }

            entry.Waiters++;
        }

        try
        {
            await entry.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Leave(entry, cancelled: true);
            throw;
        }

        Leave(entry, cancelled: false);
    }

    private async Task RunEntryAsync(string key, Entry entry, Task previous, Func<CancellationToken, Task> work)
    {
        try
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch
            {
                // The cancelled or failed earlier run does not decide this one.
            }

            entry.Cts.Token.ThrowIfCancellationRequested();
            await work(entry.Cts.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                if (_running.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                {
                    _running.Remove(key);
                }
            }

            entry.Cts.Dispose();
        }
    }

    private void Leave(Entry entry, bool cancelled)
    {
        lock (_sync)
        {
            entry.Waiters--;
            if (cancelled && entry.Waiters == 0 && !entry.Task.IsCompleted)
            {
                try
                {
                    entry.Cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Finished meanwhile.
                }
            }
        }
    }

    private sealed class Entry
    {
        public CancellationTokenSource Cts { get; } = new();

        public Task Task { get; set; } = Task.CompletedTask;

        public int Waiters { get; set; }
    }
}
