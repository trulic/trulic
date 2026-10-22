using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Trulic.Cli.Commands;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// End-to-end coverage for <c>compile verify</c>'s verification-state → exit-code
/// mapping and the <c>--fail-on</c> selector (#405). The four states map to exit
/// codes through <see cref="CompileVerifyCommand"/>: <c>Verified</c> → 0,
/// <c>Failed</c>/<c>Unverified</c> → 1 (default <c>--fail-on</c>), <c>Refused</c>
/// → 0 by default but 1 under <c>--fail-on refused</c>. These run the real
/// command against on-disk fixtures; the mapping itself is unit-tested in
/// Trulic.Verification, but the command boundary users actually invoke was not.
/// </summary>
[Collection("CliConsole")]
public sealed class CompileVerifyCommandTests
{
    // A passing verify row: Double(3) == 6.
    private const string PassingModule = """
        module Test.Verify.Pass

        pure Double(n: Integer): Integer
          verify "concrete case" {
            (3) == 6
          }
        {
          return n * 2;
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
          return n * 2;
        }
        """;

    // Z3 refuses the `rounded` operation (TRULIC3006), and the sampler cannot
    // draw the raw `String` the claim also quantifies, so neither tier answers
    // and the claim stays Refused (TRULIC3008, #922). The verify row still
    // passes, so the module yields one Verified and one Refused.
    private const string RefusedModule = """
        module Test.Verify.Refused

        pure Half(n: Decimal, note: String): Decimal
          verify "concrete case" {
            (10.0, "a") == 5.00
          }
          verify "refused: neither tier answers" forall (n, note) {
            (n, note) == n / 2.0 rounded HalfUp to 2
          }
        {
          return n / 2.0 rounded HalfUp to 2;
        }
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
          return [n];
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
          return n * missing;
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
          return n;
        }
        """;

    private static string WorkspaceWith(string? moduleSource)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (moduleSource is not null)
            File.WriteAllText(Path.Combine(dir, "Module.trulic"), moduleSource);
        return dir;
    }

    // The prefix `CompileVerifyCommand.RenderResult` writes every continuation
    // line with. A row is one line iff the line after it does not start here.
    private const string DetailIndent = "       ";

    private static (int ExitCode, string Output) RunVerify(string dir, params string[] extra)
    {
        // --no-cache keeps each run hermetic (no .trulic/proof-cache written into
        // the fixture dir between cases).
        var args = new[] { "--input", dir, "--no-cache" }.Concat(extra).ToArray();
        return CliCommandHarness.Run<CompileVerifyCommand>("verify", args);
    }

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
            Assert.Contains("All verifications passed", output);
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
                string.Join("\n", Duplicate(10), Duplicate(13), "Verification aborted due to compilation errors.", ""),
                output);
        });
    }

    [Fact]
    public void OptedInVacuousProof_ReportsInformationalEvidenceAndExitsZero()
    {
        InTempWorkspace(VacuousProofModule, dir =>
        {
            File.WriteAllText(
                Path.Combine(dir, "trulic.json"),
                """{ "verify": { "collectProofEvidence": true } }""");

            var (exit, output) = RunVerify(dir);

            Assert.Equal(0, exit);
            Assert.Equal(1, Occurrences(output, "TRULIC3018"));
            Assert.Contains("vacuously verified", output, StringComparison.Ordinal);
            Assert.Contains("All verifications passed", output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Failed_ExitsOne()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            Assert.Contains("Verification failed", output);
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
            var (exit, _) = RunVerify(dir, "--fail-on", "refused");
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
    public void Unverified_ExcludedFromFailOnOnly_ExitsZero()
    {
        InTempWorkspace(UnverifiedModule, dir =>
        {
            // Demote the undischarged-claim diagnostic to a warning so it no
            // longer gates the build, then drop unverified from the failing set.
            // `--fail-on-only` replaces the default set, so "failed but not
            // unverified" stays expressible; the Unverified *result* remains but
            // no longer trips the exit code.
            File.WriteAllText(
                Path.Combine(dir, "trulic.json"),
                """{ "diagnostics": { "TRULIC3007": "warning" } }""");
            var (exit, output) = RunVerify(dir, "--fail-on-only", "failed");
            Assert.Equal(0, exit);
            // Non-vacuous: the fixture must still produce exactly one Unverified
            // result and no Failed/Refused, or exit 0 wouldn't exercise the
            // "Unverified excluded from --fail-on" path. Each non-Verified result
            // prints a state-labelled detail line (see CompileVerifyCommand).
            Assert.Equal(1, Occurrences(output, "UNV "));
            Assert.DoesNotContain("FAIL", output, StringComparison.Ordinal);
            Assert.DoesNotContain("REF ", output, StringComparison.Ordinal);
            Assert.Contains("All verifications passed", output);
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
            // The report's exact document shape is pinned in
            // Trulic.Verification.Tests; this exercises the command boundary:
            // the flag produces a well-formed Cobertura file at the given path.
            var coveragePath = Path.Combine(dir, "trulic-coverage.xml");
            var (exit, output) = RunVerify(dir, "--coverage", coveragePath);

            Assert.Equal(0, exit);
            Assert.Contains("Coverage report written", output);
            var xml = File.ReadAllText(coveragePath);
            Assert.Contains("<coverage line-rate=\"1\"", xml, StringComparison.Ordinal);
            Assert.Contains("name=\"Test.Verify.Pass.Double\"", xml, StringComparison.Ordinal);
            Assert.Contains("filename=\"Module.trulic\"", xml, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EmptyWorkspace_ExitsOne_AndNamesTheDirectory()
    {
        InTempWorkspace(source: null, dir =>
        {
            // A gate that passes on zero input files reports a green build for a
            // renamed or emptied domain directory. The run refuses instead, and
            // the message names the directory it looked in.
            var (exit, output) = RunVerify(dir);
            Assert.Equal(1, exit);
            Assert.Contains(
                $"Error: no .trulic files found in {dir}. Pass --allow-empty if an empty tree is expected.",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EmptyWorkspace_AllowEmpty_ExitsZero()
    {
        InTempWorkspace(source: null, dir =>
        {
            var (exit, output) = RunVerify(dir, "--allow-empty");
            Assert.Equal(0, exit);
            Assert.Contains(
                $"No .trulic files found in {dir} (--allow-empty).", output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailOnRefused_AddsToTheDefaultSet()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            // `--fail-on refused` asks for a stricter gate, so the failing row
            // must still fail the build.
            var (exit, output) = RunVerify(dir, "--fail-on", "refused");
            Assert.Equal(1, exit);
            Assert.Contains("Verification failed", output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailOnNone_OnTheAdditiveFlag_ExitsOne()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            // `--fail-on` adds to the default set, so a token that empties the
            // set contradicts the flag's own law. The empty set has one
            // spelling, and the message names it.
            var (exit, output) = RunVerify(dir, "--fail-on", "none");
            Assert.Equal(1, exit);
            Assert.Contains(
                "Error: --fail-on none contradicts --fail-on, which adds to the default set. "
                + "Use --fail-on-only none for the empty set.",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailOnOnlyNone_IsTheEmptySet_AndTheVerdictNamesTheFailedRow()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            var (exit, output) = RunVerify(dir, "--fail-on-only", "none");
            Assert.Equal(0, exit);
            Assert.Equal(1, Occurrences(output, "FAIL"));
            // A green line over a red row is the defect this command exists to
            // remove, so the verdict names every state it left out.
            Assert.Contains(
                "All verifications passed (1 failed excluded by --fail-on-only — see the rows above).",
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
            File.WriteAllText(
                Path.Combine(dir, "trulic.json"),
                """{ "diagnostics": { "TRULIC3007": "warning" } }""");

            var (exit, output) = RunVerify(dir, "--fail-on-only", "failed");

            Assert.Equal(1, exit);
            Assert.Equal(1, Occurrences(output, "FAIL"));
            Assert.Equal(1, Occurrences(output, "UNV "));
            Assert.Contains(
                "Verification failed (1 unverified excluded by --fail-on-only — see the rows above).",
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
            // flag on the command line.
            var (exit, output) = RunVerify(dir);
            Assert.Equal(0, exit);
            Assert.Contains(
                "All verifications passed (1 refused excluded by the default failing set — see the rows above).",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailOnOnlyRefused_ReplacesTheDefaultSet()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            // The replacing spelling keeps "refused but not failed" expressible,
            // and the verdict still names the failed row it dropped.
            var (exit, output) = RunVerify(dir, "--fail-on-only", "refused");
            Assert.Equal(0, exit);
            Assert.Equal(1, Occurrences(output, "FAIL"));
            Assert.Contains(
                "All verifications passed (1 failed excluded by --fail-on-only — see the rows above).",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailOnAndFailOnOnly_Together_ExitsOne()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            var (exit, output) = RunVerify(dir, "--fail-on", "refused", "--fail-on-only", "failed");
            Assert.Equal(1, exit);
            Assert.Contains(
                "Error: --fail-on and --fail-on-only are mutually exclusive: --fail-on adds to the default set, --fail-on-only replaces it.",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailOnOnlyNoneWithAnotherState_ExitsOne()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            var (exit, output) = RunVerify(dir, "--fail-on-only", "none,refused");
            Assert.Equal(1, exit);
            Assert.Contains(
                "Error: --fail-on-only none is the empty set; it takes no other state.",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EmptyFailOnValue_ExitsOne()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            // An empty value must not resolve to the default set: the caller
            // asked for a selection and would receive a silent answer.
            var (exit, output) = RunVerify(dir, "--fail-on", "");
            Assert.Equal(1, exit);
            Assert.Contains(
                "Error: --fail-on needs at least one state. Use --fail-on-only none for the empty set.",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EmptyFailOnOnlyValue_ExitsOne()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            // The same value under the replacing flag would silently disable
            // the gate.
            var (exit, output) = RunVerify(dir, "--fail-on-only", " ");
            Assert.Equal(1, exit);
            Assert.Contains(
                "Error: --fail-on-only needs at least one state. Use --fail-on-only none for the empty set.",
                output,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void InvalidFailOnOnlyToken_ExitsOne()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            var (exit, output) = RunVerify(dir, "--fail-on-only", "bogus");
            Assert.Equal(1, exit);
            Assert.Contains(
                "Error: Unknown --fail-on-only state 'bogus'. Valid: failed, unverified, refused, none.",
                output,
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
        Assert.Equal("compile verify (aborted)", (string?)result.Attribute("testName"));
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
        Assert.Equal("compile verify (aborted)", (string?)testCase.Attribute("name"));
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
            var (exit, _) = RunVerify(dir, "--logger", "trx", "--logger-file", trx);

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
            var (exit, _) = RunVerify(dir, "--logger", "junit", "--logger-file", junit);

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
            var (exit, output) = RunVerify(dir, "--logger", "trx", "--logger-file", trx);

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
            // but a bare `All verifications passed.` is the green over an
            // unmeasured tree this command exists to remove.
            var (exit, output) = RunVerify(dir);

            Assert.Equal(0, exit);
            Assert.Contains(
                "All verifications passed (0 rows evaluated — no declaration in this tree "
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
            var (exit, _) = RunVerify(dir, "--logger", "trx", "--logger-file", trx);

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
            var (exit, _) = RunVerify(dir, "--logger", "junit", "--logger-file", junit);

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
            var (exit, output) = RunVerify(dir, "--logger", "trx", "--logger-file", trx);

            Assert.Equal(0, exit);
            Assert.Contains("All verifications passed.", output, StringComparison.Ordinal);
            Assert.DoesNotContain("0 rows evaluated", output, StringComparison.Ordinal);
            Assert.DoesNotContain("0 rows evaluated", File.ReadAllText(trx), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void OptionError_OutranksAMissingDirectory_AndWritesNoArtifact()
    {
        // An invalid command line is the one abort that writes no artifact, so
        // option validation must precede every workspace decision — including
        // the missing-directory abort, which does write one.
        var missing = Path.Combine(Path.GetTempPath(), "trulic-absent-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(Path.GetTempPath(), "trulic-artifacts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var trx = Path.Combine(dir, "results.trx");

            var (exit, output) = CliCommandHarness.Run<CompileVerifyCommand>(
                "verify", "--input", missing, "--no-cache",
                "--fail-on", "bogus", "--logger", "trx", "--logger-file", trx);

            Assert.Equal(1, exit);
            Assert.Contains(
                "Error: Unknown --fail-on state 'bogus'.", output, StringComparison.Ordinal);
            Assert.DoesNotContain("input directory not found", output, StringComparison.Ordinal);
            Assert.False(File.Exists(trx), $"an invalid command line wrote an artifact: {trx}");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void EmptyWorkspaceRefusal_Trx_CarriesTheAbortAsOneFailedEntry()
    {
        InTempWorkspace(source: null, dir =>
        {
            // The refusal this change adds is a property of the workspace, so
            // it writes the artifact like every other workspace abort.
            var trx = Path.Combine(dir, "results.trx");
            var (exit, _) = RunVerify(dir, "--logger", "trx", "--logger-file", trx);

            Assert.Equal(1, exit);
            AssertSingleFailedTrxEntry(trx, "no .trulic files found", positioned: false);
        });
    }

    [Fact]
    public void MissingInputDirectory_WritesTheAbortArtifact()
    {
        // A renamed or deleted directory is the other half of the accident the
        // zero-input gate catches, so it must not be the half that leaves a
        // publisher with no suite at all.
        var missing = Path.Combine(Path.GetTempPath(), "trulic-absent-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(Path.GetTempPath(), "trulic-artifacts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var trx = Path.Combine(dir, "results.trx");
            var junit = Path.Combine(dir, "results.xml");

            var (trxExit, _) = CliCommandHarness.Run<CompileVerifyCommand>(
                "verify", "--input", missing, "--no-cache", "--logger", "trx", "--logger-file", trx);
            var (junitExit, _) = CliCommandHarness.Run<CompileVerifyCommand>(
                "verify", "--input", missing, "--no-cache", "--logger", "junit", "--logger-file", junit);

            Assert.Equal(1, trxExit);
            Assert.Equal(1, junitExit);
            AssertSingleFailedTrxEntry(trx, "input directory not found", positioned: false);
            AssertSingleFailedJUnitEntry(junit, "input directory not found", positioned: false);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void EmptyWorkspace_AllowEmpty_StillWritesItsReports()
    {
        InTempWorkspace(source: null, dir =>
        {
            // An allowed empty tree runs on: a job that asked for a TRX and a
            // coverage report receives both, as an empty suite rather than as
            // no suite at all.
            var trx = Path.Combine(dir, "results.trx");
            var coverage = Path.Combine(dir, "coverage.xml");
            var (exit, _) = RunVerify(
                dir, "--allow-empty", "--logger", "trx", "--logger-file", trx, "--coverage", coverage);

            Assert.Equal(0, exit);
            Assert.True(File.Exists(trx), $"no TRX written to {trx}");
            var doc = XDocument.Parse(File.ReadAllText(trx));
            var ns = doc.Root!.Name.Namespace;
            Assert.Empty(doc.Descendants(ns + "UnitTestResult"));
            Assert.Equal("0", (string?)doc.Descendants(ns + "Counters").Single().Attribute("total"));
            Assert.Equal("Passed", (string?)doc.Descendants(ns + "ResultSummary").Single().Attribute("outcome"));
            Assert.True(File.Exists(coverage), $"no coverage report written to {coverage}");
        });
    }

    [Fact]
    public void EverySelectableState_IsAcceptedByBothFlags()
    {
        // The token vocabulary is derived from the enum, not from the hand
        // list the command holds: a fifth VerificationState must fail here
        // until it gets an explicit selection rule.
        var states = Enum.GetValues<VerificationState>();
        Assert.Equal(4, states.Length);

        InTempWorkspace(PassingModule, dir =>
        {
            foreach (var state in states)
            {
                var token = state.ToString().ToLowerInvariant();
                var (additive, additiveOut) = RunVerify(dir, "--fail-on", token);
                var (replacing, replacingOut) = RunVerify(dir, "--fail-on-only", token);

                if (state == VerificationState.Verified)
                {
                    // Verified is not a failing state, so neither flag takes it.
                    Assert.Equal(1, additive);
                    Assert.Equal(1, replacing);
                    Assert.Contains("Unknown --fail-on state 'verified'", additiveOut, StringComparison.Ordinal);
                    Assert.Contains(
                        "Unknown --fail-on-only state 'verified'", replacingOut, StringComparison.Ordinal);
                    continue;
                }

                Assert.Equal(0, additive);
                Assert.Equal(0, replacing);
                Assert.DoesNotContain("Unknown", additiveOut, StringComparison.Ordinal);
                Assert.DoesNotContain("Unknown", replacingOut, StringComparison.Ordinal);
            }
        });
    }

    [Fact]
    public void InvalidFailOnToken_ExitsOne()
    {
        InTempWorkspace(source: null, dir =>
        {
            // Option validation runs before the empty-input gate, so the bad
            // token is what the run reports.
            var (exit, output) = RunVerify(dir, "--fail-on", "bogus");
            Assert.Equal(1, exit);
            Assert.Contains(
                "Error: Unknown --fail-on state 'bogus'. Valid: failed, unverified, refused.",
                output,
                StringComparison.Ordinal);
        });
    }

    // A forall claim Z3 refuses (Decimal division), so the sampler answers it,
    // and whose domain the sampler cannot evaluate on every draw. The filter's
    // own sum leaves the `Decimal` range at the extremes, so the boundary
    // draws are excluded and the run measures a narrower domain than the claim
    // states.
    private const string PartiallyExcludedModule = """
        module Test.Verify.Excluded

        pure Id(a: Decimal): Decimal
          verify "concrete case" {
            (1.0) == 0.5
          }
          verify "halves" forall (a)
            where a + 79228162514264337593543950335.0 >= 0.0 {
            (a) == a / 2.0
          }
        {
          return a / 2.0;
        }
        """;

    /// <summary>
    /// A row that PASSED while leaving samples out says so on the console. The
    /// reference justifies the exclusion rule with "a filter that raises on
    /// every draw cannot read as a clean run over a narrow domain" (§6.10), and
    /// the console is the surface that claim is read on — the all-excluded case
    /// is `Refused` and always printed, so the partial case is the one a silent
    /// `PASS` would hide.
    /// </summary>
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

        pure Id(n: Decimal): Decimal
          verify "concrete case" {
            (1.0) == 0.5
          }
          verify "halves" forall (n) {
            (n) == n / 2.0
          }
        {
          return n / 2.0;
        }
        """;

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

    // A forall claim Z3 refuses (Decimal division) whose two bindings carry a
    // refined alias naming both bounds.
    // Its boundary table is twenty-one values, so the pair phase is 401 cases
    // against the default budget of 200 and the run stops inside it.
    private const string TruncatedSweepModule = """
        module Test.Verify.Truncated

        error AmountError {
          OutOfRange
        }

        type Amount: Decimal
          check value >= -1000000.0 && value <= 1000000.0 rejects AmountError.OutOfRange

        pure Add(a: Amount, b: Amount): Decimal
          verify "concrete case" {
            (1.0, 2.0) == 1.5
          }
          verify "the mean commutes" forall (a, b) {
            (a, b) == (b + a) / 2.0
          }
        {
          return (a + b) / 2.0;
        }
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
    public void MissingInputDirectory_ExitsOne()
    {
        var missing = Path.Combine(Path.GetTempPath(), "trulic-absent-" + Guid.NewGuid().ToString("N"));
        var (exit, output) = CliCommandHarness.Run<CompileVerifyCommand>(
            "verify", "--input", missing, "--no-cache");
        Assert.Equal(1, exit);
        Assert.Contains("Input directory not found", output);
    }
}
