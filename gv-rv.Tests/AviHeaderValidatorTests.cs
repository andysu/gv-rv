using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public sealed class AviHeaderValidatorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "gv-rv-avi-" + Guid.NewGuid().ToString("N"));

    public AviHeaderValidatorTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void IsValidAviFile_ValidRiffAviHeader_ReturnsTrue()
    {
        var path = Path.Combine(_tempDir, "valid.avi");
        var data = new byte[64];
        // RIFF....AVI 
        data[0] = (byte)'R'; data[1] = (byte)'I'; data[2] = (byte)'F'; data[3] = (byte)'F';
        data[8] = (byte)'A'; data[9] = (byte)'V'; data[10] = (byte)'I'; data[11] = (byte)' ';
        File.WriteAllBytes(path, data);

        Assert.True(AviHeaderValidator.IsValidAviFile(path));
    }

    [Fact]
    public void IsValidAviFile_CorruptedEmptyOrMissing_ReturnsFalse()
    {
        var emptyPath = Path.Combine(_tempDir, "empty.avi");
        File.WriteAllBytes(emptyPath, Array.Empty<byte>());

        var badHeaderPath = Path.Combine(_tempDir, "bad.avi");
        File.WriteAllBytes(badHeaderPath, new byte[32]);

        Assert.False(AviHeaderValidator.IsValidAviFile(emptyPath));
        Assert.False(AviHeaderValidator.IsValidAviFile(badHeaderPath));
        Assert.False(AviHeaderValidator.IsValidAviFile(Path.Combine(_tempDir, "missing.avi")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
