namespace GvRv.Core.Services;

/// <summary>
/// Pure matcher for identifying the GeoVision codec Defog/Stabilization popup dialog (resource ID 2106).
/// </summary>
public static class CodecDialogMatcher
{
    private const string DialogClassName = "#32770";

    public static bool IsGeoCodecDefogDialog(
        string? className,
        string? windowTitle,
        IReadOnlyCollection<string>? childTexts)
    {
        if (!string.Equals(className?.Trim(), DialogClassName, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(windowTitle))
        {
            return false;
        }

        if (childTexts is null || childTexts.Count < 2)
        {
            return false;
        }

        var hasDefog = false;
        var hasStabilization = false;
        foreach (var text in childTexts)
        {
            var trimmed = text?.Trim();
            if (string.Equals(trimmed, "Defog", StringComparison.OrdinalIgnoreCase))
            {
                hasDefog = true;
            }
            else if (string.Equals(trimmed, "Stabilization", StringComparison.OrdinalIgnoreCase))
            {
                hasStabilization = true;
            }

            if (hasDefog && hasStabilization)
            {
                return true;
            }
        }

        return false;
    }
}
