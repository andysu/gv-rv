using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace GvRv.Core.Services;

/// <summary>
/// Keeps a secret (the server password) out of the settings file. <see cref="Protect"/> returns the value to store in
/// the settings; <see cref="Unprotect"/> turns it back into the secret, or an empty string when it is unavailable.
/// </summary>
public interface ISecretStore
{
    string Protect(string key, string? plainText);

    string Unprotect(string key, string? storedValue);
}

public static class SecretStores
{
    /// <summary>Key of the server password in the settings of an application (<c>gv-rv</c>, <c>gv-live</c>).</summary>
    public static string RemotePasswordKey(string application) => $"{application}.remote-password";

    /// <summary>
    /// Windows: DPAPI (the value in the settings, as before). macOS: Keychain. Linux: Secret Service through
    /// <c>secret-tool</c>. Without a keyring: <c>secrets.json</c> with mode <c>0600</c> in <see cref="AppPaths.SettingsDirectory"/>.
    /// </summary>
    public static ISecretStore Default { get; } = OperatingSystem.IsWindows()
        ? new DpapiSecretStore()
        : new UnixSecretStore(
            new KeyringSecretStore(OperatingSystem.IsMacOS() ? KeyringKind.MacKeychain : KeyringKind.SecretService, new ProcessCommandRunner()),
            new FileSecretStore(Path.Combine(AppPaths.SettingsDirectory, "secrets.json")));
}

/// <summary>Windows DPAPI, current user; the encrypted value lives in the settings (<see cref="SecretProtector"/>).</summary>
public sealed class DpapiSecretStore : ISecretStore
{
    public string Protect(string key, string? plainText) => SecretProtector.Protect(plainText);

    public string Unprotect(string key, string? storedValue) => SecretProtector.Unprotect(storedValue);
}

/// <summary>Keyring first, the 0600 file when the keyring cannot store. The settings hold only where the secret is.</summary>
public sealed class UnixSecretStore(KeyringSecretStore keyring, FileSecretStore file) : ISecretStore
{
    public const string KeyringPrefix = "keyring:";
    public const string FilePrefix = "file:";

    public string Protect(string key, string? plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            keyring.Delete(key);
            file.Delete(key);
            return string.Empty;
        }

        if (keyring.TryStore(key, plainText))
        {
            file.Delete(key);
            return KeyringPrefix + key;
        }

        return file.TryStore(key, plainText) ? FilePrefix + key : string.Empty;
    }

    public string Unprotect(string key, string? storedValue)
    {
        if (string.IsNullOrWhiteSpace(storedValue))
        {
            return string.Empty;
        }

        if (storedValue.StartsWith(KeyringPrefix, StringComparison.Ordinal))
        {
            return keyring.TryLookup(key, out var secret) ? secret : string.Empty;
        }

        if (storedValue.StartsWith(FilePrefix, StringComparison.Ordinal))
        {
            return file.TryLookup(key, out var secret) ? secret : string.Empty;
        }

        // Older non-Windows builds kept Base64 in the settings; DPAPI values cannot be read outside Windows.
        return SecretProtector.Unprotect(storedValue);
    }
}

public enum KeyringKind
{
    /// <summary>Linux Secret Service (GNOME Keyring, KWallet) through <c>secret-tool</c> (libsecret).</summary>
    SecretService,

    /// <summary>macOS Keychain through <c>security</c>.</summary>
    MacKeychain
}

/// <summary>
/// System keyring through its command-line tool. The secret never goes on a command line: <c>secret-tool</c> reads it
/// from standard input, and the Keychain command is sent to <c>security -i</c> through standard input (as hex, so
/// that any characters survive).
/// </summary>
public sealed class KeyringSecretStore(KeyringKind kind, ICommandRunner runner)
{
    public const string Service = "gv-rv";

    public bool TryStore(string key, string plainText)
    {
        if (kind == KeyringKind.SecretService)
        {
            return runner.Run("secret-tool", ["store", $"--label={Service}: {key}", "service", Service, "account", key], plainText).ExitCode == 0;
        }

        var command = $"add-generic-password -U -s {Service} -a {key} -w {Convert.ToHexString(Encoding.UTF8.GetBytes(plainText))}\n";
        var result = runner.Run("security", ["-i"], command);
        return result.ExitCode == 0 && TryLookup(key, out var stored) && stored == plainText;
    }

    public bool TryLookup(string key, out string plainText)
    {
        plainText = string.Empty;
        if (kind == KeyringKind.SecretService)
        {
            var found = runner.Run("secret-tool", ["lookup", "service", Service, "account", key], null);
            if (found.ExitCode != 0 || found.Output.Length == 0)
            {
                return false;
            }

            plainText = found.Output;
            return true;
        }

        var keychain = runner.Run("security", ["find-generic-password", "-s", Service, "-a", key, "-w"], null);
        if (keychain.ExitCode != 0)
        {
            return false;
        }

        try
        {
            plainText = Encoding.UTF8.GetString(Convert.FromHexString(keychain.Output.TrimEnd('\n', '\r')));
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public void Delete(string key)
    {
        if (kind == KeyringKind.SecretService)
        {
            runner.Run("secret-tool", ["clear", "service", Service, "account", key], null);
        }
        else
        {
            runner.Run("security", ["delete-generic-password", "-s", Service, "-a", key], null);
        }
    }
}

/// <summary>
/// Secrets in a JSON file readable only by the user (folder <c>0700</c>, file <c>0600</c>), like a credentials file
/// of other tools. Used when no keyring is available.
/// </summary>
public sealed class FileSecretStore(string path)
{
    public string FilePath => path;

    public bool TryStore(string key, string plainText) => Update(secrets => secrets[key] = plainText);

    public void Delete(string key)
    {
        if (TryLookup(key, out _))
        {
            Update(secrets => secrets.Remove(key));
        }
    }

    public bool TryLookup(string key, out string plainText)
    {
        plainText = string.Empty;
        var secrets = Read();
        if (secrets is null || !secrets.TryGetValue(key, out var value) || value is null)
        {
            return false;
        }

        plainText = value;
        return true;
    }

    private bool Update(Action<Dictionary<string, string>> change)
    {
        try
        {
            var secrets = Read() ?? new Dictionary<string, string>(StringComparer.Ordinal);
            change(secrets);
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                if (OperatingSystem.IsWindows())
                {
                    Directory.CreateDirectory(directory);
                }
                else
                {
                    Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }

            var temp = path + ".tmp";
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temp, options))
            {
                JsonSerializer.Serialize(stream, secrets);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private Dictionary<string, string>? Read()
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}

public readonly record struct CommandResult(int ExitCode, string Output);

public interface ICommandRunner
{
    /// <summary>Runs a program; exit code -1 when it cannot be started or does not finish in time.</summary>
    CommandResult Run(string fileName, IReadOnlyList<string> arguments, string? standardInput);
}

public sealed class ProcessCommandRunner : ICommandRunner
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public CommandResult Run(string fileName, IReadOnlyList<string> arguments, string? standardInput)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                return new CommandResult(-1, string.Empty);
            }

            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (standardInput is not null)
            {
                process.StandardInput.Write(standardInput);
            }

            process.StandardInput.Close();
            if (!process.WaitForExit(Timeout))
            {
                process.Kill(entireProcessTree: true);
                return new CommandResult(-1, string.Empty);
            }

            return new CommandResult(process.ExitCode, output.GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new CommandResult(-1, string.Empty);
        }
    }
}
