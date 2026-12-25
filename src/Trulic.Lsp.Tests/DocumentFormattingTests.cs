using System.IO;
using System.IO.Pipelines;
using System.Text.Json;
using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Compiler.Config;
using Trulic.Lsp.Handlers;

namespace Trulic.Lsp.Tests;

/// <summary>Format Document writes the canonical layout of the client's current text with the settings of the
/// project, and nothing that <c>trulic compile fix</c> adds. It leaves a document that it cannot format safely, and an
/// edit planned on a text that has changed, untouched.</summary>
public sealed class DocumentFormattingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-lsp-format-" + Guid.NewGuid().ToString("N"));

    public DocumentFormattingTests()
    {
        Directory.CreateDirectory(_root);
        // Settings that differ from the defaults, so a format with the defaults or the client's options fails.
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "formatting": { "indentStyle": "spaces2", "lineWidth": 80 } }""");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // The `_` arm has no row, so `trulic compile fix` adds `(1) == ___` to the block.
    private const string Shipping = """
        module Fees.Shipping

        // Rates in whole kilograms.
        pure Fee(kg:Integer):Integer {
            return match kg {
                0 => 0
                _ =>   kg * 2 // per kilogram
            }

            verify "empty" { (0) == 0 }
        }

        """;

    private const string ShippingFormatted = """
        module Fees.Shipping

        // Rates in whole kilograms.
        pure Fee(kg: Integer): Integer {
          return match kg {
            0 => 0
            _ => kg * 2  // per kilogram
          }

          verify "empty" { (0) == 0 }
        }

        """;

    private const string Handling = """
        module Fees.Handling

        pure Handling(rush:Boolean):Integer {
            return rush ? 10 : 0

            verify "rush" { (true) == 10
            }
        }

        """;

    private const string HandlingFormatted = """
        module Fees.Handling

        pure Handling(rush: Boolean): Integer {
          return rush ? 10 : 0

          verify "rush" { (true) == 10 }
        }

        """;

    private string Write(string name, string source)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, source.ReplaceLineEndings("\n"));
        return TrulicWorkspace.PathToUri(path);
    }

    private TrulicWorkspace OpenWorkspace()
    {
        var configPath = Path.Combine(_root, "trulic.json");
        var (config, _) = TrulicProjectConfigLoader.Load(configPath);
        var workspace = new TrulicWorkspace { WorkspaceFolder = _root, ProjectConfig = config };
        workspace.InitializeRoot(_root, config.Exclude, configPath);
        return workspace;
    }

    private static Task<TextEditContainer?> FormatAsync(TrulicWorkspace workspace, string uri) =>
        new TrulicDocumentFormattingHandler(workspace).Handle(
            new DocumentFormattingParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(uri) },
                Options = new FormattingOptions { TabSize = 8, InsertSpaces = false },
            },
            CancellationToken.None);

    private static void AssertReplacesWholeText(TextEditContainer? edits, string text, string expected)
    {
        var edit = Assert.Single(edits!);
        Assert.Equal(TrulicRefactorCommandHandler.WholeDocumentRange(text), edit.Range);
        Assert.Equal(expected.ReplaceLineEndings("\n"), edit.NewText);
    }

    [Fact]
    public async Task EachDirtyDocument_GetsTheLayoutOfItsUnsavedText_AndASecondFormatChangesNothing()
    {
        var shipping = Write("Shipping.trulic", "module Fees.Shipping\n");
        var handling = Write("Handling.trulic", "module Fees.Handling\n");
        var workspace = OpenWorkspace();
        workspace.OpenDocument(shipping, "module Fees.Shipping\n", version: 1);
        workspace.OpenDocument(handling, "module Fees.Handling\n", version: 1);
        // The edits arrive before their analysis runs, as the sync handler delays it.
        var shippingText = Shipping.ReplaceLineEndings("\n");
        var handlingText = Handling.ReplaceLineEndings("\n");
        workspace.ReceiveText(shipping, shippingText, 2);
        workspace.ReceiveText(handling, handlingText, 2);

        AssertReplacesWholeText(await FormatAsync(workspace, shipping), shippingText, ShippingFormatted);
        AssertReplacesWholeText(await FormatAsync(workspace, handling), handlingText, HandlingFormatted);

        workspace.ReceiveText(shipping, ShippingFormatted.ReplaceLineEndings("\n"), 3);
        Assert.Null(await FormatAsync(workspace, shipping));
        Assert.Equal("module Fees.Shipping\n", File.ReadAllText(TrulicWorkspace.UriToPath(shipping)!));
        Assert.Equal("module Fees.Handling\n", File.ReadAllText(TrulicWorkspace.UriToPath(handling)!));
    }

    /// <summary>A function whose verification is still before its body (TRULIC2212) keeps it there: moving it is a
    /// fix of <c>trulic compile fix</c>, not a layout.</summary>
    [Fact]
    public async Task VerificationBeforeTheBody_StaysWhereItIs()
    {
        const string source = "module M\n\npure F(n:Integer):Integer\n    verify \"same\" { (1) == 1 }\n{\n    return n\n}\n";
        var uri = Write("M.trulic", source);
        var workspace = OpenWorkspace();
        workspace.OpenDocument(uri, source, version: 1);

        AssertReplacesWholeText(
            await FormatAsync(workspace, uri),
            source,
            "module M\n\npure F(n: Integer): Integer\n  verify \"same\" { (1) == 1 }\n{\n  return n\n}\n");
    }

    public static TheoryData<string, string> Untouched => new()
    {
        { "incomplete", "module M\n\npure F(n: Integer): Integer {\n    return n +\n}\n" },
        { "comment it would drop", "module M\n\npure F(xs: List<Integer>): Integer {\n    return xs\n        .take(1) // the first\n        .sum(x => x)\n}\n" },
        { "canonical", "module M\n\npure F(n: Integer): Integer {\n  return n\n}\n" },
    };

    [Theory]
    [MemberData(nameof(Untouched))]
    public async Task ADocumentItCannotFormatSafely_OrThatIsCanonical_GetsNoEdit(string why, string source)
    {
        _ = why;
        var uri = Write("M.trulic", source);
        var workspace = OpenWorkspace();
        workspace.OpenDocument(uri, source, version: 1);

        Assert.Null(await FormatAsync(workspace, uri));
    }

    [Fact]
    public async Task AClosedDocument_GetsNoEdit()
    {
        var uri = Write("Shipping.trulic", Shipping);
        var workspace = OpenWorkspace();

        Assert.Null(await FormatAsync(workspace, uri));
    }

    [Fact]
    public async Task AnEditPlannedOnAnOlderText_IsDropped()
    {
        var shippingText = Shipping.ReplaceLineEndings("\n");
        var uri = Write("Shipping.trulic", shippingText);
        var workspace = OpenWorkspace();
        workspace.OpenDocument(uri, shippingText, version: 1);
        var edited = shippingText.Replace("kg * 2", "kg * 3", StringComparison.Ordinal);
        workspace.AfterRead = _ =>
        {
            workspace.AfterRead = null;
            workspace.ReceiveText(uri, edited, 2);
        };

        Assert.Null(await FormatAsync(workspace, uri));
        AssertReplacesWholeText(
            await FormatAsync(workspace, uri),
            edited,
            ShippingFormatted.Replace("kg * 2", "kg * 3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnOlderVersion_DoesNotReplaceTheLatestText()
    {
        var shippingText = Shipping.ReplaceLineEndings("\n");
        var uri = Write("Shipping.trulic", shippingText);
        var workspace = OpenWorkspace();
        workspace.OpenDocument(uri, shippingText, version: 3);
        workspace.UpdateDocument(uri, "module Fees.Shipping\n", version: 2);

        AssertReplacesWholeText(await FormatAsync(workspace, uri), shippingText, ShippingFormatted);
    }

    /// <summary>The server over stdio: it advertises the formatter, and a format request that follows an edit at once
    /// formats that edit, before the delayed analysis has read it. The files on disk do not change.</summary>
    [Fact]
    public async Task StdioLanguageServer_FormatsTheUnsavedTextOfEachDocument_AndWritesNoFile()
    {
        var shipping = Write("Shipping.trulic", "module Fees.Shipping\n");
        var handling = Write("Handling.trulic", "module Fees.Handling\n");
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var serverTask = TrulicLanguageServer.StartAsync(
            clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream(), cts.Token);
        var rpc = new StdioJsonRpcClient(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream());
        try
        {
            var initialize = await rpc.SendRequestAsync("initialize", new
            {
                processId = Environment.ProcessId,
                rootUri = TrulicWorkspace.PathToUri(_root),
                capabilities = new { textDocument = new { formatting = new { dynamicRegistration = false } } },
            }, cts.Token);
            Assert.Equal(
                JsonValueKind.Object,
                initialize.GetProperty("result").GetProperty("capabilities").GetProperty("documentFormattingProvider").ValueKind);
            await rpc.SendNotificationAsync("initialized", new { }, cts.Token);
            foreach (var (uri, text) in new[] { (shipping, "module Fees.Shipping\n"), (handling, "module Fees.Handling\n") })
            {
                await rpc.SendNotificationAsync("textDocument/didOpen", new
                {
                    textDocument = new { uri, languageId = "trulic", version = 1, text },
                }, cts.Token);
            }

            async Task<JsonElement> ChangeAndFormatAsync(string uri, int version, string text)
            {
                await rpc.SendNotificationAsync("textDocument/didChange", new
                {
                    textDocument = new { uri, version },
                    contentChanges = new[] { new { text = text.ReplaceLineEndings("\n") } },
                }, cts.Token);
                return (await rpc.SendRequestAsync("textDocument/formatting", new
                {
                    textDocument = new { uri },
                    options = new { tabSize = 8, insertSpaces = false },
                }, cts.Token)).GetProperty("result");
            }

            var shippingEdits = await ChangeAndFormatAsync(shipping, 2, Shipping);
            var handlingEdits = await ChangeAndFormatAsync(handling, 2, Handling);
            var again = await ChangeAndFormatAsync(shipping, 3, ShippingFormatted);

            AssertWholeTextEdit(shippingEdits, Shipping, ShippingFormatted);
            AssertWholeTextEdit(handlingEdits, Handling, HandlingFormatted);
            Assert.Equal(JsonValueKind.Null, again.ValueKind);
            Assert.Equal(
                ["Handling.trulic", "Shipping.trulic"],
                Directory.GetFiles(_root, "*.trulic", SearchOption.AllDirectories).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.Equal("module Fees.Shipping\n", File.ReadAllText(TrulicWorkspace.UriToPath(shipping)!));
            Assert.Equal("module Fees.Handling\n", File.ReadAllText(TrulicWorkspace.UriToPath(handling)!));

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

    private static void AssertWholeTextEdit(JsonElement edits, string text, string expected)
    {
        var edit = Assert.Single(edits.EnumerateArray().ToList());
        var range = TrulicRefactorCommandHandler.WholeDocumentRange(text.ReplaceLineEndings("\n"));
        var start = edit.GetProperty("range").GetProperty("start");
        var end = edit.GetProperty("range").GetProperty("end");
        Assert.Equal(
            (range.Start.Line, range.Start.Character, range.End.Line, range.End.Character),
            (start.GetProperty("line").GetInt32(), start.GetProperty("character").GetInt32(),
                end.GetProperty("line").GetInt32(), end.GetProperty("character").GetInt32()));
        Assert.Equal(expected.ReplaceLineEndings("\n"), edit.GetProperty("newText").GetString());
    }
}
