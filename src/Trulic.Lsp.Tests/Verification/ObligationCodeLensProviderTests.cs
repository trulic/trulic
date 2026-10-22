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
    public void TwoFunctionsWithOneName_EachGetALens()
    {
        // TRULIC2003 is reported, and the editor still shows the lenses while
        // the user fixes it.
        var lenses = Lenses("""
            module Test.Obligations

            pure Twice(n: Integer): Integer
              verify "rows" {
                (2) == 4
              }
            {
              return n * 2;
            }

            pure Twice(n: Integer): Integer
            {
              return n * 2;
            }
            """);

        Assert.Equal(
            [
                new ObligationCodeLens("Twice", 3, 1, "Happy paths 1/1", 4, 4),
                new ObligationCodeLens("Twice", 11, 1, "Happy paths 0/1", 11, 0),
            ],
            lenses);
    }

    [Fact]
    public void ACountTheModuleSetCannotDecide_OwesOneRow_AsTheDiagnosticsJudgeIt()
    {
        // `Marker` comes from a module the editor has not opened, so the
        // match's Boolean closure is undetermined. The diagnostics then ask
        // only for one happy-path row (ContractValidator), and so does the lens.
        var lenses = Lenses("""
            module Test.Obligations

            import Test.Absent { Marker }

            pure Asks(n: Marker, p: Boolean, q: Boolean): Integer
              verify "rows" {
                (Marker.A, true, true) == 1
              }
            {
              return match n {
                true => 1
                false => 2
                _ when p && q => 3
              };
            }
            """);

        Assert.Equal("Happy paths 1/1", Assert.Single(lenses).Title);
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
