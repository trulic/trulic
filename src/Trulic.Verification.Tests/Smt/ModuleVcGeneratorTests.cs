using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// End-to-end corpus for the whole-module VC generator (ADR-0003).
///
/// <para>The first group of tests exercises the dispatcher itself — every
/// claim family flows through one entry point and produces zero results
/// on an empty / unrelated module.</para>
/// </summary>
public class ModuleVcGeneratorTests
{
    private static ModuleVcGenerator.Output Run(string source)
    {
        var module = TrulicParser.Parse(source);
        return ModuleVcGenerator.Run(new[] { module }, new[] { "test.trulic" });
    }

    // ------------------------------------------------------------------
    // Dispatcher contract — always available, regardless of family-slice
    // implementation status.
    // ------------------------------------------------------------------

    [Fact]
    public void Empty_Module_ProducesNoResults_AndNoDiagnostics()
    {
        var output = Run(@"module Test.Empty");
        Assert.Empty(output.Results);
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void Module_WithoutCheckableConstructs_ProducesNoResults()
    {
        var output = Run(@"
module Test.NoChecks

pure Identity(n: Integer): Integer { return n; }
");
        Assert.Empty(output.Results);
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void Run_LengthMismatch_Throws()
    {
        // The argument contract requires modules.Count == modulePaths.Count.
        var moduleAst = TrulicParser.Parse("module Test.X");
        Assert.Throws<System.ArgumentException>(
            () => ModuleVcGenerator.Run(new[] { moduleAst }, System.Array.Empty<string>()));
    }

    [Fact]
    public void Run_NullModules_Throws()
    {
        Assert.Throws<System.ArgumentNullException>(
            () => ModuleVcGenerator.Run(null!, System.Array.Empty<string>()));
    }

    [Fact]
    public void Run_NullPaths_Throws()
    {
        Assert.Throws<System.ArgumentNullException>(
            () => ModuleVcGenerator.Run(System.Array.Empty<ModuleDecl>(), null!));
    }

    [Fact]
    public void EncoderInternalDiagnostic_Format_IsStable()
    {
        // Direct coverage for the TRULIC8001 helper. The catch
        // (System.Exception) paths inside each generator route to this
        // helper; the format must stay diff-friendly for #194 / LSP
        // consumers.
        var diag = Trulic.Verification.Smt.ModuleVcGenerator.EncoderInternalDiagnostic(
            claim: "check satisfiability",
            subject: "Test.Foo.Bar",
            detail: "z3 segfaulted",
            location: new SourceLocation(7, 2));
        Assert.Equal("TRULIC8001", diag.Code);
        Assert.Contains("Encoder failure", diag.Message);
        Assert.Contains("check satisfiability", diag.Message);
        Assert.Contains("Test.Foo.Bar", diag.Message);
        Assert.Contains("z3 segfaulted", diag.Message);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Warning, diag.Severity);
        Assert.Equal(7, diag.Location.Line);
        Assert.Equal(2, diag.Location.Column);
    }

    // ------------------------------------------------------------------
    // Claim family: check satisfiability
    // ------------------------------------------------------------------

    [Fact]
    public void CheckSatisfiability_InhabitedTypeAlias_Verifies()
    {
        var output = Run(@"
module Test.CheckSat

type PositiveInt: Integer check value > 0 rejects InvalidValue(""must be positive"")
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Verified, checkVc.State);
        Assert.Equal(VcTier.Fast, checkVc.Tier);
    }

    [Fact]
    public void CheckSatisfiability_UninhabitedTypeAlias_Fails()
    {
        var output = Run(@"
module Test.CheckSat

type Impossible: Integer check value > 0 && value < 0 rejects InvalidValue(""must be positive"")
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Failed, checkVc.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, checkVc.Reason);
        Assert.Null(checkVc.Witness); // UNSAT-failure renders no witness.
    }

    [Fact]
    public void CheckSatisfiability_AliasWithoutChecks_ProducesNoResult()
    {
        var output = Run(@"
module Test.CheckSat

type PlainInt: Integer
");
        Assert.DoesNotContain(output.Results, r => r.Claim == ModuleVcClaim.CheckSatisfiability);
    }

    [Fact]
    public void CheckSatisfiability_ShapeWithCheck_Verifies()
    {
        // Exercises the shape branch (vs the type-alias branch). The
        // check references a field, and the shape is inhabited (any
        // non-negative Quantity satisfies it).
        var output = Run(@"
module Test.CheckSat

shape Bag {
  Quantity: Integer

  check Quantity >= 0 rejects InvalidBag(""quantity"")
}
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Verified, checkVc.State);
    }

    /// <summary>
    /// A claim-family route reaches the SAME ordering guard the proof tier does,
    /// through <c>SmtExprEncoder.Compare</c>, and it must report the same reason
    /// (#908). <c>ModuleVcGenerator.RefusalReasonFor</c> maps the exception to
    /// a reason, and this is the arm for an ordering: delete it and the row
    /// falls through to the equality reason on every claim family at once.
    /// <para>
    /// The verdict and the severity do not move, so nothing else in the suite
    /// notices. The reason is the whole observable.
    /// </para>
    /// </summary>
    [Fact]
    public void CheckSatisfiability_OrderingOverAnUnorderableSort_RefusesWithTheOrderingReason()
    {
        var output = Run(@"
module Test.CheckOrdering

shape Bag {
  Lo: String
  Hi: String

  check Hi >= Lo rejects InvalidBag(""order"")
}
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Refused, checkVc.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, checkVc.Reason);
        Assert.Contains("carries no ordering", checkVc.Message!, System.StringComparison.Ordinal);
    }

    [Fact]
    public void CheckSatisfiability_EntityWithCheck_Verifies()
    {
        // Exercises the entity branch.
        var output = Run(@"
module Test.CheckSat

entity Account {
  Balance: Integer

  check Balance >= 0 rejects InvalidAccount(""negative"")
}
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Verified, checkVc.State);
    }

    [Fact]
    public void CheckSatisfiability_ShapeFieldOfAlias_ResolvesToBaseSort()
    {
        // Quantity is `PositiveInt`, which is an alias for Integer. The
        // shape's check `Quantity > 0` must encode against an Int sort, not
        // an uninterpreted sort named PositiveInt; otherwise Z3 cannot
        // discharge the arithmetic check and the row stays Unverified.
        var output = Run(@"
module Test.CheckSat

type PositiveInt: Integer check value > 0 rejects InvalidValue(""must be positive"")

shape Bag {
  Quantity: PositiveInt

  check Quantity > 0 rejects InvalidBag(""zero"")
}
");
        var checkVc = output.Results.Single(r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction.EndsWith("Bag"));
        Assert.Equal(VerificationState.Verified, checkVc.State);
        Assert.Equal(VcTier.Fast, checkVc.Tier); // Int sort is interpreted, so not Background.
    }

    [Fact]
    public void CheckSatisfiability_NestedAlias_ResolvesThroughChain()
    {
        // Walk a two-step alias chain (PositiveInt -> Integer is one hop;
        // here we add another level on top). Without recursive resolution,
        // the encoder would see `Quantity` as an uninterpreted sort.
        var output = Run(@"
module Test.CheckSat

type PositiveInt: Integer check value > 0 rejects InvalidValue(""must be positive"")
type Quantity: PositiveInt check value > 0 rejects InvalidQty(Integer)

shape Bag {
  Q: Quantity

  check Q > 0 rejects InvalidBag(""zero"")
}
");
        var checkVc = output.Results.Single(r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction.EndsWith("Bag"));
        Assert.Equal(VerificationState.Verified, checkVc.State);
        Assert.Equal(VcTier.Fast, checkVc.Tier);
    }

    [Fact]
    public void CheckSatisfiability_ShapeFieldOfImportedAlias_ResolvesToBaseSort()
    {
        // Cross-module counterpart of CheckSatisfiability_ShapeFieldOfAlias:
        // the field's alias (PositiveInt) is declared in a *sibling* module.
        // The generator must build each module's analysis over the whole set,
        // or App's analysis can't resolve the imported alias, the field gets an
        // uninterpreted sort named PositiveInt, and `Quantity > 0` refuses
        // ("expected arithmetic operand, got PositiveInt") instead of verifying.
        var lib = TrulicParser.Parse(@"
module Lib

type PositiveInt: Integer check value > 0 rejects InvalidValue(""must be positive"")
");
        var app = TrulicParser.Parse(@"
module App

import Lib

shape Bag {
  Quantity: PositiveInt

  check Quantity > 0 rejects InvalidBag(""zero"")
}
");
        var output = ModuleVcGenerator.Run(
            new[] { lib, app }, new[] { "lib.trulic", "app.trulic" });

        var checkVc = output.Results.Single(r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction == "App.Bag");
        Assert.Equal(VerificationState.Verified, checkVc.State);
        Assert.Equal(VcTier.Fast, checkVc.Tier); // Int sort is interpreted, so not Background.
        Assert.DoesNotContain(output.Results, r =>
            r.TargetFunction == "App.Bag" && r.State == VerificationState.Refused);
    }

    [Fact]
    public void LimitToModules_NarrowsOutput_ButKeepsCrossModuleContext()
    {
        // Limiting to App must still resolve App.Bag's imported PositiveInt
        // field (full context) and verify it, while emitting no VC for Lib —
        // the incremental LSP path's contract: full context, scoped reporting.
        var lib = TrulicParser.Parse(@"
module Lib

type PositiveInt: Integer check value > 0 rejects InvalidValue(""must be positive"")
");
        var app = TrulicParser.Parse(@"
module App

import Lib

shape Bag {
  Quantity: PositiveInt

  check Quantity > 0 rejects InvalidBag(""zero"")
}
");
        var output = ModuleVcGenerator.Run(
            new[] { lib, app }, new[] { "lib.trulic", "app.trulic" },
            limitToModules: new System.Collections.Generic.HashSet<string> { "App" });

        var appVc = output.Results.Single(r => r.TargetFunction == "App.Bag");
        Assert.Equal(VerificationState.Verified, appVc.State);
        Assert.DoesNotContain(output.Results, r => r.TargetFunction.StartsWith("Lib."));
    }

    [Fact]
    public void CheckSatisfiability_ProjectsImportedNestedShapeField_InsteadOfRefusing()
    {
        // A shape check that projects a field on a nested shape imported from a
        // sibling module (`check Inner.Rate > 0.0`) is a dotted name, a
        // QualifiedIdentifierExpr. The encoder projects the field, typing Rate
        // through the cross-module member resolver, and the inhabited type
        // verifies.
        var lib = TrulicParser.Parse(@"
module Lib

shape Inner {
  Rate: Decimal
}
");
        var app = TrulicParser.Parse(@"
module App

import Lib

shape Outer {
  Inner: Inner

  check Inner.Rate > 0.0 rejects Bad(""rate"")
}
");
        var output = ModuleVcGenerator.Run(
            new[] { lib, app }, new[] { "lib.trulic", "app.trulic" });

        var checkVc = output.Results.Single(r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction == "App.Outer");
        Assert.Equal(VerificationState.Verified, checkVc.State);
        Assert.NotEqual(VerificationState.Refused, checkVc.State);
    }

    [Fact]
    public void CheckSatisfiability_ProjectsRefinedTypeValueMember_InsteadOfRefusing()
    {
        // A refined-type check that projects a member off `value`
        // (`check value.Length > 0`) is a QualifiedIdentifierExpr projection;
        // it now encodes (length as an uninterpreted Int projection) and the
        // type is inhabited, so the VC verifies rather than refusing.
        var output = Run(@"
module Test.Refined

type Sku: String check value.Length > 0 rejects InvalidSku(""empty"")
");
        var checkVc = output.Results.Single(r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction.EndsWith("Sku"));
        Assert.Equal(VerificationState.Verified, checkVc.State);
    }

    [Fact]
    public void CheckSatisfiability_AliasInheritsBaseAliasChecks()
    {
        // NegativePositive demands value < 0 directly AND inherits Positive's
        // value > 0. The intersection is uninhabited; without the inheritance
        // the VC would falsely Verify by picking any negative integer.
        var output = Run(@"
module Test.CheckSat

type Positive: Integer check value > 0 rejects InvalidPos(Integer)
type NegativePositive: Positive check value < 0 rejects InvalidNegPos(Integer)
");
        var checkVc = output.Results.Single(r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction.EndsWith("NegativePositive"));
        Assert.Equal(VerificationState.Failed, checkVc.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, checkVc.Reason);
    }

    [Fact]
    public void CheckSatisfiability_ShapeInheritsFieldAliasChecks()
    {
        // The shape's own check `Amount < 0` is satisfiable in isolation,
        // but Amount is typed as PositiveInt which carries `value > 0`. The
        // intersection makes the shape uninhabited — the VC must Fail.
        var output = Run(@"
module Test.CheckSat

type PositiveInt: Integer check value > 0 rejects InvalidPos(Integer)

shape ImpossibleAmount {
  Amount: PositiveInt

  check Amount < 0 rejects InvalidShape(""contradiction"")
}
");
        var checkVc = output.Results.Single(r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction.EndsWith("ImpossibleAmount"));
        Assert.Equal(VerificationState.Failed, checkVc.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, checkVc.Reason);
    }

    [Fact]
    public void CheckSatisfiability_ExactDivision_ProducesWitness()
    {
        // Exact division admits zero as a complete witness.
        var output = Run(@"
module Test.CheckSat

type Constrained: Integer check value / 2 == 0 rejects Bad(""odd"")
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Verified, checkVc.State);
    }

    [Fact]
    public void CheckSatisfiability_ShapeExactDivision_ProducesWitness()
    {
        // The shape route uses the same exact division.
        var output = Run(@"
module Test.CheckSat

shape Bad {
  V: Integer

  check V / 2 == 0 rejects InvalidShape(""odd"")
}
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Verified, checkVc.State);
    }

    [Fact]
    public void CheckSatisfiability_MultipleChecks_ConjunctionEncoded()
    {
        // Hit the multi-clause branch in DischargeExistential where
        // `conditions.Count > 1` triggers MkAnd.
        var output = Run(@"
module Test.CheckSat

type DoubleBounded: Integer
  check value > 0 rejects Bad(""nonPos"")
  check value < 100 rejects Bad(""tooBig"")
");
        var checkVc = output.Results.Single(r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Verified, checkVc.State);
    }

    // ------------------------------------------------------------------
    // Claim family: rejection completeness
    // ------------------------------------------------------------------

    [Fact]
    public void RejectionCompleteness_ReachableVariant_Verifies()
    {
        var output = Run(@"
module Test.Rejection

error DivError {
  ZeroDivisor
}

pure SafeDiv(a: Integer, b: Integer): Integer
  rejects DivError
  check b != 0 rejects DivError.ZeroDivisor
{
  return a / b;
}
");
        var rcVcs = output.Results.Where(r => r.Claim == ModuleVcClaim.RejectionCompleteness).ToList();
        Assert.Single(rcVcs);
        Assert.Equal(VerificationState.Verified, rcVcs[0].State);
        // ADR-0010: with no passing verify-row witness supplied, the VC is
        // discharged symbolically — `¬(b != 0)` (i.e. b == 0) is SAT — so the
        // tier is Fast and the reason reads `symbolic`, not a syntactic match.
        Assert.Equal(VcTier.Fast, rcVcs[0].Tier);
        Assert.Contains("symbolic", rcVcs[0].Message);
    }

    /// <summary>
    /// A rejection head written bare, as `ZeroDivisor` or `Bad(b)`, names the
    /// case of the function's channel as the qualified head does: with no row
    /// witnessing it, its path condition still makes it producible, never a
    /// dead member.
    /// </summary>
    [Theory]
    [InlineData("check b != 0 rejects ZeroDivisor", "")]
    [InlineData("check b != 0 rejects DivError.ZeroDivisor", "")]
    [InlineData("", "if (b == 0) {\n    reject ZeroDivisor;\n  }")]
    [InlineData("", "if (b == 0) {\n    reject DivError.ZeroDivisor;\n  }")]
    [InlineData("check b != 0 rejects Bad(b)", "")]
    [InlineData("check b != 0 rejects DivError.Bad(b)", "")]
    public void RejectionCompleteness_ABareHead_IsProducible_NotDead(string check, string body)
    {
        var source = $$"""
            module Test.Rejection

            error DivError {
              ZeroDivisor
              Bad(Code: Integer)
            }

            pure SafeDiv(a: Integer, b: Integer): Integer
              rejects DivError
              {{check}}
            {
              {{body}}
              return a + b;
            }
            """;
        // No row witnesses the member, which the build reports (TRULIC3002);
        // the claim is still decided from the path that constructs it.
        var module = TrulicParser.Parse(source);
        var written = check.Contains("Bad", System.StringComparison.Ordinal) ? "Bad" : "ZeroDivisor";

        var output = ModuleVcGenerator.Run([module], ["t.trulic"]);

        var member = Assert.Single(output.Results, r => r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.Message?.Contains($"`{written}`", System.StringComparison.Ordinal) == true);
        Assert.Equal(VerificationState.Verified, member.State);
        Assert.Contains("symbolic", member.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void RejectionCompleteness_DeadVariant_Fails()
    {
        var output = Run(@"
module Test.Rejection

error DivError {
  ZeroDivisor
  Overflow
}

pure SafeDiv(a: Integer, b: Integer): Integer
  rejects DivError
  check b != 0 rejects DivError.ZeroDivisor
{
  return a / b;
}
");
        var deadVariantVcs = output.Results.Where(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.Reason == VerificationFailureReason.RejectionVariantDead).ToList();
        Assert.Single(deadVariantVcs);
        Assert.Contains("Overflow", deadVariantVcs[0].Message);
    }

    [Fact]
    public void RejectionCompleteness_SharedVariantName_DoesNotCrossContaminate()
    {
        // Two errors in the same module share the variant name `Overflow`.
        // SafeDiv rejects DivError; its body only constructs SizeError.Overflow.
        // DivError.Overflow must NOT be falsely marked reachable just because
        // another error of the same simple name was constructed elsewhere.
        var output = Run(@"
module Test.Rejection

error DivError {
  Overflow
}

error SizeError {
  Overflow
}

pure DummySize(): SizeError {
  return SizeError.Overflow;
}

pure SafeDiv(a: Integer, b: Integer): Integer
  rejects DivError
{
  return a / b;
}
");
        var deadVariantVcs = output.Results.Where(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.Reason == VerificationFailureReason.RejectionVariantDead
            && r.EntryName.Contains("SafeDiv")).ToList();
        Assert.Single(deadVariantVcs);
        Assert.Contains("Overflow", deadVariantVcs[0].Message);
    }

    [Fact]
    public void RejectionCompleteness_CheckTrueRejectsVariant_DoesNotMarkReachable()
    {
        // `check true rejects DivError.ZeroDivisor` — the condition holds
        // unconditionally so the rejection never fires. The collector must
        // skip the RejectsExpr, leaving ZeroDivisor genuinely dead and
        // visible in the diagnostic.
        var output = Run(@"
module Test.Rejection

error DivError {
  ZeroDivisor
}

pure SafeDiv(a: Integer, b: Integer): Integer
  rejects DivError
  check true rejects DivError.ZeroDivisor
{
  return a;
}
");
        var deadVariantVcs = output.Results.Where(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.Reason == VerificationFailureReason.RejectionVariantDead).ToList();
        Assert.Single(deadVariantVcs);
        Assert.Contains("ZeroDivisor", deadVariantVcs[0].Message);
    }

    [Fact]
    public void RejectionCompleteness_DeadIfBranch_DoesNotMarkReachable()
    {
        // The only syntactic construction of DivError.ZeroDivisor sits
        // behind `if false`. The collector must drop that branch and
        // report the variant as dead.
        var output = Run(@"
module Test.Rejection

error DivError {
  ZeroDivisor
}

pure SafeDiv(a: Integer, b: Integer): Integer
  rejects DivError
{
  if (false) {
    return DivError.ZeroDivisor;
  }
  return a;
}
");
        var deadVariantVcs = output.Results.Where(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.Reason == VerificationFailureReason.RejectionVariantDead).ToList();
        Assert.Single(deadVariantVcs);
        Assert.Contains("ZeroDivisor", deadVariantVcs[0].Message);
    }

    [Fact]
    public void RejectionCompleteness_QualifiedCallToNonVariant_DoesNotMarkReachable()
    {
        // The body calls a hypothetically-imported `Math.Abs(...)`. Even if
        // a contrived `error Math { Abs }` were declared in the same module
        // (modelled here so the registry knows of it but the function does
        // not reject it), the function whose rejects-type is `Math` would
        // be falsely Verified before the filter — `Math.Abs` would slot a
        // key. With the filter, only true variant constructions count.
        var output = Run(@"
module Test.Rejection

error Math {
  Abs
}

pure SafeDiv(a: Integer, b: Integer): Integer
  rejects Math
{
  return a;
}
");
        var deadVariantVcs = output.Results.Where(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.Reason == VerificationFailureReason.RejectionVariantDead).ToList();
        // SafeDiv never constructs Math.Abs syntactically, so the variant
        // must remain dead — even when other code in the same body might
        // mention `Math.Abs` for unrelated reasons.
        Assert.Single(deadVariantVcs);
        Assert.Contains("Abs", deadVariantVcs[0].Message);
    }

    [Fact]
    public void RejectionCompleteness_FunctionWithoutRejects_ProducesNoResult()
    {
        var output = Run(@"
module Test.Rejection

pure Identity(n: Integer): Integer { return n; }
");
        Assert.DoesNotContain(output.Results, r => r.Claim == ModuleVcClaim.RejectionCompleteness);
    }

    // ------------------------------------------------------------------
    // Claim family: match exhaustiveness under guards
    // ------------------------------------------------------------------

    [Fact]
    public void MatchExhaustiveness_FullyCoveredGuards_Verifies()
    {
        // Every arm has a guard; the disjunction `> 0 || < 0 || == 0`
        // covers every integer, so the VC closes Verified.
        var output = Run(@"
module Test.Match

pure Sign(n: Integer): Integer {
  return match n {
    _ when n > 0 => 1,
    _ when n < 0 => -1,
    _ when n == 0 => 0,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, matchVc.State);
        Assert.Equal(VcTier.Fast, matchVc.Tier);
    }

    [Fact]
    public void MatchExhaustiveness_UncoveredGuards_Fails()
    {
        // `> 0 || < 0` leaves n == 0 uncovered.
        var output = Run(@"
module Test.Match

pure NonZeroSign(n: Integer): Integer {
  return match n {
    _ when n > 0 => 1,
    _ when n < 0 => -1,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    [Fact]
    public void MatchExhaustiveness_UnguardedWildcard_SkipsClaim()
    {
        // An unguarded `_` covers every value whatever the subject's sort,
        // so the match is closed and no module VC fires. This is the one
        // closer available to an integer subject.
        var output = Run(@"
module Test.Match

pure Always(n: Integer): Integer {
  return match n {
    _ when n > 0 => 1,
    _ => 0,
  };
}
");
        Assert.DoesNotContain(output.Results, r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
    }

    [Fact]
    public void MatchExhaustiveness_BareVariantArm_IsNotACatchAll_ProducesClaim()
    {
        // #601 — the generator carried its own answer to "what closes a
        // match" and accepted ANY unguarded identifier pattern. A bare
        // identifier is how a union VARIANT is written (language reference
        // §4.7.6: the non-variant pattern grammar is `_`, comparisons and
        // literals — there is no identifier BINDING pattern), so this match
        // was read as closed and the under-guards obligation was skipped
        // silently: a soundness-direction hole, not a spurious failure.
        //
        // The obligation must now be produced. Its honest answer is Refused:
        // this tier does not encode a variant pattern's match predicate into
        // the coverage disjunction, so it cannot claim the arm covers
        // anything.
        var output = Run(@"
module Test.Match

union Status { Draft, Active }

pure Pick(n: Integer): Integer {
  return match n {
    Draft => 1,
    _ when n > 0 => 2,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Refused, matchVc.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, matchVc.Reason);
    }

    [Fact]
    public void MatchExhaustiveness_VariantArmsOverIntegerSubject_AreNotInferredAsClosed()
    {
        // The subject is positively typed `Integer`, so it has no variant
        // set — and the generator does NOT go looking for a visible union
        // whose variants happen to match the arm names. Inferring a subject's
        // union from its arm names is the defect PR #598 removed twice: two
        // modules differing only in a type name present identical arm names
        // over an identical set of visible unions while one match is total
        // and the other is not.
        //
        // Declining leaves the domain unknown, and for a VC GENERATOR the
        // conservative reading of "unknown" is ASSUME OPEN — suppression is a
        // silent pass, so the obligation is produced and answered honestly.
        var output = Run(@"
module Test.Match

union Status { Draft, Active }

pure Pick(n: Integer): Integer {
  return match n {
    Draft => 1,
    Active => 2,
    _ when n > 0 => 3,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Refused, matchVc.State);
    }

    [Fact]
    public void MatchExhaustiveness_GuardedWildcard_DoesNotClose_ProducesClaim()
    {
        // A guard is an arbitrary runtime predicate, so a guarded `_` may
        // fail to fire and cannot close the match (TRULIC2097's rule). The
        // obligation fires and reports the uncovered input honestly.
        var output = Run(@"
module Test.Match

pure Positive(n: Integer): Integer {
  return match n {
    _ when n > 0 => 1,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    [Fact]
    public void MatchExhaustiveness_GuardsReadTheSubjectByItsOwnName()
    {
        // The guards of a wildcard-patterned match reference the SUBJECT
        // (`n`), which is what the language's pattern grammar leaves in
        // scope. The encoder binds the subject's own name to the solver
        // constant, so `n > 0 || n < 0 || n == 0` closes the domain.
        var output = Run(@"
module Test.Match

pure Sign(n: Integer): Integer {
  return match n {
    _ when n > 0 => 1,
    _ when n < 0 => -1,
    _ when n == 0 => 0,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, matchVc.State);
    }

    [Fact]
    public void MatchExhaustiveness_AllGuardless_SkipsClaim()
    {
        // No arm has a guard — not the under-guards case.
        var output = Run(@"
module Test.Match

union Tri { A, B, C }

pure Pick(x: Tri): Integer {
  return match x {
    A => 1,
    B => 2,
    C => 3,
  };
}
");
        Assert.DoesNotContain(output.Results, r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
    }

    [Fact]
    public void MatchExhaustiveness_InsideIndexedWithAssignment_IsCollected()
    {
        // The retired per-generator match-site walker had no
        // IndexedFieldAssignment case, so a match nested in an indexed
        // with-assignment value (`order with { Items[idx].Quantity: match … }`)
        // was invisible — no VC, a silent pass. The shared binder walk
        // (the typed HIR's sites, pinned by the compiler's
        // BindingWalkConvergenceTests) covers it: the uncovered-guards match
        // now Fails instead of slipping through.
        var output = Run(@"
module Test.Match

shape LineItem { Quantity: Integer }
shape Order { Items: List<LineItem> }

pure UpdateQty(order: Order, n: Integer): Order {
  return order with { Items[0].Quantity: match n {
    _ when n > 0 => 1,
    _ when n < 0 => -1,
  } };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    [Fact]
    public void MatchExhaustiveness_DecimalSubject_Verifies()
    {
        // Subject typed as Decimal — exercises the second supported sort.
        var output = Run(@"
module Test.Match

pure SignD(x: Decimal): Integer {
  return match x {
    _ when x > 0.0 => 1,
    _ when x < 0.0 => -1,
    _ when x == 0.0 => 0,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, matchVc.State);
    }

    [Fact]
    public void MatchExhaustiveness_CollectionLambdaParameter_UsesTheElementType()
    {
        var output = Run(@"
module Test.Match

pure Keep(xs: List<Decimal>, n: Integer): List<Decimal> {
  return xs.filter(n => match n {
    _ when n >= 1 => true,
    _ when n <= 0 => false,
  });
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
        Assert.Equal("match in `Keep` has uncovered input under guards (subject: Decimal)", matchVc.Message);
    }

    [Fact]
    public void MatchExhaustiveness_NonShadowingLambdaParameter_KeepsTheObligation()
    {
        // The control for the test above: the lambda parameter is `x`, so the
        // subject `n` keeps its outer typing and the genuine gap at n == 0 is
        // still reported. Un-typing must be scoped to the shadowed name, not a
        // blanket refusal inside lambdas — a match nested in a lambda is
        // precisely where TRULIC2097 does not reach, so it is the family's most
        // load-bearing input.
        var output = Run(@"
module Test.Match

pure Keep(ns: List<Integer>, n: Integer): List<Integer> {
  return ns.filter(x => match n {
    _ when n > 0 => true,
    _ when n < 0 => false,
  });
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    [Fact]
    public void MatchExhaustiveness_UnderAPathGuard_RoutesToRefused()
    {
        // `n > 5` implies `n > 3`, so the match cannot
        // fall through — but the enclosing path guard is an antecedent this
        // tier does not encode, and every unasserted antecedent widens the
        // uncovered-input search. Reporting a gap here would turn a correct
        // program's build red.
        var output = Run(@"
module Test.Match

pure Keep(xs: List<Integer>, n: Integer): List<Integer> {
  if (n > 5) {
    return xs.filter(x => match n {
      _ when n > 3 => true,
    });
  }
  return xs;
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Refused, matchVc.State);
        Assert.Contains("under a path guard", matchVc.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void MatchExhaustiveness_SubjectNarrowedByAnEarlyExitGuardClause_RoutesToRefused()
    {
        // An early-exit guard clause narrows everything below it: this match
        // runs only under `n > 5`, and `n > 5` implies `n > 3`. The binder
        // records that narrowing as a path guard on the statements that follow
        // (#751), as it does for the identical program written with an
        // explicit `else`, so the two forms get one verdict: the guard is an
        // antecedent this tier does not encode, as in the test above.
        var output = Run(@"
module Test.Match

pure Keep(xs: List<Integer>, n: Integer): List<Integer> {
  if (n <= 5) { return xs; }
  return xs.filter(q => match n {
    _ when n > 3 => true,
  });
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Refused, matchVc.State);
        Assert.Contains("under a path guard", matchVc.Message, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("if (stop) { return ns; }\n  return ns.filter(x => match n {\n    _ when n > 0 => true,\n    _ when n <= 0 => false,\n  });")]
    [InlineData("if (stop) { return ns; } else {\n    return ns.filter(x => match n {\n      _ when n > 0 => true,\n      _ when n <= 0 => false,\n    });\n  }")]
    public void MatchExhaustiveness_UnderAConditionOverAnotherName_IsAnswered_InEitherSpelling(string body)
    {
        // The code after `if (stop) { return ns; }` runs under `!stop`, as an
        // `else` does (#751). `stop` is neither the subject nor a name a guard
        // reads, so the condition constrains nothing this claim reads and the
        // claim answers, here Verified, in both spellings.
        var output = Run($@"
module Test.Match

pure Keep(ns: List<Integer>, n: Integer, stop: Boolean): List<Integer> {{
  {body}
}}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, matchVc.State);
    }

    [Fact]
    public void MatchExhaustiveness_UnderAConditionOverAnotherName_StillFindsAGap()
    {
        // The same rule does not hide a gap: with `n == 0` covered by no arm,
        // the claim answers Failed under the unrelated condition.
        var output = Run(@"
module Test.Match

pure Keep(ns: List<Integer>, n: Integer, stop: Boolean): List<Integer> {
  if (stop) { return ns; }
  return ns.filter(x => match n {
    _ when n > 0 => true,
    _ when n < 0 => false,
  });
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    [Fact]
    public void MatchExhaustiveness_SubjectUntouchedByTheRestOfTheRoot_StillAnswers()
    {
        // The CONTROL for the refusal above, and the constraint that decides
        // whether it is worth having: nothing else in the root mentions `n`, so
        // nothing could have narrowed it, and the obligation is still answered.
        // If this ever starts refusing, the broader rule has made the family
        // inert and it has stopped doing the one thing it does.
        var output = Run(@"
module Test.Match

pure Keep(ns: List<Integer>, n: Integer): List<Integer> {
  let unrelated = ns.Length;
  return ns.filter(x => match n {
    _ when n > 0 => true,
    _ when n < 0 => false,
  });
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    [Fact]
    public void MatchExhaustiveness_UnderAFunctionPrecondition_RoutesToRefused()
    {
        // The same rule reaches the entry preconditions CodeRootEnumerator
        // attaches to a function-body root: the body runs only when every
        // `check` passed, so `n > 3` is an antecedent of the coverage question
        // exactly as an enclosing `if` would be. A path guard from either
        // source refuses.
        var output = Run(@"
module Test.Match

pure Sign(n: Integer): Integer
  check n > 3 rejects Bad(Integer)
{
  return match n {
    _ when n > 3 => 1,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Refused, matchVc.State);
        Assert.Contains("under a path guard", matchVc.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void MatchExhaustiveness_InASelfNormalizedRoot_StillExcludesTheMatchsOwnSubtree()
    {
        // The site walk RECONSTRUCTS the tree via SelfFieldNormalizer for any
        // root mentioning `self`, as a field reference inside a transition
        // entry reads. `site.Node` then belongs to the normalized tree while
        // the caller's `CodeRoot.Node` is a stale parallel graph, so a
        // ReferenceEquals-based subtree exclusion against the latter would
        // never match: the match's OWN subject reference (and its guard's)
        // would count as "outside", and every site in this whole root class
        // would refuse.
        //
        // `Threshold` is a BARE field identifier, a read of `self.Threshold`
        // (a dotted `Lines.Length` parses as a qualified name and is left
        // alone, so a fixture using one leaves the mutant alive). `amount` is
        // a parameter mentioned nowhere in this root except inside the match,
        // so the obligation must be answered rather than refused.
        var output = Run(@"
module Test.Match

union St { Draft, Paid }

error E { Bad(Amount: Integer) }

entity Order {
  Id: String
  Threshold: Integer
  Status: St

  transitions on St {
    Pay(amount: Integer, tags: List<Integer>) {
      Draft => Paid
        check Threshold > 0 && tags.filter(q => match amount {
          _ when amount > 0 => true
        }).Length > 0
          rejects E.Bad { Amount: amount }
          because ""payment must be positive""
    }
  }
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    [Fact]
    public void MatchExhaustiveness_ExactDivision_ReportsZeroGap()
    {
        // Exact division leaves zero uncovered.
        var output = Run(@"
module Test.Match

pure Q(n: Integer): Integer {
  return match n {
    _ when n / 2 > 0 => 1,
    _ when n < 0 => -1,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    [Fact]
    public void MatchExhaustiveness_AliasParameter_ResolvesToBaseSort()
    {
        // The parameter is typed `PositiveInt`, an alias for Integer. The
        // under-guards VC must accept it under the Int sort gate; comparing
        // the literal alias name would silently skip it. The gap sits at
        // n == 5, a value the alias admits — inputs the alias excludes
        // (n <= 0) do not count as uncovered.
        var output = Run(@"
module Test.Match

type PositiveInt: Integer check value > 0 rejects Inv(Integer)

pure Sgn(n: PositiveInt): Integer {
  return match n {
    _ when n > 5 => 1,
    _ when n < 5 => -1,
  };
}
");
        var matchVc = output.Results.SingleOrDefault(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.NotNull(matchVc);
        // The match has uncovered input n == 5 under those guards; Failed
        // is the SAT outcome the VC reports honestly.
        Assert.Equal(VerificationState.Failed, matchVc!.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    [Fact]
    public void MatchExhaustiveness_LiteralPattern_ReportsTheGapItLeaves()
    {
        // A literal-pattern arm (`0 => 0`) covers exactly one value, and the
        // guarded wildcard covers the positives, so every negative is
        // uncovered. This REFUSED until #897 item 10: the tier encoded the
        // wildcard alone, so a literal arm was a condition it could not state
        // and the whole question declined. The literal is now the equality the
        // shared encoder writes for it, and the gap is reported.
        var output = Run(@"
module Test.Match

pure Q(n: Integer): Integer {
  return match n {
    0 => 0,
    _ when n > 0 => 1,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    [Fact]
    public void MatchExhaustiveness_LiteralPatternsThatCoverTheDomain_Verify()
    {
        // The other direction, so the arm above is read as a real gap rather
        // than as the tier answering Failed to every literal. The two guarded
        // arms and the literal together leave nothing.
        var output = Run(@"
module Test.Match

pure Q(n: Integer): Integer {
  return match n {
    0 => 0,
    _ when n > 0 => 1,
    _ when n < 0 => -1,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, matchVc.State);
    }

    [Fact]
    public void MatchExhaustiveness_SingleGuardedArm_HandlesOneDisjunct()
    {
        // Coverage path: the `disjuncts.Count switch { 1 => ... }`
        // branch fires only when there's exactly one guarded arm.
        var output = Run(@"
module Test.Match

pure One(n: Integer): Integer {
  return match n {
    _ when n >= 0 => 1,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
    }

    [Fact]
    public void MatchExhaustiveness_NonIdentifierSubject_SkipsClaim()
    {
        // Subject is `n + 1` (BinaryExpr), not a bare identifier —
        // day-1 skips silently. (Coverage path: ResolveSubjectType
        // returns null on non-IdentifierExpr.)
        var output = Run(@"
module Test.Match

pure Compound(n: Integer): Integer {
  return match n + 1 {
    _ when n > 0 => 1,
    _ when n < 0 => -1,
  };
}
");
        Assert.DoesNotContain(output.Results, r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
    }

    [Fact]
    public void MatchExhaustiveness_LetBoundSubject_RoutesToRefused()
    {
        // The binder's scope types a `let`-bound subject, but its DEFINING
        // EQUALITY (`m == 5`) lives in `site.Lets` and this tier does not
        // encode it. Without that antecedent the solver ranges over every
        // integer and reports m == 0 uncovered — a spurious `Failed` on a
        // total match. Refusing states the limit instead of guessing.
        var output = Run(@"
module Test.Match

pure Local(): Integer {
  let m = 5;
  return match m {
    _ when m > 0 => 1,
    _ when m < 0 => -1,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Refused, matchVc.State);
        Assert.Contains("`m` is `let`-bound", matchVc.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void MatchExhaustiveness_UnionSubject_CoveredByItsArms_Verifies()
    {
        // A union subject was SKIPPED until #897 item 10: the sort gate
        // admitted only integers and decimals, so a guarded union match got no
        // coverage obligation at all. Both variants are named and both guards
        // are `true`, so the arms cover the effective domain.
        var output = Run(@"
module Test.Match

union Side { Left, Right }

pure Which(s: Side): Integer {
  return match s {
    Left when true => 0,
    Right when true => 1,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, matchVc.State);
    }

    [Fact]
    public void MatchExhaustiveness_UnionSubject_MissingVariant_NamesIt()
    {
        // The gap direction, and the row says WHICH constructor is uncovered.
        // A guard on one arm is what keeps the match off the syntactic
        // closer’s path, so this tier owns the answer.
        var output = Run(@"
module Test.Match

union Side { Left, Right, Centre }

pure Which(s: Side): Integer {
  return match s {
    Left when true => 0,
    Right when true => 1,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
        Assert.Contains("Side.Centre", matchVc.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void MatchExhaustiveness_InjectedVariant_IsPartOfTheDomain()
    {
        // #898 condition 2: a Verified exhaustiveness over a closed union
        // promises coverage of the EFFECTIVE constructor set, not of the
        // variants the declaration spells. An extern in another module returns
        // `MoveError`, so the binder gives it an injected `Unexpected` that the
        // emitted C# type really carries. Arms covering every DECLARED variant
        // therefore leave a real hole, and the row names it.
        //
        // Reading `ErrorDecl.Variants` raw would report this match covered,
        // which is the unsound direction: the obligation would be suppressed
        // on a program whose runtime value has nowhere to go.
        var errors = TrulicParser.Parse(@"
module Test.Match

error MoveError {
  TooFast(Speed: Integer)
}

pure Describe(e: MoveError): Integer {
  return match e {
    TooFast(s) when s > 0 => 1,
    TooFast(s) when s <= 0 => 0,
  };
}
");
        var native = TrulicParser.Parse(@"
extern module Test.Native impl ""Native.impl.cs""

import Test.Match

public extern Measure(text: String): Result<Integer, MoveError>
");
        var output = ModuleVcGenerator.Run(new[] { errors, native }, new[] { "test.trulic", "native.trulic" });
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
        Assert.Contains("MoveError.Unexpected", matchVc.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void MatchExhaustiveness_ATransitionsRejectionType_GainsNoMember()
    {
        // #744: a transitions block refuses a state it lists no arrow from with
        // its own NotAllowed, so the error union a `check … rejects` names is
        // exactly what the author declared. Arms over every declared variant
        // cover the match.
        var output = Run(@"
module Test.Match

error MoveError {
  TooFast(Speed: Integer)
}

union Gear { Low, High }

shape Car {
  Position: Gear

  example Parked {
    Position: Gear.Low
  }

  transitions on Position {
    Shift(speed: Integer) {
      Low => High
        check speed < 100 rejects MoveError.TooFast { Speed: speed }
      High => Low
    }
  }
}

pure Describe(e: MoveError): Integer {
  return match e {
    TooFast(s) when s > 0 => 1,
    TooFast(s) when s <= 0 => 0,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, matchVc.State);
    }

    [Fact]
    public void MatchExhaustiveness_NestedPattern_StillRefuses()
    {
        // The forms the shared encoder does not state still refuse, and the
        // refusal names the form. A payload sub-pattern needs a recogniser
        // over the payload's own sort, which no tier mints.
        var output = Run(@"
module Test.Match

union Cell { One(Value: Integer), Empty }
union Wrapper { Holds(Slot: Cell), Nothing }

pure Read(w: Wrapper): Integer {
  return match w {
    Holds(One(v)) when v > 0 => v,
    Nothing when true => 0,
  };
}
");
        var matchVc = output.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Refused, matchVc.State);
        Assert.Contains("is not encoded by the SMT expression encoder", matchVc.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void RejectionCompleteness_UnionRejects_OwesNothing()
    {
        // A clause names an error, never a value union: analysis refuses
        // `rejects DivError` (TRULIC2004), so no build reaches completeness for
        // it, and the generator, which reads the resolved clause, owes none.
        const string source = @"
module Test.Rejection

union DivError {
  ZeroDivisor
}

pure SafeDiv(a: Integer, b: Integer): Integer
  rejects DivError
  check b != 0 rejects DivError.ZeroDivisor
{
  return a / b;
}
";
        var refused = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .ToList();
        Assert.Contains(DiagnosticCodes.TypeMismatch, refused);

        Assert.DoesNotContain(Run(source).Results, r => r.Claim == ModuleVcClaim.RejectionCompleteness);
    }

    [Fact]
    public void RejectionCompleteness_RichBody_CollectorWalksAllStatementForms()
    {
        // Drives the VariantConstructionCollector's let / if / unary /
        // member-access arms via a richer body. The check clause's
        // `value > 0` covers BinaryExpr; the body's `let x = ...` and
        // `if ...` cover LetStatement / IfStatement; the conditional
        // expression covers IfExpr; `-amount` covers UnaryExpr.
        var output = Run(@"
module Test.Rejection

error E {
  Bad
}

pure F(amount: Integer): Integer
  rejects E
  check amount > 0 rejects E.Bad
{
  let x = -amount;
  return x;
}
");
        var rcVcs = output.Results.Where(r => r.Claim == ModuleVcClaim.RejectionCompleteness).ToList();
        Assert.Single(rcVcs);
    }

    [Fact]
    public void RejectionCompleteness_CollectorWalker_IfExprBranch()
    {
        // Exercises the IfExpr arm of the walker via a let-bound
        // conditional expression.
        var output = Run(@"
module Test.Rejection

error E {
  Bad
}

pure F(amount: Integer): Integer
  rejects E
  check amount > 0 rejects E.Bad
{
  let v = if (amount > 100) { 100 } else { amount };
  return v;
}
");
        var rcVcs = output.Results.Where(r => r.Claim == ModuleVcClaim.RejectionCompleteness).ToList();
        Assert.Single(rcVcs);
    }

    [Fact]
    public void RejectionCompleteness_RejectsUnresolvedType_NoVc()
    {
        // The Rejects type is not declared in this module — silently skip.
        // (Semantic analysis emits its own diagnostic for the unresolved
        // type elsewhere.)
        var output = Run(@"
module Test.Rejection

pure Foo(a: Integer): Integer rejects UnknownType { return a; }
");
        Assert.DoesNotContain(output.Results, r => r.Claim == ModuleVcClaim.RejectionCompleteness);
    }

    // ------------------------------------------------------------------
    // Claim family: invariant preservation
    // ------------------------------------------------------------------

    [Fact]
    public void InvariantPreservation_StructuralShortCircuit_ProducesInstantTier()
    {
        // The shape's check references `Balance`. The Activate transformer
        // assigns `Status` only — disjoint from `Balance`, so the
        // structural short-circuit fires: Verified at tier Instant.
        var output = Run(@"
module Test.Invariant

union AccountStatus {
  Pending
  Active
}

shape Account {
  Balance: Integer
  Status: AccountStatus

  transitions on Status {
    Activate {
      Pending => Active
    }
  }

  check Balance >= 0 rejects InvalidBalance(""negative"")
}
");
        var instant = output.Results.Where(r =>
            r.Claim == ModuleVcClaim.InvariantPreservation
            && r.Tier == VcTier.Instant
            && r.State == VerificationState.Verified).ToList();
        Assert.NotEmpty(instant);
    }

    [Fact]
    public void InvariantPreservation_ChecksWithMemberAccess_Walks()
    {
        // Drives the MemberAccessExpr / BinaryExpr arms of the
        // CollectReferencedFields walker. The check references
        // `Audit.UpdatedAt` — disjoint from Balance, so the structural
        // short-circuit closes Verified at Instant.
        var output = Run(@"
module Test.Invariant

union AccountStatus {
  Pending
  Active
}

shape Account {
  Balance: Integer
  Status: AccountStatus
  Updated: Integer

  transitions on Status {
    Activate {
      Pending => Active
        with { Updated: 1 }
    }
  }

  check Balance >= 0 rejects InvalidBalance(""negative"")
}
");
        var vc = output.Results.Single(r => r.Claim == ModuleVcClaim.InvariantPreservation);
        Assert.Equal(VerificationState.Verified, vc.State);
        Assert.Equal(VcTier.Instant, vc.Tier);
    }

    [Fact]
    public void InvariantPreservation_EntityWithTransitions_Walks()
    {
        // Exercises the EntityDecl arm of InvariantPreservationGenerator.Run
        // (the shape branch was already covered) plus the UnaryExpr arm of
        // CollectReferencedFields through the `-Balance` operand.
        var output = Run(@"
module Test.Invariant

entity Account {
  Id: Integer
  Balance: Integer
  Status: Integer

  transitions on Status {
    Activate {
      Pending => Active
    }
  }

  check -Balance <= 0 rejects InvalidBalance(""neg"")
}
");
        var instant = output.Results.Where(r =>
            r.Claim == ModuleVcClaim.InvariantPreservation
            && r.Tier == VcTier.Instant).ToList();
        Assert.NotEmpty(instant);
    }

    [Fact]
    public void InvariantPreservation_FieldOverlap_IsProvenOrUnproven()
    {
        // The Deposit transformer assigns Balance; the shape's check
        // references Balance. Non-disjoint → the SMT discharge (#751, S6b):
        // Z3 finds an amount that breaks the check, so the arrow is
        // TRULIC3020 at its `with`.
        var output = Run(@"
module Test.Invariant

union AccountStatus {
  Pending
  Active
}

shape Account {
  Balance: Integer
  Status: AccountStatus

  transitions on Status {
    Deposit(amount: Integer) {
      Active => Active
        with { Balance: Balance + amount }
    }
  }

  check Balance >= 0 rejects InvalidBalance(""negative"")
}
");
        var vc = output.Results.Single(r => r.Claim == ModuleVcClaim.InvariantPreservation);
        Assert.Equal(VerificationState.Failed, vc.State);
        Assert.Equal(VcTier.Background, vc.Tier);
        Assert.Equal(VerificationFailureReason.ProofDisproven, vc.Reason);
        var error = Assert.Single(output.Diagnostics, d => d.Code == DiagnosticCodes.UnprovenLanding);
        Assert.StartsWith("`Deposit`'s `with { Balance: Balance + amount }` may not be a valid Account: Z3 found that for amount = -1, Balance = 0 it fails `Balance >= 0`",
            error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvariantPreservation_CheckWithFunctionCall_DisablesShortCircuit()
    {
        // The check contains a function call. Even though the call's named
        // argument (`Status`) and the transformer's assigned field (`Status`)
        // overlap incidentally, what matters is that *any* call inside a
        // check can transitively read fields the transformer also touches,
        // so the structural short-circuit must not fire. ADR-0003 §Structural
        // short-circuit on invariant preservation requires this.
        var output = Run(@"
module Test.Invariant

union AccountStatus {
  Pending
  Active
}

pure IsValidStatus(s: AccountStatus): Boolean { return true; }

shape Account {
  Balance: Integer
  Status: AccountStatus

  transitions on Status {
    Activate {
      Pending => Active
    }
  }

  check IsValidStatus(Status) rejects InvalidStatus(""bad"")
}
");
        // Not short-circuited: Z3 reads the call over the state the arrow enters.
        var vc = output.Results.Single(r => r.Claim == ModuleVcClaim.InvariantPreservation);
        Assert.Equal(VerificationState.Verified, vc.State);
        Assert.Equal(VcTier.Background, vc.Tier);
    }

    [Fact]
    public void InvariantPreservation_CheckWithMatchExpr_TracksReferencedFields()
    {
        // The check is a `match` whose body references `Balance`. The
        // Activate transformer assigns `Balance` — so the structural
        // short-circuit must NOT fire just because Balance never appears as
        // a bare identifier outside the match. Without the MatchExpr arm in
        // CollectReferencedFields, the walker would miss `Balance` and the
        // VC would silently be marked Verified(Instant).
        var output = Run(@"
module Test.Invariant

union AccountStatus {
  Pending
  Active
}

shape Account {
  Balance: Integer
  Status: AccountStatus

  transitions on Status {
    Activate {
      Pending => Active
        with { Balance: 0 }
    }
  }

  check (match Status {
    Pending => Balance >= 0,
    Active  => Balance >= 0,
  }) rejects InvalidBalance(""negative"")
}
");
        // Not short-circuited: Z3 proves the match over `Balance: 0`.
        var vc = output.Results.Single(r => r.Claim == ModuleVcClaim.InvariantPreservation);
        Assert.Equal(VerificationState.Verified, vc.State);
        Assert.Equal(VcTier.Background, vc.Tier);
    }

    [Fact]
    public void InvariantPreservation_CheckWithListLiteral_TracksReferencedFields()
    {
        // The check wraps the field reference inside a list literal. Without
        // the ListExpr arm in the walker, Balance would be invisible and
        // the short-circuit would falsely fire.
        var output = Run(@"
module Test.Invariant

union AccountStatus {
  Pending
  Active
}

shape Account {
  Balance: Integer
  Status: AccountStatus

  transitions on Status {
    Activate {
      Pending => Active
        with { Balance: 0 }
    }
  }

  check [Balance, 0][0] >= 0 rejects InvalidBalance(""negative"")
}
");
        // Not short-circuited: the row is Z3's, never an Instant Verified.
        // Z3 reads no index, so it cannot prove the arrow: TRULIC3020.
        var vc = output.Results.Single(r => r.Claim == ModuleVcClaim.InvariantPreservation);
        Assert.Equal(VerificationState.Refused, vc.State);
        Assert.Equal(VcTier.Background, vc.Tier);
        var error = Assert.Single(output.Diagnostics, d => d.Code == DiagnosticCodes.UnprovenLanding);
        Assert.StartsWith("cannot prove that `Activate`'s `with { Balance: 0 }` is a valid Account: Z3 does not read `[Balance, 0][0] >= 0`",
            error.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // #399 case 2(c) — obligations touching a recursive envelope are refused
    // ------------------------------------------------------------------

    [Fact]
    public void InvariantPreservation_RecursiveEnvelope_IsRefused()
    {
        // Node<T> is a recursive generic envelope: it refers to itself through
        // `Option<Node<Integer>>`. The Finish transformer assigns State only,
        // disjoint from the checked field Count — so absent the recursive-envelope
        // guard this VC would silently close Verified(Instant). Because the encoder
        // maps the envelope to a single opaque uninterpreted sort that cannot model
        // the self-reference, the honest outcome is Refused, never Verified.
        var output = Run(@"
module Test.RecInvariant

union NodeState {
  Fresh
  Done
}

shape Node<T> {
  Value: T
  Next: Option<Node<Integer>>
  Count: Integer
  State: NodeState

  transitions on State {
    Finish {
      Fresh => Done
    }
  }

  check Count >= 0 rejects BadNode(""neg"")
}
");
        var invariantVcs = output.Results
            .Where(r => r.Claim == ModuleVcClaim.InvariantPreservation)
            .ToList();

        // Exactly one obligation (1 arrow x 1 check), and it is refused — not
        // silently verified.
        var vc = Assert.Single(invariantVcs);
        Assert.Equal(VerificationState.Refused, vc.State);
        Assert.Equal(VerificationFailureReason.RecursiveEnvelope, vc.Reason);
        Assert.Equal(VcTier.Instant, vc.Tier);
        Assert.Contains("Node", vc.Message);
        Assert.Equal(0, invariantVcs.Count(r => r.State == VerificationState.Verified));
    }

    [Fact]
    public void InvariantPreservation_NonRecursiveEnvelope_IsNotRefused()
    {
        // The same shape without the self-referential field is not a recursive
        // envelope, so the structural short-circuit fires as usual: the refusal
        // guard must not over-fire on a plain generic envelope.
        var output = Run(@"
module Test.NonRecInvariant

union NodeState {
  Fresh
  Done
}

shape Node<T> {
  Value: T
  Count: Integer
  State: NodeState

  transitions on State {
    Finish {
      Fresh => Done
    }
  }

  check Count >= 0 rejects BadNode(""neg"")
}
");
        var vc = output.Results.Single(r => r.Claim == ModuleVcClaim.InvariantPreservation);
        Assert.Equal(VerificationState.Verified, vc.State);
        Assert.NotEqual(VerificationState.Refused, vc.State);
    }

    // ------------------------------------------------------------------
    // #399 case 4 — a generic envelope's check contributes obligations ONCE
    // per declaration, not once per instantiation site
    // ------------------------------------------------------------------

    [Fact]
    public void InvariantPreservation_GenericEnvelope_ObligationsOncePerDeclaration()
    {
        // Page<T> declares one transformer arrow and one check → exactly one
        // invariant-preservation obligation. It is instantiated twice
        // (Page<Integer>, Page<Boolean>) at field sites; those instantiations must
        // contribute NO additional obligations. This pins the once-per-declaration
        // property that makes the parametric-check rule (case 1) sound: the proof
        // travels with the declaration, with T as one uninterpreted sort, not with
        // each usage site.
        var output = Run(@"
module Test.OnceInvariant

union LoadState {
  Idle
  Ready
}

shape Page<T> {
  Items: List<T>
  PageNumber: Integer
  State: LoadState

  transitions on State {
    Load {
      Idle => Ready
    }
  }

  check PageNumber >= 1 rejects BadPage(""num"")
}

shape SearchNumbers {
  Data: Page<Integer>
}

shape SearchFlags {
  Data: Page<Boolean>
}
");
        var invariantVcs = output.Results
            .Where(r => r.Claim == ModuleVcClaim.InvariantPreservation)
            .ToList();

        // One obligation, from the declaration alone — not multiplied by the two
        // instantiation sites.
        var vc = Assert.Single(invariantVcs);
        Assert.Equal("vc.invariant.Page.Load.0.0", vc.EntryName);
        Assert.Equal("Test.OnceInvariant.Page.Load", vc.TargetFunction);
    }

    /// <summary>
    /// A fact's arrow (#744) updates the record as a command's does, so it
    /// owes invariant preservation for each of the shape's checks (Codex
    /// round 3 class audit: the generator read commands only). A fact's
    /// obligation names its union, since two groups may name a variant alike.
    /// </summary>
    [Fact]
    public void InvariantPreservation_CoversAFactsArrows()
    {
        var output = Run(@"
module Test.FactInvariant

error WalletError {
  Bad
}

union Ev {
  Spent(N: Integer)
}

shape Wallet {
  Balance: Integer
  Label: String

  transitions {
    init { Balance: 0, Label: """" }
    Ev {
      Spent evt: _ => with { Balance: Balance - evt.N }
    }
  }

  check Balance >= 0 rejects WalletError.Bad
  check Label != ""x"" rejects WalletError.Bad
}
");
        var invariantVcs = output.Results
            .Where(r => r.Claim == ModuleVcClaim.InvariantPreservation)
            .OrderBy(r => r.EntryName, StringComparer.Ordinal)
            .Select(r => (r.EntryName, r.State, r.TargetFunction))
            .ToList();

        Assert.Equal(
            [
                ("vc.invariant.Wallet.Ev.Spent.0.0", VerificationState.Failed, "Test.FactInvariant.Wallet.Ev.Spent"),
                ("vc.invariant.Wallet.Ev.Spent.0.1", VerificationState.Verified, "Test.FactInvariant.Wallet.Ev.Spent"),
            ],
            invariantVcs);
    }
}
