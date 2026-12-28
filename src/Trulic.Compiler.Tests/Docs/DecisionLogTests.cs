using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Docs;

public class DecisionLogTests
{
    [Fact]
    public void CounterexamplesKeepTheInputNamesInTheGuide()
    {
        var module = TrulicParser.Parse("""
            module Orders
            pure Fee(a: Integer, b: Integer): Integer {
                return a + b
                verify "zero" { (a: 1, b: 0) == 1 }
                verify "sum" forall (_a, b_) [#Policy] { (a: _a, b: b_) == _a }
            }
            [#Policy]: "Charge?" { decision "Add both." date "2026-06-12" because "Contract" }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var decision = Assert.Single(analysis.Decisions.Entries);
        const string reason = "The review sample failed (counter-example at case 8: _a = 1, b_ = 2).";
        decision.Review = Assert.Single(decision.Targets).Review = new(DocReviewStatus.Unconfirmed, [reason]);
        var system = DocSystemBuilder.Build([module], analysis).System;
        var log = DocumentationMarkdownEmitter.EmitDecisions(system)!;
        var page = DocumentationMarkdownEmitter.Emit(system, system.Modules.Single());
        const string escaped = @"The review sample failed (counter-example at case 8: \_a = 1, b\_ = 2).";
        Assert.Equal(2, log.Split(escaped).Length - 1);
        Assert.Equal(1, page.Split(escaped).Length - 1);
        Assert.Equal(3, Html(system, log).Split(reason).Length - 1);
    }

    [Fact]
    public void OnlyTheAnnotatedRowLinksToTheQuestion()
    {
        var module = TrulicParser.Parse("""
            module Orders
            pure Fee(n: Integer): Integer {
                return n [#Policy]
                verify "normal" {
                    (1) == 1 [#1]
                    (2) == 2
                }
            }
            [#1]: "One?" { reference [#Policy] }
            [#Policy]: "Charge?" {
                context "Price list"
                because "Contract"
                decision "Keep it."
                date "2026-06-12"
                reference [#1]
            }
            """);
        var system = Build(module);
        var entries = system.Decisions;
        Assert.Equal([("Orders.1", DocDecisionStatus.Open), ("Orders.Policy", DocDecisionStatus.Settled)],
            entries.Select(d => (d.Id, d.Status)));
        Assert.Equal(["decision", "date", "because", "context", "reference"], entries[1].Fields.Select(f => f.Kind));
        Assert.Equal("Orders.Policy", Assert.Single(entries[0].Fields).Decision);
        var log = DocumentationMarkdownEmitter.EmitDecisions(system)!;
        Assert.Contains("[Charge?](DECISIONS.md#/decision/Orders.Policy)", log, StringComparison.Ordinal);
        Assert.Contains("[One?](DECISIONS.md#/decision/Orders.1)", log, StringComparison.Ordinal);
        var page = DocumentationMarkdownEmitter.Emit(system, system.Modules.Single());
        var rows = page.Split('\n').Where(line => line.Contains("==", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Contains("[One?](DECISIONS.md#/decision/Orders.1)", rows[0], StringComparison.Ordinal);
        Assert.Contains("id=\"/target/5-9\"", rows[0], StringComparison.Ordinal);
        Assert.DoesNotContain("One?", rows[1], StringComparison.Ordinal);
        var html = Html(system, log);
        foreach (var anchor in new[] { "decisions/decision/Orders.1", "decisions/decision/Orders.Policy", "m-Orders/target/5-9" })
        {
            Assert.Contains($"id=\"{anchor}\"", html, StringComparison.Ordinal);
            Assert.Contains($"href=\"#{anchor}\"", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AReferenceToAnUnavailablePageDoesNotImplyProtection()
    {
        var orders = TrulicParser.Parse("""
            module Orders [#Fee]
            pure Cost(n: Integer): Integer {
                return n
                verify "identity" { (1) == 1 [#Rates.Terms] }
            }
            [#Fee]: "Charge?" { reference [#Rates.Terms] }
            """);
        var rates = TrulicParser.Parse("""
            module Rates [#Terms]
            [#Terms]: "How much?"
            const Wrong: Integer = "bad"
            """);
        var analysis = SemanticAnalyzer.Analyze([orders, rates]);
        var system = DocSystemBuilder.Build([orders, rates], analysis, documented: new HashSet<string> { "Orders" }).System;
        Assert.DoesNotContain("\"decisionTarget\"", DocumentationJsonEmitter.Emit(system), StringComparison.Ordinal);
        var citation = Assert.Single(Assert.Single(system.Decisions).Fields);
        Assert.Equal(new DocDecisionField("reference", "Unavailable decision", null, null, null), citation);
    }

    [Fact]
    public void SharedDecisionInheritsProtectionAcrossModulesWithoutImports()
    {
        var publicModule = TrulicParser.Parse("""
            module Orders [#Policies.HiddenTerms, #Public]
            [#Public]: "Public question" { reference [#Policies.HiddenTerms] }
            """);
        var definitions = TrulicParser.Parse("""
            module Policies
            [#HiddenTerms]: "Confidential text" { reference "https://example.com/hidden" }
            """);
        var secret = TrulicParser.Parse("""
            module Billing
            tag Secret redacts
            pure Fee(pin: @Secret Integer): Integer {
                return pin [#Policies.HiddenTerms]
                verify "identity" { (2) == 2 }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([publicModule, definitions, secret]);
        Assert.Single(analysis.Diagnostics, d => d.Code == DiagnosticCodes.RestrictedDecision);
        var system = Build(publicModule, definitions, secret);
        var json = DocumentationJsonEmitter.Emit(system);
        using var tree = JsonDocument.Parse(json);
        var restricted = Assert.Single(tree.RootElement.GetProperty("decisions").EnumerateArray(), e => e.GetProperty("restricted").GetBoolean());
        Assert.Equal(["status", "restricted"], restricted.EnumerateObject().Select(p => p.Name));
        Assert.All(system.Modules, m => Assert.Null(m.SourceFile));
        var log = DocumentationMarkdownEmitter.EmitDecisions(system)!;
        foreach (var output in new[] { json, log, Html(system, log) })
        {
            Assert.Contains("Public question", output, StringComparison.Ordinal);
            Assert.Contains("Restricted decision", output, StringComparison.Ordinal);
            Assert.DoesNotContain("HiddenTerms", output, StringComparison.Ordinal);
            Assert.DoesNotContain("Confidential text", output, StringComparison.Ordinal);
            Assert.DoesNotContain("example.com/hidden", output, StringComparison.Ordinal);
        }
    }

    private static DocSystem Build(params ParsedModule[] modules)
    {
        var config = TrulicProjectConfig.Empty with { Docs = DocsConfig.Default with { Source = DocsConfig.Embedded } };
        var analysis = SemanticAnalyzer.Analyze(modules, config);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return DocSystemBuilder.Build(modules, analysis, config, new DocRunFacts
        {
            SourceFiles = modules.ToDictionary(m => m.Name, m => m.Name + ".trulic", StringComparer.Ordinal),
        }).System;
    }

    private static string Html(DocSystem system, string log) =>
        DocumentationHtmlEmitter.Emit(system, [new("decisions", "Decision log", log, null),
            .. DocumentationMarkdownEmitter.ModulePages(system, "mark")], "", "mark");
}
