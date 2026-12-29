using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime;
using Spectre.Console;
using Trulic.Cli.Commands;
using Trulic.Compiler.Config;
using Trulic.Verification;

namespace Trulic.Cli.Session;

/// <summary>
/// Background verification session daemon shared across separate CLI <c>trulic check</c> calls (#2116).
/// Holds an exclusive lifetime lock per endpoint, warm CLR/compiler/evaluator JIT, and per-canonical-root
/// isolated <see cref="CheckSessionEngine"/> state over a local same-user Unix socket or Windows named pipe.
/// </summary>
internal sealed class CheckSessionDaemon : IAsyncDisposable
{
    private const int DefaultIdleTimeoutSeconds = 600;
    private const int DefaultTrimIdleSeconds = 15;
    private static readonly TimeSpan DefaultCancelGracePeriod = TimeSpan.FromSeconds(2);

    private readonly SessionEndpoint _endpoint;
    private readonly CheckSessionEngine _engine;
    private readonly int _idleTimeoutSeconds;
    private readonly int _trimIdleSeconds;
    private readonly TimeSpan _cancelGracePeriod;
    private readonly Action _onNonCooperativeCancelTimeout;
    private readonly long _startedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly List<Task> _activeClientTasks = [];
    private readonly object _clientsLock = new();
    private readonly object _endpointLock = new();
    private int _trimmedSinceLastActivity;

    private FileStream? _daemonLock;
    private Socket? _unixListener;
    private bool _ownsUnixSocket;

    internal CheckSessionDaemon(
        SessionEndpoint endpoint,
        CheckSessionEngine? engine = null,
        int? idleTimeoutSeconds = null,
        int? trimIdleSeconds = null,
        TimeSpan? cancelGracePeriod = null,
        Action? onNonCooperativeCancelTimeout = null)
    {
        _endpoint = endpoint;
        _engine = engine ?? new CheckSessionEngine();
        _idleTimeoutSeconds = ResolvePositiveSeconds(idleTimeoutSeconds, SessionEndpoint.IdleSecondsEnvVar, DefaultIdleTimeoutSeconds);
        _trimIdleSeconds = ResolvePositiveSeconds(trimIdleSeconds, SessionEndpoint.TrimSecondsEnvVar, DefaultTrimIdleSeconds);
        _cancelGracePeriod = cancelGracePeriod ?? DefaultCancelGracePeriod;
        _onNonCooperativeCancelTimeout = onNonCooperativeCancelTimeout ?? (() => Environment.Exit(0));
        if (_idleTimeoutSeconds < 300)
            _engine.ProjectIdleTimeout = TimeSpan.FromSeconds(Math.Max(1, _idleTimeoutSeconds / 2));
    }

    public static int? TryRun(string[] args)
    {
        if (args.Length < 1 || !string.Equals(args[0], SessionEndpoint.DaemonModeArg, StringComparison.Ordinal))
            return null;

        // Parent closes redirected stdio pipes immediately on spawn; point Console at null streams so
        // extern host implementations writing to Console never fail with broken pipe IOException.
        Console.SetIn(TextReader.Null);
        Console.SetOut(TextWriter.Null);
        Console.SetError(TextWriter.Null);

        var endpoint = SessionEndpoint.ResolveCurrent();
        if (args.Length >= 2 && !string.Equals(args[1], endpoint.SessionId, StringComparison.Ordinal))
            return 1;

        try
        {
            using var daemon = new SyncDisposeWrapper(new CheckSessionDaemon(endpoint));
            daemon.Daemon.RunAsync().GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or OperationCanceledException)
        {
            return 0;
        }
    }

    internal async Task RunAsync(CancellationToken externalCancellation = default)
    {
        if (!SessionEndpoint.TryEnsureAndVerifyPrivateDirectory(_endpoint.DirectoryPath))
            return;

        // Acquire exclusive lifetime ownership before touching or binding the endpoint so concurrent cold starts
        // never spawn duplicate daemons and a shutting-down daemon never deletes its successor's socket.
        if (!TryAcquireDaemonLock())
            return;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token, externalCancellation);
        var ct = linked.Token;

        var pollSeconds = Math.Max(1, Math.Min(15, Math.Min(_trimIdleSeconds, Math.Max(1, _idleTimeoutSeconds / 2))));
        using var idleTimer = new Timer(_ => CheckIdleTimeout(), null,
            dueTime: TimeSpan.FromSeconds(pollSeconds),
            period: TimeSpan.FromSeconds(pollSeconds));

        try
        {
            if (_endpoint.IsUnixSocket)
                await RunUnixLoopAsync(ct).ConfigureAwait(false);
            else
                await RunNamedPipeLoopAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            // Unlink our socket and release the daemon lifetime lock BEFORE draining in-flight clients,
            // so a replacement daemon can start immediately and this dying daemon can never delete its socket.
            ReleaseEndpointAndLock();
            await DrainClientsAsync().ConfigureAwait(false);
        }
    }

    internal void RequestShutdown()
    {
        try { _shutdownCts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private bool TryAcquireDaemonLock()
    {
        lock (_endpointLock)
        {
            try
            {
                _daemonLock = new FileStream(_endpoint.DaemonLockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private void ReleaseEndpointAndLock()
    {
        lock (_endpointLock)
        {
            try { _unixListener?.Dispose(); }
            catch (ObjectDisposedException) { }
            _unixListener = null;

            if (_ownsUnixSocket)
            {
                _ownsUnixSocket = false;
                try
                {
                    if (File.Exists(_endpoint.EndpointAddress))
                        File.Delete(_endpoint.EndpointAddress);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            try { _daemonLock?.Dispose(); }
            catch (IOException) { }
            _daemonLock = null;
        }
    }

    private async Task RunUnixLoopAsync(CancellationToken ct)
    {
        Socket listener;
        lock (_endpointLock)
        {
            if (_daemonLock is null)
                return;

            // Safe to remove stale socket because we exclusively hold _daemonLock.
            if (File.Exists(_endpoint.EndpointAddress))
            {
                try { File.Delete(_endpoint.EndpointAddress); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(_endpoint.EndpointAddress));
            _ownsUnixSocket = true;
#pragma warning disable CA1416 // Unix socket loop runs only on macOS/Linux.
            try
            {
                File.SetUnixFileMode(_endpoint.EndpointAddress, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
#pragma warning restore CA1416
            listener.Listen(backlog: 64);
            _unixListener = listener;
        }

        using var stopReg = ct.Register(() =>
        {
            lock (_endpointLock)
            {
                try { _unixListener?.Dispose(); }
                catch (ObjectDisposedException) { }
            }
        });

        while (!ct.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await listener.AcceptAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                if (ct.IsCancellationRequested)
                    break;
                continue;
            }

            TrackClient(Task.Run(() => HandleStreamAsync(new NetworkStream(client, ownsSocket: true), ct), CancellationToken.None));
        }
    }

    private async Task RunNamedPipeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var server = new NamedPipeServerStream(
                _endpoint.EndpointAddress,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException)
            {
                await server.DisposeAsync().ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                    break;
                continue;
            }

            TrackClient(Task.Run(() => HandleStreamAsync(server, ct), CancellationToken.None));
        }
    }

    private void TrackClient(Task task)
    {
        lock (_clientsLock)
        {
            _activeClientTasks.RemoveAll(t => t.IsCompleted);
            _activeClientTasks.Add(task);
        }
    }

    private async Task DrainClientsAsync()
    {
        Task[] snapshot;
        lock (_clientsLock)
            snapshot = [.. _activeClientTasks];

        if (snapshot.Length == 0)
            return;

        try
        {
            await Task.WhenAll(snapshot).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
        }
    }

    private async Task HandleStreamAsync(Stream stream, CancellationToken daemonCt)
    {
        await using (stream)
        {
            try
            {
                var frame = await SessionProtocol.ReadFrameAsync(stream, daemonCt).ConfigureAwait(false);
                if (frame is null)
                    return;

                switch (frame.Value.Kind)
                {
                    case SessionMessageKind.StatusRequest:
                        await HandleStatusAsync(stream, frame.Value.Payload, daemonCt).ConfigureAwait(false);
                        break;

                    case SessionMessageKind.StopRequest:
                        await HandleStopAsync(stream, frame.Value.Payload, daemonCt).ConfigureAwait(false);
                        break;

                    case SessionMessageKind.CheckRequest:
                        await HandleCheckAsync(stream, frame.Value.Payload, daemonCt).ConfigureAwait(false);
                        break;

                    default:
                        await SessionProtocol.WriteFrameAsync(
                            stream, SessionMessageKind.ErrorResponse,
                            w => w.Write($"Unsupported session message kind: {frame.Value.Kind}."),
                            daemonCt).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidDataException)
            {
                // Client disconnected, cancelled, or daemon shutting down.
            }
        }
    }

    private async Task HandleCheckAsync(Stream stream, byte[] payload, CancellationToken daemonCt)
    {
        SessionCheckRequest request;
        using (var reader = SessionProtocol.OpenBody(payload))
            request = SessionProtocol.ReadCheckRequest(reader);

        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(daemonCt);
        using var completedCts = new CancellationTokenSource();

        // Watch for client disconnect while the check executes so Ctrl+C / SIGKILL cancels work promptly.
        var disconnectWatcher = Task.Run(async () =>
        {
            try
            {
                var next = await SessionProtocol.ReadFrameAsync(stream, completedCts.Token).ConfigureAwait(false);
                if (next is null)
                    await requestCts.CancelAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (completedCts.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidDataException)
            {
                try { await requestCts.CancelAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { }
            }
        }, CancellationToken.None);

        var workTask = Task.Run(() => ExecuteCheckRequest(request, requestCts.Token), CancellationToken.None);

        SessionCheckResponse? response = null;
        string? unexpectedError = null;
        try
        {
            var completed = await Task.WhenAny(workTask, Task.Delay(Timeout.Infinite, requestCts.Token)).ConfigureAwait(false);
            if (completed == workTask)
            {
                response = await workTask.ConfigureAwait(false);
            }
            else
            {
                // Client disconnected or daemon stopping. Give cooperative cancellation a short grace period;
                // if an extern loop ignores cancellation, terminate the daemon cleanly so CPU does not spin forever.
                try
                {
                    await workTask.WaitAsync(_cancelGracePeriod, CancellationToken.None).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    ReleaseEndpointAndLock();
                    RequestShutdown();
                    _onNonCooperativeCancelTimeout();
                }
                catch (Exception)
                {
                }
            }
        }
#pragma warning disable CA1031 // Report unexpected check exceptions to the client instead of dropping the socket and triggering a duplicate in-process run.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            unexpectedError = ex.Message;
        }
        finally
        {
            await completedCts.CancelAsync().ConfigureAwait(false);
            try { await disconnectWatcher.WaitAsync(TimeSpan.FromMilliseconds(200), CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { }
        }

        if (requestCts.IsCancellationRequested)
            return;

        if (unexpectedError is not null)
        {
            await SessionProtocol.WriteFrameAsync(
                stream, SessionMessageKind.ErrorResponse,
                w => w.Write(unexpectedError),
                daemonCt).ConfigureAwait(false);
        }
        else if (response is not null)
        {
            await SessionProtocol.WriteFrameAsync(
                stream, SessionMessageKind.CheckResponse,
                w => SessionProtocol.WriteCheckResponse(w, response),
                daemonCt).ConfigureAwait(false);
        }
    }

    private SessionCheckResponse ExecuteCheckRequest(SessionCheckRequest request, CancellationToken cancellationToken)
    {
        Volatile.Write(ref _trimmedSinceLastActivity, 0);
        var settings = new CheckCommand.Settings
        {
            Targets = request.Args.Targets,
            Callers = request.Args.Callers,
            Example = request.Args.Example,
            Line = request.Args.Line,
            ErrorsOnly = request.Args.ErrorsOnly,
            All = request.Args.All,
            Fresh = request.Args.Fresh,
            Explain = request.Args.Explain,
            Verbose = request.Args.Verbose,
            NoSession = false,
        };

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var console = CreatePerRequestConsole(writer, request);
        using var startScope = CommandInput.StartIn(request.WorkingDirectory);

        var exitCode = CheckCommand.ExecuteWithConsole(
            settings,
            console,
            cancellationToken,
            sessionEngine: _engine,
            sessionDescription: $"warm (pid {Environment.ProcessId})");

        return new SessionCheckResponse(exitCode, writer.ToString());
    }

    private async Task HandleStatusAsync(Stream stream, byte[] payload, CancellationToken daemonCt)
    {
        string workingDirectory;
        using (var reader = SessionProtocol.OpenBody(payload))
            workingDirectory = reader.ReadString();

        var currentRootDir = !string.IsNullOrWhiteSpace(workingDirectory)
            ? ProjectFolders.Canonical(TrulicRoot.Find(workingDirectory)?.Directory ?? workingDirectory)
            : null;

        var proc = Process.GetCurrentProcess();
        proc.Refresh();
        var projects = _engine.ListProjects()
            .Select(p => new SessionProjectInfo(
                p.RootDirectory,
                new DateTimeOffset(p.LastAccessUtc, TimeSpan.Zero).ToUnixTimeMilliseconds(),
                p.CachedEntryCount,
                p.CachedFileCount,
                p.ActiveRequests,
                IsCurrent: currentRootDir is not null && ProjectFolders.IsAtOrBelow(currentRootDir, p.RootDirectory)))
            .ToList();

        var response = new SessionStatusResponse(
            Environment.ProcessId,
            _startedAtUnixMs,
            proc.WorkingSet64,
            GC.GetTotalMemory(forceFullCollection: false),
            TrulicVersion.Current,
            _engine.ActiveRequests,
            _idleTimeoutSeconds,
            projects);

        await SessionProtocol.WriteFrameAsync(
            stream, SessionMessageKind.StatusResponse,
            w => SessionProtocol.WriteStatusResponse(w, response),
            daemonCt).ConfigureAwait(false);
    }

    private async Task HandleStopAsync(Stream stream, byte[] payload, CancellationToken daemonCt)
    {
        string workingDirectory;
        bool stopAll;
        using (var reader = SessionProtocol.OpenBody(payload))
        {
            workingDirectory = reader.ReadString();
            stopAll = reader.ReadBoolean();
        }

        string message;
        var shutdownDaemon = stopAll;
        if (stopAll)
        {
            _engine.ClearAll();
            message = $"Stopped verification session (pid {Environment.ProcessId}).";
        }
        else
        {
            var rootDir = TrulicRoot.Find(workingDirectory)?.Directory ?? workingDirectory;
            var evicted = _engine.EvictScope(rootDir);
            var remaining = _engine.ListProjects().Count;
            if (remaining == 0 && _engine.ActiveRequests == 0)
            {
                shutdownDaemon = true;
                message = evicted > 0
                    ? $"Stopped verification session for {rootDir} (pid {Environment.ProcessId})."
                    : $"Stopped verification session (pid {Environment.ProcessId}).";
            }
            else
            {
                message = evicted > 0
                    ? $"Cleared verification session for {rootDir} ({remaining} other project(s) remain warm; pass --all to stop pid {Environment.ProcessId})."
                    : $"No cached session found for {rootDir} ({remaining} other project(s) remain warm; pass --all to stop pid {Environment.ProcessId}).";
            }
        }

        await SessionProtocol.WriteFrameAsync(
            stream, SessionMessageKind.StopResponse,
            w => SessionProtocol.WriteStopResponse(w, new SessionStopResponse(true, message)),
            daemonCt).ConfigureAwait(false);

        if (shutdownDaemon)
            RequestShutdown();
    }

    private void CheckIdleTimeout()
    {
        try
        {
            var now = DateTime.UtcNow;
            var evicted = _engine.EvictIdleProjects(now);
            var idleDuration = now - _engine.LastActivityUtc;

            if (_engine.ActiveRequests == 0
                && (evicted > 0 || (idleDuration >= TimeSpan.FromSeconds(_trimIdleSeconds) && Interlocked.Exchange(ref _trimmedSinceLastActivity, 1) == 0)))
            {
                // Aggressive GC requires blocking: true on .NET 11; safe because ActiveRequests == 0.
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }

            if (_engine.ActiveRequests == 0
                && idleDuration >= TimeSpan.FromSeconds(_idleTimeoutSeconds))
            {
                RequestShutdown();
            }
        }
#pragma warning disable CA1031 // Never allow an unhandled exception on a ThreadPool timer callback to terminate the daemon.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private static IAnsiConsole CreatePerRequestConsole(StringWriter writer, SessionCheckRequest request)
    {
        var settings = new AnsiConsoleSettings
        {
            Ansi = request.SupportsAnsi ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = request.SupportsAnsi && !request.NoColor ? ColorSystemSupport.Detect : ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(writer),
        };
        var console = AnsiConsole.Create(settings);
        console.Profile.Width = Math.Clamp(request.ConsoleWidth, 40, 400);
        console.Profile.Capabilities.Unicode = request.Unicode;
        if (!request.SupportsAnsi || request.NoColor)
        {
            console.Profile.Capabilities.Ansi = false;
            console.Profile.Capabilities.ColorSystem = ColorSystem.NoColors;
        }
        return console;
    }

    private static int ResolvePositiveSeconds(int? explicitSeconds, string envVar, int defaultSeconds)
    {
        if (explicitSeconds is { } v and > 0)
            return v;
        if (Environment.GetEnvironmentVariable(envVar) is { Length: > 0 } raw
            && int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
        {
            return parsed;
        }
        return defaultSeconds;
    }

    public ValueTask DisposeAsync()
    {
        RequestShutdown();
        ReleaseEndpointAndLock();
        _shutdownCts.Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed class SyncDisposeWrapper(CheckSessionDaemon daemon) : IDisposable
    {
        public CheckSessionDaemon Daemon => daemon;
        public void Dispose() => daemon.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
