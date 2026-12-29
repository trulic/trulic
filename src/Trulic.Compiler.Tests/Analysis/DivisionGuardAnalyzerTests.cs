using System;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="DivisionGuardAnalyzer"/> (#355, TRULIC2053): a divisor in
/// a function body must be provably non-zero — a non-zero literal, or guarded by
/// a check precondition, an enclosing <c>if</c>, or an early-return guard. The
/// author chooses the rejection error; the analyzer only proves non-zeroness.
/// </summary>
public class DivisionGuardAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        DivisionGuardAnalyzer.Analyze(TrulicParser.Parse(source)).ToList();

    // --- Error path -----------------------------------------------------------

    [Fact]
    public void UnguardedDivisor_IsError_NamingTheDivisor()
    {
        var diags = Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
            { return a / b }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("`b`", d.Message);
        Assert.True(d.Location.Line > 0 && d.Location.Column > 0, "location should be populated");
    }

    /// <summary>A member read of a field named <c>Å</c>, written <c>(Å).N</c>, is quoted with its
    /// parentheses: <c>Å.N</c> would read as one qualified name.</summary>
    [Fact]
    public void AParenthesizedReceiverThatReadsAsATypeName_KeepsItsParentheses()
    {
        var diags = Analyze("""
            module Test.Div
            union Status { Pending
              Done }
            shape Box { N: Integer }
            error E { Bad }
            shape Order {
              S: Status
              Å: Box

              transitions on S {
                Finish: Pending => Done
                  check 10 / (Å).N > 1 rejects E.Bad
              }
            }
            """);

        var d = Assert.Single(diags);
        Assert.StartsWith("divisor `(Å).N` is not", d.Message, StringComparison.Ordinal);
    }

    /// <summary>The accumulating boundary parser runs every alias check, so an
    /// earlier alias check guards no divisor in a later one; the same check
    /// still guards it.</summary>
    [Fact]
    public void AnEarlierAliasCheck_GuardsNoLaterDivisor()
    {
        var diags = Analyze("""
            module Test.Div
            error E { Bad }
            type Spread: Integer
              check value != 0 rejects E.Bad
              check 10 / value > 1 rejects E.Bad
              check value == 0 || 10 / value < 9 rejects E.Bad
            """);

        var d = Assert.Single(diags);
        Assert.Equal((DiagnosticCodes.DivisionByZeroNotGuarded, 5), (d.Code, d.Location.Line));
    }

    [Fact]
    public void EveryUnguardedDivision_IsReported()
    {
        // Two divisions in separate statements; both unguarded divisors must be flagged.
        var diags = Analyze("""
            module Test.Div
            pure Two(a: Integer, b: Integer, c: Integer): Rational
            {
              let half = a / b
              return half / c
            }
            """);

        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code));
    }

    /// <summary>A chain groups as <c>(a / b) / c</c>; each divisor needs its own proof (§4.8.1).</summary>
    [Theory]
    [InlineData("b", "c", 18)]
    [InlineData("c", "b", 14)]
    public void ChainedDivision_ReportsEachUnguardedDivisor(string guarded, string unguarded, int column)
    {
        var diags = Analyze($$"""
            module Test.Div
            error E { Zero }
            pure Chain(a: Integer, b: Integer, c: Integer): Rational
              rejects E
              check {{guarded}} != 0 rejects E.Zero
            { return a / b / c }
            """);

        var d = Assert.Single(diags);
        Assert.Equal((DiagnosticCodes.DivisionByZeroNotGuarded, 6, column), (d.Code, d.Location.Line, d.Location.Column));
        Assert.Contains($"`{unguarded}`", d.Message);
    }

    [Fact]
    public void ConditionalDivisor_WholeExpressionGuard_CoversChecksAndInlineGuards()
    {
        var module = TrulicParser.Parse("""
            module Test.Div
            error MathError { DivideByZero }

            pure Div(gate: Boolean, left: Integer, right: Integer): Rational
              rejects MathError
              check (gate ? left : right) != 0 rejects MathError.DivideByZero
            {
              return 10 / (gate ? left : right)

              verify "divides" {
                (true, left: 2, right: 5) == 5
                (false, left: 2, right: 5) == 2
                (true, left: 0, right: 5) rejects MathError.DivideByZero
              }
            }

            pure AboveFive(xs: List<Integer>, gate: Boolean): List<Boolean> {
              return xs.map(b => (gate ? b : 1) != 0 && 10 / (gate ? b : 1) > 5)

              verify "skip zero" {
                ([0, 1, 2], true) == [false, true, false]
                ([0, 2], false) == [true, true]
              }
            }
            """);

        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("!gate ? left : right")]
    [InlineData("gate ? right : right")]
    [InlineData("gate ? left : left")]
    public void ConditionalDivisor_ChangedConditionOrBranch_NeedsItsOwnGuard(string guard)
    {
        var diagnostic = Assert.Single(Analyze($$"""
            module Test.Div
            pure Div(gate: Boolean, left: Integer, right: Integer): Rational {
              if (({{guard}}) != 0) {
                return 10 / (gate ? left : right)
              }
              return 0
            }
            """));

        Assert.Equal((DiagnosticCodes.DivisionByZeroNotGuarded, 4, 18),
            (diagnostic.Code, diagnostic.Location.Line, diagnostic.Location.Column));
        Assert.Contains("`gate ? left : right`", diagnostic.Message);
    }

    [Fact]
    public void RoundedDivision_Unguarded_IsError()
    {
        var diags = Analyze("""
            module Test.Div
            pure Pages(items: Integer, perPage: Integer): Integer
            { return items / perPage rounded Ceiling to 0 }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code);
        Assert.Contains("`perPage`", d.Message);
    }

    [Fact]
    public void RoundedByIncrementDivision_GuardedDivisor_IsAccepted()
    {
        // The `by <increment>` decorated form is also a division whose divisor
        // must be guarded.
        Assert.Empty(Analyze("""
            module Test.Div
            pure Snap(a: Decimal, d: Decimal): Rational
              rejects MathError
              check d != 0 rejects MathError.DivideByZero
            { return a / d rounded HalfUp by 0.05 }
            """));
    }

    [Fact]
    public void NonComparisonCheckFact_DoesNotGuard()
    {
        // A boolean precondition that is not a comparison says nothing about the
        // divisor's value.
        Assert.Single(Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer, ready: Bool): Rational
              rejects MathError
              check ready rejects MathError.DivideByZero
            { return a / b }
            """));
    }

    [Fact]
    public void NonNegativeCheck_DoesNotGuard_BecauseZeroSatisfiesIt()
    {
        // `b >= 0` admits b == 0, so it is not a guard.
        var diags = Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              check b >= 0 rejects MathError.DivideByZero
            { return a / b }
            """);

        Assert.Single(diags);
    }

    // --- Happy path: literal --------------------------------------------------

    [Fact]
    public void NonZeroLiteralDivisor_NeedsNoGuard()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            pure Half(a: Integer): Rational
            { return a / 2 }
            """));
    }

    // --- Happy path: check precondition --------------------------------------

    [Theory]
    [InlineData("b != 0")]
    [InlineData("b > 0")]
    [InlineData("b >= 1")]
    [InlineData("b < 0")]
    [InlineData("b <= -1")]
    [InlineData("b == 5")]   // equality to a non-zero constant
    [InlineData("0 != b")]   // mirrored operand order
    [InlineData("0 < b")]    // mirror: 0 < b  ≡  b > 0
    [InlineData("0 > b")]    // mirror: 0 > b  ≡  b < 0
    [InlineData("5 <= b")]   // mirror: 5 <= b ≡ b >= 5
    [InlineData("-1 >= b")]  // mirror: -1 >= b ≡ b <= -1
    public void CheckPrecondition_GuardsDivisor(string condition)
    {
        Assert.Empty(Analyze($$"""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
              check {{condition}} rejects MathError.DivideByZero
            { return a / b }
            """));
    }

    // --- Happy path: early-return guard --------------------------------------

    // Each guard condition's negation must imply `b != 0` for the later division
    // to be safe — exercising every comparison flip.
    [Theory]
    [InlineData("b == 0")]   // negated -> b != 0
    [InlineData("b <= 0")]   // negated -> b > 0
    [InlineData("b < 1")]    // negated -> b >= 1
    [InlineData("b >= 0")]   // negated -> b < 0  (only negatives survive)
    [InlineData("b > -1")]   // negated -> b <= -1
    [InlineData("b != 5")]   // negated -> b == 5
    public void EarlyReturnGuard_EstablishesNonZero_ForLaterStatements(string condition)
    {
        Assert.Empty(Analyze($$"""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
            {
              if ({{condition}}) { reject MathError.DivideByZero }
              return a / b
            }
            """));
    }

    [Fact]
    public void EarlyReturnGuard_ThroughAStatementMatch_EstablishesNonZero_OnlyWhenEveryArmLeaves()
    {
        var diags = Analyze("""
            module Test.Div
            pure Leaves(a: Integer, b: Integer, k: Integer): Rational
              rejects MathError
            {
              if (b == 0) {
                match k {
                  1 => return 1
                  _ => { reject MathError.DivideByZero }
                }
              }
              return a / b
            }
            pure FallsThrough(a: Integer, b: Integer, k: Integer): Rational
              rejects MathError
            {
              if (b == 0) {
                match k {
                  1 => return 1
                  _ => { let c = a }
                }
              }
              return a / b
            }
            """);

        var diag = Assert.Single(diags);
        Assert.Equal((22, 14), (diag.Location.Line, diag.Location.Column));
    }

    [Fact]
    public void GuardThatFallsThrough_DoesNotEstablishNonZero()
    {
        // A guard whose then-block only binds a value or is empty does not diverge,
        // so `b != 0` is not established for the division that follows.
        var diags = Analyze("""
            module Test.Div
            pure Trailing(a: Integer, b: Integer): Rational
              rejects MathError
            {
              if (b == 0) { let c = a }
              return a / b
            }
            pure Empty(a: Integer, b: Integer): Rational
              rejects MathError
            {
              if (b == 0) { }
              return a / b
            }
            """);

        Assert.Equal(2, diags.Count);
    }

    // --- Happy path: enclosing if branch -------------------------------------

    [Fact]
    public void EnclosingIf_GuardsDivisorInThenBranch()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
            {
              if (b != 0) { return a / b }
              reject MathError.DivideByZero
            }
            """));
    }

    [Fact]
    public void EnclosingIf_DividingInWrongBranch_IsStillError()
    {
        // The division sits in the else-branch, where b == 0 holds.
        var diags = Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
            {
              if (b == 0) { return a / b }
              return a
            }
            """);

        Assert.Single(diags);
    }

    // --- Fact composition -----------------------------------------------------

    [Fact]
    public void ConjunctionCheck_GuardsViaEitherConjunct()
    {
        // `b != 0 && a > 0` splits into both conjuncts; the `b != 0` one guards.
        Assert.Empty(Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
              check b != 0 && a > 0 rejects MathError.DivideByZero
            { return a / b }
            """));
    }

    [Fact]
    public void NegatedCheck_GuardsDivisor()
    {
        // `!(b == 0)` is equivalent to `b != 0`.
        Assert.Empty(Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
              check !(b == 0) rejects MathError.DivideByZero
            { return a / b }
            """));
    }

    [Fact]
    public void DisjunctionCheck_DoesNotGuard()
    {
        // `b != 0 || a > 0` does not on its own establish `b != 0`.
        Assert.Single(Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
              check b != 0 || a > 0 rejects MathError.DivideByZero
            { return a / b }
            """));
    }

    [Fact]
    public void CheckOnDifferentValue_DoesNotGuard()
    {
        // A guard on `a` says nothing about the divisor `b`.
        Assert.Single(Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
              check a != 0 rejects MathError.DivideByZero
            { return a / b }
            """));
    }

    [Fact]
    public void DivergingDisjunctionGuard_EstablishesBothNegations()
    {
        // `!(b == 0 || a == 0)` ≡ `b != 0 && a != 0`, so the later division is safe.
        Assert.Empty(Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
            {
              if (b == 0 || a == 0) { reject MathError.DivideByZero }
              return a / b
            }
            """));
    }

    [Fact]
    public void NestedDivergingIfGuard_EstablishesNonZero()
    {
        // The guard's then-block is itself an if whose branches both diverge, so
        // the whole guard diverges and `b != 0` holds afterwards.
        Assert.Empty(Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
            {
              if (b == 0) {
                if (a > 0) { reject MathError.DivideByZero }
                else { reject MathError.DivideByZero }
              }
              return a / b
            }
            """));
    }

    [Fact]
    public void IfExpression_ConditionGuardsDivisorInThenBranch()
    {
        // `if (b != 0) { a / b } else { 0 }` — the then-branch division is safe
        // because the if-expression condition holds there.
        Assert.Empty(Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
            { return b != 0 ? a / b : 0 }
            """));
    }

    [Fact]
    public void IfExpression_UnguardedDivisorInBranch_IsError()
    {
        // The condition (`a > 0`) says nothing about the divisor `b`.
        Assert.Single(Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
            { return a > 0 ? a / b : 0 }
            """));
    }

    // --- Structural divisor matching (member / lookup / sum / call) -----------

    [Fact]
    public void StructuralDivisors_GuardedByMatchingCheck_AreAccepted()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            pure ByMember(cfg: Config, a: Integer): Rational
              rejects MathError
              check cfg.size != 0 rejects MathError.DivideByZero
            { return a / cfg.size }
            pure ByLookup(weights: List<Integer>, a: Integer): Rational
              rejects MathError
              check weights.get(0) != None rejects MathError.Missing
              check weights.get(0).Value != 0 rejects MathError.DivideByZero
            { return a / weights.get(0).Value }
            pure BySum(a: Integer, b: Integer, c: Integer): Rational
              rejects MathError
              check (a + b) != 0 rejects MathError.DivideByZero
            { return c / (a + b) }
            pure ByCall(items: List<Integer>, a: Integer): Rational
              rejects MathError
              check Count(items) != 0 rejects MathError.DivideByZero
            { return a / Count(items) }
            pure ByNeg(a: Integer, b: Integer): Rational
              rejects MathError
              check (-b) != 0 rejects MathError.DivideByZero
            { return a / (-b) }
            """));
    }

    [Fact]
    public void StructuralDivisors_GuardedOnADifferentValue_AreErrors()
    {
        // Each guard pins a structurally *different* value than the divisor, so
        // none of them prove the divisor non-zero.
        var diags = Analyze("""
            module Test.Div
            shape Config {
              Width: Integer
              Size: Integer
            }
            pure Count(items: List<Integer>): Integer { return items.length }
            pure Size(items: List<Integer>): Integer { return items.length }
            pure ByMember(cfg: Config, a: Integer): Rational
              rejects MathError
              check cfg.Width != 0 rejects MathError.DivideByZero
            { return a / cfg.Size }
            pure ByLookup(weights: List<Integer>, a: Integer): Rational
              rejects MathError
              check weights.get(0) != None rejects MathError.Missing
              check weights.get(1) != None rejects MathError.Missing
              check weights.get(0).Value != 0 rejects MathError.DivideByZero
            { return a / weights.get(1).Value }
            pure BySum(a: Integer, b: Integer, c: Integer): Rational
              rejects MathError
              check (a + c) != 0 rejects MathError.DivideByZero
            { return c / (a + b) }
            pure ByCall(items: List<Integer>, others: List<Integer>, a: Integer): Rational
              rejects MathError
              check Count(items) != 0 rejects MathError.DivideByZero
            { return a / Count(others) }
            pure ByCallArity(items: List<Integer>, a: Integer): Rational
              rejects MathError
              check Count(items, a) != 0 rejects MathError.DivideByZero
            { return a / Count(items) }
            pure ByCallTarget(items: List<Integer>, a: Integer): Rational
              rejects MathError
              check Size(items) != 0 rejects MathError.DivideByZero
            { return a / Count(items) }
            pure ByNeg(a: Integer, b: Integer): Rational
              rejects MathError
              check (-a) != 0 rejects MathError.DivideByZero
            { return a / (-b) }
            """);

        Assert.Equal(7, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code));
    }

    /// <summary>
    /// A governed non-numeric parameter needs no zero guard (#789), and the
    /// decline reads the divisor's declared type. The BINDER KIND that rebinds
    /// the parameter's name is the axis: each value makes that declaration the
    /// wrong answer at the division, and the guard must stay required.
    /// <para>
    /// The arm and lambda rows are reachable end-to-end — clean analysis,
    /// compiling C# and a green verify row over an unguarded division (#789).
    /// The
    /// <c>let</c> and table-row rows are each masked by a separate defect in
    /// another rule, so they pin this rule rather than an end-to-end fault.
    /// </para>
    /// <para>
    /// The four are the binder kinds <c>HirReader.After.Visit</c> threads today,
    /// and they are WRITTEN HERE rather than derived from it: a fifth kind
    /// added to that walk gets no row here and this stays green. That is the
    /// sub-cube this drops.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("let", """
        module Test.Div
        pure Ratio(a: Decimal, b: LocalDateTime, n: Integer): Rational
        {
          let b = n
          return a / b
        }
        """)]
    [InlineData("match-arm", """
        module Test.Div
        union Payload {
          Ready(Amount: Decimal)
          Missing
        }
        pure Ratio(a: Decimal, b: LocalDateTime, p: Payload): Rational
        {
          return match p {
            Ready(b) => a / b
            Missing => 0.0
          }
        }
        """)]
    [InlineData("lambda", """
        module Test.Div
        pure Ratios(a: Decimal, b: LocalDateTime, xs: List<Decimal>): List<Rational>
        {
          return xs.map(b => a / b)
        }
        """)]
    [InlineData("table-row", """
        module Test.Div
        union Payload {
          Ready(Amount: Decimal)
          Missing
        }
        pure Ratio(a: Decimal, b: LocalDateTime, p: Payload): Rational
        {
          return match (p, p) {
            (Ready(b), _) => a / b
            (_, _) => 0.0
          }
        }
        """)]
    public void ADivisorRebound_ByAnyBinderKind_StillNeedsAGuard(string kind, string source)
    {
        var d = Assert.Single(Analyze(source));

        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code);
        Assert.True(d.Message.Contains("`b`", StringComparison.Ordinal),
            $"The {kind} binder rebinds `b` at the division, so the guard is required there.");
    }

    /// <summary>
    /// The decline is asked per SITE. A binder that rebinds the name somewhere
    /// the division cannot see leaves the parameter's type standing — reading
    /// it function-wide demanded a guard no author can write here, because
    /// <c>b != 0</c> over a <c>LocalDateTime</c> is TRULIC2116.
    /// </summary>
    [Fact]
    public void ADivisorReboundInASiblingScope_KeepsItsParameterType()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            pure Ratio(a: Decimal, b: LocalDateTime, n: Integer): Rational
            {
              if (n > 0) {
                let b = n
                let unused = b
              }
              return a / b
            }
            """));
    }

    /// <summary>
    /// The positions, and for each the ISSUE that explains why a guard written
    /// there is not honoured — as data, so the null is the claim "this one
    /// works" and a position with neither an issue nor a passing row cannot
    /// sit here quietly.
    /// </summary>
    private static readonly (string Id, string Arm, string? Issue)[] GuardSpellings =
        {
            ("arm-block-early-return",
                "R(b) => { if (b == 0.0) { return 0.0; } return a / b; }", null),
            ("arm-block-then-branch",
                "R(b) => { if (b != 0.0) { return a / b; } return 0.0; }", null),
            ("arm-if-statement-body",
                "R(b) => if (b != 0.0) { return a / b; } else { return 0.0; }", null),
            ("arm-let-bound-divisor",
                "R(b) => { let d = b; if (d == 0.0) { return 0.0; } return a / d; }", null),
            // No guard is written, so the report is owed. The row is here to
            // keep the honoured rows from passing by reporting nothing at all.
            ("arm-expression-no-guard", "R(b) => return a / b", "none"),
            ("arm-when-clause", "R(b) when b != 0.0 => return a / b", null),
            ("arm-short-circuit-conjunction",
                "R(b) => { let ok = b != 0.0 && a / b > 1.0; return 0.0; }", null),
            ("arm-short-circuit-disjunction",
                "R(b) => { let ok = b == 0.0 || a / b > 1.0; return 0.0; }", null),
        };

    public static TheoryData<string, bool, string> GuardPositions()
    {
        var data = new TheoryData<string, bool, string>();
        foreach (var (id, arm, issue) in GuardSpellings)
            data.Add(id, issue is null, arm);
        return data;
    }

    /// <summary>
    /// Every position that does NOT honour its guard names why. AGENTS.md asks
    /// a derived grid to list each non-clean cell against the issue that
    /// explains it; without this the table is four opinions.
    /// </summary>
    [Fact]
    public void EveryUnhonouredGuardPosition_NamesTheIssueThatExplainsIt()
    {
        var unexplained = GuardSpellings
            .Where(x => x.Issue is not null and not "none" && !x.Issue!.StartsWith('#'))
            .Select(x => x.Id)
            .ToList();

        Assert.True(unexplained.Count == 0,
            "A guard position that is not honoured must cite the issue tracking it: "
            + string.Join(", ", unexplained));

        // The population is asserted, so a position added or dropped is a
        // failure rather than a silent move.
        Assert.Equal(8, GuardSpellings.Length);
        Assert.Equal(7, GuardSpellings.Count(x => x.Issue is null));
    }

    /// <summary>
    /// WHERE a guard can be written for a divisor a binder rebinds. Requiring
    /// a guard only helps if the author can then satisfy it, and the decline
    /// this rule replaced covered every one of these positions — so each is
    /// crossed against the guard spellings it admits, rather than trusted.
    /// <para>
    /// Clean is the DEFAULT, and each unsatisfiable position is listed against
    /// the issue that explains it. A position that stops admitting a guard
    /// therefore fails here instead of being absorbed.
    /// </para>
    /// <para>
    /// The fact walk reaches these at all only because a match arm's body is
    /// routed back to it. Reached as a plain expression, every guard written
    /// inside an arm was invisible and the rule demanded one the author had
    /// already written.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(GuardPositions))]
    public void AReboundDivisor_TakesAGuardWhereOneCanBeWritten(
        string position, bool honoured, string arm)
    {
        var diagnostics = Analyze($$"""
            module Test.Div
            union P {
              R(A: Decimal)
              M
            }
            pure Ratio(a: Decimal, b: LocalDateTime, p: P): Rational
            {
              match p {
                {{arm}}
                M => return 0.0
              }
            }
            """);

        if (honoured)
        {
            Assert.True(diagnostics.Count == 0,
                $"The `{position}` guard proves `b` non-zero where it is divided, so no "
                + "diagnostic is owed. The fact walk is not reading it:\n"
                + string.Join("\n", diagnostics.Select(d => $"{d.Code}: {d.Message}")));
            return;
        }

        Assert.Equal(
            DiagnosticCodes.DivisionByZeroNotGuarded,
            Assert.Single(diagnostics).Code);
    }

    /// <summary>
    /// Every position × spelling cell `TRULIC2053`'s help text promises. A
    /// lambda body, a decision-table row and an expression-bodied match arm
    /// hold no statement, so the help owes each of them a spelling it can
    /// write — that is #885's ask, and a promise with no cell here is a
    /// promise nothing backs.
    /// <para>
    /// The `if` EXPRESSION is offered at all three. The short-circuit operand
    /// is offered only where the position holds a `Boolean`, because the
    /// rewrite makes the position's value a `Boolean` and `TRULIC2115` refuses
    /// it anywhere else — `TheShortCircuitRemedy_IsRefusedWhereThePositionIsNotBoolean`
    /// is the control for that restriction.
    /// </para>
    /// <para>
    /// The claim is "a spelling the author CAN WRITE", so each row runs the
    /// whole analyzer rather than this rule alone: a rewrite that satisfies
    /// `TRULIC2053` and then draws a second code is not a remedy, and a
    /// rule-only assertion cannot tell the two apart. That is what the
    /// short-circuit rows most need — the `TRULIC2115` refusal above is
    /// exactly this failure, met at three of the six cells before the help
    /// text carried its condition.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("lambda", "if-expression", """
        pure Ratios(a: Decimal, xs: List<Decimal>): List<Rational>
        {
          return xs.map(b => b != 0.0 ? a / b : 0.0)

          verify "the guarded element" { (4.0, [2.0]) == [2.0] }
        }
        """)]
    [InlineData("table-row", "if-expression", """
        pure Ratio(a: Decimal, p: P): Rational
        {
          return match (p, p) {
            (R(b), _) => (b != 0.0 ? a / b : 0.0)
            (_, _) => 0.0
          }

          verify "both rows" {
            (4.0, P.R(2.0)) == 2.0
            (4.0, P.M) == 0.0
          }
        }
        """)]
    [InlineData("expression-arm", "if-expression", """
        pure Ratio(a: Decimal, p: P): Rational
        {
          return match p {
            R(b) => b != 0.0 ? a / b : 0.0
            M => 0.0
          }

          verify "the guarded arm" { (4.0, P.R(2.0)) == 2.0 }
        }
        """)]
    [InlineData("lambda", "short-circuit", """
        pure Ratios(a: Decimal, xs: List<Decimal>): List<Boolean>
        {
          return xs.map(b => b != 0.0 && a / b > 1.0)

          verify "the guarded element" { (4.0, [2.0]) == [true] }
        }
        """)]
    [InlineData("table-row", "short-circuit", """
        pure Ratio(a: Decimal, p: P): Boolean
        {
          return match (p, p) {
            (R(b), _) => b != 0.0 && a / b > 1.0
            (_, _) => false
          }

          verify "both rows" {
            (4.0, P.R(2.0)) == true
            (4.0, P.M) == false
          }
        }
        """)]
    [InlineData("expression-arm", "short-circuit", """
        pure Ratio(a: Decimal, p: P): Boolean
        {
          return match p {
            R(b) => b != 0.0 && a / b > 1.0
            M => false
          }

          verify "the guarded arm" { (4.0, P.R(2.0)) == true }
        }
        """)]
    [InlineData("lambda", "short-circuit-disjunction", """
        pure Ratios(a: Decimal, xs: List<Decimal>): List<Boolean>
        {
          return xs.map(b => b == 0.0 || a / b > 1.0)

          verify "the guarded element" { (4.0, [2.0]) == [true] }
        }
        """)]
    public void EveryRemedyTheHelpNames_IsHonouredAtThePositionItNames(
        string position, string spelling, string function)
    {
        var source = $$"""
            module Test.Div
            union P {
              R(A: Decimal)
              M
            }
            {{function}}
            """;

        var guarded = Analyze(source);
        Assert.True(guarded.Count == 0,
            $"The `{spelling}` guard proves the `{position}` binder's divisor non-zero, so no "
            + "diagnostic is owed. The fact walk is not reading it:\n"
            + string.Join("\n", guarded.Select(d => $"{d.Code}: {d.Message}")));

        // The whole analyzer, because the claim is that the author can WRITE
        // this. A rewrite that silences TRULIC2053 and draws a second code is
        // not a remedy, and the rule alone cannot see the difference.
        var everything = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(everything.Count == 0,
            $"The `{spelling}` spelling at the `{position}` position is a remedy the help text "
            + "names, so the program it produces must pass analysis:\n"
            + string.Join("\n", everything.Select(d => $"{d.Code}: {d.Message}")));
    }

    /// <summary>
    /// The fire case for the grid above. Each position still reports when the
    /// guard is absent, so the seven silences are not a rule that stopped
    /// reading these positions at all.
    /// </summary>
    [Theory]
    [InlineData("lambda", """
        pure Ratios(a: Decimal, xs: List<Decimal>): List<Rational>
        {
          return xs.map(b => a / b)
        }
        """)]
    [InlineData("table-row", """
        pure Ratio(a: Decimal, p: P): Rational
        {
          return match (p, p) {
            (R(b), _) => a / b
            (_, _) => 0.0
          }
        }
        """)]
    [InlineData("expression-arm", """
        pure Ratio(a: Decimal, p: P): Rational
        {
          return match p {
            R(b) => a / b
            M => 0.0
          }
        }
        """)]
    public void AnUnguardedDivisorInAnExpressionPosition_StillReports(
        string position, string function)
    {
        var diagnostics = Analyze($$"""
            module Test.Div
            union P {
              R(A: Decimal)
              M
            }
            {{function}}
            """);

        Assert.True(diagnostics.Count == 1,
            $"The `{position}` binder's divisor carries no guard, so the division owes a "
            + $"diagnostic. Reported {diagnostics.Count}.");
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, diagnostics[0].Code);
    }

    /// <summary>
    /// A decision-table row binder takes its COLUMN's payload type. Removing
    /// it from the typed scope without typing it is not the safe half of the
    /// rule: an operand or slot consumer then has no answer where one was
    /// available, and declines a refusal it owes. Measured — dropping the type
    /// let `a * b` over a `LocalDateTime` row payload pass analysis and fail
    /// to emit.
    /// <para>
    /// The match-arm spelling of the same program is the control. The two must
    /// agree; they did not while the row binder went untyped.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("table-row", """
        return match (p, p) {
          (Ready(b), _) => a / b
          (_, _) => 0.0
        };
        """)]
    [InlineData("match-arm", """
        return match p {
          Ready(b) => a / b
          Missing => 0.0
        };
        """)]
    public void AReboundDivisor_TakesItsPayloadType_InEitherSpelling(string form, string body)
    {
        Assert.True(Analyze($$"""
            module Test.Div
            union Payload {
              Ready(Value: LocalDateTime)
              Missing
            }
            pure Scale(a: Decimal, b: LocalDateTime, p: Payload): Rational
            {
              {{body}}
            }
            """).Count == 0,
            $"The `{form}` binder holds the column's `LocalDateTime` payload, which the zero "
            + "rule declines — the operand rule owns that site. A guard demanded here is "
            + "TRULIC2116, and the type being absent is what demands it.");
    }

    /// <summary>
    /// The walk seeds EVERY parameter, not just <c>self</c>. An unannotated
    /// <c>let</c> takes its type from its initializer, so with an empty base
    /// scope even a trivial alias of a parameter cannot be typed — the binding
    /// drops out of the typed scope, reads as unknown, and the rule demands a
    /// guard. Over a governed non-numeric that guard is TRULIC2116, so the
    /// program has no legal repair.
    /// <para>
    /// One case, not a theory: an ANNOTATED <c>let</c> types itself from the
    /// annotation and stays green under the seeding change, so a second row
    /// over it would assert nothing about this mechanism.
    /// </para>
    /// </summary>
    [Fact]
    public void AParameterReboundToItself_KeepsItsDeclaredType()
    {
        Assert.True(Analyze("""
            module Test.Div
            pure F(a: Decimal, b: Uuid): Rational
            {
              let b = b
              return a / b
            }
            """).Count == 0,
            "The rebind holds a `Uuid`, which the zero rule declines. Seeding only "
            + "`self` leaves the walk unable to type it, and the guard it then demands "
            + "is itself TRULIC2116.");
    }

    /// <summary>
    /// A fact is matched to a divisor BY NAME, so a binder that rebinds that
    /// name makes the fact about a different value. Without dropping it, a
    /// `check b != 0` on the PARAMETER silently satisfies the guard for a
    /// shadowing arm binder: analysis clean, verification green, and the
    /// division throws at run time. That is the failure this rule exists to
    /// prevent, and it was reachable in every revision until now.
    /// </summary>
    [Theory]
    [InlineData("match-arm", """
        match p {
          R(b) => { return a / b; }
          M => return 0.0
        };
        """)]
    [InlineData("lambda", "return [1.0].map(b => a / b);")]
    [InlineData("let", "let b = a; return a / b;")]
    public void AFactAboutAnOuterName_DoesNotGuardAReboundOne(string binder, string body)
    {
        var d = Assert.Single(Analyze($$"""
            module Test.Div
            error MathError { DivideByZero }
            union P {
              R(A: Decimal)
              M
            }
            pure Ratio(a: Decimal, b: Decimal, p: P): Rational
              rejects MathError
              check b != 0.0 rejects MathError.DivideByZero
            {
              {{body}}
            }
            """));

        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code);
        Assert.True(d.Message.Contains("`b`", StringComparison.Ordinal),
            $"The {binder} rebinds `b`, so the precondition about the parameter proves "
            + "nothing about the divisor.");
    }

    /// <summary>
    /// The typed scope must not hand back an OUTER type for a name a binder
    /// rebinds. Seeding the walk with every parameter is what lets a divisor
    /// resolve at all, and it is only safe because a binder either types its
    /// name or removes it — a pattern whose variant cannot be named drops its
    /// binders rather than leaving them holding an enclosing declaration.
    /// <para>
    /// Written after seeding the parameters WITHOUT that guarantee re-opened
    /// #789 through a different door: `Some(b)` read the parameter's `Uuid`, declined, and the division
    /// throve at run time on a program analysis had passed.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("named-variant", "Wrapper", "Wrapped(b)")]
    [InlineData("option-some", "Option<Decimal>", "Some(b)")]
    public void AnArmBinderOverANonNumericParameter_DoesNotInheritItsType(
        string form, string subject, string pattern)
    {
        var other = string.Equals(subject, "Wrapper", StringComparison.Ordinal) ? "Empty" : "None";
        var d = Assert.Single(Analyze($$"""
            module Test.Div
            union Wrapper {
              Wrapped(V: Decimal)
              Empty
            }
            pure Ratio(a: Decimal, b: Uuid, w: {{subject}}): Rational
            {
              return match w {
                {{pattern}} => a / b
                {{other}} => 0.0
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code);
        Assert.True(d.Message.Contains("`b`", StringComparison.Ordinal),
            $"The `{form}` arm rebinds `b` to a Decimal payload that can be zero, so the "
            + "parameter's `Uuid` must not stand at the division.");
    }

    /// <summary>
    /// The rebind is read for its TYPE, not merely counted. A binder that
    /// replaces a governed non-numeric parameter with another governed
    /// non-numeric leaves the guard just as unwritable as the parameter did —
    /// <c>b != 0</c> over a <c>LocalDateTime</c> is TRULIC2116 — so noticing the
    /// shadow and stopping there demands a repair that does not exist.
    /// </summary>
    [Fact]
    public void ADivisorReboundToAGovernedNonNumeric_StillNeedsNoGuard()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            union Payload {
              Ready(Value: LocalDateTime)
              Missing
            }
            pure Ratio(a: Decimal, b: LocalDateTime, p: Payload): Rational
            {
              return match p {
                Ready(b) => a / b
                Missing => 0.0
              }
            }
            """));
    }

    /// <summary>
    /// A transition reads <c>self.F</c> as its field <c>F</c>, so the divisor is spelled with the field's name all
    /// through, inside a <c>match</c> arm too.
    /// </summary>
    [Fact]
    public void ATransitionDivisor_ReadingASelfFieldInAMatchArm_IsSpelledByTheFieldsName()
    {
        var diagnostic = Assert.Single(Analyze("""
            module Test.Div
            union State {
              Open
              Closed(N: Rational)
            }
            shape Host {
              S: State
              F: Integer
              transitions on S {
                Go(amount: Integer): Open => Closed(4 / (match amount { _ => self.F [#MergerPolicy] }))
              }
            }
            @Secret
            [#MergerPolicy]: "Internal"
            """));

        Assert.DoesNotContain("MergerPolicy", diagnostic.Help, StringComparison.Ordinal);
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, diagnostic.Code);
        Assert.Equal(
            "divisor `match amount {\n    _ => F\n}` is not guaranteed to be non-zero, so this division can throw at runtime",
            diagnostic.Message.ReplaceLineEndings("\n"));
    }

    /// <summary>
    /// A divisor written in a match ARM PATTERN is resolved against the
    /// PARAMETER LIST. The binder walk does not enter a pattern, so there is
    /// no site to read a shadow from, and the parameter list is the whole
    /// resolution the position has: a governed non-numeric parameter declines
    /// as it does in an evaluated position, and a numeric one nothing pins is
    /// reported.
    /// <para>
    /// Resolving it more finely would answer a question the host has already
    /// closed. C# requires a CONSTANT pattern, so a non-constant one is refused
    /// at emit however this rule answers (#874).
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("a / b", "b: LocalDateTime", false)]
    [InlineData("a / n", "n: Decimal", true)]
    public void ADivisorInAnArmPattern_IsResolvedAgainstTheParameterList(
        string division, string extra, bool reported)
    {
        var diagnostics = Analyze($$"""
            module Test.Div
            union Signal {
              Ready(Amount: Decimal)
              Idle
            }
            pure Classify(s: Signal, a: Decimal, {{extra}}): Integer
            {
              return match s {
                Ready({{division}}) => 1
                _ => 0
              };
            }
            """);

        if (!reported)
        {
            Assert.Empty(diagnostics);
            return;
        }

        Assert.Equal(
            DiagnosticCodes.DivisionByZeroNotGuarded,
            Assert.Single(diagnostics).Code);
    }

    /// <summary>
    /// The same position, with the divisor's name rebound in a SIBLING scope.
    /// A sibling binder shadows nothing at the pattern, so the parameter's
    /// type is still what answers.
    /// </summary>
    [Fact]
    public void ADivisorInAnArmPattern_IsUnaffectedByASiblingBinder()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            union Signal {
              Ready(Amount: Decimal)
              Idle
            }
            pure Classify(s: Signal, a: Decimal, b: LocalDateTime, n: Integer): Integer
            {
              if (n > 0) {
                let b = n
                let unused = b
              }
              return match s {
                Ready(a / b) => 1
                _ => 0
              }
            }
            """));
    }

    /// <summary>
    /// A CONSTANT zero divisor in a pattern still reports. It is the one such
    /// division the host would otherwise refuse itself, on a program
    /// analysis had passed — the invariant this language keeps.
    /// </summary>
    [Fact]
    public void AConstantZeroDivisorInAnArmPattern_IsStillReported()
    {
        var d = Assert.Single(Analyze("""
            module Test.Div
            union Signal {
              Ready(Amount: Decimal)
              Idle
            }
            pure Classify(s: Signal): Integer
            {
              return match s {
                Ready(4 / 0) => 1
                _ => 0
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code);
    }

    [Fact]
    public void ANonNumericParameterDivisor_NeedsNoGuard()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            pure Ratio(a: Decimal, b: LocalDateTime): Rational
            { return a / b }
            """));
    }

    [Fact]
    public void PartiallyDivergingGuard_DoesNotEstablishNonZero()
    {
        // The inner guard's else-branch falls through (a `let`, not a reject), so
        // the outer `if (b == 0) { ... }` does not always diverge — `b` is not
        // proven non-zero for the division that follows.
        var diags = Analyze("""
            module Test.Div
            pure Ratio(a: Integer, b: Integer): Rational
              rejects MathError
            {
              if (b == 0) {
                if (a > 0) { reject MathError.DivideByZero }
                else { let unused = 1 }
              }
              return a / b
            }
            """);

        Assert.Single(diags);
    }

    // --- Short-circuit guards (#979) -----------------------------------------

    /// <summary>
    /// The host evaluates <c>&amp;&amp;</c> from left to right and stops on a
    /// false left operand, so a comparison on the left is a guard for the
    /// right. The walk reads the fact where the host reads it: entering the
    /// RIGHT operand only. A left operand keeps the outer facts, because
    /// nothing runs before it.
    /// </summary>
    [Fact]
    public void AConjunctionGuard_ProvesItsRightOperandsDivisor()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            pure Safe(a: Decimal, d: Decimal): Boolean
            { return d != 0.0 && a / d > 1.0 }
            """));
    }

    /// <summary>
    /// The dual: <c>||</c> stops on a true left operand, so the right operand
    /// runs only when the left one is false, and <c>d == 0.0</c> false is
    /// <c>d != 0.0</c> true.
    /// </summary>
    [Fact]
    public void ADisjunctionGuard_ProvesItsRightOperandsDivisor()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            pure Safe(a: Decimal, d: Decimal): Boolean
            { return d == 0.0 || a / d > 1.0 }
            """));
    }

    /// <summary>
    /// A chain threads from left to right, so every operand before the
    /// division guards it.
    /// </summary>
    [Fact]
    public void AConjunctionChain_ThreadsEveryEarlierOperand()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            pure Safe(a: Decimal, d: Decimal): Boolean
            { return a > 0.0 && d != 0.0 && a / d > 1.0 }
            """));
    }

    /// <summary>
    /// The fire cases for the three above. The silence is real only while the
    /// same walk reports a guard on the WRONG value, a guard the host runs
    /// AFTER the division, and a disjunction whose left operand asserts
    /// nothing about the right one.
    /// </summary>
    [Theory]
    [InlineData("a different value", "e != 0.0 && a / d > 1.0")]
    [InlineData("after the division in a conjunction", "a / d > 1.0 && d != 0.0")]
    [InlineData("after the division in a disjunction", "a / d > 1.0 || d == 0.0")]
    [InlineData("the unnegated left operand of a disjunction", "d != 0.0 || a / d > 1.0")]
    public void AGuardTheHostDoesNotRunFirst_StillReports(string position, string body)
    {
        var source = $$"""
            module Test.Div
            pure Safe(a: Decimal, d: Decimal, e: Decimal): Boolean
            { return {{body}} }
            """;
        var diagnostics = Analyze(source);

        Assert.True(diagnostics.Count == 1,
            $"A guard written as `{position}` proves nothing about `d`, so the "
            + $"division owes a diagnostic. Reported {diagnostics.Count}.");

        // The NAME and the POSITION, not just the code: a rule that reported
        // `e`, or reported `d` at the guard rather than at the division, would
        // satisfy a code-and-count assertion while pointing the author at the
        // wrong text. The expected position is derived from the source so the
        // four rows do not carry four hand-counted columns.
        var expected = PositionOfDivisorD(source);
        var diagnostic = diagnostics[0];
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, diagnostic.Code);
        Assert.Contains("`d`", diagnostic.Message);
        Assert.Equal(expected, (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    /// <summary>
    /// Where the divisor `d` of `a / d` sits in <paramref name="source"/>, as
    /// a 1-based line and column.
    /// </summary>
    private static (int Line, int Column) PositionOfDivisorD(string source)
    {
        const string division = "a / d";
        var index = source.IndexOf(division, System.StringComparison.Ordinal);
        Assert.True(index >= 0, $"the source holds no `{division}`");

        var divisor = index + division.Length - 1;
        var before = source[..divisor];
        var lastNewline = before.LastIndexOf('\n');
        return (before.Count(c => c == '\n') + 1, divisor - lastNewline);
    }

    /// <summary>
    /// A conjunction guard reaches a divisor a binder rebinds, because the
    /// operand walk runs inside the arm's fact set rather than beside it.
    /// </summary>
    [Fact]
    public void AConjunctionGuard_ProvesAReboundDivisor()
    {
        Assert.Empty(Analyze("""
            module Test.Div
            union P {
              R(A: Decimal)
              M
            }
            pure Ratio(a: Decimal, b: LocalDateTime, p: P): Boolean
            {
              return match p {
                R(b) => b != 0.0 && a / b > 1.0
                M => false
              }
            }
            """));
    }

    /// <summary>
    /// A fact about the OUTER `b` does not survive into a conjunction an arm
    /// that rebinds `b` holds. The shadow rule owns that, and the operand edge
    /// must not go around it.
    /// </summary>
    [Fact]
    public void AConjunctionGuardOnAnOuterName_DoesNotProveAReboundDivisor()
    {
        var diagnostics = Analyze("""
            module Test.Div
            union P {
              R(A: Decimal)
              M
            }
            pure Ratio(a: Decimal, b: Decimal, p: P): Boolean
              check b != 0.0 rejects MathError.DivideByZero
            {
              return match p {
                R(b) => a > 0.0 && a / b > 1.0
                M => false
              }
            }
            """);

        Assert.Equal(
            DiagnosticCodes.DivisionByZeroNotGuarded,
            Assert.Single(diagnostics).Code);
    }

    /// <summary>
    /// `TRULIC2053`'s help text names a remedy an author can write at every
    /// position the rule reaches (#885): the early return for a block-bodied
    /// arm, the `if` expression for a position that holds no statement, and
    /// the short-circuit operand where that position holds a `Boolean`.
    /// `EveryRemedyTheHelpNames_IsHonouredAtThePositionItNames` is the other
    /// half — each promise here has a cell there.
    /// </summary>
    [Fact]
    public void TheHelpText_NamesARemedyForEveryPositionTheRuleReaches()
    {
        var help = Assert.Single(Analyze("""
            module Test.Div
            pure Ratio(a: Decimal, b: Decimal): Rational
            { return a / b }
            """)).Help;

        // The short-circuit spelling is offered under its condition, not
        // absolutely — it is unwritable where the position is not Boolean.
        Assert.Equal(
            "guard it with a precondition such as `check b != 0 rejects MathError.DivideByZero`, "
            + "or an early return `if (b == 0) { reject MathError.DivideByZero }` before dividing — "
            + "a block-bodied match arm takes that early return as well; "
            + "where no statement reaches the division — an expression-bodied lambda, a decision-table row, an "
            + "expression-bodied match arm — write the guard into the expression, as "
            + "`b != 0 ? <the division> : <a fallback>`, or, where the position holds a "
            + "`Boolean`, as `b != 0 && <a comparison over the division>`; "
            + "the rejection carries a variant of your own domain error, and a non-zero literal divisor needs no guard",
            help);
    }

    /// <summary>
    /// The control for the condition the help text attaches to the
    /// short-circuit remedy. The rewrite makes the position's value a
    /// `Boolean`, so a `Decimal` arm refuses it with `TRULIC2115` — which is
    /// why the help offers the `?:` conditional as the universal spelling and
    /// this one only where the position is Boolean. Without this row the help
    /// could drop the condition and every division test would stay green.
    /// </summary>
    [Fact]
    public void TheShortCircuitRemedy_IsRefusedWhereThePositionIsNotBoolean()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.Div
            union P {
              R(A: Decimal)
              M
            }
            pure Ratio(a: Decimal, p: P): Rational
            {
              return match p {
                R(b) => b != 0.0 && a / b > 1.0
                M => 0.0
              }
            }
            """)]).Diagnostics;

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.ScalarSlotTypeMismatch);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DivisionByZeroNotGuarded);
    }

    /// <summary>
    /// The source-position matrix. Function verifies cover every branch of
    /// <c>AssertionRoots</c>. forall repeat input, where, and
    /// expectation positions to exercise their distinct scopes. Transition and
    /// fact-row verifies cover input, equality, rejection, field-pattern, and
    /// predicate-pattern positions. Their grammars reject emits and tagged
    /// expectations; <c>NegativeParserTests</c> pins those exclusions.
    /// </summary>
    public enum SharedRootPosition
    {
        FunctionBody,
        FunctionCheckCondition,
        FunctionCheckRejectsPayload,
        AliasCheckCondition,
        AliasCheckRejectsPayload,
        ShapeCheckCondition,
        ShapeCheckRejectsPayload,
        TransitionCheckCondition,
        TransitionCheckRejectsPayload,
        TransitionTarget,
        TransitionWithUpdate,
        BlockInitRecord,
        FactWithUpdate,
        ExampleValue,
        VerifyInput,
        VerifyEqualityExpectation,
        VerifyRejectsExpectation,
        VerifyEmitsExpectation,
        VerifyIsValueExpectation,
        VerifyPatternField,
        VerifyPatternPredicate,
        ForallInput,
        ForallWhere,
        ForallExpectation,
        ShapeFieldTagArgument,
        EntityFieldTagArgument,
        FunctionParameterTagArgument,
        ShapeTransitionParameterTagArgument,
        EntityTransitionParameterTagArgument,
        TransitionVerifyInput,
        TransitionVerifyEqualityExpectation,
        TransitionVerifyPatternExpectation,
        TransitionVerifyPatternPredicate,
        TransitionVerifyRejectsExpectation,
        FactRowInput,
        FactRowEqualityExpectation,
        FactRowPatternExpectation,
        FactRowPatternPredicate,
        FactRowRejectsExpectation,
    }

    public static TheoryData<SharedRootPosition, bool> SharedRootPositions()
    {
        var data = new TheoryData<SharedRootPosition, bool>();
        foreach (SharedRootPosition position in Enum.GetValues<SharedRootPosition>())
        {
            data.Add(position, true);
            data.Add(position, false);
        }
        return data;
    }

    /// <summary>
    /// Every measured root crosses an unsafe zero divisor with a safe non-zero
    /// literal. The enum supplies the population, so every position contributes
    /// exactly one fire case and one silence case.
    /// </summary>
    [Theory]
    [MemberData(nameof(SharedRootPositions))]
    public void EverySharedRootPosition_ChecksItsDivisor(
        SharedRootPosition position, bool zero)
    {
        var diagnostics = Analyze(SharedRootFixture(position, zero ? "0.0" : "2.0"));

        Assert.Equal(zero ? 1 : 0, diagnostics.Count);
        if (zero)
            Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, diagnostics[0].Code);
    }

    private static bool Owns(SyntaxNode root, SyntaxNode node)
    {
        for (var current = node; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, root)) return true;
            if (current.Kind is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock) return false;
        }
        return false;
    }

    /// <summary>
    /// The fixture side is parsed and walked reflectively, independent of the
    /// root enumerator. Each matrix position must contain one division, and the
    /// production owner must expose that division through exactly one root.
    /// </summary>
    [Fact]
    public void EveryMatrixPosition_IsOwnedByExactlyOneExpressionRoot()
    {
        foreach (SharedRootPosition position in Enum.GetValues<SharedRootPosition>())
        {
            var module = TrulicParser.Parse(SharedRootFixture(position, "0.0"));
            var division = Assert.Single(
                module.SyntaxTree.Root.DescendantNodes().Select(SyntaxView.Of).OfType<BinaryExpressionSyntax>(),
                binary => binary.Operator == "/");

            // A function's verification sits inside its braces, but it is a declaration: the body does not own it.
            var owners = ExpressionRootEnumerator.Enumerate(module).Count(root => Owns(root.Node.Node, division.Node));

            Assert.True(owners == 1,
                $"{position} belongs to {owners} expression roots; expected exactly one.");
        }
    }

    /// <summary>
    /// The tag sub-cube is independent of <see cref="SharedRootPosition"/>.
    /// It spells every declaration route that can emit a tag argument. Shape
    /// and entity fields share <c>FieldTagRoots</c>; both transition owners
    /// share <c>TransitionParamTagRoots</c>. Function parameters use their own
    /// route. All three helpers return empty
    /// scope with no executable entry guards. Meanwhile,
    /// <c>TagAttributes_AreEmittedOnlyForFieldsAndParameters</c>
    /// derives the emitter-side population and
    /// <c>EveryAstEdgeAnEmitterLowers_IsReachableFromTheBinderRoots</c>
    /// derives the broader lowered-edge population.
    /// </summary>
    [Fact]
    public void EveryEmittedTagArgumentRoute_IsAnExpressionRoot()
    {
        var module = TrulicParser.Parse(TagArgumentRouteFixture("0.0"));
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single(d => d.Name == "ShapeOwner");
        var entity = module.Declarations.OfType<EntityDeclarationSyntax>().Single(d => d.Name == "EntityOwner");
        var shapeTransition = module.Declarations.OfType<ShapeDeclarationSyntax>()
            .Single(d => d.Name == "ShapeTransitionOwner");
        var entityTransition = module.Declarations.OfType<EntityDeclarationSyntax>()
            .Single(d => d.Name == "EntityTransitionOwner");
        var function = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();

        var expected = new SyntaxView[]
        {
            shape.Fields.Single().Tags.Single().Args.Single().Value!,
            entity.Fields.Single(f => f.Name == "Amount").Tags.Single().Args.Single().Value!,
            function.Params.Single().Tags.Single().Args.Single().Value!,
            shapeTransition.Transitions!.Entries.Single().Params.Single().Tags.Single().Args.Single().Value!,
            entityTransition.Transitions!.Entries.Single().Params.Single().Tags.Single().Args.Single().Value!,
        };
        Assert.Equal(5, expected.Length);

        var roots = ExpressionRootEnumerator.Enumerate(module).ToList();
        Assert.All(expected, value =>
        {
            var root = Assert.Single(roots, candidate => ReferenceEquals(candidate.Node, value));
            Assert.Empty(root.Scope);
            Assert.Null(root.Types);
        });

        var diagnostics = DivisionGuardAnalyzer.Analyze(module).ToList();
        Assert.Equal(5, diagnostics.Count);
        Assert.All(diagnostics, diagnostic =>
            Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, diagnostic.Code));
    }

    [Fact]
    public void EntryGuards_FollowEachOwnersRuntimeSequence()
    {
        var diagnostics = Analyze("""
            module Test.DivisionRoots
            error E { Bad }

            type Ratio: Decimal
              check value != 0.0 rejects E.Bad
              check 1.0 / value > 0.0 rejects E.Bad

            pure F(a: Decimal, b: Decimal): Rational
              rejects E
              check b != 0.0 rejects E.Bad
              check a / b > 0.0 rejects E.Bad
            { return a / b }

            shape S {
              A: Decimal
              B: Decimal
              check B != 0.0 rejects E.Bad
              check A / B > 0.0 rejects E.Bad
            }

            union St {
              Draft
              Done(Amount: Decimal)
            }
            entity Ent {
              Id: Uuid
              Status: St
              Amount: Decimal
              transitions on Status {
                Go(a: Decimal, b: Decimal) {
                  Draft => Done(a / b)
                    check b != 0.0 rejects E.Bad
                    check a / b > 0.0 rejects E.Bad
                    with { Amount: a / b }
                }
              }
            }
            """);

        // A function's and a transition's checks short-circuit; a shape's
        // and an alias's run independently, since the boundary parser runs
        // every one of them.
        Assert.Equal(
            ["6:15 `value`", "18:13 `B`"],
            diagnostics.Select(d => $"{d.Location.Line}:{d.Location.Column} `{(d.Message.Contains("`value`") ? "value" : "B")}`"));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code));
    }

    [Fact]
    public void ARejectionPayload_UsesTheFailedCurrentCheck()
    {
        Assert.Empty(Analyze("""
            module Test.DivisionRoots
            error E { Bad(Amount: Decimal) }

            type Ratio: Decimal
              check value == 0.0 rejects E.Bad(1.0 / value)

            pure F(a: Decimal, b: Decimal): Rational
              rejects E
              check b == 0.0 rejects E.Bad(a / b)
            { return a }

            shape S {
              A: Decimal
              B: Decimal
              check B == 0.0 rejects E.Bad(A / B)
            }

            union St {
              Draft
              Done
            }
            entity Ent {
              Id: Uuid
              Status: St
              Amount: Decimal
              transitions on Status {
                Go(a: Decimal, b: Decimal) {
                  Draft => Done
                    check b == 0.0 rejects E.Bad(a / b)
                }
              }
            }
            """));
    }

    [Fact]
    public void ATransitionParameter_ShadowingANonNumericField_TakesItsOwnType()
    {
        var diagnostic = Assert.Single(Analyze("""
            module Test.DivisionRoots
            union St {
              Draft
              Done(Amount: Decimal)
            }
            entity Ent {
              Id: Uuid
              Status: St
              Divisor: LocalDateTime
              transitions on Status {
                Go(Divisor: Decimal) {
                  Draft => Done(1.0 / Divisor)
                }
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, diagnostic.Code);
        Assert.Contains("`Divisor`", diagnostic.Message);
    }

    [Fact]
    public void AClaimBinding_InheritsANonNumericParametersType()
    {
        Assert.DoesNotContain(Analyze("""
            module Test.DivisionRoots
            pure F(d: LocalDateTime): Rational
            {
              return 1.0

              verify "claim scope" forall (x: Decimal, d) { (x) == 1.0 / d }
            }
            """), diagnostic => diagnostic.Code == DiagnosticCodes.DivisionByZeroNotGuarded);
    }

    [Fact]
    public void ClaimBindings_ShadowANonNumericParameter()
    {
        var diagnostic = Assert.Single(Analyze("""
            module Test.DivisionRoots
            pure F(d: LocalDateTime): Rational
            {
              return 1.0

              verify "claim scope" forall (d: Decimal) { (d) == 1.0 / d }
            }
            """));

        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, diagnostic.Code);
        Assert.Contains("`d`", diagnostic.Message);
    }

    private static string SharedRootFixture(SharedRootPosition position, string divisor) => position switch
    {
        SharedRootPosition.FunctionBody => $$"""
            module Test.DivisionRoots
            pure F(): Rational { return 1.0 / {{divisor}} }
            """,
        SharedRootPosition.FunctionCheckCondition => $$"""
            module Test.DivisionRoots
            error E { Bad }
            pure F(): Rational rejects E
              check 1.0 / {{divisor}} > 0.0 rejects E.Bad
            { return 1.0 }
            """,
        SharedRootPosition.FunctionCheckRejectsPayload => $$"""
            module Test.DivisionRoots
            error E { Bad(Amount: Decimal) }
            pure F(a: Decimal): Rational rejects E
              check a > 0.0 rejects E.Bad(1.0 / {{divisor}})
            { return a }
            """,
        SharedRootPosition.AliasCheckCondition => $$"""
            module Test.DivisionRoots
            error E { Bad }
            type Ratio: Decimal
              check 1.0 / {{divisor}} > 0.0 rejects E.Bad
            """,
        SharedRootPosition.AliasCheckRejectsPayload => $$"""
            module Test.DivisionRoots
            error E { Bad(Amount: Decimal) }
            type Ratio: Decimal
              check value > 0.0 rejects E.Bad(1.0 / {{divisor}})
            """,
        SharedRootPosition.ShapeCheckCondition => $$"""
            module Test.DivisionRoots
            error E { Bad }
            shape S {
              Amount: Decimal
              check 1.0 / {{divisor}} > 0.0 rejects E.Bad
            }
            """,
        SharedRootPosition.ShapeCheckRejectsPayload => $$"""
            module Test.DivisionRoots
            error E { Bad(Amount: Decimal) }
            shape S {
              Amount: Decimal
              check Amount > 0.0 rejects E.Bad(1.0 / {{divisor}})
            }
            """,
        SharedRootPosition.TransitionCheckCondition => TransitionFixture(
            $"check 1.0 / {divisor} > 0.0 rejects E.Bad"),
        SharedRootPosition.TransitionCheckRejectsPayload => TransitionFixture(
            $"check a > 0.0 rejects E.Amount(1.0 / {divisor})"),
        SharedRootPosition.TransitionTarget => TransitionFixture(
            $"target {divisor}"),
        SharedRootPosition.TransitionWithUpdate => TransitionFixture(
            $"with {divisor}"),
        SharedRootPosition.BlockInitRecord => $$"""
            module Test.DivisionRoots
            union Ev { Bumped(Amount: Decimal) }
            shape Tally {
              Count: Decimal
              transitions {
                init { Count: 1.0 / {{divisor}} }
                Ev { Bumped: _ => unchanged }
              }
            }
            """,
        SharedRootPosition.FactWithUpdate => $$"""
            module Test.DivisionRoots
            union Ev { Bumped(Amount: Decimal) }
            shape Tally {
              Count: Decimal
              transitions {
                init { Count: 0.0 }
                Ev { Bumped evt: _ => with { Count: 1.0 / {{divisor}} } }
              }
            }
            """,
        SharedRootPosition.ExampleValue => $$"""
            module Test.DivisionRoots
            shape S {
              Amount: Decimal
              example X { Amount: 1.0 / {{divisor}} }
            }
            """,
        SharedRootPosition.VerifyInput => $$"""
            module Test.DivisionRoots
            pure F(a: Decimal): Rational
            {
              return a

              verify "row" { (1.0 / {{divisor}}) == 1.0 }
            }
            """,
        SharedRootPosition.VerifyEqualityExpectation => $$"""
            module Test.DivisionRoots
            pure F(a: Decimal): Rational
            {
              return a

              verify "row" { (1.0) == 1.0 / {{divisor}} }
            }
            """,
        SharedRootPosition.VerifyRejectsExpectation => $$"""
            module Test.DivisionRoots
            error E { Bad(Amount: Decimal) }
            pure F(a: Decimal): Rational rejects E
            {
              return a

              verify "row" { (a) rejects E.Bad(1.0 / {{divisor}}) }
            }
            """,
        SharedRootPosition.VerifyEmitsExpectation => $$"""
            module Test.DivisionRoots
            union Ev { Done(Amount: Decimal) }
            pure F(a: Decimal): Rational
            {
              return a

              verify "row" { (a) == a emits [Ev.Done(1.0 / {{divisor}})] }
            }
            """,
        SharedRootPosition.VerifyIsValueExpectation => $$"""
            module Test.DivisionRoots
            union Outcome {
              Value(Amount: Decimal)
              Empty
            }
            pure F(a: Decimal): Outcome
            {
              return Outcome.Value(a)

              verify "row" { (1.0) == Outcome.Value(1.0 / {{divisor}}) }
            }
            """,
        SharedRootPosition.VerifyPatternField => $$"""
            module Test.DivisionRoots
            shape Outcome {
              Amount: Decimal
            }
            pure F(a: Decimal): Outcome
            {
              return Outcome { Amount: a }

              verify "row" { (a) is { Amount: 1.0 / {{divisor}} } }
            }
            """,
        SharedRootPosition.VerifyPatternPredicate => $$"""
            module Test.DivisionRoots
            pure F(a: Decimal): Rational
            {
              return a

              verify "row" { (a) is { 1.0 / {{divisor}} > 0.0 } }
            }
            """,
        SharedRootPosition.ForallInput => $$"""
            module Test.DivisionRoots
            pure F(a: Decimal): Rational
            {
              return a

              verify "row" forall (d: Decimal) { (1.0 / {{divisor}}) == d }
            }
            """,
        SharedRootPosition.ForallWhere => $$"""
            module Test.DivisionRoots
            pure F(a: Decimal): Rational
            {
              return a

              verify "row" forall (d: Decimal) where 1.0 / {{divisor}} > 0.0 { (d) == d }
            }
            """,
        SharedRootPosition.ForallExpectation => $$"""
            module Test.DivisionRoots
            pure F(a: Decimal): Rational
            {
              return a

              verify "row" forall (a: Decimal) { (a) == 1.0 / {{divisor}} }
            }
            """,
        SharedRootPosition.ShapeFieldTagArgument => TagArgumentFixture("shape-field", divisor),
        SharedRootPosition.EntityFieldTagArgument => TagArgumentFixture("entity-field", divisor),
        SharedRootPosition.FunctionParameterTagArgument => TagArgumentFixture("function-parameter", divisor),
        SharedRootPosition.ShapeTransitionParameterTagArgument =>
            TagArgumentFixture("shape-transition-parameter", divisor),
        SharedRootPosition.EntityTransitionParameterTagArgument =>
            TagArgumentFixture("entity-transition-parameter", divisor),
        SharedRootPosition.TransitionVerifyInput => $$"""
            module Test.DivisionRoots
            union St {
              Draft
              Done(Amount: Decimal)
            }
            entity Ent {
              Id: Uuid
              Status: St
              Amount: Decimal
              example Start {
                Id: "11111111-1111-1111-1111-111111111111"
                Status: St.Draft
                Amount: 0.0
              }
              transitions on Status {
                Go(a: Decimal) { Draft => Done(a) }
                verify "row" { Go(Ent.Start, 1.0 / {{divisor}}) is { Amount: 1.0 } }
              }
            }
            """,
        SharedRootPosition.TransitionVerifyEqualityExpectation => TransitionVerifyFixture(
            $"Go(Ent.Start, 1.0) == 1.0 / {divisor}"),
        SharedRootPosition.TransitionVerifyPatternExpectation => TransitionVerifyFixture(
            $"Go(Ent.Start, 1.0) is {{ Amount: 1.0 / {divisor} }}"),
        SharedRootPosition.TransitionVerifyPatternPredicate => TransitionVerifyFixture(
            $"Go(Ent.Start, 1.0) is {{ Amount: > 1.0 / {divisor} }}"),
        SharedRootPosition.TransitionVerifyRejectsExpectation => TransitionVerifyFixture(
            $"Go(Ent.Start, 1.0) rejects E.Amount(1.0 / {divisor})"),
        SharedRootPosition.FactRowInput => FactRowFixture(
            $"[Ev.Bumped(1.0 / {divisor})] is {{ Count: 1.0 }}"),
        SharedRootPosition.FactRowEqualityExpectation => FactRowFixture(
            $"[Ev.Bumped(1.0)] == 1.0 / {divisor}"),
        SharedRootPosition.FactRowPatternExpectation => FactRowFixture(
            $"[Ev.Bumped(1.0)] is {{ Count: 1.0 / {divisor} }}"),
        SharedRootPosition.FactRowPatternPredicate => FactRowFixture(
            $"[Ev.Bumped(1.0)] is {{ Count: > 1.0 / {divisor} }}"),
        SharedRootPosition.FactRowRejectsExpectation => FactRowFixture(
            $"[Ev.Bumped(1.0)] rejects E.Amount(1.0 / {divisor})"),
        _ => throw new ArgumentOutOfRangeException(nameof(position)),
    };

    private static string TagArgumentFixture(string route, string divisor) => route switch
    {
        "shape-field" => $$"""
            module Test.DivisionRoots
            tag Owner { Amount: Decimal }
            shape S {
              @Owner(Amount: 1.0 / {{divisor}})
              Amount: Decimal
            }
            """,
        "entity-field" => $$"""
            module Test.DivisionRoots
            tag Owner { Amount: Decimal }
            entity E {
              Id: Uuid
              @Owner(Amount: 1.0 / {{divisor}})
              Amount: Decimal
            }
            """,
        "function-parameter" => $$"""
            module Test.DivisionRoots
            tag Owner { Amount: Decimal }
            pure F(a: @Owner(Amount: 1.0 / {{divisor}}) Decimal): Rational
            { return a }
            """,
        "shape-transition-parameter" => TagArgumentTransitionFixture("shape", divisor),
        "entity-transition-parameter" => TagArgumentTransitionFixture("entity", divisor),
        _ => throw new ArgumentOutOfRangeException(nameof(route)),
    };

    private static string TagArgumentTransitionFixture(string owner, string divisor)
    {
        var declaration = owner switch
        {
            "shape" => "shape S {",
            "entity" => "entity S {\n  Id: Uuid",
            _ => throw new ArgumentOutOfRangeException(nameof(owner)),
        };

        return $$"""
            module Test.DivisionRoots
            tag Owner { Amount: Decimal }
            union St {
              Draft
              Done
            }
            {{declaration}}
              Status: St
              transitions on Status {
                Go(a: @Owner(Amount: 1.0 / {{divisor}}) Decimal) { Draft => Done }
              }
            }
            """;
    }

    private static string TagArgumentRouteFixture(string divisor) => $$"""
        module Test.DivisionRoots
        tag Owner { Amount: Decimal }
        union St {
          Draft
          Done
        }
        shape ShapeOwner {
          @Owner(Amount: 1.0 / {{divisor}})
          Amount: Decimal
        }
        entity EntityOwner {
          Id: Uuid
          Status: St
          @Owner(Amount: 1.0 / {{divisor}})
          Amount: Decimal
        }
        pure FunctionOwner(a: @Owner(Amount: 1.0 / {{divisor}}) Decimal): Rational
        { return a }
        shape ShapeTransitionOwner {
          Status: St
          transitions on Status {
            Go(a: @Owner(Amount: 1.0 / {{divisor}}) Decimal) { Draft => Done }
          }
        }
        entity EntityTransitionOwner {
          Id: Uuid
          Status: St
          transitions on Status {
            Go(a: @Owner(Amount: 1.0 / {{divisor}}) Decimal) { Draft => Done }
          }
        }
        """;

    private static string TransitionVerifyFixture(string assertion) => $$"""
        module Test.DivisionRoots
        error E { Amount(Value: Decimal) }
        union St {
          Draft
          Done(Amount: Decimal)
        }
        entity Ent {
          Id: Uuid
          Status: St
          Amount: Decimal
          example Start {
            Id: "11111111-1111-1111-1111-111111111111"
            Status: St.Draft
            Amount: 0.0
          }
          transitions on Status {
            Go(a: Decimal) { Draft => Done(a) }
            verify "row" { {{assertion}} }
          }
        }
        """;

    private static string FactRowFixture(string assertion) => $$"""
        module Test.DivisionRoots
        error E { Amount(Value: Decimal) }
        union Ev { Bumped(Amount: Decimal) }
        shape Tally {
          Count: Decimal
          transitions {
            init { Count: 0.0 }
            Ev { Bumped: _ => unchanged }
            verify "row" { {{assertion}} }
          }
        }
        """;

    private static string TransitionFixture(string position)
    {
        var arrow = position switch
        {
            var value when value.StartsWith("check ", StringComparison.Ordinal) =>
                $"Draft => Done(1.0)\n        {value}",
            var value when value.StartsWith("target ", StringComparison.Ordinal) =>
                $"Draft => Done(1.0 / {value.Substring(7)})",
            var value when value.StartsWith("with ", StringComparison.Ordinal) =>
                $"Draft => Done(1.0)\n        with {{ Amount: 1.0 / {value.Substring(5)} }}",
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };

        return $$"""
            module Test.DivisionRoots
            error E {
              Bad
              Amount(Value: Decimal)
            }
            union St {
              Draft
              Done(Amount: Decimal)
            }
            entity Ent {
              Id: Uuid
              Status: St
              Amount: Decimal
              example Start {
                Id: "11111111-1111-1111-1111-111111111111"
                Status: St.Draft
                Amount: 0.0
              }
              transitions on Status {
                Go(a: Decimal) {
                  {{arrow}}
                }
              }
            }
            """;
    }

    // ---- Integer `.mod` and `.rem` divisor guards (#1484) ----

    [Theory]
    [InlineData("mod")]
    [InlineData("rem")]
    public void RemainderCall_UnguardedDivisor_IsError(string op)
    {
        var diags = Analyze($$"""
            module Test.RemDiv
            pure Bucket(a: Integer, d: Integer): Integer
            { return a.{{op}}(d) }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code);
        Assert.Contains("`d`", d.Message);
    }

    [Theory]
    [InlineData("mod")]
    [InlineData("rem")]
    public void RemainderCall_ExpressionAndQualifiedReceiver_UnguardedDivisor_IsError(string op)
    {
        var diags = Analyze($$"""
            module Test.RemDivShapes
            shape Pair { X: Integer, Y: Integer }
            pure Both(p: Pair, d: Integer): Integer
            {
              let a = (p.X + 1).{{op}}(d)
              return p.Y.{{op}}(d)
            }
            """);

        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code));
    }

    [Theory]
    [InlineData("mod")]
    [InlineData("rem")]
    public void RemainderCall_LiteralZero_IsError(string op)
    {
        var diags = Analyze($$"""
            module Test.RemZero
            pure Bad(a: Integer): Integer
            { return a.{{op}}(0) }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, d.Code);
    }

    [Theory]
    [InlineData("mod")]
    [InlineData("rem")]
    public void RemainderCall_GuardedOrNonZeroLiteral_IsAccepted(string op)
    {
        Assert.Empty(Analyze($$"""
            module Test.RemGuarded
            error MathError { Zero }
            type NonZero: Integer check value != 0 rejects MathError.Zero
            pure Lit(a: Integer): Integer
            { return a.{{op}}(-3) }
            pure Checked(a: Integer, d: Integer): Integer
              rejects MathError
              check d != 0 rejects MathError.Zero
            { return a.{{op}}(d) }
            pure Aliased(a: Integer, d: NonZero): Integer
            { return a.{{op}}(d) }
            """));
    }

    [Theory]
    [InlineData("mod")]
    [InlineData("rem")]
    public void RemainderCall_OnRefusedReceiverOrDivisor_DoesNotStackTrulic2053(string op)
    {
        static IReadOnlyList<Diagnostic> ErrorsOf(string source) =>
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error
                    && d.Code != DiagnosticCodes.MissingHappyPathVerification)
                .ToList();

        var onDecimal = Assert.Single(ErrorsOf($$"""
            module Test.RemBadDecimal
            pure Bad(x: Decimal, d: Integer): Integer
            { return x.{{op}}(d) }
            """));
        Assert.Equal(DiagnosticCodes.IntrinsicMemberReceiver, onDecimal.Code);

        var onBytes = Assert.Single(ErrorsOf($$"""
            module Test.RemBadBytes
            pure Bad(x: Bytes, d: Integer): Integer
            { return x.{{op}}(d) }
            """));
        Assert.Equal(DiagnosticCodes.BytesMemberReceiver, onBytes.Code);

        var onShape = Assert.Single(ErrorsOf($$"""
            module Test.RemBadShape
            shape Box { Value: Integer }
            pure Bad(x: Box, d: Integer): Integer
            { return x.{{op}}(d) }
            """));
        Assert.Equal(DiagnosticCodes.IntrinsicCallTypeMismatch, onShape.Code);

        var onStringDivisor = Assert.Single(ErrorsOf($$"""
            module Test.RemBadStrDiv
            pure Bad(a: Integer): Integer
            { return a.{{op}}("a") }
            """));
        Assert.Equal(DiagnosticCodes.IntrinsicArgumentType, onStringDivisor.Code);

        var onDecimalDivisor = Assert.Single(ErrorsOf($$"""
            module Test.RemBadDecDiv
            pure Bad(a: Integer, d: Decimal): Integer
            { return a.{{op}}(d) }
            """));
        Assert.Equal(DiagnosticCodes.IntrinsicArgumentType, onDecimalDivisor.Code);

        var onBranchBoolDivisor = Assert.Single(ErrorsOf($$"""
            module Test.RemBadBranchBool
            pure Bad(a: Integer, b: Boolean): Integer
            { return a.{{op}}(b ? true : 1) }
            """));
        Assert.Equal(DiagnosticCodes.IntrinsicArgumentType, onBranchBoolDivisor.Code);

        var onBranchStringDivisor = Assert.Single(ErrorsOf($$"""
            module Test.RemBadBranchStr
            pure Bad(a: Integer, b: Boolean): Integer
            { return a.{{op}}(b ? 1 : "a") }
            """));
        Assert.Equal(DiagnosticCodes.IntrinsicArgumentType, onBranchStringDivisor.Code);

        // Positive control: a branching Integer divisor that may be zero still requires TRULIC2053.
        var onBranchZeroDivisor = Assert.Single(ErrorsOf($$"""
            module Test.RemBranchZero
            pure Bad(a: Integer, b: Boolean): Integer
            { return a.{{op}}(b ? 0 : 1) }
            """));
        Assert.Equal(DiagnosticCodes.DivisionByZeroNotGuarded, onBranchZeroDivisor.Code);
    }
}
