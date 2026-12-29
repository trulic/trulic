using System.Buffers.Binary;
using System.Text;

namespace Trulic.Cli.Session;

internal enum SessionMessageKind : byte
{
    CheckRequest = 1,
    StatusRequest = 2,
    StopRequest = 3,
    PingRequest = 4,
    CancelRequest = 5,
    CheckResponse = 10,
    StatusResponse = 11,
    StopResponse = 12,
    PongResponse = 13,
    ErrorResponse = 14,
}

internal sealed record SessionCheckRequest(
    string WorkingDirectory,
    string[] Args,
    int ConsoleWidth,
    bool IsOutputRedirected,
    bool SupportsAnsi,
    bool NoColor,
    bool Unicode);

internal sealed record SessionCheckResponse(
    int ExitCode,
    string StdOut,
    string StdErr);

internal sealed record SessionProjectInfo(
    string RootDirectory,
    long LastAccessUnixMs,
    int CachedEntryCount,
    int CachedFileCount,
    int ActiveRequests);

internal sealed record SessionStatusResponse(
    int Pid,
    long StartedAtUnixMs,
    long WorkingSetBytes,
    long GcHeapBytes,
    string ToolchainVersion,
    int ActiveRequests,
    int IdleTimeoutSeconds,
    IReadOnlyList<SessionProjectInfo> Projects);

internal sealed record SessionStopResponse(
    bool Stopped,
    string Message);

internal sealed record SessionPongResponse(
    int Pid,
    string ToolchainVersion);

/// <summary>
/// Lightweight binary framing for CLI verification session IPC. Keeps the thin client free of
/// JSON reflection or external serializer overhead.
/// </summary>
internal static class SessionProtocol
{
    private const uint Magic = 0x54525301; // "TRS\x01"
    private const int MaxPayloadBytes = 64 * 1024 * 1024;

    public static async Task WriteFrameAsync(
        Stream stream, SessionMessageKind kind, Action<BinaryWriter> writeBody, CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream(256);
        using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write((byte)kind);
            writeBody(writer);
        }

        var payloadLength = (int)ms.Length;
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payloadLength);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(ms.GetBuffer().AsMemory(0, payloadLength), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<(SessionMessageKind Kind, byte[] Payload)?> ReadFrameAsync(
        Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        var read = await ReadExactOrEofAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (!read)
            return null;

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 5 || length > MaxPayloadBytes)
            throw new InvalidDataException($"Invalid session frame length: {length}.");

        var payload = new byte[length];
        if (!await ReadExactOrEofAsync(stream, payload, cancellationToken).ConfigureAwait(false))
            return null;

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0, 4));
        if (magic != Magic)
            throw new InvalidDataException("Session protocol version mismatch.");

        var kind = (SessionMessageKind)payload[4];
        return (kind, payload);
    }

    public static BinaryReader OpenBody(byte[] payload)
    {
        var ms = new MemoryStream(payload, 5, payload.Length - 5, writable: false);
        return new BinaryReader(ms, Encoding.UTF8, leaveOpen: false);
    }

    public static void WriteCheckRequest(BinaryWriter w, SessionCheckRequest req)
    {
        w.Write(req.WorkingDirectory);
        w.Write(req.Args.Length);
        foreach (var arg in req.Args)
            w.Write(arg);
        w.Write(req.ConsoleWidth);
        w.Write(req.IsOutputRedirected);
        w.Write(req.SupportsAnsi);
        w.Write(req.NoColor);
        w.Write(req.Unicode);
    }

    public static SessionCheckRequest ReadCheckRequest(BinaryReader r)
    {
        var cwd = r.ReadString();
        var count = r.ReadInt32();
        if (count < 0 || count > 4096)
            throw new InvalidDataException($"Invalid argument count: {count}.");
        var args = new string[count];
        for (var i = 0; i < count; i++)
            args[i] = r.ReadString();
        var width = r.ReadInt32();
        var redirected = r.ReadBoolean();
        var ansi = r.ReadBoolean();
        var noColor = r.ReadBoolean();
        var unicode = r.ReadBoolean();
        return new SessionCheckRequest(cwd, args, width, redirected, ansi, noColor, unicode);
    }

    public static void WriteCheckResponse(BinaryWriter w, SessionCheckResponse resp)
    {
        w.Write(resp.ExitCode);
        w.Write(resp.StdOut);
        w.Write(resp.StdErr);
    }

    public static SessionCheckResponse ReadCheckResponse(BinaryReader r) =>
        new(r.ReadInt32(), r.ReadString(), r.ReadString());

    public static void WriteStatusResponse(BinaryWriter w, SessionStatusResponse resp)
    {
        w.Write(resp.Pid);
        w.Write(resp.StartedAtUnixMs);
        w.Write(resp.WorkingSetBytes);
        w.Write(resp.GcHeapBytes);
        w.Write(resp.ToolchainVersion);
        w.Write(resp.ActiveRequests);
        w.Write(resp.IdleTimeoutSeconds);
        w.Write(resp.Projects.Count);
        foreach (var p in resp.Projects)
        {
            w.Write(p.RootDirectory);
            w.Write(p.LastAccessUnixMs);
            w.Write(p.CachedEntryCount);
            w.Write(p.CachedFileCount);
            w.Write(p.ActiveRequests);
        }
    }

    public static SessionStatusResponse ReadStatusResponse(BinaryReader r)
    {
        var pid = r.ReadInt32();
        var started = r.ReadInt64();
        var ws = r.ReadInt64();
        var heap = r.ReadInt64();
        var version = r.ReadString();
        var active = r.ReadInt32();
        var idle = r.ReadInt32();
        var count = r.ReadInt32();
        if (count < 0 || count > 4096)
            throw new InvalidDataException($"Invalid project count: {count}.");
        var projects = new List<SessionProjectInfo>(count);
        for (var i = 0; i < count; i++)
        {
            projects.Add(new SessionProjectInfo(
                r.ReadString(), r.ReadInt64(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32()));
        }
        return new SessionStatusResponse(pid, started, ws, heap, version, active, idle, projects);
    }

    public static void WriteStopResponse(BinaryWriter w, SessionStopResponse resp)
    {
        w.Write(resp.Stopped);
        w.Write(resp.Message);
    }

    public static SessionStopResponse ReadStopResponse(BinaryReader r) =>
        new(r.ReadBoolean(), r.ReadString());

    public static void WritePongResponse(BinaryWriter w, SessionPongResponse resp)
    {
        w.Write(resp.Pid);
        w.Write(resp.ToolchainVersion);
    }

    public static SessionPongResponse ReadPongResponse(BinaryReader r) =>
        new(r.ReadInt32(), r.ReadString());

    private static async Task<bool> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
            if (n == 0)
                return false;
            total += n;
        }
        return true;
    }
}
