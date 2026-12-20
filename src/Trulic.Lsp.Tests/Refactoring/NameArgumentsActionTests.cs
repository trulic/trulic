using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// The <b>Name arguments</b> action on a call of a declared function (#1880, ADR-0083): each positional argument gets
/// the name of the parameter it fills and stays where it is, so the arguments still run in the order written and the
/// first that fails is the same.
/// </summary>
public class NameArgumentsActionTests
{
    private const string Uri = "file:///net.trulic";

    private static string Fees(string call) => $$"""
        module Test.Fees

        pure Net(gross: Integer, fee: Integer): Integer {
          return gross - fee

          verify "net" {
            (gross: 10, fee: 3) == 7
          }
        }

        pure Charge(amount: Integer): Integer {
          return {{call}}

          verify "charge" {
            (amount: 10) == 8
          }
        }
        """;

    private const int Version = 7;

    private static async Task<List<CodeAction>> ActionsAtAsync(string source, string marker)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, Version);
        var offset = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(offset >= 0, marker);
        var line = source[..offset].Count(c => c == '\n');
        var character = offset - (source.LastIndexOf('\n', offset - 1) + 1);
        var result = await new TrulicCodeActionHandler(workspace).Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
                Range = new LspRange(new Position(line, character), new Position(line, character)),
                Context = new CodeActionContext { Diagnostics = new Container<OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic>() },
            },
            CancellationToken.None);
        return [.. (result ?? new CommandOrCodeActionContainer())
            .Where(i => i.IsCodeAction && i.CodeAction!.Title.StartsWith("Name the arguments", StringComparison.Ordinal))
            .Select(i => i.CodeAction!)];
    }

    private static string Apply(string source, CodeAction action)
    {
        // The edit names the version it was planned against, so a client that holds a later one refuses it.
        Assert.Equal(Version, Assert.Single(action.Edit!.DocumentVersions()).Value);
        var lines = source.Split('\n');
        int Offset(Position p) => lines.Take(p.Line).Sum(l => l.Length + 1) + p.Character;
        // The edits are disjoint and apply from the last, so each offset still holds.
        foreach (var edit in Assert.Single(action.Edit!.DocumentEdits()).Value.OrderByDescending(e => Offset(e.Range.Start)))
            source = source[..Offset(edit.Range.Start)] + edit.NewText + source[Offset(edit.Range.End)..];
        return source;
    }

    private static IReadOnlyList<string> Errors(string source)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        return [.. workspace.GetDiagnostics(Uri).Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => $"{d.Code}@{d.Location.Line}")];
    }

    [Theory]
    [InlineData("Net(amount, 2)", "Net(gross: amount, fee: 2)")]
    [InlineData("Net(amount, fee: 2)", "Net(gross: amount, fee: 2)")]
    public async Task EachPositionalArgument_GetsItsParameterName_InPlace(string call, string named)
    {
        var source = Fees(call);

        var action = Assert.Single(await ActionsAtAsync(source, "amount, "));

        Assert.Equal("Name the arguments of `Net`", action.Title);
        Assert.Equal(CodeActionKind.RefactorRewrite, action.Kind);
        var fixedSource = Apply(source, action);
        Assert.Equal(Fees(named), fixedSource);
        Assert.Equal([], Errors(fixedSource));
    }

    [Fact]
    public async Task ACallWhoseArgumentsAreNamed_GetsNoAction()
    {
        Assert.Empty(await ActionsAtAsync(Fees("Net(gross: amount, fee: 2)"), "amount, "));
    }
}
