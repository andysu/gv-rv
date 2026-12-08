namespace GvRv.Probe;

/// <summary>
/// Server address and credentials from a <c>.env</c> file (searched from the current folder upwards), so commands
/// can be run without typing them: <c>play5552 9 2026-12-07</c> or <c>play5552 - - - - 9</c>.
/// Keys: <c>GVRV_HOST</c>, <c>GVRV_PORT</c> (default 5552), <c>GVRV_USER</c>, <c>GVRV_PASSWORD</c>.
/// </summary>
internal static class ProbeEnv
{
    /// <summary>Commands whose arguments start with &lt;host&gt; &lt;port&gt; &lt;user&gt; &lt;pwd&gt;.</summary>
    private static readonly HashSet<string> ServerCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "vl5552", "bench5552", "par5552", "play5552", "find5552", "get5552", "live5550", "livemotion",
    };

    public static string[] Apply(string[] args)
    {
        if (args.Length == 0 || !ServerCommands.Contains(args[0]))
        {
            return args;
        }

        var env = Load();
        if (env.Count == 0)
        {
            return args;
        }

        var values = new[]
        {
            env.GetValueOrDefault("GVRV_HOST"),
            env.GetValueOrDefault("GVRV_PORT") ?? "5552",
            env.GetValueOrDefault("GVRV_USER"),
            env.GetValueOrDefault("GVRV_PASSWORD"),
        };

        var missing = new[] { "GVRV_HOST", "GVRV_USER", "GVRV_PASSWORD" }.Where(k => !env.ContainsKey(k)).ToList();
        if (missing.Count > 0)
        {
            Console.WriteLine($".env does not set {string.Join(", ", missing)}; the command line is used as typed.");
            return args;
        }

        var list = args.ToList();
        if (list.Count < 2 || !LooksLikeHost(list[1]))
        {
            // Short form: the server part is omitted.
            list.InsertRange(1, values.Select(static v => v ?? string.Empty));
        }
        else
        {
            for (var i = 1; i <= 4 && i < list.Count; i++)
            {
                if (list[i] == "-" && values[i - 1] is { } value)
                {
                    list[i] = value;
                }
            }
        }

        return list.ToArray();
    }

    private static bool LooksLikeHost(string value) =>
        value == "-" || value.Contains('.') || value.Contains(':') ||
        value.Equals("localhost", StringComparison.OrdinalIgnoreCase) || value.Any(char.IsLetter);

    private static Dictionary<string, string> Load()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var path = Find();
        if (path is null)
        {
            return result;
        }

        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
            {
                value = value[1..^1];
            }

            if (value.Length > 0)
            {
                result[line[..eq].Trim()] = value;
            }
        }

        Console.WriteLine($"Using server settings from {path}");
        return result;
    }

    private static string? Find()
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, ".env");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
