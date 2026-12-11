using Microsoft.Win32;

namespace GvRv.Core.Services;

/// <summary>
/// Parts of a Windows installation that only the full installer (<c>gv-rv-setup-…</c>) provides.
/// The lite update (<c>gv-rv-update-…</c>) contains the programs only.
/// </summary>
[Flags]
public enum WindowsUpdatePrerequisites
{
    None = 0,
    /// <summary>x86 .NET 10 Desktop Runtime is not installed.</summary>
    DotNetRuntime = 1,
    /// <summary>GeoVision codecs (GeoCodec) are not registered.</summary>
    GeoCodec = 2
}

/// <summary>
/// Detects missing prerequisites with the same rules as the installer (<c>installer/gv-rv.iss</c>:
/// <c>NeedsDotNet10X86</c> and <c>NeedsGeoCodec</c>), so the application picks the full installer exactly
/// when the lite update would not be enough.
/// </summary>
public static class WindowsPrerequisiteProbe
{
    private const string Drivers32Key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\drivers32";
    private static readonly string[] CodecValues = ["vidc.GEOX", "vidc.GMP4", "vidc.G264"];

    /// <summary>Missing prerequisites of this machine; <see cref="WindowsUpdatePrerequisites.None"/> off Windows.</summary>
    public static WindowsUpdatePrerequisites Detect()
    {
        if (!OperatingSystem.IsWindows())
        {
            return WindowsUpdatePrerequisites.None;
        }

        var missing = WindowsUpdatePrerequisites.None;
        var sharedDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "dotnet", "shared", "Microsoft.WindowsDesktop.App");
        if (!HasDesktopRuntime10(sharedDir))
        {
            missing |= WindowsUpdatePrerequisites.DotNetRuntime;
        }

        if (!AreCodecsRegistered())
        {
            missing |= WindowsUpdatePrerequisites.GeoCodec;
        }

        return missing;
    }

    /// <summary>True when <paramref name="sharedDir"/> has a <c>10.*</c> runtime folder.</summary>
    public static bool HasDesktopRuntime10(string sharedDir)
    {
        try
        {
            return Directory.Exists(sharedDir) && Directory.EnumerateDirectories(sharedDir, "10.*").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable folder: keep the lite update, as the running application already has a runtime.
            return true;
        }
    }

    private static bool AreCodecsRegistered()
    {
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
            using var drivers = hklm.OpenSubKey(Drivers32Key);
            if (drivers is null)
            {
                return false;
            }

            foreach (var name in CodecValues)
            {
                if (drivers.GetValue(name) is null)
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }
}
