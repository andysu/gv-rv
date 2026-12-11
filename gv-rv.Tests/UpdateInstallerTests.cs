using System.Diagnostics;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public sealed class UpdateInstallerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"gv-rv-installer-{Guid.NewGuid():N}");

    public UpdateInstallerTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void Plan_WindowsRunsInstaller()
    {
        var plan = UpdateInstaller.Plan(ReleasePlatformTarget.WindowsX86, @"C:\Program Files (x86)\gv-rv\", null, _ => false);

        Assert.Equal(UpdateInstallMode.RunInstaller, plan.Mode);
        Assert.True(plan.NeedsDownload);
        Assert.True(plan.ClosesApplication);
    }

    [Theory]
    [InlineData(ReleasePlatformTarget.MacOsX64)]
    [InlineData(ReleasePlatformTarget.MacOsArm64)]
    public void Plan_MacReplacesWritableBundleOtherwiseOpensPackage(ReleasePlatformTarget target)
    {
        const string baseDir = "/Applications/gv-live.app/Contents/MacOS/";

        var writable = UpdateInstaller.Plan(target, baseDir, null, _ => true);
        Assert.Equal(UpdateInstallMode.ReplaceAppBundle, writable.Mode);
        Assert.Equal("/Applications/gv-live.app", writable.TargetPath);
        Assert.True(writable.ClosesApplication);

        var readOnlyParent = UpdateInstaller.Plan(target, baseDir, null, dir => dir != "/Applications");
        Assert.Equal(UpdateInstallMode.OpenPackage, readOnlyParent.Mode);
        Assert.True(readOnlyParent.NeedsDownload);
        Assert.False(readOnlyParent.ClosesApplication);

        var notInBundle = UpdateInstaller.Plan(target, "/Users/me/src/gv-rv/bin/Debug/net10.0/", null, _ => true);
        Assert.Equal(UpdateInstallMode.OpenPackage, notInBundle.Mode);
    }

    [Fact]
    public void Plan_LinuxReplacesAppImageOnlyWhenStartedFromWritableAppImage()
    {
        const string appImage = "/home/me/Applications/gv-rv-v1.0.38-linux-x64.AppImage";

        var replace = UpdateInstaller.Plan(ReleasePlatformTarget.LinuxX64, "/tmp/.mount_gv-rvAbc/usr/bin/", appImage, _ => true);
        Assert.Equal(UpdateInstallMode.ReplaceAppImage, replace.Mode);
        Assert.Equal(appImage, replace.TargetPath);
        Assert.True(replace.ClosesApplication);

        var readOnly = UpdateInstaller.Plan(ReleasePlatformTarget.LinuxX64, "/tmp/.mount_gv-rvAbc/usr/bin/", appImage, _ => false);
        Assert.Equal(UpdateInstallMode.OpenReleasePage, readOnly.Mode);

        var notAppImage = UpdateInstaller.Plan(ReleasePlatformTarget.LinuxX64, "/opt/gv-rv/", null, _ => true);
        Assert.Equal(UpdateInstallMode.OpenReleasePage, notAppImage.Mode);
        Assert.False(notAppImage.NeedsDownload);
        Assert.False(notAppImage.ClosesApplication);

        var relative = UpdateInstaller.Plan(ReleasePlatformTarget.LinuxArm64, "/opt/gv-rv/", "gv-rv.AppImage", _ => true);
        Assert.Equal(UpdateInstallMode.OpenReleasePage, relative.Mode);
    }

    [Theory]
    [InlineData("/Applications/gv-rv.app/Contents/MacOS/", "/Applications/gv-rv.app")]
    [InlineData("/Users/me/Apps/GV Archive.app/Contents/MacOS", "/Users/me/Apps/GV Archive.app")]
    [InlineData("/usr/lib/gv-rv/", null)]
    [InlineData("/Users/me/Projects/tools.app/gv-rv/gv-rv.Avalonia/bin/Debug/net10.0/", null)]
    [InlineData("/Applications/gv-rv.app/Contents/Resources/", null)]
    [InlineData("/Contents/MacOS", null)]
    [InlineData("", null)]
    public void FindAppBundle_WalksUpToDotApp(string baseDir, string? expected)
    {
        var found = UpdateInstaller.FindAppBundle(baseDir);
        Assert.Equal(expected, found);
    }

    [Fact]
    public void ShellQuote_KeepsApostrophesAndSpaces()
    {
        Assert.Equal("'plain'", UpdateInstaller.ShellQuote("plain"));
        Assert.Equal("'it'\"'\"'s dir'", UpdateInstaller.ShellQuote("it's dir"));
    }

    [Fact]
    public void BuildMacReplaceScript_WaitsReplacesWithRollbackAndRestarts()
    {
        var script = UpdateInstaller.BuildMacReplaceScript(
            4242,
            "/tmp/gv-rv-updates/gv-live-v1.0.40-osx-arm64.dmg",
            "/Applications/gv-live.app/",
            "/tmp/gv-rv-updates/update.log");

        Assert.StartsWith("#!/bin/sh\n", script);
        Assert.Contains("pid=4242\n", script);
        Assert.Contains("dmg='/tmp/gv-rv-updates/gv-live-v1.0.40-osx-arm64.dmg'", script);
        Assert.Contains("app='/Applications/gv-live.app'\n", script);
        Assert.Contains("while kill -0 \"$pid\"", script);
        Assert.Contains("hdiutil attach -nobrowse -readonly", script);
        Assert.Contains("ditto \"$src\" \"$app.new\"", script);
        Assert.Contains("mv \"$app.old\" \"$app\"", script);
        Assert.Contains("open \"$app\"", script);
        Assert.True(
            script.IndexOf("while kill -0", StringComparison.Ordinal) < script.IndexOf("hdiutil attach", StringComparison.Ordinal),
            "The bundle must be replaced only after the application exits.");
        Assert.DoesNotContain("\r", script);
    }

    [Fact]
    public void BuildLinuxReplaceScript_WaitsReplacesAndRestarts()
    {
        var script = UpdateInstaller.BuildLinuxReplaceScript(
            77,
            "/tmp/gv-rv-updates/gv-rv-v1.0.40-linux-x64.AppImage",
            "/home/me/Apps/gv-rv.AppImage",
            "/tmp/gv-rv-updates/update.log");

        Assert.StartsWith("#!/bin/sh\n", script);
        Assert.Contains("pid=77\n", script);
        Assert.Contains("target='/home/me/Apps/gv-rv.AppImage'", script);
        Assert.Contains("mv -f \"$target.new\" \"$target\"", script);
        Assert.Contains("nohup \"$target\"", script);
        Assert.DoesNotContain("\r", script);
    }

    [Fact]
    public async Task LinuxReplaceScript_ReplacesFileAndStartsNewVersion()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        if (!File.Exists("/bin/sh"))
        {
            return;
        }

        // A directory with an apostrophe and a space checks the quoting of every path.
        var appDir = Path.Combine(_tempDir, "it's apps");
        var workDir = Path.Combine(_tempDir, "updates");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(workDir);

        var target = Path.Combine(appDir, "gv-rv.AppImage");
        var marker = Path.Combine(_tempDir, "started.txt");
        await File.WriteAllTextAsync(target, "#!/bin/sh\necho old > \"$1\"\n");
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var downloaded = Path.Combine(workDir, "gv-rv-v1.0.40-linux-x64.AppImage");
        await File.WriteAllTextAsync(downloaded, $"#!/bin/sh\necho new > {UpdateInstaller.ShellQuote(marker)}\n");

        // A process that has already exited stands in for the closed application.
        using var finished = Process.Start("/bin/sh", ["-c", "exit 0"]);
        await finished.WaitForExitAsync();

        var script = UpdateInstaller.BuildLinuxReplaceScript(
            finished.Id,
            downloaded,
            target,
            Path.Combine(workDir, "update.log"));
        var scriptPath = Path.Combine(workDir, "update.sh");
        await File.WriteAllTextAsync(scriptPath, script);

        using var run = Process.Start("/bin/sh", [scriptPath]);
        await run.WaitForExitAsync();
        Assert.Equal(0, run.ExitCode);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!File.Exists(marker) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.Equal("new", (await File.ReadAllTextAsync(marker)).Trim());
        Assert.Contains("echo new", await File.ReadAllTextAsync(target));
        Assert.False(File.Exists(target + ".new"));
        Assert.False(File.Exists(downloaded));
        Assert.True(File.GetUnixFileMode(target).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public void DefaultDownloadDirectory_IsPerUserOnLinux()
    {
        var directory = GitHubUpdateService.DefaultDownloadDirectory();
        Assert.EndsWith("updates", directory);
        if (OperatingSystem.IsLinux())
        {
            Assert.False(directory.StartsWith("/tmp/", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void CanWriteDirectory_TrueForTempFalseForMissing()
    {
        Assert.True(UpdateInstaller.CanWriteDirectory(_tempDir));
        Assert.False(UpdateInstaller.CanWriteDirectory(Path.Combine(_tempDir, "missing", "dir")));
        Assert.Empty(Directory.GetFiles(_tempDir));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
