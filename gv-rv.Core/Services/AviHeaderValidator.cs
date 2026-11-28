namespace GvRv.Core.Services;

/// <summary>
/// Lightweight on-demand RIFF/AVI header check before passing a segment to the media player.
/// </summary>
public static class AviHeaderValidator
{
    public static bool IsValidAviFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length < 12)
            {
                return false;
            }

            Span<byte> header = stackalloc byte[12];
            var bytesRead = stream.Read(header);
            if (bytesRead < 12)
            {
                return false;
            }

            // "RIFF" at 0..3 and "AVI " at 8..11
            return header[0] == (byte)'R'
                && header[1] == (byte)'I'
                && header[2] == (byte)'F'
                && header[3] == (byte)'F'
                && header[8] == (byte)'A'
                && header[9] == (byte)'V'
                && header[10] == (byte)'I'
                && header[11] == (byte)' ';
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
