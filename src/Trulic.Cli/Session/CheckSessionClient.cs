using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;

namespace Trulic.Cli.Session;

/// <summary>
/// Zero-dependency thin client for the persistent CLI verification session. Runs in <c>Program.cs</c>
/// before Spectre.Console or compiler assemblies load so warm <c>trulic check</c> calls finish in ~35-50ms.
/// </summary>
internal static class CheckSessionClient
{
    private const int CancelledExitCode = 130;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan StartupWaitTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Attempts to dispatch <c>trulic check ...</c> to the warm session daemon without loading Spectre.
    /// Returns <c>null</c> to fall back to in-process CLI execution when the session is disabled, bypassed,
    /// running under GitHub Actions, given help/unknown flags, or unavailable.</summary>
    public static async Task<int?> TryFastRunCheckAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || !string.Equals(args[0], "check", StringComparison.Ordinal))
            return null;
        if (SessionEndpoint.IsSessionDisabledByEnvironment() || SessionEndpoint.IsGitHubActionsEnvironment())
            return null;

        if (!CheckArgsParser.TryParseForSession(args[1..], out var parsed) || parsed is null)
            return null;

        var endpoint = SessionEndpoint.ResolveCurrent();
        if (!SessionEndpoint.TryEnsureAndVerifyPrivateDirectory(endpoint.DirectoryPath))
            return null;

        var request = BuildCheckRequest(Directory.GetCurrentDirectory(), parsed);
        var response = await TrySendCheckAsync(endpoint, request, autoStart: true, cancellationToken).ConfigureAwait(false);
        if (response is null)
            return null;

        if (response.StdOut.Length > 0)
            Console.Out.Write(response.StdOut);
        return response.ExitCode;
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

            if (frame.Value.Kind == SessionMessageKind.ErrorResponse)
            {
                using var reader = SessionProtocol.OpenBody(frame.Value.Payload);
                var message = reader.ReadString();
                return new SessionCheckResponse(1, $"Check failed: {message}" + Environment.NewLine);
            }

            return null;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            return new SessionCheckResponse(CancelledExitCode, "Check cancelled." + Environment.NewLine);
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
        if (!SessionEndpoint.TryEnsureAndVerifyPrivateDirectory(endpoint.DirectoryPath))
            return null;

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
        if (!SessionEndpoint.TryEnsureAndVerifyPrivateDirectory(endpoint.DirectoryPath))
            return null;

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

    private static SessionCheckRequest BuildCheckRequest(string workingDirectory, ParsedCheckArgs parsed)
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
        return new SessionCheckRequest(workingDirectory, parsed, width, supportsAnsi, noColor, unicode);
    }

    private static async Task<Stream?> ConnectOrStartAsync(
        SessionEndpoint endpoint, bool autoStart, CancellationToken cancellationToken)
    {
        var direct = await TryConnectAsync(endpoint, ConnectTimeout, cancellationToken).ConfigureAwait(false);
        if (direct is not null || !autoStart)
            return direct;

        return await StartDaemonAndConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Stream?> StartDaemonAndConnectAsync(
        SessionEndpoint endpoint, CancellationToken cancellationToken)
    {
        if (!SessionEndpoint.TryEnsureAndVerifyPrivateDirectory(endpoint.DirectoryPath))
            return null;

        // Hold the spawn lock until the single spawned daemon is connectable or exits so concurrent cold CLI calls
        // never race to spawn duplicate daemons and never wait 5s after an early daemon startup failure.
        FileStream? lockStream = null;
        var sw = Stopwatch.StartNew();
        while (lockStream is null && sw.Elapsed < StartupWaitTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                lockStream = new FileStream(endpoint.SpawnLockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                var existing = await TryConnectAsync(endpoint, ConnectTimeout, cancellationToken).ConfigureAwait(false);
                if (existing is not null)
                    return existing;
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        if (lockStream is null)
            return await TryConnectAsync(endpoint, ConnectTimeout, cancellationToken).ConfigureAwait(false);

        using (lockStream)
        {
            var alreadyListening = await TryConnectAsync(endpoint, ConnectTimeout, cancellationToken).ConfigureAwait(false);
            if (alreadyListening is not null)
                return alreadyListening;

            using var daemonProc = SpawnDetachedDaemon(endpoint);
            if (daemonProc is null)
                return null;

            var delayMs = 15;
            while (sw.Elapsed < StartupWaitTimeout)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var connected = await TryConnectAsync(endpoint, ConnectTimeout, cancellationToken).ConfigureAwait(false);
                if (connected is not null)
                    return connected;

                if (daemonProc.HasExited)
                {
                    // Another daemon may have won the lifetime lock and become connectable just before this child exited.
                    return await TryConnectAsync(endpoint, ConnectTimeout, cancellationToken).ConfigureAwait(false);
                }

                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                if (delayMs < 50)
                    delayMs += 10;
            }

            return null;
        }
    }

    private static Process? SpawnDetachedDaemon(SessionEndpoint endpoint)
    {
        var procPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(procPath))
            return null;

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
                return null;
            psi.ArgumentList.Add(entryDll);
        }

        psi.ArgumentList.Add(SessionEndpoint.DaemonModeArg);
        psi.ArgumentList.Add(endpoint.SessionId);

        // Keep the background check daemon lean on idle RAM and isolate it from spawner CI environment variables.
        if (Environment.GetEnvironmentVariable("DOTNET_gcServer") is null)
            psi.Environment["DOTNET_gcServer"] = "0";
        if (Environment.GetEnvironmentVariable("DOTNET_GCConserveMemory") is null)
            psi.Environment["DOTNET_GCConserveMemory"] = "5";
        if (Environment.GetEnvironmentVariable(SessionEndpoint.SessionDirEnvVar) is { Length: > 0 })
            psi.Environment[SessionEndpoint.SessionDirEnvVar] = endpoint.DirectoryPath;
        psi.Environment.Remove("GITHUB_ACTIONS");
        psi.Environment.Remove("GITHUB_WORKSPACE");

        try
        {
            var proc = Process.Start(psi);
            if (proc is null)
                return null;

            // Close all redirected streams immediately so callers capturing this CLI's stdout/stderr never hang.
            try { proc.StandardInput.Close(); } catch (IOException) { }
            try { proc.StandardOutput.Close(); } catch (IOException) { }
            try { proc.StandardError.Close(); } catch (IOException) { }
            return proc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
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
