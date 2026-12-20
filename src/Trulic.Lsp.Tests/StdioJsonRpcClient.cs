using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Trulic.Lsp.Tests;

/// <summary>A client of the language server over a pair of streams: it frames JSON-RPC messages, and a request waits
/// for the response with its id while it skips the other messages of the server.</summary>
internal sealed class StdioJsonRpcClient(Stream writeStream, Stream readStream)
{
    private int _nextId;

    public async Task SendNotificationAsync(string method, object? parameters, CancellationToken ct)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", method, @params = parameters });
        await WriteMessageAsync(payload, ct);
    }

    public async Task<JsonElement> SendRequestAsync(string method, object? parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextId);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, method, @params = parameters });
        await WriteMessageAsync(payload, ct);

        while (true)
        {
            using var doc = await ReadMessageAsync(ct);
            var root = doc.RootElement;
            if (root.TryGetProperty("id", out var respId)
                && respId.ValueKind == JsonValueKind.Number
                && respId.GetInt32() == id)
            {
                return root.Clone();
            }
        }
    }

    /// <summary>The raw text of the first <paramref name="method"/> notification whose params satisfy
    /// <paramref name="match"/>; the messages before it are skipped.</summary>
    public async Task<string> WaitForNotificationAsync(string method, Func<JsonElement, bool> match, CancellationToken ct)
    {
        while (true)
        {
            using var doc = await ReadMessageAsync(ct);
            var root = doc.RootElement;
            if (root.TryGetProperty("method", out var name) && name.GetString() == method
                && !root.TryGetProperty("id", out _)
                && root.GetProperty("params") is var parameters && match(parameters))
            {
                return parameters.GetRawText();
            }
        }
    }

    private async Task WriteMessageAsync(byte[] body, CancellationToken ct)
    {
        var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        await writeStream.WriteAsync(header, ct);
        await writeStream.WriteAsync(body, ct);
        await writeStream.FlushAsync(ct);
    }

    private async Task<JsonDocument> ReadMessageAsync(CancellationToken ct)
    {
        var contentLength = -1;
        var lineBytes = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            lineBytes.Clear();
            while (true)
            {
                var read = await readStream.ReadAsync(one, ct);
                if (read == 0) throw new EndOfStreamException("LSP server closed stdout.");
                if (one[0] == '\n') break;
                if (one[0] != '\r') lineBytes.Add(one[0]);
            }
            if (lineBytes.Count == 0)
                break;
            var line = Encoding.ASCII.GetString(lineBytes.ToArray());
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                contentLength = int.Parse(line["Content-Length:".Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
        }

        if (contentLength < 0)
            throw new InvalidDataException("Missing Content-Length header from LSP server.");

        var buffer = new byte[contentLength];
        var offset = 0;
        while (offset < contentLength)
        {
            var read = await readStream.ReadAsync(buffer.AsMemory(offset, contentLength - offset), ct);
            if (read == 0) throw new EndOfStreamException("Truncated LSP payload.");
            offset += read;
        }
        return JsonDocument.Parse(buffer);
    }
}
