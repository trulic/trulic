using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// A bare variant value (<c>Nothing</c>, <c>Holds(n)</c>,
/// <c>Holds { Slot: n }</c>) refers to the variant its slot resolves it to
/// (#1116). The symbol graph reads the type checker's resolution, so a rename
/// of the variant rewrites the bare spellings with the qualified ones, and a
/// name bound at the position stays a local.
/// </summary>
public class BareVariantReferenceTests
{
    private const string LibModule = """
        module Bare.Lib

        union Holder {
          Holds(Slot: Integer)
          Nothing
        }

        pure Clear(h: Holder): Holder
        {
          return Nothing;
        }

        pure Fill(n: Integer): Holder
        {
          return if (n == 0) { Holds(n) } else { Holds { Slot: n } };
        }

        pure IsEmpty(h: Holder): Boolean
          verify "e" {
            (Nothing) == true
          }
        {
          return h == Nothing;
        }

        pure Keep(Nothing: Holder): Holder
        {
          return Nothing;
        }
        """;

    private const string AppModule = """
        module Bare.App

        import Bare.Lib

        pure Use(n: Integer): Boolean
        {
          return IsEmpty(Nothing);
        }
        """;

    private static TrulicWorkspace CreateWorkspace()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///lib.trulic", LibModule);
        workspace.OpenDocument("file:///app.trulic", AppModule);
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
    public void RenameOfANullaryVariant_RewritesEveryBareValueItsSlotResolves()
    {
        var workspace = CreateWorkspace();

        // `Nothing` in the union declaration: line 5, column 3.
        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 5, 3, "Empty");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        var lib = outcome.Edits.Where(e => e.Uri == "file:///lib.trulic").ToList();
        var app = outcome.Edits.Where(e => e.Uri == "file:///app.trulic").ToList();

        // The parameter `Nothing` of `Keep` and its use are a local: the
        // rename leaves both.
        Assert.Equal(
            LibModule.ReplaceLineEndings("\n")
                .Replace("  Nothing\n}", "  Empty\n}", StringComparison.Ordinal)
                .Replace("return Nothing;\n}\n\npure Fill", "return Empty;\n}\n\npure Fill", StringComparison.Ordinal)
                .Replace("(Nothing) == true", "(Empty) == true", StringComparison.Ordinal)
                .Replace("h == Nothing", "h == Empty", StringComparison.Ordinal),
            Apply(LibModule, lib));
        Assert.Equal(
            AppModule.ReplaceLineEndings("\n").Replace("IsEmpty(Nothing)", "IsEmpty(Empty)", StringComparison.Ordinal),
            Apply(AppModule, app));
    }

    [Fact]
    public void RenameOfAPayloadVariant_RewritesThePositionalAndTheNamedSpelling()
    {
        var workspace = CreateWorkspace();

        // `Holds` in the union declaration: line 4, column 3.
        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 4, 3, "Has");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.All(outcome.Edits, e => Assert.Equal("file:///lib.trulic", e.Uri));
        Assert.Equal(
            LibModule.ReplaceLineEndings("\n")
                .Replace("  Holds(Slot", "  Has(Slot", StringComparison.Ordinal)
                .Replace("{ Holds(n) } else { Holds { Slot: n } }", "{ Has(n) } else { Has { Slot: n } }", StringComparison.Ordinal),
            Apply(LibModule, outcome.Edits));
    }

    [Fact]
    public void AParameterNamedLikeAVariant_IsALocal()
    {
        var graph = CreateWorkspace().GetSymbolGraph();

        // `return Nothing;` in `Keep`: line 28, column 10.
        var occurrence = graph.FindOccurrenceAt("file:///lib.trulic", 28, 10);

        Assert.NotNull(occurrence);
        Assert.Equal(SymbolKind.Local, occurrence.Key.Kind);
        Assert.Equal("Nothing", occurrence.Key.Name);
    }

    /// <summary>A bare variant no slot types takes the one visible union
    /// that declares it (#1241, D3), so it is a reference of that variant.
    /// Two unions that declare it leave it unresolved (TRULIC2133): no
    /// reference.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABareVariantNoSlotTypes_IsAReferenceOnlyOfItsOneUnion(bool twoUnions)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///lib.trulic", $$"""
            module Bare.Loose

            union Holder {
              Holds(Slot: Integer)
              Nothing
            }

            pure Count(n: Integer): Integer
            {
              let x = Nothing;
              return n;
            }
            {{(twoUnions ? "union Other {\n  Nothing\n}" : "")}}
            """);

        var graph = workspace.GetSymbolGraph();

        var references = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Bare.Loose", "Holder", "Nothing"));
        if (twoUnions)
        {
            Assert.Empty(references);
            Assert.Null(graph.FindOccurrenceAt("file:///lib.trulic", 10, 11));
            return;
        }
        var reference = Assert.Single(references);
        Assert.Equal((10, 11), (reference.Span.Line, reference.Span.Column));
        Assert.Equal(SymbolKind.Variant, graph.FindOccurrenceAt("file:///lib.trulic", 10, 11)?.Key.Kind);
    }
}
