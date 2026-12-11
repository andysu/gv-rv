using System.Net;
using System.Text;
using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public sealed class GitHubUpdateServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"gv-rv-update-{Guid.NewGuid():N}");

    public GitHubUpdateServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void TryParseVersion_HandlesPrefixSuffixAndNormalization()
    {
        Assert.Equal(new Version(1, 0, 11, 0), GitHubUpdateService.TryParseVersion("v1.0.11"));
        Assert.Equal(new Version(1, 2, 3, 0), GitHubUpdateService.TryParseVersion("V1.2.3-rc1+abc"));
        Assert.Equal(new Version(2, 0, 0, 0), GitHubUpdateService.TryParseVersion("2.0"));
        Assert.Null(GitHubUpdateService.TryParseVersion("release-latest"));
        Assert.Null(GitHubUpdateService.TryParseVersion(null));
    }

    [Fact]
    public void ParseLatestReleaseJson_ExtractsVersionNotesAndWindowsInstallerAsset()
    {
        const string json = """
        {
          "tag_name": "v1.0.11",
          "html_url": "https://github.com/andysu/gv-rv/releases/tag/v1.0.11",
          "body": "## Changes\n- Added GitHub updater",
          "assets": [
            {
              "name": "gv-rv-v1.0.11-symbols.zip",
              "browser_download_url": "https://example.invalid/symbols.zip",
              "size": 100
            },
            {
              "name": "gv-rv-setup-v1.0.11-win-x86.exe",
              "browser_download_url": "https://example.invalid/gv-rv-setup-v1.0.11-win-x86.exe",
              "size": 12345678
            }
          ]
        }
        """;

        var parsed = GitHubUpdateService.ParseLatestReleaseJson(json);

        Assert.NotNull(parsed);
        Assert.Equal("v1.0.11", parsed.TagName);
        Assert.Equal(new Version(1, 0, 11, 0), parsed.Version);
        Assert.Equal("https://github.com/andysu/gv-rv/releases/tag/v1.0.11", parsed.HtmlUrl);
        Assert.Contains("Added GitHub updater", parsed.ReleaseNotes);
        Assert.NotNull(parsed.InstallerAsset);
        Assert.Equal("gv-rv-setup-v1.0.11-win-x86.exe", parsed.InstallerAsset.Name);
        Assert.Equal(12345678, parsed.InstallerAsset.SizeBytes);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_DetectsNewerVersionAndSameVersion()
    {
        const string assetsHtml = """
        <ul>
          <li><a href="/andysu/gv-rv/releases/download/v1.0.33/gv-rv-setup-v1.0.33-win-x86.exe">setup</a></li>
          <li><a href="/andysu/gv-rv/releases/download/v1.0.33/gv-rv-update-v1.0.33-win-x86.exe">update</a></li>
        </ul>
        """;

        using var client = new HttpClient(new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri("/andysu/gv-rv/releases/tag/v1.0.33", UriKind.Relative);
                return resp;
            }

            if (req.RequestUri.AbsolutePath.EndsWith("/releases/expanded_assets/v1.0.33", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(assetsHtml, Encoding.UTF8, "text/html")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        using var service = new GitHubUpdateService(client, target: ReleasePlatformTarget.WindowsX86, windowsPrerequisites: NoMissing);

        var newer = await service.CheckForUpdatesAsync(new Version(1, 0, 32, 0));
        Assert.True(newer.IsUpdateAvailable);
        Assert.Null(newer.ErrorMessage);
        Assert.Equal(new Version(1, 0, 33, 0), newer.LatestRelease?.Version);
        Assert.Equal("gv-rv-update-v1.0.33-win-x86.exe", newer.LatestRelease?.InstallerAsset?.Name);
        Assert.Equal("https://github.com/andysu/gv-rv/releases/download/v1.0.33/gv-rv-update-v1.0.33-win-x86.exe", newer.LatestRelease?.InstallerAsset?.DownloadUrl);

        var same = await service.CheckForUpdatesAsync(new Version(1, 0, 33, 0));
        Assert.False(same.IsUpdateAvailable);
        Assert.Null(same.ErrorMessage);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_ReturnsErrorOnHttpFailure()
    {
        using var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            ReasonPhrase = "rate limit exceeded"
        }));
        using var service = new GitHubUpdateService(client, target: ReleasePlatformTarget.WindowsX86, windowsPrerequisites: NoMissing);

        var result = await service.CheckForUpdatesAsync(new Version(1, 0, 10, 0));

        Assert.False(result.IsUpdateAvailable);
        Assert.Null(result.LatestRelease);
        Assert.Contains("403", result.ErrorMessage);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_FallsBackToReleasesListOn404ForPreReleaseOrEmptyReleases()
    {
        const string preReleaseHtml = """
        <a href="/andysu/gv-rv/releases/tag/v1.0.12">v1.0.12</a>
        """;

        using var preReleaseClient = new HttpClient(new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html><body>No latest</body></html>", Encoding.UTF8, "text/html")
                };
            }

            if (req.RequestUri.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(preReleaseHtml, Encoding.UTF8, "text/html")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """<a href="/andysu/gv-rv/releases/download/v1.0.12/gv-rv-setup-v1.0.12-win-x86.exe">setup</a>""",
                    Encoding.UTF8,
                    "text/html")
            };
        }));
        using var service = new GitHubUpdateService(preReleaseClient, target: ReleasePlatformTarget.WindowsX86, windowsPrerequisites: NoMissing);

        var newer = await service.CheckForUpdatesAsync(new Version(1, 0, 11, 0));
        Assert.True(newer.IsUpdateAvailable);
        Assert.Null(newer.ErrorMessage);
        Assert.Equal("v1.0.12", newer.LatestRelease?.TagName);

        var current = await service.CheckForUpdatesAsync(new Version(1, 0, 12, 0));
        Assert.False(current.IsUpdateAvailable);
        Assert.Null(current.ErrorMessage);

        using var emptyClient = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><body>No releases</body></html>", Encoding.UTF8, "text/html")
        }));
        using var emptyService = new GitHubUpdateService(emptyClient, windowsPrerequisites: NoMissing);

        var emptyResult = await emptyService.CheckForUpdatesAsync(new Version(1, 0, 11, 0));
        Assert.False(emptyResult.IsUpdateAvailable);
        Assert.Null(emptyResult.LatestRelease);
        Assert.Null(emptyResult.ErrorMessage);
    }

    [Fact]
    public async Task DownloadInstallerAsync_SavesFileAndReportsProgress()
    {
        var payload = Encoding.ASCII.GetBytes("MZ-TEST-INSTALLER-PAYLOAD");
        using var client = new HttpClient(new StubHttpHandler(_ =>
        {
            var msg = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            msg.Content.Headers.ContentLength = payload.Length;
            return msg;
        }));
        using var service = new GitHubUpdateService(client, target: ReleasePlatformTarget.WindowsX86, windowsPrerequisites: NoMissing);

        var asset = new GitHubReleaseAsset(
            "gv-rv-setup-v1.0.11-win-x86.exe",
            "https://example.invalid/gv-rv-setup-v1.0.11-win-x86.exe",
            payload.Length);

        var reported = new List<double>();
        var progress = new Progress<double>(p => reported.Add(p));

        var path = await service.DownloadInstallerAsync(asset, _tempDir, progress);

        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".part"));
        Assert.Equal(payload, await File.ReadAllBytesAsync(path));
        Assert.Contains(reported, p => p >= 0.99);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_PrefersLiteUpdateInstallerOverFullSetup()
    {
        const string assetsHtml = """
            <ul>
              <li><a href="/andysu/gv-rv/releases/download/v1.0.22/gv-rv-setup-v1.0.22-win-x86.exe">setup</a></li>
              <li><a href="/andysu/gv-rv/releases/download/v1.0.22/gv-rv-update-v1.0.22-win-x86.exe">update</a></li>
            </ul>
            """;

        using var client = new HttpClient(new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri("https://github.com/andysu/gv-rv/releases/tag/v1.0.22");
                return resp;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(assetsHtml, Encoding.UTF8, "text/html")
            };
        }));
        using var service = new GitHubUpdateService(client, target: ReleasePlatformTarget.WindowsX86, windowsPrerequisites: NoMissing);

        var result = await service.CheckForUpdatesAsync(new Version(1, 0, 21, 0));

        Assert.True(result.IsUpdateAvailable);
        Assert.NotNull(result.LatestRelease?.InstallerAsset);
        Assert.Equal("gv-rv-update-v1.0.22-win-x86.exe", result.LatestRelease!.InstallerAsset!.Name);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_FallsBackToFullSetupWhenLiteAssetIsMissing()
    {
        const string assetsHtml = """
            <ul>
              <li><a href="/andysu/gv-rv/releases/download/v1.0.21/gv-rv-setup-v1.0.21-win-x86.exe">setup</a></li>
            </ul>
            """;

        using var client = new HttpClient(new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri("https://github.com/andysu/gv-rv/releases/tag/v1.0.21");
                return resp;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(assetsHtml, Encoding.UTF8, "text/html")
            };
        }));
        using var service = new GitHubUpdateService(client, target: ReleasePlatformTarget.WindowsX86, windowsPrerequisites: NoMissing);

        var result = await service.CheckForUpdatesAsync(new Version(1, 0, 20, 0));

        Assert.True(result.IsUpdateAvailable);
        Assert.NotNull(result.LatestRelease?.InstallerAsset);
        Assert.Equal("gv-rv-setup-v1.0.21-win-x86.exe", result.LatestRelease!.InstallerAsset!.Name);
    }

    [Theory]
    [InlineData(ReleasePlatformTarget.WindowsX86, "gv-rv-update-v1.0.38-win-x86.exe")]
    [InlineData(ReleasePlatformTarget.MacOsX64, "gv-rv-v1.0.38-osx-x64.dmg")]
    [InlineData(ReleasePlatformTarget.MacOsArm64, "gv-rv-v1.0.38-osx-arm64.dmg")]
    [InlineData(ReleasePlatformTarget.LinuxX64, "gv-rv-v1.0.38-linux-x64.AppImage")]
    [InlineData(ReleasePlatformTarget.LinuxArm64, "gv-rv-v1.0.38-linux-arm64.AppImage")]
    public void ParseLatestReleaseJson_SelectsPlatformSpecificAssets(ReleasePlatformTarget target, string expectedName)
    {
        const string json = """
            {
              "tag_name": "v1.0.38",
              "html_url": "https://github.com/andysu/gv-rv/releases/tag/v1.0.38",
              "body": "Release notes",
              "assets": [
                { "name": "gv-rv-setup-v1.0.38-win-x86.exe", "browser_download_url": "https://example.test/win-full.exe", "size": 100 },
                { "name": "gv-rv-update-v1.0.38-win-x86.exe", "browser_download_url": "https://example.test/win-lite.exe", "size": 50 },
                { "name": "gv-rv-v1.0.38-osx-x64.dmg", "browser_download_url": "https://example.test/mac-x64.dmg", "size": 60 },
                { "name": "gv-rv-v1.0.38-osx-arm64.dmg", "browser_download_url": "https://example.test/mac-arm64.dmg", "size": 60 },
                { "name": "gv-rv-v1.0.38-linux-x64.AppImage", "browser_download_url": "https://example.test/linux-x64.AppImage", "size": 70 },
                { "name": "gv-rv-v1.0.38-linux-arm64.AppImage", "browser_download_url": "https://example.test/linux-arm64.AppImage", "size": 70 }
              ]
            }
            """;

        var parsed = GitHubUpdateService.ParseLatestReleaseJson(json, target);

        Assert.NotNull(parsed?.InstallerAsset);
        Assert.Equal(expectedName, parsed!.InstallerAsset!.Name);
    }

    [Fact]
    public void ParseInstallerAssetFromExpandedAssetsHtml_SelectsPlatformAssets()
    {
        const string html = """
            <a href="/andysu/gv-rv/releases/download/v1.0.38/gv-rv-v1.0.38-osx-x64.dmg">macOS x64</a>
            <a href="/andysu/gv-rv/releases/download/v1.0.38/gv-rv-v1.0.38-linux-x64.AppImage">Linux x64</a>
            """;

        var macAsset = GitHubUpdateService.ParseInstallerAssetFromExpandedAssetsHtml(html, target: ReleasePlatformTarget.MacOsX64);
        var linuxAsset = GitHubUpdateService.ParseInstallerAssetFromExpandedAssetsHtml(html, target: ReleasePlatformTarget.LinuxX64);

        Assert.Equal("gv-rv-v1.0.38-osx-x64.dmg", macAsset?.Name);
        Assert.Equal("gv-rv-v1.0.38-linux-x64.AppImage", linuxAsset?.Name);
    }

    private const string AllPackagesHtml = """
        <a href="/andysu/gv-rv/releases/download/v1.0.40/gv-rv-setup-v1.0.40-win-x86.exe">setup</a>
        <a href="/andysu/gv-rv/releases/download/v1.0.40/gv-rv-update-v1.0.40-win-x86.exe">update</a>
        <a href="/andysu/gv-rv/releases/download/v1.0.40/gv-rv-v1.0.40-osx-x64.dmg">rv mac x64</a>
        <a href="/andysu/gv-rv/releases/download/v1.0.40/gv-live-v1.0.40-osx-x64.dmg">live mac x64</a>
        <a href="/andysu/gv-rv/releases/download/v1.0.40/gv-rv-v1.0.40-osx-arm64.dmg">rv mac arm64</a>
        <a href="/andysu/gv-rv/releases/download/v1.0.40/gv-live-v1.0.40-osx-arm64.dmg">live mac arm64</a>
        <a href="/andysu/gv-rv/releases/download/v1.0.40/gv-rv-v1.0.40-linux-x64.AppImage">rv linux</a>
        <a href="/andysu/gv-rv/releases/download/v1.0.40/gv-live-v1.0.40-linux-x64.AppImage">live linux</a>
        """;

    [Theory]
    [InlineData(ReleasePlatformTarget.WindowsX86, UpdateAppKind.Archive, "gv-rv-update-v1.0.40-win-x86.exe")]
    [InlineData(ReleasePlatformTarget.WindowsX86, UpdateAppKind.Live, "gv-rv-update-v1.0.40-win-x86.exe")]
    [InlineData(ReleasePlatformTarget.MacOsX64, UpdateAppKind.Archive, "gv-rv-v1.0.40-osx-x64.dmg")]
    [InlineData(ReleasePlatformTarget.MacOsX64, UpdateAppKind.Live, "gv-live-v1.0.40-osx-x64.dmg")]
    [InlineData(ReleasePlatformTarget.MacOsArm64, UpdateAppKind.Archive, "gv-rv-v1.0.40-osx-arm64.dmg")]
    [InlineData(ReleasePlatformTarget.MacOsArm64, UpdateAppKind.Live, "gv-live-v1.0.40-osx-arm64.dmg")]
    [InlineData(ReleasePlatformTarget.LinuxX64, UpdateAppKind.Archive, "gv-rv-v1.0.40-linux-x64.AppImage")]
    [InlineData(ReleasePlatformTarget.LinuxX64, UpdateAppKind.Live, "gv-live-v1.0.40-linux-x64.AppImage")]
    public async Task CheckForUpdatesAsync_SelectsPackageOfApplicationAndPlatform(
        ReleasePlatformTarget target,
        UpdateAppKind app,
        string expectedName)
    {
        using var client = ReleaseClient("v1.0.40", AllPackagesHtml);
        using var service = new GitHubUpdateService(client, target: target, app: app, windowsPrerequisites: NoMissing);

        var result = await service.CheckForUpdatesAsync(new Version(1, 0, 39, 0));

        Assert.True(result.IsUpdateAvailable);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(expectedName, result.LatestRelease?.InstallerAsset?.Name);
        Assert.Equal(
            $"https://github.com/andysu/gv-rv/releases/download/v1.0.40/{expectedName}",
            result.LatestRelease?.InstallerAsset?.DownloadUrl);
    }

    [Theory]
    [InlineData(ReleasePlatformTarget.MacOsX64, UpdateAppKind.Archive)]
    [InlineData(ReleasePlatformTarget.MacOsArm64, UpdateAppKind.Live)]
    [InlineData(ReleasePlatformTarget.LinuxX64, UpdateAppKind.Live)]
    [InlineData(ReleasePlatformTarget.LinuxArm64, UpdateAppKind.Archive)]
    public async Task CheckForUpdatesAsync_NoPackageForPlatformMeansNoUpdate(ReleasePlatformTarget target, UpdateAppKind app)
    {
        // Windows packages only, as right after build.ps1 created the release.
        const string windowsOnlyHtml = """
            <a href="/andysu/gv-rv/releases/download/v1.0.40/gv-rv-setup-v1.0.40-win-x86.exe">setup</a>
            <a href="/andysu/gv-rv/releases/download/v1.0.40/gv-rv-update-v1.0.40-win-x86.exe">update</a>
            """;
        using var client = ReleaseClient("v1.0.40", windowsOnlyHtml);
        using var service = new GitHubUpdateService(client, target: target, app: app, windowsPrerequisites: NoMissing);

        var result = await service.CheckForUpdatesAsync(new Version(1, 0, 39, 0));

        Assert.False(result.IsUpdateAvailable);
        Assert.True(result.IsPackagePending);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(new Version(1, 0, 40, 0), result.LatestRelease?.Version);
        Assert.Null(result.LatestRelease?.InstallerAsset);

        var current = await service.CheckForUpdatesAsync(new Version(1, 0, 40, 0));
        Assert.False(current.IsPackagePending);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_ReportsErrorWhenPackageListFails()
    {
        using var client = new HttpClient(new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri("https://github.com/andysu/gv-rv/releases/tag/v1.0.40");
                return resp;
            }

            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { ReasonPhrase = "Unavailable" };
        }));
        using var service = new GitHubUpdateService(client, target: ReleasePlatformTarget.LinuxX64, windowsPrerequisites: NoMissing);

        var result = await service.CheckForUpdatesAsync(new Version(1, 0, 39, 0));

        Assert.False(result.IsUpdateAvailable);
        Assert.Contains("503", result.ErrorMessage);
    }

    [Theory]
    [InlineData("gv-rv-v1.0.40-linux-x64.AppImage", UpdateAppKind.Archive, true)]
    [InlineData("gv-live-v1.0.40-linux-x64.AppImage", UpdateAppKind.Archive, false)]
    [InlineData("gv-rv-v1.0.40-linux-arm64.AppImage", UpdateAppKind.Archive, false)]
    [InlineData("gv-rv-v1.0.40-osx-x64.dmg", UpdateAppKind.Archive, false)]
    [InlineData("gv-rv-update-v1.0.40-win-x86.exe", UpdateAppKind.Archive, false)]
    [InlineData("gv-live-v1.0.40-linux-x64.AppImage", UpdateAppKind.Live, true)]
    [InlineData("gv-rv-v-linux-x64.AppImage", UpdateAppKind.Archive, false)]
    public void IsPlatformAsset_LinuxX64MatchesOnlyOwnPackage(string name, UpdateAppKind app, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsPlatformAsset(name, ReleasePlatformTarget.LinuxX64, out _, app));
    }

    // Tests must not depend on the .NET runtime and codecs of the machine they run on.
    private static readonly Func<WindowsUpdatePrerequisites> NoMissing = () => WindowsUpdatePrerequisites.None;

    [Theory]
    [InlineData(WindowsUpdatePrerequisites.None, "gv-rv-update-v1.0.40-win-x86.exe")]
    [InlineData(WindowsUpdatePrerequisites.DotNetRuntime, "gv-rv-setup-v1.0.40-win-x86.exe")]
    [InlineData(WindowsUpdatePrerequisites.GeoCodec, "gv-rv-setup-v1.0.40-win-x86.exe")]
    [InlineData(WindowsUpdatePrerequisites.DotNetRuntime | WindowsUpdatePrerequisites.GeoCodec, "gv-rv-setup-v1.0.40-win-x86.exe")]
    public async Task CheckForUpdatesAsync_WindowsTakesFullInstallerWhenPrerequisiteMissing(
        WindowsUpdatePrerequisites missing,
        string expectedName)
    {
        using var client = ReleaseClient("v1.0.40", AllPackagesHtml);
        using var service = new GitHubUpdateService(
            client, target: ReleasePlatformTarget.WindowsX86, app: UpdateAppKind.Live, windowsPrerequisites: () => missing);

        var result = await service.CheckForUpdatesAsync(new Version(1, 0, 39, 0));

        Assert.True(result.IsUpdateAvailable);
        Assert.Equal(expectedName, result.LatestRelease?.InstallerAsset?.Name);
        Assert.Equal(missing, result.LatestRelease?.MissingPrerequisites);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_FallsBackToLiteUpdateWhenFullInstallerAbsent()
    {
        const string liteOnlyHtml = """
            <a href="/andysu/gv-rv/releases/download/v1.0.40/gv-rv-update-v1.0.40-win-x86.exe">update</a>
            """;
        using var client = ReleaseClient("v1.0.40", liteOnlyHtml);
        using var service = new GitHubUpdateService(
            client, target: ReleasePlatformTarget.WindowsX86, windowsPrerequisites: () => WindowsUpdatePrerequisites.GeoCodec);

        var result = await service.CheckForUpdatesAsync(new Version(1, 0, 39, 0));

        Assert.Equal("gv-rv-update-v1.0.40-win-x86.exe", result.LatestRelease?.InstallerAsset?.Name);
        Assert.Equal(WindowsUpdatePrerequisites.None, result.LatestRelease?.MissingPrerequisites);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_OtherPlatformsIgnoreWindowsPrerequisites()
    {
        using var client = ReleaseClient("v1.0.40", AllPackagesHtml);
        var asked = false;
        using var service = new GitHubUpdateService(
            client, target: ReleasePlatformTarget.LinuxX64, windowsPrerequisites: () => { asked = true; return WindowsUpdatePrerequisites.DotNetRuntime; });

        var result = await service.CheckForUpdatesAsync(new Version(1, 0, 39, 0));

        Assert.False(asked);
        Assert.Equal("gv-rv-v1.0.40-linux-x64.AppImage", result.LatestRelease?.InstallerAsset?.Name);
        Assert.Equal(WindowsUpdatePrerequisites.None, result.LatestRelease?.MissingPrerequisites);
    }

    [Theory]
    [InlineData("gv-rv-update-v1.0.40-win-x86.exe", false, true)]
    [InlineData("gv-rv-setup-v1.0.40-win-x86.exe", false, false)]
    [InlineData("gv-rv-update-v1.0.40-win-x86.exe", true, false)]
    [InlineData("gv-rv-setup-v1.0.40-win-x86.exe", true, true)]
    public void IsPlatformAsset_WindowsPreferenceFollowsPrerequisites(string name, bool preferFull, bool expectedPreferred)
    {
        Assert.True(GitHubUpdateService.IsPlatformAsset(
            name, ReleasePlatformTarget.WindowsX86, out var preferred, preferFullWindowsInstaller: preferFull));
        Assert.Equal(expectedPreferred, preferred);
    }

    [Fact]
    public void HasDesktopRuntime10_NeedsTenPointFolder()
    {
        var shared = Path.Combine(_tempDir, "shared", "Microsoft.WindowsDesktop.App");
        Assert.False(WindowsPrerequisiteProbe.HasDesktopRuntime10(shared));

        Directory.CreateDirectory(Path.Combine(shared, "9.0.11"));
        Assert.False(WindowsPrerequisiteProbe.HasDesktopRuntime10(shared));

        Directory.CreateDirectory(Path.Combine(shared, "10.0.1"));
        Assert.True(WindowsPrerequisiteProbe.HasDesktopRuntime10(shared));
    }

    private static HttpClient ReleaseClient(string tag, string assetsHtml) =>
        new(new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri($"https://github.com/andysu/gv-rv/releases/tag/{tag}");
                return resp;
            }

            if (req.RequestUri.AbsolutePath.EndsWith($"/releases/expanded_assets/{tag}", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(assetsHtml, Encoding.UTF8, "text/html")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
