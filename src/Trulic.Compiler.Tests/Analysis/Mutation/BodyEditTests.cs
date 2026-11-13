using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;

namespace Trulic.Compiler.Tests.Analysis.Mutation;

/// <summary>
/// The body edits of #1374: a branch choice by a flag or a call (#1371), a
/// Boolean literal result (#1039), a sign (#1372) and an <c>Integer</c>
/// product (#1373) each derive a variant. Every fixture pins the WHOLE variant
/// list, so an extra edit or a missing one fails, not only the edit under test.
/// </summary>
public class BodyEditTests
{
    private static (MutationOp Op, string Original, string Replacement)[] Generate(string source) =>
        MutationVariantGenerator.Generate(MutationVariantGoldenTests.ParseAnalysisClean(source))
            .Select(variant => (variant.Op, variant.Original, variant.Replacement))
            .ToArray();

    // ---- #1371: an `if` with `else` whose condition holds no operator --------

    [Fact]
    public void BareConditionOfAnIfWithElse_IsNegated()
    {
        Assert.Equal(
            [(MutationOp.ConditionNegation, "if (loyal)", "if (!loyal)")],
            Generate("""
                module Probe.BareCondition

                pure Rate(loyal: Boolean): Integer
                  verify "rate" {
                    (true) == 10
                  }
                {
                  if (loyal) {
                    return 10;
                  } else {
                    return 0;
                  }
                }
                """));
    }

    [Fact]
    public void CallConditionOfAnIfWithElse_IsNegated_BesideTheSwapInsideTheCallee()
    {
        Assert.Equal(
            [
                (MutationOp.ConditionNegation, "if (IsBig(n))", "if (!IsBig(n))"),
                (MutationOp.RelationalSwap, ">", ">="),
            ],
            Generate("""
                module Probe.CallCondition

                pure Rate(n: Integer): Integer
                  verify "rate" {
                    (20) == 10
                  }
                {
                  if (IsBig(n)) {
                    return 10;
                  } else {
                    return 0;
                  }
                }

                pure IsBig(n: Integer): Boolean
                  verify "big" {
                    (20) == true
                  }
                {
                  return n > 10;
                }
                """));
    }

    [Fact]
    public void ConditionalExpressionWithABareCondition_IsNegated()
    {
        Assert.Equal(
            [(MutationOp.ConditionNegation, "if (loyal)", "if (!loyal)")],
            Generate("""
                module Probe.BareConditionalExpression

                pure Rate(loyal: Boolean): Integer
                  verify "rate" {
                    (true) == 10
                  }
                {
                  return if (loyal) { 10 } else { 0 };
                }
                """));
    }

    [Theory]
    [InlineData("n > 10", nameof(MutationOp.RelationalSwap), ">", ">=")]
    [InlineData("!loyal", nameof(MutationOp.NegationRemoval), "!loyal", "loyal")]
    public void ConditionThatHoldsAnEditedOperator_DerivesNoNegation(
        string condition, string op, string original, string replacement)
    {
        Assert.Equal(
            [(Enum.Parse<MutationOp>(op), original, replacement)],
            Generate($$"""
                module Probe.EditedCondition

                pure Rate(n: Integer, loyal: Boolean): Integer
                  verify "rate" {
                    (20, false) == 10
                  }
                {
                  if ({{condition}}) {
                    return 10;
                  } else {
                    return 0;
                  }
                }
                """));
    }

    [Fact]
    public void ConnectiveCondition_DerivesNoNegation()
    {
        Assert.Equal(
            [
                (MutationOp.BooleanConnectiveSwap, "&&", "||"),
                (MutationOp.ParameterTransposition, "(loyal: Boolean, member: Boolean)", "(member: Boolean, loyal: Boolean)"),
            ],
            Generate("""
                module Probe.ConnectiveCondition

                pure Rate(loyal: Boolean, member: Boolean): Integer
                  verify "rate" {
                    (true, true) == 10
                  }
                {
                  if (loyal && member) {
                    return 10;
                  } else {
                    return 0;
                  }
                }
                """));
    }

    // ---- #1039: a Boolean literal result outside a decision table ------------

    [Fact]
    public void BooleanReturns_FlipBesideTheGuardAndTheSwap()
    {
        Assert.Equal(
            [
                (MutationOp.GuardDeletion, "if (age > 17) { … }", "(removed)"),
                (MutationOp.RelationalSwap, ">", ">="),
                (MutationOp.VariantValueStep, "true", "false"),
                (MutationOp.VariantValueStep, "false", "true"),
            ],
            Generate("""
                module Probe.BooleanReturn

                pure Eligible(age: Integer): Boolean
                  verify "eligible" {
                    (20) == true
                  }
                {
                  if (age > 17) {
                    return true;
                  }
                  return false;
                }
                """));
    }

    [Fact]
    public void BooleanLiteralsInALetAnArgumentAndAMatchArm_Flip()
    {
        Assert.Equal(
            [
                (MutationOp.VariantValueStep, "true", "false"),
                (MutationOp.MatchArmResultStep, "true", "false"),
                (MutationOp.MatchArmResultStep, "false", "true"),
                (MutationOp.VariantValueStep, "false", "true"),
            ],
            Generate("""
                module Probe.BooleanPositions

                pure Same(flag: Boolean): Boolean
                  verify "same" {
                    (true) == true
                  }
                {
                  return flag;
                }

                pure Positions(n: Integer): Boolean
                  verify "positions" {
                    (0) == true
                  }
                {
                  let open = true;
                  return match n {
                    0 => Same(false)
                    1 => true
                    2 => open
                    _ => false
                  };
                }
                """));
    }

    [Fact]
    public void BooleanLiteralsThatAnotherEditOwns_DeriveNoFlip()
    {
        // An operand of `==`, `&&` and `!` is edited by the operator's own
        // swap or removal; a match pattern and a table key are conditions, not
        // results; a table cell flips once, as a cell.
        Assert.Equal(
            [
                (MutationOp.BooleanConnectiveSwap, "&&", "||"),
                (MutationOp.RelationalSwap, "==", "!="),
                (MutationOp.NegationRemoval, "!false", "false"),
                (MutationOp.TableCellFlip, "true", "false"),
                (MutationOp.TableCellFlip, "false", "true"),
            ],
            Generate("""
                module Probe.OwnedLiterals

                pure Owned(flag: Boolean): Boolean
                  verify "owned" {
                    (true) == true
                  }
                {
                  let first = flag == true && !false;
                  let second = match flag {
                    true => first
                    false => flag
                  };
                  return table (second) {
                    (true) => true
                    (false) => false
                  };
                }
                """));
    }

    [Fact]
    public void CanCarrySlotObligation_DerivesAFlipForEachArm()
    {
        var path = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Verification", "SmtEncodingPolicy.trulic");
        var module = MutationVariantGoldenTests.ParseAnalysisClean(File.ReadAllText(path));

        var variants = MutationVariantGenerator.Generate(module)
            .Where(variant => variant.TargetFqn == "Trulic.Verification.SmtEncodingPolicy.CanCarrySlotObligation")
            .Select(variant => (variant.Op, variant.Original, variant.Replacement))
            .ToArray();

        Assert.Equal(
            Enumerable.Repeat((MutationOp.MatchArmResultStep, "true", "false"), 4),
            variants);
    }

    // ---- #1372: arithmetic negation ------------------------------------------

    [Fact]
    public void ArithmeticNegation_IsRemoved()
    {
        Assert.Equal(
            [(MutationOp.NegationRemoval, "-amount", "amount")],
            Generate("""
                module Probe.Negation

                pure Refund(amount: Integer): Integer
                  verify "refund" {
                    (0) == 0
                  }
                {
                  return -amount;
                }
                """));
    }

    [Fact]
    public void NegativeNumericLiteral_DerivesNoVariant()
    {
        Assert.Empty(Generate("""
            module Probe.NegativeLiteral

            pure Offset(): Integer
              verify "offset" {
                () == -1
              }
            {
              return -1;
            }
            """));
    }

    // ---- A root that mentions `self` ------------------------------------------

    private static (MutationOp Op, string Original, string Replacement)[] GenerateExpanded(string source)
    {
        var module = MutationVariantGoldenTests.ParseAnalysisClean(source);
        var expanded = TransitionDecoration.Expand([module]);
        return MutationVariantGenerator.Generate(expanded[0], expanded)
            .Select(variant => (variant.Op, variant.Original, variant.Replacement))
            .ToArray();
    }

    private const string Account = """
        module Probe.SelfRoots

        union St {
          Open
          Closed
        }

        error Bad {
          Nope
        }

        shape Account {
          State: St
          Balance: Integer
          Note: String

          transitions on State {
            Withdraw(amount: Integer, reason: String) {
              Open => Open
                check FIELD_BALANCE - amount >= 0 && reason != FIELD_NOTE rejects Bad.Nope
                with { Balance: FIELD_BALANCE - amount }
            }
          }
        }
        """;

    [Fact]
    public void ARootThatSpellsAFieldWithSelf_DerivesTheVariantsOfTheBareSpelling()
    {
        var bare = GenerateExpanded(Account
            .Replace("FIELD_BALANCE", "Balance", StringComparison.Ordinal)
            .Replace("FIELD_NOTE", "Note", StringComparison.Ordinal));
        var qualified = GenerateExpanded(Account
            .Replace("FIELD_BALANCE", "self.Balance", StringComparison.Ordinal)
            .Replace("FIELD_NOTE", "self.Note", StringComparison.Ordinal));

        Assert.Equal(
            [
                (MutationOp.BooleanConnectiveSwap, "&&", "||"),
                (MutationOp.CheckOperandDrop, "Balance - amount >= 0 && reason != Note", "reason != Note"),
                (MutationOp.CheckOperandDrop, "Balance - amount >= 0 && reason != Note", "Balance - amount >= 0"),
                (MutationOp.RelationalSwap, ">=", ">"),
                (MutationOp.ArithmeticSwap, "-", "+"),
                (MutationOp.RelationalSwap, "!=", "=="),
                (MutationOp.ArithmeticSwap, "-", "+"),
                (MutationOp.ArrowTargetSwap, "Open => Open", "Open => Closed"),
            ],
            bare);
        // The same edits, quoted as the author wrote them.
        Assert.Equal(
            bare.Select(variant => (
                variant.Op,
                variant.Original.Replace("Balance", "self.Balance", StringComparison.Ordinal)
                    .Replace("Note", "self.Note", StringComparison.Ordinal),
                variant.Replacement.Replace("Balance", "self.Balance", StringComparison.Ordinal)
                    .Replace("Note", "self.Note", StringComparison.Ordinal))),
            qualified);
    }

    // ---- #1373: Integer multiplication ---------------------------------------

    [Fact]
    public void IntegerProduct_SwapsToASum()
    {
        Assert.Equal(
            [(MutationOp.ArithmeticSwap, "*", "+")],
            Generate("""
                module Probe.IntegerTimes

                pure Total(quantity: Integer, packs: Integer): Integer
                  verify "total" {
                    (2, 2) == 4
                  }
                {
                  return quantity * packs;
                }
                """));
    }

    [Fact]
    public void DecimalProduct_KeepsOnlyItsDivision()
    {
        Assert.Equal(
            [(MutationOp.ArithmeticSwap, "*", "/")],
            Generate("""
                module Probe.DecimalTimes

                pure Total(price: Decimal, rate: Decimal): Rational
                  verify "total" {
                    (2.0, 2.0) == 4.0
                  }
                {
                  return price * rate;
                }
                """));
    }
}
