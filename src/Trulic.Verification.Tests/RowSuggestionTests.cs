using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The row suggestion for an untaken outcome (#1276 Q2 = A): Z3 finds inputs
/// that reach it, TRULIC3005 names the row <c>trulic compile fix</c> adds,
/// and the row's expected value is the blank <c>___</c>, never a value read
/// from the code. When no input a row can write is found, no row is
/// suggested and the message says so. <see cref="RowSuggestion.Plan"/> is
/// the insertion both <c>compile fix</c> and the editor apply.
/// </summary>
public sealed class RowSuggestionTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-row-suggestion-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private VerifyRun Run(string source)
    {
        File.WriteAllText(Path.Combine(_dir, "Module.trulic"), source.ReplaceLineEndings("\n"));
        return VerifyRunner.Run(_dir);
    }

    private static string[] Errors(VerifyRun run) =>
    [
        .. run.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"),
    ];

    // Line numbers are load-bearing.
    private const string Sign = """
        module Probe.Suggest

        pure Sign(n: Integer): Integer
            verify "sign" {
                (3) == 1
            }
        {
            if (n < 0) {
                return -1;
            }
            return 1;
        }

        """;

    [Fact]
    public void AnUntakenOutcome_NamesTheRowZ3sInputsMake_WithABlankExpectedValue()
    {
        var run = Run(Sign);

        Assert.Equal(
            [
                "TRULIC3005 8:16 Sign: then branch of `if (n < 0)` (line 8) is reached by no verify row. "
                + "The inputs (n = -1000) reach it: `trulic compile fix` adds the row `(-1000) == ___`, "
                + "and the expected value is yours to state",
            ],
            Errors(run));
        var row = Assert.Single(run.SuggestedRows);
        Assert.Equal(("Probe.Suggest.Sign", 8, 5, "n = -1000", "(-1000) == ___"),
            (row.Target, row.Key.Line, row.Key.Column, row.Inputs, row.Row));
    }

    /// <summary>
    /// The encoder knows a String only by equality, so the input Z3 finds
    /// spells no characters that reach `s == "x"`: no row is suggested, and
    /// the message says so.
    /// </summary>
    [Fact]
    public void WhenZ3FindsNoInputARowCanWrite_NoRowIsSuggested_AndTheMessageSaysSo()
    {
        var run = Run("""
            module Probe.Suggest

            pure Pick(s: String, flag: Boolean): Integer
                verify "pick" {
                    ("y", false) == 0
                }
            {
                if (flag && s == "x") {
                    return 2;
                }
                return 0;
            }

            """);

        Assert.Equal(
            [
                "TRULIC3005 8:27 Pick: then branch of `if (flag && s == \"x\")` (line 8) is reached by no verify row. "
                + "The verifier could not name inputs a row can write that reach it, so no row is suggested",
            ],
            Errors(run));
        Assert.Empty(run.SuggestedRows);
    }

    /// <summary>
    /// A body that holds a form the encoder does not model (here a `table`)
    /// is not asked of Z3 at all: its outcomes get no row, and the message
    /// says so rather than claiming Z3 searched. The `if` of the same
    /// function's sibling, which the encoder models, still gets one.
    /// </summary>
    [Fact]
    public void ABodyTheEncoderDoesNotModel_GetsNoRow_AndTheMessageSaysSo()
    {
        var run = Run("""
            module Probe.Suggest

            pure Zone(zone: Integer): Integer
                verify "zone" {
                    (1) == 10
                }
            {
                return table (zone) {
                    (1) => 10
                    (_) => 20
                };
            }

            pure Rush(rush: Boolean): Integer
                verify "rush" {
                    (true) == 3
                }
            {
                return if (rush) { 3 } else { 0 };
            }

            """);

        Assert.Equal(
            [
                "TRULIC3005 10:9 Zone: table row `(_) => 20` (line 10) is reached by no verify row. "
                + "The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 19:35 Rush: else branch of `if (rush)` (line 19) is reached by no verify row. "
                + "The inputs (rush = false) reach it: `trulic compile fix` adds the row `(false) == ___`, "
                + "and the expected value is yours to state",
            ],
            Errors(run));
        Assert.Equal(["(false) == ___"], run.SuggestedRows.Select(r => r.Row));
    }

    /// <summary>The diagnostic carries the function and the row it
    /// suggests beside its message (review N7), and one that suggests no row
    /// carries none: what the editor's quick fix reads.</summary>
    [Fact]
    public void TheDiagnostic_CarriesTheFunctionAndTheRow_AndOneWithNoRowCarriesNothing()
    {
        var run = Run(Sign);
        var tabled = Run("""
            module Probe.Suggest

            pure Zone(zone: Integer): Integer
                verify "zone" {
                    (1) == 10
                }
            {
                return table (zone) {
                    (1) => 10
                    (_) => 20
                };
            }

            """);

        Assert.Equal(
            new SuggestedVerifyRow("Sign", "(-1000) == ___"),
            run.Diagnostics.Single(d => d.Code == DiagnosticCodes.UntakenOutcome).SuggestedRow);
        Assert.Null(tabled.Diagnostics.Single(d => d.Code == DiagnosticCodes.UntakenOutcome).SuggestedRow);
    }

    private static FunctionDecl Function(string source, string name) =>
        TrulicParser.TryParse(source).Module!.Declarations.OfType<FunctionDecl>().Single(f => f.Name == name);

    [Fact]
    public void Plan_AddsTheRowsAfterTheLastRowOfTheFirstVerifyBlock()
    {
        var plan = RowSuggestion.Plan(Sign, Function(Sign, "Sign"), ["(-1000) == ___", "(0) == ___"]);

        Assert.NotNull(plan);
        Assert.Equal("""
            module Probe.Suggest

            pure Sign(n: Integer): Integer
                verify "sign" {
                    (3) == 1
                    (-1000) == ___
                    (0) == ___
                }
            {
                if (n < 0) {
                    return -1;
                }
                return 1;
            }

            """, RowSuggestion.Apply(Sign, plan));
    }

    /// <summary>A function with no verify block (a private helper, once #1247
    /// gives one) gets a block named for it, before its body.</summary>
    [Fact]
    public void Plan_ForAFunctionWithNoVerifyBlock_AddsABlockNamedForIt()
    {
        const string source = """
            module Probe.Suggest

            pure Clamp(n: Integer): Integer
            {
                if (n < 0) {
                    return 0;
                }
                return n;
            }

            """;

        var plan = RowSuggestion.Plan(source, Function(source, "Clamp"), ["(-1000) == ___"]);

        Assert.NotNull(plan);
        Assert.Equal("""
            module Probe.Suggest

            pure Clamp(n: Integer): Integer
                verify "Clamp" {
                    (-1000) == ___
                }
            {
                if (n < 0) {
                    return 0;
                }
                return n;
            }

            """, RowSuggestion.Apply(source, plan));
    }

    [Fact]
    public void Plan_IsNone_WhenTheBlocksClosingBraceDoesNotStartItsLine()
    {
        const string source = """
            module Probe.Suggest

            pure Sign(n: Integer): Integer
                verify "sign" { (3) == 1 }
            {
                return 1;
            }

            """;

        Assert.Null(RowSuggestion.Plan(source, Function(source, "Sign"), ["(-1000) == ___"]));
    }

    [Fact]
    public void Rewrite_AddsTheRow_AndTheBlankKeepsTheBuildRed()
    {
        var output = Assert.Single(RowSuggestion.Rewrite([Sign]));

        Assert.Equal(1, output.Applied);
        Assert.Equal("""
            module Probe.Suggest

            pure Sign(n: Integer): Integer
                verify "sign" {
                    (3) == 1
                    (-1000) == ___
                }
            {
                if (n < 0) {
                    return -1;
                }
                return 1;
            }

            """, output.Output);
        // The blank is the author's to fill: until then the build is red.
        Assert.Equal(
            ["TRULIC2002 6:20 '___' is the blank of a suggested row: state the value this row expects"],
            Errors(Run(output.Output)));
    }

    [Fact]
    public void Rewrite_LeavesTheSource_WhenTrulicJsonLowersTheCode()
    {
        var lowered = Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
            {
                [DiagnosticCodes.UntakenOutcome] = Trulic.Compiler.Config.ConfigSeverityOverride.Warning,
            },
        };

        var output = Assert.Single(RowSuggestion.Rewrite([Sign], lowered));

        Assert.Equal((0, Sign), (output.Applied, output.Output));
    }

    /// <summary>
    /// An error the project lowered does not stop the row (review B1): the
    /// dead inner then (TRULIC3022) is a warning under this trulic.json, so
    /// the build's only errors are the untaken outcomes and the row is added.
    /// The gate read each diagnostic's raw severity.
    /// </summary>
    [Fact]
    public void Rewrite_AddsTheRow_WhenTheOtherErrorIsOneTrulicJsonLowers()
    {
        const string source = """
            module Probe.Suggest

            pure Sign(n: Integer): Integer
                verify "sign" {
                    (3) == 1
                }
            {
                if (n < 0) {
                    if (n > 5) {
                        return 7;
                    }
                    return -1;
                }
                return 1;
            }

            """;
        var lowered = Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
            {
                [DiagnosticCodes.UnreachableOutcome] = Trulic.Compiler.Config.ConfigSeverityOverride.Warning,
            },
        };

        var output = Assert.Single(RowSuggestion.Rewrite([source], lowered));

        Assert.Equal(
            (1, """
                module Probe.Suggest

                pure Sign(n: Integer): Integer
                    verify "sign" {
                        (3) == 1
                        (-1000) == ___
                    }
                {
                    if (n < 0) {
                        if (n > 5) {
                            return 7;
                        }
                        return -1;
                    }
                    return 1;
                }

                """),
            (output.Applied, output.Output));
    }

    /// <summary>A failed row takes no outcome, so the outcomes it would take
    /// are named too: no row is added until the rows pass.</summary>
    [Fact]
    public void Rewrite_LeavesTheSource_WhenARowFails()
    {
        var failing = Sign.Replace("(3) == 1", "(3) == 2", StringComparison.Ordinal);

        var output = Assert.Single(RowSuggestion.Rewrite([failing]));

        Assert.Equal((0, failing), (output.Applied, output.Output));
    }
}
