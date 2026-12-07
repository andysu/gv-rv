using System.Net;
using System.Text;
using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class RemoteLazyLoadingAndSecretTests
{
    [Fact]
    public void SecretProtector_RoundTripsAndHandlesInvalidInput()
    {
        var secret = "P@ssw0rd!_українська";
        var protectedValue = SecretProtector.Protect(secret);

        Assert.False(string.IsNullOrWhiteSpace(protectedValue));
        Assert.NotEqual(secret, protectedValue);
        Assert.Equal(secret, SecretProtector.Unprotect(protectedValue));
        Assert.Equal(string.Empty, SecretProtector.Protect(string.Empty));
        Assert.Equal(string.Empty, SecretProtector.Unprotect("dpapi:invalid-base64!!!"));
        Assert.Equal(string.Empty, SecretProtector.Unprotect(null));
    }

    [Fact]
    public void RemoteTimeoutProfile_ScalesTimeoutsByMeasuredRtt()
    {
        var lan = RemoteTimeoutProfile.FromRttMs(5);
        Assert.Equal(TimeSpan.FromSeconds(15), lan.HttpRequestTimeout);
        Assert.Equal(TimeSpan.FromSeconds(15), lan.WsFirstFrameTimeout);
        Assert.Equal(TimeSpan.FromSeconds(3), lan.WsInterFrameTimeout);

        var moderate = RemoteTimeoutProfile.FromRttMs(60);
        Assert.Equal(TimeSpan.FromSeconds(25), moderate.HttpRequestTimeout);
        Assert.Equal(TimeSpan.FromSeconds(25), moderate.WsFirstFrameTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), moderate.WsInterFrameTimeout);

        var slow = RemoteTimeoutProfile.FromRttMs(400);
        Assert.True(slow.HttpRequestTimeout >= TimeSpan.FromSeconds(45));
        Assert.True(slow.WsFirstFrameTimeout >= TimeSpan.FromSeconds(50));
        Assert.True(slow.WsInterFrameTimeout >= TimeSpan.FromSeconds(10));

        var unknown = RemoteTimeoutProfile.FromRttMs(null);
        Assert.Equal(TimeSpan.FromSeconds(35), unknown.HttpRequestTimeout);
        Assert.Equal(TimeSpan.FromSeconds(35), unknown.WsFirstFrameTimeout);
        Assert.Equal(TimeSpan.FromSeconds(8), unknown.WsInterFrameTimeout);
    }

    [Fact]
    public async Task RemoteViewLogArchiveSource_ReportsCamera1TodayFirstThenRestIncrementally()
    {
        var requests = new List<string>();
        var handler = new StubHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/webcam_login")
            {
                return OkHtml("""
                    <form name="form1">
                    <input type="hidden" id="IDKey" name="IDKey" value="11111111-2222-3333-4444-555555555555" />
                    </form>
                    """);
            }

            if (path == "/Webcam_ext.htm")
            {
                return OkHtml("""
                    <script>
                    function GetCameraList() {
                        var camList = [{"cam_name":"Camera 1", "cam_index":0},{"cam_name":"Camera 2", "cam_index":1}];
                        return camList;
                    }
                    </script>
                    """);
            }

            if (path == "/WebSocket/PlayBack.htm")
            {
                var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                requests.Add(body);
                var isCam0 = body.Contains("camera_list=0", StringComparison.Ordinal);
                var isDay06 = body.Contains("2026%2F12%2F06", StringComparison.Ordinal) || body.Contains("2026/12/06", StringComparison.Ordinal);

                if (isCam0 && isDay06)
                {
                    return OkHtml("""
                        <script>
                        var rpb_list_data = '{"success":true, "total_count":1, "cur_page":1, "list":[{"camera_index":0, "start_time":"20261206010000000", "filename":"20261206010000001", "end_time":"20261206010015000"}]}';
                        </script>
                        """);
                }

                if (isCam0 && !isDay06)
                {
                    return OkHtml("""
                        <script>
                        var rpb_list_data = '{"success":true, "total_count":1, "cur_page":1, "list":[{"camera_index":0, "start_time":"20261205010000000", "filename":"20261205010000001", "end_time":"20261205010015000"}]}';
                        </script>
                        """);
                }

                if (!isCam0 && isDay06)
                {
                    return OkHtml("""
                        <script>
                        var rpb_list_data = '{"success":true, "total_count":1, "cur_page":1, "list":[{"camera_index":1, "start_time":"20261206020000000", "filename":"20261206020000001", "end_time":"20261206020015000"}]}';
                        </script>
                        """);
                }

                return OkHtml("""
                    <script>
                    var rpb_list_data = '{"success":true, "total_count":0, "cur_page":1, "list":[]}';
                    </script>
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new RemoteHttpArchiveClient(new HttpClient(handler));
        var source = new RemoteViewLogArchiveSource(
            new RemoteViewLogConnectionOptions("192.0.2.10", 5552, "u", "p"),
            httpPort: 80,
            rangeStart: new DateTime(2026, 12, 5, 0, 0, 0),
            rangeEnd: new DateTime(2026, 12, 6, 23, 59, 59),
            httpClient: httpClient);

        var batches = new List<ArchiveIndexResult>();
        var progress = new SyncProgress<ArchiveIndexResult>(batches.Add);

        var finalResult = await source.LoadIndexAsync(progress);

        Assert.Equal(3, batches.Count);
        Assert.Single(batches[0].Segments);
        Assert.Equal(1, batches[0].Segments[0].CameraId);
        Assert.Equal(new DateOnly(2026, 12, 6), DateOnly.FromDateTime(batches[0].Segments[0].StartTime));

        Assert.Equal(2, batches[1].Segments.Count);
        Assert.Equal(3, batches[2].Segments.Count);
        Assert.Equal(3, finalResult.Segments.Count);

        var controller = new ArchiveSessionController();
        controller.LoadIndex(batches[0]);
        Assert.Equal(1, controller.PrimaryCameraId);
        Assert.Equal(new DateOnly(2026, 12, 6), controller.SelectedDate);

        controller.UpdateIndexPreservingSelection(batches[2]);
        Assert.Equal(1, controller.PrimaryCameraId);
        Assert.Equal(new DateOnly(2026, 12, 6), controller.SelectedDate);
        Assert.Equal(new[] { 1, 2 }, controller.AvailableCameras);
    }

    [Fact]
    public void AppSettingsStore_PersistsRemote5552CredentialsAndSettings()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"gv-rv-settings-{Guid.NewGuid():N}.json");
        try
        {
            var store = new AppSettingsStore(tempFile);
            var protectedPwd = SecretProtector.Protect("my-secret-pass");
            var saved = store.TrySave(new AppSettings(
                Language: "uk",
                RemoteHost: " 192.0.2.10 ",
                RemoteViewLogPort: 5552,
                RemoteDaysToLoad: 5,
                RemoteUsername: " operator1 ",
                RemoteEncryptedPassword: protectedPwd));

            Assert.True(saved);

            var loaded = store.Load();
            Assert.Equal("192.0.2.10", loaded.RemoteHost);
            Assert.Equal(5552, loaded.RemoteViewLogPort);
            Assert.Equal(5, loaded.RemoteDaysToLoad);
            Assert.Equal("operator1", loaded.RemoteUsername);
            Assert.Equal(protectedPwd, loaded.RemoteEncryptedPassword);
            Assert.Equal("my-secret-pass", SecretProtector.Unprotect(loaded.RemoteEncryptedPassword));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    private static HttpResponseMessage OkHtml(string html) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html")
        };

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
