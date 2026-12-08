using System.Buffers.Binary;
using System.Globalization;
using System.Resources;
using GvRv.Avalonia;
using GvRv.Avalonia.ViewModels;
using GvRv.Core.Models;
using GvRv.UI;
using Xunit;

namespace GvRv.Tests;

public class ArchiveAvaloniaTests
{
    [Theory]
    [InlineData(GridLayoutMode.Single, 1, 1)]
    [InlineData(GridLayoutMode.Quad, 2, 2)]
    [InlineData(GridLayoutMode.Octa, 2, 4)]
    public void GridShape_MatchesWpf(GridLayoutMode mode, int rows, int columns) =>
        Assert.Equal((rows, columns), ArchiveLayout.Shape(mode));

    [Fact]
    public void SourceTitle_LocalShowsFolderName_ServerShowsAddress()
    {
        var folder = Path.Combine(Path.GetTempPath(), "archive", "GV");
        Assert.Equal("GV", ArchiveLayout.SourceTitle(ArchiveSourceKind.LocalDirectory, folder + Path.DirectorySeparatorChar));
        Assert.Equal("192.0.2.10:5552", ArchiveLayout.SourceTitle(ArchiveSourceKind.RemoteViewLogServer, "192.0.2.10:5552"));
    }

    [Theory]
    [InlineData(0.5, "1/2x")]
    [InlineData(1.0, "1x")]
    [InlineData(8.0, "8x")]
    public void SpeedText_MatchesWpfButtons(double speed, string expected) =>
        Assert.Equal(expected, ArchiveLayout.SpeedText(speed));

    [Fact]
    public void ClipTime_IsMinutesAndSeconds_HoursFromOneHour()
    {
        Assert.Equal("00:05", ArchiveLayout.ClipTime(TimeSpan.FromSeconds(5.9)));
        Assert.Equal("01:05", ArchiveLayout.ClipTime(TimeSpan.FromSeconds(65)));
        Assert.Equal("1:00:01", ArchiveLayout.ClipTime(TimeSpan.FromSeconds(3601)));
    }

    [Theory]
    [InlineData(null, "?")]
    [InlineData(0.0, "?")]
    [InlineData(0.4, "00:01")]
    [InlineData(65.2, "01:05")]
    [InlineData(3725.0, "01:02:05")]
    public void Duration_IsShortAndRounded(double? seconds, string expected) =>
        Assert.Equal(expected, SegmentText.FormatDuration(seconds is { } s ? TimeSpan.FromSeconds(s) : null));

    [Fact]
    public void SegmentNode_IsPlayableOnlyAfterInspectionWithDuration()
    {
        var node = new SegmentTreeNode(new DateOnly(2026, 12, 8), Segment(new DateTime(2026, 12, 8, 10, 23, 57)));
        Assert.False(node.CanPlay);
        Assert.Equal("10:23:57  (?)", node.DisplayText);

        node.ApplyInspectionResult(isDamaged: false, TimeSpan.FromSeconds(65));
        Assert.True(node.CanPlay);
        Assert.Equal("10:23:57  (01:05)", node.DisplayText);

        node.ApplyInspectionResult(isDamaged: true, null);
        Assert.False(node.CanPlay);
        Assert.True(node.IsDamaged);
    }

    [Fact]
    public void DateNode_CreatesSegmentsOnFirstExpand()
    {
        var date = new DateOnly(2026, 12, 8);
        var node = new DateTreeNode(date, [Segment(date.ToDateTime(new TimeOnly(9, 0))), Segment(date.ToDateTime(new TimeOnly(10, 0)))]);
        var loaded = 0;
        node.ChildrenLoaded += (_, _) => loaded++;

        Assert.Equal("2026-12-08  (2)", node.DisplayText);
        Assert.IsType<PlaceholderTreeNode>(Assert.Single(node.Children));

        node.IsExpanded = true;
        node.IsExpanded = false;
        node.IsExpanded = true;

        Assert.Equal(2, node.Segments.Count());
        Assert.Equal(1, loaded);
    }

    [Theory]
    [InlineData("10.0.0.1", "5552", "2", true, null)]
    [InlineData(" ", "5552", "2", false, "RemoteValidationError")]
    [InlineData("10.0.0.1", "0", "2", false, "RemoteValidationError")]
    [InlineData("10.0.0.1", "5552", "91", false, "RemoteValidationError")]
    public void ServerFields_AreValidatedAsInWpf(string host, string port, string days, bool valid, string? error)
    {
        var options = RemoteConnectInput.TryBuild(host, port, days, " user ", "secret", out var daysToLoad, out var errorKey);
        Assert.Equal(valid, options is not null);
        Assert.Equal(error, errorKey);
        if (options is not null)
        {
            Assert.Equal("user", options.Username);
            Assert.Equal(2, daysToLoad);
        }
    }

    [Theory]
    [InlineData("ThemeSystem")]
    [InlineData("MenuThemeDay")]
    [InlineData("MenuThemeNight")]
    [InlineData("MenuLanguage")]
    [InlineData("MoreMenu")]
    [InlineData("OpenSourceToolTip")]
    [InlineData("OpenFolderMenu")]
    [InlineData("OpenServerMenu")]
    [InlineData("ArchiveSummaryFormat")]
    [InlineData("SidebarToolTip")]
    [InlineData("NoRecordingsForCamera")]
    [InlineData("ActionPlay")]
    [InlineData("ActionPause")]
    [InlineData("ActionStop")]
    [InlineData("LoadingSegment")]
    [InlineData("SpeedMenuFormat")]
    public void NewStrings_ExistInBothLanguages(string key)
    {
        var resources = new ResourceManager("GvRv.Avalonia.Resources.Strings", typeof(Loc).Assembly);
        var en = resources.GetString(key, CultureInfo.GetCultureInfo("en"));
        var uk = resources.GetString(key, CultureInfo.GetCultureInfo("uk"));
        Assert.False(string.IsNullOrEmpty(en));
        Assert.False(string.IsNullOrEmpty(uk));
        Assert.NotEqual(en, uk);
    }

    /// <summary>Every icon in <see cref="Icons"/> must be in the bundled subset, otherwise it shows as an empty box.</summary>
    [Fact]
    public void IconFont_HasEveryIcon()
    {
        var glyphs = typeof(Icons).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string) && f.Name != nameof(Icons.GoogleFontsIconNames))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
        Assert.Equal(Icons.GoogleFontsIconNames.Split(',').Length, glyphs.Count);

        var codePoints = ReadCmapFormat4(File.ReadAllBytes(FindRepoFile("gv-rv.UI.Avalonia", "Assets", "Fonts", "MaterialSymbolsRounded-subset.ttf")));
        foreach (var glyph in glyphs)
        {
            Assert.Single(glyph);
            Assert.Contains(glyph[0], codePoints);
        }
    }

    private static ArchiveSegment Segment(DateTime start) =>
        new(1, start, start.AddMinutes(1), $"/archive/cam01/{start:HHmmss}.avi", 1024);

    private static string FindRepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine([dir.FullName, .. parts]);
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new FileNotFoundException(Path.Combine(parts));
    }

    /// <summary>Code points of the Unicode BMP cmap subtable (format 4) of a TrueType font.</summary>
    private static HashSet<char> ReadCmapFormat4(byte[] font)
    {
        var tables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        var cmap = -1;
        for (var i = 0; i < tables; i++)
        {
            var record = 12 + 16 * i;
            if (font.AsSpan(record, 4).SequenceEqual("cmap"u8))
            {
                cmap = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(record + 8));
            }
        }

        Assert.True(cmap >= 0, "No cmap table.");
        var result = new HashSet<char>();
        var subtables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(cmap + 2));
        for (var i = 0; i < subtables; i++)
        {
            var offset = cmap + (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(cmap + 8 + 8 * i));
            if (BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(offset)) != 4)
            {
                continue;
            }

            var segments = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(offset + 6)) / 2;
            for (var s = 0; s < segments; s++)
            {
                var end = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(offset + 14 + 2 * s));
                var start = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(offset + 16 + 2 * segments + 2 * s));
                for (var c = start; c <= end && c != 0xFFFF; c++)
                {
                    result.Add((char)c);
                }
            }
        }

        return result;
    }
}
