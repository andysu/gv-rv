using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace GvRv.Media.FFmpeg;

/// <summary>
/// Finds the FFmpeg shared libraries once per process. Order: <c>GVRV_FFMPEG_PATH</c>, the <c>ffmpeg</c> folder next to
/// the program, then the usual system folders of Linux and macOS (on Windows only the first two).
/// </summary>
public static class FfmpegLibraries
{
    public const string PathVariable = "GVRV_FFMPEG_PATH";

    private static readonly object Gate = new();
    private static bool _attempted;
    private static string? _error;

    /// <summary>Folder the libraries were loaded from (empty for the system loader path), or null.</summary>
    public static string? LoadedFrom { get; private set; }

    /// <summary>Returns true when <c>libavcodec</c>, <c>libavutil</c> and <c>libswscale</c> are usable.</summary>
    public static bool TryInitialize(out string? error)
    {
        lock (Gate)
        {
            if (!_attempted)
            {
                _attempted = true;
                _error = Initialize();
            }

            error = _error;
            return _error is null;
        }
    }

    private static string? Initialize()
    {
        var folder = Candidates().FirstOrDefault(HasLibraries);
        if (folder is null)
        {
            return $"FFmpeg libraries ({LibraryFileName("avcodec")}) not found; set {PathVariable} to their folder.";
        }

        ffmpeg.RootPath = folder;
        try
        {
            var version = ffmpeg.av_version_info();
            // Frames before the first key frame of a live stream fail to decode by design; TryDecode reports it.
            ffmpeg.av_log_set_level(ffmpeg.AV_LOG_FATAL);
            _ = ffmpeg.swscale_version();
            LoadedFrom = folder;
            return version is null ? "FFmpeg did not report its version." : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or NotSupportedException or EntryPointNotFoundException)
        {
            return $"FFmpeg libraries in '{folder}' cannot be loaded: {ex.Message}";
        }
    }

    private static IEnumerable<string> Candidates()
    {
        var configured = Environment.GetEnvironmentVariable(PathVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            yield return configured;
        }

        yield return Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        if (OperatingSystem.IsMacOS())
        {
            yield return "/opt/homebrew/lib";
            yield return "/usr/local/lib";
        }
        else if (OperatingSystem.IsLinux())
        {
            yield return "/usr/lib64";
            yield return $"/usr/lib/{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant() switch
            {
                "arm64" => "aarch64",
                _ => "x86_64",
            }}-linux-gnu";
            yield return "/usr/lib";
            yield return "/usr/local/lib";
        }
    }

    private static bool HasLibraries(string folder) =>
        new[] { "avcodec", "avutil", "swscale" }.All(name => File.Exists(Path.Combine(folder, LibraryFileName(name))));

    private static string LibraryFileName(string name)
    {
        var version = ffmpeg.LibraryVersionMap[name];
        if (OperatingSystem.IsWindows())
        {
            return $"{name}-{version}.dll";
        }

        return OperatingSystem.IsMacOS() ? $"lib{name}.{version}.dylib" : $"lib{name}.so.{version}";
    }
}
