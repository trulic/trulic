using System.IO.Pipelines;
using System.Text.Json;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// The editor actions of #1880 over stdio: once the server has read an edit, it plans each action on that text, names
/// its version in the edit so a client that holds a later one refuses it, and changes no file itself.
/// </summary>
public class EditorActionStdioTests
{
    private const string Saved = """
        module Test.Fees

        pure Net(gross: Integer, fee: Integer): Integer {
          return gross - fee

          verify "net" {
            (gross: 10, fee: 3) == 7
          }
        }

        pure Charge(amount: Integer): Integer {
          return amount

          verify "charge" {
            (amount: 10) == 10
          }
        }
        """;

    [Fact]
    public async Task ACodeAction_AfterTheServerReadsAnEdit_IsPlannedOnThatEdit_AndNamesItsVersion()
    {
        var root = Directory.CreateTempSubdirectory("trulic-lsp-actions-").FullName;
        var path = Path.Combine(root, "Fees.trulic");
        File.WriteAllText(Path.Combine(root, "trulic.json"), "{}");
        File.WriteAllText(path, Saved);
        var uri = TrulicWorkspace.PathToUri(path);
        var typed = Saved.Replace("  return amount\n", "  return Net(amount, 2)\n", StringComparison.Ordinal)
            .Replace("(amount: 10) == 10", "(amount: 10) == 8", StringComparison.Ordinal);
        var line = typed.Split('\n').ToList().FindIndex(l => l.Contains("Net(amount", StringComparison.Ordinal));
        var character = typed.Split('\n')[line].IndexOf("amount, ", StringComparison.Ordinal);
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var serverTask = TrulicLanguageServer.StartAsync(
            clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream(), cts.Token);
        var rpc = new StdioJsonRpcClient(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream());
        try
        {
            await rpc.SendRequestAsync("initialize", new
            {
                processId = Environment.ProcessId,
                rootUri = TrulicWorkspace.PathToUri(root),
                capabilities = new { textDocument = new { codeAction = new { dynamicRegistration = false } } },
            }, cts.Token);
            await rpc.SendNotificationAsync("initialized", new { }, cts.Token);
            await rpc.SendNotificationAsync("textDocument/didOpen", new
            {
                textDocument = new { uri, languageId = "trulic", version = 1, text = Saved },
            }, cts.Token);
            await rpc.SendNotificationAsync("textDocument/didChange", new
            {
                textDocument = new { uri, version = 2 },
                contentChanges = new[] { new { text = typed } },
            }, cts.Token);
            var position = new { line, character };
            // The server reads an edit after a short delay; until then it plans on the text before it, which holds no call.
            JsonElement? name = null;
            while (name is null)
            {
                var actions = (await rpc.SendRequestAsync("textDocument/codeAction", new
                {
                    textDocument = new { uri },
                    range = new { start = position, end = position },
                    context = new { diagnostics = Array.Empty<object>() },
                }, cts.Token)).GetProperty("result");
                name = actions.EnumerateArray().Cast<JsonElement?>()
                    .FirstOrDefault(action => action!.Value.GetProperty("title").GetString() == "Name the arguments of `Net`");
                if (name is null)
                    await Task.Delay(50, cts.Token);
            }

            var change = Assert.Single(name.Value.GetProperty("edit").GetProperty("documentChanges").EnumerateArray().ToList());
            Assert.Equal(2, change.GetProperty("textDocument").GetProperty("version").GetInt32());
            Assert.Equal(
                [(line, character, "gross: "), (line, character + "amount, ".Length, "fee: ")],
                change.GetProperty("edits").EnumerateArray().Select(edit => (
                    edit.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32(),
                    edit.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32(),
                    edit.GetProperty("newText").GetString())));
            Assert.Equal(Saved, File.ReadAllText(path));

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
