using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis.Mutation;

/// <summary>
/// The five edits #755 adds to the catalog: argument and parameter
/// transposition, rounding precision steps, variant steps in value positions,
/// and guard deletion. Each fixture pins the exact edits of the operator under
/// test, in both directions, and the sites it must leave alone.
/// </summary>
public class MutationCatalogV2Tests
{
    private static IReadOnlyList<MutationVariant> Generate(string source) =>
        MutationVariantGenerator.Generate(MutationVariantGoldenTests.ParseAnalysisClean(source));

    private static string[] Edits(IReadOnlyList<MutationVariant> variants, MutationOp op) =>
        variants.Where(v => v.Op == op).Select(v => $"{v.Original} -> {v.Replacement}").ToArray();

    private static IEnumerable<Diagnostic> Errors(MutationVariant variant) =>
        SemanticAnalyzer.Analyze([variant.Module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);

    // ---- Argument transposition -------------------------------------------------

    private const string CallsFixture = """
        module Probe.Transpose

        type Money: Rational

        pure Margin(revenue: Money, cost: Money, rate: Decimal): Rational
          verify "margin" {
            (100.0, 40.0, 1.0) == 60.0
          }
        {
          return (revenue.Value - cost.Value) * rate;
        }

        pure Report(earned: Money, spent: Money): Rational
          verify "report" {
            (100.0, 40.0) == 60.0
            (50.0, 50.0) == 0.0
          }
        {
          return Margin(earned, spent, 1.0) + Margin(earned, earned, 0.0);
        }
        """;

    [Fact]
    public void ACall_SwapsOnlyAdjacentArgumentsOfOneDeclaredType()
    {
        var variants = Generate(CallsFixture);

        // `revenue, cost` share Money and swap; `cost, rate` do not. The second
        // call passes `earned` twice, so its swap is the original and declines.
        Assert.Equal(
            ["Margin(earned, spent, 1.0) -> Margin(spent, earned, 1.0)"],
            Edits(variants, MutationOp.ArgumentTransposition));
        var swap = Assert.Single(variants, v => v.Op == MutationOp.ArgumentTransposition);
        Assert.Equal("Probe.Transpose.Report", swap.TargetFqn);
        Assert.Empty(Errors(swap));
    }

    [Fact]
    public void AReceiverCall_SwapsItsReceiverAndArgumentsToo()
    {
        var variants = Generate("""
            module Probe.TransposeReceiver

            pure Diff(p: Integer, q: Integer): Integer
              verify "diff" {
                (5, 2) == 3
              }
            {
              return p - q;
            }

            pure Spread(p: Integer, x: Integer, y: Integer): Integer
              verify "spread" {
                (1, 5, 2) == 4
              }
            {
              return p + x - y;
            }

            pure Use(a: Integer, b: Integer): Integer
              verify "use" {
                (5, 2) == 7
              }
            {
              return a.Diff(b) + a.Spread(b, 0);
            }
            """);

        Assert.Equal(
            ["a.Diff(b) -> b.Diff(a)", "a.Spread(b, 0) -> a.Spread(0, b)"],
            Edits(variants, MutationOp.ArgumentTransposition));
        Assert.All(variants.Where(v => v.Op == MutationOp.ArgumentTransposition), v => Assert.Empty(Errors(v)));
    }

    // ---- Parameter transposition ------------------------------------------------

    [Fact]
    public void ABody_ReadsTwoSameTypedParametersInEachOthersPlace()
    {
        var variants = Generate(CallsFixture);

        // Margin: (revenue, cost) share Money; (cost, rate) do not. Report:
        // (earned, spent) share Money.
        Assert.Equal(
            [
                "(revenue: Money, cost: Money) -> (cost: Money, revenue: Money)",
                "(earned: Money, spent: Money) -> (spent: Money, earned: Money)",
            ],
            Edits(variants, MutationOp.ParameterTransposition));

        var margin = variants.Single(v => v.Op == MutationOp.ParameterTransposition
            && v.TargetFqn == "Probe.Transpose.Margin");
        Assert.Empty(Errors(margin));
        var body = margin.Module.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>()
            .Single(f => f.Name == "Margin").Body!;
        Assert.Equal(
            "(cost.Value - revenue.Value) * rate",
            Trulic.Compiler.CodeGen.TrulicExpressionFormatter.Format(
                ((Trulic.Compiler.Ast.ReturnStatement)body.Statements[0]).Value));
    }

    /// <summary>A parameter that heads a member call is a read of it too, so
    /// the swap renames the receiver as well as the argument.</summary>
    [Theory]
    [InlineData("value.startsWith(prefix)", "prefix.startsWith(value)")]
    [InlineData("value.replace(prefix, \"\") == \"lic\"", "prefix.replace(value, \"\") == \"lic\"")]
    [InlineData("value.Length > prefix.Length", "prefix.Length > value.Length")]
    public void AParameterThatHeadsAMemberCall_IsSwappedToo(string body, string swapped)
    {
        var variants = Generate($$"""
            module Probe.TransposeHead

            pure Read(value: String, prefix: String): Boolean
              verify "read" {
                ("trulic", "tru") == true
              }
            {
              return {{body}};
            }
            """);

        var variant = Assert.Single(variants, v => v.Op == MutationOp.ParameterTransposition);
        var read = variant.Module.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>().Single().Body!;
        Assert.Equal(
            swapped,
            Trulic.Compiler.CodeGen.TrulicExpressionFormatter.Format(
                ((Trulic.Compiler.Ast.ReturnStatement)read.Statements[0]).Value));
    }

    /// <summary><c>a.equalsIgnoringCase(b)</c> is symmetric by its definition,
    /// so its swap is the original and declines, as <c>a == b</c> does; a
    /// member that is not symmetric still swaps.</summary>
    [Fact]
    public void ASymmetricMemberCall_Declines()
    {
        var variants = Generate("""
            module Probe.TransposeSymmetricMember

            pure Same(a: String, b: String): Boolean
              verify "same" {
                (a: "a", b: "A") == true
              }
            {
              return a.equalsIgnoringCase(b);
            }

            pure Prefix(a: String, b: String): Boolean
              verify "prefix" {
                (a: "ab", b: "a") == true
              }
            {
              return a.startsWith(b);
            }
            """);

        var swapped = Assert.Single(variants, v => v.Op == MutationOp.ParameterTransposition);
        Assert.Equal("Probe.TransposeSymmetricMember.Prefix", swapped.TargetFqn);
    }

    /// <summary>The two new intrinsic replacements: a case-insensitive
    /// equality becomes the case-sensitive one, so a row set that never
    /// differs in case cannot tell them apart, and a join reverses its parts,
    /// not the joined text.</summary>
    [Fact]
    public void EqualsIgnoringCaseAndJoin_HaveTheirIntrinsicReplacements()
    {
        var variants = Generate("""
            module Probe.IntrinsicReplacements

            pure Same(a: String, b: String): Boolean
              verify "same" {
                (a: "a", b: "A") == true
              }
            {
              return a.equalsIgnoringCase(b);
            }

            pure Glued(values: List<String>): String
              verify "glued" {
                (["a", "b"]) == "a,b"
              }
            {
              return values.join(",");
            }
            """);

        Assert.Equal(
            ["a.equalsIgnoringCase(b) -> a == b", "values.join(\",\") -> values.Reverse.join(\",\")"],
            Edits(variants, MutationOp.IntrinsicCallReplacement));
        Assert.All(variants.Where(v => v.Op == MutationOp.IntrinsicCallReplacement), v => Assert.Empty(Errors(v)));
    }

    /// <summary>A join over a receiver whose every result is an empty
    /// <c>[]</c> has no order to reverse, and the reversed receiver loses the
    /// contract that types the literal, so the reversal declines; a receiver
    /// that holds parts still reverses.</summary>
    [Theory]
    [InlineData("[]", "\"\"", null)]
    [InlineData("(if (flag) { [] } else { [] })", "\"\"", null)]
    [InlineData("parts", "\"a|b\"", "parts.Reverse.join(\"|\")")]
    public void AJoinReversal_DeclinesOnAStaticallyEmptyReceiver(string receiver, string expected, string? reversed)
    {
        var variants = Generate($$"""
            module Probe.JoinReversal

            pure Glue(flag: Boolean, parts: List<String>): String
              verify "glued" {
                (flag: true, parts: ["a", "b"]) == {{expected}}
              }
            {
              return {{receiver}}.join("|");
            }
            """);

        var replacements = variants.Where(v => v.Op == MutationOp.IntrinsicCallReplacement).ToList();
        Assert.Equal(reversed is null ? Array.Empty<string>() : new[] { reversed }, replacements.Select(v => v.Replacement).ToArray());
        Assert.All(replacements, v => Assert.Empty(Errors(v)));
    }

    [Fact]
    public void AParameterTheBodyDoesNotRead_StillSwapsWhenItsPartnerIsRead()
    {
        var variants = Generate("""
            module Probe.TransposeOneRead

            pure First(a: Integer, b: Integer): Integer
              verify "first" {
                (3, 4) == 3
              }
            {
              return a;
            }
            """);

        Assert.Equal(
            ["(a: Integer, b: Integer) -> (b: Integer, a: Integer)"],
            Edits(variants, MutationOp.ParameterTransposition));
    }

    [Fact]
    public void APairTheBodyBindsAgain_Declines()
    {
        // Renamed into the lambda parameter, the `let` or the arm binding, the
        // read would name the binder, not the other parameter.
        var variants = Generate("""
            module Probe.TransposeShadow

            union Opt {
              Has(V: Integer)
              Empty
            }

            pure Lam(a: Integer, b: Integer, xs: List<Integer>): Integer
              verify "lam" {
                (1, 2, [3, 4]) == 2
              }
            {
              return xs.count(b => b > a);
            }

            pure LetShadow(a: Integer, b: Integer): Integer
              verify "lets" {
                (1, 2) == 4
              }
            {
              let b = a + 1;
              return b + a + 1;
            }

            pure ArmShadow(a: Integer, b: Integer, o: Opt): Integer
              verify "arm" {
                (1, 2, Opt.Has(5)) == 6
                (1, 2, Opt.Empty) == 2
              }
            {
              return match o {
                Has(b) => b + a
                Empty => b
              };
            }
            """);

        Assert.Empty(Edits(variants, MutationOp.ParameterTransposition));
    }

    [Fact]
    public void APairTheBodyReadsSymmetrically_Declines_AtTheParameterAndAtTheCall()
    {
        // `a + b` and `a == b` give the same value with a and b swapped, so the
        // swap is the original and no row can tell it apart. `a - b` does not.
        var variants = Generate("""
            module Probe.TransposeSymmetric

            pure Sum(a: Integer, b: Integer): Integer
              verify "sum" {
                (1, 2) == 3
              }
            {
              return a * 2 + b * 2;
            }

            pure Same(a: Decimal, b: Decimal): Boolean
              verify "same" {
                (1.0, 2.0) == false
              }
            {
              return a == b;
            }

            pure Joined(a: String, b: String): String
              verify "joined" {
                ("x", "y") == "xy"
              }
            {
              return a + b;
            }

            pure Gap(a: Integer, b: Integer): Integer
              verify "gap" {
                (5, 2) == 3
              }
            {
              return a - b;
            }

            pure Use(x: Integer, y: Integer): Integer
              verify "use" {
                (5, 2) == 10
              }
            {
              return Sum(x, y) + Gap(x, y);
            }
            """);

        // String `+` joins in order, so it is not symmetric.
        Assert.Equal(
            [
                "(a: String, b: String) -> (b: String, a: String)",
                "(a: Integer, b: Integer) -> (b: Integer, a: Integer)",
                "(x: Integer, y: Integer) -> (y: Integer, x: Integer)",
            ],
            Edits(variants, MutationOp.ParameterTransposition));
        Assert.Equal(
            ["Gap(x, y) -> Gap(y, x)"],
            Edits(variants, MutationOp.ArgumentTransposition));
    }

    [Fact]
    public void OperandsThatCall_DoNotTradePlaces()
    {
        // The calls run in order and the first rejection wins: with a = -1
        // and b = 200, `Risky(a) + Risky(b)` rejects Low and the swap rejects
        // High. So the pair is not symmetric, at the parameter or at the call,
        // and neither is a pair of arguments that call.
        var variants = Generate("""
            module Probe.TransposeCalls

            error RiskError {
              Low
              High
            }

            pure Risky(n: Integer): Integer
              rejects RiskError
              verify "risky" {
                (5) == 5
                (-1) rejects RiskError.Low
                (200) rejects RiskError.High
              }
            {
              if (n < 0) {
                reject RiskError.Low;
              }
              if (n > 100) {
                reject RiskError.High;
              }
              return n;
            }

            pure Both(a: Integer, b: Integer): Integer
              rejects RiskError
              verify "both" {
                (1, 2) == 3
                (-1, 200) rejects RiskError.Low
              }
            {
              return Risky(a) + Risky(b);
            }

            pure Use(x: Integer, y: Integer): Integer
              rejects RiskError
              verify "use" {
                (1, 2) == 3
              }
            {
              return Both(x, y);
            }

            pure Sum(a: Integer, b: Integer): Integer
              verify "sum" {
                (1, 2) == 3
              }
            {
              return a + b;
            }

            pure Feed(n: Integer, m: Integer): Integer
              rejects RiskError
              verify "feed" {
                (1, 2) == 3
              }
            {
              return Sum(Risky(n), Risky(m)) + Sum(n, m);
            }
            """);

        Assert.Contains(
            "(a: Integer, b: Integer) -> (b: Integer, a: Integer)",
            Edits(variants, MutationOp.ParameterTransposition));
        Assert.Contains("Both(x, y) -> Both(y, x)", Edits(variants, MutationOp.ArgumentTransposition));
        // `Sum` itself is symmetric, but its arguments call `Risky`: with
        // n = -1 and m = 200 the swap rejects High where the original
        // rejects Low. `Sum(n, m)` still declines.
        Assert.Contains("Sum(Risky(n), Risky(m)) -> Sum(Risky(m), Risky(n))", Edits(variants, MutationOp.ArgumentTransposition));
        Assert.DoesNotContain("Sum(n, m) -> Sum(m, n)", Edits(variants, MutationOp.ArgumentTransposition));
    }

    [Fact]
    public void AnImportedCallee_IsReadThroughItsOwnModule()
    {
        // The imported `Gap` reads its pair asymmetrically and `Sum`
        // symmetrically; the caller's own analysis has typed neither body.
        var lib = TrulicParser.Parse("""
            module Probe.TransposeLib

            pure Gap(a: Integer, b: Integer): Integer
              verify "gap" {
                (5, 2) == 3
              }
            {
              return a - b;
            }

            pure Sum(a: Integer, b: Integer): Integer
              verify "sum" {
                (5, 2) == 7
              }
            {
              return a + b;
            }
            """);
        var app = TrulicParser.Parse("""
            module Probe.TransposeApp

            import Probe.TransposeLib

            pure Use(x: Integer, y: Integer): Integer
              verify "use" {
                (5, 2) == 10
              }
            {
              return Gap(x, y) + Sum(x, y);
            }
            """);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([app, lib]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        var variants = MutationVariantGenerator.Generate(app, [app, lib]);

        Assert.Equal(["Gap(x, y) -> Gap(y, x)"], Edits(variants, MutationOp.ArgumentTransposition));
    }

    [Fact]
    public void TwoArgumentsThatDiffer_SwapEvenWhenTheFormatterPrintsThemAlike()
    {
        // The formatter prints any `if` expression as `<IfExpr>`; the swap
        // compares the arguments themselves.
        var variants = Generate("""
            module Probe.TransposeIfArgs

            pure Gap(a: Integer, b: Integer): Integer
              verify "gap" {
                (5, 2) == 3
              }
            {
              return a - b;
            }

            pure Use(n: Integer): Integer
              verify "use" {
                (5) == 1
              }
            {
              return Gap(if (n > 0) { 1 } else { 2 }, if (n > 0) { 0 } else { 3 });
            }
            """);

        Assert.Single(variants, v => v.Op == MutationOp.ArgumentTransposition);
    }

    // ---- Rounding precision -----------------------------------------------------

    [Fact]
    public void ARounding_StepsItsDigitsAndItsIncrement()
    {
        var variants = Generate("""
            module Probe.RoundingDigits

            pure Share(total: Decimal): Rational
              verify "share" {
                (10.00) == 3.33
              }
            {
              return total / 3 rounded HalfUp to 2;
            }

            pure Pages(items: Integer): Rational
              verify "pages" {
                (10) == 4
              }
            {
              return items / 3 rounded Ceiling to 0;
            }

            pure Nickel(price: Decimal): Rational
              verify "nickel" {
                (1.12) == 1.10
              }
            {
              return price rounded HalfUp by 0.05;
            }

            pure Tens(n: Integer): Rational
              verify "tens" {
                (14) == 10
              }
            {
              return n rounded HalfUp by 10;
            }
            """);

        Assert.Equal(
            [
                "to 2 -> to 1",
                "to 2 -> to 3",
                "to 0 -> to 1",
                "by 0.05 -> by 0.005",
                "by 0.05 -> by 0.5",
                "by 10 -> by 1.0",
                "by 10 -> by 100.0",
            ],
            Edits(variants, MutationOp.RoundingDigitStep));

        Assert.DoesNotContain(variants, v => v.Op == MutationOp.RoundingDigitStep && Errors(v).Any());
    }

    [Fact]
    public void ARoundingAtTheLastExponent_DoesNotStepPastIt()
    {
        // The parser exponent has signed 32-bit width; the grid is not Decimal storage.
        var variants = Generate("""
            module Probe.RoundingLastPlace

            pure Fine(total: Decimal): Rational
              verify "fine" {
                (1.5) == 1.5
              }
            {
              return total rounded HalfUp to 2147483647;
            }
            """);

        Assert.Equal(["to 2147483647 -> to 2147483646"], Edits(variants, MutationOp.RoundingDigitStep));
    }

    [Fact]
    public void AnIncrementBeyondDecimalStorage_StepsBothWaysExactly()
    {
        var variants = Generate("""
            module Probe.RoundingHugeIncrement

            pure Coarse(total: Decimal): Rational
              verify "coarse" {
                (1.0) == 0.0
              }
            {
              return total rounded HalfUp by 10000000000000000000000000000.0;
            }
            """);

        Assert.Equal(
            ["by 10000000000000000000000000000.0 -> by 1000000000000000000000000000.00",
             "by 10000000000000000000000000000.0 -> by 100000000000000000000000000000.0"],
            Edits(variants, MutationOp.RoundingDigitStep));
    }

    // ---- Variant steps in value positions ---------------------------------------

    private const string DecisionFixture = """
        module Probe.ValueStep

        union BudgetDecision {
          Normal
          Ended
          Capped
          Scaled(Factor: Rational)
          Shrunk(Factor: Rational)
        }

        shape Budget {
          Amount: Decimal
          Decision: BudgetDecision
        }

        pure Allocate(remaining: Integer, amount: Decimal): Budget
          verify "allocate" {
            (0, 5.0) == Budget { Amount: 0.0, Decision: BudgetDecision.Ended }
            (3, 5.0) == Budget { Amount: 5.0, Decision: BudgetDecision.Normal }
            (3, 50.0) == Budget { Amount: 10.0, Decision: BudgetDecision.Scaled(0.2) }
          }
        {
          if (remaining == 0) {
            return Budget { Amount: 0.0, Decision: BudgetDecision.Ended };
          }
          if (amount > 10.0) {
            return Budget { Amount: 10.0, Decision: BudgetDecision.Scaled(10.0 / amount) };
          }
          return Budget { Amount: amount, Decision: BudgetDecision.Normal };
        }

        pure IsOpen(decision: BudgetDecision): Boolean
          verify "open" {
            (BudgetDecision.Normal) == true
            (BudgetDecision.Ended) == false
          }
        {
          return match decision {
            Normal => true
            _ => false
          };
        }

        pure Label(decision: BudgetDecision): BudgetDecision
          verify "label" {
            (BudgetDecision.Normal) == BudgetDecision.Normal
            (BudgetDecision.Ended) == BudgetDecision.Capped
          }
        {
          return match decision {
            Normal => BudgetDecision.Normal
            _ => BudgetDecision.Capped
          };
        }
        """;

    [Fact]
    public void AVariantWrittenAsAValue_StepsToTheNextVariantOfTheSameShape()
    {
        var variants = Generate(DecisionFixture);

        // Zero-payload values cycle Normal -> Ended -> Capped -> Normal; the
        // payload value steps to its one same-shaped sibling. Patterns are not
        // values, and the match arm results, a Boolean literal among them,
        // belong to MatchArmResultStep.
        Assert.Equal(
            [
                "BudgetDecision.Ended -> BudgetDecision.Capped",
                "BudgetDecision.Scaled(10.0 / amount) -> BudgetDecision.Shrunk(10.0 / amount)",
                "BudgetDecision.Normal -> BudgetDecision.Ended",
            ],
            Edits(variants, MutationOp.VariantValueStep));
        Assert.Equal(
            [
                "true -> false",
                "false -> true",
                "BudgetDecision.Normal -> BudgetDecision.Ended",
                "BudgetDecision.Capped -> BudgetDecision.Normal",
            ],
            Edits(variants, MutationOp.MatchArmResultStep));
        Assert.All(variants.Where(v => v.Op == MutationOp.VariantValueStep), v => Assert.Empty(Errors(v)));
    }

    // ---- Guard deletion ---------------------------------------------------------

    [Fact]
    public void AnIfWithoutElse_IsRemoved_AndAnIfWithElseIsNot()
    {
        var variants = Generate("""
            module Probe.GuardDelete

            pure Clamp(n: Integer): Integer
              verify "clamp" {
                (-3) == 0
                (5) == 5
                (50) == 10
              }
            {
              if (n < 0) {
                return 0;
              }
              if (n > 10) {
                return 10;
              } else {
                return n;
              }
            }
            """);

        Assert.Equal(["if (n < 0) { … } -> (removed)"], Edits(variants, MutationOp.GuardDeletion));
        Assert.Empty(Errors(variants.Single(v => v.Op == MutationOp.GuardDeletion)));
    }

    [Fact]
    public void AMatchArmGuard_IsDropped()
    {
        var variants = Generate("""
            module Probe.ArmGuardDelete

            union Status {
              Pending
              Overdue
              Done
            }

            pure Age(status: Status, days: Integer): Status
              verify "age" {
                (Status.Pending, 40) == Status.Overdue
                (Status.Pending, 3) == Status.Pending
                (Status.Done, 40) == Status.Done
              }
            {
              return match status {
                Pending when days > 30 => Status.Overdue
                _ => status
              };
            }
            """);

        Assert.Equal(["Pending when days > 30 -> Pending"], Edits(variants, MutationOp.GuardDeletion));
        Assert.Empty(Errors(variants.Single(v => v.Op == MutationOp.GuardDeletion)));
    }

    // ---- Integer modulo and remainder mutations (#1484) -------------------------

    [Fact]
    public void ModAndRem_SwapWithEachOtherAndTransposeOperands_NeverSwapToDivision()
    {
        var variants = Generate("""
            module Probe.ModRemMutation

            error MathError { Zero }

            pure PairOps(a: Integer, b: Integer): Integer
              rejects MathError
              check a != 0 rejects MathError.Zero
              check b != 0 rejects MathError.Zero
              verify "pair" {
                (7, 3) == 2
                (-7, 3) == 1
                (0, 3) rejects MathError.Zero
                (7, 0) rejects MathError.Zero
              }
            {
              return a.mod(b) + a.rem(b) + a.mod(a);
            }
            """);

        Assert.Equal(
            ["a.mod(b) -> a.rem(b)", "a.rem(b) -> a.mod(b)", "a.mod(a) -> a.rem(a)"],
            Edits(variants, MutationOp.IntrinsicCallReplacement));
        Assert.Equal(
            ["a.mod(b) -> b.mod(a)", "a.rem(b) -> b.rem(a)"],
            Edits(variants, MutationOp.ArgumentTransposition));
        Assert.DoesNotContain(variants, v => v.Replacement.Contains('/', StringComparison.Ordinal));
        Assert.All(
            variants.Where(v => v.Op is MutationOp.IntrinsicCallReplacement or MutationOp.ArgumentTransposition),
            v => Assert.Empty(Errors(v)));
    }

    [Fact]
    public void RemainderTransposition_ParenthesizesCompoundDivisorReceiver()
    {
        var variants = Generate("""
            module Test.RemTransposeParens

            error MathError { Zero }

            pure Ops(a: Integer, b: Integer): Integer
              rejects MathError
              check a != 0 rejects MathError.Zero
              check b + 1 != 0 rejects MathError.Zero
              verify "pair" {
                (7, 2) == 2
                (0, 2) rejects MathError.Zero
                (7, -1) rejects MathError.Zero
              }
            {
              return a.mod(-3) + a.mod(b + 1);
            }
            """);

        Assert.Equal(
            ["a.mod(-3) -> (-3).mod(a)", "a.mod(b + 1) -> (b + 1).mod(a)"],
            Edits(variants, MutationOp.ArgumentTransposition));
    }
}
