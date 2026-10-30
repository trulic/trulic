using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Analysis.Mutation;

namespace Trulic.Compiler.Tests.Analysis.Mutation;

/// <summary>
/// The match-arm result step: a <c>match</c> arm is a one-column decision-table
/// row, so an arm whose body is a zero-payload variant of an enumerable union
/// steps to the next declared zero-payload variant, cyclically. Counts are
/// exact in both directions — a fixture that derives nothing asserts zero
/// steps rather than "no step of this shape", because a mis-bucketed variant
/// would pass the weaker claim.
/// </summary>
public class MutationMatchArmTests
{
    private static IReadOnlyList<MutationVariant> Generate(string source) =>
        MutationVariantGenerator.Generate(MutationVariantGoldenTests.ParseAnalysisClean(source));

    private static List<MutationVariant> Steps(IReadOnlyList<MutationVariant> variants) =>
        variants.Where(v => v.Op == MutationOp.MatchArmResultStep).ToList();

    [Fact]
    public void MatchArmsReturningVariants_StepToTheNextDeclaredVariant()
    {
        var variants = Generate("""
            module Probe.MatchArmStep

            union Sort {
              IntSort
              RealSort
              BoolSort
            }

            pure Family(name: String): Sort
              verify "sorts" {
                ("Integer") == Sort.IntSort
                ("Decimal") == Sort.RealSort
                ("Boolean") == Sort.BoolSort
              }
            {
              return match name {
                "Integer" => Sort.IntSort
                "Decimal" => Sort.RealSort
                _ => Sort.BoolSort
              };
            }
            """);

        // The whole output: three arms, three steps, nothing else in the
        // fixture carries an operator.
        Assert.Equal(3, variants.Count);
        var steps = Steps(variants);
        Assert.Equal(3, steps.Count);
        // Declared order is the enumerable order, and the last arm wraps.
        Assert.Equal(
            new[]
            {
                "Sort.IntSort -> Sort.RealSort",
                "Sort.RealSort -> Sort.BoolSort",
                "Sort.BoolSort -> Sort.IntSort",
            },
            steps.Select(s => $"{s.Original} -> {s.Replacement}").ToArray());
        // Every step is attributed to the function that owns the arm.
        Assert.All(steps, s => Assert.Equal("Probe.MatchArmStep.Family", s.TargetFqn));
    }

    [Fact]
    public void BareVariantPatternsAndResults_Step()
    {
        // The census shape: bare variant names on both sides of the arrow. The
        // PATTERN is not a result, so a two-arm match derives exactly two
        // steps, not four.
        var variants = Generate("""
            module Probe.BareArmStep

            union Cause {
              Missing
              Intended
            }

            union Owner {
              EncoderOwned
              LanguageIntended
            }

            pure OwnerOf(cause: Cause): Owner
              verify "ownership" {
                (Cause.Missing) == Owner.EncoderOwned
                (Cause.Intended) == Owner.LanguageIntended
              }
            {
              return match cause {
                Missing => Owner.EncoderOwned
                Intended => Owner.LanguageIntended
              };
            }
            """);

        var steps = Steps(variants);
        Assert.Equal(2, steps.Count);
        Assert.Equal(2, variants.Count);
        Assert.Equal(
            new[]
            {
                "Owner.EncoderOwned -> Owner.LanguageIntended",
                "Owner.LanguageIntended -> Owner.EncoderOwned",
            },
            steps.Select(s => $"{s.Original} -> {s.Replacement}").ToArray());
    }

    [Fact]
    public void PayloadCarryingArmResult_DeclinesTheStep()
    {
        // A payload-carrying result is not an enumerable value; only the two
        // zero-payload arms step (to each other).
        var variants = Generate("""
            module Probe.PayloadArm

            union Outcome {
              Won
              Lost
              Scored(Points: Integer)
            }

            pure Judge(n: Integer): Outcome
              verify "judged" {
                (20) == Outcome.Won
                (5) == Outcome.Scored(5)
                (0) == Outcome.Lost
              }
            {
              return match n {
                20 => Outcome.Won
                5 => Outcome.Scored(n)
                _ => Outcome.Lost
              };
            }
            """);

        var steps = Steps(variants);
        Assert.Equal(2, steps.Count);
        Assert.Equal(
            new[]
            {
                "Outcome.Won -> Outcome.Lost",
                "Outcome.Lost -> Outcome.Won",
            },
            steps.Select(s => $"{s.Original} -> {s.Replacement}").ToArray());
    }

    [Fact]
    public void NonVariantArmResults_DeriveNoStep()
    {
        // Boolean literals, a parameter reference and a call are all results
        // the step does not claim: the edit is a union-variant step, and a
        // literal flip in a match arm is not in the catalog. Zero steps, and
        // the arithmetic site in the fixture still swaps, so the count is not
        // vacuously empty.
        var variants = Generate("""
            module Probe.NonVariantArm

            pure Carries(sort: Integer, whole: Boolean): Boolean
              verify "carries" {
                (0, true) == true
                (0, false) == false
                (1, false) == true
                (2, false) == true
              }
            {
              return match sort {
                0 => whole
                1 => true
                _ => Bumped(sort) > 0
              };
            }

            pure Bumped(n: Integer): Integer
              verify "bumped" { (2) == 4 }
            {
              return n + 2;
            }
            """);

        Assert.Equal(0, variants.Count(v => v.Op == MutationOp.MatchArmResultStep));
        // Non-vacuity: the fixture's own operators still derive.
        Assert.Equal(1, variants.Count(v => v.Op == MutationOp.RelationalSwap));
        Assert.Equal(1, variants.Count(v => v.Op == MutationOp.ArithmeticSwap));
    }

    [Fact]
    public void BlockBodiedArm_DeclinesTheStep()
    {
        // A block body holds statements, not one result expression, so the
        // operator does not reach into it. The expression-bodied arm beside it
        // still steps, so the decline is per ARM and the zero is not the
        // generator failing to run.
        var variants = Generate("""
            module Probe.BlockArm

            union Medal {
              Won
              Missed
            }

            pure Judge(n: Integer): Medal
              verify "judged" {
                (1) == Medal.Won
                (0) == Medal.Missed
              }
            {
              match n {
                1 => { return Medal.Won; }
                _ => { return Medal.Missed; }
              };
            }

            pure Simple(n: Integer): Medal
              verify "simple" {
                (1) == Medal.Won
                (0) == Medal.Missed
              }
            {
              return match n {
                1 => Medal.Won
                _ => Medal.Missed
              };
            }
            """);

        var steps = Steps(variants);
        Assert.Equal(2, steps.Count);
        Assert.All(steps, s => Assert.Equal("Probe.BlockArm.Simple", s.TargetFqn));
        Assert.Equal(0, steps.Count(s => s.TargetFqn == "Probe.BlockArm.Judge"));
        // The block's `return` values are value positions, which
        // VariantValueStep owns.
        var values = variants.Where(v => v.Op == MutationOp.VariantValueStep).ToList();
        Assert.Equal(2, values.Count);
        Assert.All(values, v => Assert.Equal("Probe.BlockArm.Judge", v.TargetFqn));
        Assert.Equal(4, variants.Count);
    }

    [Fact]
    public void AnArmBinding_DeclinesTheStep()
    {
        // The arm PATTERN binds `won`, so the body's `won` is that payload
        // binding, not a variant. The step resolves the result in the ARM's
        // scope, so it declines; resolving in the match's enclosing scope
        // would emit an edit the author never wrote.
        var steps = Steps(Generate(ShadowedArm("Held(won) => won")));
        // Only the second arm's `Medal.Missed` is a real variant reference.
        var step = Assert.Single(steps);
        Assert.Equal("Medal.Missed", step.Original);
        Assert.Equal("Medal.Won", step.Replacement);
    }

    [Fact]
    public void ACaseInThePayload_BindsNothing_SoTheBodysVariantSteps()
    {
        // A PascalCase name in a pattern is a case (#1241, D16): `Held(Won)`
        // binds nothing, and the body's `Won` is the variant, which steps.
        var steps = Steps(Generate(ShadowedArm("Held(Won) => Won")));
        Assert.Equal(2, steps.Count);
        Assert.Contains(steps, s => s.Original == "Won" && s.Replacement == "Missed");
    }

    private static string ShadowedArm(string arm) => $$"""
        module Probe.ShadowedArm

        union Medal {
          Won
          Missed
        }

        union Wrapper {
          Held(Inner: Medal)
          Empty
        }

        pure Unwrap(w: Wrapper): Medal
          verify "unwrapped" {
            (Wrapper.Held(Medal.Won)) == Medal.Won
            (Wrapper.Empty) == Medal.Missed
          }
        {
          return match w {
            {{arm}}
            Empty => Medal.Missed
          };
        }
        """;

    /// <summary>
    /// A type case is no state a mutant can step an arrow or an arm result to (#1241):
    /// its name is a value only with the value it holds, so a mutant that
    /// wrote <c>Card</c> in place of <c>Done</c> would not compile. The
    /// enumerable order is the union's payload-free inline cases, and every
    /// mutant of a union that lists types analyses clean.
    /// </summary>
    [Fact]
    public void AUnionThatListsTypes_StepsOnlyBetweenItsInlineStates_AndEveryMutantAnalyses()
    {
        var variants = Generate("""
            module Probe.TypeCaseStep

            shape Card {
              Number: Integer
            }

            union Flow(Card) {
              Open
              Held
              Done

              transitions {
                Close: Open => Done
                Hold: Open => Held

                verify "flow" {
                  Close(Open) is Done
                  Hold(Open) is Held
                }
              }
            }

            pure Next(n: Integer): Flow
              verify "next" {
                (0) == Flow.Open
                (1) == Flow.Done
              }
            {
              return match n {
                0 => Flow.Open
                _ => Flow.Done
              };
            }
            """);

        Assert.Contains(variants, v => v.Op is MutationOp.MatchArmResultStep or MutationOp.ArrowTargetSwap);
        Assert.DoesNotContain(variants, v => v.Replacement.Contains("Card", StringComparison.Ordinal));
        Assert.All(variants, v => Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([v.Module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification));
    }
}
