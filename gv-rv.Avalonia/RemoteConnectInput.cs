using System.Globalization;
using GvRv.Core.Models;

namespace GvRv.Avalonia;

/// <summary>Fields of the server dialog, checked as in the WPF <c>RemoteConnectDialog</c>.</summary>
public static class RemoteConnectInput
{
    /// <summary>Connection options, or null with the string key of the reason in <paramref name="errorKey"/>.</summary>
    public static RemoteViewLogConnectionOptions? TryBuild(
        string? host, string? port, string? days, string? user, string? password, out int daysToLoad, out string? errorKey)
    {
        daysToLoad = 2;
        errorKey = null;
        host = host?.Trim() ?? string.Empty;
        if (host.Length == 0 ||
            !int.TryParse(port?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var portNumber) || portNumber is < 1 or > 65535 ||
            !int.TryParse(days?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out daysToLoad) || daysToLoad is < 1 or > 90)
        {
            errorKey = "RemoteValidationError";
            return null;
        }

        return new RemoteViewLogConnectionOptions(host, portNumber, user?.Trim() ?? string.Empty, password ?? string.Empty);
    }
}
