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
/// Holds warm CLR/compiler/evaluator JIT, per-canonical-root isolated <see cref="CheckSessionEngine"/> state,
/// and serves concurrent clients over a local same-user Unix domain socket or Windows named pipe.
/// </summary>
internal sealed class CheckSessionDaemon : IAsyncDisposable
{
    private const int DefaultIdleTimeoutSeconds = 600;
    private readonly SessionEndpoint _endpoint;
    private readonly CheckSessionEngine _engine;
    private readonly int _idleTimeoutSeconds;
    private readonly long _startedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly List<Task> _activeClientTasks = [];
    private readonly object _clientsLock = new();
    private int _trimmedSinceLastActivity;

    private Socket? _unixListener;

    internal CheckSessionDaemon(SessionEndpoint endpoint, CheckSessionEngine? engine = null, int? idleTimeoutSeconds = null)
    {
        _endpoint = endpoint;
        _engine = engine ?? new CheckSessionEngine();
        _idleTimeoutSeconds = ResolveIdleTimeoutSeconds(idleTimeoutSeconds);
        if (_idleTimeoutSeconds < 300)
            _engine.ProjectIdleTimeout = TimeSpan.FromSeconds(Math.Max(1, _idleTimeoutSeconds / 2));
    }

    public static int? TryRun(string[] args)
    {
        if (args.Length < 1 || !string.Equals(args[0], SessionEndpoint.DaemonModeArg, StringComparison.Ordinal))
            return null;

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
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token, externalCancellation);
        var ct = linked.Token;

        SessionEndpoint.EnsurePrivateDirectory(_endpoint.DirectoryPath);
        WriteMetaFile();

        using var idleTimer = new Timer(_ => CheckIdleTimeout(), null,
            dueTime: TimeSpan.FromSeconds(Math.Min(15, Math.Max(1, _idleTimeoutSeconds / 2))),
            period: TimeSpan.FromSeconds(Math.Min(15, Math.Max(1, _idleTimeoutSeconds / 2))));

        try
        {
            if (_endpoint.IsUnixSocket)
                await RunUnixLoopAsync(ct).ConfigureAwait(false);
            else
                await RunNamedPipeLoopAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            await DrainClientsAsync().ConfigureAwait(false);
            CleanupEndpointFiles();
        }
    }

    internal void RequestShutdown()
    {
        try { _shutdownCts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task RunUnixLoopAsync(CancellationToken ct)
    {
        if (File.Exists(_endpoint.EndpointAddress))
        {
            try { File.Delete(_endpoint.EndpointAddress); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        _unixListener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _unixListener.Bind(new UnixDomainSocketEndPoint(_endpoint.EndpointAddress));
#pragma warning disable CA1416 // Unix socket loop runs only on macOS/Linux.
        try
        {
            File.SetUnixFileMode(_endpoint.EndpointAddress, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
#pragma warning restore CA1416
        _unixListener.Listen(backlog: 64);

        using var stopReg = ct.Register(() =>
        {
            try { _unixListener.Dispose(); }
            catch (ObjectDisposedException) { }
        });

        while (!ct.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _unixListener.AcceptAsync(ct).ConfigureAwait(false);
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
            await Task.WhenAll(snapshot).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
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
                    case SessionMessageKind.PingRequest:
                        await SessionProtocol.WriteFrameAsync(
                            stream, SessionMessageKind.PongResponse,
                            w => SessionProtocol.WritePongResponse(w, new SessionPongResponse(Environment.ProcessId, TrulicVersion.Current)),
                            daemonCt).ConfigureAwait(false);
                        break;

                    case SessionMessageKind.StatusRequest:
                        await HandleStatusAsync(stream, daemonCt).ConfigureAwait(false);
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

        // Watch for client disconnect or CancelRequest while the check executes so Ctrl+C / SIGKILL cancels work promptly.
        var disconnectWatcher = Task.Run(async () =>
        {
            try
            {
                var next = await SessionProtocol.ReadFrameAsync(stream, completedCts.Token).ConfigureAwait(false);
                if (next is null || next.Value.Kind == SessionMessageKind.CancelRequest)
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

        SessionCheckResponse response;
        try
        {
            response = await Task.Run(() => ExecuteCheckRequest(request, requestCts.Token), CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            await completedCts.CancelAsync().ConfigureAwait(false);
            try { await disconnectWatcher.WaitAsync(TimeSpan.FromMilliseconds(200), CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { }
        }

        if (!requestCts.IsCancellationRequested)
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
        if (!TryParseCheckSettings(request.Args, out var settings, out var parseError))
            return new SessionCheckResponse(1, $"Error: {parseError}" + Environment.NewLine, "");

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var console = CreatePerRequestConsole(writer, request);
        using var startScope = CommandInput.StartIn(request.WorkingDirectory);

        var exitCode = CheckCommand.ExecuteWithConsole(
            settings,
            console,
            cancellationToken,
            sessionEngine: _engine,
            sessionDescription: $"warm (pid {Environment.ProcessId})");

        return new SessionCheckResponse(exitCode, writer.ToString(), "");
    }

    private async Task HandleStatusAsync(Stream stream, CancellationToken daemonCt)
    {
        var proc = Process.GetCurrentProcess();
        proc.Refresh();
        var projects = _engine.ListProjects()
            .Select(p => new SessionProjectInfo(
                p.RootDirectory,
                new DateTimeOffset(p.LastAccessUtc, TimeSpan.Zero).ToUnixTimeMilliseconds(),
                p.CachedEntryCount,
                p.CachedFileCount,
                p.ActiveRequests))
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
        var now = DateTime.UtcNow;
        var evicted = _engine.EvictIdleProjects(now);
        var idleDuration = now - _engine.LastActivityUtc;

        if (_engine.ActiveRequests == 0 && (evicted > 0 || (idleDuration >= TimeSpan.FromSeconds(15) && Interlocked.Exchange(ref _trimmedSinceLastActivity, 1) == 0)))
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: false, compacting: true);
        }

        if (_engine.ActiveRequests == 0
            && idleDuration >= TimeSpan.FromSeconds(_idleTimeoutSeconds))
        {
            RequestShutdown();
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

    internal static bool TryParseCheckSettings(string[] args, out CheckCommand.Settings settings, out string? error)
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
        var noSession = false;
        var endOfOptions = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (endOfOptions)
            {
                targets.Add(arg);
                continue;
            }
            if (arg == "--")
            {
                endOfOptions = true;
                continue;
            }
            switch (arg)
            {
                case "--callers": callers = true; break;
                case "--errors-only": errorsOnly = true; break;
                case "--all": all = true; break;
                case "--fresh": fresh = true; break;
                case "--explain": explain = true; break;
                case "-v" or "--verbose": verbose = true; break;
                case "--no-session": noSession = true; break;
                case "--example":
                    if (i + 1 >= args.Length)
                    {
                        settings = new CheckCommand.Settings();
                        error = "Option '--example' requires a value.";
                        return false;
                    }
                    example = args[++i];
                    break;
                case "--line":
                    if (i + 1 >= args.Length)
                    {
                        settings = new CheckCommand.Settings();
                        error = "Option '--line' requires a value.";
                        return false;
                    }
                    line = args[++i];
                    break;
                default:
                    if (arg.StartsWith("--example=", StringComparison.Ordinal))
                        example = arg["--example=".Length..];
                    else if (arg.StartsWith("--line=", StringComparison.Ordinal))
                        line = arg["--line=".Length..];
                    else if (arg.StartsWith('-'))
                    {
                        settings = new CheckCommand.Settings();
                        error = $"Unknown option '{arg}'.";
                        return false;
                    }
                    else
                        targets.Add(arg);
                    break;
            }
        }

        settings = new CheckCommand.Settings
        {
            Targets = [.. targets],
            Callers = callers,
            Example = example,
            Line = line,
            ErrorsOnly = errorsOnly,
            All = all,
            Fresh = fresh,
            Explain = explain,
            Verbose = verbose,
            NoSession = noSession,
        };
        error = null;
        return true;
    }

    private static int ResolveIdleTimeoutSeconds(int? explicitSeconds)
    {
        if (explicitSeconds is { } v and > 0)
            return v;
        if (Environment.GetEnvironmentVariable(SessionEndpoint.IdleSecondsEnvVar) is { Length: > 0 } raw
            && int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
        {
            return parsed;
        }
        return DefaultIdleTimeoutSeconds;
    }

    private void WriteMetaFile()
    {
        try
        {
            var content = $"pid={Environment.ProcessId}\nstarted={_startedAtUnixMs}\nversion={TrulicVersion.Current}\n";
            File.WriteAllText(_endpoint.MetaFilePath, content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void CleanupEndpointFiles()
    {
        try
        {
            if (_endpoint.IsUnixSocket && File.Exists(_endpoint.EndpointAddress))
                File.Delete(_endpoint.EndpointAddress);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        try
        {
            if (File.Exists(_endpoint.MetaFilePath))
                File.Delete(_endpoint.MetaFilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public ValueTask DisposeAsync()
    {
        RequestShutdown();
        _unixListener?.Dispose();
        _shutdownCts.Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed class SyncDisposeWrapper(CheckSessionDaemon daemon) : IDisposable
    {
        public CheckSessionDaemon Daemon => daemon;
        public void Dispose() => daemon.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
