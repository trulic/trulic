using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The mutation step of <c>trulic compile</c> (#922, ADR-0019): the Logic-Hash
/// ratchet against the root <c>mutation-baseline.json</c>. Only declarations
/// that changed since the baseline, or that it does not name, are mutated; a
/// survivor among them fails the build with TRULIC3017. Each test pins what
/// the build prints after its docs line whole, because that is everything the
/// step says.
/// </summary>
[Collection("CliConsole")]
public sealed class MutationGateTests : IDisposable
{
    private const string EmptyBaseline = """{ "SchemaVersion": "0.1", "Declarations": { } }""";

    private readonly string _dir;

    public MutationGateTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-mutation-gate-" + Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private void Write(string relativePath, string content) =>
        File.WriteAllText(Path.Combine(_dir, relativePath), content);

    private string BaselinePath => Path.Combine(_dir, "mutation-baseline.json");

    private (int ExitCode, string Output) Compile(params string[] args) =>
        CliCommandHarness.RunIn<CompileCommand>(_dir, "compile", args);

    /// <summary>The lines after the build's docs line: the mutation step and the verdict.</summary>
    private string AfterDocs(string output)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var docs = lines.FindIndex(l => l.StartsWith("Docs: ", StringComparison.Ordinal));
        Assert.True(docs >= 0, $"no docs line in:\n{output}");
        // A long temp path wraps the docs line at the console width; skip
        // its continuation lines too.
        var tail = Path.Combine(_dir, "docs", "generated") + ".";
        var end = docs;
        var joined = lines[docs];
        while (!joined.EndsWith(tail, StringComparison.Ordinal) && end + 1 < lines.Count)
            joined += lines[++end];
        Assert.True(joined.EndsWith(tail, StringComparison.Ordinal), $"the docs line does not name {tail} in:\n{output}");
        return string.Join("\n", lines.Skip(end + 1));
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

    // The weak declaration beside one whose own row fails: Q48 skips only the
    // failing declaration.
    private const string FailingRowSource = """
        module Examples.FailingRow

        pure Fee(weightKg: Integer): Integer
          verify "wrong expectation" {
            (30) == 13
          }
        {
          return if (weightKg > 20) { 12 } else { 5 };
        }
        """;

    [Fact]
    public void NoBaseline_TheStepIsOff()
    {
        Write("Weak.trulic", WeakSource);

        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Equal(
            "Mutation analysis off: no mutation-baseline.json at the root. "
            + "`trulic compile --update-baseline` writes one.\n"
            + "Build passed.\n",
            AfterDocs(output));
    }

    [Fact]
    public void UpdateBaseline_WritesTheFile_AndAnUnchangedBuildMutatesNothing()
    {
        Write("Weak.trulic", WeakSource);

        var (writeExit, writeOutput) = Compile("--update-baseline");
        Assert.Equal(0, writeExit);
        Assert.Equal(
            $"Mutation baseline written to {BaselinePath}.Build passed.",
            AfterDocs(writeOutput).Replace("\n", "", StringComparison.Ordinal));
        Assert.Contains("\"Examples.MutationUnderConstrained.ParcelFee\"", File.ReadAllText(BaselinePath), StringComparison.Ordinal);

        // The weak declaration's survivor is accepted debt while its Logic
        // Hash matches the baseline.
        var (exit, output) = Compile();
        Assert.Equal(0, exit);
        Assert.Equal(
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
            + "Build passed.\n",
            AfterDocs(output));
    }

    [Fact]
    public void ChangedLogic_ASurvivorFailsTheBuild_WithTrulic3017()
    {
        Write("Weak.trulic", WeakSource);
        Assert.Equal(0, Compile("--update-baseline").ExitCode);

        // Edit the declaration's logic (bulk fee 12 → 13): its Logic Hash
        // changes, so its still-indistinguishable variant is new.
        Write("Weak.trulic", WeakSource
            .Replace("{ 12 }", "{ 13 }", StringComparison.Ordinal)
            .Replace("== 12", "== 13", StringComparison.Ordinal));
        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        // The console profile is 200 columns wide (CliCommandHarness), so the
        // diagnostic line wraps once; the wrap is part of the pin.
        Assert.Equal(
            "  ERR TRULIC3017 Weak.trulic(10,14): Indistinguishable mutation variant of "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. The verification surface \n"
            + "under-constrains this logic; add a verify row that pins the edited behavior.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).\n"
            + "Build failed.\n",
            AfterDocs(output));
    }

    [Fact]
    public void ADeclarationTheBaselineDoesNotName_IsMutated()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC3017 Weak.trulic(10,14)", output, StringComparison.Ordinal);
        Assert.Contains(
            "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).",
            output,
            StringComparison.Ordinal);
    }

    [Fact]
    public void AStrengthenedDeclaration_IsSilent()
    {
        // The silence twin of the test above: the boundary row distinguishes
        // the variant, so nothing is reported and the build passes.
        Write("Strong.trulic", StrengthenedSource);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Equal(
            "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
            + "Build passed.\n",
            AfterDocs(output));
    }

    [Fact]
    public void Trulic3017_DemotedToWarning_DoesNotFailTheBuild()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", EmptyBaseline);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3017": "warning" } }""");

        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Contains("WRN TRULIC3017 Weak.trulic(10,14)", output, StringComparison.Ordinal);
        Assert.EndsWith("1 survivor(s).\nBuild passed.\n", AfterDocs(output), StringComparison.Ordinal);
    }

    [Fact]
    public void Trulic3017_SetToNone_DropsTheLine_ButTheSummaryCountsTheSurvivor()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", EmptyBaseline);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3017": "none" } }""");

        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.DoesNotContain("TRULIC3017", output, StringComparison.Ordinal);
        Assert.Equal(
            "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).\n"
            + "Build passed.\n",
            AfterDocs(output));
    }

    [Fact]
    public void MalformedBaseline_FailsTheBuild()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", "not a baseline");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        // A long temp path (Windows) wraps at the console width, so the
        // pin compares the text with the line breaks removed.
        Assert.Equal(
            $"Error: {BaselinePath} is not a readable mutation baseline. "
            + "`trulic compile --update-baseline` rewrites it."
            + "Build failed.",
            AfterDocs(output).Replace("\n", "", StringComparison.Ordinal));
    }

    [Fact]
    public void BaselineWithAMalformedHash_IsAMalformedBaseline()
    {
        // Valid JSON and schema version, but not a 16-hex Logic Hash: gating
        // against it would misread the declaration as changed.
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", """
            { "SchemaVersion": "0.1", "Declarations": { "Examples.MutationUnderConstrained.ParcelFee": "not-a-hash" } }
            """);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("is not a readable mutation baseline", output, StringComparison.Ordinal);
        Assert.DoesNotContain("TRULIC3017", output, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryChangedVariantWithoutAnOracle_FailsAsAssessedNothing()
    {
        Write("Entangled.trulic", NoOracleSource);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        // Entanglement emptied every candidate row, so a green step would be
        // the tautology passing itself.
        Assert.Equal(1, exit);
        Assert.Equal(
            "Mutation analysis assessed nothing: 1 of 1 variant(s) report no independent oracle "
            + "and none entered the denominator.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
            + "Build failed.\n",
            AfterDocs(output));
    }

    [Fact]
    public void AFailedRow_SkipsOnlyItsOwnDeclaration()
    {
        // Q48: the failing declaration is not mutated, and the weak one beside
        // it still is, so its survivor is reported.
        Write("Weak.trulic", WeakSource);
        Write("Failing.trulic", FailingRowSource);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC3017 Weak.trulic(10,14)", output, StringComparison.Ordinal);
        Assert.DoesNotContain("'Examples.FailingRow.Fee'", output, StringComparison.Ordinal);
        Assert.Contains(
            "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s); "
            + "1 declaration(s) skipped because their rows failed.",
            output,
            StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateBaseline_IsRefusedWhenARowFails()
    {
        Write("Failing.trulic", FailingRowSource);

        var (exit, output) = Compile("--update-baseline");

        Assert.Equal(1, exit);
        Assert.Equal(
            "Error: mutation-baseline.json not written: the build fails, so its Logic Hashes would accept "
            + "logic no passing row measured.\n"
            + "Build failed.\n",
            AfterDocs(output));
        Assert.False(File.Exists(BaselinePath));
    }

    [Fact]
    public void UpdateBaseline_IsRefusedWhenARowFails_EvenOutsideFailOn()
    {
        // An empty failing set passes the build, but the failing row still
        // measured nothing: the baseline would accept the logic it judges.
        Write("trulic.json", """{ "verify": { "failOn": [] } }""");
        Write("Failing.trulic", FailingRowSource);

        var (exit, output) = Compile("--update-baseline");

        Assert.Equal(1, exit);
        Assert.Equal(
            "Error: mutation-baseline.json not written: 1 verify row(s) failed or did not run, so the Logic "
            + "Hashes would accept logic no passing row measured, whatever verify.failOn says.\n"
            + "Build failed (1 failed excluded by verify.failOn — see the rows above).\n",
            AfterDocs(output));
        Assert.False(File.Exists(BaselinePath));
    }
}
