namespace GvRv.Core.Services;

/// <summary>
/// Folder for settings and local secrets. Windows keeps the program folder (as before, so existing settings stay);
/// Linux uses <c>$XDG_CONFIG_HOME/gv-rv</c> or <c>~/.config/gv-rv</c>; macOS <c>~/Library/Application Support/gv-rv</c>.
/// </summary>
public static class AppPaths
{
    public const string FolderName = "gv-rv";

    public static string SettingsDirectory { get; } = GetSettingsDirectory(
        OperatingSystem.IsWindows(),
        OperatingSystem.IsMacOS(),
        AppContext.BaseDirectory,
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static string GetSettingsDirectory(bool isWindows, bool isMacOs, string baseDirectory, string? xdgConfigHome, string home)
    {
        if (isWindows)
        {
            return baseDirectory;
        }

        if (isMacOs)
        {
            return Path.Combine(home, "Library", "Application Support", FolderName);
        }

        // XDG Base Directory: a relative XDG_CONFIG_HOME is invalid and ignored.
        var configHome = !string.IsNullOrWhiteSpace(xdgConfigHome) && Path.IsPathRooted(xdgConfigHome)
            ? xdgConfigHome
            : Path.Combine(home, ".config");
        return Path.Combine(configHome, FolderName);
    }
}
