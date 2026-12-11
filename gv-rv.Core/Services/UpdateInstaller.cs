using System.Diagnostics;
using System.Text;

namespace GvRv.Core.Services;

/// <summary>How a downloaded update is installed on the current platform.</summary>
public enum UpdateInstallMode
{
    /// <summary>Windows: start the downloaded installer and close the application.</summary>
    RunInstaller,

    /// <summary>macOS: after the application closes, replace its <c>.app</c> with the one from the <c>.dmg</c> and start it.</summary>
    ReplaceAppBundle,

    /// <summary>macOS without write access to the <c>.app</c>: open the <c>.dmg</c> in Finder.</summary>
    OpenPackage,

    /// <summary>Linux AppImage: after the application closes, replace the AppImage file and start it.</summary>
    ReplaceAppImage,

    /// <summary>Linux not started from an AppImage: open the releases page, nothing is downloaded.</summary>
    OpenReleasePage
}

/// <summary>Chosen install method and the file or bundle it replaces.</summary>
public sealed record UpdateInstallPlan(UpdateInstallMode Mode, string? TargetPath)
{
    public bool NeedsDownload => Mode != UpdateInstallMode.OpenReleasePage;

    /// <summary>True when the application must close right after <see cref="UpdateInstaller.Start"/>.</summary>
    public bool ClosesApplication => Mode is UpdateInstallMode.RunInstaller
        or UpdateInstallMode.ReplaceAppBundle
        or UpdateInstallMode.ReplaceAppImage;
}

/// <summary>
/// Installs a downloaded update: Windows installer, macOS <c>.dmg</c> or Linux AppImage.
/// Checksums and signatures are not verified.
/// </summary>
public static class UpdateInstaller
{
    public const string AppImageEnvironmentVariable = "APPIMAGE";

    /// <summary>Plan for the running process.</summary>
    public static UpdateInstallPlan PlanForCurrentProcess(ReleasePlatformTarget target) =>
        Plan(
            target,
            AppContext.BaseDirectory,
            Environment.GetEnvironmentVariable(AppImageEnvironmentVariable),
            CanWriteDirectory);

    public static UpdateInstallPlan Plan(
        ReleasePlatformTarget target,
        string baseDirectory,
        string? appImagePath,
        Func<string, bool> canWriteDirectory)
    {
        ArgumentNullException.ThrowIfNull(canWriteDirectory);
        switch (target)
        {
            case ReleasePlatformTarget.WindowsX86:
                return new UpdateInstallPlan(UpdateInstallMode.RunInstaller, null);

            case ReleasePlatformTarget.MacOsX64:
            case ReleasePlatformTarget.MacOsArm64:
            {
                var bundle = FindAppBundle(baseDirectory);
                var parent = bundle is null ? null : ParentDirectory(bundle);
                return bundle is not null && parent is not null && canWriteDirectory(parent) && canWriteDirectory(bundle)
                    ? new UpdateInstallPlan(UpdateInstallMode.ReplaceAppBundle, bundle)
                    : new UpdateInstallPlan(UpdateInstallMode.OpenPackage, bundle);
            }

            default:
            {
                // The AppImage runtime sets an absolute POSIX path.
                if (string.IsNullOrWhiteSpace(appImagePath) || !appImagePath.StartsWith('/'))
                {
                    return new UpdateInstallPlan(UpdateInstallMode.OpenReleasePage, null);
                }

                var directory = ParentDirectory(appImagePath);
                return directory is not null && canWriteDirectory(directory)
                    ? new UpdateInstallPlan(UpdateInstallMode.ReplaceAppImage, appImagePath)
                    : new UpdateInstallPlan(UpdateInstallMode.OpenReleasePage, null);
            }
        }
    }

    /// <summary>
    /// The <c>.app</c> bundle the application runs from: <paramref name="baseDirectory"/> must be
    /// <c>&lt;name&gt;.app/Contents/MacOS</c>; otherwise null (for example a development build).
    /// </summary>
    /// <remarks>Works on the path text only, so the result does not depend on the OS the code runs on.</remarks>
    public static string? FindAppBundle(string? baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return null;
        }

        var macOs = baseDirectory.TrimEnd('/', '\\');
        if (!LastSegment(macOs).Equals("MacOS", StringComparison.Ordinal))
        {
            return null;
        }

        var contents = ParentDirectory(macOs);
        if (contents is null || !LastSegment(contents).Equals("Contents", StringComparison.Ordinal))
        {
            return null;
        }

        var bundle = ParentDirectory(contents);
        var name = bundle is null ? string.Empty : LastSegment(bundle);
        return name.Length > ".app".Length && name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
            ? bundle
            : null;
    }

    private static string LastSegment(string path) =>
        path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    private static string? ParentDirectory(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        var separator = trimmed.LastIndexOfAny(['/', '\\']);
        return separator switch
        {
            < 0 => null,
            0 => trimmed[..1],
            _ => trimmed[..separator]
        };
    }

    /// <summary>
    /// Starts the install step and returns true when the application must close now.
    /// <paramref name="packagePath"/> is the downloaded file; <paramref name="releasePageUrl"/> is used by <see cref="UpdateInstallMode.OpenReleasePage"/>.
    /// </summary>
    public static bool Start(UpdateInstallPlan plan, string? packagePath, string releasePageUrl)
    {
        ArgumentNullException.ThrowIfNull(plan);
        switch (plan.Mode)
        {
            case UpdateInstallMode.RunInstaller:
                Process.Start(new ProcessStartInfo(RequirePath(packagePath)) { UseShellExecute = true });
                return true;

            case UpdateInstallMode.OpenPackage:
                Process.Start("open", [RequirePath(packagePath)]);
                return false;

            case UpdateInstallMode.OpenReleasePage:
                OpenUrl(releasePageUrl);
                return false;

            case UpdateInstallMode.ReplaceAppBundle:
            case UpdateInstallMode.ReplaceAppImage:
            {
                var package = RequirePath(packagePath);
                var target = plan.TargetPath ?? throw new InvalidOperationException("Update target is not set.");
                var workDirectory = Path.GetDirectoryName(package) ?? Path.GetTempPath();
                var logPath = Path.Combine(workDirectory, "update.log");
                var pid = Environment.ProcessId;
                var script = plan.Mode == UpdateInstallMode.ReplaceAppBundle
                    ? BuildMacReplaceScript(pid, package, target, logPath)
                    : BuildLinuxReplaceScript(pid, package, target, logPath);
                var scriptPath = Path.Combine(workDirectory, "update.sh");
                File.WriteAllText(scriptPath, script, new UTF8Encoding(false));
                Process.Start("/bin/sh", [scriptPath]);
                return true;
            }

            default:
                return false;
        }
    }

    /// <summary>
    /// Shell script that waits for <paramref name="pid"/> to exit, copies the <c>.app</c> from the <c>.dmg</c>
    /// over <paramref name="appBundle"/>, keeps the old bundle if anything fails, and starts the application.
    /// </summary>
    public static string BuildMacReplaceScript(int pid, string dmgPath, string appBundle, string logPath)
    {
        var app = appBundle.TrimEnd('/');
        return LineFeeds($$"""
            #!/bin/sh
            pid={{pid}}
            dmg={{ShellQuote(dmgPath)}}
            app={{ShellQuote(app)}}
            exec >>{{ShellQuote(logPath)}} 2>&1
            echo "update: $(date)"
            while kill -0 "$pid" 2>/dev/null; do sleep 0.5; done
            mnt=$(mktemp -d "${TMPDIR:-/tmp}/gv-rv-update.XXXXXX") || exit 1
            if hdiutil attach -nobrowse -readonly -noautoopen -mountpoint "$mnt" "$dmg" >/dev/null; then
              src=""
              for a in "$mnt"/*.app; do
                if [ -d "$a" ]; then src="$a"; break; fi
              done
              rm -rf "$app.new"
              if [ -n "$src" ] && ditto "$src" "$app.new"; then
                rm -rf "$app.old"
                if mv "$app" "$app.old"; then
                  if mv "$app.new" "$app"; then
                    rm -rf "$app.old"
                    rm -f "$dmg"
                  else
                    mv "$app.old" "$app"
                  fi
                fi
              fi
              rm -rf "$app.new"
              hdiutil detach "$mnt" -quiet || hdiutil detach "$mnt" -force -quiet
            fi
            rmdir "$mnt" 2>/dev/null
            open "$app"

            """);
    }

    /// <summary>
    /// Shell script that waits for <paramref name="pid"/> to exit, replaces <paramref name="appImagePath"/>
    /// with the downloaded AppImage (copy next to it, then rename) and starts it.
    /// </summary>
    public static string BuildLinuxReplaceScript(int pid, string downloadedPath, string appImagePath, string logPath) =>
        LineFeeds($$"""
        #!/bin/sh
        pid={{pid}}
        new={{ShellQuote(downloadedPath)}}
        target={{ShellQuote(appImagePath)}}
        exec >>{{ShellQuote(logPath)}} 2>&1
        echo "update: $(date)"
        while kill -0 "$pid" 2>/dev/null; do sleep 0.5; done
        if cp -f "$new" "$target.new" && chmod 755 "$target.new" && mv -f "$target.new" "$target"; then
          rm -f "$new"
        else
          rm -f "$target.new"
        fi
        nohup "$target" >/dev/null 2>&1 &

        """);

    // The source file may be checked out with CRLF on Windows; sh needs LF.
    private static string LineFeeds(string script) => script.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>Quotes a value for POSIX sh as a single-quoted word.</summary>
    public static string ShellQuote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "'" + value.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
    }

    public static bool CanWriteDirectory(string directory)
    {
        try
        {
            var probe = Path.Combine(directory, $".gv-rv-write-test-{Guid.NewGuid():N}");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static void OpenUrl(string url)
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        else
        {
            Process.Start(OperatingSystem.IsMacOS() ? "open" : "xdg-open", [url]);
        }
    }

    private static string RequirePath(string? path) =>
        string.IsNullOrWhiteSpace(path)
            ? throw new InvalidOperationException("Downloaded update file is not set.")
            : path;
}
