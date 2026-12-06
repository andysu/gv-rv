using System.Net;
using System.Text;
using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class RemoteHttpArchiveClientTests
{
    [Fact]
    public async Task RemoteViewLogArchiveSource_LoadsCamerasAndPaginatedSegments()
    {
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
                if (body.Contains("camera_list=0", StringComparison.Ordinal))
                {
                    if (body.Contains("cur_page=1", StringComparison.Ordinal))
                    {
                        return OkHtml("""
                            <script>
                            var rpb_list_data = '{"success":true, "total_count":2, "cur_page":1, "list":[{"camera_index":0, "start_time":"20261206000139934", "filename":"20261206000139001", "end_time":"20261206000155655"}]}';
                            </script>
                            """);
                    }

                    return OkHtml("""
                        <script>
                        var rpb_list_data = '{"success":true, "total_count":2, "cur_page":2, "list":[{"camera_index":0, "start_time":"20261206002758443", "filename":"20261206002758001", "end_time":"20261206002814043"}]}';
                        </script>
                        """);
                }

                return OkHtml("""
                    <script>
                    var rpb_list_data = '{"success":true, "total_count":1, "cur_page":1, "list":[{"camera_index":1, "start_time":"20261206062102915", "filename":"20261206062102002", "end_time":"20261206062139676"}]}';
                    </script>
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        using var remoteClient = new RemoteHttpArchiveClient(http);
        var options = new RemoteViewLogConnectionOptions("192.0.2.10", 5552, "test-user", "pass");
        var source = new RemoteViewLogArchiveSource(
            options,
            httpPort: 80,
            rangeStart: new DateTime(2026, 12, 6, 0, 0, 0),
            rangeEnd: new DateTime(2026, 12, 6, 23, 59, 59),
            httpClient: remoteClient);

        var index = await source.LoadIndexAsync();

        Assert.Equal(ArchiveSourceKind.RemoteViewLogServer, source.Kind);
        Assert.Equal(3, index.Segments.Count);
        Assert.Equal(1, index.Segments[0].CameraId);
        Assert.Equal("20261206000139001", index.Segments[0].RemoteRecordId);
        Assert.True(index.Segments[0].IsRemote);
        Assert.Equal(2, index.Segments[2].CameraId);
    }

    private static HttpResponseMessage OkHtml(string html) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html")
        };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
