using System.IO.Pipelines;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using OmniSharp.Extensions.LanguageServer.Protocol.Serialization;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Server;
using Trulic.Lsp.Verification;

namespace Trulic.Lsp.Tests;

/// <summary>
/// What the SERVER actually writes for <c>trulic/liveDecorations</c>, taken
/// off the wire: a real <see cref="LanguageServer"/> over a pipe pair,
/// handshaken, then handed the payload through the production publisher
/// (<c>LanguageServerLiveDecorationPublisher</c>, the one adapter
/// <c>TrulicLanguageServer</c> registers).
///
/// <para>This class exists because the two wire pins beside it cannot serialize
/// the way production does without starting a server, and a pin that guesses at
/// a serializer is not a pin. It establishes two things they then rely on: the
/// notification really is camelCased on the wire, and a
/// <see cref="LspSerializer"/> the test constructs answers byte-for-byte the
/// same as the one the server resolves from its own container. With both, the
/// cheap per-test assertions in <see cref="LiveDecorationsWireTests"/> and
/// <see cref="TrulicReferencesWireTests"/> are the production shape rather than
/// a proxy for it.</para>
///
/// <para>The server's serializer is NOT <see cref="LspSerializer.Instance"/> —
/// the container builds its own — which is asserted below, because the pins
/// used that process-global singleton until this class measured it. Two
/// classes serializing through one shared instance raced its lazy
/// configuration and occasionally emitted PascalCase, which is the shape the
/// extension reads, so the flake's red read as "the wire mismatch is fixed".
/// A turnstile that intermittently invents its own retirement is worse than
/// no turnstile.</para>
/// </summary>
[Collection(LspWireGroup.Name)]
public class LspWireProvenanceTests
{
    private static LiveDecorationsParams Payload() => new(
        "file:///ws/A.trulic",
        [new LiveDecoration("One_one", "file:///ws/A.trulic", "Probe.One", 4, 18, LiveDecorationState.Verified)]);

    [Fact]
    public async Task TheServerSendsLiveDecorations_InCamelCase_ThroughItsOwnSerializer()
    {
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        var started = new TaskCompletionSource();
        ILanguageServer? initialized = null;

        var handshake = Task.Run(async () =>
        {
            await SendAsync(
                clientToServer.Writer,
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"processId":null,"rootUri":null,"capabilities":{}}}""");
            await WaitForAsync(() => initialized is not null);
            await SendAsync(
                clientToServer.Writer,
                """{"jsonrpc":"2.0","method":"initialized","params":{}}""");
        });

        var server = await LanguageServer.From(options => options
            .WithInput(clientToServer.Reader)
            .WithOutput(serverToClient.Writer)
            .OnInitialize((s, _, _) =>
            {
                initialized = s;
                return Task.CompletedTask;
            })
            .OnStarted((_, _) =>
            {
                started.TrySetResult();
                return Task.CompletedTask;
            })).WaitAsync(Timeout);

        await handshake.WaitAsync(Timeout);
        await started.Task.WaitAsync(Timeout);

        // The server's serializer comes from its own container and is not the
        // process-global singleton. Both facts matter: the first is what makes
        // this the production seam, the second is what made the old pins racy.
        var production = (OmniSharp.Extensions.JsonRpc.ISerializer)
            server.Services.GetService(typeof(OmniSharp.Extensions.JsonRpc.ISerializer))!;
        Assert.IsType<LspSerializer>(production);
        Assert.NotSame(LspSerializer.Instance, production);

        await DrainAsync(serverToClient.Reader);
        new LanguageServerLiveDecorationPublisher(server).Publish(Payload());
        var wire = await ReadUntilAsync(serverToClient.Reader, "trulic/liveDecorations");

        Assert.Contains(
            """
            {"jsonrpc":"2.0","method":"trulic/liveDecorations","params":{"uri":"file:///ws/A.trulic","decorations":[{"entryName":"One_one","sourceFile":"file:///ws/A.trulic","targetFunction":"Probe.One","line":4,"column":18,"state":2,"shortMessage":null,"expected":null,"actual":null,"trace":null}]}}
            """.Trim(),
            wire,
            StringComparison.Ordinal);

        // What licenses the two cheap pins: a serializer the test constructs
        // answers exactly what the server's does, so their assertions are the
        // production shape and not a guess at it.
        Assert.Equal(production.SerializeObject(Payload()), new LspSerializer().SerializeObject(Payload()));
    }

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

#pragma warning disable VSTHRD200, CA2008
    private static async Task SendAsync(PipeWriter writer, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        await writer.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
        await writer.WriteAsync(body);
        await writer.FlushAsync();
    }

    /// <summary>Polls rather than sleeping a guessed interval, so the only way
    /// to fail here is a server that never gets there.</summary>
    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.True(condition(), "The server did not reach the expected state within the timeout.");
    }

    private static async Task<string> ReadUntilAsync(PipeReader reader, string marker)
    {
        var sb = new StringBuilder();
        var deadline = DateTime.UtcNow + Timeout;
        while (!sb.ToString().Contains(marker, StringComparison.Ordinal) && DateTime.UtcNow < deadline)
            sb.Append(await DrainAsync(reader));
        var text = sb.ToString();
        Assert.Contains(marker, text, StringComparison.Ordinal);
        return text;
    }

    private static async Task<string> DrainAsync(PipeReader reader)
    {
        var sb = new StringBuilder();
        while (true)
        {
            ReadResult result;
            using var budget = new CancellationTokenSource(200);
            try { result = await reader.ReadAsync(budget.Token); }
            catch (OperationCanceledException) { break; }

            if (result.Buffer.Length == 0)
            {
                reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
                break;
            }

            foreach (var segment in result.Buffer)
                sb.Append(Encoding.UTF8.GetString(segment.Span));
            reader.AdvanceTo(result.Buffer.End);
            if (result.IsCompleted) break;
        }
        return sb.ToString();
    }
#pragma warning restore VSTHRD200, CA2008
}

/// <summary>
/// The three wire classes share no state now that none of them touches
/// <see cref="LspSerializer.Instance"/>, and this collection keeps it that
/// way: if one of them ever reaches for process-global serializer
/// configuration again, they will not be running concurrently when it does.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LspWireGroup
{
    public const string Name = "LspWire";
}
