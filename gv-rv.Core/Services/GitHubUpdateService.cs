using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Checks GitHub Releases for newer gv-rv versions and downloads the Windows x86 installer.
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
    private readonly string _latestReleaseApiUrl;
    private readonly string _releasesListApiUrl;

    public GitHubUpdateService(
        HttpClient? httpClient = null,
        string owner = DefaultOwner,
        string repo = DefaultRepo)
    {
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

        _latestReleaseApiUrl = $"https://api.github.com/repos/{owner}/{repo}/releases/latest";
        _releasesListApiUrl = $"https://api.github.com/repos/{owner}/{repo}/releases?per_page=10";
    }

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

    public static GitHubReleaseInfo? ParseLatestReleaseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return ParseReleaseElement(doc.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static GitHubReleaseInfo? ParseLatestFromReleasesListJson(string json)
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
                var parsed = ParseReleaseElement(item);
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

    private static GitHubReleaseInfo? ParseReleaseElement(JsonElement root)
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

                if (!IsWindowsX86InstallerAsset(name))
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
                if (IsLiteWindowsX86InstallerAsset(name))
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
            using var response = await SendGitHubGetAsync(_latestReleaseApiUrl, normalizedCurrent, cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return await CheckReleasesListFallbackAsync(normalizedCurrent, cancellationToken);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    IsUpdateAvailable: false,
                    CurrentVersion: normalizedCurrent,
                    LatestRelease: null,
                    ErrorMessage: $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})");
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var release = ParseLatestReleaseJson(json);
            if (release is null)
            {
                return new UpdateCheckResult(
                    IsUpdateAvailable: false,
                    CurrentVersion: normalizedCurrent,
                    LatestRelease: null,
                    ErrorMessage: "Invalid GitHub release metadata.");
            }

            var isNewer = release.Version > normalizedCurrent;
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

    private async Task<UpdateCheckResult> CheckReleasesListFallbackAsync(
        Version normalizedCurrent,
        CancellationToken cancellationToken)
    {
        using var response = await SendGitHubGetAsync(_releasesListApiUrl, normalizedCurrent, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return new UpdateCheckResult(
                IsUpdateAvailable: false,
                CurrentVersion: normalizedCurrent,
                LatestRelease: null,
                ErrorMessage: $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})");
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var release = ParseLatestFromReleasesListJson(json);
        if (release is null)
        {
            return new UpdateCheckResult(
                IsUpdateAvailable: false,
                CurrentVersion: normalizedCurrent,
                LatestRelease: null);
        }

        var isNewer = release.Version > normalizedCurrent;
        return new UpdateCheckResult(isNewer, normalizedCurrent, release);
    }

    private Task<HttpResponseMessage> SendGitHubGetAsync(
        string url,
        Version normalizedCurrent,
        CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("gv-rv", normalizedCurrent.ToString(3)));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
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
            ? Path.Combine(Path.GetTempPath(), "gv-rv-updates")
            : destinationDirectory;
        Directory.CreateDirectory(targetDir);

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

    public static bool IsLiteWindowsX86InstallerAsset(string? assetName) =>
        !string.IsNullOrWhiteSpace(assetName) &&
        assetName.StartsWith(DefaultLiteInstallerPrefix, StringComparison.OrdinalIgnoreCase) &&
        assetName.EndsWith(DefaultInstallerSuffix, StringComparison.OrdinalIgnoreCase);

    public static bool IsWindowsX86InstallerAsset(string? assetName) =>
        IsLiteWindowsX86InstallerAsset(assetName) ||
        (!string.IsNullOrWhiteSpace(assetName) &&
         assetName.StartsWith(DefaultInstallerPrefix, StringComparison.OrdinalIgnoreCase) &&
         assetName.EndsWith(DefaultInstallerSuffix, StringComparison.OrdinalIgnoreCase));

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
