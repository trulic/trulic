using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class DecisionParityTests
{
    private static SourceModule Rates(bool table, string first, string second, string guard = "")
    {
        var decision = table ? $"match (kg, kg) {{ ({first}, _) => 5, ({second}, _) => 12 }}"
            : $"match kg {{ {first} => 5, {second} => 12 }}";
        return SourceModule.Parse($$"""
            module Audit.Bands
            pure Fee(kg: Integer): Integer
            {
              {{guard}}
              return {{decision}}

              verify "rates" { (19) == 5
                (21) == 12 }
            }

            const Threshold: Integer = 20
            """);
    }

    private static ModuleVcGenerator.Output Check(SourceModule source)
    {
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([source.Module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return ModuleVcGenerator.Run([source.Module], ["rates.trulic"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GapNamesTheMissingInput(bool table)
    {
        var run = Check(Rates(table, "< 20", "> 20"));
        var gap = Assert.Single(run.Results, r => r.State == VerificationState.Failed);
        Assert.Equal("20", gap.Witness!.Fields!["kg"].PrimitiveValue);
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal(("TRULIC3027", DiagnosticSeverity.Error, 5, 10),
            (error.Code, error.Severity, error.Location.Line, error.Location.Column));
        Assert.Contains("kg = 20", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EarlierReturnExcludesTheGap(bool table)
    {
        var run = Check(Rates(table, "< 20", "> 20", "if (kg == 20) { return 7 }"));
        Assert.Empty(run.Diagnostics);
        Assert.Equal(3, run.Results.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyTheFirstArmCanTakeTheOverlap(bool table)
    {
        var run = Check(Rates(table, "<= 20", ">= 20"));
        Assert.Empty(run.Diagnostics);
        var arms = run.Results.Where(r => r.Claim == ModuleVcClaim.DecisionTableReachability).ToList();
        Assert.Equal(2, arms.Count);
        Assert.All(arms, row => Assert.Equal(VerificationState.Verified, row.State));
        Assert.True(int.Parse(arms[1].Witness!.Fields!["kg"].PrimitiveValue!) > 20);
    }

    [Theory]
    [InlineData(true, "<", "<=")]
    [InlineData(false, "<", "<=")]
    [InlineData(true, "<=", "<")]
    [InlineData(false, "<=", "<")]
    public void BothBoundaryEditsReachTheWrittenSource(bool table, string first, string edit)
    {
        var source = Rates(table, first + " 20", ">= 20");
        var variants = MutationVariantGenerator.Generate(source.Module, [source.Module], source)
            .Where(variant => variant.Op == MutationOp.RelationalSwap).ToList();
        Assert.Equal(new[] { (first, edit), (">=", ">") },
            variants.Select(v => (v.Original, v.Replacement)));
        Assert.All(variants, v => Assert.Equal(source.Text.Replace(v.Original + " 20", v.Replacement + " 20"), v.Edit!.Text));
    }

    [Theory]
    [InlineData(true, "-1")]
    [InlineData(false, "-1")]
    [InlineData(true, "(-1)")]
    [InlineData(false, "(-1)")]
    public void ASignedBoundaryHasTheSameGapAndEdits(bool table, string operand)
    {
        var source = Rates(table, "< " + operand, "> -1");
        var gap = Assert.Single(Check(source).Results, r => r.State == VerificationState.Failed);
        Assert.Equal("-1", gap.Witness!.Fields!["kg"].PrimitiveValue);
        var variants = MutationVariantGenerator.Generate(source.Module, [source.Module], source);
        Assert.Equal(new[] { ("<", "<="), (">", ">=") }, variants.Select(v => (v.Original, v.Replacement)));
        Assert.Equal(source.Text.Replace("< " + operand, "<= " + operand), variants[0].Edit!.Text);
    }

    [Theory]
    [InlineData(true, "20")]
    [InlineData(false, "20")]
    [InlineData(true, "Threshold")]
    [InlineData(false, "Threshold")]
    public void ANamedThresholdHasTheSameGapAndEdits(bool table, string operand)
    {
        var source = Rates(table, "< " + operand, "> " + operand);
        var run = Check(source);
        var gap = Assert.Single(run.Results, r => r.State == VerificationState.Failed);
        Assert.Equal("20", gap.Witness!.Fields!["kg"].PrimitiveValue);
        Assert.Equal("TRULIC3027", Assert.Single(run.Diagnostics).Code);
        var variants = MutationVariantGenerator.Generate(source.Module, [source.Module], source);
        Assert.Equal(new[] { ("<", "<="), (">", ">=") }, variants.Select(v => (v.Original, v.Replacement)));
        Assert.Equal(source.Text.Replace("< " + operand, "<= " + operand), variants[0].Edit!.Text);
    }

    [Fact]
    public void ARejectingRowIsCoveredAndReached()
    {
        var run = Check(SourceModule.Parse("""
            module Audit.Bands
            error E {
              Heavy
            }
            pure Fee(kg: Integer, zip: String): Integer
              rejects E
            {
              return match (kg, zip) {
                (> 100, _) => reject E.Heavy
                (_, "1") => 5
                (_, _) => 12
              }

              verify "rates" {
                (101, "1") rejects E.Heavy
                (1, "1") == 5
                (1, "2") == 12
              }
            }
            """));
        Assert.Empty(run.Diagnostics);
        var reach = run.Results.Where(r => r.Claim == ModuleVcClaim.DecisionTableReachability).ToList();
        Assert.Equal(3, reach.Count);
        // A passing verify row witnesses the rejection; this run has no rows, as for a reject under a `match` arm.
        Assert.All(run.Results.Where(r => r.Claim != ModuleVcClaim.RejectionCompleteness),
            row => Assert.Equal(VerificationState.Verified, row.State));
        Assert.True(int.Parse(reach[0].Witness!.Fields!["kg"].PrimitiveValue!) > 100);
    }

    [Theory]
    [InlineData("match s { String { Length: < 2 } => 5, _ => 12 }")]
    [InlineData("match (s, s) { (String { Length: < 2 }, _) => 5, (_, _) => 12 }")]
    public void NestedBoundariesUseTheComparisonSite(string decision)
    {
        var source = SourceModule.Parse($$"""
            module Audit.Text
            pure Fee(s: String): Integer
            {
              return {{decision}}

              verify "rates" { ("a") == 5
                ("ab") == 12 }
            }
            """);
        Check(source);
        var variant = Assert.Single(MutationVariantGenerator.Generate(source.Module, [source.Module], source));
        Assert.Equal(source.Text.Replace("< 2", "<= 2"), variant.Edit!.Text);
    }

    [Theory]
    [InlineData(true, "kg != 20 &&", "false")]
    [InlineData(false, "kg != 20 &&", "false")]
    [InlineData(true, "kg == 20 ||", "true")]
    [InlineData(false, "kg == 20 ||", "true")]
    public void ShortCircuitExcludesTheGap(bool table, string guard, string atBoundary)
    {
        var decision = table ? "match (kg, kg) { (< 20, _) => true, (> 20, _) => false }"
            : "match kg { < 20 => true, > 20 => false }";
        var run = Check(SourceModule.Parse($$"""
            module Audit.Bands
            pure Ok(kg: Integer): Boolean
            {
              return {{guard}} {{decision}}

              verify "rates" {
                (19) == true
                (20) == {{atBoundary}}
                (21) == false
              }
            }
            """));
        Assert.Empty(run.Diagnostics);
        Assert.Equal(3, run.Results.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    [Theory]
    [InlineData("match k { < 20 => 5, > 20 => 12 }")]
    [InlineData("match (k, k) { (< 20, _) => 5, (> 20, _) => 12 }")]
    public void AFilteredElementIsNotAWitness(string decision)
    {
        var run = Check(SourceModule.Parse($$"""
            module Audit.Bands
            pure Fees(ks: List<Integer>): List<Integer>
            {
              return ks.filter(k => k != 20).map(k => {{decision}})

              verify "rates" { ([19, 21, 20]) == [5, 12] }
            }
            """));
        Assert.Equal(3, run.Results.Count);
        Assert.All(run.Results, row =>
        {
            Assert.Equal(VerificationState.Refused, row.State);
            Assert.Null(row.Witness);
        });
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal("TRULIC3027", error.Code);
        Assert.Contains("Cannot establish decision coverage", error.Message);
    }

    [Fact]
    public void RepeatedInputHasOneLengthInEveryRow()
    {
        var run = Check(SourceModule.Parse("""
            module Audit.Text
            pure Fee(s: String): Integer
            {
              return match (s, s) {
                (String { Length: < 2 }, _) => 5
                (_, String { Length: >= 2 }) => 12
              }

              verify "rates" { ("a") == 5
                ("ab") == 12 }
            }
            """));
        Assert.Empty(run.Diagnostics);
        Assert.Equal(3, run.Results.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        var arms = run.Results.Where(r => r.Claim == ModuleVcClaim.DecisionTableReachability).ToList();
        Assert.Equal(2, arms.Count);
        for (var i = 0; i < arms.Count; i++)
        {
            var fields = arms[i].Witness!.Fields!;
            var text = fields["s"].PrimitiveValue!;
            Assert.Equal(text, fields["s#2"].PrimitiveValue);
            Assert.Equal(i == 0, System.Text.Json.JsonSerializer.Deserialize<string>(text)!.Length < 2);
        }
    }

    [Theory]
    [InlineData("Paid", true)]
    [InlineData("Paid(_)", true)]
    [InlineData("Paid(2)", false)]
    public void CompleteCasesNeedNoWildcardEvenWhenAPayloadCannotBeEncoded(string paid, bool total)
    {
        var run = Check(SourceModule.Parse($$"""
            module Audit.Pay
            union Status { Draft, Paid(Amount: Integer) }
            pure Ready(s: Status): Boolean
            {
              return match (s, s) { (Draft, _) => false, ({{paid}}, _) => true }

              verify "two" {
                (Status.Draft) == false
                (Status.Paid(2)) == true
              }
            }
            """));
        var result = Assert.Single(run.Results);
        Assert.Equal(ModuleVcClaim.DecisionTableCoverage, result.Claim);
        Assert.Null(result.Witness);
        if (total)
        {
            Assert.Equal(VerificationState.Verified, result.State);
            Assert.Empty(run.Diagnostics);
        }
        else
        {
            Assert.Equal(VerificationState.Refused, result.State);
            Assert.Equal("TRULIC3027", Assert.Single(run.Diagnostics).Code);
        }
    }

    [Theory]
    [InlineData("union")]
    [InlineData("enum")]
    public void MissingCaseHasAConcreteWitness(string kind)
    {
        var run = Check(SourceModule.Parse($$"""
            module Audit.Pay
            {{kind}} Status { Draft, Paid, Sent }
            pure Ready(s: Status, rush: Boolean): Boolean
            {
              return match (s, rush) { (Draft, _) => false, (Paid, _) => true }

              verify "two" { (Status.Draft, true) == false
                (Status.Paid, false) == true }
            }
            """));
        var gap = Assert.Single(run.Results, r => r.State == VerificationState.Failed);
        Assert.Equal("Status.Sent", gap.Witness!.Fields!["s"].PrimitiveValue);
        Assert.True(bool.TryParse(gap.Witness.Fields["rush"].PrimitiveValue, out _));
        Assert.Contains("Status.Sent", Assert.Single(run.Diagnostics).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnknownCoverageRequiresFallbackAndHasNoWitness(bool table)
    {
        ModuleVcGenerator.Output Decide(bool fallback)
        {
            var decision = table
                ? "match (s, s) { (\"abc\", _) => 1" + (fallback ? ", (_, _) => 2" : "") + " }"
                : "match s { \"abc\" => 1" + (fallback ? ", _ => 2" : "") + " }";
            return Check(SourceModule.Parse($$"""
                module Audit.Text
                type Code: String
                  check value.startsWith("a") rejects Bad("prefix")
                  verify "prefix" {
                    ("abc") == "abc"
                    ("z") rejects Bad
                  }
                pure Fee(s: Code): Integer
                {
                  return {{decision}}

                  verify "example" { ("abc") == 1 }
                }
                """));
        }

        var open = Decide(false);
        var unknown = Assert.Single(open.Results, r => r.Claim == ModuleVcClaim.DecisionTableCoverage);
        Assert.Equal(VerificationState.Refused, unknown.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, unknown.Reason);
        Assert.Null(unknown.Witness);
        var error = Assert.Single(open.Diagnostics);
        Assert.Equal(("TRULIC3027", DiagnosticSeverity.Error, 10, 10),
            (error.Code, error.Severity, error.Location.Line, error.Location.Column));
        Assert.Contains("Cannot establish decision coverage", error.Message);
        Assert.Contains("wildcard", error.Help);
        var total = Decide(true);
        Assert.Empty(total.Diagnostics);
        Assert.DoesNotContain(total.Results, r => r.Claim == ModuleVcClaim.DecisionTableCoverage
            && r.State != VerificationState.Verified);
    }

    [Fact]
    public void TwoUnlistedEnumsWithTheSameName_KeepSeparateDomains()
    {
        var orders = TrulicParser.Parse("""
            module Hf.Orders
            enum Status { Open, Pending, Closed }
            type Stat: Status
            """);
        var jobs = TrulicParser.Parse("""
            module Hf.Jobs
            enum Status { Active, Idle }
            type Phase: Status
            """);
        var app = TrulicParser.Parse("""
            module Hf.App
            import Hf.Orders { Stat }
            import Hf.Jobs { Phase }
            pure Score(s: Stat, p: Phase): Integer
            {
              return match (s, p) { (Stat.Open, _) => 1, (Stat.Closed, _) => 3, (_, Phase.Active) => 4 }

              verify "scores" {
                (Stat.Open, Phase.Idle) == 1
                (Stat.Closed, Phase.Idle) == 3
                (Stat.Pending, Phase.Active) == 4
              }
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([orders, jobs, app]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var run = ModuleVcGenerator.Run([orders, jobs, app], ["orders.trulic", "jobs.trulic", "app.trulic"]);
        var gap = Assert.Single(run.Results, r => r.Claim == ModuleVcClaim.DecisionTableCoverage);
        Assert.Equal(VerificationState.Failed, gap.State);
        Assert.Equal("Stat.Pending", gap.Witness!.Fields!["s"].PrimitiveValue);
        Assert.Equal("Phase.Idle", gap.Witness.Fields["p"].PrimitiveValue);
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal(("TRULIC3027", 6, 10), (diagnostic.Code, diagnostic.Location.Line, diagnostic.Location.Column));
    }

    [Theory]
    [InlineData("match s { L.Stat.Open => 1, L.Stat.Closed => 3, L.Stat.Pending => 4 }", true)]
    [InlineData("match (s, s) { (L.Stat.Open, _) => 1, (L.Stat.Closed, _) => 3, (L.Stat.Pending, _) => 4 }", true)]
    [InlineData("match s { Open => 1, Closed => 3, _ => 4 }", true)]
    [InlineData("match (s, s) { (Open, _) => 1, (Closed, _) => 3, (_, _) => 4 }", true)]
    [InlineData("match (s, s) { (Open, _) => 1, (Closed, _) => 3 }", false)]
    [InlineData("match (s, s) { (L.Stat.Open, _) => 1, (L.Stat.Closed, _) => 3 }", false)]
    public void ALocalEnumCannotCloseAnImportedAlias(string decision, bool complete)
    {
        var lib = TrulicParser.Parse("""
            module Hf.Lib
            enum Status { Open, Pending, Closed }
            type Stat: Status
            """);
        var app = TrulicParser.Parse($$"""
            module Hf.App
            import Hf.Lib as L { Stat }
            enum Status { Open, Closed }
            pure Score(s: Stat): Integer
            {
              return {{decision}}

              verify "scores" {
                (L.Stat.Open) == 1
                (L.Stat.Closed) == 3
                {{(complete ? "(L.Stat.Pending) == 4" : "")}}
              }
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([lib, app]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var run = ModuleVcGenerator.Run([lib, app], ["lib.trulic", "app.trulic"]);
        var reach = run.Results.Where(r => r.Claim == ModuleVcClaim.DecisionTableReachability).ToList();
        Assert.Equal(complete ? 3 : 2, reach.Count);
        Assert.All(reach, r =>
        {
            Assert.Equal(VerificationState.Refused, r.State);
            Assert.Equal("refused by decision-table encoder: `Stat` is `Hf.Lib`'s `Status`, and `Status` here names `Hf.App`'s", r.Message);
            Assert.Null(r.Witness);
        });
        if (complete)
        {
            Assert.Empty(run.Diagnostics);
            if (decision.StartsWith("match (", StringComparison.Ordinal))
                Assert.Equal(VerificationState.Verified, Assert.Single(run.Results, r => r.Claim == ModuleVcClaim.DecisionTableCoverage).State);
        }
        else
        {
            var gap = Assert.Single(run.Diagnostics);
            Assert.Equal(("TRULIC3027", 6, 10), (gap.Code, gap.Location.Line, gap.Location.Column));
            var coverage = Assert.Single(run.Results, r => r.Claim == ModuleVcClaim.DecisionTableCoverage);
            Assert.Equal(VerificationState.Refused, coverage.State);
            Assert.Null(coverage.Witness);
        }
    }

    [Theory]
    [InlineData("kg")]
    [InlineData("weight")]
    public void ARepeatedInputCanShadowTheFallback(string column)
    {
        var run = Check(SourceModule.Parse($$"""
            module Audit.Bands
            pure Fee(kg: Integer): Integer
            {
              if (kg < 0) { return 0 }
              let weight = kg
              return match (kg, {{column}}) {
                (< 20, _) => 5
                (_, >= 20) => 12
                (_, _) => 0
              }

              verify "rates" { (19) == 5
                (21) == 12 }
            }
            """));
        AssertShadowedFallback(run);
    }

    [Fact]
    public void APayloadCheckCanExcludeTheNecessaryFallback()
    {
        var run = Check(SourceModule.Parse("""
            module Audit.Bands
            error E { Negative }
            type Count: Integer
              check value >= 0 rejects E.Negative
              verify "counts" {
                (0) == 0
                (-1) rejects E.Negative
              }
            union Holder {
              Holds(Slot: Count)
              Nothing
            }
            pure Fee(h: Holder): Integer
            {
              return match h {
                Holds(w) => match (w, w) {
                  (>= 0, _) => 1
                  (_, _) => 0
                }
                _ => 0
              }

              verify "rates" {
                (Holder.Holds(0)) == 1
                (Nothing) == 0
              }
            }
            """));
        var reach = run.Results.Where(r => r.Claim == ModuleVcClaim.DecisionTableReachability);
        Assert.Equal(new[] { (VerificationState.Verified, true), (VerificationState.Verified, false) },
            reach.Select(r => (r.State, r.Witness is not null)));
    }

    [Fact]
    public void APatternBindingCanShadowTheFallback()
    {
        var run = Check(SourceModule.Parse("""
            module Audit.Bands
            union Holder {
              Holds(Slot: Integer)
              Nothing
            }
            pure Fee(h: Holder): Integer
            {
              let v = match h {
                Holds(x) => x
                _ => 0
              }
              return match h {
                Holds(w) => match (w, v) {
                  (< 20, _) => 5
                  (_, >= 20) => 12
                  (_, _) => 0
                }
                _ => 0
              }

              verify "rates" {
                (Holder.Holds(19)) == 5
                (Holder.Holds(21)) == 12
                (Holder.Holds(20)) == 12
                (Nothing) == 0
              }
            }
            """));
        AssertShadowedFallback(run);
    }

    private static void AssertShadowedFallback(ModuleVcGenerator.Output run)
    {
        var reach = run.Results.Where(r => r.Claim == ModuleVcClaim.DecisionTableReachability).ToList();
        Assert.Equal(new[] { VerificationState.Verified, VerificationState.Verified, VerificationState.Failed },
            reach.Select(r => r.State));
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, reach[2].Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EarlierReturnMakesTheFirstArmUnreachable(bool table)
    {
        var run = Check(Rates(table, "< 20", ">= 20", "if (kg < 20) { return 7 }"));
        var reach = run.Results.Where(r => r.Claim == ModuleVcClaim.DecisionTableReachability).ToList();
        Assert.Equal(new[] { VerificationState.Failed, VerificationState.Verified }, reach.Select(r => r.State));
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, reach[0].Reason);
        Assert.Null(reach[0].Witness);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BooleanGapSurvivesTheAnalysisWarning(bool table)
    {
        var decision = table ? "match (b, b) { (true, _) => 1 }" : "match b { true => 1 }";
        var run = Check(SourceModule.Parse($$"""
            module Audit.Flags
            pure Fee(b: Boolean): Integer
            {
              return {{decision}}

              verify "true" { (true) == 1 }
            }
            """));
        var gap = Assert.Single(run.Results, r => r.State == VerificationState.Failed);
        Assert.Equal("false", gap.Witness!.Fields!["b"].PrimitiveValue);
        Assert.Equal("TRULIC3027", Assert.Single(run.Diagnostics).Code);
    }
}
