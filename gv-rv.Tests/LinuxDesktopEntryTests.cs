using System.Buffers.Binary;
using GvRv.UI;
using Xunit;

namespace GvRv.Tests;

/// <summary>Files that put both Avalonia apps into the GNOME app list with their icon (packaging/linux).</summary>
public class LinuxDesktopEntryTests
{
    private static string PackagingDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "gv-rv.sln")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("gv-rv.sln"), "packaging", "linux");
    }

    private static Dictionary<string, string> ReadEntry(string id)
    {
        var lines = File.ReadAllLines(Path.Combine(PackagingDir(), id + ".desktop"));
        Assert.Equal("[Desktop Entry]", lines[0]);
        return lines.Skip(1).Where(l => l.Contains('=')).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
    }

    [Theory]
    [InlineData(AppIds.Archive, "gv-rv")]
    [InlineData(AppIds.Live, "gv-live")]
    public void DesktopEntry_MatchesTheWindowClassAndStartsTheApp(string id, string executable)
    {
        var entry = ReadEntry(id);

        Assert.Equal("Application", entry["Type"]);
        // GNOME finds the entry of an open window by its class, which the app sets to its id.
        Assert.Equal(id, entry["StartupWMClass"]);
        Assert.Equal(executable, entry["Exec"]);
        Assert.Equal(AppIds.Archive, entry["Icon"]);
        Assert.False(string.IsNullOrWhiteSpace(entry["Name"]));
        Assert.False(string.IsNullOrWhiteSpace(entry["Name[uk]"]));
        Assert.EndsWith(";", entry["Categories"]);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    [InlineData(48)]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(256)]
    public void Icon_IsAPngOfItsFolderSize(int size)
    {
        var path = Path.Combine(PackagingDir(), "icons", "hicolor", $"{size}x{size}", "apps", AppIds.Archive + ".png");
        var header = File.ReadAllBytes(path).AsSpan(0, 24);

        Assert.True(header[..8].SequenceEqual(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A }));
        Assert.Equal(size, BinaryPrimitives.ReadInt32BigEndian(header[16..]));
        Assert.Equal(size, BinaryPrimitives.ReadInt32BigEndian(header[20..]));
    }
}
