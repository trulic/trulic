using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;

namespace Trulic.Cli.Session;

/// <summary>
/// Zero-dependency thin client for the persistent CLI verification session. Runs in <c>Program.cs</c>
/// before Spectre.Console or compiler assemblies load so warm <c>trulic check</c> calls finish in ~20-35ms.
/// </summary>
internal static class CheckSessionClient
{
    private const int CancelledExitCode = 130;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan StartupWaitTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Attempts to dispatch <c>trulic check ...</c> to the warm session daemon without loading Spectre.
    /// Returns <c>null</c> to fall back to in-process CLI execution when the session is disabled, bypassed,
    /// given help/unknown flags, or unavailable.</summary>
    public static async Task<int?> TryFastRunCheckAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || !string.Equals(args[0], "check", StringComparison.Ordinal))
            return null;
        if (SessionEndpoint.IsSessionDisabledByEnvironment())
            return null;

        var checkArgs = args[1..];
        if (!CanFastDispatchCheckArgs(checkArgs))
            return null;

        var endpoint = SessionEndpoint.ResolveCurrent();
        var request = BuildCheckRequest(Directory.GetCurrentDirectory(), checkArgs);

        var response = await TrySendCheckAsync(endpoint, request, autoStart: true, cancellationToken).ConfigureAwait(false);
        if (response is null)
            return null;

        if (response.StdOut.Length > 0)
            Console.Out.Write(response.StdOut);
        if (response.StdErr.Length > 0)
            Console.Error.Write(response.StdErr);
        return response.ExitCode;
    }

    internal static bool CanFastDispatchCheckArgs(string[] checkArgs)
    {
        var endOfOptions = false;
        for (var i = 0; i < checkArgs.Length; i++)
        {
            var arg = checkArgs[i];
            if (endOfOptions)
                continue;
            if (arg == "--")
            {
                endOfOptions = true;
                continue;
            }
            if (arg is "-h" or "--help" or "-?" or "--no-session")
                return false;
            if (arg is "--callers" or "--errors-only" or "--all" or "--fresh" or "--explain" or "-v" or "--verbose")
                continue;
            if (arg is "--example" or "--line")
            {
                if (i + 1 >= checkArgs.Length)
                    return false; // Let Spectre report the missing value cleanly.
                i++;
                continue;
            }
            if (arg.StartsWith("--example=", StringComparison.Ordinal)
                || arg.StartsWith("--line=", StringComparison.Ordinal))
            {
                continue;
            }
            if (arg.StartsWith('-'))
                return false; // Unknown option: let Spectre report standard CLI usage errors.
        }
        return true;
    }

    internal static async Task<SessionCheckResponse?> TrySendCheckAsync(
        SessionEndpoint endpoint,
        SessionCheckRequest request,
        bool autoStart,
        CancellationToken cancellationToken)
    {
        Stream? stream = null;
        try
        {
            stream = await ConnectOrStartAsync(endpoint, autoStart, cancellationToken).ConfigureAwait(false);
            if (stream is null)
                return null;

            await SessionProtocol.WriteFrameAsync(
                stream, SessionMessageKind.CheckRequest, w => SessionProtocol.WriteCheckRequest(w, request), cancellationToken)
                .ConfigureAwait(false);

            using var cancelRegistration = cancellationToken.Register(() =>
            {
                try
                {
                    // Closing the stream wakes the daemon's disconnect watcher immediately to cancel in-flight work.
                    stream.Dispose();
                }
                catch (ObjectDisposedException)
                {
                }
            });

            var frame = await SessionProtocol.ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);
            if (frame is null)
                return null;

            if (frame.Value.Kind == SessionMessageKind.CheckResponse)
            {
                using var reader = SessionProtocol.OpenBody(frame.Value.Payload);
                return SessionProtocol.ReadCheckResponse(reader);
            }

            return null;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            return new SessionCheckResponse(CancelledExitCode, "Check cancelled." + Environment.NewLine, "");
        }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or InvalidDataException or ObjectDisposedException)
        {
            return null;
        }
        finally
        {
            if (stream is not null)
                await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    public static async Task<SessionStatusResponse?> TryQueryStatusAsync(
        SessionEndpoint endpoint, string workingDirectory, CancellationToken cancellationToken)
    {
        Stream? stream = null;
        try
        {
            stream = await TryConnectAsync(endpoint, ConnectTimeout, cancellationToken).ConfigureAwait(false);
            if (stream is null)
                return null;

            await SessionProtocol.WriteFrameAsync(
                stream, SessionMessageKind.StatusRequest, w => w.Write(workingDirectory), cancellationToken)
                .ConfigureAwait(false);

            var frame = await SessionProtocol.ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);
            if (frame is not { Kind: SessionMessageKind.StatusResponse })
                return null;

            using var reader = SessionProtocol.OpenBody(frame.Value.Payload);
            return SessionProtocol.ReadStatusResponse(reader);
        }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            if (stream is not null)
                await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    public static async Task<SessionStopResponse?> TryStopAsync(
        SessionEndpoint endpoint, string workingDirectory, bool stopAll, CancellationToken cancellationToken)
    {
        Stream? stream = null;
        try
        {
            stream = await TryConnectAsync(endpoint, ConnectTimeout, cancellationToken).ConfigureAwait(false);
            if (stream is null)
                return null;

            await SessionProtocol.WriteFrameAsync(
                stream, SessionMessageKind.StopRequest, w =>
                {
                    w.Write(workingDirectory);
                    w.Write(stopAll);
                }, cancellationToken).ConfigureAwait(false);

            var frame = await SessionProtocol.ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);
            if (frame is not { Kind: SessionMessageKind.StopResponse })
                return null;

            using var reader = SessionProtocol.OpenBody(frame.Value.Payload);
            return SessionProtocol.ReadStopResponse(reader);
        }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            if (stream is not null)
                await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static SessionCheckRequest BuildCheckRequest(string workingDirectory, string[] checkArgs)
    {
        var redirected = Console.IsOutputRedirected;
        var width = 80;
        if (redirected)
        {
            width = 200;
        }
        else
        {
            try
            {
                if (Console.WindowWidth > 0)
                    width = Console.WindowWidth;
            }
            catch (IOException)
            {
            }
        }

        var noColor = Environment.GetEnvironmentVariable("NO_COLOR") is not null;
        var term = Environment.GetEnvironmentVariable("TERM");
        var supportsAnsi = !redirected && !noColor && !string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase);
        var unicode = !OperatingSystem.IsWindows() || Console.OutputEncoding.CodePage == 65001;
        return new SessionCheckRequest(workingDirectory, checkArgs, width, redirected, supportsAnsi, noColor, unicode);
    }

    private static async Task<Stream?> ConnectOrStartAsync(
        SessionEndpoint endpoint, bool autoStart, CancellationToken cancellationToken)
    {
        var direct = await TryConnectAsync(endpoint, ConnectTimeout, cancellationToken).ConfigureAwait(false);
        if (direct is not null || !autoStart)
            return direct;

        if (!TryStartDaemon(endpoint, cancellationToken))
            return null;

        var deadline = Stopwatch.StartNew();
        var delayMs = 15;
        while (deadline.Elapsed < StartupWaitTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stream = await TryConnectAsync(endpoint, ConnectTimeout, cancellationToken).ConfigureAwait(false);
            if (stream is not null)
                return stream;

            await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
            if (delayMs < 50)
                delayMs += 10;
        }

        return null;
    }

    private static bool TryStartDaemon(SessionEndpoint endpoint, CancellationToken cancellationToken)
    {
        try
        {
            SessionEndpoint.EnsurePrivateDirectory(endpoint.DirectoryPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        // Acquire an exclusive lock briefly so concurrent cold CLI calls spawn at most one daemon.
        FileStream? lockStream = null;
        var sw = Stopwatch.StartNew();
        while (lockStream is null && sw.Elapsed < StartupWaitTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                lockStream = new FileStream(endpoint.LockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                // Another client is spawning the daemon right now; check if it is already listening.
                if (CanQuickConnect(endpoint))
                    return true;
                Thread.Sleep(20);
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        if (lockStream is null)
            return CanQuickConnect(endpoint);

        using (lockStream)
        {
            if (CanQuickConnect(endpoint))
                return true;

            // Remove any stale Unix socket left behind by an earlier crash (SIGKILL).
            if (endpoint.IsUnixSocket && File.Exists(endpoint.EndpointAddress))
            {
                try { File.Delete(endpoint.EndpointAddress); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            return SpawnDetachedDaemon(endpoint);
        }
    }

    private static bool SpawnDetachedDaemon(SessionEndpoint endpoint)
    {
        var procPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(procPath))
            return false;

        var psi = new ProcessStartInfo
        {
            FileName = procPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = endpoint.DirectoryPath,
        };

        var fileName = Path.GetFileNameWithoutExtension(procPath);
        if (string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var entryDll = typeof(CheckSessionClient).Assembly.Location;
            if (string.IsNullOrEmpty(entryDll))
                return false;
            psi.ArgumentList.Add(entryDll);
        }

        psi.ArgumentList.Add(SessionEndpoint.DaemonModeArg);
        psi.ArgumentList.Add(endpoint.SessionId);

        // Keep the background check daemon lean on idle RAM by using Workstation GC and returning freed segments
        // unless the user explicitly configured DOTNET GC variables.
        if (Environment.GetEnvironmentVariable("DOTNET_gcServer") is null)
            psi.Environment["DOTNET_gcServer"] = "0";
        if (Environment.GetEnvironmentVariable("DOTNET_GCConserveMemory") is null)
            psi.Environment["DOTNET_GCConserveMemory"] = "5";

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
                return false;

            // Close all redirected streams immediately so callers capturing this CLI's stdout/stderr never hang.
            try { proc.StandardInput.Close(); } catch (IOException) { }
            try { proc.StandardOutput.Close(); } catch (IOException) { }
            try { proc.StandardError.Close(); } catch (IOException) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool CanQuickConnect(SessionEndpoint endpoint)
    {
        try
        {
            using var cts = new CancellationTokenSource(100);
            using var stream = TryConnectAsync(endpoint, TimeSpan.FromMilliseconds(100), cts.Token).GetAwaiter().GetResult();
            return stream is not null;
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<Stream?> TryConnectAsync(
        SessionEndpoint endpoint, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (endpoint.IsUnixSocket)
        {
            if (!File.Exists(endpoint.EndpointAddress))
                return null;

            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                linked.CancelAfter(timeout);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint.EndpointAddress), linked.Token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                socket.Dispose();
                return null;
            }
        }
        else
        {
            var pipe = new NamedPipeClientStream(
                ".", endpoint.EndpointAddress, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.ConnectAsync((int)Math.Max(1, timeout.TotalMilliseconds), cancellationToken).ConfigureAwait(false);
                return pipe;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                return null;
            }
        }
    }
}
