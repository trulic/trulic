using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;
using CompKind = Trulic.Lsp.Handlers.CompletionItemKind;

namespace Trulic.Lsp.Tests;

/// <summary>
/// An alias's own rejection in the editor (#751, ADR-0040). The inline name a
/// check writes is a real, scoped member, so the editor treats it as one: the
/// check is its definition, and the <c>rejects</c> clause, a row, a
/// <c>reject</c> statement and a handling-form arm refer to it, bare or
/// qualified. Hover prints its scoped name and message, rename rewrites every
/// spelling, and <c>WireId.</c> offers it.
/// </summary>
public class AliasRejectionLspTests
{
    private const string Uri = "file:///landing.trulic";

    private const string Source = """
        module Al.Lsp

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        pure Make(i: Integer): WireId
          rejects WireId.OutOfRange
          verify "lands or rejects" {
            (1) == 1
            (-1) rejects WireId.OutOfRange
          }
        {
          let wire: WireId = i;
          return wire;
        }

        pure Bare(i: Integer): Integer
          rejects OutOfRange
          verify "bare" {
            (1) == 1
            (-1) rejects OutOfRange
          }
        {
          if (i < 0) {
            reject OutOfRange;
          }
          return i;
        }

        pure Direct(i: Integer): Integer
          verify "direct" {
            (5) == 5
            (-1) == -100
          }
        {
          return match WireId(i) {
            WireId.OutOfRange => -100
            w => w.Value
          };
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

    [Theory]
    [InlineData(7, 18)]   // rejects WireId.OutOfRange
    [InlineData(10, 25)]  // (-1) rejects WireId.OutOfRange
    [InlineData(18, 11)]  // rejects OutOfRange
    [InlineData(25, 12)]  // reject OutOfRange;
    [InlineData(37, 12)]  // WireId.OutOfRange => -100
    public void Definition_OfEverySpelling_IsTheChecksName(int line, int column)
    {
        var definition = DefinitionResolver.Resolve(Open(), Uri, line, column);

        Assert.NotNull(definition);
        Assert.Equal((Uri, 4, 28), (definition.Uri, definition.Line, definition.Column));
    }

    [Fact]
    public void Definition_OfANameNoAliasDeclares_IsNone()
    {
        // `wire` in `return wire;` is a local, and `i` a parameter: neither is
        // a rejection. Line 14 column 10 is `wire`.
        var definition = DefinitionResolver.Resolve(Open(), Uri, 14, 10);

        Assert.True(definition is null || definition.Line != 4);
    }

    [Fact]
    public void Hover_PrintsTheScopedNameTheConditionAndTheMessage()
    {
        var hover = HoverProvider.GetHover(Open(), Uri, 10, 25);

        Assert.NotNull(hover);
        Assert.Equal(
            "```trulic\n(rejection) WireId.OutOfRange\n```\n"
            + "Raised when `value >= 0` does not hold for a `WireId`.\n---\na wire id is not negative",
            hover.Markdown);
    }

    [Fact]
    public void References_ListEverySpelling()
    {
        var references = ReferencesResolver.Resolve(Open(), Uri, 4, 28, includeDeclaration: true);

        Assert.Equal(
            new[] { (4, 28), (7, 18), (10, 25), (18, 11), (21, 18), (25, 12), (37, 12) },
            references.Select(r => (r.Line, r.Column)).OrderBy(p => p.Item1).ThenBy(p => p.Item2).ToArray());
    }

    [Fact]
    public void Rename_RewritesEverySpelling()
    {
        var outcome = RenameEngine.Rename(Open(), Uri, 4, 28, "Negative");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.Equal(
            Source.ReplaceLineEndings("\n").Replace("OutOfRange", "Negative", StringComparison.Ordinal),
            Apply(Source, outcome.Edits));
    }

    [Fact]
    public void Completion_AfterTheAliasName_OffersItsRejections()
    {
        // After `WireId.` on line 37: `    WireId.` ends at column 11.
        var completions = CompletionProvider.GetCompletions(Open(), Uri, 37, 12);

        var rejection = Assert.Single(completions, c => c.Label == "OutOfRange");
        Assert.Equal(CompKind.EnumMember, rejection.Kind);
        Assert.Equal("a wire id is not negative", rejection.Detail);
    }

    [Fact]
    public void Completion_AfterAnAliasWithoutInlineRejections_OffersNoRejection()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///plain.trulic", """
            module Al.Plain

            error MathError {
              Overflow
            }

            type Money: Decimal
              check value >= 0.0 rejects MathError.Overflow

            pure Zero(): Money {
              return Money.
            }
            """);

        var completions = CompletionProvider.GetCompletions(workspace, "file:///plain.trulic", 11, 16);

        Assert.DoesNotContain(completions, c => c.Label == "Overflow");
    }
}
