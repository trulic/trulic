using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Branch-coverage focused tests for <see cref="SmtEncoder"/>. Each case
/// exercises a specific branch of the encoder — literal kinds, operator
/// branches, control-flow shapes, error paths — so a regression in any
/// single encoding rule surfaces as a single targeted failure.
///
/// All cases run through <see cref="ProofDischargeEngine"/> so the
/// refusal-then-encode pipeline is exercised end-to-end and we only see
/// <see cref="ProofDischargeEngine.Outcome"/> values.
/// </summary>
public class SmtEncoderTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var hir = EngineModules.Bind(TrulicParser.Parse(source));
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Forall.Length > 0);
        return ProofDischargeEngine.Discharge(fn.Forall[0], fn, hir);
    }

    [Theory]
    [InlineData("== n emits [Event.Done]", ProofDischargeEngine.Outcome.Refused)]
    [InlineData("== n emits []", ProofDischargeEngine.Outcome.Refused)]
    [InlineData("is n tagged [@PII]", ProofDischargeEngine.Outcome.Refused)]
    [InlineData("is n not tagged [@PII]", ProofDischargeEngine.Outcome.Refused)]
    [InlineData("== n", ProofDischargeEngine.Outcome.Verified)]
    public void EveryExpectation_MustBeEncoded(string clause, ProofDischargeEngine.Outcome expected)
    {
        var result = Discharge($$"""
            module Test.Events
            tag PII propagates redacts
            union Event { Done }
            contextual Notify(n: Integer): Integer
              using [Moment]
            {
              emit Event.Done
              return n
            }
            pure Keep(n: Integer): Integer
            {
              return n

              verify "value" forall (n) { (n) {{clause}} }
            }
            """);
        Assert.Equal(expected, result.Outcome);
    }

    [Theory]
    [InlineData("match it(n - 1) { _ => n > 0 }", ProofDischargeEngine.Outcome.Unverified)]
    [InlineData("n > 0 && it(n - 1) >= 0", ProofDischargeEngine.Outcome.Failed)]
    [InlineData("n == 0 || it(n - 1) >= 0", ProofDischargeEngine.Outcome.Verified)]
    public void NestedSubjectCallsInResultPatterns_RespectThePathGuard(string predicate, ProofDischargeEngine.Outcome expected)
    {
        var result = Discharge($$"""
            module Test.Pattern
            error E { Negative }
            pure Keep(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
            {
              return n

              verify "previous" forall (n) where n >= 0 {
                (n) is { {{predicate}} }
              }
            }
            """);
        Assert.Equal(expected, result.Outcome);
    }

    // ----------------------------------------------------------------------
    // Literal kinds: Integer, Decimal, Boolean
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_IntegerLiteral_Equality()
    {
        var r = Discharge(@"
module T

pure Zero(n: Integer): Integer
{
  return n

  verify ""zero is zero"" forall (n) where n == 0 {
    (n) == 0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_DivideByOne_PassesThroughEncoder()
    {
        // The refusal predicate accepts `/ 1` (its only allowed `/` case);
        // the encoder must agree, or proofs of identities like
        // `x / 1 == x` slip past the gate and surface as Unverified.
        var r = Discharge(@"
module T

pure Id(x: Decimal): Decimal
{
  return x

  verify ""divide by one is identity"" forall (x) {
    (x) == x / 1.0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void DivideByOne_OverInteger_ProducesDecimal_ResultSort()
    {
        // Trulic `/` always produces Decimal (§4.8.7), so `n / 1` where
        // `n: Integer` must encode as Real, not Int. Z3's arithmetic
        // operators auto-coerce Int → Real for `==` and `>=`, so the
        // bug the lift guards against doesn't currently surface as
        // Unverified for these comparison shapes — but the encoder
        // should still produce a Real-sorted result, since future
        // encoder paths (e.g. equality with an uninterpreted projection
        // of a Decimal-shaped member, where MkEq IS strict) will
        // depend on it. Pin the discharge with a Real-side comparison
        // so a future regression that drops the lift is caught here.
        var r = Discharge(@"
module T

pure Ratio(n: Integer): Decimal
{
  return n / 1

  verify ""at least a half"" forall (n) where n >= 1 {
    (n) >= 0.5
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // #364: member-projection range sort follows the declared field type.
    // ----------------------------------------------------------------------

    [Fact]
    public void DecimalField_NotInNameAllowList_FailsOverReals_NotSpuriousVerified()
    {
        // `Rate: Decimal` — its name isn't Total/Amount/Value, so the old
        // name heuristic encoded it as an unbounded Integer, over which
        // `2 * n == 1` has no solution and the false claim discharged as
        // Verified. With the declared type (Real), Rate = 0.5 is a witness,
        // so the proof must report Failed with a counter-example.
        var r = Discharge(@"
module T

shape Order {
  Rate: Decimal
}

pure DoubleRate(o: Order): Decimal
{
  return o.Rate * 2.0

  verify ""rate doubled is never one"" forall (o) {
    (o) != 1.0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void DecimalField_TrueOverReals_StaysVerified()
    {
        // The positive direction must still discharge over the Real field.
        // The claim reads the field without arithmetic: a Decimal sum or
        // product over it can need more digits than a Decimal holds, and that
        // claim is refused (#751).
        var r = Discharge(@"
module T

shape Order {
  Rate: Decimal
}

pure HalfRate(o: Order): Decimal
{
  return o.Rate

  verify ""a rate between zero and one is below one"" forall (o) where o.Rate > 0.0 && o.Rate < 1.0 {
    (o) < 1.0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Theory]
    [InlineData("Total")]
    [InlineData("Amount")]
    [InlineData("Value")]
    public void IntegerField_NamedTotalAmountOrValue_VerifiesOverIntegers(string fieldName)
    {
        var trueClaim = Discharge($$"""
            module T

            shape Order {
              {{fieldName}}: Integer
            }

            pure DoubleField(o: Order): Integer
            {
              return o.{{fieldName}} * 2

              verify "doubled integer is never one" forall (o) where o.{{fieldName}} >= -1000 && o.{{fieldName}} <= 1000 {
                (o) != 1
              }
            }
            """);
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, trueClaim.Outcome);

        var falseClaim = Discharge($$"""
            module T

            shape Order {
              {{fieldName}}: Integer
            }

            pure DoubleField(o: Order): Integer
            {
              return o.{{fieldName}} * 2

              verify "doubled integer is never two" forall (o) where o.{{fieldName}} >= -1000 && o.{{fieldName}} <= 1000 {
                (o) != 2
              }
            }
            """);
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, falseClaim.Outcome);
    }

    // ----------------------------------------------------------------------
    // #424: a wide counter-example reports how many bindings were omitted.
    // ----------------------------------------------------------------------

    [Fact]
    public void FailedProof_WithManyBindings_ReportsOmittedCount()
    {
        // Nine universally-quantified parameters → the SAT model carries more
        // than the eight-binding render cap, so the detail must say how many
        // were dropped instead of silently truncating.
        var r = Discharge(@"
module T

pure Sum9(a: Integer, b: Integer, c: Integer, d: Integer, e: Integer, f: Integer, g: Integer, h: Integer, i: Integer): Integer
{
  return a + b + c + d + e + f + g + h + i

  verify ""sum is always one"" forall (a, b, c, d, e, f, g, h, i) {
    (a, b, c, d, e, f, g, h, i) == 1
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
        Assert.Contains("more binding", r.Detail);
        // The structured witness is bounded to the same cap as the detail
        // string (8 shown + a visible "…" truncation marker), so a wide model
        // can't produce an unbounded LSP / diagnostic payload.
        Assert.NotNull(r.Witness);
        Assert.NotNull(r.Witness!.Fields);
        Assert.True(r.Witness.Fields!.Count <= 9);
        Assert.Contains("…", r.Witness.Fields.Keys);
        Assert.Contains("omitted", r.Witness.Fields["…"].PrimitiveValue);
    }

    [Fact]
    public void Callee_Does_Not_See_Caller_Forall_Bindings()
    {
        // Before lexical scoping was tightened, `EncodeCall` seeded the
        // callee's env from the caller's, so a callee referencing a name
        // that didn't exist in its own scope but did exist in the proof's
        // forall env would silently bind to that. Here `G`'s body
        // references `n`, which is *not* a parameter of `G` but *is* the
        // forall binding of the enclosing proof — the encoder must now
        // refuse this as `identifier n is not bound`, surfacing as
        // Unverified rather than a misleading Verified.
        var r = Discharge(@"
module T

pure G(y: Integer): Integer { return y + n }

pure F(n: Integer): Integer
{
  return G(n)

  verify ""leak"" forall (n) {
    (n) == G(n)
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
        Assert.Contains("n", r.Detail);
    }

    [Fact]
    public void Verifies_IntegerLiteral_LargerThanInt32_DoesNotOverflow()
    {
        // 3_000_000_000 exceeds int.MaxValue; an `int.Parse`-based encoder
        // would crash here. The encoder must route the raw text through
        // Z3's arbitrary-precision `Int` numeral instead.
        var r = Discharge(@"
module T

pure BigConst(n: Integer): Integer
{
  return n

  verify ""big literal"" forall (n) where n == 3000000000 {
    (n) == 3000000000
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_DecimalLiteral_InWhereClause()
    {
        var r = Discharge(@"
module T

pure Pass(x: Decimal): Decimal
{
  return x

  verify ""bounded"" forall (x) where x >= 0.0 {
    (x) >= 0.0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_BooleanLiteral_True()
    {
        var r = Discharge(@"
module T

pure AlwaysTrue(b: Boolean): Boolean
{
  return true

  verify ""or with true"" forall (b) {
    (b) == (b || true)
  }
}
");
        // (b) -> AlwaysTrue returns `true`; (true) == (b || true) is always true.
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_BooleanLiteral_False()
    {
        var r = Discharge(@"
module T

pure Not(b: Boolean): Boolean
{
  return !b

  verify ""not false is true"" forall (b) where b == false {
    (b) == true
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Binary operators: + - * == != < <= > >= && || and or
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_Subtraction_Identity()
    {
        var r = Discharge(@"
module T

pure SubZero(n: Integer): Integer
{
  return n - 0

  verify ""minus zero is identity"" forall (n) {
    (n) == n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_Multiplication_Commutes()
    {
        var r = Discharge(@"
module T

pure Mul(a: Integer, b: Integer): Integer
{
  return a * b

  verify ""mul commutes"" forall (a, b) where a >= -1000 && a <= 1000 && b >= -1000 && b <= 1000 {
    (a, b) == b * a
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_NotEqual()
    {
        var r = Discharge(@"
module T

pure Bump(n: Integer): Integer
{
  return n + 1

  verify ""successor is distinct"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) != n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_LessThan()
    {
        var r = Discharge(@"
module T

pure Bump(n: Integer): Integer
{
  return n + 1

  verify ""successor is greater"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) > n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_LessOrEqual_OnDecimal()
    {
        var r = Discharge(@"
module T

pure Cap(x: Decimal): Decimal
{
  return x

  verify ""cap never exceeds"" forall (x) where x >= 0.0 {
    (x) >= 0.0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_BooleanAnd()
    {
        var r = Discharge(@"
module T

pure Both(a: Boolean, b: Boolean): Boolean
{
  return a && b

  verify ""and commutes"" forall (a, b) {
    (a, b) == (b && a)
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_BooleanOr_PipePipe()
    {
        var r = Discharge(@"
module T

pure Either(a: Boolean, b: Boolean): Boolean
{
  return a || b

  verify ""or commutes"" forall (a, b) {
    (a, b) == (b || a)
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Unary operators
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_UnaryMinus_Involution()
    {
        var r = Discharge(@"
module T

pure DoubleNeg(n: Integer): Integer
{
  return -(-n)

  verify ""double negation is identity"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) == n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_LogicalNot()
    {
        var r = Discharge(@"
module T

pure NotNot(b: Boolean): Boolean
{
  return !(!b)

  verify ""double-not is identity"" forall (b) {
    (b) == b
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Control flow inside the encoded function body
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_IfStatement_WithThenElseBlocks()
    {
        var r = Discharge(@"
module T

pure Clamp(x: Integer): Integer
{
  if (x < 0) { return 0 } else { return x }

  verify ""clamp is non-negative"" forall (x) {
    (x) >= 0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_LetStatement_BindsValue()
    {
        var r = Discharge(@"
module T

pure DoublePlus(n: Integer): Integer
{
  let d = n + n
  return d

  verify ""double-via-let equals plus self"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) == n + n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_IfExpression_InProofRhs()
    {
        // `if` as an expression form is realised in the body via an
        // if-statement whose then/else blocks both end in a return.
        var r = Discharge(@"
module T

pure Abs(n: Integer): Integer
{
  if (n < 0) { return 0 - n } else { return n }

  verify ""abs is non-negative"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) >= 0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Call inlining (in-module callee with a body)
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_CallInlining_InModule()
    {
        var r = Discharge(@"
module T

pure Helper(n: Integer): Integer { return n + n }

pure Outer(n: Integer): Integer
{
  return Helper(n)

  verify ""outer matches helper"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) == n + n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Multi-assertion proofs hit MkAnd path (goals.Count > 1)
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_MultiAssertion_AllHold()
    {
        var r = Discharge(@"
module T

pure Identity(n: Integer): Integer
{
  return n

  verify ""identity holds for many cases"" forall (n) {
    (n) == n
    (n) >= n
    (n) <= n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Where-clause restriction — `where rate >= 0` should let a conditional
    // bound proof close.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_WhereClause_AsAssumption()
    {
        // The `where x >= 0` envelope makes the goal closable; without it
        // the negation has a witness at x = -1. This case exercises the
        // MkImplies branch in DischargeInternal.
        var r = Discharge(@"
module T

pure Pass(x: Integer): Integer
{
  return x

  verify ""non-negative input passes through unchanged"" forall (x) where x >= 0 {
    (x) >= 0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Failure path: a binding with no resolvable type surfaces as
    // Unverified at the encoder (refusal predicate doesn't catch it).
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnBindingWithNoResolvableType()
    {
        // `mystery` is not a parameter of the function and has no type
        // annotation — the encoder cannot pick a sort.
        var r = Discharge(@"
module T

pure Echo(n: Integer): Integer
{
  return n

  verify ""mystery is itself"" forall (mystery) {
    (n) == n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // An ordering the tier cannot state is a REFUSAL, whatever name the operand
    // wears (#908). `<` asks for an ordering, and this tier orders arithmetic
    // terms only, so a term of any other sort carries no ordering here. The
    // answer is the property, so a new uninterpreted name cannot take the
    // arithmetic path in silence. Which types the LANGUAGE orders is a separate
    // rule with a separate owner — `ScalarArithmeticAnalyzer` rejects the
    // `Boolean` program below with TRULIC2117 before any obligation is built,
    // and this route reaches the encoder with no analyzer in the path.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refused_WhenComparisonOnNonArithmetic()
    {
        var r = Discharge(@"
module T

pure Echo(b: Boolean): Boolean
{
  return b

  verify ""boolean less"" forall (b) {
    (b) < b
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.RefusedOperator, r.Reason);
    }

    // ----------------------------------------------------------------------
    // §3.1.2 gives a `String` an ordering, so no analyzer refuses this program
    // and it is the tier that must answer. ADR-0028 keeps the name on the
    // uninterpreted family, so the tier cannot state the ordering: `Refused`, a
    // warning, rather than `Unverified` failing the build on a correct program.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refused_WhenComparisonOnAnUninterpretedSort()
    {
        var r = Discharge(@"
module T

pure Echo(s: String): String
{
  return s

  verify ""string less"" forall (s) {
    (s) < s
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.RefusedOperator, r.Reason);
    }

    // ----------------------------------------------------------------------
    // ToArith failure: arithmetic operator applied to a non-arithmetic value.
    // The control for the two rows above: ordering and arithmetic are separate
    // questions, and only the ordering one moved to the property (#908). This
    // row goes red if the arithmetic decline widens with it.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_WhenArithmeticOperatorOnBoolean()
    {
        // The proof body does `b + b` — encoder hits ToArith failure on
        // the boolean operand.
        var r = Discharge(@"
module T

pure F(b: Boolean): Boolean
{
  return b

  verify ""bad"" forall (b) {
    (b) == (b + b)
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Failure path: arity mismatch between assertion tuple and function
    // parameters surfaces as Unverified.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnAssertionArityMismatch()
    {
        var r = Discharge(@"
module T

pure Pair(a: Integer, b: Integer): Integer
{
  return a + b

  verify ""one input but pair has two"" forall (a) {
    (a) == a
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Counter-example rendering: failure details are non-empty.
    // ----------------------------------------------------------------------

    [Fact]
    public void FailedProof_IncludesCounterExampleDetails()
    {
        var r = Discharge(@"
module T

pure Bump(n: Integer): Integer
{
  return n + 1

  verify ""successor equals self"" forall (n) {
    (n) == n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
        Assert.NotNull(r.Detail);
        Assert.Contains("counter-example", r.Detail!);
    }

    // ----------------------------------------------------------------------
    // #482: a failed proof identifies which assertion row was disproven,
    // carries the ProofDisproven reason, and attaches a structured witness
    // that WitnessPrettyPrinter can render (rather than a raw Z3 model string).
    // ----------------------------------------------------------------------

    [Fact]
    public void FailedProof_NamesTheDisprovenRow()
    {
        // Row 1 holds (5 == 5), row 2 is false (5 == 6) under `where n == 5`,
        // so the conjoined goal fails on the second row — which must be named
        // rather than reporting a bare model.
        var r = Discharge(@"
module T

pure Echo(n: Integer): Integer
{
  return n

  verify ""rows"" forall (n) where n == 5 {
    (n) == 5
    (n) == 6
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
        Assert.Contains("row 2", r.Detail);
        Assert.Equal(VerificationFailureReason.ProofDisproven, r.Reason);
    }

    [Fact]
    public void FailedProof_AttachesRenderableWitness()
    {
        // `n + n != 4` is false only at n = 2, so the SAT model must bind `n` —
        // giving a named witness (unlike a tautologically-false claim, which
        // assigns nothing).
        var r = Discharge(@"
module T

pure Double(n: Integer): Integer
{
  return n + n

  verify ""double is never four"" forall (n) {
    (n) != 4
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
        Assert.Contains("row 1", r.Detail);
        Assert.NotNull(r.Witness);
        Assert.Equal(WitnessKind.Shape, r.Witness!.Kind);
        Assert.NotNull(r.Witness.Fields);
        Assert.Contains("n", r.Witness.Fields!.Keys);
        // The structured witness renders through the shared pretty-printer —
        // the path #482 flagged as existing but unused for proof failures.
        var rendered = WitnessPrettyPrinter.Format(r.Witness);
        Assert.Contains("n:", rendered);
    }

    // ----------------------------------------------------------------------
    // Empty-assertion proof: encoder builds MkTrue for the goal conjunction
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_ProofWithSingleAssertion()
    {
        // Single assertion → encoder takes the `goals[0]` branch rather than
        // the MkAnd branch.
        var r = Discharge(@"
module T

pure Id(n: Integer): Integer
{
  return n

  verify ""identity"" forall (n) {
    (n) == n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Decimal literal — fractional form (other than 1.0) — exercises the
    // MkNumeral path.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_DecimalFractionalLiteral()
    {
        var r = Discharge(@"
module T

pure Add(x: Decimal): Decimal
{
  return x + 0.5

  verify ""adding zero point five"" forall (x) where x == 0.0 {
    (x) == 0.5
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Member access / projection — the encoder routes Cart.Total through
    // an uninterpreted function `Field_Total(c)` with Real range; reuse
    // also caches the FuncDecl on the second access in the same proof.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_MemberAccess_OnParameter_Total()
    {
        // `Total` maps to RealSort range — exercises the Total/Amount/Value
        // arm of EncodeProjection's range-sort switch.
        var r = Discharge(@"
module T

shape Cart {
  Total: Decimal
}

pure GetTotal(c: Cart): Decimal
{
  return c.Total

  verify ""getter is projection"" forall (c) {
    (c) == c.Total
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_MemberAccess_OnParameter_OtherName()
    {
        // A member name outside Total/Amount/Value falls through to the
        // IntSort range — exercises the default arm of the switch.
        var r = Discharge(@"
module T

shape Cart {
  Count: Integer
}

pure GetCount(c: Cart): Integer
{
  return c.Count

  verify ""getter is projection"" forall (c) {
    (c) == c.Count
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void MemberAccess_Same_Name_Distinct_Sorts_Encodes_Cleanly()
    {
        // `Cart.Total` and `Bundle.Total` both expose a member named
        // `Total`, but on different uninterpreted sorts. Before the
        // projection cache was keyed by `(sort, member)`, the encoder
        // reused the first FuncDecl's domain sort and `MkApp` threw a
        // Z3 sort-mismatch on the second access, surfacing as
        // Unverified ("Z3 reported error: ...").
        var r = Discharge(@"
module T

shape Cart {
  Total: Decimal
}

shape Bundle {
  Total: Decimal
}

pure SameTotal(c: Cart, b: Bundle): Boolean
{
  return c.Total == b.Total

  verify ""identity under both projections"" forall (c, b) where c.Total == b.Total {
    (c, b) == true
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_MemberAccess_Cached_OnSecondUse()
    {
        // Two accesses to the same member in the same proof must reuse the
        // cached FuncDecl — exercises the `_projections.TryGetValue` hit
        // path of EncodeProjection. The field is an Integer: a Decimal sum
        // over a field can need more digits than a Decimal holds, and that
        // claim is refused before any projection is read twice (#751). The
        // `where` bound is ADR-0009's: the sum throws near the top of the
        // range (#910).
        var r = Discharge(@"
module T

shape Cart {
  Total: Integer
}

pure Twice(c: Cart): Integer
{
  return c.Total + c.Total

  verify ""twice the projection"" forall (c) where c.Total >= -1000 && c.Total <= 1000 {
    (c) == c.Total + c.Total
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Type alias — module declares a `type Rate: Decimal` and the encoder
    // resolves the alias to its base sort.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_TypeAlias_ResolvesToBaseSort()
    {
        var r = Discharge(@"
module T

type Rate: Decimal

pure Pass(r: Rate): Rate
{
  return r

  verify ""rate identity"" forall (r) {
    (r) == r
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Where-clause that does not encode as Boolean — the encoder throws
    // `EncoderUnknownException` and the discharge engine reports Unverified.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_WhenWhereClauseIsArithmetic()
    {
        // `where n + 1` is an arithmetic expression, not a Boolean.
        var r = Discharge(@"
module T

pure Echo(n: Integer): Integer
{
  return n

  verify ""bogus where"" forall (n) where n + 1 {
    (n) == n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Call to a function not in the module reaches the encoder when the
    // refusal predicate misses it — but refusal does catch extern, so we
    // need to construct a path where an in-module helper has the wrong
    // arity to trigger EncodeCall's arity-mismatch branch.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnExternCalleeReachedInProofBody()
    {
        // Calling an in-module function with the wrong number of args
        // would normally surface as a semantic error, but a hand-rolled
        // proof body referencing the call directly drives the encoder's
        // arity-mismatch error path.
        var r = Discharge(@"
module T

pure Echo(n: Integer): Integer { return n }

pure F(a: Integer): Integer
{
  return a

  verify ""too many args"" forall (a) {
    (a) == Echo(a, a)
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Comparison `<` and `<=` in the assertion expectation — exercises
    // L225 / L226 branches of BuildComparison.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_LessThan_InExpectation()
    {
        var r = Discharge(@"
module T

pure Dec(n: Integer): Integer
{
  return n - 1

  verify ""predecessor is less"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) < n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_LessOrEqual_InExpectation()
    {
        var r = Discharge(@"
module T

pure Id(n: Integer): Integer
{
  return n

  verify ""id is le itself"" forall (n) {
    (n) <= n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Boolean operator coverage in the proof body: `&&`, `||` operands need
    // to be Boolean — when one isn't we route through ToBool's throw.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_BooleanAndOnNonBoolean()
    {
        var r = Discharge(@"
module T

pure F(n: Integer): Boolean
{
  return n == n

  verify ""bad and"" forall (n) {
    (n) == (n && n)
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // `Discharge` is callable repeatedly on the same encoder instance, but
    // public API uses `using` so Dispose is exercised by all tests. Add a
    // direct call to make the dispose path visible to coverage.
    // ----------------------------------------------------------------------

    [Fact]
    public void Encoder_CanBeDisposedDirectly()
    {
        var module = TrulicParser.Parse(@"
module T

pure Id(n: Integer): Integer
{
  return n

  verify ""x"" forall (n) {
    (n) == n
  }
}
");
        var hir = EngineModules.Bind(module);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single();
        using var encoder = new SmtEncoder(fn, hir);
        Assert.NotNull(encoder.Context);
        var result = encoder.Discharge(fn.Forall[0]);
        Assert.Equal(SmtEncoder.DischargeStatus.Verified, result.Status);
    }

    // ----------------------------------------------------------------------
    // IfExpr in the function body — `if (c) { e1 } else { e2 }` is the
    // expression form (distinct from the IfStatement form). The encoder's
    // Encode switch's IfExpr branch handles it.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_IfExpression_InFunctionBody()
    {
        var r = Discharge(@"
module T

pure Abs(n: Integer): Integer
{
  return n < 0 ? 0 - n : n

  verify ""abs is non-negative"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) >= 0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Comparison `==` between two boolean expressions hits MkEq on non-arith
    // — exercises the early-return at L218 of BuildComparison and the L364
    // MkEq path of EncodeBinary.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_BooleanEquality_OnIdentifierExpression()
    {
        var r = Discharge(@"
module T

pure Idem(b: Boolean): Boolean
{
  return b

  verify ""eq"" forall (b) {
    (b) == b
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Multi-assertion exercises MkAnd of multiple goals (L153).
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_FourAssertions_BuildAndChain()
    {
        var r = Discharge(@"
module T

pure F(n: Integer): Integer
{
  return n

  verify ""multiple"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) == n
    (n) >= n
    (n) <= n
    (n) != n + 1
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Multiple FunctionDecls in the module — the constructor's
    // GroupBy/ToDictionary path is exercised with more than one entry.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_AcrossMultipleFunctionsInModule()
    {
        var r = Discharge(@"
module T

pure Identity(n: Integer): Integer { return n }
pure DoubleIt(n: Integer): Integer { return n + n }

pure Wrapper(n: Integer): Integer
{
  return DoubleIt(n)

  verify ""wrapper"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) == n + n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Binary operators inside the where-clause and assertion inputs route
    // through `Encode`'s `EncodeBinary`, distinct from `BuildComparison`.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_NotEqual_InWhereClause()
    {
        var r = Discharge(@"
module T

pure Pass(n: Integer): Integer
{
  return n

  verify ""non-zero passes through"" forall (n) where n != 0 {
    (n) == n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_LessThan_InWhereClause()
    {
        var r = Discharge(@"
module T

pure Pass(n: Integer): Integer
{
  return n

  verify ""negative inputs"" forall (n) where n < 0 {
    (n) == n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_LessOrEqual_InWhereClause()
    {
        var r = Discharge(@"
module T

pure Pass(n: Integer): Integer
{
  return n

  verify ""bounded above"" forall (n) where n <= 0 {
    (n) <= 0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_Greater_InWhereClause()
    {
        var r = Discharge(@"
module T

pure Pass(n: Integer): Integer
{
  return n

  verify ""positive inputs"" forall (n) where n > 0 {
    (n) > 0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_AndWhereClause()
    {
        var r = Discharge(@"
module T

pure Pass(a: Integer, b: Integer): Integer
{
  return a + b

  verify ""both bounded"" forall (a, b) where a >= 0 && a <= 1000000000 && b >= 0 && b <= 1000000000 {
    (a, b) >= 0
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_OrWhereClause()
    {
        var r = Discharge(@"
module T

pure Pass(n: Integer): Integer
{
  return n

  verify ""partition"" forall (n) where n >= 0 || n < 0 {
    (n) == n
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Decimal numerals other than 1.0 in proof bodies — exercises the
    // MkNumeral path in EncodeLiteral.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_DecimalNumeral_HalfInProofRhs()
    {
        var r = Discharge(@"
module T

pure Pass(x: Decimal): Decimal
{
  return x

  verify ""half"" forall (x) where x == 0.5 {
    (x) == 0.5
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Encoded function call inlining via a qualified-name target. The
    // encoder's `EncodeCall` recognises both Identifier and Qualified call
    // targets; a call to an in-module function via its qualified name
    // (here, the bare name still resolves) exercises the
    // QualifiedIdentifierExpr arm.
    // ----------------------------------------------------------------------

    // ----------------------------------------------------------------------
    // Encoder's empty assertion list — the `goals.Count == 0` branch
    // produces an always-true conjunction. Cannot be reached through normal
    // Trulic source (the parser requires at least one assertion in a proof
    // block) so this is exercised via a direct AST.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_EmptyAssertionList_ProducesMkTrue()
    {
        var module = TrulicParser.Parse(@"
module T

pure Id(n: Integer): Integer
{
  return n

  verify ""one row"" forall (n) {
    (n) == n
  }
}
");
        var hir = EngineModules.Bind(module);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single();
        // Clone the proof with no assertions, exercising the goals.Count==0
        // branch of DischargeInternal.
        var emptyProof = fn.Forall[0] with { Rows = System.Collections.Immutable.ImmutableArray<BoundVerifyRow>.Empty };

        using var encoder = new SmtEncoder(fn, hir);
        var result = encoder.Discharge(emptyProof);
        Assert.Equal(SmtEncoder.DischargeStatus.Verified, result.Status);
    }

    [Fact]
    public void Verifies_CallInlining_NestedCalls()
    {
        // Helper -> Inner -> outer chain. The encoder inlines twice, hitting
        // the call path multiple times in the same Discharge.
        var r = Discharge(@"
module T

pure Inner(n: Integer): Integer { return n + 1 }
pure Outer(n: Integer): Integer { return Inner(n) + Inner(n) }

pure Wrap(n: Integer): Integer
{
  return Outer(n)

  verify ""wrap"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) == n + n + 2
  }
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }
}
