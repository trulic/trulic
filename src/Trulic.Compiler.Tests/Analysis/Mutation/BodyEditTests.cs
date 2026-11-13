using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Tests.Syntax;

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

    // A Boolean literal that is a condition or a guard is left to the
    // condition's or the guard's own edit: its flip would repeat the negation,
    // or force a guard false.
    [Theory]
    [InlineData(
        "if (true) {\n    return 10;\n  } else {\n    return 0;\n  }",
        nameof(MutationOp.ConditionNegation), "if (true)", "if (!true)")]
    [InlineData(
        "return if (false) { 10 } else { 0 };",
        nameof(MutationOp.ConditionNegation), "if (false)", "if (!false)")]
    [InlineData(
        "if (true) {\n    return 10;\n  }\n  return 0;",
        nameof(MutationOp.GuardDeletion), "if (true) { … }", "(removed)")]
    [InlineData(
        "return match n {\n    0 when true => 10\n    _ => 0\n  };",
        nameof(MutationOp.GuardDeletion), "0 when true", "0")]
    [InlineData(
        "match n {\n    0 => if (true) { return 10; } else { return 0; }\n    _ => return 0\n  };",
        nameof(MutationOp.ConditionNegation), "if (true)", "if (!true)")]
    public void ABooleanLiteralCondition_IsLeftToTheConditionsEdit(
        string body, string op, string original, string replacement)
    {
        Assert.Equal(
            [(Enum.Parse<MutationOp>(op), original, replacement)],
            Generate($$"""
                module Probe.LiteralCondition

                pure Pick(n: Integer): Integer
                  verify "pick" {
                    (0) == 10
                  }
                {
                  {{body}}
                }
                """));
    }

    /// <summary>An <c>if</c> without <c>else</c> as a whole match arm body is
    /// no statement of a block, so no guard deletion reaches it, and its
    /// literal condition is not flipped either.</summary>
    [Fact]
    public void ABooleanLiteralConditionOfAnArmBodyIf_IsNotFlipped()
    {
        Assert.Empty(Generate("""
            module Probe.ArmBodyIf

            pure Pick(n: Integer): Integer
              verify "pick" {
                (0) == 10
              }
            {
              match n {
                0 => if (true) { return 10; }
                _ => return 0
              };
              return 0;
            }
            """));
    }

    /// <summary>A literal check condition is the check's: <c>check false</c>
    /// derives only its replacement by <c>true</c>, and <c>check true</c>
    /// derives nothing. A Boolean literal in a value position of the same
    /// declaration still flips.</summary>
    [Theory]
    [InlineData("alias", "false")]
    [InlineData("alias", "true")]
    [InlineData("function", "false")]
    [InlineData("function", "true")]
    [InlineData("transition", "false")]
    [InlineData("transition", "true")]
    public void ABooleanLiteralCheckCondition_IsLeftToTheCheckEdit(string construct, string condition)
    {
        (MutationOp, string, string)[] drop = condition == "false"
            ? [(MutationOp.CheckOperandDrop, "false", "true")]
            : [];
        var (expected, actual) = construct switch
        {
            "alias" => (drop, Generate($$"""
                module Probe.LiteralAliasCheck

                type Code: Integer
                  check {{condition}} rejects InvalidCode
                  verify "code" {
                    (1) rejects InvalidCode
                  }
                """)),
            "function" => ([(MutationOp.VariantValueStep, "true", "false"), .. drop], Generate($$"""
                module Probe.LiteralFunctionCheck

                error Bad {
                  Nope
                }

                pure Open(n: Integer): Boolean
                  rejects Bad
                  check {{condition}} rejects Bad.Nope
                  verify "open" {
                    (1) == true
                    (2) rejects Bad.Nope
                  }
                {
                  return true;
                }
                """)),
            _ => (drop, GenerateExpanded($$"""
                module Probe.LiteralArrowCheck

                error Bad {
                  Nope
                }

                union Door {
                  Open
                  Shut

                  transitions {
                    Close: Open => Shut check {{condition}} rejects Bad.Nope
                  }
                }
                """).Where(variant => variant.Op is not (MutationOp.ArrowTargetSwap or MutationOp.RejectionKindSwap)).ToArray()),
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ABooleanLiteralArrowGuard_IsLeftToTheGuardEdit()
    {
        Assert.Equal(
            [
                (MutationOp.ArrowTargetSwap, "Open => Shut when true", "Open => Open when true"),
                (MutationOp.ArrowGuardEdit, "Open => Shut when true", "Open => Shut"),
                (MutationOp.ArrowGuardEdit, "when true", "when !true"),
                (MutationOp.ArrowReorder, "Open => Shut when true; Open => Open", "Open => Open; Open => Shut when true"),
                (MutationOp.ArrowTargetSwap, "Open => Open", "Open => Shut"),
            ],
            GenerateExpanded("""
                module Probe.LiteralGuard

                union Door {
                  Open
                  Shut

                  transitions {
                    Close {
                      Open => Shut when true
                      Open => Open
                    }
                  }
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

    [Fact]
    public void ANegatedNegation_IsQuotedWithItsParentheses()
    {
        Assert.Equal(
            [
                (MutationOp.NegationRemoval, "-(-amount)", "-amount"),
                (MutationOp.NegationRemoval, "-amount", "amount"),
                (MutationOp.NegationRemoval, "-(-1)", "-1"),
            ],
            Generate("""
                module Probe.DoubleNegation

                pure Same(amount: Integer): Integer
                  verify "same" {
                    (5) == 5
                  }
                {
                  return -(-amount) + -(-1) - 1;
                }
                """).Where(variant => variant.Op == MutationOp.NegationRemoval));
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

    private const string Decorated = """
        module Probe.SelfDecoration

        error DoorError {
          Bad
        }

        union Phase {
          Open
          Shut

          transitions {
            Go {
              Open => Shut
              Shut => Open
            }
          }
        }

        shape Hinge {
          A: Integer
        }

        shape Door {
          Phase: Phase
          N: Integer
          Wide: Boolean
          Locked: Boolean
          Pivot: Hinge

          transitions on Phase {
            Go(x: Integer)
              check SELF.Pivot.A - x >= 0 rejects DoorError.Bad
              with { N: if (SELF.Wide) { -SELF.N } else { x }, Locked: true }
          }
        }
        """;

    /// <summary>
    /// A decorating clause that spells its fields with <c>self</c> derives
    /// the edits of the bare spelling, and each edit lands on both arrows the
    /// clause stands on.
    /// </summary>
    [Fact]
    public void ADecoratingClauseSpelledWithSelf_DerivesTheBareEdits_OnEveryArrow()
    {
        List<MutationVariant> Variants(string self)
        {
            var module = MutationVariantGoldenTests.ParseAnalysisClean(Decorated.Replace("SELF.", self, StringComparison.Ordinal));
            var expanded = TransitionDecoration.Expand([module]);
            return MutationVariantGenerator.Generate(expanded[0], expanded)
                .Where(variant => variant.TargetFqn == "Probe.SelfDecoration.Door")
                .ToList();
        }
        static (MutationOp, string, string) Edit(MutationVariant variant) =>
            (variant.Op, variant.Original, variant.Replacement);
        var bare = Variants("");
        var qualified = Variants("self.");

        Assert.Equal(
            [
                (MutationOp.CheckOperandDrop, "Pivot.A - x >= 0", "true"),
                (MutationOp.RelationalSwap, ">=", ">"),
                (MutationOp.ArithmeticSwap, "-", "+"),
                (MutationOp.ConditionNegation, "if (Wide)", "if (!Wide)"),
                (MutationOp.NegationRemoval, "-N", "N"),
                (MutationOp.VariantValueStep, "true", "false"),
            ],
            bare.Select(Edit));
        Assert.Equal(
            [
                (MutationOp.CheckOperandDrop, "self.Pivot.A - x >= 0", "true"),
                (MutationOp.RelationalSwap, ">=", ">"),
                (MutationOp.ArithmeticSwap, "-", "+"),
                (MutationOp.ConditionNegation, "if (self.Wide)", "if (!self.Wide)"),
                (MutationOp.NegationRemoval, "-self.N", "self.N"),
                (MutationOp.VariantValueStep, "true", "false"),
            ],
            qualified.Select(Edit));

        // Each edit lands on both `Go` arrows: the written clause and its copy.
        foreach (var variant in bare.Concat(qualified))
        {
            var arrows = variant.Module.Declarations.OfType<ShapeDecl>().Single(shape => shape.Name == "Door").Transitions!.Entries
                .Single(entry => entry.Name == "Go").Arrows;
            Assert.Equal(2, arrows.Count);
            var texts = arrows.Select(arrow =>
                string.Join(" | ", arrow.Checks.Select(check => TrulicExpressionFormatter.Format(check.Condition))
                    .Concat(arrow.WithUpdates.Select(update => TrulicExpressionFormatter.Format(update.Value)))))
                .ToList();
            Assert.Equal(texts[0], texts[1]);
        }
        var original = MutationVariantGoldenTests.ParseAnalysisClean(Decorated.Replace("SELF.", "", StringComparison.Ordinal));
        Assert.All(bare, variant => Assert.NotEqual(
            AstDump.Render(TransitionDecoration.Expand([original])[0]), AstDump.Render(variant.Module)));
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
