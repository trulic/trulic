using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The <c>match</c> encoding in <see cref="SmtExprEncoder"/> (#897): a match in
/// an encoded position states its arms instead of refusing.
/// </summary>
/// <remarks>
/// <para>Each case runs a whole module through <see cref="VerifyRunner"/>, the
/// path <c>trulic compile</c> takes, and asserts the fixture is analysis-clean
/// before reading a verdict — a module that does not compile would report no
/// verdict at all and every assertion below would pass over nothing.</para>
/// <para>The soundness pin is separate and reads the axioms themselves, because
/// the defect it guards against does not show as a refusal: it shows as an
/// uninhabited type reporting INHABITED, which is a <c>Verified</c> row that
/// looks exactly like a correct one.</para>
/// </remarks>
public class MatchEncodingTests
{
    [Theory]
    [InlineData("Apply(m, n)")]
    [InlineData("Apply(p: n, base: m)")]
    public void TheProofChecksOnlyTheValueAtAnAliasParameter(string call)
    {
        var run = Verify($$"""
            module Check.Call
            error PctError { TooHigh }
            type Pct: Integer
              check value <= 100 rejects PctError.TooHigh
            private pure Apply(base: Integer, p: Pct): Integer { return base + p }
            pure Use(n: Integer, m: Integer): Integer {
              return n <= 100 ? {{call}} : 0
              verify "bound" {
                (n: 100, m: 1) == 101
                (n: 101, m: 1) == 0
              }
            }
            """);
        var landing = Assert.Single(run.Results, r => r.Claim == ModuleVcClaim.AliasLanding);
        Assert.Equal(VerificationState.Verified, landing.State);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == "TRULIC3020");
    }

    [Theory]
    [InlineData("Pick(n, 0)")]
    [InlineData("Pick(other: 0, selected: n)")]
    public void TheProofBindsEachInputToItsParameter(string call)
    {
        var run = Verify($$"""
            module Check.Call
            private pure Pick(selected: Integer, other: Integer): Integer { return selected }
            pure Identity(n: Integer): Integer {
              return {{call}}
              verify "rows" { (2) == 2 }
              verify "law" forall (n) { assert it(n) == n }
            }
            """);
        var claim = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal((VerificationState.Verified, false), (claim.State, claim.SampledCases is not null));
    }

    [Fact]
    public void AClaimThatCallsAFoldThroughAHelperCanOnlyPassBySample()
    {
        var run = Verify("""
            module Check.Depth
            union Tree { Leaf, More(Child: Tree) }
            private pure Depth(tree: Tree): Integer {
              return fold tree { Leaf => 1, More(n) => n + 1 }
            }
            pure Count(tree: Tree): Integer {
              return Depth(tree)
              verify "one" { (Leaf) == 1 }
              verify "positive" forall (tree) { (tree) >= 1 }
              verify "too small" forall (tree) { (tree) == 1 }
            }
            """);
        var claims = run.Results.Where(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal([(VerificationState.Verified, true), (VerificationState.Failed, true)],
            claims.Select(c => (c.State, c.SampledCases > 0)));
    }

    // ---- through the real pipeline -----------------------------------------

    /// <summary>A match over a scalar subject with a literal arm discharges.</summary>
    [Fact]
    public void AMatchOverAScalar_WithALiteralArm_Discharges()
    {
        var run = Verify(
            "module Match.Scalar\n\n"
            + "shape Pair {\n"
            + "  A: Integer\n"
            + "  B: Integer\n"
            + "  check (match A {\n"
            + "    0 => true\n"
            + "    _ => B > 0\n"
            + "  }) rejects \"a non-zero A needs a positive B\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Pair");
        Assert.Equal(VerificationState.Verified, result.State);
    }

    [Theory]
    [InlineData("(n) == (n == -1 ? 5 : 7)", VerificationState.Verified)]
    [InlineData("(n) == 7", VerificationState.Failed)]
    public void ANegativeLiteralPattern_IsEncodedAsTheValueItNames(
        string claim, VerificationState expected)
    {
        var run = Verify($$"""
            module Match.NegativeLiteral

            pure Pick(n: Integer): Integer
            {
              return match n {
                -1 => 5
                _ => 7
              }

              verify "the negative arm" { (-1) == 5 }
              verify "the literal pattern" forall (n) {
                {{claim}}
              }
            }
            """);

        var result = Assert.Single(run.Results, r =>
            r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal(expected, result.State);
    }

    [Fact]
    public void ADoubleNegativeLiteralPattern_IsRefusedBeforeVerification()
    {
        var run = Verify("""
            module Match.DoubleNegative
            pure Pick(n: Integer): Integer
            {
              return match n {
                -(-1) => 1
                _ => 0
              };

              verify "one" { (1) == 1 }
              verify "all" forall (n) { (n) == 1 }
            }
            """);

        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnexpectedToken, diagnostic.Code);
        Assert.Contains("signed numeric literal pattern", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(new SourceLocation(5, 5), diagnostic.Location);
        Assert.Empty(run.Results);
    }

    [Fact]
    public void AParenthesizedSignedLiteralPattern_IsEncodedAsTheValueItNames()
    {
        var run = Verify("""
            module Match.ParenthesizedSignedLiteral
            pure Pick(n: Integer): Integer
            {
              return match n {
                -(1) => 5
                _ => 7
              }

              verify "both arms" {
                (-1) == 5
                (0) == 7
              }
              verify "the literal pattern" forall (n) {
                (n) == (n == -1 ? 5 : 7)
              }
            }
            """);

        var result = Assert.Single(run.Results, r =>
            r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, result.State);
    }

    /// <summary>
    /// A match over a union whose arm reads its payload discharges, and the
    /// payload's value is what the arm's body reasons about.
    /// </summary>
    [Fact]
    public void AMatchOverAUnion_WithAPayloadArm_ReadsThePayload()
    {
        var run = Verify(
            "module Match.Payload\n\n"
            + "union Shape {\n"
            + "  Circle(Radius: Integer)\n"
            + "  Point\n"
            + "}\n\n"
            + "shape Box {\n"
            + "  Content: Shape\n"
            + "  check match Content {\n"
            + "    Circle(r) => r >= 0\n"
            + "    _ => true\n"
            + "  } rejects \"a circle radius is not negative\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Box");
        Assert.Equal(VerificationState.Verified, result.State);
    }

    /// <summary>
    /// The differential half: the same shape narrowed so only an impossible
    /// payload satisfies it reports <c>Failed</c>, so the arm's body is really
    /// read rather than waved through.
    /// </summary>
    /// <remarks>
    /// <c>Verified</c> on a newly-typed obligation may mean "typed", not
    /// "proved" (docs/agents/testing.md), so the pair above and here is what
    /// separates the two.
    /// </remarks>
    [Fact]
    public void AMatchOverAUnion_WhoseArmCannotHold_Fails()
    {
        var run = Verify(
            "module Match.Impossible\n\n"
            + "union Shape {\n"
            + "  Circle(Radius: Integer)\n"
            + "}\n\n"
            + "shape Box {\n"
            + "  Content: Shape\n"
            + "  check match Content {\n"
            + "    Circle(r) => r > 0 && r < 0\n"
            + "  } rejects \"impossible\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Box");
        Assert.Equal(VerificationState.Failed, result.State);
    }

    private const string Card = "Card { Number: 1 }";

    private const string Pay =
        "shape Card {\n"
        + "  Number: Integer\n"
        + "}\n\n"
        + "shape Invoice {\n"
        + "  Total: Integer\n"
        + "}\n\n"
        + "union Pay(Card, Invoice)\n\n";

    /// <summary>
    /// A type case is a constructor of the union's sort (#1241, D8): the value
    /// a <c>Card c</c> arm binds is the card the union holds, so the arm reads
    /// its fields, and a check one card satisfies holds.
    /// </summary>
    [Fact]
    public void ATypeCaseArm_BindsTheValueTheUnionHolds()
    {
        var run = Verify(
            "module Match.TypeCase\n\n" + Pay
            + "shape Box {\n"
            + "  Content: Pay\n"
            + "  check match Content {\n"
            + "    Card c => c.Number > 5\n"
            + "    Invoice => false\n"
            + "  } rejects \"a card above five\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Box");
        Assert.Equal(VerificationState.Verified, result.State);
    }

    /// <summary>The differential half: no card satisfies the bound arm, and
    /// the other case is refused, so the check has no value.</summary>
    [Fact]
    public void ATypeCaseArm_WhoseValueCannotHold_Fails()
    {
        var run = Verify(
            "module Match.TypeCaseImpossible\n\n" + Pay
            + "shape Box {\n"
            + "  Content: Pay\n"
            + "  check match Content {\n"
            + "    Card c => c.Number > 0 && c.Number < 0\n"
            + "    Invoice => false\n"
            + "  } rejects \"impossible\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Box");
        Assert.Equal(VerificationState.Failed, result.State);
    }

    /// <summary>A type case destructures through its type's fields.</summary>
    [Fact]
    public void ATypeCaseDestructure_ReadsTheFieldsOfTheValueItHolds()
    {
        var holds = Verify(
            "module Match.TypeCaseFields\n\n" + Pay
            + "shape Box {\n"
            + "  Content: Pay\n"
            + "  check match Content {\n"
            + "    Card { Number: n } => n > 5\n"
            + "    Invoice { Total: t } => t < 0\n"
            + "  } rejects \"either case\"\n"
            + "}\n");
        var cannot = Verify(
            "module Match.TypeCaseFieldsImpossible\n\n" + Pay
            + "shape Box {\n"
            + "  Content: Pay\n"
            + "  check match Content {\n"
            + "    Card { Number: n } => n > 0 && n < 0\n"
            + "    Invoice { Total: t } => t > 0 && t < 0\n"
            + "  } rejects \"impossible\"\n"
            + "}\n");

        Assert.Equal(VerificationState.Verified, Assert.Single(holds.Results, r => r.EntryName == "vc.check.Box").State);
        Assert.Equal(VerificationState.Failed, Assert.Single(cannot.Results, r => r.EntryName == "vc.check.Box").State);
    }

    /// <summary>
    /// A type case's named payload, field by field: a wildcard field binds
    /// nothing, a case that binds and destructures binds the value it holds
    /// and reads its field from that value, and a literal field is a form
    /// this tier does not encode, so it refuses naming the form rather than
    /// matching too often.
    /// </summary>
    [Theory]
    [InlineData("Card { Number: _ } => true", VerificationState.Verified, null)]
    [InlineData("Card c { Number: n } => c.Number == n && n > 5", VerificationState.Verified, null)]
    [InlineData("Card { Number: 5 } => true\n    Card => false", VerificationState.Refused, "match arm payload pattern `5`")]
    public void ATypeCasesNamedPayload_IsReadFieldByField(string arm, VerificationState state, string? refusal)
    {
        var run = Verify(
            "module Match.TypeCasePayload\n\n" + Pay
            + "shape Box {\n"
            + "  Content: Pay\n"
            + "  check match Content {\n"
            + $"    {arm}\n"
            + "    Invoice => false\n"
            + "  } rejects \"a card\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Box");
        Assert.True(result.State == state, $"{result.State}: {result.Message}");
        if (refusal is not null)
            Assert.Contains(refusal, result.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A value of a case type at a slot of the union is the case's
    /// constructor applied to it (#1241, D8): a call that passes a card where
    /// the union is expected matches the card's arm and reads that card, so
    /// a claim over every card is proved, and a wrong one is disproved.
    /// </summary>
    [Theory]
    [InlineData("card.Number", VerificationState.Verified)]
    [InlineData("card.Number + 1", VerificationState.Failed)]
    public void AValueAtATypeCaseSlot_IsThatCase_HoldingTheValue(string expected, VerificationState state)
    {
        var run = Verify("module Match.CaseSlot\n\n" + Pay
            + "pure Amount(p: Pay): Integer\n"
            + "{\n"
            + "  return match p {\n"
            + "    Card c => c.Number\n"
            + "    Invoice i => i.Total\n"
            + "  };\n"
            + "\n"
            + "  verify \"a card\" {\n"
            + "    (Card { Number: 2 }) == 2\n"
            + "    (Invoice { Total: 7 }) == 7\n"
            + "  }\n"
            + "}\n\n"
            + "pure CardAmount(card: Card): Integer\n"
            + "{\n"
            + "  return Amount(card);\n"
            + "\n"
            + "  verify \"one card\" {\n"
            + "    (Card { Number: 3 }) == 3\n"
            + "  }\n"
            + "  verify \"every card\" forall (card) {\n"
            + $"    (card) == {expected}\n"
            + "  }\n"
            + "}\n");

        var claim = run.Results.Where(r => r.EntryName.Contains("CardAmount", StringComparison.Ordinal)
            && r.EntryName.Contains("every", StringComparison.OrdinalIgnoreCase)).ToList();
        var result = Assert.Single(claim);
        Assert.True(result.State == state,
            $"{result.State}: {result.Message}\n" + string.Join("\n", run.Results.Select(r => r.EntryName)));
    }

    /// <summary>
    /// Two values of a union with type cases are equal when they are the same
    /// case holding equal values (#1241, D8, §3.7.5), not merely the same
    /// case: a type case carries a value, so it is not payload-free. A claim
    /// that any two values are equal is disproved, even over a union of one
    /// case (<c>union Only(Integer)</c>, where every value is the same case
    /// and reading only the case proved it), a reflexive one is proved,
    /// and equality of the values the union is built from is equality of the
    /// unions. A held type whose equality the solver cannot state refuses
    /// rather than proves.
    /// </summary>
    [Theory]
    [InlineData("union Only(Integer)\n\n", "Only", "1", "(a, b) == true", VerificationState.Failed)]
    [InlineData("union Only(Integer)\n\n", "Only", "1", "(a, a) == true", VerificationState.Verified)]
    [InlineData(Pay + "union Lone(Card)\n\n", "Lone", Card, "(a, b) == true", VerificationState.Failed)]
    [InlineData("union Held(Integer, String)\n\n", "Held", "1", "(a, b) == true", VerificationState.Failed)]
    [InlineData("union Held(Integer, String)\n\n", "Held", "1", "(a, a) == true", VerificationState.Verified)]
    [InlineData(Pay, "Pay", Card, "(a, b) == true", VerificationState.Failed)]
    [InlineData(Pay, "Pay", Card, "(a, a) == true", VerificationState.Verified)]
    [InlineData(Pay + "union Tender(Card) {\n  Cash\n}\n\n", "Tender", Card, "(a, b) == true", VerificationState.Failed)]
    [InlineData(Pay + "union Tender(Card) {\n  Cash\n}\n\n", "Tender", Card, "(a, a) == true", VerificationState.Verified)]
    public void EqualityOverTypeCases_ComparesTheValuesHeld(
        string declarations, string union, string value, string claim, VerificationState state)
    {
        var run = Verify("module Match.CaseEquality\n\n" + declarations
            + $"pure Same(a: {union}, b: {union}): Boolean\n"
            + "{\n"
            + "  return a == b;\n"
            + "\n"
            + $"  verify \"one value\" {{\n    ({value}, {value}) == true\n  }}\n"
            + "  verify \"every pair\" forall (a, b) {\n"
            + $"    {claim}\n"
            + "  }\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName.Contains("every", StringComparison.OrdinalIgnoreCase));
        Assert.True(result.State == state, $"{result.State}: {result.Message}");
    }

    /// <summary>
    /// Equality of two integers is equality of the unions built from them:
    /// the claim holds only if the comparison reads the values held.
    /// </summary>
    [Fact]
    public void EqualityOfTheValuesHeld_IsEqualityOfTheUnions()
    {
        var run = Verify("module Match.CaseEqualityBuilt\n\n"
            + "union Held(Integer, String)\n\n"
            + "pure Same(a: Held, b: Held): Boolean\n"
            + "{\n"
            + "  return a == b;\n"
            + "\n"
            + "  verify \"one value\" {\n    (1, 1) == true\n  }\n"
            + "}\n\n"
            + "pure SameNumber(x: Integer, y: Integer): Boolean\n"
            + "{\n"
            + "  return Same(x, y);\n"
            + "\n"
            + "  verify \"one pair\" {\n    (1, 2) == false\n  }\n"
            + "  verify \"every pair\" forall (x, y) {\n"
            + "    (x, y) == (x == y)\n"
            + "  }\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName.Contains("SameNumber", StringComparison.Ordinal)
            && r.EntryName.Contains("every", StringComparison.OrdinalIgnoreCase));
        Assert.True(result.State == VerificationState.Verified, $"{result.State}: {result.Message}");
    }

    // The solver cannot prove equality from the case name alone. Only the finite type admits a sample.
    [Theory]
    [InlineData(
        "union Inner {\n  Num(Values: List<Integer>)\n}\n\nunion Outer(Inner)\n\n",
        "Inner.Num([1])",
        VerificationState.Failed)]
    [InlineData(
        "shape Node {\n  Next: Outer\n}\n\nunion Outer(Node) {\n  End\n}\n\n",
        "Outer.End",
        VerificationState.Refused)]
    public void EqualityOverATypeCaseWithoutAnExpressibleEquality_CannotProveTheClaim(
        string declarations, string value, VerificationState expected)
    {
        var run = Verify("module Match.CaseEqualityOpaque\n\n" + declarations
            + "pure Same(a: Outer, b: Outer): Boolean\n"
            + "{\n"
            + "  return a == b;\n"
            + "\n"
            + $"  verify \"one value\" {{\n    ({value}, {value}) == true\n  }}\n"
            + "  verify \"every pair\" forall (a, b) {\n"
            + "    (a, b) == true\n"
            + "  }\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName.Contains("every", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(expected, result.State);
        if (expected == VerificationState.Refused)
            Assert.Contains("`Outer` transitively contains itself", result.Message, StringComparison.Ordinal);
        else
        {
            Assert.Equal(2, result.SampledCases);
            Assert.StartsWith("counter-example at case 1: a = Inner(Num(", result.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>A `reject` arm of a statement `match` leaves the claim's domain, as a `reject` in an `if` does.</summary>
    [Theory]
    [InlineData("(n) == 1", VerificationState.Verified)]
    [InlineData("(n) == 2", VerificationState.Failed)]
    public void ARejectArmOfAStatementMatch_LeavesTheDomain(string claim, VerificationState expected)
    {
        var run = Verify($$"""
            module Match.RejectArm

            error Fault { Neg }

            pure Pick(n: Integer): Integer rejects Fault
            {
              match n > 0 {
                true => return 1
                false => reject Fault.Neg
              }

              verify "rows" {
                (1) == 1
                (-1) rejects Fault.Neg
              }
              verify "claim" forall (n) {
                {{claim}}
              }
            }
            """);

        var result = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal(expected, result.State);
    }

    /// <summary>A rejection's payload runs before the path leaves, so Z3 proves no claim over a payload it cannot
    /// read, in a `match` arm and in an `if` alike. It refuses the claim, and the sampler answers it.</summary>
    [Theory]
    [InlineData("match n {\n    0 => reject Fault.Bad([0].set(n + 1, 0).Length)\n    -1 => reject Fault.Bad(n)\n    _ => return 1\n  }")]
    [InlineData("if (n == 0) {\n    reject Fault.Bad([0].set(n + 1, 0).Length)\n  }\n  if (n == -1) {\n    reject Fault.Bad(n)\n  }\n  return 1")]
    [InlineData("if (n == 0 || n == -1) {\n    reject n == 0 ? Fault.Bad([0].set(n + 1, 0).Length) : Fault.Bad(n)\n  }\n  return 1")]
    [InlineData("if (n == 0 || n == -1) {\n    reject Make(n)\n  }\n  return 1")]
    public void ARejectionPayload_IsReadOnItsPath(string body)
    {
        var run = Verify($$"""
            module Match.Payload

            error Fault { Bad(Value: Integer) }

            pure Make(n: Integer): Fault
            {
              return n == 0 ? Fault.Bad([0].set(n + 1, 0).Length) : Fault.Bad(n)

              verify "made" {
                (-1) == Fault.Bad(-1)
              }
            }

            pure Pick(n: Integer): Integer rejects Fault
            {
              {{body}}

              verify "rows" {
                (1) == 1
                (-1) rejects Fault.Bad
              }
              verify "claim" forall (n) {
                (n) == 1
              }
            }
            """);

        var result = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal((VerificationState.Failed, true), (result.State, result.SampledCases is not null));
    }

    [Theory]
    [InlineData(true, "N >= 9", "(N == 7 ? 9223372036854775807 : 0) + N", "", VerificationState.Failed, false)]
    [InlineData(false, "value >= 9", "(value == 7 ? 9223372036854775807 : 0) + value", "", VerificationState.Failed, false)]
    [InlineData(false, "value >= 9", "(value == 7 ? 9223372036854775807 : 0) + value", "", VerificationState.Failed, false, true)]
    [InlineData(true, "N >= 9", "[0].set(8 - N, 0).Length", "", VerificationState.Failed, true)]
    [InlineData(false, "value >= 9", "[0].set(8 - value, 0).Length", "where n >= 9", VerificationState.Verified, false)]
    [InlineData(true, "N != 7 rejects Gap.Bad(0)\n  check N >= 9", "N == 7 ? [0].set(N, 0).Length : 0", "", VerificationState.Verified, false)]
    [InlineData(true, "N >= 9", "[0].set(0, 0).Length", "", VerificationState.Verified, true)]
    [InlineData(false, "value >= 9", "value + 1", "", VerificationState.Verified, false)]
    [InlineData(true, "N >= 9", "(N == 7 ? 9223372036854775807 : 0) + N", "", VerificationState.Failed, false, false, "assert it(n) == 1")]
    [InlineData(true, "N >= 9", "[0].set(8 - N, 0).Length", "", VerificationState.Failed, true, false, "assert it(n) == 1")]
    [InlineData(true, "N != 7 rejects Gap.Bad(0)\n  check N >= 9", "N == 7 ? [0].set(N, 0).Length : 0", "", VerificationState.Verified, false, false, "assert it(n) == 1")]
    [InlineData(false, "value >= 9", "value + 1", "", VerificationState.Verified, false, false, "assert it(n) == 1")]
    public void ALandingReadsOnlyTheFailedChecksPayload(
        bool record, string condition, string payload, string where, VerificationState expected, bool sampled,
        bool implicitAlias = false, string claimRow = "(n) == 1")
    {
        var check = $"check {condition} rejects Gap.Bad({payload})";
        var declaration = record ? $"shape Box {{\n  N: Integer\n  {check}\n}}" : $"type Box: Integer\n  {check}";
        var binding = record ? "_b = Box { N: n }" : implicitAlias ? "_b: Box = n" : "_b = Box(n)";
        var run = Verify($$"""
            module Check.Landing
            error Gap { Bad(Value: Integer) }
            {{declaration}}

            pure F(n: Integer): Integer rejects Gap
            {
              let {{binding}}
              return 1

              verify "rows" {
                (9) == 1
                (8) rejects Gap.Bad
              }
              verify "one" forall (n) {{where}} {
                {{claimRow}}
              }
            }
            """);

        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_F_one");
        Assert.Equal((expected, sampled), (claim.State, claim.SampledCases is not null));
        if (expected == VerificationState.Failed)
        {
            if (sampled)
                Assert.Contains("out-of-bounds indexing", claim.Message, StringComparison.Ordinal);
            else
                Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
        }
    }

    [Fact]
    public void ACarriedLandingInARowInputOrExpectationRefusesTheProof()
    {
        var run = Verify("""
            module Check.Input
            error Gap { Bad(Value: Integer) }
            type Box: Integer
              check value <= 9 rejects Gap.Bad((value == 123456 ? 9223372036854775807 : 0) + value)

            pure G(n: Integer): Integer rejects Gap
            {
              let _b: Box = n
              return n

              verify "rows" {
                (9) == 9
                (10) rejects Gap.Bad
              }
            }

            pure F(n: Integer): Integer
            {
              return n

              verify "row" { (9) == 9 }
              verify "one" forall (n) {
                (G(n)) == n
              }
            }

            pure H(n: Integer): Integer rejects Gap
              check n <= 100 && n >= -100 rejects Gap.Bad(n)
            {
              let _c = G(n)
              return n

              verify "rows" {
                (9) == 9
                (10) rejects Gap.Bad
                (101) rejects Gap.Bad
                (-101) rejects Gap.Bad
              }
              verify "one" forall (n) {
                (n) == G(n + 1000) - 1000
              }
            }
            """);

        const string reason = "a landing at `Box` that rejects is in a position the SMT tier does not encode";
        var input = Assert.Single(run.Results, r => r.EntryName == "forall_F_one");
        Assert.Equal((VerificationState.Verified, true, reason), (input.State, input.SampledCases is > 0, input.SolverRefusal));

        var expected = Assert.Single(run.Results, r => r.EntryName == "forall_H_one");
        Assert.Equal((VerificationState.Unverified, reason), (expected.State, expected.SolverRefusal));
        Assert.Equal(0, expected.SampledCases);
        Assert.Equal([("TRULIC3006", input.Line), ("TRULIC3007", expected.Line)],
            run.Diagnostics.Select(d => (d.Code, d.Location.Line)).OrderBy(d => d.Line));
    }

    [Theory]
    [InlineData("0 - Loud(n) + Quiet(n)")]
    [InlineData("0 - Loud(n) + Quiet(n)", true)]
    [InlineData("0 - Loud(n) + Quiet(n)", false, true)]
    [InlineData("0 - Quiet(Loud(n)) + Quiet(n)")]
    public void ACheckCannotHideAnEarlierCall(string expression, bool inPayload = false, bool rejectsFirst = false)
    {
        var guard = rejectsFirst || inPayload ? "n < 7" : "n != 8";
        const string overflow = "n == 7 ? 9223372036854775807 + n : 0";
        var run = Verify($$"""
            module Check.Order
            error Fault { Halt(Value: Integer) }
            pure Quiet(n: Integer): Integer rejects Fault.Halt
              check n != 7 && n != 1 rejects Fault.Halt({{(rejectsFirst ? overflow : "0")}})
            {
              return 0

              verify "quiet" {
                (6) == 0
                (1) rejects Fault.Halt
              }
            }
            pure Loud(n: Integer): Integer rejects Fault.Halt
              check {{guard}} rejects Fault.Halt({{(inPayload ? overflow : "0")}})
            {
              return {{(inPayload ? "n" : "n + 9223372036854775801")}}

              verify "loud" {
                (6) == {{(inPayload ? "6" : "9223372036854775807")}}
                (8) rejects Fault.Halt
              }
            }
            pure Pick(n: Integer): Integer rejects Fault
            {
              return {{expression}}

              verify "pick" {
                (2) <= 0
                (8) rejects Fault.Halt
              }
              verify "claim" forall (n) where n >= 2 && n <= 7 {
                (n) <= 0
              }
            }
            """);

        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Pick_claim");
        if (rejectsFirst)
        {
            Assert.Equal((VerificationState.Verified, false), (claim.State, claim.SampledCases is not null));
            return;
        }
        Assert.Equal((VerificationState.Failed, CrossCheckKind.Confirmed, 1),
            (claim.State, claim.CrossCheck?.Kind, claim.CrossCheck?.Cases));
        Assert.Contains("n = 7", claim.Message, StringComparison.Ordinal);
    }

    /// <summary>The caller of #1805 declares the rejection of the check it calls. Its rows and its claim then agree:
    /// a row at zero sees the rejection, and Z3 proves the claim on every input where the caller returns.</summary>
    [Theory]
    [InlineData("(0) rejects E.Invalid", VerificationState.Verified)]
    [InlineData("(0) == 0", VerificationState.Failed)]
    public void ACallersRowsAndClaim_AgreeOnTheRejectionItDeclares(string zero, VerificationState atZero)
    {
        var run = Verify($$"""
            module Check.Declared
            error E { Invalid }
            pure Check(n: Integer): Integer rejects E
              check n > 0 rejects E.Invalid
            {
              return n

              verify "valid" {
                (1) == 1
                (0) rejects E.Invalid
              }
            }
            pure Caller(n: Integer): Integer rejects E
            {
              return Check(n)

              verify "ok" {
                (1) == 1
                {{zero}}
              }
              verify "all" forall (n) {
                (n) == n
              }
            }
            """);

        // Beside a failed row, the claim of the same function does not run.
        (string, VerificationState, bool)[] expected = atZero == VerificationState.Verified
            ? [("Caller_ok_Case1", VerificationState.Verified, false), ("Caller_ok_Case2", atZero, false),
                ("forall_Caller_all", VerificationState.Verified, false)]
            : [("Caller_ok_Case1", VerificationState.Verified, false), ("Caller_ok_Case2", atZero, false)];
        Assert.Equal(
            expected,
            run.Results.Where(r => r.EntryName.StartsWith("Caller_", StringComparison.Ordinal)
                    || r.EntryName.StartsWith("forall_Caller", StringComparison.Ordinal))
                .Select(r => (r.EntryName, r.State, r.SampledCases is not null))
                .OrderBy(r => r.EntryName, StringComparer.Ordinal));
    }

    /// <summary>A failed check rejects with its payload, so Z3 reads the payload on the path where the earlier checks
    /// pass and that check fails, for the function's own checks and for the checks of a function it calls, also from
    /// a payload. A defect that the run confirms fails the claim.</summary>
    [Theory]
    [InlineData("n < 5", "Bad([0, 1, 2, 3, 4, 5].set(n, 0).Length)", "Bad(n)", "", "1", VerificationState.Failed, true)]
    [InlineData("n < 5", "Bad([0, 1, 2, 3, 4, 5].set(n, 0).Length)", "Bad(n)", "where n < 5", "1", VerificationState.Verified, false)]
    [InlineData("n < 5", "Bad(n * 4000000000000)", "Bad(n)", "", "1", VerificationState.Failed, false)]
    [InlineData("n < 9", "Bad(n)", "Bad((n == 7 ? 9223372036854775807 : 0) + n)", "", "Help(n)", VerificationState.Failed, false)]
    [InlineData("n < 5", "Bad(n)", "Bad([0, 1, 2, 3, 4, 5].set(n, 0).Length)", "", "Help(n)", VerificationState.Verified, false)]
    [InlineData("n < 5", "Bad(Help(n - 5))", "Bad([0, 1, 2, 3, 4, 5].set(n, 0).Length)", "", "1", VerificationState.Failed, true)]
    [InlineData("n < 5", "Bad(Scale(n))", "Bad(n)", "", "1", VerificationState.Verified, false)]
    public void ACheckPayload_IsReadOnItsPath(
        string condition, string payload, string helpPayload, string where, string result, VerificationState expected,
        bool sampled)
    {
        var run = Verify($$"""
            module Check.Payload

            error Fault { Bad(Value: Integer) }

            pure Help(n: Integer): Integer rejects Fault
              check n < 5 rejects Fault.{{helpPayload}}
            {
              return 1

              verify "help" {
                (1) == 1
                (5) rejects Fault.Bad
              }
            }

            pure Scale(n: Integer): Integer rejects Fault
              check n < 1000 rejects Fault.Bad(0)
            {
              return n * 4000000000000

              verify "scale" {
                (1) == 4000000000000
                (1000) rejects Fault.Bad
              }
            }

            pure Pick(n: Integer): Integer rejects Fault
              check {{condition}} rejects Fault.{{payload}}
            {
              return {{result}}

              verify "rows" {
                (1) == 1
                (9) rejects Fault.Bad
              }
              verify "claim" forall (n) {{where}} {
                (n) == 1
              }
            }
            """);

        var claim = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal((expected, sampled), (claim.State, claim.SampledCases is not null));
    }

    /// <summary>A callee in a claim's input rejects with its own payload where its check fails, so Z3 reads that
    /// payload too. A check condition cannot call a function that rejects (TRULIC2141).</summary>
    [Theory]
    [InlineData("n < 9", "[0].set(n + 1, 0).Length", "0", "9", "Guard(n) ? 1 : n", VerificationState.Failed, true)]
    public void ACalleeInAnInput_HasItsPayloadRead(
        string condition, string guardPayload, string payload, string rejected, string input,
        VerificationState expected, bool sampled)
    {
        var run = Verify($$"""
            module Check.Condition

            error Fault { Bad(Value: Integer) }

            pure Guard(n: Integer): Boolean rejects Fault
              check n >= 0 rejects Fault.Bad({{guardPayload}})
            {
              return n == 2

              verify "guard" {
                (0) == false
                (2) == true
                (-1) rejects Fault.Bad
              }
            }

            pure Pick(n: Integer): Integer rejects Fault
              check {{condition}} rejects Fault.Bad({{payload}})
            {
              return 1

              verify "rows" {
                (2) == 1
                ({{rejected}}) rejects Fault.Bad
              }
              verify "claim" forall (n) {
                ({{input}}) == 1
              }
            }
            """);

        var claim = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal((expected, sampled), (claim.State, claim.SampledCases is not null));
    }

    /// <summary>A callee in a claim's input or expected value reads its second check's payload where its first check
    /// holds, so a payload that the first check keeps in range keeps the proof.</summary>
    [Theory]
    [InlineData("(Steep(n)) == n")]
    [InlineData("(n) == Steep(n)")]
    public void ACalleeInARow_ReadsAPayloadWhereItsEarlierChecksHold(string row)
    {
        var run = Verify($$"""
            module Check.Row

            error Fault { Bad(Value: Integer) }

            pure Steep(n: Integer): Integer rejects Fault
              check n > -100 rejects Fault.Bad(0)
              check n > 0 rejects Fault.Bad(n * n * n * n * n * n * n * n)
            {
              return n

              verify "steep" {
                (1) == 1
                (0) rejects Fault.Bad
              }
            }

            pure Same(n: Integer): Integer
            {
              return n

              verify "rows" {
                (1) == 1
              }
              verify "claim" forall (n) {
                {{row}}
              }
            }
            """);

        var claim = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal((VerificationState.Verified, false), (claim.State, claim.SampledCases is not null));
    }

    /// <summary>A row runs its inputs in order, and its expected value only on an input where the function returns. A
    /// payload that an earlier step keeps from running keeps the proof.</summary>
    [Theory]
    [InlineData("pure Pick(a: Integer, b: Integer): Integer\n{\n  return a\n\n  verify \"rows\" { (a: 1, b: 0) == 1 }\n  verify \"claim\" forall (n: Integer) {\n    (a: First(n), b: Second(n)) == n\n  }\n}")]
    [InlineData("pure Pick(n: Integer): Integer rejects Fault\n  check n >= 0 rejects Fault.Bad(0)\n{\n  return 1\n\n  verify \"rows\" {\n    (0) == 1\n    (-1) rejects Fault.Bad\n  }\n  verify \"claim\" forall (n: Integer) {\n    (n) == Index(n)\n  }\n}")]
    [InlineData("pure Pick(n: Integer): Integer rejects Fault\n  check n >= 0 rejects Fault.Bad(0)\n{\n  return n\n\n  verify \"rows\" {\n    (0) == 0\n    (-1) rejects Fault.Bad\n  }\n  verify \"claim\" forall (n: Integer) {\n    (n) == Second(n)\n  }\n}")]
    [InlineData("pure Pick(n: Integer): Integer rejects Fault\n{\n  return Guard(n)\n\n  verify \"rows\" {\n    (0) == 0\n    (-1) rejects Fault.Bad\n  }\n  verify \"claim\" forall (n: Integer) {\n    (n) == Second(n)\n  }\n}")]
    public void AStepThatAnEarlierStepSkips_KeepsTheProof(string pick)
    {
        var run = Verify($$"""
            module Check.Steps

            error Fault { Bad(Value: Integer) }

            pure First(n: Integer): Integer rejects Fault
              check n > -2 rejects Fault.Bad(0)
            {
              return n

              verify "first" {
                (-1) == -1
                (-2) rejects Fault.Bad
              }
            }

            pure Second(n: Integer): Integer rejects Fault
              check n >= 0 rejects Fault.Bad(n * 9223372036854775807)
            {
              return n

              verify "second" {
                (0) == 0
                (-1) rejects Fault.Bad
              }
            }

            pure Guard(n: Integer): Integer rejects Fault
              check n >= 0 rejects Fault.Bad(0)
            {
              return n

              verify "guard" {
                (0) == 0
                (-1) rejects Fault.Bad
              }
            }

            pure Index(n: Integer): Integer rejects Fault
              check n >= 0 rejects Fault.Bad([31].set(n + 1, 0).Length)
            {
              return 1

              verify "index" {
                (0) == 1
                (-1) rejects Fault.Bad
              }
            }

            {{pick}}
            """);

        var claim = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal((VerificationState.Verified, false), (claim.State, claim.SampledCases is not null));
    }

    /// <summary>Z3 reads row inputs in slot order, after the slot checks of the inputs before them. A payload runs its
    /// parts in written order (ADR-0072), so a call's rejection keeps each later part from running, and a part assumes
    /// only the checks of the calls written before it.</summary>
    [Theory]
    [InlineData("pure F(_a: Nonnegative, b: Integer): Integer\n{\n  return b\n\n  verify \"rows\" { (0, 1) == 1 }\n  verify \"claim\" forall (n: Integer) {\n    (n, Guard(n)) == 1\n  }\n}", VerificationState.Verified, false)]
    [InlineData("pure F(n: Integer): Integer rejects Fault\n  check n != 1 rejects Fault.Halt\n  check n >= 0 rejects Fault.Pair { Second: Stop(n), First: n * 9223372036854775807 }\n{\n  return 1\n\n  verify \"rows\" {\n    (0) == 1\n    (1) rejects Fault.Halt\n    (-1) rejects Fault.Pair\n  }\n  verify \"claim\" forall (n: Integer) {\n    (n) == 1\n  }\n}", VerificationState.Verified, false)]
    [InlineData("pure F(n: Integer): Integer rejects Fault\n  check n < 3 rejects Fault.Pair { Second: Boom(n), First: Below(n) }\n{\n  return 1\n\n  verify \"rows\" {\n    (0) == 1\n    (3) rejects Fault.Pair\n  }\n  verify \"claim\" forall (n: Integer) {\n    (n) == 1\n  }\n}", VerificationState.Failed, false)]
    [InlineData("pure F(n: Integer): Integer rejects Fault\n  check n >= 0 rejects Fault.Pair { First: 0, Second: Grow(n) - Stop(n) }\n{\n  return 1\n\n  verify \"rows\" {\n    (0) == 1\n    (-1) rejects Fault.Pair\n  }\n  verify \"claim\" forall (n: Integer) {\n    (n) == 1\n  }\n}", VerificationState.Failed, false)]
    [InlineData("pure F(n: Integer): Integer rejects Fault.Pair\n  check n >= 0 rejects Fault.Pair { First: Same(n), Second: Same(n) + Same(n) }\n{\n  return 1\n\n  verify \"rows\" {\n    (0) == 1\n    (-1) rejects Fault.Pair\n  }\n  verify \"claim\" forall (n: Integer) where n > -1000 {\n    (n) == 1\n  }\n}", VerificationState.Verified, false)]
    public void AStepIsReadInTheOrderItRuns(string function, VerificationState expected, bool sampled)
    {
        var run = Verify($$"""
            module Check.Order

            type Nonnegative: Integer
              check value >= 0 rejects Negative("negative")
              verify "alias" {
                (0) == 0
                (-1) rejects Negative
              }

            error Gap { Bad(Value: Integer) }

            error Fault {
              Pair(First: Integer, Second: Integer)
              Halt
            }

            pure Guard(n: Integer): Integer rejects Gap
              check n >= 0 rejects Gap.Bad([0].set(n + 1, 0).Length)
            {
              return 1

              verify "guard" {
                (0) == 1
                (-1) rejects Gap.Bad
              }
            }

            pure Stop(n: Integer): Integer rejects Fault.Halt
              check n >= -1 rejects Fault.Halt
            {
              return n

              verify "stop" {
                (-1) == -1
                (-2) rejects Fault.Halt
              }
            }

            pure Same(n: Integer): Integer
            {
              return n

              verify "same" { (1) == 1 }
            }

            pure Grow(n: Integer): Integer rejects Fault.Halt
              check n != 100 rejects Fault.Halt
            {
              return n - 9223372036854775801

              verify "grow" {
                (0) == -9223372036854775801
                (100) rejects Fault.Halt
              }
            }

            pure Below(n: Integer): Integer rejects Fault.Halt
              check n < 5 rejects Fault.Halt
            {
              return n

              verify "below" {
                (4) == 4
                (5) rejects Fault.Halt
              }
            }

            pure Boom(n: Integer): Integer rejects Fault.Pair
              check n < 5 rejects Fault.Pair { First: n * 1000000000000000000, Second: 0 }
            {
              return n

              verify "boom" {
                (4) == 4
                (5) rejects Fault.Pair
              }
            }

            {{function}}
            """);

        var claim = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal((expected, sampled), (claim.State, claim.SampledCases is not null));
    }

    /// <summary>A payload part that cannot fail, such as a message, keeps the proof, and so does a payload the tier
    /// cannot read on a path that no input of the claim reaches.</summary>
    [Theory]
    [InlineData("if (n < 0) {\n    reject n == -1 ? Fault.Low(\"one\") : Fault.Low(\"low: \" + \"n\")\n  }\n  return 1")]
    [InlineData("if (n == 7) {\n    reject Fault.Low([\"a\"].set(n, \"b\").join(\"\"))\n  }\n  if (n < 0) {\n    reject Fault.Low(\"low\")\n  }\n  return 1")]
    [InlineData("if (n < 0 || n == 7) {\n    reject n == 7 ? Fault.Low([\"a\"].set(n, \"b\").join(\"\")) : Fault.Low(\"low\")\n  }\n  return 1")]
    [InlineData("if (n < 0 || n == 7) {\n    reject Fault.Low(n == 7 ? [\"a\"].set(n, \"b\").join(\"\") : \"low\")\n  }\n  return 1")]
    public void APayloadThatCannotFailHere_KeepsTheProof(string body)
    {
        var run = Verify($$"""
            module Match.Message

            error Fault { Low(Text: String) }

            pure Pick(n: Integer): Integer rejects Fault
            {
              {{body}}

              verify "rows" {
                (1) == 1
                (-1) rejects Fault.Low
              }
              verify "claim" forall (n) where n != 7 {
                (n) == 1
              }
            }
            """);

        var result = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal((VerificationState.Verified, false), (result.State, result.SampledCases is not null));
    }

    /// <summary>A payload the tier cannot read refuses the claim only after Z3 finds no defect in it, so an overflow
    /// on another path still fails the claim with its input.</summary>
    [Fact]
    public void AnOverflow_FailsTheClaim_BeforeAnUnreadPayloadRefusesIt()
    {
        var run = Verify("""
            module Match.Overflow

            error Fault { Low(Text: String) }

            pure Pick(n: Integer): Integer rejects Fault
            {
              if (n < 0) {
                reject Fault.Low(["a"].set(n, "b").join(""))
              }
              return n * 4000000000000

              verify "rows" {
                (1) == 4000000000000
                (-1) rejects Fault.Low
              }
              verify "claim" forall (n) {
                (n) >= 0
              }
            }
            """);

        var result = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal((VerificationState.Failed, false), (result.State, result.SampledCases is not null));
    }

    /// <summary>A block arm, or an arm that is a statement `match`, whose nested `match` rejects in every arm is an
    /// arm that rejects.</summary>
    [Theory]
    [InlineData("{\n      match c {\n        true => reject Fault.Neg\n        false => reject Fault.Neg\n      }\n    }")]
    [InlineData("match c {\n      true => reject Fault.Neg\n      false => reject Fault.Neg\n    }")]
    public void AnArmWhoseNestedMatchAlwaysRejects_LeavesTheDomain(string arm)
    {
        var run = Verify($$"""
            module Match.NestedReject

            error Fault { Neg }

            pure Pick(b: Boolean, c: Boolean): Integer rejects Fault
            {
              match b {
                true => return 1
                false => {{arm}}
              }

              verify "rows" {
                (b: true, c: true) == 1
                (b: false, c: true) rejects Fault.Neg
              }
              verify "claim" forall (b, c) {
                (b, c) == 1
              }
            }
            """);

        var result = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, result.State);
    }

    /// <summary>A block arm of a statement `match` encodes as a block of the body does.</summary>
    [Theory]
    [InlineData("(n) == n + 1", VerificationState.Verified)]
    [InlineData("(n) == n", VerificationState.Failed)]
    public void ABlockArmOfAStatementMatch_IsEncodedAsABlock(string claim, VerificationState expected)
    {
        var run = Verify($$"""
            module Match.BlockArm

            pure Next(n: Integer): Integer
            {
              match n > 0 {
                true => {
                  let m = n + 1
                  return m
                }
                false => return 0
              }

              verify "rows" {
                (1) == 2
                (0) == 0
              }
              verify "claim" forall (n) where n > 0 && n < 100 {
                {{claim}}
              }
            }
            """);

        var result = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal(expected, result.State);
    }

    /// <summary>A guarded arm conjoins its guard to the arm's pattern.</summary>
    [Fact]
    public void AGuardedArm_ConjoinsItsGuard()
    {
        var run = Verify(
            "module Match.Guarded\n\n"
            + "union Shape {\n"
            + "  Circle(Radius: Integer)\n"
            + "  Point\n"
            + "}\n\n"
            + "shape Box {\n"
            + "  Content: Shape\n"
            + "  Limit: Integer\n"
            + "  check match Content {\n"
            + "    Circle(r) when r > Limit => false\n"
            + "    _ => true\n"
            + "  } rejects \"a circle over the limit\"\n"
            + "}\n");

        // Inhabited: a `Point`, or a circle inside the limit, satisfies it. The
        // guarded arm is what keeps the first arm from closing the type.
        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Box");
        Assert.Equal(VerificationState.Verified, result.State);
    }

    /// <summary>
    /// A union match with no catch-all whose every arm rejects is UNINHABITED,
    /// and the exhaustiveness axiom is what says so.
    /// </summary>
    [Fact]
    public void AUnionMatchWithNoCatchAll_DecidesInhabitation()
    {
        var run = Verify(
            "module Match.Uninhabited\n\n"
            + "union Grade {\n"
            + "  Pass\n"
            + "  Merit\n"
            + "  Fail\n"
            + "}\n\n"
            + "type Nothing: Grade\n"
            + "  check match value {\n"
            + "    Pass => false\n"
            + "    Merit => false\n"
            + "    Fail => false\n"
            + "  } rejects \"no grade is accepted\"\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Nothing");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, result.Reason);
    }

    /// <summary>
    /// A payload of refined-alias type carries its alias chain's `check`
    /// clauses, so a match arm that excludes every value the alias admits makes
    /// the type uninhabited.
    /// </summary>
    /// <remarks>
    /// The defect this pins is a false `Verified` on an existential VC, which
    /// reads exactly like a correct one. A payload accessor is a projection, so
    /// it must carry what a field of the same type carries; minting it without
    /// that recording let `Has_N(B)` be -1, which no `Box` has, and the
    /// uninhabited type reported INHABITED. The `Direct` control in the same
    /// module reaches the identical refinement through a field, so the two
    /// verdicts must agree.
    /// </remarks>
    [Fact]
    public void ARefinedAliasPayload_CarriesItsAliasChecks()
    {
        var run = Verify(
            "module Match.RefinedPayload\n\n"
            + "type Positive: Integer\n"
            + "  check value > 0 rejects \"not positive\"\n\n"
            + "union Box {\n"
            + "  Has(N: Positive)\n"
            + "  Nil\n"
            + "}\n\n"
            + "shape Holder {\n"
            + "  B: Box\n"
            + "  check match B {\n"
            + "    Has(n) => n < 0\n"
            + "    Nil => false\n"
            + "  } rejects \"no holder is legal\"\n"
            + "}\n\n"
            + "shape Direct {\n"
            + "  N: Positive\n"
            + "  check N < 0 rejects \"no direct is legal\"\n"
            + "}\n");

        var throughPayload = Assert.Single(run.Results, r => r.EntryName == "vc.check.Holder");
        var throughField = Assert.Single(run.Results, r => r.EntryName == "vc.check.Direct");

        Assert.Equal(VerificationState.Failed, throughField.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, throughField.Reason);
        Assert.Equal(throughField.State, throughPayload.State);
        Assert.Equal(throughField.Reason, throughPayload.Reason);
    }

    /// <summary>
    /// The bounded half of the same rule: a payload whose alias carries an upper
    /// bound cannot satisfy an arm demanding a value above it.
    /// </summary>
    [Fact]
    public void ABoundedAliasPayload_CarriesBothOfItsBounds()
    {
        var run = Verify(
            "module Match.BoundedPayload\n\n"
            + "type Small: Integer\n"
            + "  check value >= 1 rejects \"too small\"\n"
            + "  check value <= 10 rejects \"too big\"\n\n"
            + "union Box {\n"
            + "  Has(N: Small)\n"
            + "  Nil\n"
            + "}\n\n"
            + "shape Holder {\n"
            + "  B: Box\n"
            + "  check match B {\n"
            + "    Has(n) => n > 1000\n"
            + "    Nil => false\n"
            + "  } rejects \"no holder is legal\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Holder");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, result.Reason);
    }

    /// <summary>
    /// The positive control for the two above: an arm that a value of the alias
    /// CAN satisfy leaves the type inhabited, so the axioms narrow the payload
    /// rather than emptying it.
    /// </summary>
    [Fact]
    public void APayloadSatisfyingItsRefinement_LeavesTheTypeInhabited()
    {
        var run = Verify(
            "module Match.SatisfiablePayload\n\n"
            + "type Small: Integer\n"
            + "  check value >= 1 rejects \"too small\"\n"
            + "  check value <= 10 rejects \"too big\"\n\n"
            + "union Box {\n"
            + "  Has(N: Small)\n"
            + "  Nil\n"
            + "}\n\n"
            + "shape Holder {\n"
            + "  B: Box\n"
            + "  check match B {\n"
            + "    Has(n) => n > 5\n"
            + "    Nil => false\n"
            + "  } rejects \"no holder is legal\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Holder");
        Assert.Equal(VerificationState.Verified, result.State);
    }

    /// <summary>
    /// The value a type case holds is a payload like a named field's, so it
    /// carries what its declared type admits (#1241): the alias checks of a
    /// refined alias it is, the alias checks of a field read off a shape it
    /// is, and, for a union it is, those of the value that union holds in
    /// turn. Each narrowed arm no runtime value meets reports the type
    /// uninhabited; each control that one meets leaves it inhabited.
    /// </summary>
    /// <remarks>
    /// The held value was minted bare, so <c>Positive n</c> ranged over every
    /// integer and <c>n &lt;= 0</c> reported a <c>Holder</c> no run can build.
    /// </remarks>
    [Theory]
    [InlineData("union Only(Positive)", "Only", "Positive n => n <= 0", VerificationState.Failed)]
    [InlineData("union Only(Positive)", "Only", "Positive n => n > 5", VerificationState.Verified)]
    [InlineData("shape Card {\n  Number: Positive\n}\n\nunion Lone(Card)", "Lone", "Card c => c.Number <= 0", VerificationState.Failed)]
    [InlineData("shape Card {\n  Number: Positive\n}\n\nunion Lone(Card)", "Lone", "Card { Number: n } => n <= 0", VerificationState.Failed)]
    [InlineData("shape Card {\n  Number: Positive\n}\n\nunion Lone(Card)", "Lone", "Card c => c.Number > 5", VerificationState.Verified)]
    [InlineData("union Inner(Positive)\n\nunion Outer(Inner)", "Outer", "Inner i => match i {\n      Positive n => n <= 0\n    }", VerificationState.Failed)]
    [InlineData("union Inner(Positive)\n\nunion Outer(Inner)", "Outer", "Inner i => match i {\n      Positive n => n > 5\n    }", VerificationState.Verified)]
    [InlineData("union Inner {\n  Num(Value: Positive)\n}\n\nunion Outer(Inner)", "Outer", "Inner i => match i {\n      Num(v) => v <= 0\n    }", VerificationState.Failed)]
    public void ATypeCasesHeldValue_CarriesWhatItsTypeAdmits(
        string declarations, string union, string arm, VerificationState expected)
    {
        var run = Verify(
            "module Match.HeldRefinement\n\n"
            + "type Positive: Integer\n"
            + "  check value > 0 rejects \"not positive\"\n\n"
            + declarations + "\n\n"
            + "shape Holder {\n"
            + "  Held: " + union + "\n"
            + "  check match Held {\n"
            + "    " + arm + "\n"
            + "  } rejects \"narrowed\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Holder");
        Assert.True(result.State == expected, $"{result.State} ({result.Reason}): {result.Message}");
        if (expected == VerificationState.Failed)
            Assert.Equal(VerificationFailureReason.TypeUninhabited, result.Reason);
    }

    // ---- the refusals that remain ------------------------------------------

    /// <summary>
    /// A nested pattern refuses, and the refusal names the form.
    /// </summary>
    /// <remarks>
    /// Matching a payload against a pattern of its own needs a recogniser over
    /// the payload's sort, which this tier does not mint. Dropping the condition
    /// instead would make the arm match too often, so it declines.
    /// </remarks>
    [Fact]
    public void ANestedPattern_RefusesNamingTheForm()
    {
        var run = Verify(NestedPatternModule);

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Holder");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains(
            "match arm payload pattern `One(v)` is not encoded by the SMT expression encoder",
            result.Message,
            StringComparison.Ordinal);
    }

    /// <summary>The module the refusal above reads, shared with the census's own fixture.</summary>
    internal const string NestedPatternModule =
        "module Match.Nested\n\n"
        + "union Cell {\n"
        + "  One(Value: Integer)\n"
        + "  Empty\n"
        + "}\n\n"
        + "union Wrapper {\n"
        + "  Holds(Slot: Cell)\n"
        + "  Nothing\n"
        + "}\n\n"
        + "shape Holder {\n"
        + "  W: Wrapper\n"
        + "  check match W {\n"
        + "    Holds(One(v)) => v > 0\n"
        + "    _ => true\n"
        + "  } rejects \"a held cell is positive\"\n"
        + "}\n";

    /// <summary>
    /// Arms that leave the subject's domain open refuse rather than invent a
    /// value for the unmatched case.
    /// </summary>
    /// <remarks>
    /// Driven against the encoder directly, because no analysis-clean module
    /// reaches it: TRULIC2097 refuses a match no unguarded arm closes, so the
    /// language shuts this door before the encoder sees it. The line is what
    /// keeps the discharge a sound function of the match ON ITS OWN — the
    /// fall-through constant is unconstrained, so a caller that ever hands the
    /// encoder an open match must get a refusal and not a free value.
    /// </remarks>
    [Fact]
    public void ArmsThatDoNotCloseTheDomain_Refuse()
    {
        const string source =
            "module Match.Open\n\n"
            + "pure Check(n: Integer): Boolean {\n"
            + "  return match n {\n"
            + "    0 when n > 0 => true\n"
            + "  };\n"
            + "}\n";
        var parsed = TrulicParser.Parse(source);
        var hir = EngineModules.Bind(parsed, [parsed]);
        var openMatch = Assert.IsType<BoundMatch>(HirBinder.Unwrap(Assert.IsType<BoundReturn>(
            Assert.Single(hir.DeclarationsOf<BoundFunctionDecl>().Single().Body!.Statements)).Value));

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        var encoder = new SmtExprEncoder(ctx);
        var env = new Dictionary<string, Expr> { ["n"] = ctx.MkIntConst("n") };

        var refusal = Assert.Throws<EncoderUnknownException>(
            () => encoder.Encode(openMatch, env));

        Assert.Equal(
            "match arms do not close the subject's domain, so the value of an unmatched "
            + "subject is not encoded by the SMT expression encoder",
            refusal.Message);
    }

    [Fact]
    public void ATotalIntervalMatch_IsEncoded_NotRefusedForCoverage()
    {
        const string source =
            "module Match.Interval\n\n"
            + "pure Sign(n: Integer): Boolean {\n"
            + "  return match n {\n"
            + "    >= 0 => true\n"
            + "    < 0 => false\n"
            + "  };\n"
            + "}\n";
        var parsed = TrulicParser.Parse(source);
        var hir = EngineModules.Bind(parsed, [parsed]);
        var totalMatch = Assert.IsType<BoundMatch>(HirBinder.Unwrap(Assert.IsType<BoundReturn>(
            Assert.Single(hir.DeclarationsOf<BoundFunctionDecl>().Single().Body!.Statements)).Value));

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        var encoder = new SmtExprEncoder(ctx) { Hir = hir };
        var env = new Dictionary<string, Expr> { ["n"] = ctx.MkIntConst("n") };

        // The two intervals close the Integer domain, so the match encodes
        // as `n >= 0` and needs no value for an unmatched subject.
        var encoded = (BoolExpr)encoder.Encode(totalMatch, env);
        using var solver = ctx.MkSolver();
        solver.Assert(ctx.MkNot(ctx.MkEq(encoded, ctx.MkGe((ArithExpr)env["n"], ctx.MkInt(0)))));

        Assert.Equal(Status.UNSATISFIABLE, solver.Check());
    }

    /// <summary>
    /// A union match refuses when the encoder has no variant model, because the
    /// exhaustiveness axiom it would need has no list to range over.
    /// </summary>
    [Fact]
    public void AUnionMatchWithNoVariantModel_Refuses()
    {
        const string source =
            "module Match.NoVariantModel\n\n"
            + "pure Check(g: Grade): Boolean {\n"
            + "  return match g {\n"
            + "    Grade.Variants.Pass => true\n"
            + "    _ => false\n"
            + "  };\n"
            + "}\n";
        var parsed = TrulicParser.Parse(source);
        var hir = HirBinder.Bind(parsed, [parsed]);
        var unionMatch = Assert.IsType<BoundMatch>(HirBinder.Unwrap(Assert.IsType<BoundReturn>(
            Assert.Single(hir.DeclarationsOf<BoundFunctionDecl>().Single().Body!.Statements)).Value));

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        var encoder = new SmtExprEncoder(ctx);
        var env = new Dictionary<string, Expr>
        {
            ["g"] = ctx.MkConst("g", ctx.MkUninterpretedSort("Grade")),
        };

        var refusal = Assert.Throws<EncoderUnknownException>(
            () => encoder.Encode(unionMatch, env));

        Assert.Contains(
            "match over `Grade` is not encoded by the SMT expression encoder",
            refusal.Message,
            StringComparison.Ordinal);
    }

    // ---- the soundness pin --------------------------------------------------

    /// <summary>
    /// The exhaustiveness axiom is what decides inhabitation: without it the
    /// solver sets every recogniser false, the match falls through to its
    /// unconstrained constant, and an uninhabited type reports INHABITED.
    /// </summary>
    /// <remarks>
    /// <para>The defect this guards against is not a refusal. It is a
    /// <c>Verified</c> row on a type that has no values, which reads exactly
    /// like a correct one — so nothing else in this class can see it. The test
    /// asserts BOTH directions over one encoding: the conjunction with the
    /// axioms is UNSAT, and the same conjunction with the exhaustiveness
    /// disjunct removed is SAT.</para>
    /// <para>The exclusivity axioms stay in the second solve, so the SAT answer
    /// is caused by the missing exhaustiveness and nothing else.</para>
    /// </remarks>
    [Fact]
    public void WithoutTheExhaustivenessAxiom_AnUninhabitedTypeReportsInhabited()
    {
        const string source =
            "module Match.Axiom\n\n"
            + "union Grade {\n"
            + "  Pass\n"
            + "  Merit\n"
            + "  Fail\n"
            + "}\n\n"
            + "type Nothing: Grade\n"
            + "  check match value {\n"
            + "    Pass => false\n"
            + "    Merit => false\n"
            + "    Fail => false\n"
            + "  } rejects \"no grade is accepted\"\n";

        var (hir, analysis, alias) = AliasUnderTest(source, "Nothing");

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        var encoder = new SmtExprEncoder(
            ctx, fallback: null, analysis.MemberBaseTypeName, new DeclaredEqualityModel(analysis),
            (owner, member) => hir.Checks(analysis.MemberAliasChecks(owner, member)), new MatchVariantModel(analysis)) { Hir = hir };

        var sort = SmtTypeMapping.SortFor(ctx, analysis.BaseTypeName(alias.Base.Spelling));
        var env = new Dictionary<string, Expr> { ["value"] = ctx.MkConst("value", sort) };
        var check = encoder.EncodeBool(Assert.Single(alias.Checks).Condition, env);

        var axioms = encoder.DomainAxioms.ToList();
        var exhaustiveness = Assert.Single(axioms, a => a.IsOr);
        var exclusivity = axioms.Where(a => !ReferenceEquals(a, exhaustiveness)).ToArray();
        Assert.NotEmpty(exclusivity);

        using (var withAxioms = ctx.MkSolver())
        {
            withAxioms.Assert(check);
            withAxioms.Assert(axioms.ToArray());
            Assert.Equal(Status.UNSATISFIABLE, withAxioms.Check());
        }

        using var withoutExhaustiveness = ctx.MkSolver();
        withoutExhaustiveness.Assert(check);
        withoutExhaustiveness.Assert(exclusivity);
        Assert.Equal(Status.SATISFIABLE, withoutExhaustiveness.Check());
    }

    /// <summary>
    /// Every effective variant of the subject's union is named by the
    /// exhaustiveness axiom, and no two of them can hold at once.
    /// </summary>
    [Fact]
    public void TheVariantAxioms_NameEveryEffectiveVariant()
    {
        const string source =
            "module Match.Axioms\n\n"
            + "union Grade {\n"
            + "  Pass\n"
            + "  Merit\n"
            + "  Fail\n"
            + "}\n\n"
            + "type Accepted: Grade\n"
            + "  check match value {\n"
            + "    Pass => true\n"
            + "    Merit => true\n"
            + "    Fail => false\n"
            + "  } rejects \"a failing grade is not accepted\"\n";

        var (hir, analysis, alias) = AliasUnderTest(source, "Accepted");

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        var encoder = new SmtExprEncoder(
            ctx, fallback: null, analysis.MemberBaseTypeName, new DeclaredEqualityModel(analysis),
            (owner, member) => hir.Checks(analysis.MemberAliasChecks(owner, member)), new MatchVariantModel(analysis)) { Hir = hir };

        var sort = SmtTypeMapping.SortFor(ctx, analysis.BaseTypeName(alias.Base.Spelling));
        var env = new Dictionary<string, Expr> { ["value"] = ctx.MkConst("value", sort) };
        encoder.EncodeBool(Assert.Single(alias.Checks).Condition, env);

        var axioms = encoder.DomainAxioms;
        var exhaustiveness = Assert.Single(axioms, a => a.IsOr);
        Assert.Equal(
            new[] { "is_Grade_Fail", "is_Grade_Merit", "is_Grade_Pass" },
            exhaustiveness.Args.Select(a => ((Expr)a).FuncDecl.Name.ToString())
                .OrderBy(n => n, StringComparer.Ordinal).ToArray());

        // Three variants give three unordered pairs, and the axiom list is the
        // disjunction plus exactly those.
        Assert.Equal(4, axioms.Count);
    }

    /// <summary>
    /// The axiom names a variant no declaration writes: an <c>extern</c>
    /// answering <c>Result&lt;_, E&gt;</c> injects <c>Unexpected</c> into
    /// <c>E</c>, and the exhaustiveness axiom must say the subject can be it.
    /// </summary>
    /// <remarks>
    /// This is the whole reason the encoder reads
    /// <c>ModuleAnalysis.EffectiveVariantsOf</c> instead of
    /// <c>ErrorDecl.Variants</c>. A list one variant short asserts the subject
    /// is NOT that variant, which excludes a value the type has — an inhabited
    /// type could then report uninhabited. The arms below name one variant and
    /// a wildcard, so nothing in the source mentions <c>Unexpected</c>: it can
    /// only reach the axiom through the variant domain.
    /// </remarks>
    [Fact]
    public void TheExhaustivenessAxiom_NamesAnInjectedVariant()
    {
        const string source =
            "module Match.Injected\n\n"
            + "error IoError {\n"
            + "  NotFound\n"
            + "}\n\n"
            + "extern Read(path: String): Result<String, IoError>\n\n"
            + "type Fault: IoError\n"
            + "  check match value {\n"
            + "    NotFound => false\n"
            + "    _ => true\n"
            + "  } rejects \"no fault\"\n";

        var (hir, analysis, alias) = AliasUnderTest(source, "Fault");

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        var encoder = new SmtExprEncoder(
            ctx, fallback: null, analysis.MemberBaseTypeName, new DeclaredEqualityModel(analysis),
            (owner, member) => hir.Checks(analysis.MemberAliasChecks(owner, member)), new MatchVariantModel(analysis)) { Hir = hir };

        var sort = SmtTypeMapping.SortFor(ctx, analysis.BaseTypeName(alias.Base.Spelling));
        var env = new Dictionary<string, Expr> { ["value"] = ctx.MkConst("value", sort) };
        encoder.EncodeBool(Assert.Single(alias.Checks).Condition, env);

        var exhaustiveness = Assert.Single(encoder.DomainAxioms, a => a.IsOr);
        Assert.Equal(
            new[] { "is_IoError_NotFound", "is_IoError_Unexpected" },
            exhaustiveness.Args.Select(a => ((Expr)a).FuncDecl.Name.ToString())
                .OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// An arm the emitter drops as unreachable is not encoded (§3.15.12): a
    /// pattern no rule checks there, or a lambda this tier does not read, cannot
    /// refuse the claim, and the claim is proved or refuted on the live arms.
    /// </summary>
    [Theory]
    [InlineData("Sink(3) => 1", "7", VerificationState.Verified)]
    [InlineData("Sink(3) => 1", "8", VerificationState.Failed)]
    [InlineData("> limit => 1", "7", VerificationState.Verified)]
    [InlineData("> limit => 1", "8", VerificationState.Failed)]
    [InlineData("> (match n { _ => n }) => 1", "7", VerificationState.Verified)]
    [InlineData("> (match n { _ => n }) => 1", "8", VerificationState.Failed)]
    [InlineData("> ([n].count(x => x >= 0)) => 1", "7", VerificationState.Verified)]
    [InlineData("> ([n].count(x => x >= 0)) => 1", "8", VerificationState.Failed)]
    public void ADeadArmInTheBody_IsNotEncoded(string arm, string value, VerificationState expected)
    {
        var run = Verify($$"""
            module Match.DeadBody

            pure Sink(k: Integer): Integer
            {
              return k

              verify "identity" { (1) == 1 }
            }

            pure Grade(n: Integer, limit: Integer): Integer
            {
              return match n {
                _ => 7
                {{arm}}
              }

              verify "any" { (3, 1) == 7 }
              verify "every input" forall (n, limit) {
                (n, limit) == {{value}}
              }
            }
            """);

        var result = Assert.Single(run.Results, r =>
            r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal(expected, result.State);
    }

    /// <summary>The same in the claim's own match: a dead arm whose pattern is
    /// the subject keyword, which no live pattern may be (TRULIC2158).</summary>
    [Theory]
    [InlineData("+ k - k", VerificationState.Verified)]
    [InlineData("+ k", VerificationState.Failed)]
    public void ADeadArmInTheClaimsOwnMatch_IsNotEncoded(string tail, VerificationState expected)
    {
        var run = Verify($$"""
            module Match.DeadClaim

            pure Seed(): Integer
            {
              return 7

              verify "rows" { () == 7 }
              verify "claim" forall (k: Integer) where k >= 0 && k <= 1000 {
                () == match 7 { _ => 7, it => 7 } {{tail}}
              }
            }
            """);

        var result = Assert.Single(run.Results, r =>
            r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal(expected, result.State);
    }

    /// <summary>
    /// The arms the emitter keeps are the typed live set, not only the arms
    /// before an unguarded <c>_</c>: an arm after a numeric cover, and a case
    /// an earlier unguarded arm already took (TRULIC2086), are dropped too, so
    /// a pattern there this tier cannot state does not refuse the claim.
    /// </summary>
    [Theory]
    [InlineData("n: Integer", "n", "(3) == 1", ">= 0 => 1|< 0 => 2|Sink(3) => 99", "(n >= 0 ? 1 : 2)", VerificationState.Verified)]
    [InlineData("n: Integer", "n", "(3) == 1", ">= 0 => 1|< 0 => 2|Sink(3) => 99", "1", VerificationState.Failed)]
    [InlineData("s: Slot", "s", "(Slot.Free) == 2", "Hold(k) => 1|Hold(Sink(3)) => 99|Free => 2", "match s { Free => 2, _ => 1 }", VerificationState.Verified)]
    [InlineData("s: Slot", "s", "(Slot.Free) == 2", "Hold(k) => 1|Hold(Sink(3)) => 99|Free => 2", "1", VerificationState.Failed)]
    public void AnArmTheTypedLiveSetDrops_IsNotEncoded(
        string parameter, string input, string row, string arms, string value, VerificationState expected)
    {
        var run = Verify($$"""
            module Match.DroppedByType

            union Slot {
              Hold(N: Integer)
              Free
            }

            pure Sink(k: Integer): Integer
            {
              return k;

              verify "identity" { (1) == 1 }
            }

            pure Pick({{parameter}}): Integer
            {
              return match {{input}} {
                {{arms.Replace("|", Environment.NewLine + "    ", StringComparison.Ordinal)}}
              };

              verify "row" { {{row}} }
              verify "every input" forall ({{input}}) {
                ({{input}}) == {{value}}
              }
            }
            """);

        var result = Assert.Single(run.Results, r =>
            r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal(expected, result.State);
    }

    // ---- harness ------------------------------------------------------------

    /// <summary>
    /// Run one module through the production pipeline, asserting it is
    /// analysis-clean first.
    /// </summary>
    private static VerifyRun Verify(string source)
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "trulic-match-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "Module.trulic");
            File.WriteAllText(file, source.ReplaceLineEndings("\n"));

            var run = VerifyRunner.RunFiles([file]);
            var errors = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze(run.Modules).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Code + " " + d.Message)
                .ToList();
            Assert.True(errors.Count == 0,
                "the fixture is not analysis-clean, so it states nothing about the encoder:\n  "
                + string.Join("\n  ", errors));
            return run;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Arms naming a union other than the subject's refuse, rather than
    /// contributing a second exhaustiveness axiom over the one subject term.
    /// </summary>
    /// <remarks>
    /// <para>The UNSOUND direction, and the only new refusal the
    /// match-exhaustiveness widening adds. Two exhaustiveness axioms over one
    /// term say "the value is a Pale or a Deep" and "the value is a Red or a
    /// Blue" at once. That is a contradiction, and a contradictory antecedent
    /// discharges every coverage question vacuously: the VC would report
    /// <c>Verified</c> on a match that covers nothing.</para>
    /// <para>Driven through the encoder directly because the language refuses
    /// such a program first — an arm naming a foreign union does not type
    /// against the subject, so no analysis-clean module reaches this line. It
    /// is pinned for the reason its siblings are
    /// (<see cref="ArmsThatDoNotCloseTheDomain_Refuse"/>, the recursive-callee
    /// refusal): the discharge must be a sound
    /// function of the match ON ITS OWN, so a caller that ever hands this
    /// encoder one has to get a refusal rather than a free answer.</para>
    /// </remarks>
    [Fact]
    public void ArmsNamingAnotherUnion_RefuseRatherThanContradict()
    {
        const string source =
            "module Match.Mismatch\n\n"
            + "union Colour {\n  Red\n  Blue\n}\n\n"
            + "union Shade {\n  Pale\n  Deep\n}\n\n"
            + "type Light: Shade\n"
            + "  check match value {\n"
            + "    Pale => true\n"
            + "    Deep => false\n"
            + "  } rejects \"a deep shade is not light\"\n";

        var (hir, analysis, alias) = AliasUnderTest(source, "Light");
        var match = Assert.IsType<BoundMatch>(HirBinder.Unwrap(Assert.Single(alias.Checks).Condition));

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        var encoder = new SmtExprEncoder(
            ctx, fallback: null, analysis.MemberBaseTypeName, new DeclaredEqualityModel(analysis),
            (owner, member) => hir.Checks(analysis.MemberAliasChecks(owner, member)), new MatchVariantModel(analysis)) { Hir = hir };

        var subject = ctx.MkConst("value", SmtTypeMapping.SortFor(ctx, "Colour"));
        var env = new Dictionary<string, Expr> { ["value"] = subject };

        // The arms name `Shade`; the caller says the subject is a `Colour`.
        var refusal = Assert.Throws<EncoderUnknownException>(() => encoder.ArmCoverage(
            match, subject, env, "Colour", analysis.EffectiveVariantsOf("Colour")));

        Assert.Contains("match arms name `Shade`", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("while the subject is a `Colour`", refusal.Message, StringComparison.Ordinal);

        // And nothing was recorded on the way out: a refused discharge must not
        // leave the encoder carrying facts about a question it did not answer.
        Assert.Empty(encoder.DomainAxioms);
    }

    /// <summary>
    /// The typed IR, the analysis and the alias declaration a direct-encoding
    /// test works over, bound the way <c>ModuleVcGenerator</c> binds a module
    /// so the encoder reads what each case pattern names from the typed IR.
    /// </summary>
    private static (BoundModule Hir, ModuleAnalysis Analysis, BoundTypeAliasDecl Alias) AliasUnderTest(
        string source, string aliasName)
    {
        var parsed = TrulicParser.Parse(source.ReplaceLineEndings("\n"));
        var modules = new[] { parsed };
        var hir = EngineModules.Bind(parsed, modules);
        var alias = hir.DeclarationsOf<BoundTypeAliasDecl>()
            .Single(a => a.Name == aliasName);
        return (hir, hir.Analysis, alias);
    }
}
