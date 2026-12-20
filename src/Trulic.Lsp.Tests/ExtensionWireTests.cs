using System.IO;
using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol.Serialization;
using Trulic.Lsp.Refactoring;
using Trulic.Lsp.Verification;
using Trulic.Testing;

namespace Trulic.Lsp.Tests;

/// <summary>
/// The two custom payloads that the VS Code extension reads: <c>trulic/liveDecorations</c> and the response of
/// <c>trulic/references</c>. Both travel in camelCase, with <c>null</c> for an absent value, and a live decoration
/// carries its state by name. <see cref="LspWireProvenanceTests"/> shows that a serializer the test constructs writes
/// what the server writes.
/// </summary>
[Collection(LspWireGroup.Name)]
public sealed class ExtensionWireTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-lsp-wire-" + Guid.NewGuid().ToString("N"));

    public ExtensionWireTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static LiveDecorationsParams EveryState() => new(
        "file:///ws/A.trulic",
        Enum.GetValues<LiveDecorationState>()
            .Select((state, i) => new LiveDecoration($"F_{state}", "file:///ws/A.trulic", "M.F", i + 1, 5, state))
            .ToList());

    [Fact]
    public void EachLiveDecorationState_TravelsByItsName()
    {
        var json = new LspSerializer().SerializeObject(EveryState());

        Assert.Equal(
            """{"uri":"file:///ws/A.trulic","decorations":["""
            + string.Join(",", Enum.GetNames<LiveDecorationState>().Select((state, i) =>
                $$"""{"entryName":"F_{{state}}","sourceFile":"file:///ws/A.trulic","targetFunction":"M.F","line":{{i + 1}},"column":5,"state":"{{state}}","shortMessage":null,"expected":null,"actual":null,"trace":null}"""))
            + "]}",
            json);
        Assert.Equal(6, Enum.GetValues<LiveDecorationState>().Length);
    }

    [Fact]
    public void TheReferencesResponse_TravelsInCamelCase()
    {
        var payload = new TrulicReferencesResponse(
            "Money",
            "Type",
            "Refs.Lib",
            "",
            new TrulicReferenceDto("file:///ws/Lib.trulic", 2, 5, 5, "Definition"),
            [new TrulicReferenceDto("file:///ws/App.trulic", 9, 12, 5, "TypePosition")]);

        Assert.Equal(
            """
            {"name":"Money","kind":"Type","module":"Refs.Lib","container":"","definition":{"uri":"file:///ws/Lib.trulic","line":2,"character":5,"length":5,"usage":"Definition"},"references":[{"uri":"file:///ws/App.trulic","line":9,"character":12,"length":5,"usage":"TypePosition"}]}
            """.Trim(),
            new LspSerializer().SerializeObject(payload));
    }

    private const string Calc = """
        module Calc

        tag Secret propagates redacts

        pure Double(n: Integer): Integer {
          return n * 2

          verify "doubles" { (2) == 4 }
        }

        pure Id(n: @Secret Integer): Integer {
          return n

          verify "secret" { (987654) == 987654 }
        }

        """;

    private const string Bill = """
        module Bill

        import Calc { Double }

        pure Quadruple(n: Integer): Integer {
          return Double(Double(n))

          verify "quadruples" { (1) == 4 }
        }

        """;

    /// <summary>
    /// The payloads that a real server sends over stdio, written to the fixture that the extension's tests decode
    /// (<c>vscode-extension/test/fixtures/wire/server-payloads.json</c>): a module whose rows pass, a failed row, its
    /// repair, a failed row of a protected function, the close of the document, a references query with a definition
    /// and uses in two modules, a query on no symbol, and a row in each state.
    /// </summary>
    [Fact]
    public async Task TheServerPayloads_MatchTheFixtureThatTheExtensionDecodes()
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        var calc = Write("Calc.trulic", Calc);
        var bill = Write("Bill.trulic", Bill);
        var root = TrulicWorkspace.PathToUri(_root);
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var serverTask = TrulicLanguageServer.StartAsync(
            clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream(), cts.Token);
        var rpc = new StdioJsonRpcClient(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream());
        var steps = new JsonObject();
        try
        {
            await rpc.SendRequestAsync("initialize", new { processId = Environment.ProcessId, rootUri = root, capabilities = new { } }, cts.Token);
            await rpc.SendNotificationAsync("initialized", new { }, cts.Token);
            await rpc.SendNotificationAsync("textDocument/didOpen", new
            {
                textDocument = new { uri = bill, languageId = "trulic", version = 1, text = Bill.ReplaceLineEndings("\n") },
            }, cts.Token);
            await rpc.SendNotificationAsync("textDocument/didOpen", new
            {
                textDocument = new { uri = calc, languageId = "trulic", version = 1, text = Calc.ReplaceLineEndings("\n") },
            }, cts.Token);

            async Task CaptureAsync(string step, string uri, params (string Entry, string State)[] rows)
            {
                var payload = await rpc.WaitForNotificationAsync(LiveDecorationsMethod.Name, p =>
                    p.GetProperty("uri").GetString() == uri
                    && p.GetProperty("decorations").EnumerateArray()
                        .Select(row => (row.GetProperty("entryName").GetString()!, row.GetProperty("state").GetString()!))
                        .Order()
                        .SequenceEqual(rows.Order()), cts.Token);
                steps[step] = JsonNode.Parse(payload);
            }

            async Task ChangeAsync(int version, string text) =>
                await rpc.SendNotificationAsync("textDocument/didChange", new
                {
                    textDocument = new { uri = calc, version },
                    contentChanges = new[] { new { text = text.ReplaceLineEndings("\n") } },
                }, cts.Token);

            await CaptureAsync("verified", calc, ("Double_doubles", "Verified"), ("Id_secret", "Verified"));
            await ChangeAsync(2, Calc.Replace("(2) == 4", "(2) == 5", StringComparison.Ordinal));
            await CaptureAsync("failed", calc, ("Double_doubles", "Failed"), ("Id_secret", "Verified"));
            await ChangeAsync(3, Calc);
            await CaptureAsync("repaired", calc, ("Double_doubles", "Verified"), ("Id_secret", "Verified"));
            await ChangeAsync(4, Calc.Replace("(987654) == 987654", "(987654) == 987655", StringComparison.Ordinal));
            await CaptureAsync("protectedFailed", calc, ("Double_doubles", "Verified"), ("Id_secret", "Failed"));
            await rpc.SendNotificationAsync("textDocument/didClose", new { textDocument = new { uri = calc } }, cts.Token);
            await CaptureAsync("closed", calc);

            // `Double` in `return Double(Double(n))`, and the blank line after the module line.
            var references = await rpc.SendRequestAsync("trulic/references", new { uri = bill, line = 5, character = 9 }, cts.Token);
            var noSymbol = await rpc.SendRequestAsync("trulic/references", new { uri = bill, line = 1, character = 0 }, cts.Token);

            var fixture = new JsonObject
            {
                ["sources"] = new JsonObject
                {
                    ["file:///ws/Calc.trulic"] = Calc.ReplaceLineEndings("\n"),
                    ["file:///ws/Bill.trulic"] = Bill.ReplaceLineEndings("\n"),
                },
                ["liveDecorations"] = steps,
                ["everyState"] = JsonNode.Parse(new LspSerializer().SerializeObject(EveryState())),
                ["references"] = JsonNode.Parse(references.GetProperty("result").GetRawText()),
                ["noSymbol"] = JsonNode.Parse(noSymbol.GetProperty("result").GetRawText()),
            };
            var text = fixture.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
                .Replace(root + "/", "file:///ws/", StringComparison.Ordinal);
            GoldenFile.AssertMatches(
                Path.Combine(TestRepo.RepoRoot(), "vscode-extension", "test", "fixtures", "wire", "server-payloads.json"),
                text,
                "The payloads of trulic/liveDecorations or trulic/references changed; the extension's tests decode this fixture.");

            await rpc.SendRequestAsync("shutdown", new { }, cts.Token);
            await rpc.SendNotificationAsync("exit", new { }, cts.Token);
            await clientToServer.Writer.CompleteAsync();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await cts.CancelAsync();
            await clientToServer.Writer.CompleteAsync();
            await serverToClient.Reader.CompleteAsync();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch { /* expected on cancel */ }
        }
    }

    private string Write(string name, string source)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, source.ReplaceLineEndings("\n"));
        return TrulicWorkspace.PathToUri(path);
    }
}
