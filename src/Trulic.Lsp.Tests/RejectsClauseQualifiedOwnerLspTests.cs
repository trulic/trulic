using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests;

/// <summary>
/// A <c>rejects</c> clause that names its owner behind a module qualifier
/// (<c>rejects L.E.Low</c>) refers to the declaration the qualifier binds, as
/// the check and the row that write the same spelling do (language reference,
/// "Qualified names").
/// </summary>
public class RejectsClauseQualifiedOwnerLspTests
{
    private const string LibUri = "file:///lib.trulic";
    private const string AppUri = "file:///an.trulic";

    private static TrulicWorkspace Open()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LibUri, """
            module P.Lib

            error E {
              Low
            }
            """);
        workspace.OpenDocument(AppUri, """
            module P.An

            import P.Lib as L

            pure F(n: Integer): Integer
              rejects L.E.Low
              check n > 0 rejects L.E.Low
              verify "f" {
                (1) == 1
                (0) rejects L.E.Low
              }
            {
              return n;
            }
            """);
        return workspace;
    }

    [Theory]
    [InlineData(6, 13, 3, 1)]   // rejects L.E.Low: the owner, at its declaration
    [InlineData(6, 15, 4, 3)]   // rejects L.E.Low: the member
    public void Definition_FromTheClause_IsTheImportedDeclaration(int line, int column, int toLine, int toColumn)
    {
        var definition = DefinitionResolver.Resolve(Open(), AppUri, line, column);

        Assert.NotNull(definition);
        Assert.Equal((LibUri, toLine, toColumn), (definition.Uri, definition.Line, definition.Column));
    }

    [Fact]
    public void References_OfTheMember_ListTheClauseTheCheckAndTheRow()
    {
        var references = ReferencesResolver.Resolve(Open(), LibUri, 4, 3, includeDeclaration: true);

        Assert.Equal(
            new[] { (AppUri, 6, 15), (AppUri, 7, 27), (AppUri, 10, 21), (LibUri, 4, 3) },
            references.Select(r => (r.Uri, r.Line, r.Column)).OrderBy(r => r.Uri, StringComparer.Ordinal)
                .ThenBy(r => r.Line).ThenBy(r => r.Column).ToArray());
    }
}
