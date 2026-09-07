using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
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

    // The proof body reaches a `rounded` operation, which the SMT tier refuses
    // (TRULIC3006). The verify row still passes, so the module yields one
    // Verified and one Refused.
    private const string RefusedModule = """
        module Test.Verify.Refused

        pure Half(n: Decimal): Decimal
          verify "concrete case" {
            (10.0) == 5.00
          }
          proof "refused: rounding is not SMT-encodable" forall (n) {
            (n) == n / 2.0 rounded HalfUp to 2
          }
        {
          return n / 2.0 rounded HalfUp to 2;
        }
        """;

    // The proof quantifies a `rejects` expectation over a body whose `reject`
    // statement the SMT encoder can't translate, so the proof lands Unverified
    // (and reports TRULIC3007). The two verify rows pass, so the module yields
    // Verified results plus one Unverified and no Failed.
    private const string UnverifiedModule = """
        module Test.Verify.Unverified

        error GuardError {
          Negative
        }

        pure Guarded(n: Integer): Integer
          rejects GuardError
          verify "passes through" {
            (5) == 5
          }
          verify "rejects negative" {
            (-1) rejects GuardError.Negative
          }
          proof "rejects is not SMT-encodable" forall (n) where n < 0 {
            (n) rejects GuardError.Negative
          }
        {
          if (n < 0) {
            reject GuardError.Negative;
          }
          return n;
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

    private static string WorkspaceWith(string? moduleSource)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (moduleSource is not null)
            File.WriteAllText(Path.Combine(dir, "Module.trulic"), moduleSource);
        return dir;
    }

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
            // An undischargeable proof surfaces Unverified and reports TRULIC3007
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
            // Demote the undischarged-proof diagnostic to a warning so it no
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
    public void FailOnNone_IsTheExplicitEmptySet()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            var (exit, output) = RunVerify(dir, "--fail-on", "none");
            Assert.Equal(0, exit);
            Assert.Equal(1, Occurrences(output, "FAIL"));
            Assert.Contains("All verifications passed", output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FailOnOnlyRefused_ReplacesTheDefaultSet()
    {
        InTempWorkspace(FailingModule, dir =>
        {
            // The replacing spelling keeps "refused but not failed" expressible.
            var (exit, output) = RunVerify(dir, "--fail-on-only", "refused");
            Assert.Equal(0, exit);
            Assert.Equal(1, Occurrences(output, "FAIL"));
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
    public void FailOnNoneWithAnotherState_ExitsOne()
    {
        InTempWorkspace(PassingModule, dir =>
        {
            var (exit, output) = RunVerify(dir, "--fail-on", "none,refused");
            Assert.Equal(1, exit);
            Assert.Contains(
                "Error: --fail-on none is the empty set; it takes no other state.",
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
                "Error: --fail-on needs at least one state. Use 'none' for the empty set.",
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
                "Error: --fail-on-only needs at least one state. Use 'none' for the empty set.",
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

    [Fact]
    public void AnalysisAbort_Trx_CarriesTheAbortAsAFailedEntry()
    {
        InTempWorkspace(BrokenModule, dir =>
        {
            // A CI publisher must see a failed suite, not an absent one: the
            // abort writes the requested artifact with one failed entry.
            var trx = Path.Combine(dir, "results.trx");
            var (exit, _) = RunVerify(dir, "--logger", "trx", "--logger-file", trx);

            Assert.Equal(1, exit);
            Assert.True(File.Exists(trx), $"no TRX written to {trx}");
            var xml = File.ReadAllText(trx);
            Assert.Contains("outcome=\"Failed\"", xml, StringComparison.Ordinal);
            Assert.Contains("compile verify (aborted)", xml, StringComparison.Ordinal);
            Assert.Contains("TRULIC2002", xml, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void AnalysisAbort_JUnit_CarriesTheAbortAsAFailedEntry()
    {
        InTempWorkspace(BrokenModule, dir =>
        {
            var junit = Path.Combine(dir, "results.xml");
            var (exit, _) = RunVerify(dir, "--logger", "junit", "--logger-file", junit);

            Assert.Equal(1, exit);
            Assert.True(File.Exists(junit), $"no JUnit XML written to {junit}");
            var xml = File.ReadAllText(junit);
            Assert.Contains("failures=\"1\"", xml, StringComparison.Ordinal);
            Assert.Contains("compile verify (aborted)", xml, StringComparison.Ordinal);
            Assert.Contains("TRULIC2002", xml, StringComparison.Ordinal);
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
                "Error: Unknown --fail-on state 'bogus'. Valid: failed, unverified, refused, none.",
                output,
                StringComparison.Ordinal);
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
