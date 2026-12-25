using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>An arrow's proof ranges over the values its code can run on: a valid host, in a state the arrow leaves, that
/// no arrow above took. A counterexample outside them would refuse a machine that cannot fail.</summary>
public sealed class ArrowStateProofTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-arrow-state-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const string Prelude = """
        module Test.Arrows
        error Refusal { Low, High }
        type Small: Integer
          check value >= 0 && value <= 2 rejects Refusal.High
        union Stage { Draft, Open, Closed, Held(By: Integer), Lent(To: Integer), Kept(For: Small) }

        """;

    private VerifyRun Run(string declarations)
    {
        var path = Path.Combine(_dir, "Arrows.trulic");
        File.WriteAllText(path, (Prelude + declarations).ReplaceLineEndings("\n"));
        return VerifyRunner.RunFiles([path]);
    }

    private static string Order(string check, string arrow, string update = "") => $$"""
        shape Order {
          At: Stage
          N: Integer
          M: Integer
          check {{check}} rejects Refusal.Low
          transitions on At {
            Go(p: Integer) {
              {{arrow}}
                {{update}}
              {{(arrow.Contains(" when ", StringComparison.Ordinal) ? "otherwise rejects Refusal.High" : "")}}
            }
          }
        }
        """;

    private static string[] Unproven(VerifyRun run) =>
        [.. run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && !Coverage(d.Code)).Select(d => $"{d.Code}: {d.Message}")];

    private static bool Coverage(string code) => code is "TRULIC3005" or "TRULIC3017";

    [Theory]
    [InlineData("At == Stage.Draft || N > 0", "Open => Closed", "")]
    [InlineData("At == Stage.Draft || N > 0", "[Open, Closed] => Held(p)", "with { M: 1 }")]
    [InlineData("At == Stage.Draft || N > 0", "Draft => Open when p > 0", "with { N: p }")]
    [InlineData("match At {\n Held(by) => by > 0\n Lent(to) => to > 0\n _ => true\n }", "Held(by) => Lent(by)", "")]
    [InlineData("match At {\n Held(by) => by > 0\n Lent(to) => to > 0\n _ => true\n }", "[Held(who), Lent(who)] => Held(who + 1) when who < 9", "")]
    public void ACheckOnTheState_IsProvenFromTheStateTheArrowLeaves(string check, string arrow, string update) =>
        Assert.Empty(Unproven(Run(Order(check, arrow, update))));

    [Theory]
    [InlineData("At == Stage.Draft || N > 0", "Draft => Open", "",
        "`Go`'s `=> Open` may not be a valid Order: Z3 found that for N = 0 it fails `At == Stage.Draft || N > 0` (Refusal.Low).")]
    [InlineData("At == Stage.Draft || N > 0", "[Draft, Open] => Closed when p > 0", "",
        "`Go`'s `=> Closed` may not be a valid Order: Z3 found that for N = 0 it fails `At == Stage.Draft || N > 0` (Refusal.Low).")]
    [InlineData("match At {\n Held(by) => by > 0\n _ => true\n }", "Lent(to) => Held(to)", "",
        "`Go`'s `=> Held(to)` may not be a valid Order: Z3 found that for to = 0 it fails `match At { Held(by) => by > 0  _ => true }` (Refusal.Low).")]
    public void ACheckOnTheState_FailsWhereTheArrowCanBreakIt(string check, string arrow, string update, string expected) =>
        Assert.Equal([$"TRULIC3020: {expected}"], Unproven(Run(Order(check, arrow, update))));

    private const string Level = """
        shape Level {
          At: Stage
          N: Small
          M: Small
          check {0} rejects Refusal.Low
          transitions on At {
            Go {
              {1}
            }
          }
        }
        """;

    private VerifyRun RunLevel(string check, params string[] arrows) =>
        Run(Level.Replace("{0}", check, StringComparison.Ordinal)
            .Replace("{1}", string.Join("\n      ", arrows), StringComparison.Ordinal));

    [Fact]
    public void ALandingInAnArrow_ReadsTheRecordsChecks() =>
        Assert.Empty(Unproven(RunLevel("M.Value < 2", "Open => Closed\n        with { N: M.Value + M.Value }")));

    [Theory]
    [InlineData("M.Value * 2 == M.Value", "Open => Closed\n        with { M: M.Value - N.Value }", "M.Value - N.Value", "M = 0, N = 1")]
    [InlineData("M.Value < N.Value", "Open => Kept(N.Value - 2)\n        with { M: 0, N: N.Value - 1 }", "N.Value - 2", "N = 1")]
    public void ALandingThatCanFail_IsOneError(string check, string arrow, string value, string input) =>
        Assert.Equal(
            [$"TRULIC3020: `{value}` may not be a valid Small: Z3 found that for {input} it is -1, which fails "
                + "`value >= 0 && value <= 2` (Refusal.High)."],
            Unproven(RunLevel(check, arrow)));

    [Fact]
    public void AnArrowBelowOthers_IsJudgedPerState()
    {
        // From each state an arrow above takes N < 2 or M >= 2, and no one guard is shared by both.
        string[] arrows =
        [
            "Open => Draft when N.Value < 2",
            "Draft => Draft when M.Value < 2",
            "[Open, Draft] => Closed\n        with { M: N.Value + M.Value - 2 }",
        ];
        Assert.Empty(Unproven(RunLevel("N == M", arrows)));

        var withoutTheSecond = Unproven(RunLevel("N == M", arrows[0], arrows[2]));
        Assert.Contains(withoutTheSecond, message => message.Contains("may not be a valid Small", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Go(p: Integer)", "_ => with { N: p }",
        "Remedies, in order: 1) take `p` as a `Small` parameter, so the caller lands it; 2) guard the arrow with "
            + "`when p >= 0 && p <= 2`; 3) check it on the arrow: `check p >= 0 && p <= 2 rejects <Error>.<Member>`; "
            + "4) handle it with `match Small(p) { Refusal.High => …  w => … }`.")]
    [InlineData("Go(p: Integer)", "_ => unchanged when N == Small(p)\n      _ => unchanged",
        "Remedies, in order: 1) take `p` as a `Small` parameter, so the caller lands it; 2) test it first in the `when`: "
            + "`p >= 0 && p <= 2 && …`; 3) handle it with `match Small(p) { Refusal.High => …  w => … }`.")]
    public void TheRemedies_CanBeWrittenInAnArrow(string command, string arrow, string expected)
    {
        var run = Run($$"""
            shape Counter {
              N: Small
              transitions {
                {{command}} {
                  {{arrow}}
                }
              }
            }
            """);
        var landing = Assert.Single(run.Diagnostics, d => d.Code == "TRULIC3020");
        Assert.Equal(expected, landing.Help);
    }

    [Fact]
    public void AClaimOverAGuardThatReadsAFieldsValue_IsProven()
    {
        var run = Run("""
            shape Pair {
              N: Small
              M: Small
              transitions {
                Raise {
                  _ => with { N: M } when N.Value < M.Value
                  _ => unchanged
                }
                verify "keeps M" forall (a: Small, b: Small) {
                  Raise(Pair { N: a, M: b }) is { M: b }
                }
              }
            }
            """);
        var claim = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal((VerificationState.Verified, null), (claim.State, claim.SampledCases));
    }

    [Fact]
    public void ACheckThatRan_HadNoOverflow() =>
        Assert.Empty(Unproven(Run("""
            shape Range {
              Low: Integer
              Width: Integer
              check Low + Width != 5 rejects Refusal.High
            }
            pure End(range: Range): Small {
              return range.Low == 1 ? range.Low : 0
              verify "end" { (Range { Low: 1, Width: 1 }) == 1 }
            }
            """)));
}
