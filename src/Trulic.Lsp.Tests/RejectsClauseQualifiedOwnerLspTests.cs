using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests;

/// <summary>
/// A <c>rejects</c> clause that names its owner behind a module qualifier
/// (<c>rejects L.E.Low</c>) refers to the declaration the qualifier binds, as
/// the bare <c>rejects E.Low</c> does (language reference, "Qualified names").
/// The check writes the member bare, so the reference list holds the clause,
/// the check and the declaration.
/// </summary>
public class RejectsClauseQualifiedOwnerLspTests
{
    private const string LibUri = "file:///lib.trulic";
    private const string AppUri = "file:///an.trulic";

    private static TrulicWorkspace Open(string clause)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LibUri, """
            module P.Lib

            error E {
              Low
            }
            """);
        workspace.OpenDocument(AppUri, $$"""
            module P.An

            import P.Lib as L

            pure F(n: Integer): Integer
              rejects {{clause}}
              check n > 0 rejects Low
              verify "f" {
                (1) == 1
              }
            {
              return n;
            }
            """);
        return workspace;
    }

    public static TheoryData<string> Clauses() => ["E.Low", "L.E.Low", "Lib.E.Low", "P.Lib.E.Low"];

    /// <summary>The column of the member in the clause on line 6.</summary>
    private static int MemberColumn(string clause) => 11 + clause.LastIndexOf('.') + 1;

    [Theory]
    [MemberData(nameof(Clauses))]
    public void Definition_OfTheClausesMemberAndOwner_IsTheImportedDeclaration(string clause)
    {
        var workspace = Open(clause);
        var member = DefinitionResolver.Resolve(workspace, AppUri, 6, MemberColumn(clause));
        var owner = DefinitionResolver.Resolve(workspace, AppUri, 6, MemberColumn(clause) - 2);

        Assert.NotNull(member);
        Assert.NotNull(owner);
        Assert.Equal((LibUri, 4, 3), (member.Uri, member.Line, member.Column));
        Assert.Equal((LibUri, 3, 1), (owner.Uri, owner.Line, owner.Column));
    }

    [Theory]
    [MemberData(nameof(Clauses))]
    public void References_OfTheMember_ListTheClauseTheCheckAndTheDeclaration(string clause)
    {
        var references = ReferencesResolver.Resolve(Open(clause), LibUri, 4, 3, includeDeclaration: true);

        Assert.Equal(
            new[] { (AppUri, 6, MemberColumn(clause)), (AppUri, 7, 23), (LibUri, 4, 3) },
            references.Select(r => (r.Uri, r.Line, r.Column)).OrderBy(r => r.Uri, StringComparer.Ordinal)
                .ThenBy(r => r.Line).ThenBy(r => r.Column).ToArray());
    }
}
