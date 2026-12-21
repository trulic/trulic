using System.IO.Pipelines;
using System.Text.Json;
using Trulic.Lsp.Handlers;

namespace Trulic.Lsp.Tests;

/// <summary>Completion and signature help at the cursor of the client's latest text, as an author types a call or a
/// verify row (#1876). <c>$$</c> marks the cursor.</summary>
public class EditorHelpTests
{
    private const string Uri = "file:///Shipping.trulic";

    private const string Shipping = """
        module Dx.Shipping

        /// The charge for one parcel.
        private pure Charge(kg: Integer, rush: Boolean): Integer {
            return rush ? kg + 10 : kg

            verify "rates" {
                (kg: 2, rush: true) == 12
                (kg: 3, rush: false) == 3
            }
        }

        pure Price(kg: Integer, rush: Boolean): Integer {
            return Charge($$

            verify "rates" {
                (kg: 2, rush: true) == 12
            }
        }
        """;

    private const string Clock = """
        module Dx.Clock

        contextual Due(fixedDate: Boolean, days: Integer): Instant
          using [Moment]
        {
          return Moment

          verify "due" {
            ROW
          }
        }

        contextual Later(days: Integer): Instant
          using [Moment]
        {
          return CALL

          verify "later" {
            (1) == "2026-01-01T00:00:00Z"
          }
        }
        """;

    private static (TrulicWorkspace Workspace, int Line, int Column) Open(string marked, string uri = Uri)
    {
        var (text, line, column) = Cursor(marked);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, text, version: 1);
        return (workspace, line, column);
    }

    private static (string Text, int Line, int Column) Cursor(string marked)
    {
        var offset = marked.IndexOf("$$", StringComparison.Ordinal);
        Assert.True(offset >= 0, "The source marks no cursor.");
        var before = marked[..offset];
        var line = before.Count(c => c == '\n') + 1;
        var column = offset - (before.LastIndexOf('\n') + 1) + 1;
        return (marked.Remove(offset, 2), line, column);
    }

    private static List<string> Ordered(IReadOnlyList<CompletionItem> items) =>
        [.. items.OrderBy(item => item.Rank).ThenBy(item => item.Label, StringComparer.Ordinal).Select(item => item.Label)];

    private static IReadOnlyList<CompletionItem> Complete(string marked, string uri = Uri)
    {
        var (workspace, line, column) = Open(marked, uri);
        return CompletionProvider.GetCompletions(workspace, uri, line, column);
    }

    private static SignatureHelpResult? Signature(string marked)
    {
        var (workspace, line, column) = Open(marked);
        return SignatureHelpProvider.GetSignatureHelp(workspace, Uri, line, column, CancellationToken.None);
    }

    private static string? ActiveName(SignatureHelpResult help) =>
        help.ActiveParameter is { } active
            ? help.Label[help.Parameters[active].Start..help.Parameters[active].End]
            : null;

    [Fact]
    public void An_Open_Call_Offers_Compatible_Values_Then_Its_Labels()
    {
        var items = Complete(Shipping);

        Assert.Equal(["Charge", "Price", "kg", "kg:", "rush:", "rush"], Ordered(items).Take(6));
        Assert.Equal("kg: ", Assert.Single(items, item => item.Label == "kg:").InsertText);
        Assert.DoesNotContain(items, item => item.Label is "module" or "shape" or "import" or "let" or "return");
    }

    [Fact]
    public void An_Open_Call_Shows_Its_Signature_And_The_First_Parameter()
    {
        var help = Signature(Shipping);

        Assert.NotNull(help);
        Assert.Equal("Charge(kg: Integer, rush: Boolean): Integer", help.Label);
        Assert.Equal([(7, 18), (20, 33)], help.Parameters);
        Assert.Equal("kg: Integer", ActiveName(help));
        Assert.Equal("The charge for one parcel.", help.Documentation?.Trim());
    }

    [Theory]
    [InlineData("Charge(kg, $$", "rush: Boolean", new[] { "rush:" })]
    [InlineData("Charge(rush: rush, $$", "kg: Integer", new[] { "kg:" })]
    [InlineData("Charge(rush: $$", "rush: Boolean", null)]
    [InlineData("Charge(kg, Charge($$), true)", "kg: Integer", new[] { "kg:", "rush:" })]
    public void A_Call_Follows_Positions_Reordered_Labels_And_Nested_Calls(string call, string active, string[]? labels)
    {
        var source = Shipping.Replace("Charge($$", call, StringComparison.Ordinal);

        Assert.Equal(active, ActiveName(Signature(source)!));
        var items = Complete(source);
        var offered = items.Where(item => item.Rank == CompletionRank.Label).Select(item => item.Label).Order().ToList();
        Assert.Equal(labels ?? [], offered);
    }

    [Fact]
    public void After_A_Label_Only_The_Remaining_Labels_Fit()
    {
        var items = Complete(Shipping.Replace("Charge($$", "Charge(rush: rush, $$", StringComparison.Ordinal));

        Assert.Equal(["kg:"], items.Select(item => item.Label));
    }

    [Fact]
    public void After_A_Labels_Colon_The_Values_Of_That_Parameter_Come_First()
    {
        var items = Complete(Shipping.Replace("Charge($$", "Charge(rush: $$", StringComparison.Ordinal));

        Assert.Equal(["false", "rush", "true", "kg"], Ordered(items).Take(4));
    }

    [Fact]
    public void A_Verify_Row_Offers_The_Labels_It_Has_Not_Used()
    {
        var source = Shipping
            .Replace("return Charge($$", "return Charge(kg, rush)", StringComparison.Ordinal)
            .Replace("(kg: 2, rush: true) == 12\n    }\n}", "(kg: 2, $$\n    }\n}", StringComparison.Ordinal);

        Assert.Equal(["rush:"], Complete(source).Select(item => item.Label));
        var help = Signature(source)!;
        Assert.Equal("Price(kg: Integer, rush: Boolean): Integer", help.Label);
        Assert.Equal("rush: Boolean", ActiveName(help));
    }

    [Fact]
    public void A_Row_And_An_It_Call_Offer_Capabilities_And_A_Call_Does_Not()
    {
        var row = Clock.Replace("ROW", "(true, $$) == \"2026-01-01T00:00:00Z\"", StringComparison.Ordinal)
            .Replace("CALL", "Due(true, days)", StringComparison.Ordinal);
        var subject = Clock.Replace("ROW", "(true, 1) == it(false, $$)", StringComparison.Ordinal)
            .Replace("CALL", "Due(true, days)", StringComparison.Ordinal);
        var call = Clock.Replace("ROW", "(true, 1) == \"2026-01-02T00:00:00Z\"", StringComparison.Ordinal)
            .Replace("CALL", "Due(true, $$", StringComparison.Ordinal);

        Assert.Equal(["Moment:", "days:"], Labels(row));
        Assert.Equal(["Moment:"], Labels(subject));
        Assert.Equal(["days:"], Labels(call));
        Assert.Equal("Due(fixedDate: Boolean, days: Integer, Moment: Instant): Instant", Signature(row)!.Label);
        Assert.Equal("days: Integer", ActiveName(Signature(subject)!));
        Assert.Equal("Due(fixedDate: Boolean, days: Integer): Instant", Signature(call)!.Label);

        static List<string> Labels(string source) =>
            [.. Complete(source).Where(item => item.Rank == CompletionRank.Label).Select(item => item.Label).Order(StringComparer.Ordinal)];
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Help_Allocations_Stay_Local_When_Unrelated_Modules_Grow(bool completion)
    {
        var (workspace, line, column) = Open(Shipping);
        var small = Allocated();
        for (var i = 0; i < 16; i++)
            workspace.OpenDocument($"file:///Other{i}.trulic", $"module Dx.Other{i}\n"
                + "pure Other(n: Integer): Integer { return n + 1\n verify \"one\" { (0) == 1 }\n}");

        var large = Allocated();
        Assert.True(large < 3 * small, $"Help allocated {small} bytes alone and {large} bytes with unrelated modules.");

        long Allocated()
        {
            Request();
            var before = GC.GetAllocatedBytesForCurrentThread();
            Request();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        void Request()
        {
            if (completion)
            {
                var items = CompletionProvider.GetCompletions(workspace, Uri, line, column);
                Assert.Equal(["kg:", "rush:"], items.Where(item => item.Rank == CompletionRank.Label).Select(item => item.Label));
            }
            else
            {
                var help = SignatureHelpProvider.GetSignatureHelp(workspace, Uri, line, column, CancellationToken.None);
                Assert.Equal("Charge(kg: Integer, rush: Boolean): Integer", help?.Label);
            }
        }
    }

    [Fact]
    public void An_Imported_Function_Shows_Its_Own_Parameters()
    {
        const string rates = """
            module Dx.Rates

            pure Charge(kg: Integer, rush: Boolean): Integer {
                return rush ? kg + 10 : kg

                verify "rates" {
                    (kg: 2, rush: true) == 12
                    (kg: 3, rush: false) == 3
                }
            }
            """;
        const string consumer = """
            module Dx.Consumer

            import Dx.Rates { Charge }

            pure Quote(weight: Integer): Integer {
                return Charge(rush: true, $$

                verify "quote" {
                    (2) == 12
                }
            }
            """;
        var (text, line, column) = Cursor(consumer);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///Rates.trulic", rates, version: 1);
        workspace.OpenDocument("file:///Consumer.trulic", text, version: 1);

        var items = CompletionProvider.GetCompletions(workspace, "file:///Consumer.trulic", line, column);
        var help = SignatureHelpProvider.GetSignatureHelp(workspace, "file:///Consumer.trulic", line, column, CancellationToken.None)!;

        Assert.Equal(["kg:"], items.Select(item => item.Label));
        Assert.Equal("Charge(kg: Integer, rush: Boolean): Integer", help.Label);
        Assert.Equal("kg: Integer", ActiveName(help));
    }

    /// <summary>The client renames a parameter and leaves a call open. The delayed analysis has not read either
    /// change, and help still follows the text the client holds.</summary>
    [Fact]
    public void Help_Reads_The_Unsaved_Text_After_A_Rename()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Shipping.Replace("Charge($$", "Charge(kg, rush)", StringComparison.Ordinal), version: 1);
        var (renamed, line, column) = Cursor(Shipping.Replace("rush", "express", StringComparison.Ordinal)
            .Replace("Charge($$", "Charge(express: express, $$", StringComparison.Ordinal));
        workspace.ReceiveText(Uri, renamed, version: 2);

        var items = CompletionProvider.GetCompletions(workspace, Uri, line, column);
        var help = SignatureHelpProvider.GetSignatureHelp(workspace, Uri, line, column, CancellationToken.None)!;

        Assert.Equal(["kg:"], items.Select(item => item.Label));
        Assert.Equal("Charge(kg: Integer, express: Boolean): Integer", help.Label);
        Assert.Equal("kg: Integer", ActiveName(help));
    }

    [Fact]
    public void A_Rejects_Row_Offers_The_Cases_The_Subject_Declares()
    {
        const string source = """
            module Dx.Amount

            error AmountError {
              Negative
              TooLarge
            }

            error OtherError {
              Unrelated
            }

            pure Checked(n: Integer): Integer rejects AmountError {
              if (n < 0) {
                reject AmountError.Negative
              }
              if (n > 100) {
                reject AmountError.TooLarge
              }
              return n

              verify "range" {
                (5) == 5
                (-1) rejects $$
              }
            }
            """;

        Assert.Equal(["AmountError.Negative", "AmountError.TooLarge"], Complete(source).Select(item => item.Label));
    }

    [Fact]
    public void An_Is_Row_Offers_The_Fields_Of_The_Result_It_Does_Not_State()
    {
        const string source = """
            module Dx.Quote

            shape Quote {
              Net: Integer
              Tax: Integer
              Gross: Integer
            }

            pure Make(net: Integer): Quote {
              return Quote { Net: net, Tax: net / 10, Gross: net + net / 10 }

              verify "quote" {
                (100) is { Net: 100, $$ }
              }
            }
            """;

        Assert.Equal(["Gross:", "Tax:"], Complete(source).Select(item => item.Label).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_Case_Slot_Offers_The_Cases_Of_Its_Type_First_And_An_Arm_Only_The_Remaining_Cases()
    {
        const string source = """
            module Dx.Size

            union Size {
              Small
              Medium
              Large
            }

            pure Fee(size: Size): Integer {
              return match size {
                Small => 1
                $$
              }

              verify "fees" {
                (Size.Small) == 1
              }
            }
            """;
        var row = source.Replace("Small => 1\n    $$", "Small => 1\n    Medium => 2\n    Large => 3", StringComparison.Ordinal)
            .Replace("(Size.Small) == 1", "(size: $$) == 1", StringComparison.Ordinal);

        Assert.Equal(["Large", "Medium"], Complete(source).Select(item => item.Label).Order(StringComparer.Ordinal));
        Assert.Equal(["Large", "Medium", "Small"],
            Complete(row).Where(item => item.Rank == CompletionRank.Expected).Select(item => item.Label).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Outside_A_Call_There_Is_No_Signature()
    {
        var source = Shipping.Replace("return Charge($$", "return $$Charge(kg, rush)", StringComparison.Ordinal);

        Assert.Null(Signature(source));
    }

    [Fact]
    public void A_Cancelled_Request_Answers_Nothing()
    {
        var (workspace, line, column) = Open(Shipping);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            CompletionProvider.GetCompletions(workspace, Uri, line, column, cancelled.Token));
        Assert.Throws<OperationCanceledException>(() =>
            SignatureHelpProvider.GetSignatureHelp(workspace, Uri, line, column, cancelled.Token));
    }

    /// <summary>The client sends a new version while the request reads the text: the answer would describe a text the
    /// client no longer holds, so the request answers nothing.</summary>
    [Fact]
    public void A_Request_Whose_Text_Changes_While_It_Runs_Answers_Nothing()
    {
        var (workspace, line, column) = Open(Shipping);
        var changed = false;
        workspace.AfterRead = uri =>
        {
            if (changed)
                return;
            changed = true;
            workspace.ReceiveText(uri, Shipping.Replace("$$", "kg, rush)", StringComparison.Ordinal), version: 2);
        };

        Assert.Throws<OperationCanceledException>(() =>
            SignatureHelpProvider.GetSignatureHelp(workspace, Uri, line, column, CancellationToken.None));
    }

    /// <summary>The server over stdio: it advertises signature help, and requests that follow an edit at once answer
    /// from that edit, before the delayed analysis has read it.</summary>
    [Fact]
    public async Task StdioLanguageServer_Answers_From_The_Edit_It_Just_Received()
    {
        var root = Directory.CreateTempSubdirectory("trulic-lsp-help-").FullName;
        var path = Path.Combine(root, "Shipping.trulic");
        var saved = Cursor(Shipping.Replace("Charge($$", "Charge(kg, rush)$$", StringComparison.Ordinal)).Text;
        File.WriteAllText(Path.Combine(root, "trulic.json"), "{}");
        File.WriteAllText(path, saved);
        var uri = TrulicWorkspace.PathToUri(path);
        var (typed, line, column) = Cursor(Shipping.Replace("Charge($$", "Charge(rush: rush, $$", StringComparison.Ordinal));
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
                rootUri = TrulicWorkspace.PathToUri(root),
                capabilities = new
                {
                    textDocument = new
                    {
                        signatureHelp = new { dynamicRegistration = false },
                        completion = new { dynamicRegistration = false },
                    },
                },
            }, cts.Token);
            var provider = initialize.GetProperty("result").GetProperty("capabilities").GetProperty("signatureHelpProvider");
            Assert.Equal(["(", ","], provider.GetProperty("triggerCharacters").EnumerateArray().Select(c => c.GetString()));
            Assert.Equal([":"], provider.GetProperty("retriggerCharacters").EnumerateArray().Select(c => c.GetString()));
            await rpc.SendNotificationAsync("initialized", new { }, cts.Token);
            await rpc.SendNotificationAsync("textDocument/didOpen", new
            {
                textDocument = new { uri, languageId = "trulic", version = 1, text = saved },
            }, cts.Token);
            await rpc.SendNotificationAsync("textDocument/didChange", new
            {
                textDocument = new { uri, version = 2 },
                contentChanges = new[] { new { text = typed } },
            }, cts.Token);
            var position = new { line = line - 1, character = column - 1 };
            var help = (await rpc.SendRequestAsync("textDocument/signatureHelp", new
            {
                textDocument = new { uri },
                position,
            }, cts.Token)).GetProperty("result");
            var completion = (await rpc.SendRequestAsync("textDocument/completion", new
            {
                textDocument = new { uri },
                position,
            }, cts.Token)).GetProperty("result");

            var signature = Assert.Single(help.GetProperty("signatures").EnumerateArray().ToList());
            Assert.Equal("Charge(kg: Integer, rush: Boolean): Integer", signature.GetProperty("label").GetString());
            Assert.Equal(0, signature.GetProperty("activeParameter").GetInt32());
            var items = (completion.ValueKind == JsonValueKind.Array ? completion : completion.GetProperty("items"))
                .EnumerateArray()
                .Select(item => (item.GetProperty("label").GetString(), item.GetProperty("insertText").GetString(),
                    item.GetProperty("sortText").GetString()));
            Assert.Equal([("kg:", "kg: ", $"{CompletionRank.Label}kg:")], items);
            Assert.Equal(saved, File.ReadAllText(path));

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
            Directory.Delete(root, recursive: true);
        }
    }
}
