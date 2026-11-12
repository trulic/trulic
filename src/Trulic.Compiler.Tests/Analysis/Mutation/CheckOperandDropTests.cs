using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;

namespace Trulic.Compiler.Tests.Analysis.Mutation;

public sealed class CheckOperandDropTests
{
    private static IReadOnlyList<MutationVariant> Generate(string source) =>
        MutationVariantGenerator.Generate(MutationVariantGoldenTests.ParseAnalysisClean(source));

    private static (string Original, string Replacement)[] GenerateTransitionDrops(string source)
    {
        var module = MutationVariantGoldenTests.ParseAnalysisClean(source);
        var expanded = TransitionDecoration.Expand([module]);
        return MutationVariantGenerator.Generate(expanded[0], expanded)
            .Where(variant => variant.Op == MutationOp.CheckOperandDrop)
            .Select(variant => (variant.Original, variant.Replacement))
            .ToArray();
    }

    [Fact]
    public void CheckConditions_DeriveEachOperandDrop_AndTheSoleConditionDrop()
    {
        var variants = Generate("""
            module Probe.CheckOperandDrop

            type Percentage: Decimal
              check value >= 0.0 && value <= 1.0 rejects InvalidPercentage
              verify "range" {
                (-0.1) rejects InvalidPercentage
                (0.0) == 0.0
                (1.0) == 1.0
              }

            type Email: String
              check value.contains("@") rejects InvalidEmail
              verify "email" {
                ("a@b") == "a@b"
              }

            type Handle: String
              check value.contains("@") || value == "anonymous" rejects InvalidHandle
              verify "handle" {
                ("a@b") == "a@b"
                ("anonymous") == "anonymous"
                ("nobody") rejects InvalidHandle
              }

            pure Body(flag: Boolean, other: Boolean): Boolean
              verify "body" {
                (true, false) == false
              }
            {
              return flag && other;
            }
            """);

        var drops = variants.Where(variant => variant.Op == MutationOp.CheckOperandDrop)
            .Select(variant => (variant.TargetFqn, variant.Original, variant.Replacement))
            .OrderBy(edit => edit.TargetFqn, StringComparer.Ordinal)
            .ThenBy(edit => edit.Replacement, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [
                ("Probe.CheckOperandDrop.Email", "value.contains(\"@\")", "true"),
                ("Probe.CheckOperandDrop.Handle", "value.contains(\"@\") || value == \"anonymous\"", "value == \"anonymous\""),
                ("Probe.CheckOperandDrop.Handle", "value.contains(\"@\") || value == \"anonymous\"", "value.contains(\"@\")"),
                ("Probe.CheckOperandDrop.Percentage", "value >= 0.0 && value <= 1.0", "value <= 1.0"),
                ("Probe.CheckOperandDrop.Percentage", "value >= 0.0 && value <= 1.0", "value >= 0.0"),
            ],
            drops);
    }

    [Fact]
    public void NestedCheckConnectives_DropEachOperandOccurrence()
    {
        var variants = Generate("""
            module Probe.NestedCheckOperandDrop

            type Choice: Integer
              check (value == 1 || value == 2) && value < 3 rejects InvalidChoice
              verify "choice" {
                (1) == 1
                (2) == 2
                (3) rejects InvalidChoice
              }
            """);

        Assert.Equal(
            ["value < 3", "value == 1 && value < 3", "value == 1 || value == 2", "value == 2 && value < 3"],
            variants.Where(variant => variant.Op == MutationOp.CheckOperandDrop)
                .Select(variant => Trulic.Compiler.CodeGen.TrulicExpressionFormatter.Format(
                    variant.Module.Declarations.OfType<Trulic.Compiler.Ast.TypeAliasDecl>()
                        .Single().Checks.Single().Condition))
                .OrderBy(replacement => replacement, StringComparer.Ordinal));

        Assert.Contains(variants, variant => variant.RemovedOperand == "(value == 1 || value == 2) &&");
    }

    [Theory]
    [InlineData("value > 0 && value > 10", "&&")]
    [InlineData("value > 0 || value > 10", "||")]
    [InlineData("!(value > 0 && value > 10)", "&&")]
    [InlineData("!(value > 0 || value > 10)", "||")]
    public void OperandDrop_RecordsTheConnective(
        string condition, string connective)
    {
        var variants = Generate($$"""
            module Probe.CheckOperandGuidance
            type Big: Integer
              check {{condition}} rejects InvalidBig
            """);

        var drops = variants.Where(variant => variant.Op == MutationOp.CheckOperandDrop
            && variant.RemovedConnective is not null).ToArray();

        Assert.Equal(2, drops.Length);
        Assert.All(drops, drop => Assert.Equal(connective, drop.RemovedConnective));
    }

    [Fact]
    public void AConditionWithAnyBooleanConnective_HasOnlyItsOperandDrops()
    {
        var variants = Generate("""
            module Probe.OperandDropTree

            type Negated: Boolean
              check !(value && true) rejects InvalidNegated

            type Scores: List<Integer>
              check value.all(item => item >= 0 && item <= 10) rejects InvalidScores
            """);

        var drops = variants.Where(variant => variant.Op == MutationOp.CheckOperandDrop)
            .Select(variant => (variant.TargetFqn, variant.Original, variant.Replacement))
            .OrderBy(edit => edit.TargetFqn, StringComparer.Ordinal)
            .ThenBy(edit => edit.Original, StringComparer.Ordinal)
            .ThenBy(edit => edit.Replacement, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [
                ("Probe.OperandDropTree.Negated", "value && true", "true"),
                ("Probe.OperandDropTree.Negated", "value && true", "value"),
                ("Probe.OperandDropTree.Scores", "item >= 0 && item <= 10", "item <= 10"),
                ("Probe.OperandDropTree.Scores", "item >= 0 && item <= 10", "item >= 0"),
            ],
            drops);
    }

    [Theory]
    [InlineData("and")]
    [InlineData("or")]
    public void KeywordBooleanConnectives_HaveOnlyTheirTwoOperandDrops(string connective)
    {
        var module = MutationVariantGoldenTests.ParseAnalysisClean("""
            module Probe.KeywordOperandDrop
            type Flag: Boolean
              check value && true rejects InvalidFlag
            """);
        var alias = module.Declarations.OfType<Trulic.Compiler.Ast.TypeAliasDecl>().Single();
        var check = alias.Checks.Single();
        var condition = Assert.IsType<Trulic.Compiler.Ast.BinaryExpr>(check.Condition) with { Operator = connective };
        var respelled = module with
        {
            Declarations = [alias with { Checks = [check with { Condition = condition }] }],
        };

        var drops = MutationVariantGenerator.Generate(respelled).Where(variant => variant.Op == MutationOp.CheckOperandDrop)
            .Select(variant => (variant.Original, variant.Replacement))
            .OrderBy(edit => edit.Replacement, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal([( $"value {connective} true", "true"), ($"value {connective} true", "value")], drops);
    }

    [Theory]
    [InlineData("Note == reason && reason != \"\"", "reason != \"\"", "Note == reason")]
    [InlineData("self.Note == reason && reason != \"\"", "reason != \"\"", "self.Note == reason")]
    [InlineData("reason != \"\" && self.Note == reason", "self.Note == reason", "reason != \"\"")]
    [InlineData("Note.contains(reason) && reason != \"\"", "reason != \"\"", "Note.contains(reason)")]
    [InlineData("self.Note.contains(reason) && reason != \"\"", "reason != \"\"", "self.Note.contains(reason)")]
    public void TransitionArrowChecks_KeepTheExactOperandDropVariants(
        string condition, string firstReplacement, string secondReplacement)
    {
        var drops = GenerateTransitionDrops($$"""
            module Probe.SelfDrop

            union St {
              A
              B
            }

            error Bad {
              Nope
            }

            shape Doc {
              State: St
              Note: String

              transitions on State {
                Edit(reason: String) {
                  A => B
                    check {{condition}} rejects Bad.Nope
                }
              }
            }
            """);

        Assert.Equal(
            [(condition, firstReplacement), (condition, secondReplacement)],
            drops);
    }

    [Theory]
    [InlineData("amount == Total && amount > 0", "amount > 0", "amount == Total")]
    [InlineData("amount == self.Total && amount > 0", "amount > 0", "amount == self.Total")]
    public void DecoratingChecks_KeepTheExactOperandDropVariants(
        string condition, string firstReplacement, string secondReplacement)
    {
        var drops = GenerateTransitionDrops($$"""
            module Probe.SelfDecoration

            union OrderStatus {
              Draft
              Paid

              transitions {
                Pay: Draft => Paid
              }
            }

            error OrderError {
              WrongAmount
            }

            shape Order {
              Status: OrderStatus
              Total: Integer
              PaidAmount: Integer

              transitions on Status {
                Pay(amount: Integer)
                  check {{condition}} rejects OrderError.WrongAmount
                  with { PaidAmount: amount }
              }
            }
            """);

        Assert.Equal(
            [(condition, firstReplacement), (condition, secondReplacement)],
            drops);
    }
}
