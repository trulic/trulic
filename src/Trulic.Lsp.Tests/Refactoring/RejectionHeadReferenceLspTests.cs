using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// A function's check and a verify row name an error member as the compiler
/// resolves it (language reference §4.2): behind an import qualifier
/// (<c>L.E.Low</c>), or bare where the clause's one channel carries it. The
/// editor reaches that member from the head, and from the member to every
/// head that names it; a head the compiler leaves unresolved or ambiguous,
/// and a namesake in another error, stay apart.
/// </summary>
public class RejectionHeadReferenceLspTests
{
    private const string LibUri = "file:///lib.trulic";
    private const string AppUri = "file:///app.trulic";

    private const string Lib = """
        module P.Lib

        error E { Low }
        """;

    /// <summary>The check's head ends on line 6, the row's on line 8.</summary>
    private static string App(string channel, string check, string row, string rest = "") => $$"""
        module P.App

        import P.Lib as L
        pure F(n: Integer): Integer
          rejects {{channel}}
          check n > 0 rejects {{check}}
          verify "f" { (1) == 1
            (0) rejects {{row}} }
        { return n; }
        {{rest}}
        """;

    private static TrulicWorkspace Open(string app)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LibUri, Lib);
        workspace.OpenDocument(AppUri, app);
        return workspace;
    }

    private static (string, int, int)[] Sorted(IEnumerable<(string Uri, int Line, int Column)> spans) =>
        spans.OrderBy(s => s.Uri, StringComparer.Ordinal).ThenBy(s => s.Line).ThenBy(s => s.Column).ToArray();

    private static (string, int, int)[] References(TrulicWorkspace workspace, string uri, int line, int column) =>
        Sorted(ReferencesResolver.Resolve(workspace, uri, line, column, includeDeclaration: false)
            .Select(r => (r.Uri, r.Line, r.Column)));

    [Fact]
    public void QualifiedHeads_AreReferencesOfTheMember_FromEitherEnd()
    {
        var workspace = Open(App("L.E", "L.E.Low", "L.E.Low"));
        var uses = new[] { (AppUri, 6, 27), (AppUri, 8, 21) };

        Assert.Equal(uses, References(workspace, LibUri, 3, 11));
        foreach (var (uri, line, column) in uses)
        {
            var definition = DefinitionResolver.Resolve(workspace, uri, line, column);
            Assert.NotNull(definition);
            Assert.Equal((LibUri, 3, 11), (definition.Uri, definition.Line, definition.Column));
            Assert.Equal(uses, References(workspace, uri, line, column));
        }
    }

    [Fact]
    public void Rename_OfAQualifiedHead_EditsTheDeclarationAndBothHeads_OnTheMemberAlone()
    {
        var workspace = Open(App("L.E", "L.E.Low", "L.E.Low"));

        var outcome = RenameEngine.Rename(workspace, AppUri, 8, 21, "Under");

        Assert.Null(outcome.Refusal);
        Assert.Equal(
            new[] { (AppUri, 6, 27), (AppUri, 8, 21), (LibUri, 3, 11) },
            Sorted(outcome.Edits!.Select(e => (e.Uri, e.Line, e.Column))));
        Assert.All(outcome.Edits!, e => Assert.Equal(("Under", 3), (e.NewText, e.Length)));
    }

    [Fact]
    public void ABareRow_TheChannelSelects_IsAReferenceBesideTheTwoSegmentCheck()
    {
        var workspace = Open(App("E", "E.Low", "Low"));

        Assert.Equal(new[] { (AppUri, 6, 25), (AppUri, 8, 17) }, References(workspace, LibUri, 3, 11));
        var definition = DefinitionResolver.Resolve(workspace, AppUri, 8, 17);
        Assert.NotNull(definition);
        Assert.Equal((LibUri, 3, 11), (definition.Uri, definition.Line, definition.Column));
    }

    /// <summary>G's clause selects the local namesake for its bare heads, on
    /// lines 14 and 16; F's selects the imported member.</summary>
    [Fact]
    public void ANamesakeInAnotherError_KeepsItsOwnReferences()
    {
        var workspace = Open(App("E", "Low", "Low", """

            error Other { Low }
            pure G(n: Integer): Integer
              rejects Other
              check n > 0 rejects Low
              verify "g" { (1) == 1
                (0) rejects Other.Low }
            { return n; }
            """));

        Assert.Equal(new[] { (AppUri, 6, 23), (AppUri, 8, 17) }, References(workspace, LibUri, 3, 11));
        Assert.Equal(new[] { (AppUri, 14, 23), (AppUri, 16, 23) }, References(workspace, AppUri, 11, 15));
    }

    /// <summary>A bare head two channels carry (TRULIC2170) and a qualifier
    /// that binds no module name nothing the compiler resolves.</summary>
    [Theory]
    [InlineData("E | Other", "Low", 23)]
    [InlineData("L.E", "X.E.Low", 27)]
    public void AnAmbiguousOrUnresolvedHead_StaysUnattached(string channel, string check, int column)
    {
        var workspace = Open(App(channel, check, "L.E.Low", """

            error Other { Low }
            """));

        Assert.Null(DefinitionResolver.Resolve(workspace, AppUri, 6, column));
        Assert.Equal(new[] { (AppUri, 8, 21) }, References(workspace, LibUri, 3, 11));
    }

    [Fact]
    public void AValueInTheCheckAndTheRow_KeepsItsOwnReferences()
    {
        var workspace = Open(App("L.E", "L.E.Low", "L.E.Low"));

        Assert.Equal(new[] { (AppUri, 6, 9), (AppUri, 9, 10) }, References(workspace, AppUri, 4, 8));
    }
}
