using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class DocEvidenceScopeTests
{
    public static TheoryData<ClaimResult, string, string> Results => new()
    {
        { new ClaimResult.NotRun(), "not run", "" },
        { new ClaimResult.NoResult(), "no result", "" },
        { new ClaimResult.Verified(), "verified", "listed examples checked" },
        { new ClaimResult.Proven(null), "proven", "proved for every input in the stated scope; value comparisons assume applicable preconditions" },
        { new ClaimResult.Sampled(40), "sampled(40)", "random samples checked; not a proof" },
        { new ClaimResult.Refused(), "refused", "" },
        { new ClaimResult.Unverified(), "unverified", "" },
        { new ClaimResult.Failed(), "failed", "" },
        { new ClaimResult.Skipped(), "skipped: rows failed", "" },
    };

    [Theory]
    [MemberData(nameof(Results))]
    public void ClaimScopeFollowsRecordedResult(ClaimResult result, string label, string scope)
    {
        var module = TrulicParser.Parse("""
            module Test.Scope
            pure Identity(n: Integer): Integer
              verify "restricted" forall (n) where n >= 0 {
                (n) == n
              }
            { return n; }
            """);
        var model = DocSystemBuilder.Build([module]).System;
        var docs = model.Modules.Single();
        var function = docs.Functions.Single();
        docs = docs with { Functions = [function with { ForallClaims = [function.ForallClaims.Single() with { Result = result }] }] };
        var md = DocumentationMarkdownEmitter.Emit(model, docs);
        var scopeText = scope.Length == 0 ? "" : " — " + scope;
        var line = md.Split('\n').Single(l => l.Contains("**restricted**", StringComparison.Ordinal));
        line = System.Text.RegularExpressions.Regex.Replace(line, "<a id=\"[^\"]*\"></a>", "");
        Assert.Equal($"- **restricted** _[{label}]_{scopeText} — `forall (n) where n >= 0`", line);
        var html = DocRender.Html([module], [new HtmlDocPage("scope", "Scope", md, module.Name)], null, "");
        var htmlLine = html.Split('\n').Single(l => l.Contains("<strong>restricted</strong>", StringComparison.Ordinal));
        Assert.Equal($"restricted [{label}]{scopeText} — forall (n) where n >= 0",
            System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(htmlLine, "<[^>]+>", "")));
    }

    [Fact]
    public void Orders_ShowPaymentCheckAndHonestClaimScopes()
    {
        var module = TrulicParser.Parse(File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "examples", "Orders.trulic")));
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "AmountDue");
        var results = new Dictionary<string, ClaimResult>();
        var row = function.VerifyBlocks.Single();
        var proof = function.ForallBlocks.Single();
        results[DocVerificationStatus.KeyFor("Commerce.Orders.AmountDue", DocVerificationStatus.Verify, row.Location.Line, row.Location.Column)] = new ClaimResult.Verified();
        results[DocVerificationStatus.KeyFor("Commerce.Orders.AmountDue", DocVerificationStatus.Forall, proof.Location.Line, proof.Location.Column)] = new ClaimResult.Proven(null);
        var md = DocRender.Markdown(module, null, out _, DocRender.Claims(results));
        Assert.Equal("| `Draft` | → `Paid` `check amount == Total rejects OrderError.InvalidPayment { Expected: Total, Received: amount }` | not allowed | → `Cancelled` |", md.Split('\n').Single(l => l.StartsWith("| `Draft` |", StringComparison.Ordinal)));
        Assert.Equal("- **discount applies to the total** _[verified]_ — listed examples checked", md.Split('\n').Single(l => l.Contains("**discount applies to the total**", StringComparison.Ordinal)));
        Assert.EndsWith("**no discount leaves the total unchanged** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (order)`", md.Split('\n').Single(l => l.Contains("**no discount leaves the total unchanged**", StringComparison.Ordinal)));
        Assert.Equal("  - `(order, 0.0)` == order.Total", md.Split('\n').Single(l => l.Contains("`(order, 0.0)`", StringComparison.Ordinal)));
    }

    [Fact]
    public void EachArrowKeepsItsChecksInSourceOrder()
    {
        var md = DocRender.Markdown(TrulicParser.Parse("""
            module Test.Checks
            error Fault { Bad }
            union State {
              Draft
              Paid
              Closed
              transitions {
                Pay(amount: Integer) {
                  Draft => Paid when amount > 0
                    check amount > 1 rejects Fault.Bad
                    check amount < 20 rejects Fault.Bad
                  Draft => Closed
                    check amount == 0 rejects Fault.Bad
                }
                Touch: Paid => unchanged
              }
            }
            """));
        Assert.Equal("| `Draft` | → `Paid` when `amount > 0` `check amount > 1 rejects Fault.Bad` `check amount < 20 rejects Fault.Bad`; → `Closed` `check amount == 0 rejects Fault.Bad` | not allowed |", md.Split('\n').Single(l => l.StartsWith("| `Draft` |", StringComparison.Ordinal)));
        Assert.Equal("| `Paid` | not allowed | keeps `Paid` (plain arrow; no row owed) |", md.Split('\n').Single(l => l.StartsWith("| `Paid` |", StringComparison.Ordinal)));
    }
}
