using System.Buffers.Binary;
using System.Globalization;
using System.Resources;
using GvRv.Avalonia;
using GvRv.Avalonia.ViewModels;
using GvRv.Core.Models;
using GvRv.Core.Services;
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
    [InlineData("TimelineLegendHasVideo")]
    [InlineData("TimelineLegendNoVideo")]
    [InlineData("TimelineResetZoom")]
    [InlineData("TimelineResetZoomToolTip")]
    [InlineData("MotionStartButton")]
    [InlineData("MotionStopToolTip")]
    [InlineData("MotionLocalOnly")]
    [InlineData("MotionNotCheckedFormat")]
    [InlineData("NextMotionLabel")]
    [InlineData("HelpMenu")]
    [InlineData("AvaloniaHelpBody")]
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

    [Fact]
    public void TimelineView_ZoomsAroundCursorPansAndResets()
    {
        var view = new TimelineView();
        Assert.False(view.IsZoomed);

        view.Zoom(0.5, zoomIn: true);
        Assert.True(view.IsZoomed);
        Assert.Equal(43200, (view.StartSec + view.EndSec) / 2, 3); // the point under the cursor stays
        Assert.Equal(86400 / 1.6, view.EndSec - view.StartSec, 3);

        var (start, end) = (view.StartSec, view.EndSec);
        view.PanFrom(start, end, deltaPixels: 100, pixelWidth: 1000); // drag right: earlier times
        Assert.Equal(start - (end - start) * 0.1, view.StartSec, 3);

        for (var i = 0; i < 40; i++)
        {
            view.Zoom(0.5, zoomIn: true);
        }

        Assert.Equal(DailyTimelineHelper.MinViewSpanSeconds, view.EndSec - view.StartSec, 3);
        view.Reset();
        Assert.Equal((0.0, DailyTimelineHelper.FullDaySeconds), (view.StartSec, view.EndSec));
    }

    [Fact]
    public void TimelineView_MergesCloseSpansAndKeepsGaps()
    {
        var date = new DateOnly(2026, 12, 8);
        var segments = new[]
        {
            Segment(date.ToDateTime(new TimeOnly(10, 0))),
            Segment(date.ToDateTime(new TimeOnly(10, 1))), // continues the first one
            Segment(date.ToDateTime(new TimeOnly(18, 0)))
        };

        var projected = DailyTimelineHelper.ProjectSegments(segments, date, 0, DailyTimelineHelper.FullDaySeconds, 1440);
        var spans = TimelineView.MergeSpans(projected);

        Assert.Equal(2, spans.Count);
        Assert.Equal(600, spans[0].StartX, 3);
        Assert.Equal(603.5, spans[0].EndX, 3); // a one-minute bar is drawn at least 2.5 px wide
        Assert.Equal(1080, spans[1].StartX, 3);
    }

    [Fact]
    public void TimelineView_ClickAtEndOpensJustBeforeItAndLegendNamesTheRecording()
    {
        var start = new DateTime(2026, 12, 8, 10, 0, 0);
        var segment = Segment(start);
        var atEnd = new DailyTimelineHelper.TimelineHoverInfo(0, segment.EndTime, segment.EndTime, true, segment, segment.EndTime);
        var inside = atEnd with { SeekTime = start.AddSeconds(30) };
        var empty = new DailyTimelineHelper.TimelineHoverInfo(0, start.AddHours(2), start.AddHours(2), false, null, null);

        Assert.Equal(segment.EndTime.AddMilliseconds(-200), TimelineView.SeekTime(atEnd));
        Assert.Equal(start.AddSeconds(30), TimelineView.SeekTime(inside));
        Assert.Equal(start.AddHours(2), TimelineView.SeekTime(empty));

        Assert.Equal("TimelineLegendHasVideo: 10:00:00 – 10:01:00 (01:00)", TimelineView.LegendDetail(atEnd, key => key));
        Assert.Equal("TimelineLegendNoVideo", TimelineView.LegendDetail(empty, key => key));

        // 15.92 s of a file reads as 00:16, the same as in the recordings tree.
        var inspected = atEnd with { HitSegmentEndTime = start.AddSeconds(15.92) };
        Assert.Equal("TimelineLegendHasVideo: 10:00:00 – 10:00:16 (00:16)", TimelineView.LegendDetail(inspected, key => key));
    }

    [Fact]
    public void TimelineView_LegendNamesMotionUnderTheCursor()
    {
        var start = new DateTime(2026, 12, 8, 10, 0, 0);
        var segment = Segment(start);
        var motion = new[] { new MotionInterval(start.AddSeconds(10), start.AddSeconds(14), 0.2) };
        var hit = new DailyTimelineHelper.TimelineHoverInfo(0, start.AddSeconds(12), start.AddSeconds(12), true, segment, segment.EndTime);

        Assert.True(TimelineView.IsInMotion(motion, start.AddSeconds(12)));
        Assert.False(TimelineView.IsInMotion(motion, start.AddSeconds(20)));
        Assert.EndsWith("(01:00) · MotionDetectedSuffix", TimelineView.LegendDetail(hit, key => key, inMotion: true));
    }

    [Fact]
    public void SegmentNode_IsDimmedWhileMotionSearchIsPending()
    {
        var node = new SegmentTreeNode(new DateOnly(2026, 12, 8), Segment(new DateTime(2026, 12, 8, 10, 0, 0)));
        node.ApplyInspectionResult(isDamaged: false, TimeSpan.FromSeconds(16));
        Assert.False(node.IsDimmed);

        node.IsMotionPending = true;
        Assert.True(node.IsDimmed);
        Assert.True(node.CanPlay); // still playable while waiting

        node.IsMotionPending = false;
        node.HasMotion = true;
        Assert.False(node.IsDimmed);
        Assert.Contains(Loc.Instance["MotionDetectedSuffix"], node.ToolTipText);
    }

    [Fact]
    public void Inspection_DamagedFileKeepsItsMarkAndGetsLengthFromFrames()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gvrv-test-{Guid.NewGuid():N}.avi");
        // No index at the end (as when recording stopped abruptly): four frames at 25 fps with their times.
        File.WriteAllBytes(path, AviFrameIndexTests.BuildAvi(
            frames: [[1], [2], [3], [4]],
            texts: ["#1-10:00:00.000", "#1-10:00:00.040", "#1-10:00:00.160", "#1-10:00:00.200"]));
        try
        {
            var result = SegmentInspection.Inspect(path);
            Assert.True(result.IsDamaged);
            Assert.Equal(TimeSpan.FromMilliseconds(240), result.Duration); // last frame time + one frame step

            var node = new SegmentTreeNode(new DateOnly(2026, 12, 8), Segment(new DateTime(2026, 12, 8, 10, 0, 0)));
            node.ApplyInspectionResult(result.IsDamaged, result.Duration);
            Assert.True(node.CanPlay);
            Assert.True(node.IsDamaged);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Inspection_UnreadableFileIsDamagedWithoutLength()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gvrv-test-{Guid.NewGuid():N}.avi");
        File.WriteAllBytes(path, new byte[64]);
        try
        {
            Assert.Equal(new SegmentInspection.Result(true, null), SegmentInspection.Inspect(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A symbolic link to a recording is inspected as the recording itself (real sample from <c>GVRV_SAMPLE_AVI</c>).</summary>
    [Fact]
    public void Inspection_SymbolicLinkIsTheRecording()
    {
        var sample = GeoVisionFrameNormalizerTests.SamplePath("GVRV_SAMPLE_AVI");
        if (sample is null || OperatingSystem.IsWindows())
        {
            return;
        }

        var link = Path.Combine(Path.GetTempPath(), $"gvrv-test-{Guid.NewGuid():N}.avi");
        File.CreateSymbolicLink(link, sample);
        try
        {
            Assert.True(AviRepairService.InspectAvi(sample).IsHealthy);
            Assert.Equal(AviRepairService.InspectAvi(sample), AviRepairService.InspectAvi(link));
            Assert.False(SegmentInspection.Inspect(link).IsDamaged);
        }
        finally
        {
            File.Delete(link);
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

    [Fact]
    public void SaveFileNames_CameraAndTime()
    {
        var start = new DateTime(2026, 12, 14, 8, 47, 5);
        Assert.Equal("Cam01_2026-12-14_08-47-05.avi", ArchiveLayout.ClipFileName(1, start));
        Assert.Equal("Cam12_2026-12-14_08-47-50.png", ArchiveLayout.FrameFileName(12, start.AddSeconds(45)));
    }
}
