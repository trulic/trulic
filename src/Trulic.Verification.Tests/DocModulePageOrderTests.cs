using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Testing;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The first screen of a module page (#1380, #1384): what the module
/// decides, whether its claims hold, and its first rule, before the
/// declarations that support it. Measured on the real <c>Commerce.Orders</c>
/// example with the claims its build runs.
/// </summary>
public sealed class DocModulePageOrderTests
{
    [Fact]
    public void CommerceOrders_StatesPurposeClaimsAndFirstRuleBeforeItsDetails()
    {
        var path = Path.Combine(GoldenFile.RepoRoot(), "examples", "Orders.trulic");
        var run = VerifyRunner.RunFiles([path]);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        var docs = DocSystemBuilder.Build(run.Modules, run.Analysis!, null, new DocRunFacts
        {
            Claims = DocClaimStatusMap.Build(run.Modules, run.Results, run.SkippedClaims),
            ModuleBadges = DocClaimStatusMap.BuildModuleRollup(run.Modules, run.Results),
            Evidence = DocEvidenceEntries.From(run, null),
        }).System;
        var page = DocumentationMarkdownEmitter.Emit(docs, Assert.Single(docs.Modules));

        Assert.StartsWith("""
            # Module: Commerce.Orders

            ## Rationale

            > An order's amount due is its total less a discount, and an unpaid draft
            > is overdue once the supplied clock passes its due date.

            **Claims:** verified

            ## Functions

            <a id="/declarations/function/416d6f756e74447565"></a>

            ### `pure AmountDue`(order: [Order](Commerce.Orders.md#/declarations/entity/4f72646572), discount: [Rate](Commerce.Orders.md#/declarations/alias/52617465)): [Money](Commerce.Orders.md#/declarations/alias/4d6f6e6579)

            **Rule:** `order.Total * (1.0 - discount)`

            **Verified behaviors:**

            """.Replace("\r\n", "\n"), page, StringComparison.Ordinal);

        // Every public function comes before the declarations that support
        // it, and states its rule once, above its rows and claims.
        var functions = page.IndexOf("\n## Functions\n", StringComparison.Ordinal);
        var details = new[] { "\n## Types\n", "\n## Unions\n", "\n## Errors\n", "\n## Entities\n" }
            .Select(heading => page.IndexOf(heading, StringComparison.Ordinal)).ToArray();
        Assert.All(details, at => Assert.True(at > functions));
        var sections = page[functions..details.Min()].Split("\n### ").Skip(1).ToArray();
        Assert.Equal(new[] { "`pure AmountDue`", "`contextual IsOverdue`" }, sections.Select(s => s[..s.IndexOf('(')]));
        Assert.All(sections, section =>
        {
            var rule = section.IndexOf("**Rule:**", StringComparison.Ordinal);
            Assert.True(rule >= 0);
            Assert.Equal(rule, section.LastIndexOf("**Rule:**", StringComparison.Ordinal));
            foreach (var example in new[] { "**Verified behaviors:**", "**Forall claims:**", "**Verified through callers:**" })
            {
                var at = section.IndexOf(example, StringComparison.Ordinal);
                Assert.True(at == -1 || at > rule, example);
            }
        });
        Assert.Equal(1, page.Split("order.Total * (1.0 - discount)").Length - 1);

        // The supporting declarations, the module figure and the trust report stay.
        foreach (var heading in new[] { "### `Money`", "### `Rate`", "### `OrderStatus`", "### `OrderError`", "### `Order`", "## Module evidence", "## Trust" })
            Assert.Equal(2, page.Split("\n" + heading + "\n").Length);
    }
}
