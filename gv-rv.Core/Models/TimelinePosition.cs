using GvRv.Core.Models;

namespace GvRv.Core.Models;

/// <summary>
/// Represents a resolved playback segment and time offset within it.
/// </summary>
public sealed record TimelinePosition(ArchiveSegment Segment, TimeSpan Offset);
