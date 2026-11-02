using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;
using CompKind = Trulic.Lsp.Handlers.CompletionItemKind;

namespace Trulic.Lsp.Tests;

/// <summary>
/// A shape's or an entity's own rejection in the editor (#751), as an alias's
/// is (<see cref="AliasRejectionLspTests"/>): the check's inline name is its
/// definition; the <c>rejects</c> clause, a row and a <c>reject</c> statement
/// refer to it, bare or qualified. Hover prints its scoped name and message,
/// rename rewrites every spelling, and <c>Account.</c> offers it beside the
/// record's examples.
/// </summary>
public class RecordRejectionLspTests
{
    private const string Uri = "file:///records.trulic";

    private const string Source = """
        module Rr.Lsp

        shape Account {
          Balance: Integer

          check Balance >= 0 rejects Negative("a balance is never negative")
        }

        entity Ledger {
          Id: String
          Total: Integer

          check Total >= 0 rejects Overdrawn("a ledger is never overdrawn")
        }

        pure Open(balance: Integer): Integer
          rejects Account.Negative
          verify "opens or rejects" {
            (5) == 5
            (-1) rejects Account.Negative
          }
        {
          if (balance < 0) {
            reject Account.Negative;
          }
          return balance;
        }

        pure Post(total: Integer): Integer
          rejects Ledger.Overdrawn
          verify "posts or rejects" {
            (3) == 3
            (-3) rejects Ledger.Overdrawn
          }
        {
          if (total < 0) {
            reject Overdrawn;
          }
          return total;
        }
        """;

    private static TrulicWorkspace Open()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Source);
        return workspace;
    }

    private static string Apply(string text, IEnumerable<RenameEdit> edits)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        foreach (var edit in edits.OrderByDescending(e => e.Line).ThenByDescending(e => e.Column))
        {
            var line = lines[edit.Line - 1];
            lines[edit.Line - 1] = line[..(edit.Column - 1)] + edit.NewText + line[(edit.Column - 1 + edit.Length)..];
        }
        return string.Join("\n", lines);
    }

    [Fact]
    public void TheSource_HasNoErrorOrWarning()
    {
        // Only the `if`-reject hints (TRULIC6001, Info) remain.
        var workspace = Open();

        Assert.Empty(workspace.GetDiagnostics(Uri)
            .Where(d => d.Severity is Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                or Trulic.Compiler.Diagnostics.DiagnosticSeverity.Warning)
            .Select(d => d.ToString()));
    }

    [Theory]
    [InlineData(17, 19, 6, 30)]   // rejects Account.Negative
    [InlineData(20, 26, 6, 30)]   // (-1) rejects Account.Negative
    [InlineData(24, 20, 6, 30)]   // reject Account.Negative;
    [InlineData(30, 18, 13, 28)]  // rejects Ledger.Overdrawn
    [InlineData(37, 12, 13, 28)]  // reject Overdrawn; (bare)
    public void Definition_OfEverySpelling_IsTheChecksName(int line, int column, int checkLine, int checkColumn)
    {
        var definition = DefinitionResolver.Resolve(Open(), Uri, line, column);

        Assert.NotNull(definition);
        Assert.Equal((Uri, checkLine, checkColumn), (definition.Uri, definition.Line, definition.Column));
    }

    [Fact]
    public void Hover_OnAShapesRejection_PrintsTheScopedNameTheConditionAndTheMessage()
    {
        var hover = HoverProvider.GetHover(Open(), Uri, 20, 26);

        Assert.NotNull(hover);
        Assert.Equal(
            "```trulic\n(rejection) Account.Negative\n```\n"
            + "Raised when `Balance >= 0` does not hold for a `Account`.\n---\na balance is never negative",
            hover.Markdown);
    }

    [Fact]
    public void Hover_OnAnEntitysBareRejection_PrintsTheScopedName()
    {
        var hover = HoverProvider.GetHover(Open(), Uri, 37, 12);

        Assert.NotNull(hover);
        Assert.Equal(
            "```trulic\n(rejection) Ledger.Overdrawn\n```\n"
            + "Raised when `Total >= 0` does not hold for a `Ledger`.\n---\na ledger is never overdrawn",
            hover.Markdown);
    }

    [Fact]
    public void References_ListEverySpelling()
    {
        var references = ReferencesResolver.Resolve(Open(), Uri, 6, 30, includeDeclaration: true);

        Assert.Equal(
            new[] { (6, 30), (17, 19), (20, 26), (24, 20) },
            references.Select(r => (r.Line, r.Column)).OrderBy(p => p.Item1).ThenBy(p => p.Item2).ToArray());
    }

    [Fact]
    public void Rename_RewritesEverySpelling()
    {
        var outcome = RenameEngine.Rename(Open(), Uri, 13, 28, "Overdue");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.Equal(
            Source.ReplaceLineEndings("\n").Replace("Overdrawn", "Overdue", StringComparison.Ordinal),
            Apply(Source, outcome.Edits));
    }

    [Fact]
    public void Completion_AfterTheShapeName_OffersItsRejections()
    {
        // After `Account.` on line 24: `    reject Account.` ends at column 19.
        var completions = CompletionProvider.GetCompletions(Open(), Uri, 24, 20);

        var rejection = Assert.Single(completions, c => c.Label == "Negative");
        Assert.Equal(CompKind.EnumMember, rejection.Kind);
        Assert.Equal("a balance is never negative", rejection.Detail);
    }
}
