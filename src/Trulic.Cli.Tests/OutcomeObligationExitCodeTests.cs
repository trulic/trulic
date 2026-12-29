using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

public sealed class OutcomeObligationExitCodeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-3005-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    /// <summary>One row, which takes the false side of the `if` and leaves its
    /// then branch untaken. Formatted, so the outcome is the only diagnostic.</summary>
    private static readonly string Untaken = """
        module Test.Sign

        pure Sign(n: Integer): Integer {
            if (n < 0) {
                return -1
            } else {
                return 1
            }

            verify "positive" { (0) == 1 }
        }
        """.ReplaceLineEndings("\n");

    private string Workspace(string source, string config)
    {
        var input = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), source + "\n");
        File.WriteAllText(Path.Combine(input, "trulic.json"), config);
        return input;
    }

    private static void AssertOutcomeDiagnostic(string severity, string verdict, string output)
    {
        var lines = CliCommandHarness.DiagnosticsAndVerdict(output).ToArray();
        Assert.Equal(2, lines.Length);
        var match = System.Text.RegularExpressions.Regex.Match(
            lines[0],
            $@"^  {severity} TRULIC3005 Module\.trulic\(4,16\): Sign: then branch of `if \(n < 0\)` \(line 4\) is reached by no verify row\. The inputs \(n = (-?\d+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected value is yours to state$");
        Assert.True(match.Success, $"Unexpected diagnostic:\n{lines[0]}");
        Assert.True(long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) < 0);
        Assert.Equal(verdict, lines[1]);
    }

    [Fact]
    public void FailedBoundary_LeadsWithTheRow_OnColdAndWarmBuilds()
    {
        const string source = """
            module Dx.Rates

            pure Band(n: Integer): Boolean {
                return match n {
                    < 0 => true
                    _ => false
                }

                verify "boundary" {
                    (-1) == false
                    (0) == false
                }
            }
            """;
        var input = Workspace(source, """{"verify":{"failOn":[]}}""");
        for (var build = 0; build < 2; build++)
        {
            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");
            Assert.Equal(1, exit);
            Assert.Equal(
                """
                  FAIL Module.trulic(10,9) Band "boundary" row 1 (n = -1)
                       expected false
                       actual   true
                       Band selected arm `< 0 => true` at 5:9
                  ERR TRULIC3005 Module.trulic(5,9): Band: arm `< 0 => true` (line 5) needs passing evidence. Band "boundary" row 1 at 10:9 reached it and failed.
                """.ReplaceLineEndings("\n"), output.ReplaceLineEndings("\n").Split("╭", StringSplitOptions.None)[0].TrimEnd());
        }
        var (fix, _) = CliCommandHarness.RunIn<CompileFixCommand>(input, "fix");
        Assert.Equal(0, fix);
        Assert.Equal(source + "\n", File.ReadAllText(Path.Combine(input, "Module.trulic")));
    }

    [Fact]
    public void FailedBoundary_RedactsValuesAndKeepsEachReportResult()
    {
        const string source = """
            module Dx.Rates

            tag Vault propagates redacts

            pure Band(n: @Vault Integer): Integer {
                return match n {
                    > 0 => 5432167
                    _ => 0
                }

                verify "boundary" {
                    (1234567) == 9876543
                    (0) == 0
                }
            }
            """;
        var input = Workspace(source, "{}");
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile",
            "--report", "junit=cases.xml", "--report", "trx=cases.trx");
        Assert.Equal(1, exit);
        Assert.Equal(
            """
              FAIL Module.trulic(12,9) Band "boundary" row 1 ([redacted])
                   expected [redacted]
                   actual   [redacted]
                   Band selected [redacted] at 7:9
              ERR TRULIC3005 Module.trulic(7,9): Band: this outcome needs passing evidence. Band "boundary" row 1 at 12:9 reached it and failed.
            """.ReplaceLineEndings("\n"), output.ReplaceLineEndings("\n").Split("╭", StringSplitOptions.None)[0].TrimEnd());
        BuildReportTests.Check(input, ("Band_boundary_Case1", "Failed"), ("Band_boundary_Case2", "Passed"),
            ("vc.table.reach.Band.7_9", "Passed"), ("vc.table.reach.Band.8_9", "Passed"),
            ("TRULIC3005 Dx.Rates.Band (7,9)", "Failed"), ("Mutation skipped Dx.Rates.Band", "Failed"));
        foreach (var text in new[] { output, File.ReadAllText(Path.Combine(input, "cases.xml")), File.ReadAllText(Path.Combine(input, "cases.trx")) })
            Assert.DoesNotMatch("1234567|9876543|5432167", text);
    }

    [Fact]
    public void AProtectedParameterCheckKeepsTheWitnessOutOfTheHintAndFix()
    {
        const string source = """
            module Test.Search

            tag Credential redacts

            error E {
                Bad
            }

            pure Pin(): @Credential Integer {
                return 53951

                verify "pin" { () == 53951 }
            }

            pure IsPin(n: Integer): Boolean {
                if (n == Pin()) {
                    return true
                }
                return false

                verify "pin" { (1) == false }
            }

            type Big: Integer
                check value > 100000 || IsPin(value) rejects E.Bad
                verify "big" {
                    (200000) == 200000
                    (1) rejects E.Bad
                }

            pure Rate(n: Big): Integer {
                if (n > 100000) {
                    return 7
                }
                return 0

                verify "high" { (200000) == 7 }
            }
            """;
        var input = Workspace(source, "{}");
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");
        Assert.Equal(1, exit);
        Assert.Equal("  ERR TRULIC3005 Module.trulic(32,5): Rate: the false side of `if (n > 100000)` (line 32) is reached by no verify row. "
            + "An input reaches it, but the hint leaves it out, because a protected value decides it",
            Assert.Single(CliCommandHarness.DiagnosticsAndVerdict(output), line => line.Contains("TRULIC3005 Module.trulic(32,5)", StringComparison.Ordinal)));
        var fix = CliCommandHarness.RunIn<CompileFixCommand>(input, "fix");
        Assert.Equal(0, fix.ExitCode);
        Assert.Equal(source + "\n", File.ReadAllText(Path.Combine(input, "Module.trulic")));
    }

    /// <summary>A hint quotes a rule as the guide shows it: a decision that reads a protected value is hidden whole, with the
    /// number it compares, and a decision that reads none stays.</summary>
    [Fact]
    public void AHint_HidesEachPartOfARule_ThatTheGuideHides()
    {
        const string source = """
            module Test.Hints

            tag Vault redacts

            shape Card { @Vault Pin: Integer, Level: Integer }

            @Vault const Limit: Integer = 7000001

            pure Over(n: Integer, limit: @Vault Integer): Boolean {
                return n > limit
                verify "over" { (n: 2, limit: 1) == true }
            }

            pure Argument(n: Integer): Integer {
                if (Over(n: n, limit: 7000002)) { return 1 }
                return 0
                verify "small" { (1) == 0 }
            }

            pure Parameter(pin: @Vault Integer): Integer {
                return pin == 7000003 ? 1 : 0
                verify "small" { (1) == 0 }
            }

            pure Local(card: Card): Integer {
                let held = card.Pin + 7000004
                if (held == 7000013) { return 1 }
                return 0
                verify "small" { (Card { Pin: 1, Level: 1 }) == 0 }
            }

            pure Field(card: Card): Integer {
                if (card.Pin == 7000006 && card.Level == 3) { return 1 }
                return 0
                verify "small" { (Card { Pin: 1, Level: 1 }) == 0 }
            }

            pure Constant(n: Integer): Integer {
                if (n == Limit) { return 1 }
                return 0
                verify "small" { (1) == 0 }
            }

            pure Arm(card: Card): Integer {
                return match card.Pin {
                    7000007 => 1
                    n when n > 7000008 => 2
                    _ => 0
                }
                verify "small" { (Card { Pin: 1, Level: 1 }) == 0 }
            }

            pure Row(level: Integer, pin: @Vault Integer): Integer {
                return match (level, pin) {
                    (4, 7000009) => 1
                    (_, _) => 0
                }
                verify "small" { (1, 1) == 0 }
            }

            pure Made(n: Integer): Card {
                return match n {
                    5 => Card { Pin: 7000010, Level: 6 }
                    _ => Card { Pin: 1, Level: 1 }
                }
                verify "small" { (1) is { Level: 1 } }
            }

            pure Public(n: Integer): Card {
                if (n > 8) { return Card { Pin: 7000011, Level: 9 } }
                return Card { Pin: 1, Level: 1 }
                verify "small" { (1) is { Level: 1 } }
            }

            pure Step(pin: @Vault Integer): Integer {
                let code = match pin {
                    7000014 => 1
                    _ => 0
                }
                return code
                verify "small" { (1) == 0 }
            }

            pure Issued(n: Integer): @Vault Integer {
                return match n {
                    10 => 7000012
                    _ => 0
                }
                verify "small" { (1) == 0 }
            }
            """;
        var input = Workspace(source, """{ "docs": { "formats": ["markdown"] } }""");
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile", "--no-explore");
        Assert.Equal(1, exit);
        var lines = CliCommandHarness.DiagnosticsAndVerdict(output).ToList();

        Assert.Equal(
            [
                "Argument: then branch of `if ([redacted])`",
                "Parameter: then branch of `[redacted] ? …`",
                "Local: then branch of `if ([redacted])`",
                "Field: then branch of `if ([redacted])`",
                "Field: the true side of condition `[redacted]`",
                "Field: the false side of condition `[redacted]`",
                "Field: the true side of condition `[redacted]`",
                "Constant: then branch of `if ([redacted])`",
                "Arm: arm `[redacted] => 1`",
                "Arm: arm `[redacted] when [redacted] => 2`",
                "Arm: the true side of guard `[redacted]`",
                "Row: table row `(4, [redacted]) => 1`",
                "Made: arm `5 => Card { Pin: [redacted], Level: 6 }`",
                "Public: then branch of `if (n > 8)`",
                "Step: arm `[redacted]`",
                "Issued: arm `10 => [redacted]`",
            ],
            lines.Where(line => line.Contains("TRULIC3005", StringComparison.Ordinal))
                .Select(line => line[(line.IndexOf("): ", StringComparison.Ordinal) + 3)..line.IndexOf(" (line ", StringComparison.Ordinal)]));
        Assert.Contains(lines, line => line.Contains("Test.Hints.Argument': [redacted] ", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("Test.Hints.Public': `if (n > 8) { … }` -> `(removed)`", StringComparison.Ordinal));

        var pages = Directory.GetFiles(Path.Combine(input, "docs", "generated"), "*.md").Select(File.ReadAllText).ToList();
        Assert.Contains(pages, page => page.Contains("`if (n > 8) { … } -> (removed)`", StringComparison.Ordinal));
        Assert.DoesNotMatch("70000[01][0-9]", string.Join("\n", [output, .. pages]));
    }

    [Fact]
    public void Compile_ExitsNonZero_AndNamesTheOutcome()
    {
        var input = Workspace(Untaken, "{}");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");

        Assert.Equal(1, exit);
        AssertOutcomeDiagnostic("ERR", "Build failed.", output);
    }

    [Theory]
    [InlineData("warning")]
    [InlineData("info")]
    [InlineData("none")]
    public void RushFee_RequiresBothOutcomes_OnColdAndWarmBuilds(string severity)
    {
        const string source = """
            module Shipping.Rates

            pure Fee(rush: Boolean): Integer {
                return rush ? 12 : 5

                verify "standard" { (false) == 5 }
            }
            """;
        var input = Workspace(source, $$"""{ "diagnostics": { "TRULIC3005": "{{severity}}" } }""");
        const string ignored = "  WRN TRULIC4006: Diagnostic 'TRULIC3005' cannot be overridden (syntax, semantic, and soundness-floor diagnostics are locked). This override is ignored.";
        for (var build = 0; build < 2; build++)
        {
            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");
            Assert.Equal(1, exit);
            Assert.Equal([ignored,
                "  ERR TRULIC3005 Module.trulic(4,19): Fee: then branch of `rush ? …` (line 4) is reached by no verify row. The inputs (rush = true) reach it: `trulic compile fix` adds the row `(true) == ___`, and the expected value is yours to state",
                "Build failed."], CliCommandHarness.DiagnosticsAndVerdict(output.ReplaceLineEndings("\n").Replace("\nexpected value", " expected value", StringComparison.Ordinal)));
        }
        File.WriteAllText(Path.Combine(input, "Module.trulic"),
            source.Replace("{ (false) == 5 }", "{\n        (false) == 5\n        (true) == 12\n    }", StringComparison.Ordinal) + "\n");
        var repaired = CliCommandHarness.RunIn<CompileCommand>(input, "compile");
        Assert.Equal(0, repaired.ExitCode);
        Assert.Equal([ignored, "Build passed."], CliCommandHarness.DiagnosticsAndVerdict(repaired.Output));
    }
}
