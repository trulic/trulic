using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class VerifyRowParameterLabelTests
{
    private static AnalysisResult Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);

    [Fact]
    public void ReorderedLabels_RecordOneParameterOrderedView()
    {
        var result = Analyze("""
            module Test.Labels

            pure Margin(revenue: Decimal, cost: Decimal, n: Integer): Rational
              verify "labelled" {
                (cost: 600.0, revenue: 1000.0, n: 3) == 400.0
              }
            {
              return revenue - cost;
            }
            """);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var module = result.Analyses!.Modules.Single();
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var row = function.VerifyBlocks.Single().Assertions.Single();
        var slots = result.Analyses.For(module).Typed.RowSlotsOf(row);

        Assert.Equal(["revenue", "cost", "n"], slots.Select(slot => slot.Name));
        Assert.Equal(["1000.0", "600.0", "3"], slots.Select(slot => TrulicExpressionFormatter.Format(slot.Input)));
    }

    [Fact]
    public void NamedClaimRow_StillRejectsAReadOfAnOmittedParameter()
    {
        var result = Analyze("""
            module Test.NamedClaimScope

            pure Keep(omitted: Integer, listed: Integer): Integer
              verify "scope" forall (listed) {
                (omitted: omitted, listed: listed) == listed
              }
            {
              return listed;
            }
            """);

        var module = result.Analyses!.Modules.Single();
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var row = function.ForallBlocks.Single().Assertions.Single();
        var slots = result.Analyses.For(module).Typed.RowSlotsOf(row);

        Assert.Equal(["omitted", "listed"], slots.Select(slot => slot.Name));
        Assert.Single(result.Diagnostics,
            diagnostic => diagnostic.Code == DiagnosticCodes.ForallParameterNotBound);
    }

    [Theory]
    [InlineData("(a: 1, 2)", "TRULIC2179")]
    [InlineData("(a: 1)", "TRULIC2180")]
    [InlineData("(1, a: 2)", "TRULIC2181")]
    [InlineData("(wat: 1, b: 2)", "TRULIC2182")]
    public void InvalidLabelShapes_ReportLocatedErrors(string row, string code)
    {
        var result = Analyze($$"""
            module Test.InvalidLabels

            pure Sum(a: Integer, b: Integer): Integer
              verify "row" {
                {{row}} == 3
              }
            {
              return a + b;
            }
            """);

        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.Line > 0);
        Assert.True(diagnostic.Location.Column > 0);
    }

    [Fact]
    public void SameDeclaredTypePositionals_WarnAtAnyDistance_ButMatchingEchoesDoNot()
    {
        var result = Analyze("""
            module Test.LabelLint

            type Sek: Decimal

            pure Margin(revenue: Sek, n: Integer, cost: Sek): Rational
              verify "worked" {
                (1000.0, 3, 600.0) == 400.0
              }
              verify "echo" forall (revenue: Sek, n: Integer, cost: Sek) {
                (revenue, n, cost) >= 0.0
              }
            {
              return revenue - cost;
            }
            """);

        var warning = Assert.Single(result.Diagnostics, d => d.Code == "TRULIC6006");
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("revenue", warning.Message, StringComparison.Ordinal);
        Assert.Contains("cost", warning.Message, StringComparison.Ordinal);
        Assert.Contains("revenue: 1000.0", warning.Help, StringComparison.Ordinal);
        Assert.Contains("n: 3", warning.Help, StringComparison.Ordinal);
        Assert.Contains("cost: 600.0", warning.Help, StringComparison.Ordinal);
    }

    [Fact]
    public void AdvisoryHelp_LabelsThePositionalCapabilityTailFromTheTypedRow()
    {
        var result = Analyze("""
            module Test.LabelCapabilityTail

            contextual Sum(a: Integer, b: Integer): Integer using [Moment]
              verify "row" {
                (1, 2, "2026-01-01T00:00:00Z") == 3
              }
            {
              return a + b;
            }
            """);

        var warning = Assert.Single(result.Diagnostics, d => d.Code == "TRULIC6006");
        Assert.Equal(
            "write (a: 1, b: 2, Moment: \"2026-01-01T00:00:00Z\")",
            warning.Help);
    }

    [Fact]
    public void Rewrite_SkipsDuplicateModuleIdentities_ButStillFixesAUniqueModule()
    {
        const string firstDuplicate = """
            module Probe.Duplicate

            contextual At(n: Integer): Instant using [Moment]
              verify "row" { (n: 1, moment: "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z" }
            { return Moment; }
            """;
        const string shortDuplicate = """
            module Probe.Duplicate

            // Intentionally shorter than the other source's reported site.
            """;
        const string unique = """
            module Probe.Unique

            contextual At(n: Integer): Instant using [Moment]
              verify "row" { (n: 1, moment: "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z" }
            { return Moment; }
            """;

        var rewritten = VerifyRowLabelRewriter.Rewrite([firstDuplicate, shortDuplicate, unique]);

        Assert.Equal(3, rewritten.Count);
        Assert.Equal((firstDuplicate, 0), (rewritten[0].Output, rewritten[0].Applied));
        Assert.Equal((shortDuplicate, 0), (rewritten[1].Output, rewritten[1].Applied));
        Assert.Equal(1, rewritten[2].Applied);
        Assert.Equal(unique.Replace("moment:", "Moment:", StringComparison.Ordinal), rewritten[2].Output);
    }

    [Fact]
    public void Rewrite_LabelsBeforeTheEntireGroupedArgument_AndPreservesItsSource()
    {
        const string source = """
            module Probe.GroupedLabels

            pure Add(left: Integer, right: Integer): Integer
              verify "row" {
                (((1 + /* keep the nested expression */ 2)), ((3))) == 6
              }
            { return left + right; }
            """;
        const string expected = """
            module Probe.GroupedLabels

            pure Add(left: Integer, right: Integer): Integer
              verify "row" {
                (left: ((1 + /* keep the nested expression */ 2)), right: ((3))) == 6
              }
            { return left + right; }
            """;

        var analysis = Analyze(source);
        var warning = Assert.Single(analysis.Diagnostics, diagnostic =>
            diagnostic.Code == DiagnosticCodes.SameTypedRowInputsShouldBeLabelled);
        Assert.Equal("write (left: 1 + 2, right: 3)", warning.Help);

        var rewritten = Assert.Single(VerifyRowLabelRewriter.Rewrite([source]));
        Assert.Equal((expected, 2), (rewritten.Output, rewritten.Applied));
        Assert.DoesNotContain(Analyze(rewritten.Output).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal((expected, 0), (VerifyRowLabelRewriter.Rewrite([expected]).Single().Output,
            VerifyRowLabelRewriter.Rewrite([expected]).Single().Applied));
    }

    public static IEnumerable<object[]> WrittenInputRoutes()
    {
        (string Type, string Left, string Right)[] routes =
        [
            ("Status", "Draft", "Paid"),
            ("Status", "Status.Draft", "Status.Paid"),
            ("Integer", "1.Double()", "2.Double()"),
            ("Integer", "Double(1)", "Double(2)"),
            ("Integer", "2", "4"),
        ];
        foreach (var (type, left, right) in routes)
            for (var groups = 0; groups < 4; groups++)
                yield return [type,
                    (groups & 1) == 0 ? left : $"((/* left */ {left}))",
                    (groups & 2) == 0 ? right : $"((/* right */ {right}))"];
    }

    [Theory]
    [MemberData(nameof(WrittenInputRoutes))]
    public void Rewrite_PreservesWrittenStartsAcrossInputReplacementRoutes(string type, string left, string right)
    {
        var source = $$"""
            module Probe.WrittenInputRoutes
            union Status {
              Draft
              Paid
            }
            pure Double(n: Integer): Integer
              verify "row" { (1) == 2 }
            { return n * 2; }
            pure Pick(left: {{type}}, right: {{type}}): {{type}}
              verify "row" { ({{left}}, {{right}}) == {{left}} }
            { return left; }
            """;
        var expected = source.Replace($"({left}, {right})", $"(left: {left}, right: {right})", StringComparison.Ordinal);

        Assert.DoesNotContain(Analyze(source).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var rewritten = Assert.Single(VerifyRowLabelRewriter.Rewrite([source]));
        Assert.Equal((expected, 2), (rewritten.Output, rewritten.Applied));
        Assert.DoesNotContain(Analyze(expected).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var repeated = Assert.Single(VerifyRowLabelRewriter.Rewrite([rewritten.Output]));
        Assert.Equal((expected, 0), (repeated.Output, repeated.Applied));
    }

    [Theory]
    [InlineData("Draft", "Paid")]
    [InlineData("Status.Draft", "Status.Paid")]
    public void AdvisoryHelp_PreservesWrittenVariantsAcrossRewriteKinds(string left, string right)
    {
        var result = Analyze($$"""
            module Probe.BareVariantLabels
            union Status {
              Draft
              Paid
            }
            pure Pick(left: Status, right: Status): Status
              verify "row" { ({{left}}, {{right}}) == Draft }
            { return left; }
            """);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "TRULIC6006");
        Assert.Equal($"write (left: {left}, right: {right})", warning.Help);
        var original = result.Modules.Single().Declarations.OfType<FunctionDecl>().Single()
            .VerifyBlocks.Single().Assertions.Single();
        var typed = result.Analyses!.For(result.Analyses.Modules.Single()).Typed;
        Assert.Equal([left, right], typed.WrittenRowSlotsOf(original)
            .Select(slot => TrulicExpressionFormatter.Format(slot.Input)));
    }

    public static TheoryData<string, string, int, int> ExtraPositionalRows => new()
    {
        {
            """
            pure Empty(): Integer
              verify "concrete" { (1) == 0 }
            { return 0; }
            """,
            "Empty", 4, 24
        },
        {
            """
            pure Id(n: Integer): Integer
              verify "concrete" { (1, 999) == 1 }
            { return n; }
            """,
            "Id", 4, 27
        },
        {
            """
            contextual At(n: Integer): Instant using [Moment]
              verify "capability tail" {
                (1, "2026-01-01T00:00:00Z", 999) == "2026-01-01T00:00:00Z"
              }
            { return Moment; }
            """,
            "At", 5, 33
        },
        {
            """
            pure Id(n: Integer): Integer
              verify "universal" forall (n: Integer) { (n, 999) == n }
            { return n; }
            """,
            "Id", 4, 48
        },
    };

    [Theory]
    [MemberData(nameof(ExtraPositionalRows))]
    public void ExtraPositionalInputs_ReportAtTheInputBeforeEmission(
        string declaration, string function, int line, int column)
    {
        var result = Analyze("module Test.RowArity\n\n" + declaration);

        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "TRULIC2183");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(new SourceLocation(line, column), diagnostic.Location);
        Assert.Equal(
            $"Function '{function}' has no positional verify-row slot for this input",
            diagnostic.Message);
        Assert.Equal("remove this extra input", diagnostic.Help);
    }

    [Fact]
    public void EveryExtraPositionalInput_IsReportedAtItsOwnLocation()
    {
        var result = Analyze("""
            module Test.AllRowArityErrors

            pure Empty(): Integer
              verify "extras" { (1, 2) == 0 }
            { return 0; }
            """);

        var diagnostics = result.Diagnostics
            .Where(diagnostic => diagnostic.Code == "TRULIC2183").ToList();
        Assert.Equal(2, diagnostics.Count);
        Assert.Equal([new SourceLocation(4, 22), new SourceLocation(4, 25)],
            diagnostics.Select(diagnostic => diagnostic.Location));
    }

    [Fact]
    public void CapabilityLabel_CaseMismatch_NamesTheDeclaredSpelling()
    {
        var result = Analyze("""
            module Test.CapabilityCase

            contextual Before(deadline: Instant): Boolean using [Moment]
              verify "row" {
                (deadline: "2026-01-02T00:00:00Z", moment: "2026-01-01T00:00:00Z") == false
              }
            {
              return Moment < deadline;
            }
            """);

        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "TRULIC2178");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("Moment", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("replace `moment` with `Moment`", diagnostic.Help);
    }

    [Fact]
    public void TransitionCapabilityLabel_CaseMismatch_IsCheckedWithoutAFunctionDeclaration()
    {
        var result = Analyze("""
            module Test.TransitionCapabilityCase

            union Status {
              Draft
              Active
            }

            entity Job {
              Id: Integer
              Status: Status

              transitions on Status {
                using [Moment]
                Activate: Draft => Active

                verify "row" {
                  Activate(Job.Fresh, moment: "2026-01-01T00:00:00Z") is { Status: Status.Active }
                }
              }

              example Fresh { Id: 1, Status: Status.Draft }
            }
            """);

        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "TRULIC2178");
        Assert.Equal("replace `moment` with `Moment`", diagnostic.Help);
        Assert.DoesNotContain(result.Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC2178");
    }
}
