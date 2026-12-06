using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvRv.Probe;

internal static class GeoWsStreamClient
{
    public static async Task RunPlaybackProbeAsync(string host, int port, int camOneBased, DateTime startLocal, int durationSec)
    {
        var endLocal = startLocal.AddSeconds(durationSec);
        var options = new RemoteViewLogConnectionOptions(host, 5552, "test-user", "test-password");
        var source = new RemoteViewLogArchiveSource(options, httpPort: port);
        var segment = new ArchiveSegment(
            CameraId: camOneBased,
            StartTime: startLocal,
            EndTime: endLocal,
            FilePath: $"{startLocal:yyyyMMddHHmmss}{camOneBased:D3}",
            FileSizeBytes: 0,
            IsRemote: true,
            RemoteRecordId: $"{startLocal:yyyyMMddHHmmss}{camOneBased:D3}");

        var aviPath = await source.MaterializeSegmentAsync(segment);
        var fi = new FileInfo(aviPath);
        var isValid = AviHeaderValidator.IsValidAviFile(aviPath);
        var insp = AviRepairService.InspectAvi(aviPath);

        Console.WriteLine($"Materialized AVI: {aviPath}");
        Console.WriteLine($"  Size     : {fi.Length} bytes");
        Console.WriteLine($"  IsValid  : {isValid}");
        Console.WriteLine($"  Healthy  : {insp.IsHealthy}");
        Console.WriteLine($"  Duration : {insp.Duration}");
    }
}
