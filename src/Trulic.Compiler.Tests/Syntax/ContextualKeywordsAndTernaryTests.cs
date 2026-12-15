using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Contextual keyword demotion (#1666) and the ternary conditional expression
/// <c>cond ? a : b</c> (#1420): parser acceptance, precedence, unparenthesized
/// nesting ban, rounding-operand guard (<c>TRULIC1012</c>), formatter
/// round-trip, and <see cref="DocRule.Conditional"/> emission.
/// </summary>
public sealed class ContextualKeywordsAndTernaryTests
{
    [Fact]
    public void ContextualKeywords_ParseAsDomainIdentifiers_AndRoundTripFormatted()
    {
        const string source = """
            module Probe.Contextual

            rationale {
              Module-level rationale blocks still lex as raw prose.
            }

            shape Lease {
              Floor: Integer
              Ceiling: Rational
              Rationale: String
            }

            enum Side {
              Home
              Away
            }

            pure Transfer(to: Integer, by: Integer, on: Integer, tag: Integer, when: Integer, where: Integer, it: Integer, rationale: Integer): Integer
              verify "uses contextual names everywhere" {
                (1, 2, 3, 4, 5, 6, 7, 8) == 36
              }
            {
              return to + by + on + tag + when + where + it + rationale;
            }

            pure Quantize(lease: Lease, side: Side): Rational
              verify "uses contextual rounding and member names" {
                (Lease { Floor: 1, Ceiling: 5.55, Rationale: "ok" }, Side.Away) == 5.55
              }
            {
              let base = side == Side.Away ? lease.Ceiling : lease.Floor;
              return base rounded Floor to 2;
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.NotNull(module);
        Assert.NotNull(module!.Rationale);

        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var formatted = Formatter.Format(source).Output!;
        var formattedAgain = Formatter.Format(formatted).Output!;
        Assert.Equal(formatted, formattedAgain);

        var (_, reparseDiags) = TrulicParser.TryParse(formatted);
        Assert.DoesNotContain(reparseDiags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("a / b rounded HalfUp to 2 ? 1 : 0")]
    [InlineData("cond ? a / b rounded HalfUp to 2 : 0.00")]
    [InlineData("cond ? 0.00 : a / b rounded HalfUp to 2")]
    public void RoundedOperandDirectlyInTernary_ReportsTrulic1012(string expr)
    {
        var source = $$"""
            module Probe.RoundedTernary

            pure F(cond: Boolean, a: Decimal, b: Decimal): Decimal {
              return {{expr}};
            }
            """;

        var (_, parseDiags) = TrulicParser.TryParse(source);
        Assert.Contains(parseDiags, d => d.Code == DiagnosticCodes.AmbiguousRoundedOperand);
    }

    [Fact]
    public void ParenthesizedRoundedInTernary_ParsesAndFormatsWithParensPreserved()
    {
        const string source = """
            module Probe.RoundedTernaryOk

            error MathError {
              Zero
            }

            pure F(cond: Boolean, a: Rational, b: Rational): Rational
              rejects MathError
              check b != 0 rejects MathError.Zero
              verify "both" {
                (cond: true, a: 5.00, b: 2.00) == 2.50
                (cond: false, a: 5.00, b: 2.00) == 2.00
                (cond: true, a: 5.00, b: 0.00) rejects MathError.Zero
              }
            {
              return cond ? (a / b rounded HalfUp to 2) : (a / b rounded Floor to 0);
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var analysis = SemanticAnalyzer.Analyze([module!]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var formatted = Formatter.Format(source).Output!;
        Assert.Contains("(a / b rounded HalfUp to 2)", formatted, StringComparison.Ordinal);
        Assert.Contains("(a / b rounded Floor to 0)", formatted, StringComparison.Ordinal);
        Assert.Equal(formatted, Formatter.Format(formatted).Output!);
        var (_, reparseDiags) = TrulicParser.TryParse(formatted);
        Assert.DoesNotContain(reparseDiags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("a ? b ? c : d : e")]
    [InlineData("a ? b : c ? d : e")]
    [InlineData("a ? b : c ? d : e ? f : g")]
    public void UnparenthesizedNestedTernary_IsRejected(string expr)
    {
        var source = $$"""
            module Probe.NestedTernary

            pure F(a: Boolean, b: Boolean, c: Boolean, d: Integer, e: Integer, f: Integer, g: Integer): Integer {
              return {{expr}};
            }
            """;

        var (_, parseDiags) = TrulicParser.TryParse(source);
        Assert.Contains(parseDiags, d => d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("nested", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("a ? (b ? 1 : 2) : 3")]
    [InlineData("a ? 1 : (b ? 2 : 3)")]
    [InlineData("(a ? b : !b) ? 1 : 2")]
    public void ParenthesizedNestedTernary_ParsesAndFormatsIdempotently(string expr)
    {
        var source = $$"""
            module Probe.ParenNestedTernary

            pure F(a: Boolean, b: Boolean): Integer
              verify "case" {
                (true, true) == 1
              }
            {
              return {{expr}};
            }
            """;

        var (_, parseDiags) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var formatted = Formatter.Format(source).Output!;
        Assert.Equal(formatted, Formatter.Format(formatted).Output!);
        var (_, reparseDiags) = TrulicParser.TryParse(formatted);
        Assert.DoesNotContain(reparseDiags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void TernaryPrecedence_WithLambdaWithOrAndArithmetic_MatchesSpec()
    {
        const string source = """
            module Probe.Precedence

            shape Box {
              A: Integer
            }

            pure LambdaBody(xs: List<Integer>): List<Integer> {
              return xs.map(x => x > 0 ? x : 0);
            }

            pure WithInsideBranch(cond: Boolean, r: Box): Box {
              return cond ? r with { A: 1 } : r;
            }

            pure WithOutsideTernary(cond: Boolean, r1: Box, r2: Box): Box {
              return (cond ? r1 : r2) with { A: 1 };
            }

            pure OrInCondition(a: Boolean, b: Boolean): Integer {
              return a || b ? 1 : 0;
            }

            pure TernaryInSum(a: Boolean): Integer {
              return (a ? 1 : 2) + 1;
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);

        var analysis = SemanticAnalyzer.Analyze([module!]);
        Assert.DoesNotContain(analysis.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);

        var funcs = module!.Declarations.OfType<FunctionDeclarationSyntax>().ToDictionary(f => f.Name!);

        var withInside = Assert.IsType<TernaryExpressionSyntax>(
            Assert.IsType<ReturnStatementSyntax>(funcs["WithInsideBranch"].Body!.Statements.Single()).Value);
        Assert.IsType<WithExpressionSyntax>(withInside.ThenBranch);

        var withOutside = Assert.IsType<WithExpressionSyntax>(
            Assert.IsType<ReturnStatementSyntax>(funcs["WithOutsideTernary"].Body!.Statements.Single()).Value);
        Assert.IsType<TernaryExpressionSyntax>(withOutside.Base);

        var orCond = Assert.IsType<TernaryExpressionSyntax>(
            Assert.IsType<ReturnStatementSyntax>(funcs["OrInCondition"].Body!.Statements.Single()).Value);
        Assert.Equal("||", Assert.IsType<BinaryExpressionSyntax>(orCond.Condition).Operator);

        var formatted = Formatter.Format(source).Output!;
        Assert.Equal(formatted, Formatter.Format(formatted).Output!);
        Assert.Contains("(cond ? r1 : r2) with", formatted, StringComparison.Ordinal);
        Assert.Contains("(a ? 1 : 2) + 1", formatted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a ? 1")]
    [InlineData("a ?")]
    [InlineData("a ? : 1")]
    [InlineData("a ?? b")]
    [InlineData("a?.B")]
    public void MalformedTernaryAndUnsupportedQuestionOperators_AreRejected(string expr)
    {
        var source = $$"""
            module Probe.BadTernary

            pure F(a: Boolean, b: Boolean): Integer {
              return {{expr}};
            }
            """;

        var (_, parseDiags) = TrulicParser.TryParse(source);
        Assert.Contains(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void TernaryTyping_RejectsNonBooleanConditionAndIncompatibleBranches()
    {
        const string source = """
            module Probe.BadTypes

            pure BadCond(n: Integer): Integer {
              return n ? 1 : 2;
            }

            pure BadBranches(flag: Boolean): Integer {
              return flag ? 1 : "two";
            }
            """;

        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
        Assert.True(errors.Count >= 2, string.Join("\n", errors.Select(e => $"{e.Code}: {e.Message}")));
    }

    [Fact]
    public void DocSystem_LiftsTopLevelTernaryToConditionalRule_AndRendersMarkdownJsonAndHtml()
    {
        const string source = """
            module Probe.ConditionalDocs

            pure Discount(vip: Boolean): Rational
              verify "tiers" {
                (true) == 0.20
                (false) == 0.00
              }
            {
              return vip ? 0.20 : 0.00;
            }

            pure Inline(vip: Boolean): Rational
              verify "inline" {
                (true) == 1.20
                (false) == 1.00
              }
            {
              return 1.00 + (vip ? 0.20 : 0.00);
            }
            """;

        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var fn = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "Discount");
        var ret = Assert.IsType<ReturnStatementSyntax>(fn.Body!.Statements.Single());
        var ternary = Assert.IsType<TernaryExpressionSyntax>(ret.Value);

        var outcomes = new DocOutcomeEvidence[]
        {
            new(new DocOutcomeId("Probe.ConditionalDocs.Discount", ternary.Location.Line, ternary.Location.Column, BranchSiteKind.If, 1),
                DocCoverageKind.ByExample, true, [new DocEvidenceReference("Probe.ConditionalDocs.Discount", "Discount_tiers_Case1", DocEvidenceReferenceKind.Row)]),
            new(new DocOutcomeId("Probe.ConditionalDocs.Discount", ternary.Location.Line, ternary.Location.Column, BranchSiteKind.If, 0),
                DocCoverageKind.ByExample, true, [new DocEvidenceReference("Probe.ConditionalDocs.Discount", "Discount_tiers_Case2", DocEvidenceReferenceKind.Row)]),
        };
        var owner = new DocOwnerEvidence(2, DocCoverageCounts.Of(outcomes), null, outcomes, null);
        var evidence = new DocEvidenceReport(
            new Dictionary<string, DocOwnerEvidence>(StringComparer.Ordinal) { ["Probe.ConditionalDocs.Discount"] = owner },
            new Dictionary<string, DocOwnerEvidence>(StringComparer.Ordinal) { ["Probe.ConditionalDocs"] = owner });

        var build = DocSystemBuilder.Build([module], analysis, run: new DocRunFacts { Evidence = evidence });
        var system = build.System;
        var docMod = Assert.Single(system.Modules);

        var discountDoc = docMod.Functions.Single(f => f.Name == "Discount");
        var condRule = Assert.IsType<DocRule.Conditional>(discountDoc.Rule);
        Assert.Equal(new DocValue.Shown("vip", null), condRule.Condition);
        Assert.Equal(new DocValue.Shown("0.20", null), condRule.Then);
        Assert.Equal(new DocValue.Shown("0.00", null), condRule.Else);
        Assert.Equal(1, condRule.ThenOutcome.Ordinal);
        Assert.Equal(0, condRule.ElseOutcome.Ordinal);
        Assert.Equal(BranchSiteKind.If, condRule.ThenOutcome.Kind);

        var inlineDoc = docMod.Functions.Single(f => f.Name == "Inline");
        var formulaRule = Assert.IsType<DocRule.Formula>(inlineDoc.Rule);
        Assert.Equal(new DocValue.Shown("1.00 + (vip ? 0.20 : 0.00)", null), formulaRule.Text);

        var json = DocumentationJsonEmitter.Emit(system);
        using var parsed = JsonDocument.Parse(json);
        Assert.Equal(DocSystem.ArtifactVersion, parsed.RootElement.GetProperty("version").GetString());
        var discountJsonRule = parsed.RootElement
            .GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("rule");
        Assert.Equal("conditional", discountJsonRule.GetProperty("kind").GetString());
        Assert.Equal(1, discountJsonRule.GetProperty("thenOutcome").GetProperty("ordinal").GetInt32());
        Assert.Equal(0, discountJsonRule.GetProperty("elseOutcome").GetProperty("ordinal").GetInt32());

        var markdown = DocumentationMarkdownEmitter.Emit(system, docMod);
        Assert.Contains("| when | result | shown by |", markdown, StringComparison.Ordinal);
        Assert.Contains("| `vip` | `0.20` |", markdown, StringComparison.Ordinal);
        Assert.Contains("| _otherwise_ | `0.00` |", markdown, StringComparison.Ordinal);
        Assert.Contains("`1.00 + (vip ? 0.20 : 0.00)`", markdown, StringComparison.Ordinal);

        var html = DocumentationHtmlEmitter.Emit(
            system,
            [new HtmlDocPage("m-" + docMod.Name, docMod.Name, markdown, docMod.Name)],
            "");
        Assert.Contains("<th>when</th>", html, StringComparison.Ordinal);
        Assert.Contains("<em>otherwise</em>", html, StringComparison.Ordinal);
    }
}
