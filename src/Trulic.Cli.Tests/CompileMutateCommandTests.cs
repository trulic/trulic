using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// `compile mutate` at CLI altitude: the mutation summary table and finding
/// lines pinned as whole-output snapshots (the output-validation rule — a
/// substring pin leaves every other character free to mutate), the refusal
/// path with its distinct exit code, the option-validation rejections, the
/// `--fail-on` / `--fail-on-new` gates, and the worked example pair's
/// differential — exact outcome counts in both directions, through the real
/// command against the committed <c>examples/</c> fixtures.
/// </summary>
[Collection("CliConsole")]
public sealed class CompileMutateCommandTests : IDisposable
{
    private readonly string _dir;

    public CompileMutateCommandTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-mutate-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private string WriteFixture(string relativePath, string content)
    {
        var full = Path.Combine(_dir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    private const string WeakSource = """
        module Examples.MutationUnderConstrained

        /// Flat shipping fee: parcels over 20 kg pay the bulk rate.
        pure ParcelFee(weightKg: Integer): Integer
          verify "Bulk and standard rates" {
            (30) == 12
            (10) == 5
          }
        {
          return if (weightKg > 20) { 12 } else { 5 };
        }
        """;

    private const string StrengthenedSource = """
        module Examples.MutationStrengthened

        /// Flat shipping fee: parcels over 20 kg pay the bulk rate.
        pure ParcelFee(weightKg: Integer): Integer
          verify "Bulk and standard rates" {
            (30) == 12
            (20) == 5
            (10) == 5
          }
        {
          return if (weightKg > 20) { 12 } else { 5 };
        }
        """;

    private const string EquivalenceRefusalSource = """
        module Probe.EquivalenceRefusal

        error DomainError { Outside }

        pure IsPositive(n: Integer): Boolean
          rejects DomainError
          check n >= 0 rejects DomainError.Outside
          verify "positive" {
            (1) == true
            (-1) rejects DomainError.Outside
          }
        {
          return true;
        }
        """;

    /// <summary>Repo root located by the stage-0 snapshot marker, for tests
    /// that run against the committed examples/ fixtures.</summary>
    private static string RepoRoot()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "src", "Trulic.Compiler", "Generated")))
            root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        return root!;
    }

    // ---- TTY output, pinned whole ---------------------------------------------

    [Fact]
    public void Mutate_WeakFixture_TableAndFindings_PinnedWhole()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir);

        Assert.Equal(0, exit);
        var expected = string.Join("\n", new[]
        {
            "╭─────────────────────────────────────────────┬──────────┬───────────────┬───────────────────┬───────────┬────────────┬────────────╮",
            "│ Declaration                                 │ Variants │ Distinguished │ Indistinguishable │ No oracle │ Unassessed │ Equivalent │",
            "├─────────────────────────────────────────────┼──────────┼───────────────┼───────────────────┼───────────┼────────────┼────────────┤",
            "│ Examples.MutationUnderConstrained.ParcelFee │        1 │ 0             │                 1 │         0 │          0 │          0 │",
            "╰─────────────────────────────────────────────┴──────────┴───────────────┴───────────────────┴───────────┴────────────┴────────────╯",
            "Indistinguishable variants:",
            "  Examples.MutationUnderConstrained.ParcelFee (10,14-10,27): `>` -> `>=` — 2 oracle row(s) ran and passed",
            // The console profile is 200 columns wide (CliCommandHarness), so
            // the diagnostic line wraps once — the wrap is part of the pin.
            "  WRN TRULIC3017 MutationUnderConstrained.trulic(10,14): Indistinguishable mutation variant of 'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. The ",
            "verification surface under-constrains this logic; add a verify row that pins the edited behavior.",
            "Effective oracle: 2 verified verify row(s).",
            "Tiers not assessed: ForallClaims, ModuleVerificationConditions (opt in to forall claims with --with-proofs).",
            "Context: 0/1 denominator variant(s) distinguished (analysis-rejected, no-oracle, unassessed, and equivalent variants excluded) — a ratio, never a gate.",
            "",
        });
        Assert.Equal(expected, output);
    }

    [Fact]
    public void Mutate_StrengthenedFixture_TableAndSilence_PinnedWhole()
    {
        WriteFixture("MutationStrengthened.trulic", StrengthenedSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir);

        // The strengthened twin is the diagnostic's silence corpus: same
        // declaration, boundary pinned — zero findings, zero TRULIC3017
        // lines, clean exit. Pinned whole so nothing else can leak in.
        Assert.Equal(0, exit);
        var expected = string.Join("\n", new[]
        {
            "╭─────────────────────────────────────────┬──────────┬───────────────┬───────────────────┬───────────┬────────────┬────────────╮",
            "│ Declaration                             │ Variants │ Distinguished │ Indistinguishable │ No oracle │ Unassessed │ Equivalent │",
            "├─────────────────────────────────────────┼──────────┼───────────────┼───────────────────┼───────────┼────────────┼────────────┤",
            "│ Examples.MutationStrengthened.ParcelFee │        1 │ 1 (row 1)     │                 0 │         0 │          0 │          0 │",
            "╰─────────────────────────────────────────┴──────────┴───────────────┴───────────────────┴───────────┴────────────┴────────────╯",
            "Effective oracle: 3 verified verify row(s).",
            "Tiers not assessed: ForallClaims, ModuleVerificationConditions (opt in to forall claims with --with-proofs).",
            "Context: 1/1 denominator variant(s) distinguished (analysis-rejected, no-oracle, unassessed, and equivalent variants excluded) — a ratio, never a gate.",
            "",
        });
        Assert.Equal(expected, output);
    }

    [Fact]
    public void Mutate_RefusedEquivalence_NamesTheCauseWithoutPrescribingARow()
    {
        WriteFixture("EquivalenceRefusal.trulic", EquivalenceRefusalSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir);
        Assert.Equal(0, exit);
        var expected = string.Join("\n", new[]
        {
            "╭─────────────────────────────────────┬──────────┬───────────────┬───────────────────┬───────────┬────────────┬────────────╮",
            "│ Declaration                         │ Variants │ Distinguished │ Indistinguishable │ No oracle │ Unassessed │ Equivalent │",
            "├─────────────────────────────────────┼──────────┼───────────────┼───────────────────┼───────────┼────────────┼────────────┤",
            "│ Probe.EquivalenceRefusal.IsPositive │        1 │ 0             │                 1 │         0 │          0 │          0 │",
            "╰─────────────────────────────────────┴──────────┴───────────────┴───────────────────┴───────────┴────────────┴────────────╯",
            "Indistinguishable variants:",
            "  Probe.EquivalenceRefusal.IsPositive (7,9-7,15): `>=` -> `>` — 2 oracle row(s) ran and passed [equivalence check refused: TRULIC3006 — the target function has a check clause; constrained subject ",
            "equivalence is outside the supported fragment]",
            "  WRN TRULIC3017 EquivalenceRefusal.trulic(7,9): Indistinguishable mutation variant of 'Probe.EquivalenceRefusal.IsPositive': `>=` -> `>` — 2 oracle row(s) ran and passed. The equivalence check ",
            "refused: TRULIC3006 — the target function has a check clause; constrained subject equivalence is outside the supported fragment.",
            "Effective oracle: 2 verified verify row(s).",
            "Tiers not assessed: ForallClaims, ModuleVerificationConditions (opt in to forall claims with --with-proofs).",
            "Context: 0/1 denominator variant(s) distinguished (analysis-rejected, no-oracle, unassessed, and equivalent variants excluded) — a ratio, never a gate.",
            "",
        });
        Assert.Equal(expected, output);
    }

    [Fact]
    public void Mutate_StoresVariantOutcomesUnderTheInput_AndNoCacheLeavesThemAlone()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);
        var cache = Path.Combine(_dir, ".trulic", "mutation-cache");

        var (freshExit, fresh) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--no-cache");
        Assert.Equal(0, freshExit);
        Assert.False(Directory.Exists(cache));

        var (coldExit, cold) = CliCommandHarness.Run<CompileMutateCommand>("mutate", "--input", _dir);
        Assert.Equal(0, coldExit);
        Assert.Single(Directory.GetFiles(cache, "*.json"));

        var (warmExit, warm) = CliCommandHarness.Run<CompileMutateCommand>("mutate", "--input", _dir);
        Assert.Equal(0, warmExit);
        Assert.Equal(fresh, cold);
        Assert.Equal(fresh, warm);
    }

    [Fact]
    public void Mutate_NoProveEquivalence_ReportsThatNoRowIsPrescribed()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--no-prove-equivalence");
        Assert.Equal(0, exit);
        var expected = string.Join("\n", new[]
        {
            "╭─────────────────────────────────────────────┬──────────┬───────────────┬───────────────────┬───────────┬────────────┬────────────╮",
            "│ Declaration                                 │ Variants │ Distinguished │ Indistinguishable │ No oracle │ Unassessed │ Equivalent │",
            "├─────────────────────────────────────────────┼──────────┼───────────────┼───────────────────┼───────────┼────────────┼────────────┤",
            "│ Examples.MutationUnderConstrained.ParcelFee │        1 │ 0             │                 1 │         0 │          0 │          0 │",
            "╰─────────────────────────────────────────────┴──────────┴───────────────┴───────────────────┴───────────┴────────────┴────────────╯",
            "Indistinguishable variants:",
            "  Examples.MutationUnderConstrained.ParcelFee (10,14-10,27): `>` -> `>=` — 2 oracle row(s) ran and passed",
            "  WRN TRULIC3017 MutationUnderConstrained.trulic(10,14): Indistinguishable mutation variant of 'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. The ",
            "equivalence check did not run, so no distinguishing verify row is prescribed.",
            "Effective oracle: 2 verified verify row(s).",
            "Tiers not assessed: ForallClaims, ModuleVerificationConditions (opt in to forall claims with --with-proofs).",
            "Context: 0/1 denominator variant(s) distinguished (analysis-rejected, no-oracle, unassessed, and equivalent variants excluded) — a ratio, never a gate.",
            "",
        });
        Assert.Equal(expected, output);
    }

    [Fact]
    public void Mutate_RedBaseline_RefusesNamingTheRow_ExitsTwo()
    {
        WriteFixture("Red.trulic", """
            module Probe.MutationRed

            /// Doubles.
            pure Twice(n: Integer): Integer
              verify "double" {
                (2) == 5
              }
            {
              return n * 2;
            }
            """);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir);

        // The refusal is its own failure mode with its own exit code (2, not
        // the gate's 3): the run never measured anything. Rendered on the
        // warning path, naming the offending row — pinned whole.
        Assert.Equal(2, exit);
        var expected = string.Join("\n", new[]
        {
            "Mutation analysis refused — baseline verify rows are not green.",
            "  Twice_double [Failed]",
            "Make `compile verify` green, then re-run mutation analysis.",
            "",
        });
        Assert.Equal(expected, output);
    }

    /// <summary>
    /// Two forall labels that differ only in punctuation, `a-b` and `a b`, name
    /// one entry, `forall_Clamp_a_b`. Analysis passed them, and
    /// `--with-proofs` threw indexing the baseline by entry name (#922). The
    /// labels are now refused because they name the same entry (TRULIC2156).
    /// </summary>
    [Fact]
    public void Mutate_ForallLabelsThatNameOneEntry_RefuseAtAnalysis_InsteadOfThrowing()
    {
        WriteFixture("Dup.trulic", """
            module Repro.Collapse

            pure Clamp(n: Integer): Integer
              verify "row" { (5) == 5 }
              verify "a-b" forall (n) where n >= 0 && n <= 100 { (n) >= 0 }
              verify "a b" forall (n) where n >= 0 && n <= 100 { (n) <= 100 }
            {
              if (n > 50) {
                return n;
              }
              return n;
            }
            """);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--with-proofs");

        Assert.Equal(2, exit);
        // The harness console is 200 columns wide, so each line wraps.
        static string Collision(string label, string other) =>
            $"  TRULIC2156: verify label '{label}' on function `Clamp` names the verification entry "
            + $"`forall_Clamp_a_b`, as verify label '{other}' on function `Clamp` does; labels that name the "
            + "same entry would merge two \nclaims into one — rename one";
        var expected = string.Join("\n", new[]
        {
            "Mutation analysis refused — baseline run has error diagnostics.",
            Collision("a-b", "a b"),
            Collision("a b", "a-b"),
            "Make `compile verify` green, then re-run mutation analysis.",
            "",
        });
        Assert.Equal(expected, output);
    }

    /// <summary>
    /// Two forall blocks with one label once reached the proof tier as one
    /// entry name, and `--with-proofs` threw building its baseline index
    /// (#922). Analysis now refuses the duplicate (TRULIC2156), so the run
    /// stops at the red baseline instead of crashing.
    /// </summary>
    [Fact]
    public void Mutate_DuplicateForallLabels_RefusesAtAnalysis_InsteadOfThrowing()
    {
        WriteFixture("Dup.trulic", """
            module Repro.Dup

            pure Clamp(n: Integer): Integer
              verify "row" { (5) == 5 }
              verify "bounded" forall (n) where n >= 0 && n <= 100 { (n) >= 0 }
              verify "bounded" forall (n) where n >= 0 && n <= 100 { (n) <= 100 }
            {
              if (n > 50) {
                return n;
              }
              return n;
            }
            """);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--with-proofs");

        Assert.Equal(2, exit);
        const string Duplicate =
            "  TRULIC2156: verify label 'bounded' is declared more than once on function `Clamp`; the verify "
            + "labels of one declaration, with or without `forall`, must be unique because each names one "
            // The harness console is 200 columns wide, so the line wraps.
            + "verification \nentry — rename one";
        var expected = string.Join("\n", new[]
        {
            "Mutation analysis refused — baseline run has error diagnostics.",
            Duplicate,
            Duplicate,
            "Make `compile verify` green, then re-run mutation analysis.",
            "",
        });
        Assert.Equal(expected, output);
    }

    // ---- machine output --------------------------------------------------------

    [Fact]
    public void Mutate_JsonFormat_EmitsOnlyTheArtifact_Deterministically()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);

        var (exit1, out1, err1) = CliCommandHarness.RunCapturingStreams<CompileMutateCommand>(
            "mutate", "--input", _dir, "--format", "json");
        var (exit2, out2, _) = CliCommandHarness.RunCapturingStreams<CompileMutateCommand>(
            "mutate", "--input", _dir, "--format", "json");

        Assert.Equal(0, exit1);
        Assert.Equal(0, exit2);
        Assert.Equal("", err1);
        // Byte-identical across runs (timestamp-free by design), and stdout
        // carries only the artifact.
        Assert.Equal(out1, out2);
        using var doc = JsonDocument.Parse(out1);
        Assert.Equal("0.7", doc.RootElement.GetProperty("SchemaVersion").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("IndistinguishableCount").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("DistinguishedCount").GetInt32());
        var variant = doc.RootElement.GetProperty("Declarations").EnumerateArray().Single()
            .GetProperty("Variants").EnumerateArray().Single();
        Assert.Equal("Indistinguishable", variant.GetProperty("Outcome").GetString());
        Assert.Equal(">", variant.GetProperty("Original").GetString());
        Assert.Equal(">=", variant.GetProperty("Replacement").GetString());
    }

    [Fact]
    public void Mutate_MaxParallelZero_ExitsOne()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--max-parallel", "0");

        Assert.Equal(1, exit);
        Assert.Contains("--max-parallel must be a positive integer.", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_MaxParallel_DoesNotChangeTheArtifact()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);

        var (exit1, out1, err1) = CliCommandHarness.RunCapturingStreams<CompileMutateCommand>(
            "mutate", "--input", _dir, "--format", "json", "--max-parallel", "1");
        var (exit4, out4, _) = CliCommandHarness.RunCapturingStreams<CompileMutateCommand>(
            "mutate", "--input", _dir, "--format", "json", "--max-parallel", "4");

        Assert.Equal(0, exit1);
        Assert.Equal(0, exit4);
        Assert.Equal("", err1);
        Assert.Equal(out1, out4);
    }

    // ---- gates -----------------------------------------------------------------

    [Fact]
    public void Mutate_FailOnIndistinguishable_ExitsThree()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on", "indistinguishable");

        Assert.Equal(3, exit);
        Assert.Contains("Mutation gate failed: 1 gated finding(s).", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_Ratchet_ToleratesUnchangedDebt_FailsOnChangedLogic()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);
        var baselinePath = Path.Combine(_dir, "mutation-baseline.json");

        // 1. Accept the existing debt into the stored baseline.
        var (writeExit, _) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--write-baseline", baselinePath);
        Assert.Equal(0, writeExit);

        // 2. Unchanged Logic Hash: the same indistinguishable variant is
        // tolerated debt — the ratchet passes.
        var (unchangedExit, _) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on-new", baselinePath);
        Assert.Equal(0, unchangedExit);

        // 3. Edit the declaration's logic (bulk fee 12 → 13): its Logic Hash
        // changes, its still-indistinguishable variant is now NEW, and the
        // ratchet fails with the gate exit code.
        WriteFixture("MutationUnderConstrained.trulic", WeakSource
            .Replace("{ 12 }", "{ 13 }", StringComparison.Ordinal)
            .Replace("== 12", "== 13", StringComparison.Ordinal));
        var (changedExit, changedOutput) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on-new", baselinePath);
        Assert.Equal(3, changedExit);
        Assert.Contains("Mutation gate failed: 1 gated finding(s).", changedOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_FailOnNew_MissingBaselineFile_ExitsOne()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on-new", Path.Combine(_dir, "absent.json"));

        Assert.Equal(1, exit);
        Assert.Contains("baseline file not found", output, StringComparison.Ordinal);
        Assert.Contains("--write-baseline", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_FailOnNew_MalformedBaselineFile_ExitsOne()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);
        var baselinePath = WriteFixture("garbage.json", "not a baseline");

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on-new", baselinePath);

        Assert.Equal(1, exit);
        Assert.Contains("not a readable mutation baseline", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_FailOnNew_BaselineWithMalformedHash_IsMalformedBaseline_NotAGateFailure()
    {
        // Valid JSON, right schema version, but a value that is not a
        // 16-lowercase-hex Logic Hash: the ratchet must reject the file
        // (exit 1) rather than treat the declaration as changed and fail the
        // gate (exit 3) — gating against garbage misattributes the failure.
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);
        var baselinePath = WriteFixture("bad-hash.json", """
            { "SchemaVersion": "0.1", "Declarations": { "Examples.MutationUnderConstrained.ParcelFee": "not-a-hash" } }
            """);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on-new", baselinePath);

        Assert.Equal(1, exit);
        Assert.Contains("not a readable mutation baseline", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Mutation gate failed", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_JsonFormat_ConfigWarning_KeepsStdoutArtifactOnly()
    {
        // A valid trulic.json that produces a WARNING (unknown diagnostic
        // code in an override) must not break the --format json contract:
        // stdout carries exactly the parseable artifact, the warning goes to
        // stderr.
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);
        WriteFixture("trulic.json", """
            { "diagnostics": { "TRULIC9999": "error" } }
            """);

        var (exit, stdout, stderr) = CliCommandHarness.RunCapturingStreams<CompileMutateCommand>(
            "mutate", "--input", _dir, "--format", "json");

        Assert.Equal(0, exit);
        using var doc = JsonDocument.Parse(stdout);
        Assert.True(doc.RootElement.TryGetProperty("Declarations", out _),
            "stdout must be exactly the schema-pinned artifact");
        Assert.Contains("WRN", stderr, StringComparison.Ordinal);
        Assert.Contains("TRULIC9999", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("WRN", stdout, StringComparison.Ordinal);
    }

    // ---- option validation -----------------------------------------------------

    [Fact]
    public void Mutate_UnknownFailOnOutcome_ExitsOne()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on", "survived");

        // Stryker vocabulary is confined to export seams (ADR-0019): the
        // native gate rejects it like any unknown outcome, naming the token.
        Assert.Equal(1, exit);
        Assert.Contains("Unknown --fail-on outcome 'survived'. Valid: indistinguishable.", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_UnknownFormat_ExitsOne()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--format", "xml");

        Assert.Equal(1, exit);
        Assert.Contains("Unknown --format 'xml'. Expected one of: table, json.", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_UnknownTarget_ExitsOne_NamingIt()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--target", "Examples.MutationUnderConstrained.Nope");

        Assert.Equal(1, exit);
        Assert.Contains("'Examples.MutationUnderConstrained.Nope' names no declaration", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_MissingInput_ExitsOne()
    {
        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", Path.Combine(_dir, "absent"));

        Assert.Equal(1, exit);
        Assert.Contains("Input directory not found", output, StringComparison.Ordinal);
    }

    // ---- scoping and tiers -----------------------------------------------------

    [Fact]
    public void Mutate_TargetScopesTheRun()
    {
        WriteFixture("Scope.trulic", """
            module Probe.MutationScope

            /// Bulk-rate threshold.
            pure IsBulk(weightKg: Integer): Boolean
              verify "bulk threshold" {
                (30) == true
                (10) == false
              }
            {
              return weightKg > 20;
            }

            /// Express surcharge threshold.
            pure IsExpress(hours: Integer): Boolean
              verify "express threshold" {
                (1) == true
                (72) == false
              }
            {
              return hours < 24;
            }
            """);

        var (exit, output, _) = CliCommandHarness.RunCapturingStreams<CompileMutateCommand>(
            "mutate", "--input", _dir, "--target", "Probe.MutationScope.IsExpress", "--format", "json");

        Assert.Equal(0, exit);
        using var doc = JsonDocument.Parse(output);
        var declaration = doc.RootElement.GetProperty("Declarations").EnumerateArray().Single();
        Assert.Equal("Probe.MutationScope.IsExpress", declaration.GetProperty("Target").GetString());
    }

    [Fact]
    public void Mutate_WithProofs_ReportsTheProofTierAsAssessed()
    {
        WriteFixture("MutationStrengthened.trulic", StrengthenedSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--with-proofs");

        Assert.Equal(0, exit);
        // The excluded-tiers line is honesty about the oracle: with the proof
        // tier opted in, ForallClaims leaves the list and the hint disappears.
        Assert.Contains("Tiers not assessed: ModuleVerificationConditions.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("--with-proofs).", output, StringComparison.Ordinal);
    }

    // ---- diagnostic overrides --------------------------------------------------

    [Fact]
    public void Mutate_Trulic3017_SuppressedByConfigOverride()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);
        WriteFixture("trulic.json", """
            {
              "diagnostics": {
                "TRULIC3017": "none"
              }
            }
            """);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir);

        // TRULIC3017 is warning-band and overridable: `none` drops the
        // diagnostic line. The finding itself still renders — suppressing the
        // diagnostic must not hide the measurement.
        Assert.Equal(0, exit);
        Assert.DoesNotContain("TRULIC3017", output, StringComparison.Ordinal);
        Assert.Contains("Indistinguishable variants:", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_Trulic3017_EscalatedByConfigOverride_RendersAsError()
    {
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);
        WriteFixture("trulic.json", """
            {
              "diagnostics": {
                "TRULIC3017": "error"
              }
            }
            """);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir);

        // Escalation adjusts the rendered severity; the exit-code decision
        // stays with the --fail-on gates (the policy separates the two).
        Assert.Equal(0, exit);
        Assert.Contains("ERR TRULIC3017", output, StringComparison.Ordinal);
    }

    // ---- the committed worked example pair, both directions --------------------

    [Fact]
    public void Mutate_CommittedExamplePair_DifferentialAtCliAltitude()
    {
        var repoRoot = RepoRoot();
        var weakDir = Path.Combine(_dir, "weak");
        var strongDir = Path.Combine(_dir, "strong");
        Directory.CreateDirectory(weakDir);
        Directory.CreateDirectory(strongDir);
        File.Copy(
            Path.Combine(repoRoot, "examples", "MutationUnderConstrained.trulic"),
            Path.Combine(weakDir, "MutationUnderConstrained.trulic"));
        File.Copy(
            Path.Combine(repoRoot, "examples", "MutationStrengthened.trulic"),
            Path.Combine(strongDir, "MutationStrengthened.trulic"));

        var (weakExit, weakOut, _) = CliCommandHarness.RunCapturingStreams<CompileMutateCommand>(
            "mutate", "--input", weakDir, "--format", "json");
        var (strongExit, strongOut, _) = CliCommandHarness.RunCapturingStreams<CompileMutateCommand>(
            "mutate", "--input", strongDir, "--format", "json");

        Assert.Equal(0, weakExit);
        Assert.Equal(0, strongExit);

        // Exact outcome counts in BOTH directions: the same single variant is
        // indistinguishable against the weak surface and distinguished (by
        // row failure) once the boundary row exists — nothing else moves.
        using var weak = JsonDocument.Parse(weakOut);
        Assert.Equal(2, weak.RootElement.GetProperty("EffectiveOracleSize").GetInt32());
        Assert.Equal(1, weak.RootElement.GetProperty("DenominatorSize").GetInt32());
        Assert.Equal(0, weak.RootElement.GetProperty("DistinguishedCount").GetInt32());
        Assert.Equal(1, weak.RootElement.GetProperty("IndistinguishableCount").GetInt32());
        var weakVariant = weak.RootElement.GetProperty("Declarations").EnumerateArray().Single()
            .GetProperty("Variants").EnumerateArray().Single();
        Assert.Equal("Indistinguishable", weakVariant.GetProperty("Outcome").GetString());
        Assert.Equal("RelationalSwap", weakVariant.GetProperty("Op").GetString());

        using var strong = JsonDocument.Parse(strongOut);
        Assert.Equal(3, strong.RootElement.GetProperty("EffectiveOracleSize").GetInt32());
        Assert.Equal(1, strong.RootElement.GetProperty("DenominatorSize").GetInt32());
        Assert.Equal(1, strong.RootElement.GetProperty("DistinguishedCount").GetInt32());
        Assert.Equal(0, strong.RootElement.GetProperty("IndistinguishableCount").GetInt32());
        var strongVariant = strong.RootElement.GetProperty("Declarations").EnumerateArray().Single()
            .GetProperty("Variants").EnumerateArray().Single();
        Assert.Equal("DistinguishedByRowFailure", strongVariant.GetProperty("Outcome").GetString());
        Assert.Equal("RelationalSwap", strongVariant.GetProperty("Op").GetString());

        // The two runs assess the SAME edit — original and replacement agree —
        // so the outcome flip is attributable to the added row alone.
        Assert.Equal(
            weakVariant.GetProperty("Original").GetString(),
            strongVariant.GetProperty("Original").GetString());
        Assert.Equal(
            weakVariant.GetProperty("Replacement").GetString(),
            strongVariant.GetProperty("Replacement").GetString());
    }

    // ---- The lost-tier gate and the zero-input gate ---------------------------

    // Semantic analysis rejects every variant this declaration derives: the
    // `*` -> `/` swap needs a division guard the source does not have. Those
    // variants are Distinguished (by analysis) and stay out of the
    // distinguishing-power denominator, so the run ends with an empty
    // denominator while having lost nothing.
    private const string AnalysisRejectedSource = """
        module Probe.AllAnalysis

        pure Product(a: Decimal, b: Decimal): Decimal
          verify "multiplies" {
            (2.00, 3.00) == 6.00
          }
        {
          return a * b;
        }
        """;

    [Fact]
    public void Mutate_FailOn_EveryVariantRejectedByAnalysis_Passes()
    {
        WriteFixture("AllAnalysis.trulic", AnalysisRejectedSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on", "indistinguishable");

        // An empty denominator is not a loss. The type system caught every
        // variant, which is the strongest evidence a variant can produce, so
        // the gate passes and says nothing about a lost variant.
        Assert.Equal(0, exit);
        Assert.Contains("analysis 1", output, StringComparison.Ordinal);
        Assert.DoesNotContain("lost", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_FailOnNew_EveryVariantRejectedByAnalysis_Passes()
    {
        WriteFixture("AllAnalysis.trulic", AnalysisRejectedSource);
        var baselinePath = Path.Combine(_dir, "mutation-baseline.json");
        CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--write-baseline", baselinePath);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on-new", baselinePath);

        Assert.Equal(0, exit);
        Assert.DoesNotContain("lost", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_FailOn_MeasuredRun_ReportsNoLoss()
    {
        // The healthy twin: one variant, one denominator entry, distinguished
        // by a row. The lost-variant rule must stay silent here.
        WriteFixture("MutationStrengthened.trulic", StrengthenedSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on", "indistinguishable");

        Assert.Equal(0, exit);
        Assert.DoesNotContain("lost", output, StringComparison.Ordinal);
    }

    // The mirroring tautology ADR-0019 names: the shape's check is judged only
    // by a row that constructs the shape, so entanglement disqualifies the one
    // candidate row and the variant reports no independent oracle.
    private const string NoOracleSource = """
        module Probe.Entangled

        shape Wallet {
          Balance: Decimal

          check Balance >= 0.00 rejects InvalidWallet("Balance cannot be negative")
        }

        pure BalanceOf(w: Wallet): Decimal
          verify "reads the balance back" {
            (Wallet { Balance: 100.00 }) == 100.00
          }
        {
          return w.Balance;
        }
        """;

    [Fact]
    public void Mutate_FailOn_EveryVariantHasNoIndependentOracle_ExitsFour()
    {
        WriteFixture("Entangled.trulic", NoOracleSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on", "indistinguishable");

        // The gate assessed nothing: entanglement emptied every candidate row,
        // so a green run would be the tautology passing itself.
        Assert.Equal(4, exit);
        Assert.Contains(
            "Mutation run assessed nothing: 1 of 1 variant(s) report no independent oracle "
            + "and none entered the denominator.",
            output,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_FailOnNew_EveryVariantHasNoIndependentOracle_ExitsFour()
    {
        WriteFixture("Entangled.trulic", NoOracleSource);
        // Seeded by hand rather than by `--write-baseline`, which declines
        // over this tree: a run that assessed nothing must not seed a ratchet.
        var baselinePath = WriteFixture(
            "mutation-baseline.json", """{ "SchemaVersion": "0.1", "Declarations": { } }""");

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on-new", baselinePath);

        Assert.Equal(4, exit);
        Assert.Contains("assessed nothing", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_FailOn_OneVariantWithoutAnOracleBesideAnAssessedOne_Passes()
    {
        // A mix is not a loss: the run holds evidence from the assessed
        // variant, so the no-oracle variant alone does not empty it.
        WriteFixture("Entangled.trulic", NoOracleSource);
        WriteFixture("MutationStrengthened.trulic", StrengthenedSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on", "indistinguishable");

        Assert.Equal(0, exit);
        Assert.DoesNotContain("assessed nothing", output, StringComparison.Ordinal);
        Assert.DoesNotContain("lost", output, StringComparison.Ordinal);
        Assert.Contains("Context: 1/1 denominator", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_FailOn_NoOracleBesideAnAnalysisRejectedVariant_ExitsFour()
    {
        // The denominator is empty and a no-oracle variant is part of why, so
        // one variant leaving by another door does not turn silence into
        // evidence. The gate reads the assessed denominator, not the derived
        // variant count.
        WriteFixture("Entangled.trulic", NoOracleSource);
        WriteFixture("AllAnalysis.trulic", AnalysisRejectedSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on", "indistinguishable");

        Assert.Equal(4, exit);
        Assert.Contains(
            "Mutation run assessed nothing: 1 of 2 variant(s) report no independent oracle "
            + "and none entered the denominator.",
            output,
            StringComparison.Ordinal);
        // The ratio line is the run's most informative disclosure exactly when
        // the denominator empties, so it must not be the thing that goes
        // missing there.
        Assert.Contains("Context: 0/0 denominator", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_WriteBaseline_IsSkippedWhenTheRunAssessedNothing()
    {
        // A ratchet baseline records "these hashes are accounted for". A run
        // that assessed nothing accounts for nothing, so it must not move the
        // stored side.
        WriteFixture("Entangled.trulic", NoOracleSource);
        var baselinePath = Path.Combine(_dir, "new-baseline.json");

        var (exit, _, stderr) = CliCommandHarness.RunCapturingStreams<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on", "indistinguishable",
            "--write-baseline", baselinePath, "--format", "json");

        Assert.Equal(4, exit);
        Assert.False(File.Exists(baselinePath), $"baseline written from a run that assessed nothing: {baselinePath}");
        Assert.Equal(
            $"Mutation baseline not written to {baselinePath}: this run assessed no variant, "
            + "so its Logic Hashes would ratchet on no measurement." + Environment.NewLine
            + "Mutation run assessed nothing: 1 of 1 variant(s) report no independent oracle "
            + "and none entered the denominator." + Environment.NewLine,
            stderr);
    }

    [Fact]
    public void Mutate_EmptyTree_AllowEmpty_NamesTheBaselineItDidNotWrite()
    {
        // A caller who scripted `mutate --allow-empty --write-baseline bl.json
        // && git add bl.json` would otherwise stage a stale file with nothing
        // in the output pointing at it.
        var baselinePath = Path.Combine(_dir, "bl.json");

        var (exit, _, stderr) = CliCommandHarness.RunCapturingStreams<CompileMutateCommand>(
            "mutate", "--input", _dir, "--allow-empty", "--write-baseline", baselinePath, "--format", "json");

        Assert.Equal(0, exit);
        Assert.False(File.Exists(baselinePath), $"empty run wrote a baseline: {baselinePath}");
        // The message names the path, not only the reason: the scripted case
        // above needs to know WHICH file is missing.
        Assert.Equal(
            $"No .trulic files found in {_dir} (--allow-empty)." + Environment.NewLine
            + $"Mutation baseline not written to {baselinePath}: this run derived no variant, "
            + "so its Logic Hashes would ratchet on no measurement." + Environment.NewLine
            + "Mutation run derived no variant: this measures the catalog's reach, not the verify surface."
            + Environment.NewLine,
            stderr);
    }

    [Fact]
    public void Mutate_WriteBaseline_IsSkippedWithNoGateSelected()
    {
        // `--write-baseline` is the invocation that carries no gate at all —
        // the one the reference documents for creating a baseline — so the
        // decision must not ask which gate the run selected.
        WriteFixture("Entangled.trulic", NoOracleSource);
        var baselinePath = Path.Combine(_dir, "new-baseline.json");

        var (exit, _, stderr) = CliCommandHarness.RunCapturingStreams<CompileMutateCommand>(
            "mutate", "--input", _dir, "--write-baseline", baselinePath, "--format", "json");

        Assert.Equal(0, exit);
        Assert.False(File.Exists(baselinePath), $"baseline written from an unmeasured run: {baselinePath}");
        Assert.Equal(
            $"Mutation baseline not written to {baselinePath}: this run assessed no variant, "
            + "so its Logic Hashes would ratchet on no measurement." + Environment.NewLine
            + "Mutation run assessed nothing: 1 of 1 variant(s) report no independent oracle "
            + "and none entered the denominator." + Environment.NewLine,
            stderr);
    }

    [Fact]
    public void Mutate_WriteBaseline_StillRunsOnAnAssessedRun()
    {
        // The negative twin: an assessed run writes its baseline.
        WriteFixture("MutationStrengthened.trulic", StrengthenedSource);
        var baselinePath = Path.Combine(_dir, "new-baseline.json");

        var (exit, _) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on", "indistinguishable",
            "--write-baseline", baselinePath);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(baselinePath), $"no baseline written to {baselinePath}");
    }

    [Fact]
    public void Mutate_NoGate_EveryVariantHasNoIndependentOracle_SaysSoAndExitsZero()
    {
        WriteFixture("Entangled.trulic", NoOracleSource);

        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir);

        // What the run lost is a property of the run, so an informational run
        // reports it in the same words. Only the exit code asks which gate the
        // caller selected.
        Assert.Equal(0, exit);
        Assert.Contains(
            "Mutation run assessed nothing: 1 of 1 variant(s) report no independent oracle "
            + "and none entered the denominator.",
            output,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_WriteBaseline_WithTarget_IsRefused_AndLeavesTheGateRed()
    {
        // A baseline records every declaration the hasher covers, so a scoped
        // run would file hashes for declarations it never mutated — and the
        // ratchet would then read that under-constrained declaration as
        // accounted-for debt. The full gate must stay red across the attempt.
        WriteFixture("MutationUnderConstrained.trulic", WeakSource);
        WriteFixture("MutationStrengthened.trulic", StrengthenedSource);
        var baselinePath = Path.Combine(_dir, "bl.json");

        var (beforeExit, _) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on", "indistinguishable");

        var (refusedExit, refusedOutput) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir,
            "--target", "Examples.MutationStrengthened.ParcelFee",
            "--write-baseline", baselinePath);

        var (afterExit, _) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on", "indistinguishable");

        Assert.Equal(3, beforeExit);
        // The refusal shares the non-green baseline's code: nothing was
        // measured, which is not the same claim as a gate failure.
        Assert.Equal(2, refusedExit);
        Assert.Contains(
            "Mutation analysis refused — --write-baseline records every declaration, "
            + "so it needs a full run.",
            refusedOutput,
            StringComparison.Ordinal);
        Assert.False(File.Exists(baselinePath), $"scoped run wrote a whole-tree baseline: {baselinePath}");
        Assert.Equal(3, afterExit);
    }

    [Fact]
    public void Mutate_EmptyTree_ExitsOne_AndNamesTheDirectory()
    {
        // The sibling gate commands refuse an empty tree; a mutation gate over
        // a tree with no module derives no variant and would pass whatever the
        // project says.
        var (exit, output) = CliCommandHarness.Run<CompileMutateCommand>(
            "mutate", "--input", _dir, "--fail-on", "indistinguishable");

        Assert.Equal(1, exit);
        Assert.Contains(
            $"Error: no .trulic files found in {_dir}. Pass --allow-empty if an empty tree is expected.",
            output,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_EmptyTree_AllowEmpty_EndsTheRunAtZero()
    {
        // There is no baseline to mutate, so the allowed empty tree ends the
        // run rather than reaching the baseline's own refusal (exit 2), which
        // reads like a red baseline instead of an empty one.
        var (exit, stdout, stderr) = CliCommandHarness.RunCapturingStreams<CompileMutateCommand>(
            "mutate", "--input", _dir, "--allow-empty", "--format", "json");

        Assert.Equal(0, exit);
        Assert.Contains(
            $"No .trulic files found in {_dir} (--allow-empty).", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("refused", stderr, StringComparison.OrdinalIgnoreCase);
        // The empty run reads the same loss fact every other run reads, so it
        // names the branch it took rather than ending in silence.
        Assert.Contains(
            "Mutation run derived no variant: this measures the catalog's reach, "
            + "not the verify surface.",
            stderr,
            StringComparison.Ordinal);

        // --format json owns standard output, so the notice stays off it — and
        // zero bytes is not an artifact: exit 0 beside an unparseable stdout
        // would leave the two disagreeing about whether a run happened.
        using var doc = JsonDocument.Parse(stdout);
        Assert.Equal("0.7", doc.RootElement.GetProperty("SchemaVersion").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("DenominatorSize").GetInt32());
        Assert.Empty(doc.RootElement.GetProperty("Declarations").EnumerateArray());
    }
}
