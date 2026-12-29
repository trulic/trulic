using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Trulic.Cli.Session;

internal sealed record ParsedCheckArgs(
    string[] Targets,
    bool Callers,
    string? Example,
    string? Line,
    bool ErrorsOnly,
    bool All,
    bool Fresh,
    bool Explain,
    bool Verbose);

/// <summary>
/// Single zero-dependency parser for <c>trulic check</c> options shared between the pre-Spectre thin client
/// and the background verification session daemon. Declines help, <c>--no-session</c>, <c>--</c>, unknown options,
/// and option-shaped option values so Spectre.Console.Cli handles those cases identically.
/// </summary>
internal static class CheckArgsParser
{
    public static bool TryParseForSession(string[] checkArgs, out ParsedCheckArgs? parsed)
    {
        var targets = new List<string>();
        var callers = false;
        string? example = null;
        string? line = null;
        var errorsOnly = false;
        var all = false;
        var fresh = false;
        var explain = false;
        var verbose = false;

        for (var i = 0; i < checkArgs.Length; i++)
        {
            var arg = checkArgs[i];
            if (arg is "--" or "-h" or "--help" or "-?" or "--no-session")
            {
                parsed = null;
                return false;
            }

            switch (arg)
            {
                case "--callers":
                case "--errors-only":
                case "--all":
                case "--fresh":
                case "--explain":
                case "-v":
                case "--verbose":
                    // Spectre accepts an optional explicit boolean value (`--callers false`); fall back so parity holds.
                    if (i + 1 < checkArgs.Length
                        && (checkArgs[i + 1].Equals("true", StringComparison.OrdinalIgnoreCase)
                            || checkArgs[i + 1].Equals("false", StringComparison.OrdinalIgnoreCase)))
                    {
                        parsed = null;
                        return false;
                    }
                    switch (arg)
                    {
                        case "--callers": callers = true; break;
                        case "--errors-only": errorsOnly = true; break;
                        case "--all": all = true; break;
                        case "--fresh": fresh = true; break;
                        case "--explain": explain = true; break;
                        case "-v" or "--verbose": verbose = true; break;
                    }
                    break;
                case "--example":
                    if (i + 1 >= checkArgs.Length || checkArgs[i + 1].Length == 0 || checkArgs[i + 1].StartsWith('-'))
                    {
                        parsed = null;
                        return false;
                    }
                    example = checkArgs[++i];
                    break;
                case "--line":
                    if (i + 1 >= checkArgs.Length || checkArgs[i + 1].Length == 0 || checkArgs[i + 1].StartsWith('-'))
                    {
                        parsed = null;
                        return false;
                    }
                    line = checkArgs[++i];
                    break;
                default:
                    if (arg.StartsWith("--example=", StringComparison.Ordinal))
                    {
                        var val = arg["--example=".Length..];
                        if (val.Length == 0 || val.StartsWith('-'))
                        {
                            parsed = null;
                            return false;
                        }
                        example = val;
                    }
                    else if (arg.StartsWith("--line=", StringComparison.Ordinal))
                    {
                        var val = arg["--line=".Length..];
                        if (val.Length == 0 || val.StartsWith('-'))
                        {
                            parsed = null;
                            return false;
                        }
                        line = val;
                    }
                    else if (arg.StartsWith('-'))
                    {
                        parsed = null;
                        return false;
                    }
                    else
                    {
                        targets.Add(arg);
                    }
                    break;
            }
        }

        parsed = new ParsedCheckArgs([.. targets], callers, example, line, errorsOnly, all, fresh, explain, verbose);
        return true;
    }
}

/// <summary>
/// Computes the local same-user IPC endpoint for the CLI verification session without loading
/// Spectre.Console, Trulic.Compiler, or Trulic.Verification assemblies in the thin client path.
/// </summary>
internal sealed record SessionEndpoint(
    string SessionId,
    string DirectoryPath,
    string EndpointAddress,
    string SpawnLockFilePath,
    string DaemonLockFilePath,
    bool IsUnixSocket)
{
    internal const string NoSessionEnvVar = "TRULIC_NO_SESSION";
    internal const string SessionIdEnvVar = "TRULIC_SESSION_ID";
    internal const string SessionDirEnvVar = "TRULIC_SESSION_DIR";
    internal const string IdleSecondsEnvVar = "TRULIC_SESSION_IDLE_SECONDS";
    internal const string TrimSecondsEnvVar = "TRULIC_SESSION_TRIM_SECONDS";
    internal const string DaemonModeArg = "--check-session-daemon";

    public static bool IsSessionDisabledByEnvironment()
    {
        var raw = Environment.GetEnvironmentVariable(NoSessionEnvVar);
        return raw is not null
            && (raw.Equals("1", StringComparison.Ordinal)
                || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
                || raw.Equals("yes", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsGitHubActionsEnvironment() =>
        string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true", StringComparison.OrdinalIgnoreCase);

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
                Path.Combine(dir, $"s-{sessionId}.spawn.lock"),
                Path.Combine(dir, $"s-{sessionId}.daemon.lock"),
                IsUnixSocket: false);
        }

        // macOS sun_path is capped at 104 bytes; keep socket paths short unless the caller explicitly set TRULIC_SESSION_DIR.
        var shortId = sessionId[..12];
        var socketPath = Path.Combine(dir, $"s-{shortId}.sock");
        if (Environment.GetEnvironmentVariable(SessionDirEnvVar) is not { Length: > 0 }
            && Encoding.UTF8.GetByteCount(socketPath) > 96)
        {
            dir = Path.Combine("/tmp", $"trulic-s-{SanitizeUser()}");
            socketPath = Path.Combine(dir, $"s-{shortId}.sock");
        }

        return new SessionEndpoint(
            sessionId,
            dir,
            socketPath,
            Path.Combine(dir, $"s-{shortId}.spawn.lock"),
            Path.Combine(dir, $"s-{shortId}.daemon.lock"),
            IsUnixSocket: true);
    }

    /// <summary>
    /// Ensures <paramref name="directoryPath"/> exists as a real (non-symlink), current-user-owned, mode-0700
    /// directory on Unix (or exists on Windows). Returns <c>false</c> if ownership or mode cannot be enforced,
    /// forcing callers to fall back to direct in-process execution.
    /// </summary>
    public static bool TryEnsureAndVerifyPrivateDirectory(string directoryPath)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(directoryPath);
                return true;
            }

#pragma warning disable CA1416 // Guarded by !OperatingSystem.IsWindows() above; Unix file modes apply on macOS/Linux.
            const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

            // Normalize and strip any trailing separator so lstat / LinkTarget sees symlinks (e.g. "/tmp/link/").
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath));
            if (path.Length == 0)
                return false;

            // Reject a regular file or dangling symlink at path before touching it.
            if (File.Exists(path))
                return false;

            var dirInfo = new DirectoryInfo(path);
            if (dirInfo.Exists)
            {
                if (dirInfo.LinkTarget is not null)
                    return false;
                // Require existing directories to already be strictly 0700 (never silently chmod an unrelated folder).
                if (File.GetUnixFileMode(path) != OwnerOnly)
                    return false;
                var euid = GetEffectiveUnixUid();
                if (euid == 0)
                {
                    // Under root, chmod succeeds even on another user's directory; verify the real owner UID is 0.
                    return TryReadUnixDirectoryOwnerUid(path) == 0;
                }
                // For non-root users, chmod with the identical mode succeeds only when the effective UID owns path.
                File.SetUnixFileMode(path, OwnerOnly);
                return File.GetUnixFileMode(path) == OwnerOnly;
            }

            Directory.CreateDirectory(path, OwnerOnly);
            dirInfo.Refresh();
            if (dirInfo.LinkTarget is not null)
                return false;
            return File.GetUnixFileMode(path) == OwnerOnly;
#pragma warning restore CA1416
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Matches <c>MutationOutcomeCache.GlobalizationIdentity()</c> using only BCL probes so invariant mode,
    /// ICU, and NLS sessions stay strictly separated without loading compiler or verification assemblies.</summary>
    internal static string ProbeGlobalizationIdentity()
    {
        static string Probe(Func<string> read)
        {
            try
            {
                return read();
            }
            catch (Exception e) when (e is CultureNotFoundException or PlatformNotSupportedException)
            {
                return "!" + e.GetType().Name;
            }
        }

        return string.Join(
            '\0',
            Probe(() => CultureInfo.GetCultureInfo("tr-TR").TextInfo.ToLower("I")),
            Probe(() => CultureInfo.GetCultureInfo("lt-LT").TextInfo.ToLower("I\u0300")),
            Probe(() => CultureInfo.GetCultureInfo("en").CompareInfo.Version is { } v ? $"{v.FullVersion}/{v.SortId}" : ""),
            Probe(() => CultureInfo.InvariantCulture.CompareInfo.Version is { } v ? $"{v.FullVersion}/{v.SortId}" : ""));
    }

    private static uint GetEffectiveUnixUid()
    {
        try { return NativeUnix.GetEuid(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return 0; }
    }

    private static uint? TryReadUnixDirectoryOwnerUid(string directoryPath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "stat",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            if (OperatingSystem.IsMacOS())
            {
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add("%u");
            }
            else
            {
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("%u");
            }
            psi.ArgumentList.Add(directoryPath);
            using var proc = Process.Start(psi);
            if (proc is null)
                return null;
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(1000))
            {
                try { proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }
            if (proc.ExitCode != 0)
                return null;
            var output = stdoutTask.GetAwaiter().GetResult().Trim();
            _ = stderrTask.GetAwaiter().GetResult();
            return uint.TryParse(output, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) ? uid : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static class NativeUnix
    {
        [DllImport("libc", EntryPoint = "geteuid")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static extern uint GetEuid();
    }

    private static string ResolveSessionDirectory()
    {
        if (Environment.GetEnvironmentVariable(SessionDirEnvVar) is { Length: > 0 } explicitDir)
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(explicitDir));

        if (OperatingSystem.IsWindows())
            return Path.Combine(Path.GetTempPath(), "trulic-session");

        var xdg = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(xdg) && Directory.Exists(xdg))
            return Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(xdg)), "trulic");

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

        sb.Append("glob=").Append(ProbeGlobalizationIdentity()).Append('\0');
        sb.Append("culture=").Append(CultureInfo.CurrentCulture.Name).Append('|').Append(CultureInfo.CurrentUICulture.Name).Append('\0');
        sb.Append("user=").Append(Environment.UserName).Append('\0');

        if (Environment.GetEnvironmentVariable(SessionIdEnvVar) is { Length: > 0 } customId)
            sb.Append("override=").Append(customId).Append('\0');

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }
}
