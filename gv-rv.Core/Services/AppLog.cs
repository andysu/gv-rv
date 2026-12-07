using System.Globalization;
using System.Text;

namespace GvRv.Core.Services;

/// <summary>
/// Plain-text diagnostic log: one file per day (<c>{prefix}-yyyyMMdd.log</c>), files older than the retention period
/// are deleted on start. Does nothing until <see cref="Initialize"/> is called (unit tests, Probe).
/// Never pass passwords or other secrets to it.
/// </summary>
public static class AppLog
{
    private static readonly object Sync = new();
    private static string? _directory;
    private static string _prefix = "app";

    /// <summary>Folder of the log files, or null when logging is off.</summary>
    public static string? Directory
    {
        get { lock (Sync) { return _directory; } }
    }

    /// <summary>Path of today's log file, or null when logging is off.</summary>
    public static string? CurrentFile
    {
        get { lock (Sync) { return _directory is null ? null : FilePath(DateTime.Now); } }
    }

    public static void Initialize(string directory, string prefix, int retentionDays = 7)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            lock (Sync)
            {
                _directory = directory;
                _prefix = prefix;
            }

            var cutoff = DateTime.Now.Date.AddDays(-Math.Max(1, retentionDays));
            foreach (var file in System.IO.Directory.EnumerateFiles(directory, $"{prefix}-*.log"))
            {
                if (File.GetLastWriteTime(file) < cutoff)
                {
                    TryDelete(file);
                }
            }
        }
        catch
        {
            // Logging must never stop the application.
        }
    }

    /// <summary>Turns logging off (tests).</summary>
    internal static void Disable()
    {
        lock (Sync)
        {
            _directory = null;
        }
    }

    public static void Info(string category, string message) => Write("INFO", category, message, null);

    public static void Warn(string category, string message, Exception? error = null) => Write("WARN", category, message, error);

    public static void Error(string category, string message, Exception? error = null) => Write("ERROR", category, message, error);

    private static void Write(string level, string category, string message, Exception? error)
    {
        var now = DateTime.Now;
        var line = new StringBuilder()
            .Append(now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(' ').Append(level.PadRight(5))
            .Append(" [").Append(Environment.CurrentManagedThreadId.ToString(CultureInfo.InvariantCulture)).Append("] ")
            .Append(category).Append(": ").Append(message);
        if (error is not null)
        {
            line.AppendLine().Append("    ").Append(error.ToString().Replace(Environment.NewLine, Environment.NewLine + "    "));
        }

        line.AppendLine();
        lock (Sync)
        {
            if (_directory is null)
            {
                return;
            }

            try
            {
                File.AppendAllText(FilePath(now), line.ToString(), Encoding.UTF8);
            }
            catch
            {
                // Logging must never stop the application.
            }
        }
    }

    private static string FilePath(DateTime day) =>
        Path.Combine(_directory!, $"{_prefix}-{day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.log");

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch
        {
            // Locked or already removed.
        }
    }
}
