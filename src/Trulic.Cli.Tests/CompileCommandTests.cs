using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Trulic.Cli.Commands;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// End-to-end coverage for <c>trulic compile</c> (#922): the verification-state
/// → exit-code mapping, the <c>verify.failOn</c> set in <c>trulic.json</c>
/// (#405), the <c>--report</c> files and the abort reports. The four states map
/// to exit codes through <see cref="CompileCommand"/>: <c>Verified</c> → 0,
/// <c>Failed</c>/<c>Unverified</c> → 1 by default, <c>Refused</c> → 0 by default
/// but 1 when <c>verify.failOn</c> names it. These run the real command against
/// on-disk fixtures; the mapping itself is unit-tested in Trulic.Verification.
/// </summary>
[Collection("CliConsole")]
public sealed class CompileCommandTests
{
    [Fact]
    public void EmptySampleFailsUntilAnExampleReachesTheClaim()
    {
        const string desk = """
            module Audit.Desk

            import Audit.Policy

            pure Quote(n: Integer): Boolean
              verify "example" { (20) == false }
              verify "all" forall (n) where n == 8000000 + 1 {
                (n) == false
              }
            {
              return Approved(n)
            }
            """;
        InTempWorkspace(desk, dir =>
        {
            File.WriteAllText(Path.Combine(dir, "Policy.trulic"), """
                module Audit.Policy

                pure Approved(n: Integer): Boolean
                  verify "cutoff" {
                    (20) == false
                    (19) == true
                  }
                {
                  return n < 20
                }
                """);
            string Guide() => File.ReadLines(Path.Combine(dir, "docs", "generated", "Audit.Desk.md"))
                .Single(line => line.StartsWith("- **all**", StringComparison.Ordinal));

            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            Assert.Contains("ERR TRULIC3007 Module.trulic(7,3): Forall claim 'all' on `Audit.Desk.Quote` undischarged", output);
            Assert.Equal("- **all** _[unverified]_ — `forall (n) where n == 8000000 + 1`", Guide());

            File.WriteAllText(Path.Combine(dir, "Module.trulic"), desk.Replace("(20)", "(8000001)", StringComparison.Ordinal));
            for (var build = 0; build < 2; build++)
            {
                (exit, output) = RunVerify(dir);
                Assert.Equal(0, exit);
                Assert.Contains("WRN TRULIC3006 Module.trulic(7,3)", output);
                Assert.Equal("- **all** _[sampled(1)]_ — each assertion held on at least this many samples — `forall (n) where n == 8000000 + 1`", Guide());
            }
        });
    }

    [Fact]
    public void SiblingContainerExpectation_StopsTheBuildBeforeVerification()
    {
        InTempWorkspace("""
            module Claim
            type UserId: Integer
            type OrderId: Integer
            type Orders: List<OrderId>
            pure Same(): List<UserId>
            verify "mixed" { () == Orders([1]).Value }
            { return [1] }
            """, dir =>
        {
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            var generated = Path.Combine(dir, "docs", "generated");
            Assert.Equal("  ERR TRULIC2093 Module.trulic(6,18): operator `==` mixes distinct constrained aliases `UserId` and `OrderId` inside its operands — sibling aliases are nominally distinct even when they share a base \ntype, so comparing them defeats the distinction the aliases exist to create\n"
                + "       unwrap the contained alias chains to their raw bases before comparing the containers\n"
                + $"Docs: 1 file(s) written to {generated}.\n"
                + "Build aborted due to compilation errors.\n", output);
            var readme = File.ReadAllText(Path.Combine(generated, "README.md"));
            Assert.Contains("Build failed", readme, StringComparison.Ordinal);
            Assert.Contains("TRULIC2093", readme, StringComparison.Ordinal);
        });
    }

    /// <summary>A diagnostic's help prints on the line under it.</summary>
    [Fact]
    public void ADiagnosticWithHelp_PrintsTheHelpUnderIt()
    {
        InTempWorkspace("""
            module Bare
            pure F(n: Integer): Integer
              verify "v" { (1) == 1 }
            {
              n
            }
            """, dir =>
        {
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            var generated = Path.Combine(dir, "docs", "generated");
            Assert.Equal("  ERR TRULIC1001 Module.trulic(5,3): expected a statement (`let`, `return`, `reject`, `emit`, `if`, or `match`), found `n`\n"
                + "       blocks contain only statements; write `return <value>` to return a value\n"
                + $"Docs: 1 file(s) written to {generated}.\n"
                + "Build aborted due to compilation errors.\n", output);
        });
    }

    /// <summary><c>Cases.Answer.Number(n)</c> constructs a case, even where an import alias makes
    /// <c>Answer.Number</c> name a function that rejects.</summary>
    [Fact]
    public void ACaseConstruction_SpelledLikeARejectingFunction_Builds()
    {
        InTempWorkspace(null, dir =>
        {
            File.WriteAllText(Path.Combine(dir, "Cases.trulic"), """
                module Test.Cases

                union Answer {
                    Number(Value: Integer)
                }

                """);
            File.WriteAllText(Path.Combine(dir, "Events.trulic"), """
                module Test.Events

                error Fault {
                    Zero
                }

                pure Number(n: Integer): Integer
                    rejects Fault
                    check n != 0 rejects Fault.Zero
                    verify "checked" {
                        (2) == 2
                        (0) rejects Fault.Zero
                    }
                {
                    return n
                }

                """);
            File.WriteAllText(Path.Combine(dir, "Use.trulic"), """
                module Test.Use

                import Test.Cases { Answer }
                import Test.Events as Answer

                pure Mid(n: Integer): Answer
                    verify "wraps" {
                        (0) == Cases.Answer.Number(0)
                    }
                {
                    return Cases.Answer.Number(n)
                }

                """);

            var (exit, output) = RunVerify(dir);

            Assert.Equal(0, exit);
            Assert.DoesNotContain(output.Split('\n'), line => line.StartsWith("  ERR", StringComparison.Ordinal)
                || line.StartsWith("  WRN", StringComparison.Ordinal));
            Assert.Contains("Build passed.", output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void AnIncompleteVariantMatch_StopsBeforeVerification_AndRefreshesFailedDocs()
    {
        InTempWorkspace("""
            module Incomplete
            union State { A, B }
            pure Pick(s: State): Integer
              verify "a" { (State.A) == 1 }
            { return match s { A => 1 } }
            """, dir =>
        {
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            var generated = Path.Combine(dir, "docs", "generated");
            Assert.Equal(
                "  ERR TRULIC2077 Module.trulic(5,10): Match on 'State' does not cover variant 'B'\n"
                + "       Add an arm for 'B', or an unguarded wildcard (_) arm.\n"
                + $"Docs: 1 file(s) written to {generated}.\n"
                + "Build aborted due to compilation errors.\n", output);
            var readme = File.ReadAllText(Path.Combine(generated, "README.md"));
            Assert.Contains("Build failed", readme, StringComparison.Ordinal);
            Assert.Contains("TRULIC2077", readme, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void UntakenBudgetOutcome_ReportsRowsAndLossInsteadOfAborting()
    {
        const string source = """
            module MissingBudget
            pure F(x: Rational, flag: Boolean): Rational
              verify "zero" { (1, false) == 0 }
            { if (flag) { return x rounded Floor to 2000 } return 0 }
            """;
        InTempWorkspace(source, dir =>
        {
            var report = Path.Combine(dir, "loss.trx");
            var (exit, output) = RunVerify(dir, "--report", "trx=" + report);
            Assert.Equal(1, exit);
            var rows = XDocument.Load(report).Descendants().Where(e => e.Name.LocalName == "UnitTestResult").ToArray();
            Assert.Equal(2, rows.Length);
            Assert.Equal(1, rows.Count(row => (string?)row.Attribute("outcome") == "Passed"));
            Assert.Equal(1, rows.Count(row => (string?)row.Attribute("outcome") == "Failed"));
            Assert.Equal(0, rows.Count(row => (string?)row.Attribute("outcome") == "NotExecuted"));
            Assert.Contains("TRULIC3005", output, StringComparison.Ordinal);
            Assert.Contains("backend numeral encoding budget", File.ReadAllText(report), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(10000000)]
    [InlineData(2147483647)]
    public void ExtremeRoundingPrecision_CompileReportsOperationalLoss(int precision)
    {
        var source = $$"""
            module GridBudget
            pure Fine(x: Rational): Rational
              verify "row" { (1.0) == 1.0 }
              verify "identity" forall(x) { (x) == x }
            { return x rounded HalfUp to {{precision}} }
            """;
        InTempWorkspace(source, dir =>
        {
            var report = Path.Combine(dir, "result.trx");
            var (exit, output) = RunVerify(dir, "--report", "trx=" + report);
            Assert.True(exit == 1, $"Exit {exit}: {output}");
            var results = XDocument.Load(report).Descendants().Where(e => e.Name.LocalName == "UnitTestResult").ToArray();
            Assert.Equal(2, results.Length);
            Assert.Equal(1, results.Count(row => (string?)row.Attribute("outcome") == "Passed"));
            Assert.Equal(1, results.Count(row => (string?)row.Attribute("outcome") == "Failed"));
            Assert.Equal(0, results.Count(row => (string?)row.Attribute("outcome") == "NotExecuted"));
            var counters = XDocument.Load(report).Descendants().Single(e => e.Name.LocalName == "Counters");
            Assert.Equal("2", (string?)counters.Attribute("total"));
            Assert.Equal("1", (string?)counters.Attribute("passed"));
            Assert.Equal("1", (string?)counters.Attribute("failed"));
            Assert.Contains("backend numeral encoding budget", File.ReadAllText(report), StringComparison.Ordinal);
            Assert.DoesNotContain("sampled(", File.ReadAllText(report), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("warning", 0)]
    [InlineData("error", 1)]
    [InlineData("info", 0)]
    [InlineData("none", 0)]
    public void ComplexityCeiling_UsesConfiguredBuildSeverity(string? severity, int expectedExit)
    {
        const string source = """
            module Test.Metrics
            pure Pick(b: Boolean): Integer
              verify "both" { (true) == 1
                (false) == 0 }
            { return b ? 1 : 0 }
            """;
        InTempWorkspace(source, dir =>
        {
            var config = "{\"complexity\":{\"max\":1}" + (severity is null ? "" : ",\"diagnostics\":{\"TRULIC3023\":\"" + severity + "\"}") + "}";
            File.WriteAllText(Path.Combine(dir, "trulic.json"), config);
            var (exit, output) = RunVerify(dir);
            Assert.Equal(expectedExit, exit);
            Assert.Equal(severity == "none" ? 0 : 1, output.Split("TRULIC3023", StringSplitOptions.None).Length - 1);
        });
    }

    // A passing verify row: Double(3) == 6.
    private const string PassingModule = """
        module Test.Verify.Pass

        pure Double(n: Integer): Integer
          verify "concrete case" {
            (3) == 6
          }
        {
          return n * 2
        }
        """;

    // Structurally the same happy-path verify, but the asserted value is wrong,
    // so the row executes and fails (a Failed result, not a compile error).
    private const string FailingModule = """
        module Test.Verify.Fail

        pure Double(n: Integer): Integer
          verify "wrong expectation" {
            (3) == 7
          }
        {
          return n * 2
        }
        """;

    // Z3 refuses the `List` equality the `where` clause reads, and the sampler
    // cannot draw the raw `String` the claim also quantifies, so neither tier answers
    // and the claim stays Refused (TRULIC3008, #922). The verify row still
    // passes, so the module yields one Verified and one Refused.
    private const string RefusedModule = """
        module Test.Verify.Refused

        pure Half(n: Decimal, note: String): Rational
          verify "concrete case" {
            (11.23, "a") == 5.62
          }
          verify "refused: neither tier answers" forall (n, note, scope: SampleScope) where scope.Values == scope.Values {
            (n, note) == n / 2.0 rounded HalfUp to 2
          }
        {
          return n / 2.0 rounded HalfUp to 2
        }
        shape SampleScope { Values: List<Integer> }
        """;

    // Z3 cannot represent a `List` result, so the claim lands Unverified (and
    // reports TRULIC3007). Only a refusal is sampled, so it stays Unverified.
    // The verify row passes, so the module yields one Verified result plus one
    // Unverified and no Failed.
    private const string UnverifiedModule = """
        module Test.Verify.Unverified

        pure Wrap(n: Integer): List<Integer>
          verify "wraps" {
            (5) == [5]
          }
          verify "a list is not SMT-encodable" forall (n) {
            (n) == [n]
          }
        {
          return [n]
        }
        """;

    // The body names a symbol that does not exist, so semantic analysis reports
    // an error and the run aborts before any verification executes.
    private const string BrokenModule = """
        module Test.Verify.Broken

        pure Double(n: Integer): Integer
          verify "concrete case" {
            (3) == 6
          }
        {
          return n * missing
        }
        """;

    // Declarations with nothing to verify: an entity carries no verify row
    // and TRULIC3001 has no function to demand one of, so the tree compiles,
    // passes the zero-input gate and evaluates zero rows.
    private const string DataOnlyModule = """
        module Test.Verify.DataOnly

        entity Customer(Email) {
          Email: String
          Name: String
        }
        """;

    private const string VacuousProofModule = """
        module Test.Verify.Vacuous

        pure Identity(n: Integer): Integer
          verify "identity" { (1) == 1 }
          verify "contradictory domain" forall (n) where n > 0 && n < 0 {
            (n) == n
          }
        {
          return n
        }
        """;

    private static string WorkspaceWith(string? moduleSource)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-verify-" + Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(dir);
        if (moduleSource is not null)
            File.WriteAllText(Path.Combine(dir, "Module.trulic"), moduleSource);
        return dir;
    }

    // The prefix `ResultOutput.RenderResult` writes every continuation
    // line with. A row is one line iff the line after it does not start here.
    private const string DetailIndent = "       ";

    private static (int ExitCode, string Output) RunVerify(string dir, params string[] extra) =>
        CliCommandHarness.RunIn<CompileCommand>(dir, "compile", extra);

    private static void WriteFailOn(string dir, string failOn, string extra = "") =>
        File.WriteAllText(
            Path.Combine(dir, "trulic.json"),
            $$"""{ "verify": { "failOn": {{failOn}} }{{extra}} }""");

    private static string NoWhitespace(string text) =>
        string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    private static void InTempWorkspace(string? source, Action<string> body)
    {
        var dir = WorkspaceWith(source);
        try { body(dir); }
        finally
        {
            // Best-effort cleanup: a transient file lock in CI must not fail the
            // run or mask a real assertion failure thrown from the body.
            if (Directory.Exists(dir))
            {
                try { Directory.Delete(dir, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    [Fact]
    public void Verified_ExitsZero()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            var (exit, output) = RunVerify(dir);
            Assert.Equal(0, exit);
            Assert.Contains("Build passed.", output, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("info", 0, "INF TRULIC6006")]
    [InlineData("none", 0, null)]
    [InlineData("error", 1, "ERR TRULIC6006")]
    public void RowLabelAdvisory_RespectsConfiguredSeverity(
        string severity, int expectedExit, string? rendered)
    {
        InTempWorkspace("""
            module Test.RowLabels

            pure Margin(revenue: Decimal, cost: Decimal): Rational
              verify "row" { (1000.0, 600.0) == 400.0 }
            {
              return revenue - cost
            }
            """, dir =>
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"),
                $$"""{ "diagnostics": { "TRULIC6006": "{{severity}}" } }""");

            var (exit, output) = RunVerify(dir);

            Assert.Equal(expectedExit, exit);
            if (rendered is null)
                Assert.DoesNotContain("TRULIC6006", output, StringComparison.Ordinal);
            else
                Assert.Contains(rendered, output, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// The #745 collection suggestions go through the same severity policy
    /// as every band-6 code: <c>info</c> with no entry, silent at
    /// <c>none</c>, and at <c>error</c> a failed build. The other code's
    /// default is unchanged by the entry. The assertion is the whole
    /// diagnostic list, so a second report of either code, at any severity,
    /// fails it.
    /// </summary>
    [Theory]
    [InlineData("TRULIC6007", null, 0, "INF TRULIC6007|INF TRULIC6008", "Build passed")]
    [InlineData("TRULIC6007", "info", 0, "INF TRULIC6007|INF TRULIC6008", "Build passed")]
    [InlineData("TRULIC6007", "none", 0, "INF TRULIC6008", "Build passed")]
    [InlineData("TRULIC6007", "error", 1, "ERR TRULIC6007|INF TRULIC6008", "Build failed")]
    [InlineData("TRULIC6008", null, 0, "INF TRULIC6007|INF TRULIC6008", "Build passed")]
    [InlineData("TRULIC6008", "info", 0, "INF TRULIC6007|INF TRULIC6008", "Build passed")]
    [InlineData("TRULIC6008", "none", 0, "INF TRULIC6007", "Build passed")]
    [InlineData("TRULIC6008", "error", 1, "INF TRULIC6007|ERR TRULIC6008", "Build failed")]
    public void CollectionSpellingSuggestions_RespectConfiguredSeverity(
        string code, string? severity, int expectedExit, string expected, string verdict)
    {
        InTempWorkspace("""
            module Test.Spelling

            pure FirstPlusCount(xs: List<Integer>): Integer
                verify "row" {
                    ([0, 1, -1, 2]) == 3
                }
            {
                return xs.filter(x => x > 0)[0] + xs.filter(x => x > 0).Length
            }
            """.ReplaceLineEndings("\n") + "\n", dir =>
        {
            if (severity is not null)
                File.WriteAllText(Path.Combine(dir, "trulic.json"),
                    $$"""{ "diagnostics": { "{{code}}": "{{severity}}" } }""");

            var (exit, output) = RunVerify(dir);
            var (diagnostics, rendered) = CliCommandHarness.AllDiagnosticsAndVerdict(output);

            Assert.Equal(expectedExit, exit);
            Assert.Equal(expected, string.Join("|", diagnostics.Select(d => $"{d.Severity} {d.Code}")));
            Assert.StartsWith(verdict, rendered, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// Two verify blocks on one type alias with one label once ran as two rows
    /// under one entry name, `type_Small_bounds`, and both printed PASS. The
    /// label scope is the declaration (TRULIC2156, #922), so the run now stops
    /// at analysis and names both blocks.
    /// </summary>
    [Fact]
    public void DuplicateAliasVerifyLabels_StopAtAnalysis()
    {
        InTempWorkspace("""
            module Repro.AliasDup

            error SmallError {
              TooBig
            }

            type Small: Integer
              check "small" value < 10 rejects SmallError.TooBig
                because "small values only"
              verify "bounds" {
                (3) == 3
              }
              verify "bounds" {
                (30) rejects SmallError.TooBig
              }
            """, dir =>
        {
            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            // The harness console is 200 columns wide, so each line wraps.
            static string Duplicate(int line) =>
                $"  ERR TRULIC2156 Module.trulic({line},3): verify label 'bounds' is declared more than once "
                + "on type alias `Small`; the verify labels of one declaration, with or without `forall`, "
                + "must be unique because \neach names one verification entry — rename one";
            Assert.Equal(
                string.Join("\n", Duplicate(10), Duplicate(13),
                    $"Docs: 1 file(s) written to {Path.Combine(dir, "docs", "generated")}.",
                    "Build aborted due to compilation errors.", ""),
                output);
        });
    }

    /// <summary>
    /// A union with type cases named after a member of the struct it emits
    /// as (<c>Value</c>) passed analysis and failed in the generated C#
    /// (CS0542). The run now stops at analysis with TRULIC2169 at the union
    /// (#1241), before any C# is built.
    /// </summary>
    [Fact]
    public void ATypeUnionNamedAfterAStructMember_StopsAtAnalysis()
    {
        InTempWorkspace("""
            module Repro.UnionName

            shape Card {
              Number: Integer
            }

            union Value(Card) {
              Cash(Amount: Integer)
            }
            """, dir =>
        {
            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            Assert.Contains("ERR TRULIC2169 Module.trulic(7,", output, StringComparison.Ordinal);
            Assert.DoesNotContain("CS0542", output, StringComparison.Ordinal);
            Assert.Contains("Build aborted due to compilation errors.", output, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// A shape, an enum, an alias and a field named after a member of the C#
    /// type they emit as, or after their own type, passed analysis and failed
    /// in the generated C# (CS0542, CS0119, CS8866). The
    /// run now stops at analysis with TRULIC2169 at the declaration (#1241).
    /// So did a union named after a member its <c>transitions</c> block
    /// generates (#744): the nested <c>Command</c> union, and a status
    /// column's <c>Name</c>.
    /// </summary>
    [Theory]
    [InlineData("shape Equals {\n  K: Integer\n}", "CS0542")]
    [InlineData("enum GetType {\n  Alpha\n  Beta\n}", "CS0119")]
    [InlineData("type Value: Integer", "CS0542")]
    [InlineData("union Mark {\n  Spot(Spot: String)\n  Nothing\n}", "CS8866")]
    [InlineData("union Command {\n  Open(K: Integer)\n  Nothing\n\n  transitions {\n    Finish: Open => Nothing\n  }\n}", "CS0542")]
    [InlineData("union Name {\n  Open\n  Done\n\n  transitions {\n    Finish: Open => Done\n  }\n}", "CS0542")]
    public void ADeclarationNamedAfterAHostMember_StopsAtAnalysis(string declaration, string csharpError)
    {
        InTempWorkspace("module Repro.HostName\n\n" + declaration + "\n", dir =>
        {
            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            Assert.Contains("ERR TRULIC2169 Module.trulic(", output, StringComparison.Ordinal);
            Assert.DoesNotContain(csharpError, output, StringComparison.Ordinal);
            Assert.Contains("Build aborted due to compilation errors.", output, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// A union named after a member of <c>object</c> builds: the generated
    /// code names the union from <c>global::</c> wherever that member could
    /// hide it, so TRULIC2169 no longer refuses it (D66).
    /// </summary>
    [Fact]
    public void AUnionNamedAfterAMemberOfObject_Builds()
    {
        InTempWorkspace("module Repro.HostName\n\nunion GetType {\n  Other(K: Integer)\n  Nothing\n}\n", dir =>
        {
            var (exit, output) = RunVerify(dir);

            Assert.True(exit == 0, output);
            Assert.DoesNotContain("TRULIC2169", output, StringComparison.Ordinal);
            Assert.DoesNotContain("CS0119", output, StringComparison.Ordinal);
        });
    }

    private const string VacuousMessage =
        "Forall claim 'contradictory domain' on `Test.Verify.Vacuous.Identity`: no input reaches assertion 1. "
        + "Check the assertion's arguments, the `where` clause and the function's checks";

    [Fact]
    public void VacuousForallClaim_FailsTheBuild_WithTrulic3025()
    {
        InTempWorkspace(VacuousProofModule, dir =>
        {
            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            Assert.Contains($"ERR TRULIC3025 Module.trulic(5,3): {VacuousMessage}", Unwrapped(output), StringComparison.Ordinal);
            Assert.Contains(
                "  UNV  Module.trulic(5,3) forall_Identity_contradictory_domain",
                Unwrapped(output), StringComparison.Ordinal);
            Assert.Contains("Cross-check: the run confirmed 0 of 1 Z3 answer(s), found 1 claim(s) with an empty assertion domain.", Unwrapped(output), StringComparison.Ordinal);
            Assert.DoesNotContain("TRULIC3018", output, StringComparison.Ordinal);
            Assert.Contains("Build failed.", output, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// A passing claim the run could not check prints without <c>-v</c>, with
    /// the reason, and the summary counts it (#1049): an unchecked proof must
    /// not read as a checked one.
    /// </summary>
    [Fact]
    public void AProofTheRunCannotCheck_PrintsNotCrossChecked_AndTheSummaryCountsIt()
    {
        InTempWorkspace("""
            module Test.Verify.Text

            pure Same(s: String): String
              verify "base" { ("a") == "a" }
              verify "identity" forall (s) { (s) == s }
            {
              return s
            }
            """, dir =>
        {
            var (exit, output) = RunVerify(dir);

            Assert.Equal(0, exit);
            Assert.Contains(
                "  PASS Module.trulic(5,3) forall_Same_identity"
                + "       not cross-checked: the interpreter cannot judge Z3's input: "
                + "binding `s` is `String`; raw String is not in the day-one generator set (#279)",
                Unwrapped(output), StringComparison.Ordinal);
            Assert.Contains(
                "Cross-check: the run confirmed 0 of 1 Z3 answer(s), and could not run 1 (named above).",
                Unwrapped(output), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("warning")]
    [InlineData("info")]
    [InlineData("none")]
    public void EmptyDomain_CannotBeLowered(string severity)
    {
        InTempWorkspace(VacuousProofModule, dir =>
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"),
                $$"""{ "diagnostics": { "TRULIC3025": "{{severity}}" }, "verify": { "failOn": [] } }""");
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            Assert.Contains($"ERR TRULIC3025 Module.trulic(5,3): {VacuousMessage}", Unwrapped(output), StringComparison.Ordinal);
            Assert.Contains("Diagnostic 'TRULIC3025' cannot be overridden", Unwrapped(output), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("warning")]
    [InlineData("info")]
    [InlineData("none")]
    public void ConfirmedFilterDefect_CannotBeLowered(string severity)
    {
        const string source = """
            module Audit.Amount
            pure Credit(n: Integer): Integer
              verify "below" { (-12) == -12 }
              verify "all" forall (n) where n * n >= 0 {
                (n) != 4000000000
              }
            { return n }
            """;
        InTempWorkspace(source, dir =>
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"),
                $$"""{ "diagnostics": { "TRULIC3026": "{{severity}}" }, "verify": { "failOn": [] } }""");
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var (exit, output) = RunVerify(dir);
                Assert.Equal(1, exit);
                Assert.Contains("Diagnostic 'TRULIC3026' cannot be overridden", Unwrapped(output), StringComparison.Ordinal);
                Assert.Contains($"ERR TRULIC3026 Module.trulic({4 + attempt},33): Forall claim 'all' on `Audit.Amount.Credit`: arithmetic overflow is reachable in the `where` clause",
                    Unwrapped(output), StringComparison.Ordinal);
                File.WriteAllText(Path.Combine(dir, "Module.trulic"), "\n" + source);
            }
        });
    }

    [Theory]
    [InlineData("warning")]
    [InlineData("info")]
    [InlineData("none")]
    public void DecisionGapCannotBeLowered(string severity)
    {
        InTempWorkspace("""
            module Audit.Bands
            pure Fee(kg: Integer): Integer
              verify "rates" { (19) == 5
                (21) == 12 }
            {
              return match kg { < 20 => 5, > 20 => 12 }
            }
            """, dir =>
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"),
                $$"""{ "diagnostics": { "TRULIC2030": "none", "TRULIC3027": "{{severity}}" }, "verify": { "failOn": [] } }""");
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            Assert.Contains("Diagnostic 'TRULIC3027' cannot be overridden", Unwrapped(output), StringComparison.Ordinal);
            Assert.Contains("ERR TRULIC3027 Module.trulic(6,10)", Unwrapped(output), StringComparison.Ordinal);
            Assert.Contains("kg = 20", Unwrapped(output), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Failed_ExitsOne()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            Assert.Contains("Build failed.", output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Refused_DefaultFailOn_ExitsZero()
    {
        InTempWorkspace(RefusedModule, dir =>
        {
            // Refused is warning-level by default: the build passes but the
            // summary flags the refused count rather than claiming a clean pass.
            var (exit, output) = RunVerify(dir);
            Assert.Equal(0, exit);
            Assert.Contains("refused", output, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Refused_FailOnRefused_ExitsOne()
    {
        InTempWorkspace(RefusedModule, dir =>
        {
            WriteFailOn(dir, """["failed", "unverified", "refused"]""");
            var (exit, _) = RunVerify(dir);
            Assert.Equal(1, exit);
        });
    }

    [Fact]
    public void Unverified_DefaultFailOn_ExitsOne()
    {
        InTempWorkspace(UnverifiedModule, dir =>
        {
            // An undischargeable claim surfaces Unverified and reports TRULIC3007
            // (error severity by default), so the build fails by default.
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            Assert.Contains("TRULIC3007", output);
        });
    }

    [Fact]
    public void Unverified_OutsideFailOn_ExitsZero()
    {
        InTempWorkspace(UnverifiedModule, dir =>
        {
            // Demote the undischarged-claim diagnostic to a warning so it no
            // longer gates the build, then drop unverified from the failing set.
            // The Unverified *result* remains but no longer trips the exit code.
            WriteFailOn(dir, """["failed"]""", """, "diagnostics": { "TRULIC3007": "warning" }""");
            var (exit, output) = RunVerify(dir);
            Assert.Equal(0, exit);
            // Non-vacuous: the fixture must still produce exactly one Unverified
            // result and no Failed/Refused, or exit 0 wouldn't exercise the
            // "Unverified outside verify.failOn" path.
            Assert.Equal(1, Occurrences(output, "UNV "));
            Assert.DoesNotContain("FAIL", output, StringComparison.Ordinal);
            Assert.DoesNotContain("REF ", output, StringComparison.Ordinal);
            Assert.Contains(
                "Build passed (1 unverified excluded by verify.failOn — see the rows above).",
                output,
                StringComparison.Ordinal);
        });
    }

    // Counts non-overlapping occurrences of a state label in captured output so
    // a result-count assertion can't be satisfied by an absent or extra row.
    private static int Occurrences(string haystack, string needle)
    {
        var count = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    [Fact]
    public void Coverage_WritesCoberturaReport()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            // The command boundary owns the path and the sources root; the
            // engine's shape is pinned in TrulicCoverageTests.
            var coveragePath = Path.Combine(dir, "trulic-coverage.xml");
            var (exit, output) = RunVerify(dir, "--report", $"cobertura={coveragePath}");

            Assert.Equal(0, exit);
            Assert.Contains("Coverage report written", output);
            var expected = """
                <?xml version="1.0" encoding="utf-8"?>
                <coverage line-rate="1" branch-rate="1" lines-covered="1" lines-valid="1" branches-covered="0" branches-valid="0" complexity="1" version="trulic" timestamp="0">
                  <sources>
                    <source>SOURCES_ROOT</source>
                  </sources>
                  <packages>
                    <package name="Test.Verify.Pass" line-rate="1" branch-rate="1" complexity="1">
                      <classes>
                        <class name="Test.Verify.Pass.Double" filename="Module.trulic" line-rate="1" branch-rate="1" complexity="1">
                          <methods />
                          <lines>
                            <line number="8" hits="1" branch="false" />
                          </lines>
                        </class>
                      </classes>
                    </package>
                  </packages>
                </coverage>
                """.Replace("SOURCES_ROOT", new System.Xml.Linq.XText(dir).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n");
            Assert.Equal(expected, File.ReadAllText(coveragePath).ReplaceLineEndings("\n"));
        });
    }

    private const string ProvenElseModule = """
        module Test.Verify.Abs

        pure Abs(n: Integer): Integer
          verify "negative input flips sign" {
            (-5) == 5
          }
          verify "non-negative input passes through" forall (n: Integer) where n >= 0 {
            (n) == n
          }
        {
          if (n < 0) {
            return 0 - n
          } else {
            return n
          }
        }
        """;

    [Fact]
    public void Coverage_CountsAProofInHits_AndMarksTheProofOnlyLine()
    {
        InTempWorkspace(ProvenElseModule, dir =>
        {
            // The else line is reached by the proof alone (#1276): it counts
            // in hits, so a tool reading hits sees no red, and it says why.
            var coveragePath = Path.Combine(dir, "trulic-coverage.xml");
            var (exit, _) = RunVerify(dir, "--report", $"cobertura={coveragePath}");

            Assert.Equal(0, exit);
            var expected = """
                <?xml version="1.0" encoding="utf-8"?>
                <coverage line-rate="1" branch-rate="1" lines-covered="3" lines-valid="3" branches-covered="2" branches-valid="2" complexity="2" version="trulic" timestamp="0">
                  <sources>
                    <source>SOURCES_ROOT</source>
                  </sources>
                  <packages>
                    <package name="Test.Verify.Abs" line-rate="1" branch-rate="1" complexity="2">
                      <classes>
                        <class name="Test.Verify.Abs.Abs" filename="Module.trulic" line-rate="1" branch-rate="1" complexity="2">
                          <methods />
                          <lines>
                            <line number="11" hits="2" branch="true" condition-coverage="100% (2/2)" />
                            <line number="12" hits="1" branch="false" />
                            <line number="14" hits="1" branch="false" proven="true" />
                          </lines>
                        </class>
                      </classes>
                    </package>
                  </packages>
                </coverage>
                """.Replace("SOURCES_ROOT", new System.Xml.Linq.XText(dir).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n");
            Assert.Equal(expected, File.ReadAllText(coveragePath).ReplaceLineEndings("\n"));
        });
    }

    private const string DeadElseModule = """
        module Test.Verify.Dead

        pure Sign(n: Integer): Integer
          verify "signs" {
            (-3) == -1
            (0) == 1
          }
        {
          if (n < 0) {
            return -1
          } else {
            if (n >= 0) {
              return 1
            } else {
              return 0
            }
          }
        }
        """;

    private const string DeadElseMessage =
        "Sign: else branch (line 14) is unreachable: the conditions on lines 9 and 12 leave no input for it. Remove it.";

    [Fact]
    public void DeadOutcome_FailsTheBuild_ByDefault()
    {
        InTempWorkspace(DeadElseModule, dir =>
        {
            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            Assert.Contains($"ERR TRULIC3022 Module.trulic(14,12): {DeadElseMessage}", Unwrapped(output), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void DeadOutcome_LoweredToAWarning_PassesTheBuild_AndLeavesTheDeadLineOutOfTheReport()
    {
        InTempWorkspace(DeadElseModule, dir =>
        {
            WriteFailOn(dir, """["failed"]""", """, "diagnostics": { "TRULIC3022": "warning" }""");
            var coveragePath = Path.Combine(dir, "trulic-coverage.xml");
            var (exit, output) = RunVerify(dir, "--report", $"cobertura={coveragePath}");

            Assert.Equal(0, exit);
            Assert.Contains($"WRN TRULIC3022 Module.trulic(14,12): {DeadElseMessage}", Unwrapped(output), StringComparison.Ordinal);
            var expected = """
                <?xml version="1.0" encoding="utf-8"?>
                <coverage line-rate="1" branch-rate="1" lines-covered="4" lines-valid="4" branches-covered="3" branches-valid="3" complexity="3" version="trulic" timestamp="0">
                  <sources>
                    <source>SOURCES_ROOT</source>
                  </sources>
                  <packages>
                    <package name="Test.Verify.Dead" line-rate="1" branch-rate="1" complexity="3">
                      <classes>
                        <class name="Test.Verify.Dead.Sign" filename="Module.trulic" line-rate="1" branch-rate="1" complexity="3">
                          <methods />
                          <lines>
                            <line number="9" hits="2" branch="true" condition-coverage="100% (2/2)" />
                            <line number="10" hits="1" branch="false" />
                            <line number="12" hits="1" branch="true" condition-coverage="100% (1/1)" />
                            <line number="13" hits="1" branch="false" />
                          </lines>
                        </class>
                      </classes>
                    </package>
                  </packages>
                </coverage>
                """.Replace("SOURCES_ROOT", new System.Xml.Linq.XText(dir).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n");
            Assert.Equal(expected, File.ReadAllText(coveragePath).ReplaceLineEndings("\n"));
        });
    }

    // A function verified only by a claim (TRULIC3001: no happy-path row)
    // beside one whose row is wrong. Line numbers are load-bearing.
    private const string ClaimOnlyAndWrongRowModule = """
        module Test.Verify.Lowered

        pure Identity(n: Integer): Integer
          verify "non-negative input passes through" forall (n: Integer) where n >= 0 {
            (n) == n
          }
        {
          return n
        }

        pure Twice(n: Integer): Integer
          verify "doubles" {
            (2) == 5
          }
        {
          return n * 2
        }
        """;

    [Fact]
    public void LoweredError_DoesNotStopEvaluation_SoAWrongRowElsewhereFailsTheBuild()
    {
        // A trulic.json that lowers an error lowered it only in the printout:
        // the runner's error gate read the raw severity, so nothing was
        // evaluated and the build passed over the wrong row ("0 rows
        // evaluated"). The gate reads the configured severity now.
        InTempWorkspace(ClaimOnlyAndWrongRowModule, dir =>
        {
            WriteFailOn(dir, """["failed"]""", """, "diagnostics": { "TRULIC3001": "warning" }""");
            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            Assert.Equal(
                "  WRN TRULIC3001 Module.trulic(3,1): Function 'Identity' has no happy-path verification\n"
                + "  WRN TRULIC9001 Module.trulic(1,1): File is not formatted. Run `trulic compile fix`.\n"
                + "  FAIL Module.trulic(13,5) Twice_doubles\n"
                + "       expected 5\n"
                + "       actual   4\n"
                + "       values:\n"
                + "         n = 2\n"
                + "State|Count\n"
                + "Verified|1\n"
                + "Failed|1\n"
                + "Total|2\n"
                + "Time|*\n"
                + "Cross-check: the run confirmed 1 of 1 Z3 answer(s).\n"
                + SkippedDeclarationSummary
                + $"Docs: 2 file(s) written to {Path.Combine("DIR", "docs", "generated")}.\n"
                + "Build failed.\n",
                WithTableCells(output).Replace(dir, "DIR", StringComparison.Ordinal));
        });
    }

    /// <summary>
    /// The output with its run table reduced to cells: the border lines go,
    /// each row becomes its cells joined by `|`, and a time cell becomes `*`.
    /// What remains is the whole output, free of timing.
    /// </summary>
    private static string WithTableCells(string output) => string.Join("\n", output
        .ReplaceLineEndings("\n")
        .Split('\n')
        .Where(line => !line.TrimStart().StartsWith('╭') && !line.TrimStart().StartsWith('├') && !line.TrimStart().StartsWith('╰'))
        .Select(line => line.TrimStart().StartsWith('│')
            ? string.Join("|", line.Split('│', StringSplitOptions.RemoveEmptyEntries)
                .Select(cell => cell.Trim())
                .Where(cell => cell.Length > 0)
                .Select(cell => System.Text.RegularExpressions.Regex.IsMatch(cell, @"^\d+ms$") ? "*" : cell))
            : line));

    // A program whose extern has no implementation file: nothing of it can
    // be built, so nothing of it can run.
    private const string MissingImplExtern = """
        extern module Test.Ext impl "D.impl.cs"

        public extern Run(data: Bytes): Bytes
          because "x"
        """;

    private const string WrongRowModule = """
        module Test.App

        pure Twice(n: Integer): Integer
          verify "doubles" {
            (2) == 5
          }
        {
          return n * 2
        }
        """;

    // A row that names a requirement of a tracker trulic.json does not
    // configure: TRULIC4007 from the docs emitter, a warning.
    private const string UnknownTrackerModule = """
        module Test.App

        pure Twice(n: Integer): Integer
          verify "doubles" fulfills("ABC-1") {
            (3) == 6
          }
        {
          return n * 2
        }

        """;

    private static string UnknownTrackerLines(string severity) =>
        $"  {severity} TRULIC4007 Module.trulic(3,1): Fulfills reference 'ABC-1' uses prefix 'ABC' but no tracker is configured for it. "
        + "Add a 'ABC' entry to the 'trackers' map in trulic.json to enable linking.\n"
        + $"  {severity} TRULIC4007 Module.trulic(4,3): Fulfills reference 'ABC-1' uses prefix 'ABC' but no tracker is configured for it. "
        + "Add a 'ABC' entry to the 'trackers' map in trulic.json to enable linking.\n";

    private static string UnknownTrackerOutput(string docsLines, string verdict) =>
        "  WRN TRULIC9001 Module.trulic(1,1): File is not formatted. Run `trulic compile fix`.\n"
        + "State|Count\n"
        + "Verified|1\n"
        + "Total|1\n"
        + "Time|*\n"
        + "Mutation: measuring 1 variant(s) in 1 declaration(s).\n"
        + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (use --update-baseline to record a baseline), 0 survivor(s).\n"
        + docsLines
        + $"Docs: 3 file(s) written to {Path.Combine("DIR", "docs", "generated")}.\n"
        + verdict;

    [Fact]
    public void ADocsDiagnosticTrulicJsonRaises_IsAnErrorThatFailsTheBuild()
    {
        // Pass-8 N15: the docs emitter's diagnostics were printed and counted
        // at their raw severity, so trulic.json could neither raise nor
        // silence them.
        InTempWorkspace(UnknownTrackerModule, dir =>
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"), """{ "diagnostics": { "TRULIC4007": "error" } }""");
            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            Assert.Equal(
                UnknownTrackerOutput(UnknownTrackerLines("ERR"), "Build failed.\n"),
                WithTableCells(output).Replace(dir, "DIR", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void ADocsDiagnosticTrulicJsonSilences_IsNotPrinted()
    {
        InTempWorkspace(UnknownTrackerModule, dir =>
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"), """{ "diagnostics": { "TRULIC4007": "none" } }""");
            var (exit, output) = RunVerify(dir);

            Assert.Equal(0, exit);
            Assert.Equal(
                UnknownTrackerOutput("", "Build passed.\n"),
                WithTableCells(output).Replace(dir, "DIR", StringComparison.Ordinal));
        });
    }

    [Theory]
    [InlineData("TRULIC0001")]
    [InlineData("TRULIC3004")]
    [InlineData("TRULIC3012")]
    public void ACodeThatMeansNothingCanRun_CannotBeLowered(string code)
    {
        // Lowering a code that means the program could not be built or run
        // made the build pass with nothing run (pass-8 B12). The policy
        // refuses such an override, so the build fails on the config.
        InTempWorkspace(WrongRowModule, dir =>
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"), $$"""{ "diagnostics": { "{{code}}": "warning" } }""");
            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            Assert.Equal(
                $"  WRN TRULIC4006: Diagnostic '{code}' cannot be overridden (syntax, semantic, and soundness-floor diagnostics are locked). This override is ignored.\n"
                + "  WRN TRULIC9001 Module.trulic(1,1): File is not formatted. Run `trulic compile fix`.\n"
                + "  FAIL Module.trulic(5,5) Twice_doubles\n"
                + "       expected 5\n"
                + "       actual   4\n"
                + "       values:\n"
                + "         n = 2\n"
                + "State|Count\n"
                + "Verified|0\n"
                + "Failed|1\n"
                + "Total|1\n"
                + "Time|*\n"
                + SkippedDeclarationSummary
                + $"Docs: 2 file(s) written to {Path.Combine("DIR", "docs", "generated")}.\n"
                + "Build failed.\n",
                WithTableCells(output).Replace(dir, "DIR", StringComparison.Ordinal));
        });
    }

    private const string SkippedDeclarationSummary =
        "Mutation: 0 variant(s) from 0 changed declaration(s) with variants, "
        + "0 survivor(s); 1 declaration(s) skipped because their rows failed.\n";

    [Fact]
    public void AMissingExternImpl_WithTRULIC3012Lowered_FailsTheBuild()
    {
        // Pass-8 probe p1: the extern's implementation is missing, the code
        // that says so is lowered, and a wrong row sits beside it. The build
        // passed with "0 rows evaluated"; it fails now.
        InTempWorkspace(WrongRowModule, dir =>
        {
            File.WriteAllText(Path.Combine(dir, "D.trulic"), MissingImplExtern);
            File.WriteAllText(Path.Combine(dir, "trulic.json"), """{ "diagnostics": { "TRULIC3012": "warning", "TRULIC3014": "none" } }""");
            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            // The console wraps long lines at column 200 (turning a space into
            // a newline), so collapse whitespace before comparing the whole output.
            Assert.Equal(
                "WRN TRULIC4006: Diagnostic 'TRULIC3012' cannot be overridden (syntax, semantic, and soundness-floor diagnostics are locked). This override is ignored. "
                + "ERR TRULIC3012 D.trulic(1,1): extern module 'Test.Ext' binds implementation 'D.impl.cs', but no such file was found (looked in 'DIR'). "
                + "The 'impl' path is resolved relative to the declaring .trulic file. "
                + $"Docs: 2 file(s) written to {Path.Combine("DIR", "docs", "generated")}. "
                + "Build aborted due to compilation errors.",
                Regex.Replace(output.Replace(dir, "DIR", StringComparison.Ordinal), @"\s+", " ").Trim());
        });
    }

    [Fact]
    public void ErrorNotLowered_StillStopsEvaluation()
    {
        // The twin: the same tree with TRULIC3001 at its default severity
        // stops before anything runs, as it always has. The whole output.
        InTempWorkspace(ClaimOnlyAndWrongRowModule, dir =>
        {
            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            Assert.Equal(
                "  ERR TRULIC3001 Module.trulic(3,1): Function 'Identity' has no happy-path verification\n"
                + $"Docs: 1 file(s) written to {Path.Combine(dir, "docs", "generated")}.\n"
                + "Build aborted due to compilation errors.\n",
                output.ReplaceLineEndings("\n"));
        });
    }

    // Codex 4430721018, end to end: only Abs, verified only by its claim.
    private const string ClaimOnlyModule = """
        module Test.Verify.ClaimOnly

        pure Abs(n: Integer): Integer
          verify "non-negative input passes through" forall (n: Integer) where n >= 0 {
            (n) == n
          }
        {
          if (n < 0) {
            return 0 - n
          } else {
            return n
          }
        }
        """;

    [Fact]
    public void ClaimOnlyFunction_WithTRULIC3001Lowered_ItsProvenClaimCreditsOnlyTheElseSide()
    {
        // The claim's domain (n >= 0) takes the else side, so the report
        // credits that side and its line by proof; the then side and its line
        // are uncovered, and both outcomes count in branches-valid. The then
        // side is owed (TRULIC3005), lowered here so the build passes.
        InTempWorkspace(ClaimOnlyModule, dir =>
        {
            WriteFailOn(dir, """["failed"]""", """, "diagnostics": { "TRULIC3001": "warning", "TRULIC3005": "warning" }""");
            var coveragePath = Path.Combine(dir, "trulic-coverage.xml");
            var (exit, output) = RunVerify(dir, "--report", $"cobertura={coveragePath}");

            Assert.Equal(0, exit);
            var expected = """
                <?xml version="1.0" encoding="utf-8"?>
                <coverage line-rate="0.6667" branch-rate="0.5" lines-covered="2" lines-valid="3" branches-covered="1" branches-valid="2" complexity="2" version="trulic" timestamp="0">
                  <sources>
                    <source>SOURCES_ROOT</source>
                  </sources>
                  <packages>
                    <package name="Test.Verify.ClaimOnly" line-rate="0.6667" branch-rate="0.5" complexity="2">
                      <classes>
                        <class name="Test.Verify.ClaimOnly.Abs" filename="Module.trulic" line-rate="0.6667" branch-rate="0.5" complexity="2">
                          <methods />
                          <lines>
                            <line number="8" hits="1" branch="true" condition-coverage="50% (1/2)" proven="true" />
                            <line number="9" hits="0" branch="false" />
                            <line number="11" hits="1" branch="false" proven="true" />
                          </lines>
                        </class>
                      </classes>
                    </package>
                  </packages>
                </coverage>
                """.Replace("SOURCES_ROOT", new System.Xml.Linq.XText(dir).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n");
            Assert.Equal(expected, File.ReadAllText(coveragePath).ReplaceLineEndings("\n"));
        });
    }

    // The 200-column test console wraps long lines; joined, they are whole.
    private static string Unwrapped(string output) =>
        output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);

    [Fact]
    public void EmptyRoot_ExitsOne_WithTrulic4014()
    {
        InTempWorkspace(source: null, dir =>
        {
            // A gate that passes on zero input files reports a green build for a
            // renamed or emptied domain directory, so a root with no source is
            // a config error.
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            // The 200-column test console wraps the line; joined, it is whole.
            Assert.Contains(
                $"ERR TRULIC4014: The root '{dir}' holds no .trulic file. Add a module under it, "
                + $"or check the exclude globs in '{Path.Combine(dir, "trulic.json")}'.",
                output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal),
                StringComparison.Ordinal);
            Assert.Contains("Error: no .trulic file under the root; aborting the build.", output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailOnRefused_KeepsTheFailedRowFailing()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            // Adding `refused` asks for a stricter gate, so the failing row
            // must still fail the build.
            WriteFailOn(dir, """["failed", "unverified", "refused"]""");
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            Assert.Contains("Build failed.", output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EmptyFailOn_IsTheEmptySet_AndTheVerdictNamesTheFailedRow()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            WriteFailOn(dir, "[]");
            var (exit, output) = RunVerify(dir);
            Assert.Equal(0, exit);
            Assert.Equal(1, Occurrences(output, "FAIL"));
            // A green line over a red row is the defect this command exists to
            // remove, so the verdict names every state it left out.
            Assert.Contains(
                "Build passed (1 failed excluded by verify.failOn — see the rows above).",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailingVerdict_AlsoNamesTheExcludedStates()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            // A run can hold a selected failure and an excluded state at once.
            // The failing verdict must name the excluded one too, or the rule
            // holds on the green path only.
            File.WriteAllText(Path.Combine(dir, "Unverified.trulic"), UnverifiedModule);
            WriteFailOn(dir, """["failed"]""", """, "diagnostics": { "TRULIC3007": "warning" }""");

            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            Assert.Equal(1, Occurrences(output, "FAIL"));
            Assert.Equal(1, Occurrences(output, "UNV "));
            Assert.Contains(
                "Build failed (1 unverified excluded by verify.failOn — see the rows above).",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void RefusedOutsideTheDefaultSet_IsNamedByTheVerdict()
    {
        InTempWorkspace(RefusedModule, dir =>
        {
            // The default set drops `refused`, so the same rule holds with no
            // verify.failOn in trulic.json.
            var (exit, output) = RunVerify(dir);
            Assert.Equal(0, exit);
            Assert.Contains(
                "Build passed (1 refused excluded by the default failing set — see the rows above).",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailOnRefusedOnly_ReplacesTheDefaultSet()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            // The set replaces the default, so "refused but not failed" stays
            // expressible, and the verdict still names the failed row it dropped.
            WriteFailOn(dir, """["refused"]""");
            var (exit, output) = RunVerify(dir);
            Assert.Equal(0, exit);
            Assert.Equal(1, Occurrences(output, "FAIL"));
            Assert.Contains(
                "Build passed (1 failed excluded by verify.failOn — see the rows above).",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailOnState_OutsideTheVocabulary_IsAConfigError()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            // `verified` is not a failing state, so the set cannot hold it.
            WriteFailOn(dir, """["failed", "verified"]""");
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            Assert.Contains(
                $"ERR TRULIC4001: 'verify.failOn' in '{Path.Combine(dir, "trulic.json")}' holds \"verified\", "
                + "which is not a state. Valid: \"failed\", \"unverified\", \"refused\", \"sampled\".",
                output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal),
                StringComparison.Ordinal);
            Assert.Contains("Error: invalid trulic.json; aborting the build.", output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailOn_NotAnArray_IsAConfigError()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            WriteFailOn(dir, "\"failed\"");
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            // The line passes the console width on Windows, and a wrap may
            // fall at any space, so the pin compares without whitespace.
            Assert.Contains(
                NoWhitespace($"ERR TRULIC4001: 'verify.failOn' in '{Path.Combine(dir, "trulic.json")}' must be an array of states: "
                + "\"failed\", \"unverified\", \"refused\", \"sampled\"."),
                NoWhitespace(output),
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailOn_EveryNamedState_IsAccepted()
    {
        // The vocabulary is derived from the enum, not from the loader's list:
        // a fifth VerificationState must fail here until it gets a selection rule.
        var states = Enum.GetValues<VerificationState>();
        Assert.Equal(4, states.Length);

        InTempWorkspace(PassingModule, dir =>
        {
            foreach (var state in states.Where(s => s != VerificationState.Verified))
            {
                WriteFailOn(dir, $"[\"{state.ToString().ToLowerInvariant()}\"]");
                var (exit, output) = RunVerify(dir);
                Assert.Equal(0, exit);
                Assert.DoesNotContain("TRULIC4001", output, StringComparison.Ordinal);
            }
        });
    }

    [Fact]
    public void UnknownReportKind_ExitsOne_AndWritesNothing()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            var (exit, output) = RunVerify(dir, "--report", "html=out.html");
            Assert.Equal(1, exit);
            Assert.Contains(
                "Error: Unknown --report kind 'html'. Valid: junit, trx, cobertura, proofs.",
                output,
                StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(dir, "docs")), "an invalid command line rendered docs");
        });
    }

    [Theory]
    [InlineData("junit", "--report takes <kind>=<path>, such as junit=results.xml; got 'junit'.")]
    [InlineData("=a.xml", "--report takes <kind>=<path>, such as junit=results.xml; got '=a.xml'.")]
    [InlineData("junit=", "--report takes <kind>=<path>, such as junit=results.xml; got 'junit='.")]
    [InlineData("JUnit=a.xml", "Unknown --report kind 'JUnit'. Valid: junit, trx, cobertura, proofs.")]
    public void MalformedReportSpec_ExitsOne(string spec, string message)
    {
        InTempWorkspace(PassingModule, dir =>
        {
            var (exit, output) = RunVerify(dir, "--report", spec);
            Assert.Equal(1, exit);
            Assert.Contains("Error: " + message, output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ReportKindTwice_ExitsOne()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            var (exit, output) = RunVerify(dir, "--report", "junit=a.xml", "--report", "junit=b.xml");
            Assert.Equal(1, exit);
            Assert.Contains("Error: --report names junit twice. Give each kind once.", output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void TwoReportsOnOnePath_ExitsOne()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            var (exit, output) = RunVerify(dir, "--report", "junit=r.xml", "--report", "trx=r.xml");
            Assert.Equal(1, exit);
            Assert.Contains(
                $"Error: --report junit and trx name the same path '{Path.Combine(dir, "r.xml")}'.",
                output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal),
                StringComparison.Ordinal);
        });
    }

    // The abort suite is one entry. Asserting its shape by existence would
    // pass on three entries or on counters that disagree with the rows, which
    // is the anti-pattern the mapping rule names, so each abort test reads the
    // entry count and the counters together — the shape
    // Trx_Summary_Counters_Match_Per_Test_Outcomes pins for this format.
    private static void AssertSingleFailedTrxEntry(
        string path, string expectedInMessage, bool positioned)
    {
        Assert.True(File.Exists(path), $"no TRX written to {path}");
        var doc = XDocument.Parse(File.ReadAllText(path));
        var ns = doc.Root!.Name.Namespace;

        var results = doc.Descendants(ns + "UnitTestResult").ToList();
        var result = Assert.Single(results);
        Assert.Equal("trulic compile (aborted)", (string?)result.Attribute("testName"));
        Assert.Equal("Failed", (string?)result.Attribute("outcome"));

        var counters = doc.Descendants(ns + "Counters").Single();
        Assert.Equal("1", (string?)counters.Attribute("total"));
        Assert.Equal("0", (string?)counters.Attribute("passed"));
        Assert.Equal("1", (string?)counters.Attribute("failed"));
        Assert.Equal("0", (string?)counters.Attribute("notExecuted"));
        Assert.Equal("Failed", (string?)doc.Descendants(ns + "ResultSummary").Single().Attribute("outcome"));

        // The entry's four-state claim is Unverified, not Failed: no claim was
        // attempted, so nothing was false. Both states render as TRX "Failed",
        // so the outcome attribute alone cannot see the difference — the state
        // reaches the artifact only through StdOut.
        var stdOut = doc.Descendants(ns + "StdOut").Single().Value;
        Assert.Contains("State: Unverified", stdOut, StringComparison.Ordinal);
        Assert.Contains(expectedInMessage, stdOut, StringComparison.Ordinal);

        // An abort with an offending diagnostic points at it; an abort
        // whose cause has no position — a malformed config, an absent tree —
        // points at the file alone. `(1,1)` would send a publisher to a line
        // that abort has nothing to do with, so the two cases are asserted
        // apart, in the shared helper every abort path runs through.
        var where = (string)doc.Descendants(ns + "Description").Single();
        var source = stdOut.Split('\n').Single(l => l.StartsWith("Source: ", StringComparison.Ordinal));
        if (positioned)
        {
            Assert.Matches(@"\([1-9][0-9]*,[1-9][0-9]*\)$", where);
            Assert.Matches(@"\([1-9][0-9]*,[1-9][0-9]*\)$", source);
        }
        else
        {
            Assert.DoesNotContain("(", where, StringComparison.Ordinal);
            Assert.DoesNotContain("(", source, StringComparison.Ordinal);
        }
    }

    private static void AssertSingleFailedJUnitEntry(
        string path, string expectedInMessage, bool positioned)
    {
        Assert.True(File.Exists(path), $"no JUnit XML written to {path}");
        var doc = XDocument.Parse(File.ReadAllText(path));

        var cases = doc.Descendants("testcase").ToList();
        var testCase = Assert.Single(cases);
        Assert.Equal("trulic compile (aborted)", (string?)testCase.Attribute("name"));
        // Same four-state claim as the TRX helper, in JUnit's vocabulary.
        var failure = Assert.Single(testCase.Elements("failure"));
        Assert.Equal("Unverified", (string?)failure.Attribute("type"));

        var suite = doc.Descendants("testsuite").Single();
        Assert.Equal("1", (string?)suite.Attribute("tests"));
        Assert.Equal("1", (string?)suite.Attribute("failures"));
        Assert.Equal("0", (string?)suite.Attribute("skipped"));

        Assert.Contains(expectedInMessage, doc.Descendants("failure").Single().Value, StringComparison.Ordinal);

        // JUnit's positional claim is an attribute rather than a rendered
        // string, so an unknown position means an absent attribute — not
        // `line="0"`, which a publisher reads as a line.
        var source = doc.Descendants("failure").Single().Value
            .Split('\n').Single(l => l.StartsWith("Source:   ", StringComparison.Ordinal));
        if (positioned)
        {
            Assert.Matches(@"^[1-9][0-9]*$", (string?)testCase.Attribute("line"));
            Assert.Matches(@"\([1-9][0-9]*,[1-9][0-9]*\)$", source);
        }
        else
        {
            Assert.Null(testCase.Attribute("line"));
            Assert.DoesNotContain("(", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AnalysisAbort_Trx_CarriesTheAbortAsOneFailedEntry()
    {
        InTempWorkspace(BrokenModule, dir =>
        {
            // A CI publisher must see a failed suite, not an absent one.
            var trx = Path.Combine(dir, "results.trx");
            var (exit, _) = RunVerify(dir, "--report", $"trx={trx}");

            Assert.Equal(1, exit);
            AssertSingleFailedTrxEntry(trx, "TRULIC2002", positioned: true);
            // The entry names the file the diagnostic belongs to, so the
            // publisher can open it.
            Assert.Contains("Module.trulic", File.ReadAllText(trx), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void AnalysisAbort_JUnit_CarriesTheAbortAsOneFailedEntry()
    {
        InTempWorkspace(BrokenModule, dir =>
        {
            var junit = Path.Combine(dir, "results.xml");
            var (exit, _) = RunVerify(dir, "--report", $"junit={junit}");

            Assert.Equal(1, exit);
            AssertSingleFailedJUnitEntry(junit, "TRULIC2002", positioned: true);
            Assert.Contains("Module.trulic", File.ReadAllText(junit), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ConfigAbort_Trx_CarriesTheAbortAsOneFailedEntry()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            // The config abort is its own branch and its own cause; the
            // host-compile abort shares the branch the analysis abort takes.
            File.WriteAllText(Path.Combine(dir, "trulic.json"), "{ not json");
            var trx = Path.Combine(dir, "results.trx");
            var (exit, output) = RunVerify(dir, "--report", $"trx={trx}");

            Assert.Equal(1, exit);
            // This config diagnostic DOES carry a position — TRULIC4001 names
            // where the JSON parse failed — so the entry points at it. The
            // console line already did; the artifact dropping it was the
            // console and the artifact answering one question two ways.
            AssertSingleFailedTrxEntry(trx, "invalid trulic.json", positioned: true);
            Assert.Contains("(1,3)", output, StringComparison.Ordinal);
            Assert.Contains("trulic.json(1,3)", File.ReadAllText(trx), StringComparison.Ordinal);
            // What neither surface may do is invent one: `(0,0)` is a place no
            // file has, and a config read that fails before any token lands
            // there.
            Assert.DoesNotContain("(0,0)", output, StringComparison.Ordinal);
            Assert.DoesNotContain("(0,0)", File.ReadAllText(trx), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ZeroRowRun_NamesItselfInTheVerdict()
    {
        InTempWorkspace(DataOnlyModule, dir =>
        {
            // A tree of data declarations passes the zero-input gate and then
            // measures nothing. The exit code stays 0 — such a tree is legal —
            // but a bare `Build passed.` is the green over an
            // unmeasured tree this command exists to remove.
            var (exit, output) = RunVerify(dir);

            Assert.Equal(0, exit);
            Assert.Contains(
                "Build passed (0 rows evaluated — no declaration in this tree "
                + "carries a verification, so a passing suite is not evidence).",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ZeroRowRun_Trx_CarriesTheNoteBesideItsPassingCounters()
    {
        InTempWorkspace(DataOnlyModule, dir =>
        {
            // `total="0"` with `outcome="Passed"` renders in a publisher as a
            // passing suite, so the artifact carries the same sentence the
            // console does rather than leaving the reading to inference.
            var trx = Path.Combine(dir, "results.trx");
            var (exit, _) = RunVerify(dir, "--report", $"trx={trx}");

            Assert.Equal(0, exit);
            var doc = XDocument.Parse(File.ReadAllText(trx));
            var ns = doc.Root!.Name.Namespace;
            Assert.Empty(doc.Descendants(ns + "UnitTestResult"));
            Assert.Equal("0", (string?)doc.Descendants(ns + "Counters").Single().Attribute("total"));
            Assert.Contains(
                VerificationRunNotes.NoRowsEvaluated,
                doc.Descendants(ns + "ResultSummary").Single()
                    .Descendants(ns + "StdOut").Single().Value,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ZeroRowRun_JUnit_CarriesTheNoteBesideItsPassingCounters()
    {
        InTempWorkspace(DataOnlyModule, dir =>
        {
            var junit = Path.Combine(dir, "results.xml");
            var (exit, _) = RunVerify(dir, "--report", $"junit={junit}");

            Assert.Equal(0, exit);
            var doc = XDocument.Parse(File.ReadAllText(junit));
            var suite = doc.Descendants("testsuite").Single();
            Assert.Equal("0", (string?)suite.Attribute("tests"));
            Assert.Contains(
                VerificationRunNotes.NoRowsEvaluated,
                suite.Elements("system-out").Single().Value,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ZeroRowRun_WithRows_SaysNothingAboutRowCount()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            // The negative twin: a run that evaluated something carries no
            // note, in the verdict or in the artifact.
            var trx = Path.Combine(dir, "results.trx");
            var (exit, output) = RunVerify(dir, "--report", $"trx={trx}");

            Assert.Equal(0, exit);
            Assert.Contains("Build passed.", output, StringComparison.Ordinal);
            Assert.DoesNotContain("0 rows evaluated", output, StringComparison.Ordinal);
            Assert.DoesNotContain("0 rows evaluated", File.ReadAllText(trx), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void OptionError_OutranksAMissingRoot_AndWritesNoArtifact()
    {
        // An invalid command line is the one abort that writes no artifact, so
        // option validation must precede every system decision — including
        // the missing-root abort, which does write one.
        var dir = Path.Combine(Path.GetTempPath(), "trulic-artifacts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        try
        {
            var trx = Path.Combine(dir, "results.trx");

            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(
                dir, "compile", "--report", "bogus=x.xml", "--report", $"trx={trx}");

            Assert.Equal(1, exit);
            Assert.Contains("Error: Unknown --report kind 'bogus'.", output, StringComparison.Ordinal);
            Assert.DoesNotContain("trulic.json", output, StringComparison.Ordinal);
            Assert.False(File.Exists(trx), $"an invalid command line wrote an artifact: {trx}");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void EmptyRootRefusal_Trx_CarriesTheAbortAsOneFailedEntry()
    {
        InTempWorkspace(source: null, dir =>
        {
            // The refusal is a property of the system, so it writes the
            // artifact like every other system abort.
            var trx = Path.Combine(dir, "results.trx");
            var (exit, _) = RunVerify(dir, "--report", $"trx={trx}");

            Assert.Equal(1, exit);
            AssertSingleFailedTrxEntry(trx, "no .trulic file under the root", positioned: false);
            Assert.Contains("TRULIC4014", File.ReadAllText(trx), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void NoRoot_WritesTheAbortArtifact()
    {
        // A deleted or misplaced trulic.json is the other half of the accident
        // the zero-input gate catches, so it must not be the half that leaves a
        // publisher with no suite at all. The .git folder stops the walk.
        var dir = Path.Combine(Path.GetTempPath(), "trulic-artifacts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        try
        {
            var trx = Path.Combine(dir, "results.trx");
            var junit = Path.Combine(dir, "results.xml");

            var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(
                dir, "compile", "--report", $"trx={trx}", "--report", $"junit={junit}");

            Assert.Equal(1, exit);
            AssertSingleFailedTrxEntry(trx, "no trulic.json found", positioned: false);
            AssertSingleFailedJUnitEntry(junit, "no trulic.json found", positioned: false);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void FailedRow_StillRendersTheDocs_ThenFails()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            // A failed claim renders with its badge before the build exits 1
            // (#939), so the docs never lag the code they describe.
            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            var page = File.ReadAllText(Path.Combine(dir, "docs", "generated", "Test.Verify.Fail.md"));
            Assert.Contains("_[failed]_", page, StringComparison.Ordinal);
            // A long temp path (Windows) wraps at the console width.
            Assert.Contains(
                $"Docs: 2 file(s) written to {Path.Combine(dir, "docs", "generated")}.",
                output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal),
                StringComparison.Ordinal);
        });
    }

    // A type check can exclude an unrepresentable draw before the written filter runs.
    private const string PartiallyExcludedModule = """
        module Test.Verify.Excluded

        type Positive: Integer
          check value + 1 > 1 rejects NonPositive
          verify "admission" {
            (1) == 1
            (0) rejects NonPositive
          }

        pure Id(a: Integer): Integer
          verify "concrete case" { (1) == 1 }
          verify "identity" forall (a, amount: Positive, scope: SampleScope)
            where amount > 0 && scope.Values == scope.Values {
            (a) == a
          }
        { return a }
        shape SampleScope { Values: List<Integer> }
        """;

    [Fact]
    public void AVerifiedRowThatLeftSamplesOut_PrintsTheCount()
    {
        InTempWorkspace(PartiallyExcludedModule, dir =>
        {
            var (exit, output) = RunVerify(dir, "-v");

            Assert.Equal(0, exit);
            AssertNoteFollowsItsOwnRow(output, "forall_Id_", "sample(s) left out");
        });
    }

    /// <summary>
    /// The note belongs to the row above it, and only that row. A `PASS`
    /// anywhere and a note anywhere are two facts a substring pair cannot tell
    /// from one row carrying both — so this walks the lines, finds the header
    /// the entry name is on, and requires the note on the line after it and on
    /// no other.
    /// </summary>
    private static void AssertNoteFollowsItsOwnRow(string output, string entryName, string note)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var header = lines.FindIndex(l => l.Contains(entryName, StringComparison.Ordinal));
        Assert.True(header >= 0, $"no row for `{entryName}` in:\n{output}");
        Assert.Contains("PASS", lines[header], StringComparison.Ordinal);
        Assert.True(
            header + 1 < lines.Count && lines[header + 1].Contains(note, StringComparison.Ordinal),
            $"`{entryName}` does not carry `{note}` on its own next line:\n{output}");
        Assert.Equal(
            1, lines.Count(l => l.Contains(note, StringComparison.Ordinal)));
    }

    // A sampled forall claim that leaves nothing out and finishes its boundary
    // phase: the shape whose row must stay one line. `PassingModule` cannot
    // stand in for it — it declares no claim Z3 refuses, so it produces no
    // sampler bookkeeping to suppress.
    private const string CleanSampledModule = """
        module Test.Verify.Clean

        pure Id(n: Decimal): Rational
          verify "concrete case" {
            (1.0) == 0.5
          }
          verify "halves" forall (n, scope: SampleScope) where scope.Values == scope.Values {
            (n) == n / 2.0
          }
        {
          return n / 2.0
        }
        shape SampleScope { Values: List<Integer> }
        """;

    [Fact]
    public void FailOnSampled_FailsTheBuildOnASampledClaim_AndSaysWhy()
    {
        InTempWorkspace(CleanSampledModule, dir =>
        {
            WriteFailOn(dir, """["failed", "unverified", "sampled"]""");
            var (exit, output) = RunVerify(dir);

            Assert.Equal(1, exit);
            Assert.EndsWith(
                "Build failed (1 sampled claim(s) fail by verify.failOn).\n",
                output.Replace("\r", "", StringComparison.Ordinal),
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ASampledClaim_PassesTheDefaultSet()
    {
        InTempWorkspace(CleanSampledModule, dir =>
        {
            var (exit, output) = RunVerify(dir);

            Assert.Equal(0, exit);
            Assert.EndsWith("Build passed.\n", output.Replace("\r", "", StringComparison.Ordinal), StringComparison.Ordinal);
        });
    }

    /// <summary>The control: a sampled `Verified` claim with nothing to report
    /// renders as ONE line. Without it the assertions above would pass on a
    /// change that prints every row's bookkeeping — and the fixture has to
    /// carry a sampled claim, or the regression it guards against cannot
    /// reach it.</summary>
    [Fact]
    public void ASampledClaimWithNothingToReport_RendersAsOneLine()
    {
        InTempWorkspace(CleanSampledModule, dir =>
        {
            var (exit, output) = RunVerify(dir, "-v");

            Assert.Equal(0, exit);

            var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            var header = lines.FindIndex(
                l => l.Contains("forall_Id_", StringComparison.Ordinal));
            Assert.True(header >= 0, $"no forall row in:\n{output}");
            Assert.Contains("PASS", lines[header], StringComparison.Ordinal);

            // ONE line, stated as the shape rather than as three phrases it
            // must not carry: `RenderResult` writes every continuation with the
            // detail indent, so a clean row is followed by something that is
            // not one — whatever a future formatter puts there.
            Assert.False(
                lines[header + 1].StartsWith(DetailIndent, StringComparison.Ordinal),
                $"the clean sampled row carries a second line:\n{output}");
        });
    }

    /// <summary>
    /// The DEFAULT run says it too. §6.10 justifies the exclusion rule with "a
    /// filter that raises on every draw cannot read as a clean run over a
    /// narrow domain", and a default run printing a bare `PASS` is exactly the
    /// clean-looking run that sentence says must not exist.
    /// </summary>
    [Fact]
    public void AVerifiedRowThatLeftSamplesOut_PrintsTheCount_WithoutVerbose()
    {
        InTempWorkspace(PartiallyExcludedModule, dir =>
        {
            var (exit, output) = RunVerify(dir);

            Assert.Equal(0, exit);
            AssertNoteFollowsItsOwnRow(output, "forall_Id_", "sample(s) left out");
        });
    }

    [Fact]
    public void AProvenRowWithNoOutcomeCredit_PrintsTheLoss_WithoutVerbose()
    {
        var credited = new VerificationResult("forall_F_law", "credit.trulic", 4, 3, VerificationState.Verified, null,
            TargetFunction: "Test.F");
        const string loss = "the proof holds, and the outcome query stopped, so the claim credits no outcome: outcome query stopped";
        var lost = credited with { Reason = VerificationFailureReason.OperationalResourceFailure, Message = loss };

        Assert.False(Trulic.Cli.Build.ResultOutput.PrintsByDefault(credited));
        Assert.True(Trulic.Cli.Build.ResultOutput.PrintsByDefault(lost));
        var original = Spectre.Console.AnsiConsole.Console;
        var console = new Spectre.Console.Testing.TestConsole();
        console.Profile.Width = 200;
        Spectre.Console.AnsiConsole.Console = console;
        try { Trulic.Cli.Build.ResultOutput.RenderResult(lost, Directory.GetCurrentDirectory()); }
        finally { Spectre.Console.AnsiConsole.Console = original; }
        var lines = console.Output.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).ToArray();
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("  PASS ", lines[0], StringComparison.Ordinal);
        Assert.EndsWith(" forall_F_law", lines[0], StringComparison.Ordinal);
        Assert.Equal(DetailIndent + loss, lines[1]);
    }

    // The collection-bearing scope forces sampling; the two refined bindings
    // make the boundary sweep exceed the sample budget.
    private const string TruncatedSweepModule = """
        module Test.Verify.Truncated

        error AmountError {
          OutOfRange
        }

        type Amount: Decimal
          check value >= -1000000.0 && value <= 1000000.0 rejects AmountError.OutOfRange
          verify "check boundaries" {
            (-1000001.0) rejects AmountError.OutOfRange
            (-1000000.0) == -1000000.0
            (1000000.0) == 1000000.0
            (1000001.0) rejects AmountError.OutOfRange
          }

        pure Add(a: Amount, b: Amount): Rational
          verify "concrete case" {
            (1.0, 2.0) == 1.5
          }
          verify "the mean commutes" forall (a, b, scope: SampleScope) where scope.Values == scope.Values {
            (a, b) == (b + a) / 2.0
          }
        {
          return (a + b) / 2.0
        }
        shape SampleScope { Values: List<Integer> }
        """;

    /// <summary>The OTHER note a passing row can carry reaches the console the
    /// same way. Without this the truncation half of the render condition is
    /// unpinned — deleting it leaves every other suite green, because the
    /// exclusion half carries all four rows above.</summary>
    [Fact]
    public void AVerifiedRowWhoseSweepWasCutShort_PrintsTheNote_WithoutVerbose()
    {
        InTempWorkspace(TruncatedSweepModule, dir =>
        {
            var (exit, output) = RunVerify(dir);

            Assert.Equal(0, exit);
            AssertNoteFollowsItsOwnRow(
                output, "forall_Add_", "boundary sweep did not finish");
        });
    }

    /// <summary>The control for the row above: a default run over a module with
    /// nothing to report prints no row at all, so the exception stays an
    /// exception rather than becoming verbose-by-default.</summary>
    [Fact]
    public void ACleanDefaultRun_PrintsNoRows()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            var (exit, output) = RunVerify(dir);

            Assert.Equal(0, exit);
            Assert.DoesNotContain("PASS", output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void StartBelowTheRoot_VerifiesTheWholeSystem()
    {
        // The walk up finds the root, and the run covers every source under
        // it, not only the folder it started in (#922).
        var dir = Path.Combine(Path.GetTempPath(), "trulic-walk-" + Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(dir);
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        Directory.CreateDirectory(Path.Combine(dir, "a"));
        Directory.CreateDirectory(Path.Combine(dir, "b"));
        File.WriteAllText(Path.Combine(dir, "a", "A.trulic"), "module Walk.A\n\npure One(): Integer\n  verify \"one\" {\n    () == 1\n  }\n{\n  return 1\n}\n");
        File.WriteAllText(Path.Combine(dir, "b", "B.trulic"), "module Walk.B\n\npure Two(): Integer\n  verify \"two\" {\n    () == 3\n  }\n{\n  return 2\n}\n");
        try
        {
            var (exit, output) = RunVerify(Path.Combine(dir, "a"));
            Assert.Equal(1, exit);
            Assert.Contains(Path.Combine("b", "B.trulic"), output, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
