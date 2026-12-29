using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Testing;
using Trulic.Verification.Coverage;
using Trulic.Verification.Internal;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The outcome obligation (#302, TRULIC3005) through the whole pipeline: every
/// outcome of every recorded decision of a function body — the sides of an
/// <c>if</c> or if-expression, the arms of a match, the rows of a table, the
/// sides of each guard leaf — has a <c>Verified</c> row that takes it, a
/// proven claim that reaches it, or a sampled claim that ran it. One
/// TRULIC3005 names each outcome that has none, at its line. Each case pins
/// the whole list.
/// </summary>
public sealed class OutcomeObligationTests : IDisposable
{
    public static System.Collections.Generic.IEnumerable<object[]> StructuralRoleCases =>
        from condition in new[] { "value ? true : false", "match value { true => true\n false => false }", "match (value, value) { (true, _) => true\n (false, _) => false }" }
        from role in new[] { "Check", "Guard", "Condition" }
        from taken in new[] { false, true }
        select new object[] { condition, role, taken };

    // Each condition as a message quotes it: laid out from column 0, four spaces a level.
    private static readonly System.Collections.Generic.Dictionary<string, string> Printed = new(StringComparer.Ordinal)
    {
        ["value ? true : false"] = "value ? true : false",
        ["match value { true => true\n false => false }"] = "match value {\n    true => true\n    false => false\n}",
        ["match (value, value) { (true, _) => true\n (false, _) => false }"] = "match (value, value) {\n    (true, _) => true\n    (false, _) => false\n}",
    };

    [Theory]
    [MemberData(nameof(StructuralRoleCases))]
    public void StructuralExpressionOutcome_UsesSemanticKindMessage(string condition, string role, bool taken)
    {
        var value = taken.ToString().ToLowerInvariant();
        var source = role == "Check"
            ? "private type Gate: Boolean\n check " + condition + " rejects Fault.Bad\n verify \"one side\" { (" + value + ") " + (taken ? "== true" : "rejects Fault.Bad") + " }\n"
            : "private pure Gate(value: Boolean" + (role == "Condition" ? ", other: Boolean" : "") + "): Integer\n"
                + (role == "Guard" ? "{ return match value { _ when " + condition + " => 1\n _ => 0 };\n"
                    : "{ if ((" + condition + ") && other) { return 1; } return 0;\n")
                + " verify \"one side\" { (" + value + (role == "Condition" ? ", true" : "") + ") == " + (taken ? "1" : "0") + " }\n}\n";
        var run = Run("module Test.CheckDescription\nerror Fault { Bad }\n" + source);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        var kind = Enum.Parse<Compiler.Lowering.BranchSiteKind>(role);
        var coverage = TrulicCoverage.Compute(run);
        var findings = OutcomeObligationRule.Check(run.Modules, coverage);
        var outcome = Assert.Single(findings, f => f.Key!.Value.Kind == kind && f.Key.Value.OutcomeId == (taken ? 0 : 1));
        Compiler.Syntax.Views.SyntaxView expression = role switch {
            "Check" => run.Modules.Single().Declarations.OfType<Compiler.Syntax.Views.TypeAliasDeclarationSyntax>().Single().Checks.Single().Condition!,
            "Guard" => ((Compiler.Syntax.Views.MatchExpressionSyntax)run.Modules.Single().Declarations.OfType<Compiler.Syntax.Views.FunctionDeclarationSyntax>().Single().Body!.Statements.OfType<Compiler.Syntax.Views.ReturnStatementSyntax>().Single().Value!).Arms[0].Guard!,
            _ => ((Compiler.Syntax.Views.BinaryExpressionSyntax)run.Modules.Single().Declarations.OfType<Compiler.Syntax.Views.FunctionDeclarationSyntax>().Single().Body!.Statements.OfType<Compiler.Syntax.Views.IfStatementSyntax>().Single().Condition!).Left!,
        };
        Assert.Equal(expression.Location, outcome.Diagnostic.Location);
        Assert.Equal($"Gate: the {(taken ? "false" : "true")} side of {role.ToLowerInvariant()} `{Printed[condition]}` (line {expression.Location.Line}) is reached by no verify row", outcome.Diagnostic.Message);
        Assert.Equal(coverage.SelectMany(owner => owner.Outcomes).Count(o => !o.MeetsObligation && o.Evidence != CoverageEvidence.Dead), findings.Count);
    }

    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-outcomes-").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private VerifyRun Run(string source, Trulic.Compiler.Config.TrulicProjectConfig? config = null)
    {
        var path = Path.Combine(_dir, "Outcomes.trulic");
        File.WriteAllText(path, source);
        return VerifyRunner.RunFiles([path], config: config);
    }

    /// <summary>Every error of the run, whole, one per entry.</summary>
    private static string[] Errors(VerifyRun run) =>
    [
        .. run.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"),
    ];

    [Fact]
    public void PrivateRejection_CallerRowsDischargeWithoutOwnRows()
    {
        var run = Run("""
            module Test.PrivateRejection
            error Fault { Bad }
            private pure Helper(n: Integer): Integer
              rejects Fault
              check n > 0 rejects Fault.Bad
            { return n }
            pure Caller(n: Integer): Integer
              rejects Fault
            {
              return Helper(n)

              verify "caller evidence" {
                (1) == 1
                (0) rejects Fault.Bad
              }
            }
            """);
        Assert.Empty(Errors(run));
        Assert.Equal(2, run.Results.Count(r => r.Subject is not null && r.State == VerificationState.Verified));
        var credit = CallerRows.DocCredit(run);
        var obligations = Assert.IsType<Trulic.Compiler.Analysis.FunctionObligations>(credit["Test.PrivateRejection.Helper"].Obligations);
        Assert.Equal((0, 0, "Happy paths 0/0 · Rejections 1/1", "Rejections 1/1"),
            (obligations.HappyPathsMet, obligations.RequiredHappyPaths, obligations.Summary, obligations.DocumentationSummary));
        Assert.Equal(new[] { "Fault.Bad" }, obligations.Rejections);
        Assert.Empty(obligations.Missing);
        var json = DocRender.Json(run.Modules, run.Analysis!, callerCredit: credit);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var emitted = document.RootElement.GetProperty("modules")[0].GetProperty("functions")[0].GetProperty("obligations");
        Assert.Equal("{\"summary\":\"Rejections 1/1\",\"happyPaths\":0,\"requiredHappyPaths\":0,\"rejections\":[\"Fault.Bad\"],\"missing\":[]}",
            System.Text.Json.JsonSerializer.Serialize(emitted));

    }

    [Fact]
    public void ATypeAliasRow_IsQuotedWithItsBareInput_LaidOutAsTheFormatterLaysItOut()
    {
        var run = Run("""
            module Test.AliasQuote
            error Fault { Bad }
            private pure Boundary(n: Integer): Boolean { return n > 0 }
            type Positive: Integer
              check Boundary(value) rejects Fault.Bad
              verify "boundary" {
                (match true {
                  true => 1
                  false => 2
                }) == 1
                (0) rejects Fault.Bad
              }
            """);
        Assert.Empty(Errors(run));
        Assert.Equal(
            new[]
            {
                "Boundary(1) → true (via Positive \"boundary\": match true {\n    true => 1\n    false => 2\n} == 1)",
                "Boundary(0) → false (via Positive \"boundary\": 0 rejects Fault.Bad)",
            },
            CallerRows.DocCredit(run)["Test.AliasQuote.Boundary"].Quotes);
    }

    [Fact]
    public void PrivateWithoutCallers_OwesOutcomesInsteadOfOwnRows()
    {
        var run = Run("""
            module Test.PrivateWithoutCallers
            private pure Helper(n: Integer): Integer {
              return n > 0 ? 1 : 0
            }
            """);
        Assert.Equal(new[] { "TRULIC3005", "TRULIC3005" },
            run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
    }

    [Fact]
    public void PrivateRejection_WithoutARejectedCallerCallStillOwesEvidence()
    {
        var run = Run("""
            module Test.PrivateMissing
            error Fault { Bad }
            private pure Helper(n: Integer): Integer rejects Fault
              check n > 0 rejects Fault.Bad
            { return n }
            pure Caller(n: Integer): Integer rejects Fault
            {
              return Helper(n)

              verify "success only" { (1) == 1 }
            }
            """);
        Assert.Equal(new[] { "TRULIC3002", "TRULIC3005" }, run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        Assert.Equal(new[] {
            "TRULIC3002 3:1 Rejection 'Fault.Bad' is used in function 'Helper' but has no verification",
            "TRULIC3005 4:9 Helper: the false side of check `n > 0` (line 4) is reached by no verify row",
        }, OutcomeObligationRule.Check(run.Modules, TrulicCoverage.Compute(run)).Select(f => $"{f.Diagnostic.Code} {f.Diagnostic.Location.Line}:{f.Diagnostic.Location.Column} {f.Diagnostic.Message}"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Product")]
    public void PrivateRejection_UnionRecordsPreserveQualifiedKindUnderNamespacePrefix(string? prefix)
    {
        var config = Trulic.Compiler.Config.TrulicProjectConfig.Empty with { NamespacePrefix = prefix };
        var run = Run("""
            module Test.PrivateChannels
            error First { Bad }
            error Second { Bad }
            private pure Helper(n: Integer): Integer rejects First | Second
              check n != 0 rejects First.Bad
              check n >= 0 rejects Second.Bad
            { return n }
            pure Caller(n: Integer): Integer rejects First | Second
            {
              return Helper(n)

              verify "all channels" {
                (1) == 1
                (0) rejects First.Bad
                (-1) rejects Second.Bad
              }
            }
            """, config);
        Assert.Empty(Errors(run));
        var calls = run.Results.Where(r => r.Subject is not null).SelectMany(r => r.Calls ?? [])
            .Where(c => c.Function == "Test.PrivateChannels.Helper").ToArray();
        Assert.Equal(new[] { "Returned:",
            $"Rejected:{(prefix is null ? "" : prefix + ".")}Test.PrivateChannels.First+Variants+Bad",
            $"Rejected:{(prefix is null ? "" : prefix + ".")}Test.PrivateChannels.Second+Variants+Bad" },
            calls.Select(c => $"{c.Exit}:{c.RejectionType}"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrivateForwarder_OwesEvidenceForItsOwnRejectedCall(bool rejectionRow)
    {
        var extra = rejectionRow ? "(0) rejects Fault.Bad" : "";
        var run = Run($$"""
            module Test.PrivateForwarder
            error Fault { Bad }
            private pure Leaf(n: Integer): Integer rejects Fault
              check n > 0 rejects Fault.Bad
            { return n }
            private pure Helper(n: Integer): Integer rejects Fault { return Leaf(n) }
            pure Caller(n: Integer): Integer rejects Fault
            {
              return Helper(n)

              verify "caller" {
                (1) == 1
                {{extra}}
              }
            }
            """);
        Assert.Equal(rejectionRow ? [] : new[] {
            "TRULIC3002 3:1 Rejection 'Fault.Bad' is used in function 'Leaf' but has no verification",
            "TRULIC3005 4:9 Leaf: the false side of check `n > 0` (line 4) is reached by no verify row",
            "TRULIC3002 6:1 Rejection 'Fault.Bad' is used in function 'Helper' but has no verification",
        }, OutcomeObligationRule.Check(run.Modules, TrulicCoverage.Compute(run)).Select(f => $"{f.Diagnostic.Code} {f.Diagnostic.Location.Line}:{f.Diagnostic.Location.Column} {f.Diagnostic.Message}"));
    }

    [Theory]
    [InlineData("alias")]
    [InlineData("shape")]
    [InlineData("entity")]
    [InlineData("generic shape")]
    [InlineData("generic entity")]
    public void PrivateLandingRejection_HasQualifiedEvidenceFromCallers(string kind)
    {
        var generic = kind.StartsWith("generic", StringComparison.Ordinal);
        var entity = kind.EndsWith("entity", StringComparison.Ordinal);
        var record = kind != "alias";
        var type = generic ? "Item<Integer>" : "Item";
        var declaration = record
            ? $"{(entity ? "entity" : "shape")} Item{(generic ? "<T>" : "")} {{\n {(entity ? "ItemId: Integer\n" : "")} Value: Integer\n {(generic ? "Payload: T\n" : "")} check Value > 0 rejects Bad(\"positive\")\n}}"
            : "type Item: Integer check value > 0 rejects Bad(\"positive\")";
        var construction = record ? $"{type} {{ {(entity ? "ItemId: 1, " : "")}Value: n{(generic ? ", Payload: 1" : "")} }}" : "Item(n)";
        // An entity compares by its identity, so its row checks the other fields with a pattern (ADR-0080).
        var expected = entity ? $"is {{ ItemId: 1, Value: 1{(generic ? ", Payload: 1" : "")} }}"
            : record ? $"== {type} {{ Value: 1{(generic ? ", Payload: 1" : "")} }}" : "== Item(1)";
        var run = Run($$"""
            module Test.PrivateLanding
            {{declaration}}
            private pure Build(n: Integer): {{type}} rejects Item.Bad { return {{construction}} }
            pure Caller(n: Integer): {{type}} rejects Item.Bad
            {
              return Build(n)

              verify "landings" {
                (1) {{expected}}
                (0) rejects Item.Bad
              }
            }
            """);
        Assert.Empty(Errors(run));
        var calls = run.Results.Where(r => r.Subject is not null).SelectMany(r => r.Calls ?? [])
            .Where(c => c.Function == "Test.PrivateLanding.Build").ToArray();
        Assert.Equal(new[] { "Returned:", "Rejected:Test.PrivateLanding.Item+Variants+Bad" },
            calls.Select(c => $"{c.Exit}:{c.RejectionType}"));
    }

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 2)]
    public void PrivateContract_BeforeAndAfterExamplesCompileAndRun(bool usePrivate, int rows)
    {
        var modifier = usePrivate ? "private " : "";
        var ownRows = usePrivate ? "" : "verify \"helper\" {\n (1) == 1\n (0) rejects Fault.Bad\n }";
        var run = Run($$"""
            module Docs.PrivateContract
            error Fault { Bad }
            {{modifier}}pure Helper(n: Integer): Integer
              rejects Fault
              check n > 0 rejects Fault.Bad
            { return n
              {{ownRows}}
            }
            pure Caller(n: Integer): Integer
              rejects Fault
            {
              return Helper(n)

              verify "caller" {
                (1) == 1
                (0) rejects Fault.Bad
              }
            }
            """);
        Assert.Empty(Errors(run));
        Assert.Equal(rows, run.Results.Count(r => r.Subject is not null));
        Assert.Equal(rows, run.Results.Count(r => r.Subject is not null && r.State == VerificationState.Verified));
    }

    private const string TwelveArms = """
        module Test.Twelve

        pure Classify(n: Integer): String
        {
          return match n {
            < 0 => "negative"
            0 => "zero"
            1 => "one"
            2 => "two"
            3 => "three"
            4 => "four"
            5 => "five"
            6 => "six"
            7 => "seven"
            8 => "eight"
            9 => "nine"
            _ => "many"
          }

          verify "one row" {
            (-5) == "negative"
          }
        }
        """;

    /// <summary>
    /// The red demo of #302: one row of a twelve-arm match takes one arm, and
    /// the eleven it leaves are each named. The `/ 4` step asked this function
    /// for 3 rows and was met by any 3 that took 3 arms.
    /// </summary>
    [Fact]
    public void OneRowOfATwelveArmMatch_NamesTheElevenArmsNoRowTakes()
    {
        Assert.Equal(
            [
                "TRULIC3005 7:5 Classify: arm `0 => \"zero\"` (line 7) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 8:5 Classify: arm `1 => \"one\"` (line 8) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 9:5 Classify: arm `2 => \"two\"` (line 9) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 10:5 Classify: arm `3 => \"three\"` (line 10) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 11:5 Classify: arm `4 => \"four\"` (line 11) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 12:5 Classify: arm `5 => \"five\"` (line 12) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 13:5 Classify: arm `6 => \"six\"` (line 13) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 14:5 Classify: arm `7 => \"seven\"` (line 14) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 15:5 Classify: arm `8 => \"eight\"` (line 15) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 16:5 Classify: arm `9 => \"nine\"` (line 16) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 17:5 Classify: arm `_ => \"many\"` (line 17) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
            ],
            Errors(Run(TwelveArms)));
    }

    /// <summary>
    /// The finding's help says what discharges it, and a caller's row counts
    /// (#1278).
    /// </summary>
    [Fact]
    public void AnUntakenOutcome_SaysWhatTakesIt()
    {
        const string help = "add a verify row whose path takes it, or a `verify … forall` claim that reaches it; "
            + "a row of a function that calls `Classify` counts too";
        Assert.Equal(
            Enumerable.Repeat((DiagnosticCodes.UntakenOutcome, (string?)help), 11),
            Run(TwelveArms).Diagnostics.Select(d => (d.Code, d.Help)));
    }

    /// <summary>
    /// The other red demo: eight `if` expressions (CC 9, so the `/ 4` step
    /// asked for 3 rows) and two rows that between them take both sides of
    /// every one. Every outcome is taken, so it passes.
    /// </summary>
    [Fact]
    public void EightIfsAndTwoRowsTakingEverySide_MeetTheObligation()
    {
        var run = Run("""
            module Test.Eight

            pure Score(a: Boolean): Integer
            {
              let s1 = a ? 1 : 0
              let s2 = a ? 1 : 0
              let s3 = a ? 1 : 0
              let s4 = a ? 1 : 0
              let s5 = a ? 1 : 0
              let s6 = a ? 1 : 0
              let s7 = a ? 1 : 0
              let s8 = a ? 1 : 0
              return s1 + s2 + s3 + s4 + s5 + s6 + s7 + s8

              verify "both ways" {
                (true) == 8
                (false) == 0
              }
            }
            """);

        Assert.Empty(Errors(run));
        Assert.False(run.HasFailures);
    }

    private const string FailedRowSource = """
        module Test.Failed

        pure Sign(n: Integer): Integer
        {
          if (n < 0) {
            return -1
          }
          return 1

          verify "rows" {
            (-3) == -1
            (4) == 2
          }
        }
        """;

    /// <summary>
    /// A <c>Failed</c> row ran its path, so the coverage report credits the
    /// outcome it took; the obligation reads <c>Verified</c> rows only, so the
    /// outcome is still named until the row passes (#302).
    /// </summary>
    [Fact]
    public void AFailedRow_IsCreditedByTheReport_AndNotByTheObligation()
    {
        var run = Run(FailedRowSource);

        var error = Assert.Single(Errors(run));
        Assert.Equal("TRULIC3005 5:3 Sign: the false side of `if (n < 0)` (line 5) needs passing evidence. Sign \"rows\" row 2 at 12:5 reached it and failed.", error);
        Assert.Empty(run.SuggestedRows);
        var sign = TrulicCoverage.Compute(run).Single(f => f.Target == "Test.Failed.Sign");
        Assert.Equal(
            ["5:If#0 ByExample meets=False", "5:If#1 ByExample meets=True"],
            sign.Outcomes
                .OrderBy(o => o.Key.OutcomeId)
                .Select(o => $"{o.Key.Line}:{o.Key.Kind}#{o.Key.OutcomeId} {o.Evidence} meets={o.MeetsObligation}"));
    }

    [Fact]
    public void FailedBoundary_SeparatesFailedOnlyMixedAndUnvisitedArms()
    {
        var run = Run("""
            module Test.Bands
            pure Band(n: Integer): Integer
            {
              return match n {
                < 0 => -1
                < 2 => 1
                _ => 2
              }

              verify "boundary" {
                (-1) == 0
                (0) == 0
                (1) == 1
              }
            }
            """);
        Assert.Equal([
            "TRULIC3005 5:5 Band: arm `< 0 => -1` (line 5) needs passing evidence. Band \"boundary\" row 1 at 11:5 reached it and failed.",
            "TRULIC3005 7:5 Band: arm `_ => 2` (line 7) is reached by no verify row",
        ], Errors(run));
        Assert.Empty(run.SuggestedRows);
        var coverage = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal(["0 ByExample False 11", "1 ByExample True 12", "2 None False "],
            coverage.Outcomes.Select(o => $"{o.Key.OutcomeId} {o.Evidence} {o.MeetsObligation} {string.Join(",", o.FailedRows.Select(r => r.Line))}"));
    }

    /// <summary>
    /// A dead outcome (#1276) owes no row: TRULIC3022 is its diagnostic, and
    /// the outcome obligation does not name it.
    /// </summary>
    [Fact]
    public void ADeadOutcome_OwesNoRow()
    {
        Assert.Equal(
            ["TRULIC3022 10:12 Sign: else branch (line 10) is unreachable: the conditions on lines 5 and 8 leave no input for it. Remove it."],
            Errors(Run(DeadOutcomeRuleTests.DeadElseSource)));
    }

    [Theory]
    [InlineData("match s { L.Variants.Open => 1, _ => 4 }")]
    [InlineData("match (s, s) { (L.Variants.Open, _) => 1, (_, _) => 4 }")]
    public void AnAliasNamedVariants_UsesTheSameEnumInTheCheckAndTheDecision(string decision)
    {
        var lib = Path.Combine(_dir, "Lib.trulic");
        var app = Path.Combine(_dir, "App.trulic");
        File.WriteAllText(lib, """
            module Hf.Lib
            enum Status { Open, Closed }
            type Variants: Status
            """);
        File.WriteAllText(app, $$"""
            module Hf.App
            import Hf.Lib as L { Status, Variants }
            error E { Invalid }
            pure Score(s: Status): Integer
              rejects E
              check s != L.Variants.Closed rejects E.Invalid
            {
              return {{decision}}

              verify "scores" {
                (Status.Open) == 1
                (Status.Closed) rejects E.Invalid
              }
            }
            """);

        var run = VerifyRunner.RunFiles([lib, app]);
        Assert.Empty(Errors(run));
        var owner = Assert.Single(TrulicCoverage.Compute(run), o => o.Target == "Hf.App.Score");
        Assert.Equal([CoverageEvidence.ByExample, CoverageEvidence.Dead],
            owner.Outcomes.Where(o => o.Key.Line == 8).OrderBy(o => o.Key.OutcomeId).Select(o => o.Evidence));
    }

    private static void FallbackEvidence(VerifyRun run, string target, CoverageEvidence last)
    {
        var owner = Assert.Single(TrulicCoverage.Compute(run), o => o.Target == target);
        var outcomes = owner.Outcomes.Where(o => o.Key.Line == 7).OrderBy(o => o.Key.OutcomeId);
        Assert.Equal([(CoverageEvidence.ByExample, true), (CoverageEvidence.ByExample, true),
            (last, last == CoverageEvidence.ByExample)], outcomes.Select(o => (o.Evidence, o.CountsInReport)));
    }

    [Theory]
    [InlineData("Stat", false)]
    [InlineData("Stat", true)]
    [InlineData("Stat, Status", false)]
    [InlineData("Stat, Status", true)]
    public void NestedCheck_ExcludesOnlyTheRejectedEnumCase(string imports, bool table)
    {
        var lib = Path.Combine(_dir, "Lib.trulic");
        var app = Path.Combine(_dir, "App.trulic");
        File.WriteAllText(lib, """
            module Hf.Lib
            enum Status { Open, Pending, Closed }
            type Stat: Status
            """);
        var decision = table
            ? "match (s, s) { (Stat.Open, _) => 1, (Stat.Closed, _) => 3, (_, _) => 4 }"
            : "match s { Stat.Open => 1, Stat.Closed => 3, _ => 4 }";
        VerifyRun Score(string contract, string lastRow)
        {
            File.WriteAllText(app, $$"""
                module Hf.App
                import Hf.Lib { {{imports}} }
                error E { Invalid }
                pure Score(s: Stat): Integer
                  {{contract}}
                {
                  return {{decision}}

                  verify "scores" {
                    (Stat.Open) == 1
                    (Stat.Closed) == 3
                    {{lastRow}}
                  }
                }
                """);
            return VerifyRunner.RunFiles([lib, app]);
        }

        var excluded = Score("rejects E check match s { Stat.Pending => false, _ => true } rejects E.Invalid",
            "(Stat.Pending) rejects E.Invalid");
        Assert.Empty(Errors(excluded));
        Assert.All(excluded.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.Equal(table ? 1 : 0, excluded.Results.Count(r => r.Claim == ModuleVcClaim.DecisionTableCoverage));
        var reach = excluded.Results.Where(r => r.Claim == ModuleVcClaim.DecisionTableReachability)
            .OrderBy(r => r.Line).ThenBy(r => r.Column);
        var column = table ? 69 : 54;
        Assert.Equal([(5, 29, true), (5, 52, true), (7, table ? 25 : 20, true),
            (7, table ? 46 : 36, true), (7, column, false)], reach.Select(r => (r.Line, r.Column, r.Witness is not null)));
        FallbackEvidence(excluded, "Hf.App.Score", CoverageEvidence.Dead);
        var evaluator = CoreEvaluator.Build(excluded.Modules, excluded.ModulePaths, config: null);
        var rows = excluded.Results.Where(r => r.Subject is not null).ToArray();
        var comparison = CoreEvaluatorParity.Compare(rows, excluded.BranchTables, evaluator,
            CoreEvaluatorParity.Run(evaluator, filter: null, default));
        Assert.True(comparison.Compared == 3 && comparison.Mismatches.Count == 0, comparison.Report);

        var missing = Score("", "");
        var fallback = table ? "table row `(_, _) => 4`" : "arm `_ => 4`";
        var member = imports == "Stat" ? "Stat.Pending" : "Status.Pending";
        Assert.Equal([$"TRULIC3005 7:{column} Score: {fallback} (line 7) is reached by no verify row. "
            + $"The inputs (s = {member}) reach it: `trulic compile fix` adds the row "
            + $"`({member}) == ___`, and the expected value is yours to state"], Errors(missing));
        FallbackEvidence(missing, "Hf.App.Score", CoverageEvidence.None);

        var repaired = Score("", "(Stat.Pending) == 4");
        Assert.Empty(Errors(repaired));
        FallbackEvidence(repaired, "Hf.App.Score", CoverageEvidence.ByExample);
    }

    [Theory]
    [InlineData("match s { Status.Open => 1, Status.Pending => 2, _ => 4 }", "arm `_ => 4`", 59)]
    [InlineData("match (s, s) { (Status.Open, _) => 1, (Status.Pending, _) => 2, (_, _) => 4 }", "table row `(_, _) => 4`", 74)]
    public void EnumFallback_OwesARowOnlyWhenAdmitted(string decision, string fallback, int column)
    {
        VerifyRun Score(string contract, string lastRow) => Run($$"""
            module Audit.Score
            enum Status { Open, Pending, Closed }
            error E { Invalid }
            pure Score(s: Status): Integer
              {{contract}}
            {
              return {{decision}}

              verify "scores" {
                (Status.Open) == 1
                (Status.Pending) == 2
                {{lastRow}}
              }
            }
            """);

        var excluded = Score("rejects E check s != Status.Closed rejects E.Invalid", "(Status.Closed) rejects E.Invalid");
        Assert.Empty(Errors(excluded));
        FallbackEvidence(excluded, "Audit.Score.Score", CoverageEvidence.Dead);

        var message = $"TRULIC3005 7:{column} Score: {fallback} (line 7) is reached by no verify row. ";
        var unknown = Score("rejects E check !s.Text.startsWith(\"C\") rejects E.Invalid", "(Status.Closed) rejects E.Invalid");
        Assert.Equal([message + "The verifier could not name inputs a row can write that reach it, so no row is suggested"], Errors(unknown));
        FallbackEvidence(unknown, "Audit.Score.Score", CoverageEvidence.None);

        var missing = Score("", "");
        Assert.Equal([message + "The inputs (s = Status.Closed) reach it: `trulic compile fix` adds the row "
            + "`(Status.Closed) == ___`, and the expected value is yours to state"], Errors(missing));
        FallbackEvidence(missing, "Audit.Score.Score", CoverageEvidence.None);

        var covered = Score("", "(Status.Closed) == 4");
        Assert.Empty(Errors(covered));
        FallbackEvidence(covered, "Audit.Score.Score", CoverageEvidence.ByExample);
    }

    [Theory]
    [InlineData("table", "table row")]
    [InlineData("match", "match arm")]
    public void ADeadRow_OwesNoRow_AndHidesTheBranchesInItsResult(string form, string what)
    {
        var source = $$"""
            module Audit.Dead

            error E {
              Small
            }

            pure Pick(n: Integer): Integer
              rejects E
              check n > 10 rejects E.Small
            {
              return {{(form == "table"
                  ? "match (n, n) {\n    (> 5, _) => 1\n    (> 3, _) => (n > 100 ? 2 : 3)\n    (_, _) => 4\n  }"
                  : "match n {\n    > 5 => 1\n    > 3 => (n > 100 ? 2 : 3)\n    _ => 4\n  }")}}

              verify "rows" {
                (11) == 1
                (5) rejects E.Small
              }
            }
            """;

        string[] expected =
        [
            $"TRULIC3022 13:5 Pick: {what} 2 (line 13) is unreachable: the conditions on lines 12 and 13 and the check on line 9 leave no input for it. Remove it.",
        ];
        var run = Run(source);
        Assert.Equal(expected, Errors(run));
        var reach = run.Results.Where(r => r.Claim == ModuleVcClaim.DecisionTableReachability).OrderBy(r => r.Line);
        Assert.Equal(new[]
        {
            (12, VerificationState.Verified, true),
            (13, VerificationState.Failed, false),
            (14, VerificationState.Verified, false),
        }, reach.Select(r => (r.Line, r.State, r.Witness is not null)));
        Assert.Equal("No admitted input selects this arm. The decision needs it to cover the full input domain.",
            reach.Last().Message);
        var owner = Assert.Single(TrulicCoverage.Compute(run), o => o.Target == "Audit.Dead.Pick");
        var decision = owner.Outcomes.Where(o => o.Key.Line == 11).OrderBy(o => o.Key.OutcomeId);
        Assert.Equal(new[] { CoverageEvidence.ByExample, CoverageEvidence.Dead, CoverageEvidence.Dead },
            decision.Select(o => o.Evidence));
    }

    /// <summary>
    /// A proven <c>verify … forall</c> claim reaches the outcomes Z3 found for
    /// it, and that meets the obligation without a row (#302 Q4).
    /// </summary>
    [Fact]
    public void AProvenClaim_MeetsTheObligation_ForTheOutcomesItReaches()
    {
        var run = Run("""
            module Test.Proof

            pure Clamp(n: Integer): Integer
            {
              if (n < 0) {
                return 0
              }
              return n

              verify "inside" {
                (5) == 5
              }
              verify "never negative" forall (n) {
                (n) >= 0
              }
            }
            """);

        Assert.Empty(Errors(run));
        var clamp = TrulicCoverage.Compute(run).Single(f => f.Target == "Test.Proof.Clamp");
        Assert.Equal(
            ["5:If#0 ByExample", "5:If#1 ByProofOnly"],
            clamp.Outcomes
                .OrderBy(o => o.Key.OutcomeId)
                .Select(o => $"{o.Key.Line}:{o.Key.Kind}#{o.Key.OutcomeId} {o.Evidence}"));
    }

    /// <summary>
    /// Each kind of outcome is named as the author wrote it: an if-expression's
    /// sides, a table row, and a guard leaf's side.
    /// </summary>
    [Fact]
    public void EachKindOfOutcome_IsNamedAsWritten()
    {
        var run = Run("""
            module Test.Kinds

            pure Fee(zone: Integer, rush: Boolean, vip: Boolean): Integer
            {
              let base = match (zone, zone) {
                (1, _) => 10
                (_, _) => 20
              }
              let extra = rush ? 3 : 0
              return match zone {
                _ when rush && vip => 0
                _ => base + extra
              }

              verify "one row" {
                (1, true, false) == 13
              }
            }
            """);

        Assert.Equal(
            [
                "TRULIC3005 7:5 Fee: table row `(_, _) => 20` (line 7) is reached by no verify row. The inputs (zone = 2, rush = false, vip = false) reach it: `trulic compile fix` adds the row `(2, false, false) == ___`, and the expected value is yours to state",
                "TRULIC3005 9:26 Fee: else branch of `rush ? …` (line 9) is reached by no verify row. The inputs (zone = 0, rush = false, vip = false) reach it: `trulic compile fix` adds the row `(0, false, false) == ___`, and the expected value is yours to state",
                "TRULIC3005 11:5 Fee: arm `_ when rush && vip => 0` (line 11) is reached by no verify row. The inputs (zone = 0, rush = true, vip = true) reach it: `trulic compile fix` adds the row `(0, true, true) == ___`, and the expected value is yours to state",
                "TRULIC3005 11:12 Fee: the false side of guard `rush` (line 11) is reached by no verify row. The inputs (zone = 0, rush = false, vip = false) reach it: `trulic compile fix` adds the row `(0, false, false) == ___`, and the expected value is yours to state",
                "TRULIC3005 11:20 Fee: the true side of guard `vip` (line 11) is reached by no verify row. The inputs (zone = 0, rush = true, vip = true) reach it: `trulic compile fix` adds the row `(0, true, true) == ___`, and the expected value is yours to state",
            ],
            Errors(run));
    }

    private static string[] Outcomes(VerifyRun run, string target) =>
    [
        .. TrulicCoverage.Compute(run).Single(f => f.Target == target).Outcomes
            .OrderBy(o => o.Key.Line).ThenBy(o => o.Key.Column).ThenBy(o => o.Key.OutcomeId)
            .Select(o => $"{o.Key.Line}:{o.Key.Column}:{o.Key.Kind}#{o.Key.OutcomeId} {o.Evidence}"),
    ];

    /// <summary>
    /// The false side of the last arm's guard leaves the match with no arm;
    /// the exhaustiveness proof says no input does, so it is a dead outcome in
    /// the report and owes no row (FallOffOutcomes). The true side, and both
    /// sides of the guard before it, are outcomes like any other.
    /// </summary>
    [Fact]
    public void TheSideThatLeavesTheMatch_IsDead_AndOwesNoRow()
    {
        var run = Run("""
            module Test.FallOff

            pure Keep(n: Integer): Boolean
            {
              return match n {
                _ when n >= 0 => true
                _ when n < 0 => false
              }

              verify "rows" {
                (3) == true
                (-1) == false
              }
            }
            """);

        Assert.Empty(Errors(run));
        Assert.Equal(
            [
                "5:10:Match#0 ByExample",
                "5:10:Match#1 ByExample",
                "6:12:Guard#0 ByExample",
                "6:12:Guard#1 ByExample",
                "7:12:Guard#0 Dead",
                "7:12:Guard#1 ByExample",
            ],
            Outcomes(run, "Test.FallOff.Keep"));
    }

    /// <summary>
    /// An untaken outcome the rule cannot word is still named (review N6):
    /// coverage holding a key no decision of the body sits at gets the
    /// generic sentence at the key's position, so the build fails closed.
    /// It was dropped, and the function passed with an outcome owed.
    /// </summary>
    [Fact]
    public void AnUntakenOutcomeAtNoKnownDecision_IsNamedByItsPosition()
    {
        var run = Run("""
            module Test.Unknown

            pure Sign(n: Integer): Integer
            {
              if (n < 0) {
                return -1
              }
              return 1

              verify "rows" {
                (3) == 1
                (-3) == -1
              }
            }
            """);
        var sign = TrulicCoverage.Compute(run).Single(f => f.Target == "Test.Unknown.Sign");
        var unknown = new OutcomeCoverage(new OutcomeKey(40, 7, Trulic.Compiler.Lowering.BranchSiteKind.Match, 2), CoverageEvidence.None);
        var fabricated = sign with { Lines = [.. sign.Lines, new LineCoverage(40, 0, 0, 1) { Outcomes = [unknown] }] };

        Assert.Equal(
            ["TRULIC3005 40:7 Sign: outcome 2 of the decision at 40:7 is reached by no verify row"],
            OutcomeObligationRule.Check(run.Modules, [fabricated])
                .Select(f => $"{f.Diagnostic.Code} {f.Diagnostic.Location.Line}:{f.Diagnostic.Location.Column} {f.Diagnostic.Message}"));
    }

    /// <summary>
    /// A row credits another function only with what its subject ran there
    /// (review B2): the call of `Clamp` in `Price`'s expected side takes
    /// Clamp's then branch, which `Price(2)` never runs, so the branch is
    /// still owed. A call is the subject's when it runs inside the subject
    /// call's span of the row's path (review B4).
    /// </summary>
    [Fact]
    public void ACallInARowsExpectedSide_CreditsTheCalleeNothing()
    {
        var run = Run("""
            module Test.Entangled

            pure Clamp(n: Integer): Integer
            {
              if (n < 0) {
                return 0
              }
              return n

              verify "clamp" {
                (5) == 5
              }
            }

            pure Price(n: Integer): Integer
            {
              return Clamp(n) + 40

              verify "price" {
                (2) == Clamp(-1) + 42
              }
            }
            """);

        var error = Assert.Single(Errors(run));
        AssertIntWitnessOutcome(
            error,
            "TRULIC3005 5:14 Clamp: then branch of `if (n < 0)` (line 5) is reached by no verify row. ",
            "n",
            v => v < 0);
        Assert.Equal(
            [
                "5:3:If#0 ByExample",
                "5:3:If#1 None",
            ],
            Outcomes(run, "Test.Entangled.Clamp"));
    }

    /// <summary>
    /// The subject's own call of a helper credits it, though the row's
    /// expected side calls the helper too (review B4): `Price(-3)` runs
    /// `Clamp(-3)`, which takes the then branch, inside its span of the path;
    /// `Clamp(7)` on the expected side runs after it and credits nothing.
    /// </summary>
    [Fact]
    public void TheSubjectsCallOfAHelper_CreditsIt_ThoughTheExpectedSideCallsItToo()
    {
        var run = Run("""
            module Test.Spans

            pure Clamp(n: Integer): Integer
            {
              if (n < 0) {
                return 0
              }
              return n

              verify "clamp" {
                (5) == 5
              }
            }

            pure Price(n: Integer): Integer
            {
              return Clamp(n)

              verify "price" {
                (-3) == Clamp(7) * 0
              }
            }
            """);

        Assert.Empty(Errors(run));
        Assert.Equal(
            [
                "5:3:If#0 ByExample",
                "5:3:If#1 ByExample",
            ],
            Outcomes(run, "Test.Spans.Clamp"));
    }

    /// <summary>
    /// A field label that shares a function's name is no call of it (review
    /// B4): the row's input `Item { Fee: -3 }` names the field `Fee`, and
    /// `Price` calls the function `Fee`, whose then branch that call takes.
    /// </summary>
    [Fact]
    public void AFieldNamedAsAFunction_LeavesTheSubjectsCallOfItCredited()
    {
        var run = Run("""
            module Test.Labels

            shape Item {
              Fee: Integer
            }

            pure Fee(n: Integer): Integer
            {
              if (n < 0) {
                return 0
              }
              return n

              verify "fee" {
                (5) == 5
              }
            }

            pure Price(i: Item): Integer
            {
              return Fee(i.Fee) * 10

              verify "price" {
                (Item { Fee: -3 }) == 0
              }
            }
            """);

        Assert.Empty(Errors(run));
        Assert.Equal(
            [
                "9:3:If#0 ByExample",
                "9:3:If#1 ByExample",
            ],
            Outcomes(run, "Test.Labels.Fee"));
    }

    /// <summary>
    /// A transition records no call of its own, so the calls its row makes
    /// are the transition's: the guard's call `Ok(2)` takes Ok's then branch,
    /// which Ok's own row leaves (Codex r4441000755, the build's side). The
    /// row names `Door`, whose transitions call `Ok`, so a rule by name drops
    /// that credit.
    /// </summary>
    [Fact]
    public void ATransitionRowsGuardCall_CreditsTheHelper()
    {
        var run = Run("""
            module Test.Guarded

            pure Ok(n: Integer): Boolean
            {
              if (n > 1) {
                return true
              }
              return false

              verify "ok" {
                (0) == false
              }
            }

            union Door {
              Closed
              Locked

              transitions {
                Lock(turns: Integer) {
                  Closed => Locked when Ok(turns)
                  Closed => unchanged
                }

                verify "locking" {
                  Lock(Closed, 0) == Door.Closed
                  Lock(Closed, 2) == Door.Locked
                }
              }
            }
            """);

        Assert.Empty(Errors(run));
        Assert.Equal(
            [
                "5:3:If#0 ByExample",
                "5:3:If#1 ByExample",
            ],
            Outcomes(run, "Test.Guarded.Ok"));
    }

    /// <summary>
    /// The calls on a row's input and expected sides credit nothing, whatever
    /// the row's subject is (review B6). `Count(-1)` is the transition row's
    /// input and `Pick(-1)` its expected value; `F(-1)` is a call of F's own
    /// function on its expected side, which runs `Clamp(-1)`. The span rule
    /// read every call of a transition row as the transition's, and any call
    /// of the row's function that no earlier call held as its subject, so
    /// each then branch was credited and the build passed. The row now marks
    /// its subject in its run.
    /// </summary>
    [Fact]
    public void AnOwnFunctionInput_SelectsTheOuterCall_AsTheSubject()
    {
        var source = """
            module Test.NestedInput

            pure Clamp(n: Integer): Integer
            {
              if (n < 0) {
                return 0
              }
              return n

              verify "clamp" { (5) == 5 }
            }

            pure F(n: Integer): Integer
            {
              return Clamp(n)

              verify "f" { (F(-1)) == 0 }
            }
            """.ReplaceLineEndings("\n");
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(source);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        var run = Run(source);
        Assert.Equal(["Clamp_clamp:Verified", "F_f:Verified"], run.Results.Select(r => r.EntryName + ":" + r.State).ToArray());
        Assert.Equal([new CallSpan(0, 1), new CallSpan(2, 4)], run.Results.Select(r => r.Subject!).ToArray());
        Assert.Equal(
            [
                "Test.NestedInput.Clamp(5) caps=[] checks=0 body=True line=8 exit=Returned result=5 path=0:1 parent=-1",
                "Test.NestedInput.F(-1) caps=[] checks=0 body=True line=15 exit=Returned result=0 path=0:1 parent=-1",
                "Test.NestedInput.Clamp(-1) caps=[] checks=0 body=True line=6 exit=Returned result=0 path=0:1 parent=0",
                "Test.NestedInput.F(0) caps=[] checks=0 body=True line=15 exit=Returned result=0 path=1:2 parent=-1",
                "Test.NestedInput.Clamp(0) caps=[] checks=0 body=True line=8 exit=Returned result=0 path=1:2 parent=2",
            ],
            run.Results.SelectMany(r => r.Calls!).Select(c => FormattableString.Invariant(
                $"{c.Function}({string.Join(",", c.Arguments)}) caps=[{string.Join(",", c.Capabilities)}] checks={c.ChecksReached} body={c.BodyEntered} line={c.LastLine} exit={c.Exit} result={c.Result} path={c.PathFrom}:{c.PathTo} parent={c.Parent}")).ToArray());
        var error = Assert.Single(Errors(run));
        AssertIntWitnessOutcome(
            error,
            "TRULIC3005 5:14 Clamp: then branch of `if (n < 0)` (line 5) is reached by no verify row. ",
            "n",
            v => v < 0);
    }

    [Fact]
    public void TheCallsOnARowsInputAndExpectedSides_CreditNothing()
    {
        var run = Run("""
            module Test.Sides

            union Door {
              Closed
              Locked

              transitions { init Closed
                Lock(turns: Integer) {
                  Closed => Locked when turns > 1
                  Closed => unchanged
                }

                verify "locking" {
                  Lock(Closed, Count(-1)) == Pick(-1)
                  Lock(Closed, 1) == Door.Closed
                  Lock(Closed, 2) == Door.Locked
                }
              }
            }

            pure Pick(n: Integer): Door
            {
              if (n < 0) {
                return Door.Closed
              }
              return Door.Closed

              verify "pick" {
                (5) == Door.Closed
              }
            }

            pure Count(n: Integer): Integer
            {
              if (n < 0) {
                return 0
              }
              return n

              verify "count" {
                (5) == 5
              }
            }

            pure Clamp(n: Integer): Integer
            {
              if (n < 0) {
                return 0
              }
              return n

              verify "clamp" {
                (5) == 5
              }
            }

            pure F(n: Integer): Integer
            {
              return Clamp(n)

              verify "f" {
                (5) == F(-1) + 5
              }
            }
            """);

        var errors = Errors(run);
        Assert.Equal(3, errors.Length);
        AssertIntWitnessOutcome(
            errors[0],
            "TRULIC3005 23:14 Pick: then branch of `if (n < 0)` (line 23) is reached by no verify row. ",
            "n",
            v => v < 0);
        AssertIntWitnessOutcome(
            errors[1],
            "TRULIC3005 35:14 Count: then branch of `if (n < 0)` (line 35) is reached by no verify row. ",
            "n",
            v => v < 0);
        AssertIntWitnessOutcome(
            errors[2],
            "TRULIC3005 47:14 Clamp: then branch of `if (n < 0)` (line 47) is reached by no verify row. ",
            "n",
            v => v < 0);
    }

    /// <summary>
    /// A function that shares its name with a union leaves the credit of the
    /// union's transition rows (review B8): `Lock(Closed, 2)` runs the guard
    /// `Deep(2)`, which runs `Ok(2)` and takes Ok's then branch. The rule
    /// asked by name whether a row's subject is a function, found the
    /// function `Door`, looked for a call of it, and credited nothing, so Ok
    /// owed `n &gt; 1`.
    /// </summary>
    [Fact]
    public void AFunctionNamedAsAUnion_LeavesItsTransitionRowsCredit()
    {
        var run = Run("""
            module Test.Named

            pure Ok(n: Integer): Boolean
            {
              if (n > 1) {
                return true
              }
              return false

              verify "ok" {
                (0) == false
              }
            }

            pure Deep(n: Integer): Boolean
            {
              return Ok(n)

              verify "deep" {
                (0) == false
              }
            }

            pure Door(n: Integer): Boolean
            {
              return n > 0

              verify "door" {
                (1) == true
              }
            }

            union Door {
              Closed
              Locked

              transitions {
                Lock(turns: Integer) {
                  Closed => Locked when Deep(turns)
                  Closed => unchanged
                }

                verify "locking" {
                  Lock(Closed, 0) == Door.Closed
                  Lock(Closed, 2) == Door.Locked
                }
              }
            }
            """);

        Assert.Empty(Errors(run));
        Assert.Equal(
            [
                "5:3:If#0 ByExample",
                "5:3:If#1 ByExample",
            ],
            Outcomes(run, "Test.Named.Ok"));
    }

    /// <summary>
    /// A call with no steps on the expected side runs no line of the row's
    /// (review N19): `Twice(1)` begins where `Inc(1)`'s span of the path
    /// ends, and the rule read such a call as inside the subject, so Twice's
    /// line counted Inc's row as well as its own.
    /// </summary>
    [Fact]
    public void AStepLessCallOnTheExpectedSide_RunsNoLineOfTheRow()
    {
        var run = Run("""
            module Test.Stepless

            pure Twice(n: Integer): Integer
            {
              return n * 2

              verify "twice" {
                (1) == 2
              }
            }

            pure Inc(n: Integer): Integer
            {
              if (n > 0) {
                return n + 1
              }
              return n

              verify "inc" {
                (1) == Twice(1)
                (-1) == -1
              }
            }
            """);

        var twice = TrulicCoverage.Compute(run).Single(f => f.Target == "Test.Stepless.Twice");
        Assert.Equal([(5, 1)], twice.Lines.Select(l => (l.Line, l.Hits)));
        Assert.Equal(1, twice.RowsThatRanBody);
    }

    /// <summary>
    /// A guard of any number of leaves is read whole (review r4438976649):
    /// the false side of each of the last arm's thirteen `&amp;&amp;` leaves leaves
    /// the match, so each is dead, and the two rows that take the arms owe
    /// nothing more. The sides were enumerated over every assignment, and a
    /// guard past twelve leaves kept all of them as outcomes.
    /// </summary>
    [Fact]
    public void ALastGuardOfThirteenLeaves_HasEachFalseSideDead()
    {
        var run = Run("""
            module Test.Wide

            pure Sign(n: Integer): Integer
            {
              return match n {
                _ when n < 0 => 0
                _ when n >= 0 && n >= -1 && n >= -2 && n >= -3 && n >= -4 && n >= -5 && n >= -6 && n >= -7 && n >= -8 && n >= -9 && n >= -10 && n >= -11 && n >= -12 => 1
              }

              verify "rows" {
                (-1) == 0
                (5) == 1
              }
            }
            """);

        Assert.Empty(Errors(run));
        Assert.Equal(
            [
                "5:10:Match#0 ByExample",
                "5:10:Match#1 ByExample",
                "6:12:Guard#0 ByExample",
                "6:12:Guard#1 ByExample",
                .. Enumerable.Range(0, 26).Select(k => $"7:12:Guard#{k} {(k % 2 == 0 ? "Dead" : "ByExample")}"),
            ],
            Outcomes(run, "Test.Wide.Sign"));
    }

    /// <summary>
    /// A side of the last arm's guard that can still lead into the arm is
    /// owed: with `a || b`, `a` false goes on to `b`, which can take the arm.
    /// Only `b` false leaves the match.
    /// </summary>
    [Fact]
    public void ASideThatCanStillLeadIntoTheArm_IsOwed()
    {
        var run = Run("""
            module Test.StillOwed

            pure Pick(n: Integer, a: Boolean, b: Boolean): Integer
            {
              return match n {
                _ when n > 0 => 1
                _ when a || b => 2
              }

              verify "rows" {
                (1, true, true) == 1
                (-1, true, true) == 2
              }
            }
            """);

        Assert.Equal(
            [
                "TRULIC3005 7:12 Pick: the false side of guard `a` (line 7) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 7:17 Pick: the true side of guard `b` (line 7) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3027 5:10 match in `Pick` is not exhaustive: no arm matches n = 0, a = false, b = false",
            ],
            Errors(run));
        // The compound guard is one site: `a` false and true, then `b` false
        // (which leaves the match, so dead) and true.
        Assert.Equal(
            [
                "5:10:Match#0 ByExample",
                "5:10:Match#1 ByExample",
                "6:12:Guard#0 ByExample",
                "6:12:Guard#1 ByExample",
                "7:12:Guard#0 None",
                "7:12:Guard#1 ByExample",
                "7:12:Guard#2 Dead",
                "7:12:Guard#3 None",
            ],
            Outcomes(run, "Test.StillOwed.Pick"));
    }

    /// <summary>
    /// A guarded arm followed only by arms of other variants falls off too:
    /// no later arm can match what its pattern matched.
    /// </summary>
    [Fact]
    public void AGuardedVariantArm_FollowedByOtherVariantsOnly_FallsOffTheMatch()
    {
        var run = Run("""
            module Test.Variants

            union Reading {
              Sensor(Value: Integer)
              Missing
            }

            pure Score(r: Reading): Integer
            {
              return match r {
                Sensor(v) when v > 0 => 1
                Sensor(v) when v <= 0 => 0
                Missing => -1
              }

              verify "rows" {
                (Reading.Sensor { Value: 1 }) == 1
                (Reading.Sensor { Value: 0 }) == 0
                (Reading.Missing) == -1
              }
            }
            """);

        Assert.Empty(Errors(run));
        Assert.Equal(
            [
                "10:10:Match#0 ByExample",
                "10:10:Match#1 ByExample",
                "10:10:Match#2 ByExample",
                "11:20:Guard#0 ByExample",
                "11:20:Guard#1 ByExample",
                "12:20:Guard#0 Dead",
                "12:20:Guard#1 ByExample",
            ],
            Outcomes(run, "Test.Variants.Score"));
    }

    private static void AssertIntWitnessOutcome(string actual, string prefix, string paramName, Func<long, bool> predicate)
    {
        var escapedPrefix = System.Text.RegularExpressions.Regex.Escape(prefix);
        var escapedParam = System.Text.RegularExpressions.Regex.Escape(paramName);
        var match = System.Text.RegularExpressions.Regex.Match(
            actual,
            $@"^{escapedPrefix}The inputs \({escapedParam} = (-?\d+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected value is yours to state$");
        Assert.True(match.Success, $"Unexpected diagnostic:\n{actual}");
        var value = long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(predicate(value), $"Witness {paramName} = {value} did not satisfy expected domain in:\n{actual}");
    }
}
