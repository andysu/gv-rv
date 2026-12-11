using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

public enum ReleasePlatformTarget
{
    WindowsX86,
    MacOsX64,
    MacOsArm64,
    LinuxX64,
    LinuxArm64
}

/// <summary>Which application asks for updates; selects its package on macOS and Linux.</summary>
public enum UpdateAppKind
{
    /// <summary>Archive viewer, packages named <c>gv-rv-v&lt;version&gt;-...</c>.</summary>
    Archive,

    /// <summary>Live viewer, packages named <c>gv-live-v&lt;version&gt;-...</c>.</summary>
    Live
}

/// <summary>
/// Checks GitHub Releases for newer gv-rv versions and selects the installer/package for the current platform.
/// </summary>
public sealed class GitHubUpdateService : IDisposable
{
    public const string DefaultOwner = "andysu";
    public const string DefaultRepo = "gv-rv";
    public const string DefaultLiteInstallerPrefix = "gv-rv-update-";
    public const string DefaultInstallerPrefix = "gv-rv-setup-";
    public const string DefaultInstallerSuffix = "-win-x86.exe";

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly string _owner;
    private readonly string _repo;
    private readonly string _latestReleaseWebUrl;
    private readonly string _releasesListWebUrl;
    private readonly ReleasePlatformTarget _target;
    private readonly UpdateAppKind _app;
    private readonly Func<WindowsUpdatePrerequisites> _windowsPrerequisites;

    /// <param name="windowsPrerequisites">
    /// Missing Windows prerequisites; when any is missing the full installer is chosen instead of the lite update.
    /// Default: <see cref="WindowsPrerequisiteProbe.Detect"/>.
    /// </param>
    public GitHubUpdateService(
        HttpClient? httpClient = null,
        string owner = DefaultOwner,
        string repo = DefaultRepo,
        ReleasePlatformTarget? target = null,
        UpdateAppKind app = UpdateAppKind.Archive,
        Func<WindowsUpdatePrerequisites>? windowsPrerequisites = null)
    {
        _windowsPrerequisites = windowsPrerequisites ?? WindowsPrerequisiteProbe.Detect;
        if (httpClient is null)
        {
            _httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }

        _owner = owner;
        _repo = repo;
        _target = target ?? DetectCurrentTarget();
        _app = app;
        _latestReleaseWebUrl = $"https://github.com/{owner}/{repo}/releases/latest";
        _releasesListWebUrl = $"https://github.com/{owner}/{repo}/releases";
    }

    public static ReleasePlatformTarget DetectCurrentTarget()
    {
        if (OperatingSystem.IsMacOS())
        {
            return RuntimeInformation.OSArchitecture == Architecture.Arm64
                ? ReleasePlatformTarget.MacOsArm64
                : ReleasePlatformTarget.MacOsX64;
        }

        if (OperatingSystem.IsLinux())
        {
            return RuntimeInformation.OSArchitecture == Architecture.Arm64
                ? ReleasePlatformTarget.LinuxArm64
                : ReleasePlatformTarget.LinuxX64;
        }

        return ReleasePlatformTarget.WindowsX86;
    }

    public ReleasePlatformTarget Target => _target;

    public UpdateAppKind App => _app;

    /// <summary>Package name prefix used by packaging/macos/package.sh and packaging/linux/package-appimage.sh.</summary>
    public static string PackageName(UpdateAppKind app) => app == UpdateAppKind.Live ? "gv-live" : "gv-rv";

    public static Version GetCurrentAppVersion(Assembly? assembly = null)
    {
        var target = assembly ?? Assembly.GetEntryAssembly() ?? typeof(GitHubUpdateService).Assembly;
        var infoAttr = target.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var parsedInfo = TryParseVersion(infoAttr);
        if (parsedInfo is not null)
        {
            return parsedInfo;
        }

        var asmVersion = target.GetName().Version;
        return asmVersion is not null ? NormalizeVersion(asmVersion) : new Version(1, 0, 0, 0);
    }

    public static Version NormalizeVersion(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new Version(
            Math.Max(0, version.Major),
            Math.Max(0, version.Minor),
            Math.Max(0, version.Build),
            Math.Max(0, version.Revision));
    }

    public static Version? TryParseVersion(string? tagOrVersion)
    {
        if (string.IsNullOrWhiteSpace(tagOrVersion))
        {
            return null;
        }

        var cleaned = tagOrVersion.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned[1..];
        }

        var metaIndex = cleaned.IndexOfAny(['+', '-']);
        if (metaIndex >= 0)
        {
            cleaned = cleaned[..metaIndex];
        }

        return Version.TryParse(cleaned, out var parsed)
            ? NormalizeVersion(parsed)
            : null;
    }

    public static GitHubReleaseInfo? ParseLatestReleaseJson(
        string json,
        ReleasePlatformTarget target = ReleasePlatformTarget.WindowsX86,
        UpdateAppKind app = UpdateAppKind.Archive)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return ParseReleaseElement(doc.RootElement, target, app);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static GitHubReleaseInfo? ParseLatestFromReleasesListJson(
        string json,
        ReleasePlatformTarget target = ReleasePlatformTarget.WindowsX86,
        UpdateAppKind app = UpdateAppKind.Archive)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            GitHubReleaseInfo? bestStable = null;
            GitHubReleaseInfo? bestAny = null;

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var parsed = ParseReleaseElement(item, target, app);
                if (parsed is null)
                {
                    continue;
                }

                var isPreRelease = item.TryGetProperty("prerelease", out var preProp)
                    && preProp.ValueKind == JsonValueKind.True;

                if (!isPreRelease && (bestStable is null || parsed.Version > bestStable.Version))
                {
                    bestStable = parsed;
                }

                if (bestAny is null || parsed.Version > bestAny.Version)
                {
                    bestAny = parsed;
                }
            }

            return bestStable ?? bestAny;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static GitHubReleaseInfo? ParseReleaseElement(JsonElement root, ReleasePlatformTarget target, UpdateAppKind app)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        if (!root.TryGetProperty("tag_name", out var tagProp) || tagProp.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var tagName = tagProp.GetString() ?? string.Empty;
        var version = TryParseVersion(tagName);
        if (version is null)
        {
            return null;
        }

        var htmlUrl = root.TryGetProperty("html_url", out var htmlProp) && htmlProp.ValueKind == JsonValueKind.String
            ? htmlProp.GetString() ?? string.Empty
            : string.Empty;

        var body = root.TryGetProperty("body", out var bodyProp) && bodyProp.ValueKind == JsonValueKind.String
            ? bodyProp.GetString() ?? string.Empty
            : string.Empty;

        GitHubReleaseAsset? installerAsset = null;
        if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsProp.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var name = asset.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                    ? nameProp.GetString() ?? string.Empty
                    : string.Empty;

                if (!IsPlatformAsset(name, target, out var isPreferred, app))
                {
                    continue;
                }

                var downloadUrl = asset.TryGetProperty("browser_download_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                    ? urlProp.GetString() ?? string.Empty
                    : string.Empty;

                if (string.IsNullOrWhiteSpace(downloadUrl))
                {
                    continue;
                }

                var size = asset.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out var parsedSize)
                    ? Math.Max(0, parsedSize)
                    : 0L;

                var candidate = new GitHubReleaseAsset(name, downloadUrl, size);
                if (isPreferred)
                {
                    installerAsset = candidate;
                    break;
                }

                installerAsset ??= candidate;
            }
        }

        return new GitHubReleaseInfo(tagName, version, htmlUrl, body, installerAsset);
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        Version? currentVersion = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedCurrent = NormalizeVersion(currentVersion ?? GetCurrentAppVersion());

        try
        {
            using var response = await SendGitHubWebGetAsync(_latestReleaseWebUrl, normalizedCurrent, cancellationToken);
            if (!response.IsSuccessStatusCode &&
                response.StatusCode is not HttpStatusCode.Found and not HttpStatusCode.MovedPermanently and not HttpStatusCode.RedirectKeepVerb)
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return new UpdateCheckResult(false, normalizedCurrent, null);
                }

                return new UpdateCheckResult(
                    IsUpdateAvailable: false,
                    CurrentVersion: normalizedCurrent,
                    LatestRelease: null,
                    ErrorMessage: $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})");
            }

            var tagName = ExtractTagFromUri(response.Headers.Location)
                          ?? ExtractTagFromUri(response.RequestMessage?.RequestUri);

            var pageHtml = response.Content is not null
                ? await response.Content.ReadAsStringAsync(cancellationToken)
                : string.Empty;

            if (string.IsNullOrWhiteSpace(tagName))
            {
                tagName = ExtractFirstTagFromHtml(pageHtml, _owner, _repo);
            }

            if (string.IsNullOrWhiteSpace(tagName))
            {
                using var listResponse = await SendGitHubWebGetAsync(_releasesListWebUrl, normalizedCurrent, cancellationToken);
                if (listResponse.IsSuccessStatusCode && listResponse.Content is not null)
                {
                    var listHtml = await listResponse.Content.ReadAsStringAsync(cancellationToken);
                    tagName = ExtractFirstTagFromHtml(listHtml, _owner, _repo);
                }
            }

            if (string.IsNullOrWhiteSpace(tagName))
            {
                return new UpdateCheckResult(
                    IsUpdateAvailable: false,
                    CurrentVersion: normalizedCurrent,
                    LatestRelease: null);
            }

            var parsedVersion = TryParseVersion(tagName);
            if (parsedVersion is null)
            {
                return new UpdateCheckResult(
                    IsUpdateAvailable: false,
                    CurrentVersion: normalizedCurrent,
                    LatestRelease: null,
                    ErrorMessage: "Invalid GitHub release tag.");
            }

            var missingPrerequisites = _target == ReleasePlatformTarget.WindowsX86
                ? _windowsPrerequisites()
                : WindowsUpdatePrerequisites.None;
            var assetsUrl = $"https://github.com/{_owner}/{_repo}/releases/expanded_assets/{Uri.EscapeDataString(tagName)}";
            GitHubReleaseAsset? installerAsset = null;
            using (var assetsResp = await SendGitHubWebGetAsync(assetsUrl, normalizedCurrent, cancellationToken))
            {
                if (!assetsResp.IsSuccessStatusCode)
                {
                    return new UpdateCheckResult(
                        IsUpdateAvailable: false,
                        CurrentVersion: normalizedCurrent,
                        LatestRelease: null,
                        ErrorMessage: $"HTTP {(int)assetsResp.StatusCode} ({assetsResp.ReasonPhrase})");
                }

                if (assetsResp.Content is not null)
                {
                    var assetsHtml = await assetsResp.Content.ReadAsStringAsync(cancellationToken);
                    installerAsset = ParseInstallerAssetFromExpandedAssetsHtml(
                        assetsHtml, _owner, _repo, tagName, _target, _app,
                        preferFullWindowsInstaller: missingPrerequisites != WindowsUpdatePrerequisites.None);
                }
            }

            var release = new GitHubReleaseInfo(
                TagName: tagName,
                Version: parsedVersion,
                HtmlUrl: $"https://github.com/{_owner}/{_repo}/releases/tag/{Uri.EscapeDataString(tagName)}",
                ReleaseNotes: $"GitHub Release {tagName}",
                InstallerAsset: installerAsset,
                MissingPrerequisites: installerAsset is not null && IsFullWindowsX86InstallerAsset(installerAsset.Name)
                    ? missingPrerequisites
                    : WindowsUpdatePrerequisites.None);

            // A release without a package for this platform and application is not offered:
            // its users keep the current version until the package is added to the release.
            var isNewer = release.Version > normalizedCurrent && installerAsset is not null;
            return new UpdateCheckResult(isNewer, normalizedCurrent, release);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new UpdateCheckResult(
                IsUpdateAvailable: false,
                CurrentVersion: normalizedCurrent,
                LatestRelease: null,
                ErrorMessage: ex.Message);
        }
    }

    public static string? ExtractTagFromUri(Uri? uri)
    {
        if (uri is null)
        {
            return null;
        }

        var path = uri.IsAbsoluteUri ? uri.AbsolutePath : uri.OriginalString;
        const string marker = "/releases/tag/";
        var idx = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return null;
        }

        var tag = path[(idx + marker.Length)..].Trim('/');
        var queryIdx = tag.IndexOfAny(['?', '#']);
        if (queryIdx >= 0)
        {
            tag = tag[..queryIdx];
        }

        return string.IsNullOrWhiteSpace(tag) ? null : Uri.UnescapeDataString(tag);
    }

    public static string? ExtractFirstTagFromHtml(string? html, string owner = DefaultOwner, string repo = DefaultRepo)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var pattern = $@"/{Regex.Escape(owner)}/{Regex.Escape(repo)}/releases/tag/([^""'/?#\s<]+)";
        var match = Regex.Match(html, pattern, RegexOptions.IgnoreCase);
        return match.Success ? Uri.UnescapeDataString(match.Groups[1].Value) : null;
    }

    public static GitHubReleaseAsset? ParseInstallerAssetFromExpandedAssetsHtml(
        string? html,
        string owner = DefaultOwner,
        string repo = DefaultRepo,
        string? tagName = null,
        ReleasePlatformTarget target = ReleasePlatformTarget.WindowsX86,
        UpdateAppKind app = UpdateAppKind.Archive,
        bool preferFullWindowsInstaller = false)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var pattern = $@"href=[""'](/{Regex.Escape(owner)}/{Regex.Escape(repo)}/releases/download/[^""']+)[""']";
        var matches = Regex.Matches(html, pattern, RegexOptions.IgnoreCase);
        GitHubReleaseAsset? preferredAsset = null;
        GitHubReleaseAsset? fallbackAsset = null;

        foreach (Match match in matches)
        {
            var relUrl = match.Groups[1].Value;
            var fileName = Uri.UnescapeDataString(Path.GetFileName(relUrl));
            if (!IsPlatformAsset(fileName, target, out var isPreferred, app, preferFullWindowsInstaller))
            {
                continue;
            }

            var absUrl = $"https://github.com{relUrl}";
            var asset = new GitHubReleaseAsset(fileName, absUrl, 0);
            if (isPreferred)
            {
                preferredAsset ??= asset;
            }
            else
            {
                fallbackAsset ??= asset;
            }
        }

        return preferredAsset ?? fallbackAsset;
    }

    private Task<HttpResponseMessage> SendGitHubWebGetAsync(
        string url,
        Version normalizedCurrent,
        CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("gv-rv", normalizedCurrent.ToString(3)));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        return _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
    }

    public async Task<string> DownloadInstallerAsync(
        GitHubReleaseAsset asset,
        string? destinationDirectory = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (string.IsNullOrWhiteSpace(asset.DownloadUrl))
        {
            throw new ArgumentException("Installer download URL is empty.", nameof(asset));
        }

        var targetDir = string.IsNullOrWhiteSpace(destinationDirectory)
            ? DefaultDownloadDirectory()
            : destinationDirectory;
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(targetDir);
        }
        else
        {
            Directory.CreateDirectory(targetDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var safeFileName = Path.GetFileName(asset.Name);
        if (string.IsNullOrWhiteSpace(safeFileName))
        {
            safeFileName = "gv-rv-setup-win-x86.exe";
        }

        var targetPath = Path.Combine(targetDir, safeFileName);
        var partPath = targetPath + ".part";

        using var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("gv-rv", GetCurrentAppVersion().ToString(3)));

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? (asset.SizeBytes > 0 ? asset.SizeBytes : -1L);

        try
        {
            await using (var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var destinationStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                int bytesRead;
                while ((bytesRead = await sourceStream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await destinationStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    totalRead += bytesRead;

                    if (totalBytes > 0)
                    {
                        progress?.Report(Math.Clamp((double)totalRead / totalBytes, 0.0, 1.0));
                    }
                }

                await destinationStream.FlushAsync(cancellationToken);
            }

            File.Move(partPath, targetPath, overwrite: true);
            progress?.Report(1.0);
            return targetPath;
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    /// <summary>
    /// True when <paramref name="assetName"/> is the package of <paramref name="app"/> for <paramref name="target"/>.
    /// Windows has one installer for both applications; macOS and Linux have a package per application,
    /// named <c>&lt;gv-rv|gv-live&gt;-v&lt;version&gt;-&lt;rid&gt;.dmg|.AppImage</c>.
    /// On Windows the lite update is preferred, or the full installer when
    /// <paramref name="preferFullWindowsInstaller"/> is set (a prerequisite is missing).
    /// </summary>
    public static bool IsPlatformAsset(
        string? assetName,
        ReleasePlatformTarget target,
        out bool isPreferred,
        UpdateAppKind app = UpdateAppKind.Archive,
        bool preferFullWindowsInstaller = false)
    {
        isPreferred = false;
        if (string.IsNullOrWhiteSpace(assetName))
        {
            return false;
        }

        if (target == ReleasePlatformTarget.WindowsX86)
        {
            isPreferred = preferFullWindowsInstaller
                ? IsFullWindowsX86InstallerAsset(assetName)
                : IsLiteWindowsX86InstallerAsset(assetName);
            return IsWindowsX86InstallerAsset(assetName);
        }

        var suffix = target switch
        {
            ReleasePlatformTarget.MacOsX64 => "-osx-x64.dmg",
            ReleasePlatformTarget.MacOsArm64 => "-osx-arm64.dmg",
            ReleasePlatformTarget.LinuxX64 => "-linux-x64.AppImage",
            ReleasePlatformTarget.LinuxArm64 => "-linux-arm64.AppImage",
            _ => null
        };
        if (suffix is null)
        {
            return false;
        }

        var prefix = PackageName(app) + "-v";
        isPreferred = assetName.Length > prefix.Length + suffix.Length &&
                      assetName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                      assetName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
        return isPreferred;
    }

    /// <summary>
    /// Per-user download folder: <c>%TEMP%\gv-rv-updates</c> on Windows and <c>$TMPDIR/gv-rv-updates</c> on macOS
    /// (both per user); on Linux <c>$XDG_CACHE_HOME/gv-rv/updates</c> (default <c>~/.cache</c>),
    /// because <c>/tmp</c> is shared by all users and the update script runs files from this folder.
    /// </summary>
    public static string DefaultDownloadDirectory()
    {
        if (OperatingSystem.IsLinux())
        {
            var cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            if (string.IsNullOrWhiteSpace(cache) || !Path.IsPathRooted(cache))
            {
                cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
            }

            return Path.Combine(cache, "gv-rv", "updates");
        }

        return Path.Combine(Path.GetTempPath(), "gv-rv-updates");
    }

    public static bool IsLiteWindowsX86InstallerAsset(string? assetName) =>
        !string.IsNullOrWhiteSpace(assetName) &&
        assetName.StartsWith(DefaultLiteInstallerPrefix, StringComparison.OrdinalIgnoreCase) &&
        assetName.EndsWith(DefaultInstallerSuffix, StringComparison.OrdinalIgnoreCase);

    public static bool IsFullWindowsX86InstallerAsset(string? assetName) =>
        !string.IsNullOrWhiteSpace(assetName) &&
        assetName.StartsWith(DefaultInstallerPrefix, StringComparison.OrdinalIgnoreCase) &&
        assetName.EndsWith(DefaultInstallerSuffix, StringComparison.OrdinalIgnoreCase);

    public static bool IsWindowsX86InstallerAsset(string? assetName) =>
        IsLiteWindowsX86InstallerAsset(assetName) || IsFullWindowsX86InstallerAsset(assetName);

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of incomplete download.
        }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
