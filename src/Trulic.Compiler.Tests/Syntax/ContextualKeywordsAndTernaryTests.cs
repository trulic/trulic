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
            {
              return to + by + on + tag + when + where + it + rationale

              verify "uses contextual names everywhere" {
                (1, 2, 3, 4, 5, 6, 7, 8) == 36
              }
            }

            pure Quantize(lease: Lease, side: Side): Rational
            {
              let base = side == Side.Away ? lease.Ceiling : lease.Floor
              return base rounded Floor to 2

              verify "uses contextual rounding and member names" {
                (Lease { Floor: 1, Ceiling: 5.55, Rationale: "ok" }, Side.Away) == 5.55
              }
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
              return {{expr}}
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
            {
              return cond ? (a / b rounded HalfUp to 2) : (a / b rounded Floor to 0)

              verify "both" {
                (cond: true, a: 5.00, b: 2.00) == 2.50
                (cond: false, a: 5.00, b: 2.00) == 2.00
                (cond: true, a: 5.00, b: 0.00) rejects MathError.Zero
              }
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
              return {{expr}}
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
            {
              return {{expr}}

              verify "case" {
                (true, true) == 1
              }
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
              return xs.map(x => x > 0 ? x : 0)
            }

            pure WithInsideBranch(cond: Boolean, r: Box): Box {
              return cond ? r with { A: 1 } : r
            }

            pure WithOutsideTernary(cond: Boolean, r1: Box, r2: Box): Box {
              return (cond ? r1 : r2) with { A: 1 }
            }

            pure OrInCondition(a: Boolean, b: Boolean): Integer {
              return a || b ? 1 : 0
            }

            pure TernaryInSum(a: Boolean): Integer {
              return (a ? 1 : 2) + 1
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
              return {{expr}}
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
              return n ? 1 : 2
            }

            pure BadBranches(flag: Boolean): Integer {
              return flag ? 1 : "two"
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
            {
              return vip ? 0.20 : 0.00

              verify "tiers" {
                (true) == 0.20
                (false) == 0.00
              }
            }

            pure Inline(vip: Boolean): Rational
            {
              return 1.00 + (vip ? 0.20 : 0.00)

              verify "inline" {
                (true) == 1.20
                (false) == 1.00
              }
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
            new(new DocOutcomeId("Probe.ConditionalDocs.Discount", ternary.DecisionLocation.Line, ternary.DecisionLocation.Column, BranchSiteKind.If, 1),
                DocCoverageKind.ByExample, true, [new DocEvidenceReference("Probe.ConditionalDocs.Discount", "Discount_tiers_Case1", DocEvidenceReferenceKind.Row)]),
            new(new DocOutcomeId("Probe.ConditionalDocs.Discount", ternary.DecisionLocation.Line, ternary.DecisionLocation.Column, BranchSiteKind.If, 0),
                DocCoverageKind.ByExample, true, [new DocEvidenceReference("Probe.ConditionalDocs.Discount", "Discount_tiers_Case2", DocEvidenceReferenceKind.Row)]),
        };
        var owner = new DocOwnerEvidence(2, DocCoverageCounts.Of(outcomes), null, outcomes, null);
        var evidence = new DocEvidenceReport(
            new Dictionary<string, DocOwnerEvidence>(StringComparer.Ordinal) { ["Probe.ConditionalDocs.Discount"] = owner },
            new Dictionary<string, DocOwnerEvidence>(StringComparer.Ordinal) { ["Probe.ConditionalDocs"] = owner });

        var build = DocSystemBuilder.Build([module], analysis, run: new DocRunFacts { Evidence = evidence, EvidenceRevision = DocSystemBuilder.SourceDigest([module]) });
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
        Assert.Contains("| vip is true (`vip`) | `0.20` |", markdown, StringComparison.Ordinal);
        Assert.Contains("| vip is false | `0.00` |", markdown, StringComparison.Ordinal);
        Assert.Contains("`1.00 + (vip ? 0.20 : 0.00)`", markdown, StringComparison.Ordinal);

        var html = DocumentationHtmlEmitter.Emit(
            system,
            [new HtmlDocPage("m-" + docMod.Name, docMod.Name, markdown, docMod.Name)],
            "");
        Assert.Contains("<th>when</th>", html, StringComparison.Ordinal);
        Assert.Contains("<td>vip is false</td>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ConditionalDocs_PreserveMultilineBlocksAndLiteralBackticksInMarkdownAndHtml()
    {
        const string source = """
            module Probe.MultilineAndBacktickDocs

            rationale {
            ~~~text `note`
            *literal*
            ~~~
            }

            pure Multiline(flag: Boolean, x: Integer): String
            {
              return flag ? match x {
                0 => "zero"
                _ => "other"
              } : "a`b`c"

              verify "branches" {
                (true, 0) == "zero"
                (true, 1) == "other"
                (false, 0) == "a`b`c"
              }
            }

            pure DoubleBacktick(flag: Boolean, x: Integer): String
            {
              return flag ? match x {
                0 => "zero"
                _ => "other"
              } : "a``b"

              verify "double backticks" {
                (true, 0) == "zero"
                (true, 1) == "other"
                (false, 0) == "a``b"
              }
            }

            pure InlineTable(flag: Boolean): String
            {
              return flag ? "ok" : "a`b`c"

              verify "inline backticks" {
                (true) == "ok"
                (false) == "a`b`c"
              }
            }
            """;

        var (mod, parseDiags) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var analysis = SemanticAnalyzer.Analyze([mod!]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var system = DocSystemBuilder.Build([mod!], analysis).System;
        var docMod = Assert.Single(system.Modules);
        var markdown = DocumentationMarkdownEmitter.Emit(system, docMod);

        var multilineStart = markdown.IndexOf("### `pure Multiline`", StringComparison.Ordinal);
        var doubleStart = markdown.IndexOf("### `pure DoubleBacktick`", StringComparison.Ordinal);
        var inlineStart = markdown.IndexOf("### `pure InlineTable`", StringComparison.Ordinal);
        Assert.True(multilineStart >= 0 && doubleStart > multilineStart && inlineStart > doubleStart);

        var multilineSection = markdown[multilineStart..doubleStart];
        var doubleSection = markdown[doubleStart..inlineStart];
        var inlineSection = markdown[inlineStart..];

        Assert.DoesNotContain("match x { 0 => \"zero\" _ => \"other\" }", multilineSection, StringComparison.Ordinal);
        var fenceStart = multilineSection.IndexOf("```trulic\nmatch x", StringComparison.Ordinal);
        Assert.True(fenceStart >= 0, $"Expected fenced multiline match block in:\n{multilineSection}");
        var bodyStart = fenceStart + "```trulic\n".Length;
        var fenceEnd = multilineSection.IndexOf("\n```", bodyStart, StringComparison.Ordinal);
        Assert.True(fenceEnd > bodyStart);
        var renderedMatch = multilineSection[bodyStart..fenceEnd];
        Assert.Contains('\n', renderedMatch);
        var reparsed = TrulicParser.TryParse($"module Probe.Reparse\npure F(x: Integer): String {{ return {renderedMatch} }}");
        Assert.DoesNotContain(reparsed.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // Pin each section independently so a regression in either WriteConditionalBranch or CodeCell fails.
        Assert.Contains("flag is true (`flag`):\n\n", multilineSection, StringComparison.Ordinal);
        Assert.Contains("flag is false:\n\n``\"a`b`c\"``\n", multilineSection, StringComparison.Ordinal);
        Assert.Contains("flag is false:\n\n```\"a``b\"```\n", doubleSection, StringComparison.Ordinal);
        Assert.Contains("| flag is false | ``\"a`b`c\"`` |", inlineSection, StringComparison.Ordinal);

        var html = DocumentationHtmlEmitter.Emit(
            system,
            [new HtmlDocPage("m-" + docMod.Name, docMod.Name, markdown, docMod.Name)],
            "");
        Assert.Contains("<p><code>\"a`b`c\"</code></p>", html, StringComparison.Ordinal);
        Assert.Contains("<p><code>\"a``b\"</code></p>", html, StringComparison.Ordinal);
        Assert.Contains("<td><code>\"a`b`c\"</code></td>", html, StringComparison.Ordinal);
        Assert.Contains("<h3><code>pure InlineTable</code>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<code>\"a</code>b<code>c\"</code>", html, StringComparison.Ordinal);
        Assert.Contains("<pre class=\"code\" data-lang=\"text\">\n*literal*\n</pre>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<em>literal</em>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ContextualWordsInModuleAndImportPaths_PreserveRationaleAndImportLists()
    {
        const string lib = """
            module Probe.rationale

            shape Item {
              Value: Integer
            }
            """;
        const string consumer = """
            module Probe.tag

            import Probe.rationale { Item }

            rationale {
              A module whose path ends in `tag` and imports from `rationale` still parses its rationale block.
            }

            pure ValueOf(item: Item): Integer
            {
              return item.Value

              verify "reads item" {
                (Item { Value: 7 }) == 7
              }
            }
            """;

        var (libMod, libDiags) = TrulicParser.TryParse(lib);
        var (conMod, conDiags) = TrulicParser.TryParse(consumer);
        Assert.DoesNotContain(libDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(conDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.NotNull(conMod!.Rationale);
        Assert.Contains("rationale block", conMod.Rationale!.Text, StringComparison.Ordinal);

        var analysis = SemanticAnalyzer.Analyze([libMod!, conMod]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // Same-line rationale block after module header (including path ending in `as`) still lexes as raw prose.
        var (sameLine, sameLineDiags) = TrulicParser.TryParse("module Probe.Inline rationale { Plain prose. }\npure F(): Integer { return 1 }");
        Assert.DoesNotContain(sameLineDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("Plain prose.", sameLine!.Rationale?.Text);

        var (sameLineAs, sameLineAsDiags) = TrulicParser.TryParse("module Probe.as rationale { Plain prose. }\npure F(): Integer { return 1 }");
        Assert.DoesNotContain(sameLineAsDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("Plain prose.", sameLineAs!.Rationale?.Text);

        var (importAs, importAsDiags) = TrulicParser.TryParse("module Probe.Use\nimport as rationale { Plain prose. }\npure F(): Integer { return 1 }");
        Assert.DoesNotContain(importAsDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("Plain prose.", importAs!.Rationale?.Text);
    }

    [Fact]
    public void CheckIdentifierInExpressionStatementsAndArms_AllowsMinusWithAndRounded()
    {
        const string source = """
            module Probe.CheckExpr

            shape Box {
              A: Integer
            }

            pure Sub(check: Integer): Integer
            {
              return match check {
                0 => 0
                _ => check - 1
              }

              verify "subtracts from check" {
                (5) == 4
              }
            }

            pure Update(check: Box): Box
            {
              return match check {
                _ => check with { A: 2 }
              }

              verify "updates check with" {
                (Box { A: 1 }) == Box { A: 2 }
              }
            }

            pure Round(check: Rational): Rational
            {
              return match check {
                _ => check rounded Floor to 1
              }

              verify "rounds check" {
                (1.56) == 1.5
              }
            }

            pure InlineArms(check: Integer, rejects: Integer, n: Integer): Integer
            {
              return match n { 0 => check, 1 => check - 1, 2 => rejects, _ => 0 }

              verify "comma-separated match arms with check and rejects" {
                (5, 9, 0) == 5
                (5, 9, 1) == 4
                (5, 9, 2) == 9
                (5, 9, 3) == 0
              }
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var analysis = SemanticAnalyzer.Analyze([module!]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var formatted = Formatter.Format(source).Output!;
        Assert.Equal(formatted, Formatter.Format(formatted).Output!);
        Assert.DoesNotContain(TrulicParser.TryParse(formatted).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // Malformed rounding expression on `check` reports the rounding-mode diagnostic, not a misplaced `check` clause.
        var (_, badRoundedDiags) = TrulicParser.TryParse("""
            module Probe.BadCheckRounded
            pure F(check: Rational): Rational {
              return match check {
                _ => check rounded Unknown to 1
              };
            }
            """);
        var badRoundedErr = Assert.Single(badRoundedDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("rounding mode", badRoundedErr.Message, StringComparison.OrdinalIgnoreCase);

        // Misplaced `check` with non-identifier value starter (`Some`) keeps the misplaced-clause hint.
        var (_, misplacedCheckDiags) = TrulicParser.TryParse("""
            module Probe.MisplacedCheckSome
            pure F(x: Integer): Integer {
              check Some(x) == None;
              return x;
            }
            """);
        var misplacedErr = Assert.Single(misplacedCheckDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("`check` clauses appear after the function signature", misplacedErr.Help ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void WhenIdentifierInMatchPatternsAndGuards_DisambiguatesBinderFromGuard()
    {
        const string source = """
            module Probe.WhenPatterns

            union Choice {
              Ready
              Card(Amount: Integer)
            }

            pure GuardStartsWithWhen(c: Choice, when: Boolean): Integer
            {
              return match c {
                Choice.Ready when when => 1
                Choice.Card(when) when when > 0 => when
                _ => 0
              }

              verify "guards starting with when" {
                (Choice.Ready, true) == 1
                (Choice.Ready, false) == 0
                (Choice.Card(5), true) == 5
              }
            }

            pure BinderNamedWhen(c: Choice): Integer
            {
              return match c {
                Choice.Ready when => 1
                Choice.Card(n) => n
              }

              verify "binds whole case as when" {
                (Choice.Ready) == 1
                (Choice.Card(2)) == 2
              }
            }

            pure BindersNamedAndOr(c: Choice): Integer
            {
              return match c {
                Choice.Ready or => 1
                Choice.Card and { Amount: n } when n > 2 => n
                Choice.Card or when c == Choice.Card(2) => 0
                _ => 5
              }

              verify "binds the case as and, or" {
                (Choice.Ready) == 1
                (Choice.Card(3)) == 3
                (Choice.Card(2)) == 0
                (Choice.Card(1)) == 5
              }
            }

            shape Box {
              A: Integer
            }

            pure ParenthesizedAndRecordGuards(c: Choice, a: Boolean, b: Boolean, n: Integer, box: Box): Integer
            {
              return match c {
                Choice.Ready when (a || b) => 1
                Choice.Ready when (n + 1) > 2 => 2
                Choice.Ready when box == Box { A: 1 } => 3
                Choice.Card when (a) => 4
                _ => 0
              }

              verify "parenthesized and bare-record guards" {
                (Choice.Ready, true, false, 0, Box { A: 2 }) == 1
                (Choice.Ready, false, false, 2, Box { A: 2 }) == 2
                (Choice.Ready, false, false, 0, Box { A: 1 }) == 3
                (Choice.Card(1), true, false, 0, Box { A: 2 }) == 4
                (Choice.Card(1), false, false, 0, Box { A: 2 }) == 0
              }
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var analysis = SemanticAnalyzer.Analyze([module!]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // A bare-record literal immediately after `when` parses as a guard, not a payload binder.
        var (_, bareGuardDiags) = TrulicParser.TryParse("""
            module Probe.BareGuard
            union Choice { Ready }
            shape Box { A: Integer }
            pure F(c: Choice, box: Box): Integer {
              return match c {
                Choice.Ready when { A: 1 } == box => 1
                _ => 0
              }
            }
            """);
        Assert.DoesNotContain(bareGuardDiags, d => d.Severity == DiagnosticSeverity.Error);

        // Nested patterns and fact heads cannot be followed by a match guard, so `when(...)` and `Got when { ... }` bind unambiguously.
        const string nestedAndFactSource = """
            module Probe.WhenNestedAndFact

            union Choice {
              Ready
              Card(Amount: Integer)
            }

            union Ev {
              Got(Slot: Integer)
            }

            union Outer {
              Idle
              Wrap(Inner: Choice)
              Held(Slot: Integer)

              transitions {
                init Idle
                Ev {
                  Got when {
                    _ => Held(when.Slot)
                  }
                }
              }
            }

            pure Unwrap(o: Outer, when: Integer): Integer
            {
              return match o {
                Outer.Wrap(Choice.Card when(amount)) => amount
                Outer.Wrap(Choice.Ready) when when - 1 > 0 => 1
                Outer.Held(s) => s
                _ => 0
              }

              verify "nested binder and subtraction guard both parse" {
                (Outer.Wrap(Choice.Card(7)), 0) == 7
                (Outer.Wrap(Choice.Ready), 3) == 1
                (Outer.Wrap(Choice.Ready), 1) == 0
                (Outer.Held(2), 0) == 2
              }
            }
            """;
        var (nestedMod, nestedParseDiags) = TrulicParser.TryParse(nestedAndFactSource);
        Assert.DoesNotContain(nestedParseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var nestedAnalysis = SemanticAnalyzer.Analyze([nestedMod!]);
        Assert.DoesNotContain(nestedAnalysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // Top-level `when` binders with destructured payloads (with or without a guard) and ternary guards.
        const string topLevelPayloadBinders = """
            module Probe.WhenTopLevelPayload

            union Choice {
              Ready
              Card(Amount: Integer)
            }

            pure ReadPayload(c: Choice, flag: Boolean, x: Integer, y: Integer, expected: Map<String, Boolean>,
                rounded: Boolean, with: Boolean, is: Boolean): Integer
            {
              return match c {
                Choice.Card when(amount) when amount > 0 => when.Amount
                Choice.Card when { Amount: amount } => when.Amount + amount
                Choice.Ready when ((x + y) > 0) => 1
                Choice.Ready when (Map<String, Boolean> { "key": flag } == expected) => 2
                Choice.Ready when when rounded => 3
                Choice.Ready when when with => 4
                Choice.Ready when when is => 5
                Choice.Ready when (flag ? true : false) => 6
                _ => 0
              }

              verify "top-level when binder with payload, parenthesized guards, and contextual guard vars" {
                (Choice.Card(5), false, 0, 0, Map<String, Boolean> { "key": false }, false, false, false) == 5
                (Choice.Card(0), false, 0, 0, Map<String, Boolean> { "key": false }, true, false, false) == 0
                (Choice.Ready, true, 1, 2, Map<String, Boolean> { "key": true }, false, false, false) == 1
                (Choice.Ready, false, 0, 0, Map<String, Boolean> { "key": false }, false, false, false) == 2
                (Choice.Ready, false, 0, 0, Map<String, Boolean> { "key": true }, true, false, false) == 3
                (Choice.Ready, false, 0, 0, Map<String, Boolean> { "key": true }, false, true, false) == 4
                (Choice.Ready, false, 0, 0, Map<String, Boolean> { "key": true }, false, false, true) == 5
                (Choice.Ready, false, 0, 0, Map<String, Boolean> { "key": true }, false, false, false) == 0
              }
            }
            """;
        var (payloadMod, payloadParseDiags) = TrulicParser.TryParse(topLevelPayloadBinders);
        Assert.DoesNotContain(payloadParseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var payloadAnalysis = SemanticAnalyzer.Analyze([payloadMod!]);
        Assert.DoesNotContain(payloadAnalysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void DeeplyNestedMatchGuards_ParseWithoutExponentialBacktracking()
    {
        var bare = "flag";
        var parenthesized = "flag";
        for (var i = 0; i < 60; i++)
        {
            bare = $"match c {{ Choice.Ready when {bare} => true, _ => false }}";
            parenthesized = $"match c {{ Choice.Ready when ({parenthesized}) => true, _ => false }}";
        }

        var source = $$"""
            module Probe.DeepGuards
            union Choice { Ready, Empty }
            pure Bare(c: Choice, flag: Boolean): Boolean { return {{bare}} }
            pure Paren(c: Choice, flag: Boolean): Boolean { return {{parenthesized}} }
            """;

        // Run on a 4 MiB stack so a Debug build parses 60 levels.
        IReadOnlyList<Diagnostic>? parseDiags = null;
        long elapsedMs = 0;
        Exception? failure = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                (_, parseDiags) = TrulicParser.TryParse(source);
                sw.Stop();
                elapsedMs = sw.ElapsedMilliseconds;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        }, 4 * 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        Assert.NotNull(parseDiags);
        Assert.DoesNotContain(parseDiags!, d => d.Severity == DiagnosticSeverity.Error);
        Assert.True(elapsedMs < 2000, $"Expected linear-time parse, took {elapsedMs} ms");
    }

    [Fact]
    public void Formatter_PreservesDisambiguatingParensAroundContextualKeywords()
    {
        const string source = """
            module Probe.ContextualFormatParens

            union Choice {
              Ready
              Card(Amount: Integer)
            }

            pure MatchCases(c: Choice, gate: Boolean, x: Integer, xs: List<Integer>): Integer
            {
              return match c {
                (Choice.Card when(gate)) => 1
                Choice.Ready when when (-x > 0) => 2
                Choice.Ready when when ([1] == xs) => 3
                _ => 0
              }

              verify "parens keep payload binder and guarded when-binder intact" {
                (Choice.Card(10), false, 0, []) == 1
                (Choice.Ready, false, -2, []) == 2
                (Choice.Ready, false, 1, [1]) == 3
                (Choice.Ready, false, 1, []) == 0
              }
            }

            pure PayloadFirstWhen(c: Choice, gate: Boolean, x: Integer): Integer
            {
              return match c {
                Choice.Card(gate) when => 1
                _ => 0
              }

              verify "payload-first when binders format idempotently and stay binders" {
                (Choice.Card(10), false, 0) == 1
                (Choice.Ready, false, 0) == 0
              }
            }

            pure HoistedPayloadWithGuardAndLeadingOp(c: Choice): Integer
            {
              return match c {
                Choice.Card(x) when when (-x > 0) => 2
                Choice.Card when(_ > 5) => 3
                Choice.Card { Amount: x } when when (-x < 0) => 4
                _ => 0
              }

              verify "hoisted payload with guard and leading comparison pattern format idempotently" {
                (Choice.Card(-2)) == 2
                (Choice.Card(6)) == 3
                (Choice.Card(1)) == 4
                (Choice.Ready) == 0
              }
            }

            union Lot {
              Empty
              Parked(Slot: Integer)

              transitions {
                init Empty
                SetWith(with: Lot): Empty => (with)
                SetUnchanged(unchanged: Lot): Empty => (unchanged)
                verify "transition targets named with and unchanged keep parens" {
                  SetWith(Lot.Empty, Lot.Parked(1)) == Lot.Parked(1)
                  SetUnchanged(Lot.Empty, Lot.Parked(2)) == Lot.Parked(2)
                }
              }
            }

            """;

        var formatted = Formatter.Format(source).Output!;
        Assert.Contains("(Choice.Card when(gate)) => 1", formatted, StringComparison.Ordinal);
        Assert.Contains("Choice.Ready when when (-x > 0) => 2", formatted, StringComparison.Ordinal);
        Assert.Contains("Choice.Ready when when ([1] == xs) => 3", formatted, StringComparison.Ordinal);
        Assert.Contains("Choice.Card when(x) when -x > 0 => 2", formatted, StringComparison.Ordinal);
        Assert.Contains("Choice.Card when(> 5) => 3", formatted, StringComparison.Ordinal);
        Assert.Contains("Choice.Card when { Amount: x } when -x < 0 => 4", formatted, StringComparison.Ordinal);
        Assert.Contains("Empty => (with)", formatted, StringComparison.Ordinal);
        Assert.Contains("Empty => (unchanged)", formatted, StringComparison.Ordinal);
        Assert.Equal(formatted, Formatter.Format(formatted).Output!);

        var (mod, parseDiags) = TrulicParser.TryParse(formatted);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var analysis = SemanticAnalyzer.Analyze([mod!]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // Generated docs (JSON model and Markdown) preserve the same disambiguating parentheses.
        var docSystem = DocSystemBuilder.Build([mod!], analysis).System;
        var docMod = Assert.Single(docSystem.Modules);
        var matchFn = Assert.Single(docMod.Functions, f => f.Name == "MatchCases");
        var matchRule = Assert.IsType<DocRule.Cases>(matchFn.Rule);
        var firstPattern = Assert.IsType<DocValue.Shown>(matchRule.Arms[0].Pattern);
        Assert.Equal("(Choice.Card when(gate))", firstPattern.Text);
        var secondGuard = Assert.IsType<DocValue.Shown>(matchRule.Arms[1].Guard);
        Assert.Equal("(-x > 0)", secondGuard.Text);
        var markdown = DocumentationMarkdownEmitter.Emit(docSystem, docMod);
        Assert.Contains("| `(Choice.Card when(gate))` |", markdown, StringComparison.Ordinal);
        Assert.Contains("| `Choice.Ready when` | `(-x > 0)` |", markdown, StringComparison.Ordinal);

        // Empty-arg `(Choice.Ready when()) => 1` also keeps parens so re-parse stays valid.
        const string emptyArgSource = "module Probe.EmptyWhenArg\nunion Choice { Ready }\npure F(c: Choice): Integer { return match c { (Choice.Ready when()) => 1 } }";
        var emptyFormatted = Formatter.Format(emptyArgSource).Output!;
        Assert.Contains("(Choice.Ready when()) => 1", emptyFormatted, StringComparison.Ordinal);
        Assert.Equal(emptyFormatted, Formatter.Format(emptyFormatted).Output!);
        Assert.DoesNotContain(TrulicParser.TryParse(emptyFormatted).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData(
        "flag ? 0.25 : (x rounded HalfUp to 2) rounded HalfUp to 1",
        "(flag ? 0.25 : (x rounded HalfUp to 2)) rounded HalfUp to 1",
        "flag ? 0.25 : ((x rounded HalfUp to 2) rounded HalfUp to 1)")]
    [InlineData(
        "(flag ? true : false) ? 0.25 : x rounded HalfUp to 1",
        "((flag ? true : false) ? 0.25 : x) rounded HalfUp to 1",
        "(flag ? true : false) ? 0.25 : (x rounded HalfUp to 1)")]
    [InlineData(
        "flag ? (y rounded HalfUp to 2) : x rounded HalfUp to 1",
        "(flag ? (y rounded HalfUp to 2) : x) rounded HalfUp to 1",
        "flag ? (y rounded HalfUp to 2) : (x rounded HalfUp to 1)")]
    [InlineData(
        "flag ? (flag ? 0.25 : 0.50) : x rounded HalfUp to 1",
        "(flag ? (flag ? 0.25 : 0.50) : x) rounded HalfUp to 1",
        "flag ? (flag ? 0.25 : 0.50) : (x rounded HalfUp to 1)")]
    [InlineData(
        "(flag ? 0.25 : y) + x rounded HalfUp to 2",
        "((flag ? 0.25 : y) + x) rounded HalfUp to 2",
        "(flag ? 0.25 : y) + (x rounded HalfUp to 2)")]
    [InlineData(
        "y - (flag ? 0.25 : x) rounded HalfUp to 1",
        "(y - (flag ? 0.25 : x)) rounded HalfUp to 1",
        "y - ((flag ? 0.25 : x) rounded HalfUp to 1)")]
    public void AmbiguousRoundedHelpSuggestions_PreserveParensAndReparseCleanly(
        string expr, string expectedWhole, string expectedBranch)
    {
        var bad = $"module Probe.RoundedSuggestions\npure F(flag: Boolean, x: Rational, y: Rational): Rational {{ return {expr} }}";
        var (_, diags) = TrulicParser.TryParse(bad);
        var err = Assert.Single(diags, d => d.Code == DiagnosticCodes.AmbiguousRoundedOperand);
        Assert.NotNull(err.Help);

        var suggestions = new List<string>();
        var idx = 0;
        while ((idx = err.Help!.IndexOf('`', idx)) >= 0)
        {
            var end = err.Help.IndexOf('`', idx + 1);
            Assert.True(end > idx);
            suggestions.Add(err.Help[(idx + 1)..end]);
            idx = end + 1;
        }

        Assert.Equal([expectedWhole, expectedBranch], suggestions);
        foreach (var suggestion in suggestions)
        {
            var repaired = $"module Probe.RoundedSuggestions\npure F(flag: Boolean, x: Rational, y: Rational): Rational {{ return {suggestion} }}";
            var (_, repairedDiags) = TrulicParser.TryParse(repaired);
            Assert.DoesNotContain(repairedDiags, d => d.Severity == DiagnosticSeverity.Error);
        }
    }

    [Fact]
    public void LabelledCheckWithRejectsParameter_ParsesAndFormatsCleanly()
    {
        const string source = """
            module Probe.LabelledCheckRejects

            error Bad {
              Fail
            }

            pure Allow(rejects: Boolean): Boolean
              rejects Bad
              check "allowed" (rejects) rejects Bad.Fail
              check "equals" rejects == true rejects Bad.Fail
            {
              return rejects

              verify "ok" {
                (true) == true
                (false) rejects Bad.Fail
              }
            }
            """;

        var (mod, parseDiags) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var analysis = SemanticAnalyzer.Analyze([mod!]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var formatted = Formatter.Format(source).Output!;
        Assert.Equal(formatted, Formatter.Format(formatted).Output!);
        var (reparsed, reparseDiags) = TrulicParser.TryParse(formatted);
        Assert.DoesNotContain(reparseDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([reparsed!]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // Truly missing condition after label (both single-line and multiline) still reports the targeted label diagnostic.
        var (_, missingCondDiags) = TrulicParser.TryParse("""
            module Probe.MissingLabelCond
            error Bad { Fail }
            pure F(): Integer
              check "allowed" rejects Bad.Fail
            { return 1; }
            """);
        var missingErr = Assert.Single(missingCondDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("expected a condition after the check label `allowed`", missingErr.Message, StringComparison.Ordinal);

        var (_, multilineMissingDiags) = TrulicParser.TryParse("""
            module Probe.MissingLabelCondMultiline
            error Bad { Fail }
            pure F(): Integer
              check "allowed" rejects
                Bad.Fail
            { return 1; }
            """);
        var multilineMissingErr = Assert.Single(multilineMissingDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("expected a condition after the check label `allowed`", multilineMissingErr.Message, StringComparison.Ordinal);

        // A syntax error inside a condition starting with `rejects` reports the expression diagnostic, not a missing condition.
        var (_, nestedInCheckDiags) = TrulicParser.TryParse("""
            module Probe.NestedInLabelCheck
            error Bad { Fail }
            pure F(rejects: Boolean, flag: Boolean): Boolean
              check "allowed" rejects ? flag ? true : false : false rejects Bad.Fail
            { return rejects; }
            """);
        var nestedErr = Assert.Single(nestedInCheckDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("nested `? :` conditionals must be parenthesized", nestedErr.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DivisionByTernaryDivisor_SuggestsLocalGuardThatClearsTRULIC2053()
    {
        const string unguarded = """
            module Probe.TernaryDivisor

            error MathError {
              DivideByZero
            }

            pure Div(gate: Boolean, left: Integer, right: Integer): Rational
              rejects MathError
            {
              return 10 / (gate ? left : right)

              verify "divides" {
                (true, 2, 5) == 5
                (false, 2, 5) == 2
              }
            }
            """;

        var (mod, parseDiags) = TrulicParser.TryParse(unguarded);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var analysis = SemanticAnalyzer.Analyze([mod!]);
        var err = Assert.Single(analysis.Diagnostics, d => d.Code == DiagnosticCodes.DivisionByZeroNotGuarded);
        Assert.Contains("let d = gate ? left : right; if (d == 0) { reject MathError.DivideByZero }", err.Help ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain("check gate ? left : right != 0", err.Help ?? "", StringComparison.Ordinal);

        const string guarded = """
            module Probe.TernaryDivisor

            error MathError {
              DivideByZero
            }

            pure Div(gate: Boolean, left: Integer, right: Integer): Rational
              rejects MathError
            {
              let d = gate ? left : right
              if (d == 0) { reject MathError.DivideByZero }
              return 10 / d

              verify "divides" {
                (true, 2, 5) == 5
                (false, 2, 5) == 2
                (true, 0, 5) rejects MathError.DivideByZero
              }
            }
            """;

        var (guardedMod, guardedParseDiags) = TrulicParser.TryParse(guarded);
        Assert.DoesNotContain(guardedParseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var guardedAnalysis = SemanticAnalyzer.Analyze([guardedMod!]);
        Assert.DoesNotContain(guardedAnalysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // Expression-only scopes advise a non-rejecting helper or pre-branching (not a rejecting check helper that TRULIC2139 refuses).
        Assert.Contains("non-rejecting helper", err.Help ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain("check d != 0 rejects", err.Help ?? "", StringComparison.Ordinal);

        const string lambdaFixes = """
            module Probe.TernaryDivisorLambda

            pure SafeDiv(n: Rational, d: Integer): Option<Rational>
            {
              if (d == 0) { return None }
              return Some(n / d)

              verify "handles zero" {
                (10, 2) == Some(5)
                (10, 0) == None
              }
            }

            pure ScaleWithHelper(xs: List<Integer>, gate: Boolean): List<Option<Rational>>
            {
              return xs.map(b => SafeDiv(10, gate ? b : 1))

              verify "helper in lambda" {
                ([2, 0], true) == [Some(5), None]
                ([2, 0], false) == [Some(10), Some(10)]
              }
            }

            pure ScaleBranched(xs: List<Integer>, gate: Boolean): List<Rational>
            {
              return xs.map(b => gate ? (b == 0 ? 0 : 10 / b) : 10)

              verify "branched in lambda" {
                ([2, 0], true) == [5, 0]
                ([2, 0], false) == [10, 10]
              }
            }
            """;

        var (lambdaMod, lambdaParseDiags) = TrulicParser.TryParse(lambdaFixes);
        Assert.DoesNotContain(lambdaParseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var lambdaAnalysis = SemanticAnalyzer.Analyze([lambdaMod!]);
        Assert.DoesNotContain(lambdaAnalysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void DeeplyNestedCheckAndRejectsExpressionArms_ParseWithoutExponentialBacktracking()
    {
        var checkExpr = "0";
        var rejectsExpr = "0";
        for (var i = 0; i < 25; i++)
        {
            checkExpr = $"match flag {{ _ => check + ({checkExpr}) }}";
            rejectsExpr = $"match flag {{ _ => rejects + ({rejectsExpr}) }}";
        }

        var source = $$"""
            module Probe.DeepCheckRejects
            pure A(flag: Boolean, check: Integer): Integer { return {{checkExpr}} }
            pure B(flag: Boolean, rejects: Integer): Integer { return {{rejectsExpr}} }
            """;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (_, parseDiags) = TrulicParser.TryParse(source);
        sw.Stop();
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"Expected linear-time parse, took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void LeadingDotDecimalsAfterContextualKeywords_LexAndAnalyzeCleanly()
    {
        const string source = """
            module Probe.LeadingDotContextual

            error Bad {
              Fail
            }

            pure RoundStep(x: Rational): Rational
              rejects Bad
              check .5 < x rejects Bad.Fail
            {
              let a = x rounded HalfUp by .05
              return a rounded HalfUp by.05

              verify "rounds by .05 with and without space" {
                (1.03) == 1.05
                (.25) rejects Bad.Fail
              }
            }

            pure GuardAndVerify(x: Rational): Rational
            {
              return match x {
                _ when.5 < x => 1.0
                _ => .5
              }

              verify "comparisons with leading dot" {
                (.5) == .5
                (1.0) != .5
              }
              verify "where with leading dot" forall (v: Rational) where .5 < v {
                (v) == 1.0
              }
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var analysis = SemanticAnalyzer.Analyze([module!]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // Ordinary identifier followed by `.5` stays member access (Dot + IntegerLiteral), not a decimal.
        var adjacent = Lexer.Tokenize("foo.5").Tokens;
        Assert.Equal(TokenKind.Identifier, adjacent[0].Kind);
        Assert.Equal(TokenKind.Dot, adjacent[1].Kind);
        Assert.Equal(TokenKind.IntegerLiteral, adjacent[2].Kind);
    }

    [Theory]
    [InlineData("""verify "bad" forall (it: Integer) { () == it }""")]
    [InlineData("""verify "bad" forall (xs: List<Integer>) { () == (xs.all(it => it > 0) ? 5 : 0) }""")]
    [InlineData("""verify "bad" { () == match Some(1) { Some(it) => it, None => 0 } }""")]
    [InlineData("""verify "bad" { () == match Some(1) { Some it => 1, None => 0 } }""")]
    public void BindingNamedItInsideVerifyBlock_IsRejected(string verifyBlock)
    {
        var source = $$"""
            module Probe.ItBinder

            pure Limit(): Integer
            {
              return 5

              {{verifyBlock}}
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        var allDiags = parseDiags.ToList();
        if (module is not null)
            allDiags.AddRange(SemanticAnalyzer.Analyze([module]).Diagnostics);
        Assert.Contains(allDiags, d => d.Severity == DiagnosticSeverity.Error
            && (d.Message.Contains("`it`", StringComparison.Ordinal) || d.Code == DiagnosticCodes.PatternOperandNotConstant));
    }

    [Fact]
    public void NamedVerifyArgumentNamedIt_IsAccepted()
    {
        const string source = """
            module Probe.ItNamedArg

            pure Echo(it: Integer): Integer
            {
              return it

              verify "named arg it" {
                (it: 7) == 7
              }
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var analysis = SemanticAnalyzer.Analyze([module!]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Formatter_PreservesParensAroundTernaryInTransitionTargetAndFactSeed()
    {
        const string source = """
            module Probe.TransitionTernary

            union Status {
              Empty
              Parked(Slot: Integer)

              transitions {
                init Empty
                Park(flag: Boolean): Empty => (flag ? Parked(1) : Parked(9))
                verify "park" {
                  Park(Status.Empty, true) == Status.Parked(1)
                  Park(Status.Empty, false) == Status.Parked(9)
                }
              }
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);

        var formatted = Formatter.Format(source).Output!;
        Assert.Contains("Empty => (flag ? Parked(1) : Parked(9))", formatted, StringComparison.Ordinal);
        Assert.Equal(formatted, Formatter.Format(formatted).Output!);
        Assert.DoesNotContain(TrulicParser.TryParse(formatted).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void SyntaxSpellingAndDocBoundSpelling_PreserveReceiverParensAndSpellRedactedTernaries()
    {
        const string source = """
            module Probe.SpellingTernary

            tag Secret propagates redacts

            shape Vault {
              @Secret
              Pin: Integer
            }

            pure PickItem(flag: Boolean, xs: List<Integer>, ys: List<Integer>): Option<Integer>
            {
              return (flag ? xs : ys).get(0)

              verify "lookup on a ternary" {
                (true, [1], [2]) == (true ? [1] : [2]).get(0)
              }
            }

            pure Reveal(flag: Boolean, v: Vault): Vault
            {
              return flag ? v : Vault { Pin: 0 }

              verify "redacted ternary in row" {
                (true, Vault { Pin: 9137 }) == (true ? Vault { Pin: 9137 } : Vault { Pin: 0 })
                (false, Vault { Pin: 9137 }) == Vault { Pin: 0 }
              }
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiags, d => d.Severity == DiagnosticSeverity.Error);
        var pickFn = module!.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "PickItem");
        var lookup = Assert.IsType<ReturnStatementSyntax>(pickFn.Body!.Statements.Single()).Value!;
        Assert.Equal("(flag ? xs : ys).get(0)", SyntaxSpelling.Spell(lookup.Node));

        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var system = DocSystemBuilder.Build([module], analysis).System;
        var docMod = Assert.Single(system.Modules);
        var revealDoc = docMod.Functions.Single(f => f.Name == "Reveal");
        var firstRow = revealDoc.Verifications.Single().Assertions[0];
        var expectedShown = Assert.IsType<DocValue.Shown>(Assert.IsType<DocExpected.Compares>(firstRow.Expected).Value).Text;
        Assert.Equal("true ? Vault { Pin: [redacted] } : Vault { Pin: [redacted] }", expectedShown);
        Assert.DoesNotContain("<IfExpr>", expectedShown, StringComparison.Ordinal);
        Assert.DoesNotContain("9137", DocumentationJsonEmitter.Emit(system), StringComparison.Ordinal);
    }

    [Fact]
    public void RoundedElseBranchHelp_OffersBothParenthesizations_AndQuestionOperatorsGetTargetedHelp()
    {
        const string roundedSource = """
            module Probe.RoundedHelp

            pure F(vip: Boolean, total: Rational): Rational {
              return vip ? total * 0.8 : total * 0.95 rounded HalfUp to 2;
            }
            """;
        var (_, roundedDiags) = TrulicParser.TryParse(roundedSource);
        var d1012 = Assert.Single(roundedDiags, d => d.Code == DiagnosticCodes.AmbiguousRoundedOperand);
        Assert.Contains("(vip ? total * 0.8 : total * 0.95) rounded HalfUp to 2", d1012.Help, StringComparison.Ordinal);
        Assert.Contains("(total * 0.95 rounded HalfUp to 2)", d1012.Help, StringComparison.Ordinal);

        var (_, nullCoalesce) = TrulicParser.TryParse("module Probe.Q\npure F(a: Integer, b: Integer): Integer { return a ?? b; }");
        Assert.Contains(nullCoalesce, d => d.Message.Contains("`??`", StringComparison.Ordinal) && d.Help!.Contains("Option<T>", StringComparison.Ordinal));

        var (_, optChain) = TrulicParser.TryParse("module Probe.Q\npure F(a: Integer): Integer { return a?.B; }");
        Assert.Contains(optChain, d => d.Message.Contains("`?.`", StringComparison.Ordinal) && d.Help!.Contains("Option<T>", StringComparison.Ordinal));
    }
}
