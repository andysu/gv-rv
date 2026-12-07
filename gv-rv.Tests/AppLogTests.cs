using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class AppLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gv-rv-log-test-{Guid.NewGuid():N}");

    [Fact]
    public void Initialize_WritesDailyFile_AndDeletesFilesOlderThanRetention()
    {
        Directory.CreateDirectory(_dir);
        var old = Path.Combine(_dir, "test-20200101.log");
        var recent = Path.Combine(_dir, "test-recent.log");
        File.WriteAllText(old, "old");
        File.WriteAllText(recent, "recent");
        File.SetLastWriteTime(old, DateTime.Now.AddDays(-10));

        AppLog.Initialize(_dir, "test", retentionDays: 7);
        AppLog.Info("unit", "hello");
        AppLog.Warn("unit", "failed", new InvalidOperationException("boom"));

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        // Other tests may log at the same time: read without blocking the writer.
        string text;
        using (var stream = new FileStream(AppLog.CurrentFile!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream))
        {
            text = reader.ReadToEnd();
        }

        Assert.Contains("INFO  [", text);
        Assert.Contains("unit: hello", text);
        Assert.Contains("unit: failed", text);
        Assert.Contains("InvalidOperationException: boom", text);
    }

    public void Dispose()
    {
        AppLog.Disable();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // Best effort.
        }
    }
}
