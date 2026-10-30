using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.Analysis.Mutation;

/// <summary>
/// The four edits #755 adds to the catalog: argument and parameter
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

        type Money: Decimal

        pure Margin(revenue: Money, cost: Money, rate: Decimal): Decimal
          verify "margin" {
            (100.0, 40.0, 1.0) == 60.0
          }
        {
          return (revenue.Value - cost.Value) * rate;
        }

        pure Report(earned: Money, spent: Money): Decimal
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

    // ---- Rounding precision -----------------------------------------------------

    [Fact]
    public void ARounding_StepsItsDigitsAndItsIncrement()
    {
        var variants = Generate("""
            module Probe.RoundingDigits

            pure Share(total: Decimal): Decimal
              verify "share" {
                (10.00) == 3.33
              }
            {
              return total / 3 rounded HalfUp to 2;
            }

            pure Pages(items: Integer): Integer
              verify "pages" {
                (10) == 4
              }
            {
              return items / 3 rounded Ceiling to 0;
            }

            pure Nickel(price: Decimal): Decimal
              verify "nickel" {
                (1.12) == 1.10
              }
            {
              return price rounded HalfUp by 0.05;
            }

            pure Tens(n: Integer): Integer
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
                "by 10 -> by 1",
                "by 10 -> by 100",
            ],
            Edits(variants, MutationOp.RoundingDigitStep));

        // Analysis judges two steps: `to 0 -> to 1` makes the Integer result a
        // Decimal, which the Integer return refuses, and `by 1` over an
        // Integer changes nothing (TRULIC2155). Every other step analyses clean.
        Assert.Equal(
            ["to 0 -> to 1", "by 10 -> by 1"],
            variants.Where(v => v.Op == MutationOp.RoundingDigitStep && Errors(v).Any())
                .Select(v => $"{v.Original} -> {v.Replacement}").ToArray());
    }

    // ---- Variant steps in value positions ---------------------------------------

    private const string DecisionFixture = """
        module Probe.ValueStep

        union BudgetDecision {
          Normal
          Ended
          Capped
          Scaled(Factor: Decimal)
          Shrunk(Factor: Decimal)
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
        // values, and the match arm results belong to MatchArmResultStep.
        Assert.Equal(
            [
                "BudgetDecision.Ended -> BudgetDecision.Capped",
                "BudgetDecision.Scaled(10.0 / amount) -> BudgetDecision.Shrunk(10.0 / amount)",
                "BudgetDecision.Normal -> BudgetDecision.Ended",
            ],
            Edits(variants, MutationOp.VariantValueStep));
        Assert.Equal(
            [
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
}
