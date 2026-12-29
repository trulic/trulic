using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Trulic.Cli.Session;

/// <summary>
/// Computes the local same-user IPC endpoint for the CLI verification session without loading
/// Spectre.Console, Trulic.Compiler, or Trulic.Verification assemblies in the thin client path.
/// </summary>
internal sealed record SessionEndpoint(
    string SessionId,
    string DirectoryPath,
    string EndpointAddress,
    string LockFilePath,
    string MetaFilePath,
    bool IsUnixSocket)
{
    internal const string NoSessionEnvVar = "TRULIC_NO_SESSION";
    internal const string SessionIdEnvVar = "TRULIC_SESSION_ID";
    internal const string IdleSecondsEnvVar = "TRULIC_SESSION_IDLE_SECONDS";
    internal const string DaemonModeArg = "--check-session-daemon";

    public static bool IsSessionDisabledByEnvironment()
    {
        var raw = Environment.GetEnvironmentVariable(NoSessionEnvVar);
        return raw is not null
            && (raw.Equals("1", StringComparison.Ordinal)
                || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
                || raw.Equals("yes", StringComparison.OrdinalIgnoreCase));
    }

    public static SessionEndpoint ResolveCurrent()
    {
        var sessionId = ComputeSessionId();
        var dir = ResolveSessionDirectory();
        if (OperatingSystem.IsWindows())
        {
            return new SessionEndpoint(
                sessionId,
                dir,
                $"trulic-session-{sessionId}",
                Path.Combine(dir, $"s-{sessionId}.lock"),
                Path.Combine(dir, $"s-{sessionId}.meta"),
                IsUnixSocket: false);
        }

        // macOS sun_path is capped at 104 bytes; keep socket paths short.
        var shortId = sessionId[..12];
        var socketPath = Path.Combine(dir, $"s-{shortId}.sock");
        if (Encoding.UTF8.GetByteCount(socketPath) > 96)
        {
            dir = Path.Combine("/tmp", $"trulic-s-{SanitizeUser()}");
            socketPath = Path.Combine(dir, $"s-{shortId}.sock");
        }

        return new SessionEndpoint(
            sessionId,
            dir,
            socketPath,
            Path.Combine(dir, $"s-{shortId}.lock"),
            Path.Combine(dir, $"s-{shortId}.meta"),
            IsUnixSocket: true);
    }

    public static void EnsurePrivateDirectory(string directoryPath)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directoryPath);
            return;
        }

#pragma warning disable CA1416 // Guarded by !OperatingSystem.IsWindows() above; Unix file modes apply on macOS/Linux.
        const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (!Directory.Exists(directoryPath))
        {
            Directory.CreateDirectory(directoryPath, OwnerOnly);
        }
        else
        {
            try
            {
                File.SetUnixFileMode(directoryPath, OwnerOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
#pragma warning restore CA1416
    }

    private static string ResolveSessionDirectory()
    {
        if (OperatingSystem.IsWindows())
            return Path.Combine(Path.GetTempPath(), "trulic-session");

        var xdg = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(xdg) && Directory.Exists(xdg))
            return Path.Combine(xdg, "trulic");

        return Path.Combine(Path.GetTempPath(), $"trulic-s-{SanitizeUser()}");
    }

    private static string SanitizeUser()
    {
        var raw = Environment.UserName;
        if (string.IsNullOrEmpty(raw))
            return "user";
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
                sb.Append(ch);
        }
        return sb.Length > 0 ? sb.ToString() : "user";
    }

    private static string ComputeSessionId()
    {
        var sb = new StringBuilder(512);
        sb.Append("mvid=").Append(typeof(SessionEndpoint).Assembly.ManifestModule.ModuleVersionId.ToString("N")).Append('\0');

        if (Environment.ProcessPath is { Length: > 0 } procPath)
        {
            sb.Append("proc=").Append(procPath).Append('\0');
            try
            {
                var info = new FileInfo(procPath);
                if (info.Exists)
                    sb.Append("ps=").Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks).Append('\0');
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        // Fingerprint Trulic.*.dll and Microsoft.Z3.dll metadata on disk without loading those assemblies.
        try
        {
            var baseDir = AppContext.BaseDirectory;
            if (!string.IsNullOrEmpty(baseDir) && Directory.Exists(baseDir))
            {
                var files = Directory.EnumerateFiles(baseDir, "*.dll", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .Where(name => name is not null
                        && (name.StartsWith("Trulic.", StringComparison.OrdinalIgnoreCase)
                            || name.Equals("trulic.dll", StringComparison.OrdinalIgnoreCase)
                            || name.Equals("Microsoft.Z3.dll", StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(name => name, StringComparer.Ordinal);
                foreach (var name in files)
                {
                    var fi = new FileInfo(Path.Combine(baseDir, name!));
                    if (fi.Exists)
                        sb.Append(name).Append('=').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks).Append('\0');
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        // Match runtime globalization mode so invariant vs ICU sessions stay separated.
        var invariant = AppContext.TryGetSwitch("System.Globalization.Invariant", out var isInvariant) && isInvariant;
        sb.Append("glob=").Append(invariant ? "inv" : CultureInfo.CurrentCulture.Name).Append('\0');
        sb.Append("user=").Append(Environment.UserName).Append('\0');

        if (Environment.GetEnvironmentVariable(SessionIdEnvVar) is { Length: > 0 } customId)
            sb.Append("override=").Append(customId).Append('\0');

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }
}
