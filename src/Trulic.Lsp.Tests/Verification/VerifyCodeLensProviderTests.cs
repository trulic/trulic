using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

public class VerifyCodeLensProviderTests
{
    [Fact]
    public async Task SameNamedAliasAndFunction_PublishDistinctDetailsTargets()
    {
        const string uri = "file:///lenses.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, "module M\ntype Item: Integer check value > 0 rejects Bad\n verify \"alias\" { (1) == 1 }\n"
            + "pure Item(flag: Boolean): Integer {\n  return 0\n\n  verify \"function\" { (false) == 0 }\n}\n");
        using var coordinator = new LiveVerificationCoordinator(new NullPublisher(), configuredSeverities: null);
        var handler = new TrulicCodeLensHandler(workspace, () => coordinator);
        var lenses = await handler.Handle(new OmniSharp.Extensions.LanguageServer.Protocol.Models.CodeLensParams {
            TextDocument = new OmniSharp.Extensions.LanguageServer.Protocol.Models.TextDocumentIdentifier {
                Uri = OmniSharp.Extensions.LanguageServer.Protocol.DocumentUri.From(uri),
            },
        }, System.Threading.CancellationToken.None);
        var live = lenses!.Where(lens => lens.Command?.Name == "trulic.showObligationDetails").ToArray();
        Assert.Equal(new[] { ("running…", "check:M.Item"), ("running…", "M.Item") }, live.Select(lens =>
            (lens.Command!.Title, Assert.Single(lens.Command.Arguments!).ToString())));
    }

    private sealed class NullPublisher : ILiveDecorationPublisher
    {
        public void Publish(LiveDecorationsParams payload) { }
    }

    [Fact]
    public void GetCodeLenses_OnModuleWithOnlyShapes_ProducesNoLens()
    {
        // CodeLens only appears above functions carrying verify / proof
        // / conjecture blocks. Modules with only data declarations get
        // none — the user has nothing to glance at.
        var module = Parse("""
            module CL.Empty

            shape Bag {
              Count: Integer
              Total: Decimal
            }
            """);
        var store = new VerificationStateStore();

        Assert.Empty(VerifyCodeLensProvider.GetCodeLenses(module, "src.trulic", store));
    }

    [Fact]
    public void GetCodeLenses_WithNoResultsYet_RendersRunning()
    {
        var module = Parse("""
            module CL.Run

            pure F(n: Integer): Integer
            {
              return n * 2

              verify "F basic" {
                (2) == 4
              }
            }
            """);
        var store = new VerificationStateStore();

        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module, "src.trulic", store));
        Assert.Equal("running…", lens.Title);
    }

    [Fact]
    public void GetCodeLenses_ForAlias_UsesTheAliasEntryIdentity()
    {
        var module = Parse("""
            module CL.Alias

            error Bad { Invalid }
            type Pick: Integer
              check value > 0 rejects Bad.Invalid
              verify "boundary" { (1) == 1 }
            """);
        var store = new VerificationStateStore();
        store.Update(new VerificationResult(
            "type_Pick_boundary", "src.trulic", 6, 3, VerificationState.Verified));

        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module, "src.trulic", store));

        Assert.Equal("Pick", lens.FunctionName);
        Assert.Equal("verified", lens.Title);
    }

    [Fact]
    public void GetCodeLenses_WhenAllVerified_RendersVerified()
    {
        var module = Parse("""
            module CL.All

            pure F(n: Integer): Integer
            {
              return n * 2

              verify "F basic" {
                (2) == 4
              }
            }
            """);
        var store = new VerificationStateStore();
        store.Update(new VerificationResult(
            "F_F_basic", "src.trulic", 4, 3, VerificationState.Verified));

        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module, "src.trulic", store));
        Assert.Equal("verified", lens.Title);
    }

    [Fact]
    public void GetCodeLenses_WithOneFailed_RendersFailedCount()
    {
        var module = Parse("""
            module CL.Fail

            pure F(n: Integer): Integer
            {
              return n + 1

              verify "F basic" {
                (2) == 4
              }
            }
            """);
        var store = new VerificationStateStore();
        store.Update(new VerificationResult(
            "F_F_basic", "src.trulic", 4, 3, VerificationState.Failed));

        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module, "src.trulic", store));
        Assert.Equal("1 failed", lens.Title);
    }

    [Fact]
    public void RefusedClaimAlone_DoesNotReportVerification()
    {
        var module = Parse("""
            module CL.Refusal

            pure F(n: Integer): Integer {
                return n

                verify "identity" forall (n) {
                    (n) == n
                }
            }
            """);
        var store = new VerificationStateStore();
        store.Update(new VerificationResult("forall_F_identity", "src.trulic", 6, 5, VerificationState.Refused));

        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module, "src.trulic", store));
        Assert.Equal("1 refused", lens.Title);
    }

    [Fact]
    public void MixedFailures_ReportEachProblemAndOmitSuccesses()
    {
        var module = Parse("""
            module CL.Problems

            pure F(n: Integer): Integer {
                return n

                verify "values" {
                    (1) == 1
                    (2) == 2
                    (3) == 3
                }
                verify "identity" forall (n) {
                    (n) == n
                }
            }
            """);
        var store = new VerificationStateStore();
        store.Update(new VerificationResult("F_values_Case1", "src.trulic", 7, 9, VerificationState.Verified));
        store.Update(new VerificationResult("F_values_Case2", "src.trulic", 8, 9, VerificationState.Failed));
        store.Update(new VerificationResult("F_values_Case3", "src.trulic", 9, 9, VerificationState.Unverified));

        string Title() => Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module, "src.trulic", store)).Title;
        Assert.Equal("running…", Title());
        store.Update(new VerificationResult("forall_F_identity", "src.trulic", 11, 5, VerificationState.Refused));
        Assert.Equal("1 failed · 1 unverified · 1 refused", Title());
    }

    [Fact]
    public void GetCodeLenses_VerifiedWithRefusedClaim_RendersMixed()
    {
        var module = Parse("""
            module CL.Mixed

            pure F(n: Integer): Integer
            {
              return n * 2

              verify "F basic" {
                (2) == 4
              }
              verify "F doubles" forall (n) {
                (n) == n * 2
              }
            }
            """);
        var store = new VerificationStateStore();
        store.Update(new VerificationResult(
            "F_F_basic", "src.trulic", 4, 3, VerificationState.Verified));
        store.Update(new VerificationResult(
            "forall_F_F_doubles", "src.trulic", 7, 3, VerificationState.Refused));

        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module, "src.trulic", store));
        Assert.Equal("verified · 1 refused", lens.Title);
    }

    /// <summary>
    /// A forall claim Z3 refused and the sampler held (#922) is Verified but
    /// not proven, so the lens counts it apart from a proven claim.
    /// </summary>
    [Fact]
    public void GetCodeLenses_VerifiedWithSampledClaim_SaysHowManyWereSampled()
    {
        var module = Parse("""
            module CL.Sampled

            pure F(n: Integer): Integer
            {
              return n * 2

              verify "F basic" {
                (2) == 4
              }
              verify "F doubles" forall (n) {
                (n) == n * 2
              }
            }
            """);
        var store = new VerificationStateStore();
        store.Update(new VerificationResult(
            "F_F_basic", "src.trulic", 4, 3, VerificationState.Verified));
        store.Update(new VerificationResult(
            "forall_F_F_doubles", "src.trulic", 7, 3, VerificationState.Verified, SampledCases: 200));

        var lens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module, "src.trulic", store));
        Assert.Equal("verified · 1 sampled", lens.Title);
    }

    [Fact]
    public void GetCodeLenses_MultiAssertionBlock_LooksUpEachCase()
    {
        // A block with >1 assertion produces one entry per case (_CaseN);
        // the summary must look each one up, not the block name alone.
        var module = Parse("""
            module CL.Multi

            pure F(n: Integer): Integer
            {
              return n * 2

              verify "two" {
                (2) == 4
                (3) == 6
              }
            }
            """);
        var store = new VerificationStateStore();
        store.Update(new VerificationResult("F_two_Case1", "src.trulic", 4, 3, VerificationState.Verified));
        // Case2 missing → at least one obligation has no result yet.
        var runningLens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module, "src.trulic", store));
        Assert.Equal("running…", runningLens.Title);

        store.Update(new VerificationResult("F_two_Case2", "src.trulic", 5, 3, VerificationState.Verified));
        var verifiedLens = Assert.Single(VerifyCodeLensProvider.GetCodeLenses(module, "src.trulic", store));
        Assert.Equal("verified", verifiedLens.Title);
    }

    private static ParsedModule Parse(string source)
    {
        var (module, _) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        return module;
    }
}
