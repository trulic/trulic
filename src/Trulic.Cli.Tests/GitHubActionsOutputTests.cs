using System;
using System.IO;
using System.Linq;
using System.Threading;
using Trulic.Cli.Build;
using Trulic.Cli.Commands;
using Trulic.Cli.Output;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The workflow commands a build writes in GitHub Actions, and the exit a
/// cancelled build gives.
/// </summary>
public sealed class GitHubActionsOutputTests : IDisposable
{
    private const string WeakSource = """
        module Examples.MutationUnderConstrained

        /// Flat shipping fee: parcels over 20 kg pay the bulk rate.
        pure ParcelFee(weightKg: Integer): Integer {
          return weightKg > 20 ? 12 : 5

          verify "Bulk and standard rates" {
            (30) == 12
            (10) == 5
          }
        }
        """;

    private static GitHubActions Workflow(string? workspace = null)
    {
        using (GitHubActions.Simulate(workspace: workspace)) return GitHubActions.Current!;
    }

    private readonly string _dir = CliCommandHarness.MakeRoot(
        Path.Combine(Path.GetTempPath(), "trulic-github-" + Guid.NewGuid().ToString("N")));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    [Theory]
    [InlineData(DiagnosticSeverity.Error, "error")]
    [InlineData(DiagnosticSeverity.Warning, "warning")]
    [InlineData(DiagnosticSeverity.Info, "notice")]
    public void AnAnnotation_TakesTheDiagnosticsSeverity(DiagnosticSeverity severity, string command)
    {
        var annotation = Workflow().Annotation(
            new Diagnostic("TRULIC3017", "m", severity, new SourceLocation(3, 7)), "Fee.trulic");

        Assert.Equal($"::{command} file=Fee.trulic,line=3,col=7,title=TRULIC3017::m", annotation);
    }

    [Fact]
    public void EveryDiagnosticSeverity_HasAnAnnotation()
    {
        var commands = Enum.GetValues<DiagnosticSeverity>()
            .Select(severity => Workflow().Annotation(new Diagnostic("C", "m", severity, new SourceLocation(1, 1)), null)
                .Split(' ')[0])
            .ToList();

        Assert.Equal(["::error", "::warning", "::notice"], commands);
    }

    [Fact]
    public void AnAnnotation_EscapesItsDataAndProperties_AndOmitsAPositionItDoesNotHave()
    {
        var withNewline = new Diagnostic("TRULIC4001", "100% sure,\nreally: no", DiagnosticSeverity.Error, new SourceLocation(0, 0));

        Assert.Equal(
            "::error file=dir%2Ca/b%3Ac.json,title=TRULIC4001::100%25 sure,%0Areally: no",
            Workflow().Annotation(withNewline, "dir,a\\b:c.json"));
        Assert.Equal(
            "::error title=TRULIC4001::100%25 sure,%0Areally: no",
            Workflow().Annotation(withNewline, null));
    }

    [Fact]
    public void InAWorkflow_TheBuildFoldsTheStep_AnnotatesTheSurvivor_AndWritesTheJobSummary()
    {
        File.WriteAllText(Path.Combine(_dir, "Weak.trulic"), WeakSource);
        var summary = Path.Combine(_dir, "summary.md");

        int exit;
        string output;
        using (GitHubActions.Simulate(summary))
            (exit, output, _) = CliCommandHarness.RunCapturingStreamsIn<CompileCommand>(_dir, "compile");

        Assert.Equal(1, exit);
        var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        var after = lines.Skip(Array.FindLastIndex(lines, l => l.StartsWith('╰')) + 1)
            .Where(l => !l.StartsWith("Docs: ", StringComparison.Ordinal) && !l.StartsWith(_dir[..10], StringComparison.Ordinal))
            .ToList();
        const string message = "The checks missed a change to 'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — "
            + "Examples that reached the change and passed: 2. The versions differ (weightKg = 20): ask the policy owner for the expected result. Add `(20) == ___` to a verify block of "
            + "`ParcelFee`.";
        Assert.Equal(
        [
            "Discovery: 2 limits on 1 rule. Use -v to list them.",
            "Exploration: 1000/1000 inputs, seed 42, engines evaluator, 0 failures.",
            "::group::Mutation analysis",
            "Mutation: measuring 1 variant(s) in 1 declaration(s).",
            "::endgroup::",
            // The console wraps the diagnostic at 200 columns; the annotation is one line.
            "  ERR TRULIC3017 Weak.trulic(5,10): The checks missed a change to 'Examples.MutationUnderConstrained.ParcelFee': "
                + "`>` -> `>=` — Examples that reached the change and passed: 2. The versions differ ",
            "(weightKg = 20): ask the policy owner for the expected result. Add `(20) == ___` to a verify block of `ParcelFee`.",
            "::error file=Weak.trulic,line=5,col=10,title=TRULIC3017::" + message,
            "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (use --update-baseline to record a baseline), 1 survivor(s).",
            "Draft Examples.MutationUnderConstrained.ParcelFee: (20) == ___ could address 1 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
            "Drafts leave 0 variant(s) and 0 outcome(s) without a suggestion. Only completed examples count.",
            "Build failed.",
        ], after);
        // The workers' time is the one figure a run does not repeat.
        var page = System.Text.RegularExpressions.Regex.Replace(
            File.ReadAllText(summary), @"^- \d+(s|m\d\ds) `", "- TIME `", System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.Equal(
            """
            ### Mutation analysis

            Measured 1 variant(s) in 1 changed declaration(s); reused 0 unchanged declaration(s).

            | Verdict | Variants |
            | --- | ---: |
            | Told apart by a row | 0 |
            | Told apart by a defect | 0 |
            | Rejected by analysis | 0 |
            | Told apart by a proof | 0 |
            | Equivalent (Z3) | 0 |
            | Equivalent (exhaustive) | 0 |
            | Survived | 1 |
            | No independent oracle | 0 |
            | Unassessed | 0 |
            | Total | 1 |

            **Survivors**

            - `Examples.MutationUnderConstrained.ParcelFee` `Weak.trulic(5,10)`: `>` -> `>=` (TRULIC3017 error)

            **Slowest declarations**

            - TIME `Examples.MutationUnderConstrained.ParcelFee`, 1 variant(s)


            """.ReplaceLineEndings("\n"),
            page);
    }

    /// <summary>A function with a protected result: the guide hides the `!b` -> `b` edit, and every row states the
    /// result. The annotation, the job summary and a verbose build hide the same text (#1934).</summary>
    [Fact]
    public void InAWorkflow_AProtectedResult_StaysOutOfTheAnnotationsAndTheJobSummary()
    {
        File.WriteAllText(Path.Combine(_dir, "Flag.trulic"), """
            module Demo.Flag

            tag Secret redacts
            pure Flag(b: Boolean, c: Boolean): @Secret Boolean
            {
              return !b && c

              verify "f" {
                (false, false) == false
              }
            }
            """);
        var summary = Path.Combine(_dir, "summary.md");

        int exit;
        string output;
        using (GitHubActions.Simulate(summary))
            (exit, output, _) = CliCommandHarness.RunCapturingStreamsIn<CompileCommand>(_dir, "compile", "-v");

        Assert.Equal(1, exit);
        var lines = output.ReplaceLineEndings("\n").Split('\n');
        const string hint = " — Examples that reached the change and passed: 1. The versions differ. Trulic hides the input "
            + "to protect a value. Add a verify row that pins the intended outcome.";
        Assert.Equal(
        [
            "::error file=Flag.trulic,line=4,col=11,title=TRULIC3017::The checks missed a change to 'Demo.Flag.Flag': "
                + "`(b: Boolean, c: Boolean)` -> `(c: Boolean, b: Boolean)`" + hint,
            "::error file=Flag.trulic,line=6,col=10,title=TRULIC3017::The checks missed a change to 'Demo.Flag.Flag': [redacted]" + hint,
        ], lines.Where(line => line.StartsWith("::error ", StringComparison.Ordinal)));
        Assert.Equal(
        [
            "  survived Demo.Flag.Flag: [redacted] Flag.trulic(6,10)",
            "  survived Demo.Flag.Flag: `(b: Boolean, c: Boolean)` -> `(c: Boolean, b: Boolean)` Flag.trulic(4,11)",
        ], lines.Where(line => line.StartsWith("  survived ", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal(
        [
            "- `Demo.Flag.Flag` `Flag.trulic(4,11)`: `(b: Boolean, c: Boolean)` -> `(c: Boolean, b: Boolean)` (TRULIC3017 error)",
            "- `Demo.Flag.Flag` `Flag.trulic(6,10)`: [redacted] (TRULIC3017 error)",
        ], File.ReadAllText(summary).ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("- `Demo.Flag.Flag` `", StringComparison.Ordinal)));
    }

    /// <summary>A protected value decides each function and the transition, so each claim keeps its verdict, its
    /// assertion and the outcome of the replay, and leaves out its input. The cache and a tag edit do not change that
    /// (#1944).</summary>
    [Fact]
    public void InAWorkflow_AProtectedValueThatDecidesAClaim_KeepsTheFailureAndWithholdsTheCounterexample()
    {
        File.WriteAllText(Path.Combine(_dir, "trulic.json"), "{}");
        const string defect = "arithmetic overflow is reachable — counter-example: ";
        string[] Shown(string input, string replayed, string fallthrough) =>
        [
            "::error file=Keys.trulic,line=28,col=5,title=TRULIC3026::Forall claim 'positive' on `Demo.Keys.Scale`: " + defect + input,
            "  FAIL Keys.trulic(19,5) forall_IsPin_never",
            "       assertion row 1 (line 20) is falsifiable — counter-example: " + input,
            "       cross-checked: Z3's counterexample fails when run: " + input,
            "  FAIL Keys.trulic(28,5) forall_Scale_positive",
            "       " + defect + input,
            "       cross-checked: Z3's counterexample fails when run: " + replayed,
            "  PASS Keys.trulic(41,13) vc.fallthrough.Stage.Try.Open",
            "       transition 'Try' in union 'Stage' falls through to `otherwise rejects JobError.GaveUp` from 'Open', for example: " + fallthrough,
        ];
        var withheld = Shown("[redacted]", "[redacted]", "[redacted]");
        var shown = Shown("n = 917338", "defect (arithmetic overflow): the result exceeds the Integer range; n = 917338", "code = 917334");

        var cold = Build("tag Credential redacts");
        Assert.Equal(withheld, cold.Claims);
        Assert.Equal([], cold.Disclosing);
        var cached = Build("tag Credential redacts");
        Assert.Equal(withheld, cached.Claims);
        Assert.Equal([], cached.Disclosing);
        var opened = Build("tag Credential");
        Assert.Equal(shown, opened.Claims);
        Assert.Equal(["cases.trx", "cases.xml", "docs/generated/Demo.Keys.md", "docs/generated/README.md", "output"], opened.Disclosing);
        var closed = Build("tag Credential redacts");
        Assert.Equal(withheld, closed.Claims);
        Assert.Equal([], closed.Disclosing);

        // The annotations and the lines of each failed claim and of the fall-through, and each surface that names an input.
        (string[] Claims, string[] Disclosing) Build(string tag)
        {
            File.WriteAllText(Path.Combine(_dir, "Keys.trulic"), $$"""
                module Demo.Keys

                {{tag}}

                error JobError {
                    GaveUp
                }

                pure Pin(): @Credential Integer {
                    return 917333

                    verify "pin" { () == 917333 }
                }

                pure IsPin(n: Integer): Boolean {
                    return n == Pin() + 5

                    verify "is" { (1) == false }
                    verify "never" forall (n) {
                        (n) == false
                    }
                }

                pure Scale(n: Integer): Integer {
                    return n == Pin() + 5 ? n * 9223372036854775 : 0

                    verify "one" { (1) == 0 }
                    verify "positive" forall (n) where n > 0 {
                        (n) >= 0
                    }
                }

                union Stage {
                    Open
                    Shut

                    transitions {
                        init Open
                        Try(code: Integer) {
                            Open => Shut when code != Pin() + 1
                            otherwise rejects JobError.GaveUp
                        }
                    }
                }
                """);
            var summary = Path.Combine(_dir, "summary.md");
            File.Delete(summary);
            int exit;
            string output;
            using (GitHubActions.Simulate(summary))
                (exit, output, _) = CliCommandHarness.RunCapturingStreamsIn<CompileCommand>(_dir, "compile", "-v",
                    "--report", "junit=cases.xml", "--report", "trx=cases.trx");
            Assert.Equal(1, exit);
            var lines = output.ReplaceLineEndings("\n").Split('\n');
            bool Claim(string line) => line.StartsWith("  FAIL ", StringComparison.Ordinal) || line.EndsWith(" vc.fallthrough.Stage.Try.Open", StringComparison.Ordinal);
            var claims = lines.Where((line, i) => line.Contains("TRULIC3026::", StringComparison.Ordinal) || Claim(line)
                || line.StartsWith("       ", StringComparison.Ordinal) && Claim(lines[..i].Last(l => !l.StartsWith("       ", StringComparison.Ordinal))));
            bool Names(string text) => text.Contains("917338", StringComparison.Ordinal) || text.Contains("917334", StringComparison.Ordinal);
            var files = Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)
                .Where(file => Path.GetFileName(file) != "Keys.trulic" && !file.Contains(".trulic" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                .Where(file => Names(File.ReadAllText(file)))
                .Select(file => Path.GetRelativePath(_dir, file).Replace('\\', '/'));
            return ([.. claims], [.. (Names(output) ? files.Append("output") : files).Order(StringComparer.Ordinal)]);
        }
    }

    [Fact]
    public void ARootInASubfolder_NamesTheAnnotatedFileFromTheCheckout()
    {
        // A folder name that starts with ".." is still inside the checkout.
        var sub = CliCommandHarness.MakeRoot(Path.Combine(_dir, "..rules"));
        File.WriteAllText(Path.Combine(sub, "Weak.trulic"), WeakSource);

        string output;
        using (GitHubActions.Simulate(workspace: _dir))
            (_, output, _) = CliCommandHarness.RunCapturingStreamsIn<CompileCommand>(sub, "compile");

        Assert.Equal(
            ["::error file=..rules/Weak.trulic,line=5,col=10,title=TRULIC3017"],
            output.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("::error", StringComparison.Ordinal))
                .Select(line => line[..line.IndexOf("::", 2, StringComparison.Ordinal)]));
    }

    [Fact]
    public void AFileOutsideTheCheckout_KeepsItsPathFromTheRoot()
    {
        var annotation = Workflow(Path.Combine(_dir, "elsewhere")).Annotation(
            new Diagnostic("TRULIC3017", "m", DiagnosticSeverity.Error, new SourceLocation(1, 2)), "Fee.trulic", _dir);

        Assert.Equal("::error file=Fee.trulic,line=1,col=2,title=TRULIC3017::m", annotation);
    }

    [Theory]
    [InlineData("Weak.trulic(10,14)", "`Weak.trulic(10,14)`")]
    [InlineData("Fee`[terms](guide)`.trulic(4,7)", "``Fee`[terms](guide)`.trulic(4,7)``")]
    [InlineData("a``b.trulic", "```a``b.trulic```")]
    [InlineData("`x.trulic", "`` `x.trulic ``")]
    public void AJobSummaryLocation_IsOneCodeSpan_WhateverBackticksTheFileNameHolds(string location, string span) =>
        Assert.Equal(span, MutationGate.CodeSpan(location));

    [Fact]
    public void ACancelledBuild_SaysSo_AndExits130()
    {
        File.WriteAllText(Path.Combine(_dir, "Weak.trulic"), WeakSource);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var (exit, output, error) = CliCommandHarness.RunCapturingStreamsIn<CompileCommand>(_dir, "compile", [], cancellation.Token);

        Assert.Equal(CompileCommand.CancelledExitCode, exit);
        Assert.Equal(130, exit);
        Assert.Equal("Build cancelled.\n", output.ReplaceLineEndings("\n"));
        Assert.Equal("", error);
        Assert.False(File.Exists(Path.Combine(_dir, ".trulic", "mutation-results.json")));
    }
}
