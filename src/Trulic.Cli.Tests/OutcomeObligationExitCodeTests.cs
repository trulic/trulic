using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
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

        pure Sign(n: Integer): Integer
            verify "positive" {
                (0) == 1
            }
        {
            if (n < 0) {
                return -1
            } else {
                return 1
            }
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
            $@"^  {severity} TRULIC3005 Module\.trulic\(8,16\): Sign: then branch of `if \(n < 0\)` \(line 8\) is reached by no verify row\. The inputs \(n = (-?\d+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected value is yours to state$");
        Assert.True(match.Success, $"Unexpected diagnostic:\n{lines[0]}");
        Assert.True(long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) < 0);
        Assert.Equal(verdict, lines[1]);
    }

    [Fact]
    public void FailedBoundary_LeadsWithTheRow_OnColdAndWarmBuilds()
    {
        const string source = """
            module Dx.Rates

            pure Band(n: Integer): Boolean
                verify "boundary" {
                    (-1) == false
                    (0) == false
                }
            {
                return match n {
                    < 0 => true
                    _ => false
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
                  FAIL Module.trulic(5,9) Band "boundary" row 1 (n = -1)
                       expected false
                       actual   true
                       Band selected arm `< 0 => true` at 10:9
                  ERR TRULIC3005 Module.trulic(10,9): Band: arm `< 0 => true` (line 10) needs passing evidence. Band "boundary" row 1 at 5:9 reached it and failed.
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

            pure Band(n: @Vault Integer): Integer
                verify "boundary" {
                    (1234567) == 9876543
                    (0) == 0
                }
            {
                return match n {
                    > 0 => 5432167
                    _ => 0
                }
            }
            """;
        var input = Workspace(source, "{}");
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile",
            "--report", "junit=cases.xml", "--report", "trx=cases.trx");
        Assert.Equal(1, exit);
        Assert.Equal(
            """
              FAIL Module.trulic(7,9) Band "boundary" row 1 ([redacted])
                   expected [redacted]
                   actual   [redacted]
                   Band selected [redacted] at 12:9
              ERR TRULIC3005 Module.trulic(12,9): Band: this outcome needs passing evidence. Band "boundary" row 1 at 7:9 reached it and failed.
            """.ReplaceLineEndings("\n"), output.ReplaceLineEndings("\n").Split("╭", StringSplitOptions.None)[0].TrimEnd());
        BuildReportTests.Check(input, ("Band_boundary_Case1", "Failed"), ("Band_boundary_Case2", "Passed"),
            ("vc.table.reach.Band.12_9", "Passed"), ("vc.table.reach.Band.13_9", "Passed"),
            ("TRULIC3005 Dx.Rates.Band (12,9)", "Failed"), ("Mutation skipped Dx.Rates.Band", "Failed"));
        foreach (var text in new[] { output, File.ReadAllText(Path.Combine(input, "cases.xml")), File.ReadAllText(Path.Combine(input, "cases.trx")) })
            Assert.DoesNotMatch("1234567|9876543|5432167", text);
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

            pure Fee(rush: Boolean): Integer
                verify "standard" {
                    (false) == 5
                }
            {
                return rush ? 12 : 5
            }
            """;
        var input = Workspace(source, $$"""{ "diagnostics": { "TRULIC3005": "{{severity}}" } }""");
        const string ignored = "  WRN TRULIC4006: Diagnostic 'TRULIC3005' cannot be overridden (syntax, semantic, and soundness-floor diagnostics are locked). This override is ignored.";
        for (var build = 0; build < 2; build++)
        {
            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");
            Assert.Equal(1, exit);
            Assert.Equal([ignored,
                "  ERR TRULIC3005 Module.trulic(8,19): Fee: then branch of `rush ? …` (line 8) is reached by no verify row. The inputs (rush = true) reach it: `trulic compile fix` adds the row `(true) == ___`, and the expected value is yours to state",
                "Build failed."], CliCommandHarness.DiagnosticsAndVerdict(output.ReplaceLineEndings("\n").Replace("\nexpected value", " expected value", StringComparison.Ordinal)));
        }
        File.WriteAllText(Path.Combine(input, "Module.trulic"),
            source.Replace("(false) == 5", "(false) == 5\n        (true) == 12", StringComparison.Ordinal) + "\n");
        var repaired = CliCommandHarness.RunIn<CompileCommand>(input, "compile");
        Assert.Equal(0, repaired.ExitCode);
        Assert.Equal([ignored, "Build passed."], CliCommandHarness.DiagnosticsAndVerdict(repaired.Output));
    }
}
