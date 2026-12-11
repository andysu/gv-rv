using GvRv.Core.Services;

namespace GvRv.UI;

/// <summary>EN/UK texts of the update window shared by gv-rv.Avalonia and gv-live.Avalonia.</summary>
public static class UpdateTexts
{
    public static string Title(string lang) => IsUk(lang) ? "Оновлення" : "Updates";

    /// <summary>Item in the "⋯" menu.</summary>
    public static string CheckMenu(string lang) => IsUk(lang) ? "Перевірити оновлення" : "Check for updates";

    /// <summary>Item in the macOS application menu.</summary>
    public static string CheckMacMenu(string lang) => IsUk(lang) ? "Перевірити оновлення…" : "Check for Updates…";

    public static string Available(string lang, string app, string version) =>
        IsUk(lang) ? $"Доступна нова версія {app} {version}" : $"{app} {version} is available";

    public static string Installed(string lang, string version) =>
        IsUk(lang) ? $"Встановлено версію {version}." : $"Installed version: {version}.";

    public static string Note(string lang, UpdateInstallMode mode, string app) => (mode, IsUk(lang)) switch
    {
        (UpdateInstallMode.ReplaceAppBundle or UpdateInstallMode.ReplaceAppImage, true) =>
            $"Оновлення буде завантажено, після чого {app} закриється, замінить себе новою версією й запуститься знову.",
        (UpdateInstallMode.ReplaceAppBundle or UpdateInstallMode.ReplaceAppImage, false) =>
            $"The update will be downloaded; then {app} closes, replaces itself with the new version and starts again.",
        (UpdateInstallMode.OpenPackage, true) =>
            $"{app} не може замінити себе в цій теці (немає права на запис). Після завантаження відкриється образ диска: перетягніть {app} у «Програми».",
        (UpdateInstallMode.OpenPackage, false) =>
            $"{app} cannot replace itself in this folder (no write access). After the download the disk image opens: drag {app} to Applications.",
        (UpdateInstallMode.OpenReleasePage, true) =>
            $"{app} не може замінити себе: його запущено не з AppImage або немає права на запис у його теку. У браузері відкриється сторінка релізів.",
        (UpdateInstallMode.OpenReleasePage, false) =>
            $"{app} cannot replace itself: it is not running from an AppImage, or its folder is not writable. The releases page opens in the browser.",
        (_, true) => $"Буде запущено інсталятор, а {app} закриється.",
        _ => $"The installer starts and {app} closes."
    };

    public static string Update(string lang, UpdateInstallMode mode) => mode == UpdateInstallMode.OpenReleasePage
        ? IsUk(lang) ? "Відкрити сторінку релізів" : "Open releases page"
        : IsUk(lang) ? "Оновити" : "Update";

    public static string Later(string lang) => IsUk(lang) ? "Пізніше" : "Later";

    /// <summary>The "Later" button while the download runs: it stops the download.</summary>
    public static string Cancel(string lang) => IsUk(lang) ? "Скасувати" : "Cancel";

    public static string Close(string lang) => IsUk(lang) ? "Закрити" : "Close";

    public static string AutoCheck(string lang) =>
        IsUk(lang) ? "Перевіряти оновлення під час запуску" : "Check for updates on startup";

    public static string Downloading(string lang, double fraction)
    {
        var percent = (int)Math.Round(Math.Clamp(fraction, 0.0, 1.0) * 100);
        return IsUk(lang) ? $"Завантаження… {percent} %" : $"Downloading… {percent}%";
    }

    public static string DownloadFailed(string lang, string error) =>
        IsUk(lang) ? $"Не вдалося завантажити оновлення: {error}" : $"Download failed: {error}";

    public static string StartFailed(string lang, string error) =>
        IsUk(lang) ? $"Не вдалося запустити оновлення: {error}" : $"Could not start the update: {error}";

    public static string UpToDate(string lang, string app, string version) =>
        IsUk(lang) ? $"Встановлено найновішу версію {app} {version}." : $"{app} {version} is the latest version.";

    public static string PackagePending(string lang, string version, string installed) => IsUk(lang)
        ? $"Опубліковано версію {version}, але пакета для цієї системи в релізі ще немає. Встановлено версію {installed}. Спробуйте пізніше."
        : $"Version {version} is published, but the release has no package for this system yet. Installed version: {installed}. Try again later.";

    public static string CheckFailed(string lang, string error) =>
        IsUk(lang) ? $"Не вдалося перевірити оновлення: {error}" : $"Could not check for updates: {error}";

    private static bool IsUk(string lang) => string.Equals(lang, "uk", StringComparison.OrdinalIgnoreCase);
}
