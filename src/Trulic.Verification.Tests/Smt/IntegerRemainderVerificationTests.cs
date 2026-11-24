using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Verification semantics for Integer `.mod(d)` and `.rem(d)` (#1484):
/// constant nonzero divisors discharge in Z3 LIA with DivisionByZero obligations
/// under CurrentPathGuard(), while variable divisors refuse cleanly to the
/// sampler (TRULIC3006) rather than risking NIA unknown.
/// </summary>
public sealed class IntegerRemainderVerificationTests
{
    private static ModuleDecl ParseModule(string source, bool requireClean = true)
    {
        var module = TrulicParser.Parse(source);
        if (requireClean)
        {
            var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();
            Assert.True(errors.Count == 0, string.Join("; ", errors));
        }
        return module;
    }

    private static ProofConjectureDispatcher.Output RunDispatch(string source, bool requireClean = true) =>
        ProofConjectureDispatcher.Run([ParseModule(source, requireClean)], ["integer-remainder-test.trulic"]);

    private static VerificationResult RunSingleForall(string source, bool requireClean = true) =>
        Assert.Single(RunDispatch(source, requireClean).Results);

    [Fact]
    public void VariableDivisorMod_RefusesZ3AndSamplesCleanly()
    {
        var result = RunSingleForall("""
            module Test.VarDivMod

            error MathError { Zero }

            pure Bucket(a: Integer, d: Integer): Integer
              rejects MathError
              check d != 0 rejects MathError.Zero
              verify "base" {
                (7, 3) == 1
                (-7, 3) == 2
                (7, 0) rejects MathError.Zero
              }
              verify "non-negative" forall (a, d) where d > 0 && d <= 100 && a >= -1000 && a <= 1000 {
                (a, d) >= 0
                (a, d) < d
              }
            {
              return a.mod(d);
            }
            """);

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.NotNull(result.SampledCases);
        Assert.True(result.SampledCases > 0);
    }

    [Fact]
    public void VariableDivisorRem_RefusesZ3AndSamplesCleanly()
    {
        var result = RunSingleForall("""
            module Test.VarDivRem

            error MathError { Zero }

            pure TruncRem(a: Integer, d: Integer): Integer
              rejects MathError
              check d != 0 rejects MathError.Zero
              verify "base" {
                (7, 3) == 1
                (-7, 3) == -1
                (7, 0) rejects MathError.Zero
              }
              verify "bounded negative" forall (a, d) where d > 0 && d <= 100 && a >= -1000 && a <= 0 {
                (a, d) <= 0
                (a, d) > -d
              }
            {
              return a.rem(d);
            }
            """);

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.NotNull(result.SampledCases);
        Assert.True(result.SampledCases > 0);
    }

    [Fact]
    public void VariableDivisor_EmitsTrulic3006WarningRatherThanUnverified()
    {
        var dispatch = RunDispatch("""
            module Test.VarDivDiag

            error MathError { Zero }

            pure Bucket(a: Integer, d: Integer): Integer
              rejects MathError
              check d != 0 rejects MathError.Zero
              verify "base" {
                (7, 3) == 1
                (7, 0) rejects MathError.Zero
              }
              verify "non-negative" forall (a, d) where d > 0 && d <= 50 {
                (a, d) >= 0
              }
            {
              return a.mod(d);
            }
            """);
        var result = Assert.Single(dispatch.Results);
        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Contains(dispatch.Diagnostics, d => d.Code == DiagnosticCodes.ProofRefusedNonExactOperation);
        Assert.DoesNotContain(dispatch.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ReachableZeroDivisor_InZ3_FailsWithDivisionByZeroDefect()
    {
        // Bypass static TRULIC2053 and use a tautological return value (`0 == 0`) so
        // the primary goal is UNSAT and Z3 MUST reach DischargeDefectFreedom to fail
        // on the DivisionByZero obligation emitted for `a.mod(0)`.
        var result = RunSingleForall("""
            module Test.ZeroDivZ3

            pure Bad(a: Integer): Integer
              verify "zero divisor" forall (a) where a >= 0 && a <= 10 {
                (a) == 0
              }
            {
              let r = a.mod(0);
              return 0;
            }
            """, requireClean: false);

        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, result.Reason);
        Assert.Contains("division by zero", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CrossCheckKind.Confirmed, result.CrossCheck?.Kind);
    }

    [Fact]
    public void UnreachableZeroDivisor_UnderFalsePathGuard_StillProves()
    {
        // CurrentPathGuard() guards the DivisionByZero obligation so an unreachable
        // branch does not falsify a valid proof.
        var result = RunSingleForall("""
            module Test.GuardedZeroZ3

            pure Safe(a: Integer): Integer
              verify "unreachable zero" forall (a) where a >= 1 && a <= 10 {
                (a) >= 0
              }
            {
              if (a < 0) {
                return a.mod(0);
              }
              return a.mod(3);
            }
            """, requireClean: false);

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Equal(CrossCheckKind.Confirmed, result.CrossCheck?.Kind);
    }

    [Fact]
    public void ConstantDivisor_DownstreamArithmetic_RetainsOverflowObligation()
    {
        var safe = RunSingleForall("""
            module Test.ModPlusOne

            pure NextBucket(a: Integer): Integer
              verify "base" {
                (7) == 2
              }
              verify "in 1..7" forall (a) {
                (a) >= 1
                (a) <= 7
              }
            {
              return a.mod(7) + 1;
            }
            """);

        Assert.Equal(VerificationState.Verified, safe.State);
        Assert.Equal(CrossCheckKind.Confirmed, safe.CrossCheck?.Kind);

        // Negative control: `a.mod(7) + long.MaxValue` overflows for any `a` not divisible by 7.
        // The return value is tautologically 0 so failure comes solely from the overflow obligation.
        var overflow = RunSingleForall("""
            module Test.ModPlusMax

            pure OverflowAfterMod(a: Integer): Integer
              verify "base" {
                (0) == 0
              }
              verify "tautological return" forall (a) where a >= 0 && a <= 10 {
                (a) == 0
              }
            {
              let s = a.mod(7) + 9223372036854775807;
              return 0;
            }
            """);

        Assert.Equal(VerificationState.Failed, overflow.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, overflow.Reason);
        Assert.Contains("overflow", overflow.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CrossCheckKind.Confirmed, overflow.CrossCheck?.Kind);
    }

    [Fact]
    public void UppercaseFieldReceiver_InShapeCheckAndTransition_ProvesInZ3WithoutRefusal()
    {
        // Shape fields are PascalCase, so `Amount.mod(3)` proves in Z3 with no
        // refusal both in shape checks and in transition checks.
        var shapeModule = ParseModule("""
            module Test.UpperFieldCheck

            error BoxError { Bad }

            shape Box {
              Amount: Integer
              check Amount.mod(3) == 0 rejects BoxError.Bad
            }
            """);
        var checkVc = Assert.Single(ModuleVcGenerator.Run([shapeModule], ["upper-field.trulic"]).Results);
        Assert.Equal(VerificationState.Verified, checkVc.State);

        var transitionDispatch = RunDispatch("""
            module Test.UpperFieldTransition

            error BoxError { NotAligned }
            union Phase { Draft, Packed }

            shape Box {
              Amount: Integer
              Status: Phase

              transitions on Status {
                Pack {
                  Draft => Packed
                    check Amount.mod(3) == 0 rejects BoxError.NotAligned
                }
                verify "base" {
                  Pack(Box { Amount: 6, Status: Draft }) is { Status: Packed }
                  Pack(Box { Amount: 5, Status: Draft }) rejects BoxError.NotAligned
                }
                verify "multiples of 3 pack" forall (b: Box) where b.Status == Phase.Draft && b.Amount == 6 {
                  Pack(b) is { Status: Packed }
                }
              }
            }
            """);
        var transResult = Assert.Single(transitionDispatch.Results);
        Assert.Equal(VerificationState.Verified, transResult.State);
        Assert.Null(transResult.SampledCases);
        Assert.DoesNotContain(transitionDispatch.Diagnostics, d => d.Code == DiagnosticCodes.ProofRefusedNonExactOperation);
    }

    [Fact]
    public void AliasValueQualifiedReceiver_UnwrapsInZ3AndSampler()
    {
        // `Q.Value.mod(3)` is a 3-segment QualifiedIdentifierExpr; if Z3 failed to
        // unwrap `.Value` via the original AST node's PathPrefixTypeOf, `Value(Q)`
        // would be an uninterpreted function and `Q.Value.mod(3) == 0 && Q == 1`
        // would falsely appear satisfiable.
        var satisfiable = ParseModule("""
            module Test.AliasValueCheckSat

            error BoxError { Bad }
            type Quantity: Integer

            shape Box {
              Q: Quantity
              check Q.Value.mod(3) == 0 rejects BoxError.Bad
            }
            """);
        var satVc = Assert.Single(ModuleVcGenerator.Run([satisfiable], ["alias-sat.trulic"]).Results);
        Assert.Equal(VerificationState.Verified, satVc.State);

        var unsatisfiable = ParseModule("""
            module Test.AliasValueCheckUnsat

            error BoxError { Bad }
            type Quantity: Integer

            shape Box {
              Q: Quantity
              check Q.Value.mod(3) == 0 && Q.Value == 1 rejects BoxError.Bad
            }
            """);
        var unsatVc = Assert.Single(ModuleVcGenerator.Run([unsatisfiable], ["alias-unsat.trulic"]).Results);
        Assert.Equal(VerificationState.Failed, unsatVc.State);

        // A shape declaring its own `Value` field accessed through an alias
        // (`type Quantity: Box`) must project the declared `Value` field rather
        // than eliding `.Value` as an alias unwrap.
        var declaredValueField = ParseModule("""
            module Test.AliasDeclaredValueField

            error BoxError { Bad }

            shape Payload { Amount: Integer }
            shape Box { Value: Payload, Amount: Integer }
            type Quantity: Box

            shape Outer {
              Q: Quantity
              check Q.Value.Amount.mod(3) == 0 && Q.Amount == 1 rejects BoxError.Bad
            }
            """);
        var declaredValueVc = Assert.Single(ModuleVcGenerator.Run([declaredValueField], ["alias-declared-value.trulic"]).Results);
        Assert.Equal(VerificationState.Verified, declaredValueVc.State);

        // Construct a shape whose check contains a 3-segment QualifiedIdentifierExpr
        // (`Q.Value.mod(D)`) inside a sampled function so ConjectureSampler.EvalQualifiedPath
        // exercises the `.Value` unwrap directly via RecordEnv.
        var sampled = RunDispatch("""
            module Test.AliasValueSampled

            error BoxError { Zero, NotAligned }
            type Quantity: Integer

            shape AlignedBox {
              Q: Quantity
              D: Integer
              check D != 0 && Q.Value.mod(D) == 0 rejects BoxError.NotAligned
            }

            pure BuildAligned(q: Integer, d: Integer): Integer
              rejects BoxError
              check d != 0 rejects BoxError.Zero
              verify "base" {
                (6, 3) == 6
                (5, 3) rejects BoxError.NotAligned
                (6, 0) rejects BoxError.Zero
              }
              verify "multiples land cleanly" forall (k: Integer, d: Integer) where d > 0 && d <= 20 && k >= -50 && k <= 50 {
                (k * d, d) == k * d
              }
            {
              let box = AlignedBox { Q: Quantity(q), D: d };
              return box.Q.Value;
            }
            """);
        var sampledResult = Assert.Single(sampled.Results);
        Assert.True(sampledResult.State == VerificationState.Verified, $"Expected Verified, got {sampledResult.State} ({sampledResult.Reason}): {sampledResult.Message}");
        Assert.NotNull(sampledResult.SampledCases);
        Assert.True(sampledResult.SampledCases > 0);
    }

    [Fact]
    public void ConjectureSampler_VariableDivisorZero_ReportsDivisionByZeroCounterexample()
    {
        var module = TrulicParser.Parse("""
            module Test.SamplerZeroDiv

            pure Unsafe(a: Integer, d: Integer): Integer
              verify "all" forall (a, d) where d >= -2 && d <= 2 {
                (a, d) >= 0
              }
            {
              return a.mod(d);
            }
            """);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var sample = ConjectureSampler.Sample(fn.ForallBlocks[0], fn, module, seed: 0xC0FFEE, caseCount: 20);

        Assert.Equal(ConjectureSampler.Outcome.Failed, sample.Outcome);
        Assert.Contains("divisor is zero", sample.Detail, StringComparison.Ordinal);
    }
}
