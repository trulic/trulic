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
    [Fact]
    public void ThrowingCheck_SuggestsARejectionBlank()
    {
        const string source = """
            module Probe.ThrowingSuggestion
            error E { Bad }
            pure F(n: Integer): Integer
              check n != 7 rejects E.Bad
              verify "paths" {
                (1) == 1
              }
            { return n; }
            """;

        var row = Assert.Single(Run(source).SuggestedRows);
        Assert.Equal("(7) rejects ___", row.Row);
        var rewritten = Assert.Single(RowSuggestion.Rewrite([source.ReplaceLineEndings("\n")]));
        Assert.Equal(1, rewritten.Applied);
        Assert.Equal(source.Replace("    (1) == 1", "    (1) == 1\n    (7) rejects ___", StringComparison.Ordinal)
            .ReplaceLineEndings("\n"), rewritten.Output);
        var blank = Assert.Single(Run(rewritten.Output).Diagnostics, item => item.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.UndefinedSymbol, blank.Code);

        var completed = Run(rewritten.Output.Replace("rejects ___", "rejects E.Bad", StringComparison.Ordinal));
        Assert.Empty(Errors(completed));
        Assert.Equal(2, completed.Results.Count(Trulic.Verification.Coverage.RowOutcomes.Ran));
        Assert.All(completed.Results, result => Assert.Equal(VerificationState.Verified, result.State));
    }

    [Fact]
    public void AliasCheck_SuggestsItsMissingSide_WithABlankExpectedValue()
    {
        const string source = """
            module Probe.AliasSuggestion
            type Item: Integer
              check value > 0 rejects Bad("positive")
              verify "positive" {
                (1) == 1
              }
            """;
        var run = Run(source);
        Assert.Equal(new[] {
            "TRULIC3005 3:9 Item: the false side of check `value > 0` (line 3) is reached by no verify row. The inputs (value = -992) reach it: `trulic compile fix` adds the row `(-992) == ___`, and the expected value is yours to state",
        }, Errors(run));
        var row = Assert.Single(run.SuggestedRows);
        Assert.Equal(("check:Probe.AliasSuggestion.Item", Compiler.CodeGen.BranchSiteKind.Check, 0, "value = -992", "(-992) == ___"),
            (row.Target, row.Key.Kind, row.Key.OutcomeId, row.Inputs, row.Row));
        var rewritten = Assert.Single(RowSuggestion.Rewrite([source.ReplaceLineEndings("\n")]));
        Assert.Equal(1, rewritten.Applied);
        Assert.Equal(source.Replace("    (1) == 1", "    (1) == 1\n    (-992) == ___", StringComparison.Ordinal).ReplaceLineEndings("\n"), rewritten.Output);
        var completed = Run(rewritten.Output.Replace("== ___", "rejects Bad", StringComparison.Ordinal));
        Assert.Empty(Errors(completed));
        var executed = completed.Results.Where(Trulic.Verification.Coverage.RowOutcomes.Ran).ToArray();
        Assert.Equal(2, executed.Length);
        Assert.All(executed, result => Assert.Equal(VerificationState.Verified, result.State));
        Assert.Equal(new[] { 1, 0 }, executed.Select(result => Assert.Single(result.BranchPath!).OutcomeId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AliasCheck_PlanOne_CreatesOrFormatsOnlyItsVerifyBlock(bool existing)
    {
        var source = "module M\ntype Item: Integer check value > 0 rejects Bad(\"positive\")"
            + (existing ? " verify \"positive\" { (1) == 1 }" : "") + "\n";
        var module = TrulicParser.Parse(source);
        var plan = RowSuggestion.PlanOne(source, module, "check:Item", ["(-992) == ___"]);
        Assert.NotNull(plan);
        var output = RowSuggestion.Apply(plan.Value.Source, plan.Value.Insertion);
        var expected = existing ? """
            module M

            type Item: Integer
                check value > 0 rejects Bad("positive")
                verify "positive" {
                    (1) == 1
                    (-992) == ___
                }

            """ : """
            module M
            type Item: Integer check value > 0 rejects Bad("positive")
                verify "Item" {
                    (-992) == ___
                }

            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), output);
    }

    [Fact]
    public void AliasParserDomain_DoesNotSuggestAnInputOnlyTheParserCanReach()
    {
        var run = Run("""
            module M
            type Item: Integer
              check value > 0 rejects First("positive")
              check value >= 0 rejects Second("non-negative")
              verify "conversion" {
                (0) rejects First
                (1) == 1
              }
            """);
        Assert.Equal(new[] {
            "TRULIC3005 4:9 Item: the false side of check `value >= 0` (line 4) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
        }, Errors(run));
        Assert.Empty(run.SuggestedRows);
        Assert.Empty(DeadOutcomeRule.Run(run.Modules).Findings);
    }

    [Theory]
    [InlineData("shape")]
    [InlineData("entity")]
    public void RecordCheckOwners_DoNotInventVerifySyntax(string kind)
    {
        var source = $$"""
            module M
            {{kind}} Item {
              Id: Integer
              check Id > 0 rejects Bad because "positive"
            }
            """;
        var run = Run(source);
        Assert.Equal(new[] { "TRULIC3005", "TRULIC3005" }, run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        Assert.Empty(run.SuggestedRows);
        Assert.Null(RowSuggestion.PlanOne(source, run.Modules[0], "Item", ["(0) == ___"]));
    }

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
    private static readonly string Sign = """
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

        """.ReplaceLineEndings("\n");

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
                "TRULIC3005 8:9 Pick: the true side of condition `flag` (line 8) is reached by no verify row. "
                + "The inputs (s = \"A\", flag = true) reach it: `trulic compile fix` adds the row `(\"A\", true) == ___`, and the expected value is yours to state",
                "TRULIC3005 8:17 Pick: the false side of condition `s == \"x\"` (line 8) is reached by no verify row. "
                + "The verifier could not name inputs a row can write that reach it, so no row is suggested",
                "TRULIC3005 8:17 Pick: the true side of condition `s == \"x\"` (line 8) is reached by no verify row. "
                + "The verifier could not name inputs a row can write that reach it, so no row is suggested",
            ],
            Errors(run));
        Assert.Single(run.SuggestedRows);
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

    /// <summary>
    /// The inputs a row is named for reach the outcome without overflowing
    /// on the way (Copilot r4441051952): `n + 9223372036854775807` overflows
    /// for every positive `n`, so no row reaches the then branch, and none
    /// is suggested. The question dropped the body's overflow obligations,
    /// and Z3's `n = 1` made a row that throws before the `if`.
    /// </summary>
    [Fact]
    public void InputsThatOverflowBeforeTheOutcome_AreNotSuggested()
    {
        var run = Run("""
            module Probe.Suggest

            pure Shift(n: Integer): Integer
                verify "shift" {
                    (0) == 9223372036854775807
                }
            {
                let x = n + 9223372036854775807;
                if (n > 0) {
                    return x;
                }
                return x;
            }

            """);

        Assert.Equal(
            "TRULIC3005 9:16 Shift: then branch of `if (n > 0)` (line 9) is reached by no verify row. "
            + "The verifier could not name inputs a row can write that reach it, so no row is suggested",
            Assert.Single(Errors(run)));
        Assert.Empty(run.SuggestedRows);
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

            """.ReplaceLineEndings("\n"), RowSuggestion.Apply(Sign, plan));
    }

    /// <summary>A function with no verify block (a private helper, once #1247
    /// gives one) gets a block named for it, before its body.</summary>
    [Fact]
    public void Plan_ForAFunctionWithNoVerifyBlock_AddsABlockNamedForIt()
    {
        var source = """
            module Probe.Suggest

            pure Clamp(n: Integer): Integer
            {
                if (n < 0) {
                    return 0;
                }
                return n;
            }

            """.ReplaceLineEndings("\n");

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

            """.ReplaceLineEndings("\n"), RowSuggestion.Apply(source, plan));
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

            """.ReplaceLineEndings("\n"), output.Output);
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
    /// A warning the project raises to an error stops the row, as it fails
    /// the build (#1276, PR 2's TheBuildRejects): Name's second `Open` arm
    /// is redundant (TRULIC2086, a warning), raised to an error here, so the
    /// build has an error besides the untaken outcome and nothing is written.
    /// The gate asked what stops a run, which leaves a raised warning out.
    /// A locked code keeps its severity whatever trulic.json says (#1276
    /// pass 9, N23), so the warning raised is one a project may raise.
    /// </summary>
    [Fact]
    public void Rewrite_AddsNoRow_WhenTrulicJsonRaisesAWarningToAnError()
    {
        const string source = """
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

            union Door {
                Open
                Closed
            }

            pure Name(d: Door): Integer
                verify "name" {
                    (Door.Open) == 1
                    (Door.Closed) == 2
                }
            {
                return match d {
                    Open => 1
                    Closed => 2
                    Open => 3
                };
            }

            """;
        var raised = Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
            {
                [DiagnosticCodes.RedundantVariantMatchArm] = Trulic.Compiler.Config.ConfigSeverityOverride.Error,
            },
        };

        var output = Assert.Single(RowSuggestion.Rewrite([source], raised));

        Assert.Equal((0, source), (output.Applied, output.Output));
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
        var source = """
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

            """.ReplaceLineEndings("\n");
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

                """.ReplaceLineEndings("\n")),
            (output.Applied, output.Output));
    }

    private static string[] Rows(VerifyRun run) =>
        [.. run.SuggestedRows.Select(r => $"{r.Target} {r.Key.Line}:{r.Key.Column}:{r.Key.Kind}#{r.Key.OutcomeId} {r.Row}")];

    /// <summary>
    /// A union input is written as its variant, <c>Light.Green</c>: the
    /// variant whose recogniser holds in Z3's model (review item 6, widened
    /// speller).
    /// </summary>
    [Fact]
    public void AUnionInput_IsWrittenAsTheVariantThatReachesTheOutcome()
    {
        var run = Run("""
            module Probe.Suggest

            union Light {
                Red
                Amber
                Green
            }

            pure Go(l: Light): Integer
                verify "go" {
                    (Light.Red) == 0
                }
            {
                return match l {
                    Red => 0
                    Amber => 1
                    Green => 2
                };
            }

            """);

        Assert.Equal(
            [
                "TRULIC3005 16:9 Go: arm `Amber => 1` (line 16) is reached by no verify row. "
                + "The inputs (l = Light.Amber) reach it: `trulic compile fix` adds the row `(Light.Amber) == ___`, "
                + "and the expected value is yours to state",
                "TRULIC3005 17:9 Go: arm `Green => 2` (line 17) is reached by no verify row. "
                + "The inputs (l = Light.Green) reach it: `trulic compile fix` adds the row `(Light.Green) == ___`, "
                + "and the expected value is yours to state",
            ],
            Errors(run));
        Assert.Equal(
            [
                "Probe.Suggest.Go 14:12:Match#1 (Light.Amber) == ___",
                "Probe.Suggest.Go 14:12:Match#2 (Light.Green) == ___",
            ],
            Rows(run));

        // The rows compile and take the arms once their values are stated.
        var source = File.ReadAllText(Path.Combine(_dir, "Module.trulic"));
        var output = Assert.Single(RowSuggestion.Rewrite([source]));
        Assert.Equal(
            (1, source.Replace(
                "        (Light.Red) == 0\n",
                "        (Light.Red) == 0\n        (Light.Amber) == ___\n        (Light.Green) == ___\n",
                StringComparison.Ordinal)),
            (output.Applied, output.Output));
        var stated = output.Output
            .Replace("(Light.Amber) == ___", "(Light.Amber) == 1", StringComparison.Ordinal)
            .Replace("(Light.Green) == ___", "(Light.Green) == 2", StringComparison.Ordinal);
        Assert.Empty(Run(stated).Diagnostics);
    }

    /// <summary>
    /// A parameter the decision does not read takes any value of its type:
    /// a union one a payload-free variant, a String one a letter (review
    /// item 6, e13 <c>Go2</c> and e6 <c>L8</c>).
    /// </summary>
    [Fact]
    public void AParameterTheDecisionDoesNotRead_IsWrittenAsAnyValueOfItsType()
    {
        var run = Run("""
            module Probe.Suggest

            union Light {
                Red
                Green
            }

            pure Go2(l: Light, s: String, n: Integer): Integer
                verify "go" {
                    (Light.Red, "x", 0) == 0
                }
            {
                if (n > 3) {
                    return 1;
                }
                return 0;
            }

            """);

        Assert.Equal(
            [
                "TRULIC3005 13:16 Go2: then branch of `if (n > 3)` (line 13) is reached by no verify row. "
                + "The inputs (l = Light.Red, s = \"A\", n = 4) reach it: `trulic compile fix` adds the row "
                + "`(Light.Red, \"A\", 4) == ___`, and the expected value is yours to state",
            ],
            Errors(run));
        Assert.Equal(["Probe.Suggest.Go2 13:5:If#1 (Light.Red, \"A\", 4) == ___"], Rows(run));
    }

    /// <summary>
    /// Strings the decision compares with each other are written as letters
    /// that keep the model's equalities. A String compared with a literal
    /// still gets no row: the encoder refuses a String literal (ADR-0028).
    /// </summary>
    [Fact]
    public void StringInputsComparedWithEachOther_AreWrittenAsLettersThatKeepTheirEquality()
    {
        var run = Run("""
            module Probe.Suggest

            pure Same(a: String, b: String): Integer
                verify "same" {
                    ("x", "y") == 0
                }
            {
                if (a == b) {
                    return 1;
                }
                return 0;
            }

            """);

        Assert.Equal(
            [
                "TRULIC3005 8:17 Same: then branch of `if (a == b)` (line 8) is reached by no verify row. "
                + "The inputs (a = \"A\", b = \"A\") reach it: `trulic compile fix` adds the row "
                + "`(\"A\", \"A\") == ___`, and the expected value is yours to state",
            ],
            Errors(run));
        Assert.Equal(["Probe.Suggest.Same 8:5:If#1 (\"A\", \"A\") == ___"], Rows(run));
    }

    /// <summary>
    /// A String whose length the decision reads gets no row: the model's
    /// length belongs to no string a letter spells.
    /// </summary>
    [Fact]
    public void AStringInputTheDecisionReadsOtherwiseThanByEquality_GetsNoRow()
    {
        var run = Run("""
            module Probe.Suggest

            pure Long(s: String): Integer
                verify "long" {
                    ("x") == 0
                }
            {
                if (s.Length > 3) {
                    return 1;
                }
                return 0;
            }

            """);

        Assert.Equal(
            [
                "TRULIC3005 8:23 Long: then branch of `if (s.Length > 3)` (line 8) is reached by no verify row. "
                + "The verifier could not name inputs a row can write that reach it, so no row is suggested",
            ],
            Errors(run));
        Assert.Empty(Rows(run));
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
