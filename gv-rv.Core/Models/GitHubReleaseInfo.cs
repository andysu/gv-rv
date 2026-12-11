namespace GvRv.Core.Models;

/// <summary>
/// Downloadable release asset metadata from GitHub Releases.
/// </summary>
public sealed record GitHubReleaseAsset(
    string Name,
    string DownloadUrl,
    long SizeBytes);

/// <summary>
/// Parsed GitHub release information.
/// </summary>
public sealed record GitHubReleaseInfo(
    string TagName,
    Version Version,
    string HtmlUrl,
    string ReleaseNotes,
    GitHubReleaseAsset? InstallerAsset);

/// <summary>
/// Result of checking GitHub Releases for a newer application version.
/// </summary>
public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    Version CurrentVersion,
    GitHubReleaseInfo? LatestRelease,
    string? ErrorMessage = null)
{
    /// <summary>A newer release exists, but it has no package for this platform and application yet.</summary>
    public bool IsPackagePending =>
        !IsUpdateAvailable &&
        LatestRelease is { InstallerAsset: null } &&
        LatestRelease.Version > CurrentVersion;
}
