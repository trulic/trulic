using System.IO.Pipelines;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OmniSharp.Extensions.LanguageServer.Protocol.Serialization;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Server;
using Trulic.Lsp.Refactoring;
using Trulic.Lsp.Verification;
using Trulic.Testing;

namespace Trulic.Lsp.Tests;

/// <summary>
/// What the SERVER writes for <c>trulic/liveDecorations</c>, taken off the
/// wire: a real <see cref="LanguageServer"/> over a pipe pair, handshaken,
/// then handed the payload through the production publisher
/// (<c>LanguageServerLiveDecorationPublisher</c>, the one adapter
/// <c>TrulicLanguageServer</c> registers).
///
/// <para>It exists because the two wire pins beside it cannot serialize the way
/// production does without starting a server, and a pin that guesses at a
/// serializer is not a pin. It establishes what they rest on: the notification
/// is camelCased on the wire, and the server's own serializer answers
/// byte-for-byte what a <see cref="LspSerializer"/> the test constructs
/// answers — for BOTH payload types, since the two pins cover two.</para>
///
/// <para>Two bounds, stated because the assertions do not reach them.</para>
///
/// <para>The container here is the library's default. This starts
/// <c>LanguageServer.From</c> with input, output and the two lifecycle hooks;
/// it does not run the options block in <c>TrulicLanguageServer.StartAsync</c>,
/// which registers three services and fourteen handlers. That block is reachable
/// only through <c>StartAsync</c>, which owns the server for its lifetime and
/// hands back no facade, so running it from a test would take a seam in
/// <c>src/Trulic.Lsp</c> that does not exist. The two agree today because
/// neither configures a serializer — but <c>LanguageServerOptions</c> exposes
/// <c>WithSerializer</c> and a settable <c>Serializer</c>, so a serializer added
/// to Trulic's options would reach production and redden nothing here.</para>
///
/// <para>The serializer comparison is over two payload TYPES, not over the
/// serializer's configuration. A converter registered for some third type stays
/// invisible to it.</para>
/// </summary>
[Collection(LspWireGroup.Name)]
public class LspWireProvenanceTests
{
    private static LiveDecorationsParams Decorations() => new(
        "file:///ws/A.trulic",
        [new LiveDecoration("One_one", "file:///ws/A.trulic", "Probe.One", 4, 18, LiveDecorationState.Verified)]);

    private static TrulicReferencesResponse References() => new(
        "Money",
        "Type",
        "Refs.Lib",
        "",
        new TrulicReferenceDto("file:///ws/Lib.trulic", 2, 5, 5, "Definition"),
        [new TrulicReferenceDto("file:///ws/App.trulic", 9, 12, 5, "TypePosition")]);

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
            })).WaitAsync(Budget);

        try
        {
            await handshake.WaitAsync(Budget);
            await started.Task.WaitAsync(Budget);

            // The serializer comes from the server's own container, and is not
            // the process-global singleton. The pins beside this one must not
            // reach for that singleton: two classes holding it at once get the
            // wrong naming strategy out of it.
            var production = (OmniSharp.Extensions.JsonRpc.ISerializer)
                server.Services.GetService(typeof(OmniSharp.Extensions.JsonRpc.ISerializer))!;
            Assert.IsType<LspSerializer>(production);
            Assert.NotSame(LspSerializer.Instance, production);

            await DrainAsync(serverToClient.Reader);
            new LanguageServerLiveDecorationPublisher(server, new TrulicWorkspace()).Publish(Decorations());
            var wire = await ReadUntilAsync(serverToClient.Reader, "trulic/liveDecorations");

            Assert.Contains(
                """
                {"jsonrpc":"2.0","method":"trulic/liveDecorations","params":{"uri":"file:///ws/A.trulic","decorations":[{"entryName":"One_one","sourceFile":"file:///ws/A.trulic","targetFunction":"Probe.One","line":4,"column":18,"state":"Verified","shortMessage":null,"expected":null,"actual":null,"trace":null}]}}
                """.Trim(),
                wire,
                StringComparison.Ordinal);

            // What licenses the two cheap pins, taken on each payload type one
            // of them asserts: a serializer the test constructs answers what
            // the server's does. `trulic/references` travels as a RESPONSE to a
            // client request, which no handler here can produce, so its half is
            // taken at the serializer rather than off the wire.
            var local = new LspSerializer();
            Assert.Equal(production.SerializeObject(Decorations()), local.SerializeObject(Decorations()));
            Assert.Equal(production.SerializeObject(References()), local.SerializeObject(References()));
            Assert.Contains("\"references\":", production.SerializeObject(References()), StringComparison.Ordinal);
        }
        finally
        {
            server.Dispose();
            await clientToServer.Writer.CompleteAsync();
            await serverToClient.Writer.CompleteAsync();
        }
    }

    private static readonly TimeSpan Budget = HangGuard.Bound;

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
        var deadline = System.DateTime.UtcNow + Budget;
        while (!condition() && System.DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.True(condition(), "The server did not reach the expected state within the budget.");
    }

    private static async Task<string> ReadUntilAsync(PipeReader reader, string marker)
    {
        var sb = new StringBuilder();
        var deadline = System.DateTime.UtcNow + Budget;
        while (!sb.ToString().Contains(marker, StringComparison.Ordinal) && System.DateTime.UtcNow < deadline)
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
}

/// <summary>
/// Serializer-touching classes run one at a time. A process-global serializer
/// reached from two classes at once answers with the wrong naming strategy
/// under contention, and the wrong strategy here is the one the extension
/// reads — so the failure reads as the defect being fixed.
/// <c>ConfigSeverityOverrideWireTests</c> touches no serializer and is not a
/// member.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LspWireGroup
{
    public const string Name = "LspWire";
}
