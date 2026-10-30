using System.Linq;
using Trulic.Compiler.Formatting;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The <c>compile fix</c> removal of a dead outcome (#1276, TRULIC3022): each
/// case pins the whole rewritten source (canonically formatted, as
/// <c>compile fix</c> writes it) and the count of removals. A removal that
/// would add an error is not applied.
/// </summary>
public sealed class DeadOutcomeRemovalTests
{
    private static (string Output, int Applied) Fix(string source)
    {
        var result = DeadOutcomeRemoval.Rewrite([source]).Single();
        var formatted = Formatter.Format(result.Output, FormattingOptions.Default).Output;
        Assert.NotNull(formatted);
        return (formatted!, result.Applied);
    }

    private static string Formatted(string source) => Formatter.Format(source, FormattingOptions.Default).Output!;

    [Fact]
    public void DeadElseOfTheLastElseIf_TurnsItIntoElse()
    {
        var (output, applied) = Fix(DeadOutcomeRuleTests.DeadElseSource);

        Assert.Equal(1, applied);
        Assert.Equal(Formatted("""
            module Test.Dead

            pure Sign(n: Integer): Integer
              verify "signs" {
                (-3) == -1
                (4) == 1
              }
            {
              if (n < 0) {
                return -1;
              } else {
                return 1;
              }
            }
            """), output);
    }

    [Fact]
    public void Plan_LiftsAMultiLineLiveSide_ToTheIndentOfTheIf_AsTheEditorWritesIt()
    {
        // The editor's quick fix applies Plan's text as written, with no
        // formatter after it, so the lifted lines must already sit where
        // `compile fix` puts them: four columns out, at the `if`'s indent.
        const string source = """
            module Test.Dead

            pure Sign(n: Integer): Integer
                verify "signs" {
                    (-3) == -1
                    (4) == 4
                }
            {
                if (n < 0) {
                    return -1;
                } else {
                    if (n >= 0) {
                        let m = n * 2;
                        return m - n;
                    } else {
                        return 0;
                    }
                }
            }

            """;
        var finding = Assert.Single(DeadOutcomeRule.Run([Compiler.Syntax.TrulicParser.Parse(source)]).Findings);

        var removal = DeadOutcomeRemoval.Plan(source, finding);

        Assert.NotNull(removal);
        Assert.Equal((12, 9, 17, 10, "let m = n * 2;\n        return m - n;"),
            (removal!.Start.Line, removal.Start.Column, removal.End.Line, removal.End.Column, removal.Text));
        var output = DeadOutcomeRemoval.Apply(source, removal);
        Assert.Equal(Formatted(output), output);
    }

    [Fact]
    public void DeadThenWithoutElse_RemovesTheStatement()
    {
        var (output, applied) = Fix("""
            module Test.Dead

            error E {
              Negative
            }

            pure Next(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
              verify "next" {
                (1) == 2
              }
            {
              if (n < 0) {
                return 0;
              }
              return n + 1;
            }
            """);

        Assert.Equal(1, applied);
        Assert.Equal(Formatted("""
            module Test.Dead

            error E {
              Negative
            }

            pure Next(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
              verify "next" {
                (1) == 2
              }
            {
              return n + 1;
            }
            """), output);
    }

    [Fact]
    public void DeadArms_AreDropped()
    {
        // Arm 3 and the catch-all are both dead: the two guards cover every
        // Integer, which is also what makes the match exhaustive without the
        // catch-all.
        var (output, applied) = Fix("""
            module Test.Dead

            pure Size(n: Integer): Integer
              verify "sizes" {
                (12) == 2
                (3) == 1
              }
            {
              return match n {
                _ when n >= 10 => 2
                _ when n < 10 => 1
                _ when n == 100 => 3
                _ => 0
              };
            }
            """);

        Assert.Equal(2, applied);
        Assert.Equal(Formatted("""
            module Test.Dead

            pure Size(n: Integer): Integer
              verify "sizes" {
                (12) == 2
                (3) == 1
              }
            {
              return match n {
                _ when n >= 10 => 2
                _ when n < 10 => 1
              };
            }
            """), output);
    }

    [Fact]
    public void DeadElseOfAnIfThatEndsTheBody_LeavesTheThenSide()
    {
        // Dropping the else alone would leave the body without a return
        // when the condition is false; the condition always holds, so the
        // then side's statements take the if's place.
        var (output, applied) = Fix("""
            module Test.Dead

            error E {
              Negative
            }

            pure Pos(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
              verify "pos" {
                (1) == 1
                (-1) rejects E.Negative
              }
            {
              let m = n + 1;
              if (n >= 0) {
                return m;
              } else {
                return 0;
              }
            }
            """);

        Assert.Equal(1, applied);
        Assert.Equal(Formatted("""
            module Test.Dead

            error E {
              Negative
            }

            pure Pos(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
              verify "pos" {
                (1) == 1
                (-1) rejects E.Negative
              }
            {
              let m = n + 1;
              return m;
            }
            """), output);
    }

    [Fact]
    public void DeadArmWhoseRemovalLeavesAVariantUncovered_IsLeftAsWritten()
    {
        // `Draft => 2` is dead (the check makes the guard above it hold), but
        // without it no unguarded arm covers Draft: analysis rejects the
        // match, so the arm stays and keeps its diagnostic without a fix.
        var source = """
            module Test.Dead

            union Status { Draft, Active }

            error E {
              NotPositive
            }

            pure Rank(s: Status, n: Integer): Integer
              rejects E
              check n > 0 rejects E.NotPositive
              verify "ranks" {
                (Draft, 1) == 1
                (Active, 1) == 3
                (Draft, 0) rejects E.NotPositive
              }
            {
              return match s {
                Draft when n > 0 => 1
                Draft => 2
                Active => 3
              };
            }
            """;
        Assert.Contains(
            DeadOutcomeRule.Run([Compiler.Syntax.TrulicParser.Parse(source)]).Findings,
            f => f.Diagnostic.Message.StartsWith("Rank: match arm 2 (line 20) is unreachable", System.StringComparison.Ordinal));

        var result = DeadOutcomeRemoval.Rewrite([source]).Single();

        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
    }

    [Fact]
    public void NothingDead_LeavesTheSourceAsWritten()
    {
        var source = DeadOutcomeRuleTests.DeadElseSource.Replace("if (n >= 0)", "if (n > 0)", System.StringComparison.Ordinal);

        var result = DeadOutcomeRemoval.Rewrite([source]).Single();

        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
    }
}
