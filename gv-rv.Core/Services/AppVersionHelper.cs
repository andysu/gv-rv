using System.Reflection;

namespace GvRv.Core.Services;

/// <summary>
/// Formats application window titles with the shared assembly version.
/// </summary>
public static class AppVersionHelper
{
    public static string FormatWindowTitle(string appTitle, Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var ver = assembly.GetName().Version;
        if (ver is null)
        {
            return appTitle;
        }

        var build = ver.Build >= 0 ? ver.Build : 0;
        return $"{appTitle} v{ver.Major}.{ver.Minor}.{build}";
    }
}
