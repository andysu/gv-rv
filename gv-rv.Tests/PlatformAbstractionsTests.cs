using System.Text;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Media.FFmpeg;
using Xunit;

namespace GvRv.Tests;

public sealed class PlatformAbstractionsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"gv-rv-platform-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsDirectory_PerPlatform()
    {
        Assert.Equal("/opt/gv-rv", AppPaths.GetSettingsDirectory(true, false, "/opt/gv-rv", "/x", "/home/u"));
        // Path.Combine as in AppPaths: on Windows the simulated macOS/Linux paths are joined with '\'.
        Assert.Equal(Path.Combine("/home/u", "Library", "Application Support", "gv-rv"), AppPaths.GetSettingsDirectory(false, true, "/app", null, "/home/u"));
        Assert.Equal(Path.Combine("/cfg", "gv-rv"), AppPaths.GetSettingsDirectory(false, false, "/app", "/cfg", "/home/u"));
        Assert.Equal(Path.Combine("/home/u", ".config", "gv-rv"), AppPaths.GetSettingsDirectory(false, false, "/app", null, "/home/u"));
        Assert.Equal(Path.Combine("/home/u", ".config", "gv-rv"), AppPaths.GetSettingsDirectory(false, false, "/app", "relative", "/home/u"));
    }

    [Fact]
    public void UnixSecretStore_UsesKeyringWhenItWorks()
    {
        var runner = new FakeKeyring();
        var store = Unix(runner);

        var stored = store.Protect("gv-rv.remote-password", "пароль 1");

        Assert.Equal("keyring:gv-rv.remote-password", stored);
        Assert.DoesNotContain("пароль", stored);
        Assert.Equal("пароль 1", store.Unprotect("gv-rv.remote-password", stored));
        Assert.False(File.Exists(Path.Combine(_tempDir, "secrets.json")));
        Assert.All(runner.Calls, call => Assert.DoesNotContain("пароль", call.Split(" | ")[0]));
    }

    [Fact]
    public void UnixSecretStore_FallsBackToPrivateFile()
    {
        var store = Unix(new FakeKeyring { Fails = true });

        var stored = store.Protect("gv-live.remote-password", "secret");

        Assert.Equal("file:gv-live.remote-password", stored);
        Assert.Equal("secret", store.Unprotect("gv-live.remote-password", stored));
        var file = Path.Combine(_tempDir, "secrets.json");
        Assert.True(File.Exists(file));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }

        Assert.Equal(string.Empty, store.Protect("gv-live.remote-password", null));
        Assert.Equal(string.Empty, store.Unprotect("gv-live.remote-password", stored));
    }

    [Fact]
    public void UnixSecretStore_ReadsLegacyBase64AndRejectsDpapi()
    {
        var store = Unix(new FakeKeyring());
        // Legacy Base64 came from older non-Windows builds; on Windows SecretProtector reads only DPAPI values.
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal("old", store.Unprotect("k", Convert.ToBase64String(Encoding.UTF8.GetBytes("old"))));
        }

        Assert.Equal(string.Empty, store.Unprotect("k", "dpapi:AAAA"));
        Assert.Equal(string.Empty, store.Unprotect("k", "keyring:k"));
    }

    [Fact]
    public void MacKeychain_SendsSecretAsHexThroughStandardInput()
    {
        var runner = new FakeKeyring();
        var keychain = new KeyringSecretStore(KeyringKind.MacKeychain, runner);

        Assert.True(keychain.TryStore("gv-rv.remote-password", "p@ss \"x\""));
        Assert.True(keychain.TryLookup("gv-rv.remote-password", out var secret));

        Assert.Equal("p@ss \"x\"", secret);
        Assert.Contains(runner.Calls, call => call.StartsWith("security -i | add-generic-password -U -s gv-rv -a gv-rv.remote-password -w ", StringComparison.Ordinal));
    }

    /// <summary>
    /// Real Secret Service (stores and clears a test entry in the user's keyring), only with <c>GVRV_TEST_KEYRING=1</c>.
    /// </summary>
    [Fact]
    public void SecretService_RealKeyring_RoundTrip()
    {
        if (Environment.GetEnvironmentVariable("GVRV_TEST_KEYRING") != "1" || !OperatingSystem.IsLinux())
        {
            return;
        }

        var keyring = new KeyringSecretStore(KeyringKind.SecretService, new ProcessCommandRunner());
        const string key = "gv-rv.test-entry";
        Assert.True(keyring.TryStore(key, "тест"));
        Assert.True(keyring.TryLookup(key, out var secret));
        Assert.Equal("тест", secret);
        keyring.Delete(key);
        Assert.False(keyring.TryLookup(key, out _));
    }

    /// <summary>Motion analysis of the sample file through FFmpeg (<c>GVRV_SAMPLE_AVI</c>); passes without file or FFmpeg.</summary>
    [Fact]
    public async Task MotionAnalyzer_DecodesSampleKeyframesWithFfmpeg()
    {
        var path = GeoVisionFrameNormalizerTests.SamplePath("GVRV_SAMPLE_AVI");
        if (path is null || !FfmpegLibraries.TryInitialize(out _))
        {
            return;
        }

        AviMotionAnalyzer.AviKeyframePlan? plan;
        using (var stream = File.OpenRead(path))
        {
            plan = AviMotionAnalyzer.ReadKeyframePlan(stream, stream.Length);
        }

        Assert.NotNull(plan);
        var analyzer = new AviMotionAnalyzer(
            cacheDirectory: Path.Combine(_tempDir, "cache"),
            sessionFactory: AviMotionAnalyzer.DecoderSessionFactory(header => FfmpegFrameDecoder.TryCreate(header, out _)));
        var start = new DateTime(2026, 12, 4, 12, 15, 16);
        var segment = new ArchiveSegment(1, start, start.AddSeconds(16), path, new FileInfo(path).Length);

        var result = await analyzer.AnalyzeSegmentAsync(segment, segment.EndTime);

        Assert.Equal(plan.Keyframes.Count, result.SampledFrames);
    }

    private UnixSecretStore Unix(FakeKeyring runner) =>
        new(new KeyringSecretStore(KeyringKind.SecretService, runner), new FileSecretStore(Path.Combine(_tempDir, "secrets.json")));

    /// <summary>In-memory keyring answering like <c>secret-tool</c> and <c>security</c>.</summary>
    private sealed class FakeKeyring : ICommandRunner
    {
        private readonly Dictionary<string, string> _secrets = [];

        public bool Fails { get; init; }

        public List<string> Calls { get; } = [];

        public CommandResult Run(string fileName, IReadOnlyList<string> arguments, string? standardInput)
        {
            Calls.Add($"{fileName} {string.Join(' ', arguments)} | {standardInput}");
            if (Fails)
            {
                return new CommandResult(1, string.Empty);
            }

            if (fileName == "secret-tool")
            {
                var account = arguments[^1];
                switch (arguments[0])
                {
                    case "store":
                        _secrets[account] = standardInput ?? string.Empty;
                        return new CommandResult(0, string.Empty);
                    case "lookup":
                        return _secrets.TryGetValue(account, out var value) ? new CommandResult(0, value) : new CommandResult(1, string.Empty);
                    default:
                        _secrets.Remove(account);
                        return new CommandResult(0, string.Empty);
                }
            }

            if (arguments[0] == "-i")
            {
                var parts = standardInput!.Trim().Split(' ');
                _secrets[parts[Array.IndexOf(parts, "-a") + 1]] = parts[Array.IndexOf(parts, "-w") + 1];
                return new CommandResult(0, string.Empty);
            }

            var key = arguments[Array.IndexOf(arguments.ToArray(), "-a") + 1];
            return _secrets.TryGetValue(key, out var hex) ? new CommandResult(0, hex + "\n") : new CommandResult(44, string.Empty);
        }
    }
}
