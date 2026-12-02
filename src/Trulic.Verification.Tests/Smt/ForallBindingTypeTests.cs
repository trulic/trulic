using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>A written <c>forall</c> binding type shadows a same-named parameter (#1309).</summary>
public class ForallBindingTypeTests : IDisposable
{
    [Fact]
    public void Review_MultiClauseAliasPreservesOrder()
    {
        var run = Run("""
            module Test.MultiClauseAlias
            error E { Bad }
            type Guarded: Integer
              check value + 1 > 0 rejects E.Bad
              check value < 9223372036854775807 rejects E.Bad
            pure Echo(q: Guarded): Integer
              verify "concrete" { (1) == 1 }
              verify "claim" forall (q: Integer) { (q) == q }
            { return q; }
            """);
        var result = Single(run, "claim");
        Assert.True(result.State == VerificationState.Failed, $"{result.State}: {result.Message}");
    }

    [Fact]
    public void Review_NestedRecordOverflow()
    {
        var run = Run("""
            module Test.NestedRecordOverflow
            error E { Bad }
            shape Bag {
              Count: Integer
              check Count + 1 > 0 rejects E.Bad
            }
            shape Box { Inner: Bag }
            pure One(b: Box): Integer
              verify "concrete" { (Box { Inner: Bag { Count: 0 } }) == 1 }
              verify "claim" forall (q: Integer) { (Box { Inner: Bag { Count: q } }) == 1 }
            { return 1; }
            """);
        var result = Single(run, "claim");
        Assert.True(result.State == VerificationState.Failed, $"{result.State}: {result.Message}");
    }

    [Fact]
    public void Review_EquivalenceBoundedIncrement()
    {
        const string source = """
            module Test.BoundedEquivalence
            error E { Bad }
            type Bounded: Integer
              check value >= 0 rejects E.Bad
              check value <= 100 rejects E.Bad
            pure Increment(n: Bounded): Integer
              verify "concrete" { (Bounded(0)) == 1 }
            { if (n > 0) { return n + 1; } return n + 1; }
            """;
        var original = TrulicParser.Parse(source);
        var candidate = TrulicParser.Parse(source.Replace("n > 0", "n >= 0", StringComparison.Ordinal));
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([original]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([candidate]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var variant = new Trulic.Compiler.Analysis.Mutation.MutationVariant(
            candidate, "Test.BoundedEquivalence.Increment", Trulic.Compiler.Analysis.Mutation.MutationOp.RelationalSwap,
            new SourceLocation(7, 1), null, "n + 1", "1 + n", Trulic.Compiler.Analysis.Mutation.MutationSubjectKind.Function);
        var assessment = new Trulic.Verification.Mutation.SmtEquivalenceProver().Check(original, [original], variant, default);
        Assert.True(assessment.Verdict == Trulic.Verification.Mutation.EquivalenceVerdict.Proved, $"{assessment.Verdict}: {assessment.Cause}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Review2_NestedSmtDischarge(bool earlierGuard)
    {
        var guard = earlierGuard ? "check Count < 9223372036854775807 rejects E.Bad" : "";
        var source = $$"""
            module Test.NestedSmtGuard
            error E { Bad }
            shape Bag {
              Count: Integer
              {{guard}}
              check Count + 1 > 0 rejects E.Bad
            }
            shape Box { Inner: Bag }
            pure One(b: Box): Integer
              verify "concrete" { (Box { Inner: Bag { Count: 0 } }) == 1 }
              verify "claim" forall (q: Integer) { (Box { Inner: Bag { Count: q } }) == 1 }
            { return 1; }
            """;
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var result = ProofDischargeEngine.Discharge(fn.ForallBlocks.Single(), fn, module);
        if (earlierGuard)
            Assert.True(result.Outcome == ProofDischargeEngine.Outcome.Verified, $"{result.Outcome}: {result.Detail}");
        else
            ReachableDefect.IsFailedByZ3(result, DefectKind.ArithmeticOverflow);
    }

    [Fact]
    public void ConstructedRecordLanding_DoesNotAssumeItsCheckArithmeticIsInRange()
    {
        var run = Run("""
            module Test.RecordLandingOverflow
            error E { Bad }
            shape Bag {
              Count: Integer
              check Count + 1 > 0 rejects E.Bad
            }
            pure One(b: Bag): Integer
              verify "concrete" { (Bag { Count: 0 }) == 1 }
              verify "all bags" forall (q: Integer) { (Bag { Count: q }) == 1 }
            { return 1; }
            """);

        var result = Single(run, "all_bags");
        ReachableDefect.IsFailedByZ3(result, DefectKind.ArithmeticOverflow);
        Assert.Equal("arithmetic overflow is reachable — counter-example: q = 9223372036854775807", result.Message);
    }

    [Fact]
    public void NestedAliasLanding_EvaluatesChecksFromInnerToOuter()
    {
        var run = Run("""
            module Test.AliasLandingOrder
            error E { Bad }
            type Inner: Integer check value + 1 > 0 rejects E.Bad
            type Outer: Inner check value < 9223372036854775807 rejects E.Bad
            pure Echo(q: Outer): Integer
              verify "concrete" { (1) == 1 }
              verify "all outer" forall (q: Integer) { (q) == q }
            { return q; }
            """);

        var result = Single(run, "all_outer");
        ReachableDefect.IsFailedByZ3(result, DefectKind.ArithmeticOverflow);
        Assert.Equal("arithmetic overflow is reachable — counter-example: q = 9223372036854775807", result.Message);
    }

    [Fact]
    public void UnsupportedAliasLandingCheck_IsToleratedForDischarge()
    {
        var run = Run("""
            module Test.UnsupportedAliasLanding
            error E { Bad }
            type Odd: Integer check [value, 0][0] >= 0 rejects E.Bad
            pure One(q: Odd): Integer
              verify "concrete" { (1) == 1 }
              verify "all odd" forall (q: Integer) { (q) == 1 }
            { return 1; }
            """);

        Assert.Equal(VerificationState.Verified, Single(run, "all_odd").State);
    }

    [Fact]
    public void AWiderWrittenType_DoesNotKeepTheParametersAliasChecks()
    {
        var run = Run("""
            module Test.BindingWidens

            union PositiveError {
              NotPositive
            }

            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "boundary" {
                (0) rejects PositiveError.NotPositive
              }

            pure Pick(q: Positive, x: Integer): Integer
              verify "concrete" {
                (1, 5) == 5
              }
              verify "pick is positive" forall (q: Integer) {
                (1, q) > 0
              }
            {
              return x;
            }
            """);

        var result = Single(run, "pick_is_positive");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Contains("q = 0", result.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public void ANarrowerWrittenAlias_KeepsItsChecks()
    {
        var run = Run("""
            module Test.BindingNarrows

            union PositiveError {
              NotPositive
            }

            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "boundary" {
                (0) rejects PositiveError.NotPositive
              }

            pure Echo(q: Integer): Integer
              verify "concrete" {
                (1) == 1
              }
              verify "positive stays positive" forall (q: Positive) {
                (q) > 0
              }
            {
              return q;
            }
            """);

        Assert.Equal(VerificationState.Verified, Single(run, "positive_stays_positive").State);
    }

    [Fact]
    public void AWiderShadow_LandsOnTheParameterAliasBeforeTheCall()
    {
        var run = Run("""
            module Test.SlotLanding

            union PositiveError {
              NotPositive
            }

            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "boundary" {
                (0) rejects PositiveError.NotPositive
              }

            pure Echo(q: Positive): Integer
              verify "concrete" {
                (1) == 1
              }
              verify "positive slot" forall (q: Integer) {
                (q) > 0
              }
            {
              return q;
            }
            """);

        Assert.Equal(VerificationState.Verified, Single(run, "positive_slot").State);
    }

    [Fact]
    public void AWiderShadow_ExcludesTheRejectedBranchBeforeTheBody()
    {
        var run = Run("""
            module Test.SlotBranch

            union PositiveError {
              NotPositive
            }

            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "boundary" {
                (0) rejects PositiveError.NotPositive
              }

            pure Inv(q: Positive): Integer
              verify "concrete" {
                (1) == 1
              }
              verify "positive branch" forall (q: Integer) {
                (q) == 1
              }
            {
              if (q > 0) {
                return 1;
              }
              return 0;
            }
            """);

        Assert.Equal(VerificationState.Verified, Single(run, "positive_branch").State);
    }

    [Fact]
    public void AWiderTimelineShadow_LandsOnTheParameterAliasBeforeTheCall()
    {
        var run = Run("""
            module Test.TimelineSlotLanding

            union FutureError {
              TooEarly
            }

            type Future: Instant
              check value >= "2026-01-01T00:00:00Z" rejects FutureError.TooEarly
              verify "boundary" {
                ("2025-12-31T23:59:59Z") rejects FutureError.TooEarly
              }

            pure IsFuture(at: Future): Boolean
              verify "concrete" {
                ("2026-01-01T00:00:00Z") == true
              }
              verify "future slot" forall (at: Instant) {
                (at) == true
              }
            {
              return at >= "2026-01-01T00:00:00Z";
            }
            """);

        Assert.Equal(VerificationState.Verified, Single(run, "future_slot").State);
    }

    [Fact]
    public void EachRowUsesOnlyItsOwnParameterLandingChecks()
    {
        var run = Run("""
            module Test.RowLandingScope

            error E { NotPositive }

            type Positive: Integer
              check value > 0 rejects E.NotPositive
              verify "boundary" {
                (0) rejects E.NotPositive
                (1) == 1
              }

            pure Echo(q: Positive): Integer
              verify "concrete" {
                (1) == 1
              }
              verify "rows stay local" forall (q: Integer) {
                (q) > 0
                (q + 1) > 1
              }
            {
              return q;
            }
            """);

        var result = Single(run, "rows_stay_local");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal("assertion row 2 (line 18) is falsifiable — counter-example: q = 0", result.Message);
    }

    [Fact]
    public void RejectsRow_ExcludesAnInputRejectedByTheParameterLanding()
    {
        var module = TrulicParser.Parse("""
            module Test.RejectsRowLanding

            error E { NotPositive }

            type Positive: Integer
              check value > 0 rejects E.NotPositive
              verify "boundary" {
                (0) rejects E.NotPositive
                (1) == 1
              }

            pure Echo(q: Positive): Integer
              rejects E
              verify "concrete" {
                (1) == 1
                (0) rejects E.NotPositive
              }
              verify "rejected landing stays outside" forall (q: Integer) where q == 0 {
                (q) == q
              }
            {
              return q;
            }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code);
        Assert.Equal([DiagnosticCodes.DeadContractMember], errors);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var claim = fn.ForallBlocks.Single();
        var rejected = fn.VerifyBlocks.Single().Assertions
            .Single(assertion => assertion.Expected.RejectsValue is not null);
        var proof = claim with
        {
            Assertions = [claim.Assertions.Single() with { Expected = rejected.Expected }],
        };

        Assert.Equal(
            ProofDischargeEngine.Outcome.Verified,
            ProofDischargeEngine.Discharge(proof, fn, module).Outcome);
    }

    [Fact]
    public void AWrittenIntegerBinding_UsesTheIntegerSort()
    {
        var run = Run("""
            module Test.BindingSort

            pure Echo(x: Decimal): Decimal
              verify "concrete" {
                (1.0) == 1.0
              }
              verify "positive integer" forall (x: Integer) where x > 0 {
                (x) >= 1.0
              }
            {
              return x;
            }
            """);

        Assert.Equal(VerificationState.Verified, Single(run, "positive_integer").State);
    }

    [Fact]
    public void OutcomeWitnesses_UseTheWrittenBindingSort()
    {
        var module = TrulicParser.Parse("""
            module Test.OutcomeBindingSort

            pure Echo(x: Decimal): Decimal
              verify "concrete" {
                (1.0) == 1.0
              }
              verify "positive integer" forall (x: Integer) where x > 0 {
                (x) >= 1.0
              }
            {
              return x;
            }
            """);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        using var encoder = new SmtEncoder(fn, module, ModuleAnalysis.Build(module, [module]));

        var encoding = Assert.IsType<SmtEncoder.OutcomeEncoding>(encoder.EncodeOutcomes(fn.ForallBlocks.Single()));
        var input = Assert.Single(encoding.Inputs, item => item.Name == "x");

        Assert.Equal(Z3_sort_kind.Z3_INT_SORT, input.Constant.Sort.SortKind);
    }

    [Fact]
    public void ABindingThatNamesATimelineType_DoesNotBoundAnIntegerParameter()
    {
        var (floor, _) = SmtTypeMapping.TemporalDomain("Instant")!.Value;
        var source = $$"""
            module Test.BindingTimeline

            pure Echo(n: Integer): Integer
              verify "echo" {
                (5) == 5
              }
              verify "every integer is at least the instant floor" forall (n: Instant) {
                (n) >= {{floor}}
              }
            {
              return n;
            }
            """;

        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            DischargeBelowAnalysis(
                source, "every integer is at least the instant floor",
                DiagnosticCodes.ScalarSlotTypeMismatch).Outcome);
    }

    [Fact]
    public void ABindingThatNamesInteger_DoesNotWidenAnInstantObligation()
    {
        var (_, ceiling) = SmtTypeMapping.TemporalDomain("Instant")!.Value;
        var source = $$"""
            module Test.BindingInstant

            pure Shift(at: Instant, a: Instant, b: Instant): Instant
              verify "a zero window leaves the instant alone" {
                ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
              }
              verify "a forward window never moves the instant back" forall (at: Integer, a: Instant, b: Instant) where ((a <= b) && ((at >= 0) && (at <= {{ceiling}}))) {
                (at, a, b) >= at
              }
            {
              return at + (b - a);
            }
            """;

        Assert.Equal(
            ProofDischargeEngine.Outcome.Refused,
            DischargeBelowAnalysis(
                source, "a forward window never moves the instant back",
                DiagnosticCodes.ScalarSlotTypeMismatch).Outcome);
    }

    /// <summary>
    /// The silence half. A binding that AGREES with its parameter is the
    /// ordinary spelling, and it must keep discharging. Without this row a fix
    /// that ignored every written binding type would look correct.
    /// </summary>
    [Fact]
    public void ABindingThatAgreesWithItsParameter_StillDischarges()
    {
        var run = Run("""
            module Test.BindingAgrees

            pure Span(a: Date, b: Date): Integer
              verify "one day apart" {
                ("2026-01-01", "2026-01-02") == 1
              }
              verify "an ordered pair never counts backwards" forall (a: Date, b: Date) where a <= b {
                (a, b) >= 0
              }
            {
              return a.daysUntil(b);
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "an_ordered_pair_never_counts_backwards").State);
    }

    private readonly List<string> _dirs = new();

    private VerifyRun Run(string source)
    {
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        var dir = Path.Combine(Path.GetTempPath(), "trulic-binding-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "module.trulic"), source);
        return VerifyRunner.Run(dir);
    }

    private static ProofDischargeEngine.Result DischargeBelowAnalysis(
        string source, string proofFragment, string analysisCode)
    {
        var module = TrulicParser.Parse(source);
        Assert.Contains(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == analysisCode);
        var fn = module.Declarations.OfType<FunctionDecl>()
            .Single(f => f.ForallBlocks.Count > 0);
        var proof = fn.ForallBlocks.Single(
            p => p.Name.Contains(proofFragment, StringComparison.Ordinal));

        return ProofDischargeEngine.Discharge(proof, fn, module);
    }

    private static VerificationResult Single(VerifyRun run, string entryFragment)
    {
        var matches = run.Results
            .Where(r => r.EntryName.Contains(entryFragment, StringComparison.Ordinal))
            .ToList();
        Assert.True(matches.Count == 1,
            $"expected one result whose name carries '{entryFragment}':\n"
            + string.Join("\n", run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})")));
        return matches[0];
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        GC.SuppressFinalize(this);
    }
}
