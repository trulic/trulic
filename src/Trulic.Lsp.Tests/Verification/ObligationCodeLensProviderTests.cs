using Trulic.Compiler.Ast;
using Trulic.Lsp.Verification;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// The obligation-map CodeLens (#204): the docs' summary line above each
/// function with a body, and where a click goes.
/// </summary>
public class ObligationCodeLensProviderTests
{
    private const string Uri = "file:///obligations.trulic";

    private static IReadOnlyList<ObligationCodeLens> Lenses(string source)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        var module = workspace.GetDocumentModule(Uri)!;
        return ObligationCodeLensProvider.GetCodeLenses(module, workspace.GetAllModules(), source, workspace.GetTokens(Uri));
    }

    [Fact]
    public void EachFunctionWithABody_GetsItsSummary_AndAClickTarget()
    {
        var lenses = Lenses("""
            module Test.Obligations

            error SizeError {
              TooSmall
              TooLarge
            }

            pure Covered(n: Integer): Integer
              rejects SizeError
              verify "rows" {
                (5) == 5
                (0) rejects SizeError.TooSmall
              }
            {
              if (n < 1) {
                reject SizeError.TooSmall;
              }
              return n;
            }

            pure Missing(n: Integer): Integer
              rejects SizeError
              verify "rows" {
                (5) == 5
                (0) rejects SizeError.TooSmall
              }
            {
              if (n < 1) {
                reject SizeError.TooSmall;
              }
              if (n > 9) {
                reject SizeError.TooLarge;
              }
              return n;
            }

            pure Bare(n: Integer): Integer
            {
              return n;
            }
            """);

        Assert.Equal(
            [
                // Met: a click goes to the first row that covers it.
                new ObligationCodeLens("Covered", 8, 1, "Happy paths 1/1 · Rejections 1/1", 10, 4),
                // Unmet: to where the next row goes, the end of the last block.
                new ObligationCodeLens("Missing", 21, 1, "Happy paths 1/1 · Rejections 1/2 (missing: TooLarge)", 25, 0),
                // No block: to where a new block goes, before the body.
                new ObligationCodeLens("Bare", 37, 1, "Happy paths 0/1", 37, 0),
            ],
            lenses);
    }

    [Fact]
    public void AnExtern_HasNoObligationLens()
    {
        var lenses = Lenses("""
            extern module Test.Obligations impl "Obligations.impl.cs"

            public extern Hash(data: Bytes): Bytes
              because "deterministic"
            """);

        Assert.Empty(lenses);
    }
}
