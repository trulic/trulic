using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The mutation step of <c>trulic compile</c> (#922, ADR-0019): incremental
/// mutation against the root <c>mutation-baseline.json</c>. Only declarations
/// whose Logic Hash or rows hash changed since the baseline, or that it does
/// not name, are mutated; a survivor among them fails the build with
/// TRULIC3017. A disproved survivor names the row that kills it and is never
/// accepted; a refused one may be accepted with a reason, pinned to both
/// hashes. Each test pins what the build prints after its summary table whole,
/// because that is everything the step says.
/// </summary>
[Collection("CliConsole")]
public sealed class MutationGateTests : IDisposable
{
    private const string EmptyBaseline = """{ "SchemaVersion": "0.3", "Catalog": 2, "Declarations": { } }""";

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

    /// <summary>The lines after the build's summary table, without the docs
    /// line: the mutation step and the verdict.</summary>
    private string AfterSummary(string output)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var table = lines.FindLastIndex(l => l.StartsWith('╰'));
        Assert.True(table >= 0, $"no summary table in:\n{output}");
        var docs = lines.FindIndex(table, l => l.StartsWith("Docs: ", StringComparison.Ordinal));
        Assert.True(docs >= 0, $"no docs line in:\n{output}");
        // A long temp path wraps the docs line at the console width; drop
        // its continuation lines too.
        var tail = Path.Combine(_dir, "docs", "generated") + ".";
        var end = docs;
        var joined = lines[docs];
        while (!joined.EndsWith(tail, StringComparison.Ordinal) && end + 1 < lines.Count)
            joined += lines[++end];
        Assert.True(joined.EndsWith(tail, StringComparison.Ordinal), $"the docs line does not name {tail} in:\n{output}");
        return string.Join("\n", lines.Skip(table + 1).Take(docs - table - 1).Concat(lines.Skip(end + 1)));
    }

    /// <summary>The trust section of a module's docs page, to the page's end.</summary>
    private string TrustSection(string module)
    {
        var page = File.ReadAllText(Path.Combine(_dir, "docs", "generated", module + ".md")).ReplaceLineEndings("\n");
        return page[page.IndexOf("## Trust\n", StringComparison.Ordinal)..];
    }

    /// <summary>
    /// <paramref name="text"/> with its line breaks removed. A pin that names
    /// the temp root compares this way: a long temp path (Windows) wraps at
    /// the console width, and the wrap keeps the space it breaks at.
    /// </summary>
    private static string Flat(string text) =>
        text.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);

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

    // A survivor the equivalence check refuses: the body rejects, which the
    // encoder does not model, and no row probes n == 10.
    private const string RefusedSource = """
        module Examples.Refused

        error CapError {
          TooBig
        }

        pure Cap(n: Integer): Integer
          rejects CapError
          verify "caps" {
            (5) == 5
            (20) rejects CapError.TooBig
          }
        {
          if (n > 10) {
            reject CapError.TooBig;
          }
          return n;
        }
        """;

    private const string RefusedDiagnostic =
        "  ERR TRULIC3017 Refused.trulic(14,7): Indistinguishable mutation variant of 'Examples.Refused.Cap': `>` -> `>=` — "
        + "2 oracle row(s) ran and passed. The equivalence check refused: TRULIC3006 — \n"
        + "equivalence interpreter cannot compare: statement `RejectStatement`; statement `RejectStatement`. ";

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
            AfterSummary(output));
    }

    // A second module whose function is verified only by a claim: TRULIC3001,
    // which the system below lowers.
    private const string ClaimOnlySource = """
        module Examples.ClaimOnly

        pure Same(n: Integer): Integer
          verify "is itself" forall (n: Integer) {
            (n) == n
          }
        {
          return n;
        }
        """;

    [Fact]
    public void ALoweredError_DoesNotRejectEveryVariant_SoTheSurvivorStillFailsTheBuild()
    {
        // #1276 sweep: each variant's analysis was judged by the raw
        // severities, so an error the system lowers rejected every variant as
        // ill-typed ("distinguished by analysis") and the survivor below went
        // unreported. Judged as the build is, it is the survivor it is
        // without the second module.
        Write("Weak.trulic", WeakSource);
        Write("ClaimOnly.trulic", ClaimOnlySource);
        Write("mutation-baseline.json", EmptyBaseline);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3001": "warning" } }""");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("WRN TRULIC3001 ClaimOnly.trulic(3,1)", output, StringComparison.Ordinal);
        Assert.Equal(
            "  ERR TRULIC3017 Weak.trulic(10,14): Indistinguishable mutation variant of "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. Z3 found an input that tells it \n"
            + "apart (weightKg = 20): add the row `(20) == 5` to a verify block of `ParcelFee`. Its expected side is read from the code, so check it against the rule first.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s), 0 accepted.\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void ADisprovedSurvivor_FailsTheBuild_AndNamesTheRowThatKillsIt()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        // The console profile is 200 columns wide (CliCommandHarness), so the
        // diagnostic line wraps; the wrap is part of the pin.
        Assert.Equal(
            "  ERR TRULIC3017 Weak.trulic(10,14): Indistinguishable mutation variant of "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. Z3 found an input that tells it \n"
            + "apart (weightKg = 20): add the row `(20) == 5` to a verify block of `ParcelFee`. Its expected side is read from the code, so check it against the rule first.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s), 0 accepted.\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void UpdateBaseline_NeverAcceptsADisprovedSurvivor()
    {
        Write("Weak.trulic", WeakSource);

        var (exit, output) = Compile("--update-baseline");

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat("  ERR TRULIC3017 Weak.trulic(10,14): Indistinguishable mutation variant of "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. Z3 found an input that tells it \n"
            + "apart (weightKg = 20): add the row `(20) == 5` to a verify block of `ParcelFee`. Its expected side is read from the code, so check it against the rule first.\n"
            + $"Mutation baseline written to {BaselinePath}.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s), 0 accepted.\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
        // The declaration stays out of the baseline, so the next build mutates
        // it again rather than taking the survivor as settled.
        Assert.Equal(
            "{\n  \"SchemaVersion\": \"0.3\",\n  \"Catalog\": 2,\n  \"Declarations\": {}\n}\n",
            File.ReadAllText(BaselinePath));
    }

    [Fact]
    public void UpdateBaseline_StoresBothHashes_AndAnUnchangedBuildMutatesNothing()
    {
        Write("Strong.trulic", StrengthenedSource);

        var (writeExit, writeOutput) = Compile("--update-baseline");
        Assert.Equal(0, writeExit);
        Assert.Equal(
            Flat($"Mutation baseline written to {BaselinePath}.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 0 accepted.\n"
            + "Build passed.\n"),
            Flat(AfterSummary(writeOutput)));
        Assert.Equal(
            "{\n  \"SchemaVersion\": \"0.3\",\n  \"Catalog\": 2,\n  \"Declarations\": {\n"
            + "    \"Examples.MutationStrengthened.ParcelFee\": {\n"
            + $"      \"Logic\": \"{StrengthenedLogic}\",\n"
            + $"      \"Rows\": \"{StrengthenedRows}\"\n"
            + "    }\n  }\n}\n",
            File.ReadAllText(BaselinePath));

        var (exit, output) = Compile();
        Assert.Equal(0, exit);
        Assert.Equal(
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 0 accepted.\n"
            + "Build passed.\n",
            AfterSummary(output));
    }

    // An else arm no row takes. The project makes TRULIC3005 a warning, so the
    // build passes and `--update-baseline` may write.
    private static readonly string UntakenArmSource = """
        module Examples.MutationUntakenArm

        pure Step(n: Integer, up: Boolean): Integer
          verify "step" {
            (1, true) == 2
          }
        {
          if (up) {
            return n + 1;
          } else {
            return n - 1;
          }
        }
        """.ReplaceLineEndings("\n");

    /// <summary>
    /// The variant inside the else arm TRULIC3005 names is not mutated (#302),
    /// so no survivor is reported for it, and the written baseline records
    /// nothing for it: the declaration's entry is its two hashes, with no
    /// acceptance, and its rows hash folds in the untaken else arm. Only the then arm's `+` is mutated, and its row kills it.
    /// </summary>
    [Fact]
    public void AVariantOnAnUntakenArm_IsNotMutated_AndTheBaselineRecordsNothingForIt()
    {
        Write("Untaken.trulic", UntakenArmSource);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3005": "warning" } }""");

        var (exit, output) = Compile("--update-baseline");

        Assert.True(exit == 0, output);
        Assert.Contains(
            "  WRN TRULIC3005 Untaken.trulic(10,10): Step: else branch of `if (up)` (line 10) is reached by no verify row",
            output, StringComparison.Ordinal);
        Assert.Equal(
            Flat($"Mutation baseline written to {BaselinePath}.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 0 accepted.\n"
            + "Build passed.\n"),
            Flat(AfterSummary(output)));
        Assert.Equal(
            "{\n  \"SchemaVersion\": \"0.3\",\n  \"Catalog\": 2,\n  \"Declarations\": {\n"
            + "    \"Examples.MutationUntakenArm.Step\": {\n"
            + "      \"Logic\": \"b8e0efcc793c1f00\",\n"
            + "      \"Rows\": \"bbfd99d2c9dfa0bc\"\n"
            + "    }\n  }\n}\n",
            File.ReadAllText(BaselinePath));
    }

    /// <summary>
    /// A declaration measured without the variants of an untaken outcome is
    /// measured again when the set of outcomes TRULIC3005 names for it
    /// changes, though its code and rows do not (review r4438976672): the
    /// project turns TRULIC3005 off, so the else arm is no longer left out,
    /// and its `-` is mutated and survives. The baseline stored both hashes
    /// unchanged, so the declaration was never measured again.
    /// </summary>
    [Fact]
    public void ADeclarationMeasuredWithoutAnUntakenArm_IsMeasuredAgain_WhenTheArmIsNoLongerLeftOut()
    {
        Write("Untaken.trulic", UntakenArmSource);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3005": "warning" } }""");
        var (written, writtenOutput) = Compile("--update-baseline");
        Assert.True(written == 0, writtenOutput);

        Write("trulic.json", """{ "diagnostics": { "TRULIC3005": "none" } }""");
        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat("  ERR TRULIC3017 Untaken.trulic(11,12): Indistinguishable mutation variant of "
            + "'Examples.MutationUntakenArm.Step': `-` -> `+` — no oracle row reaches the edited site (1 row(s) in its oracle). "
            + "Z3 found an input that tells it apart (n = -9223372036854775808, up = false): add a verify row for that input.\n"
            + "Mutation: 2 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s), 0 accepted.\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
    }

    /// <summary>
    /// An edit above a declaration with untaken outcomes moves their lines
    /// but not the outcomes, so the declaration is not measured again (review
    /// N18): the untaken keys enter its rows hash by their line within the
    /// declaration. Hashed at their absolute line, the two comment lines
    /// above `Step` changed its rows hash, and it was mutated again.
    /// </summary>
    [Fact]
    public void AnEditAboveADeclarationWithAnUntakenArm_DoesNotMeasureItAgain()
    {
        Write("Untaken.trulic", UntakenArmSource);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3005": "warning" } }""");
        var (written, writtenOutput) = Compile("--update-baseline");
        Assert.True(written == 0, writtenOutput);
        var stored = File.ReadAllText(BaselinePath);

        Write("Untaken.trulic", UntakenArmSource.Replace(
            "module Examples.MutationUntakenArm\n",
            "module Examples.MutationUntakenArm\n\n// A note.\n// Another.\n",
            StringComparison.Ordinal));
        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Contains(
            "  WRN TRULIC3005 Untaken.trulic(13,10): Step: else branch of `if (up)` (line 13) is reached by no verify row",
            output, StringComparison.Ordinal);
        Assert.Equal(
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 0 accepted.\n"
            + "Build passed.\n",
            AfterSummary(output));
        Assert.Equal(stored, File.ReadAllText(BaselinePath));
    }

    /// <summary>
    /// A comment line inside a declaration with an untaken outcome does not
    /// measure it again either (review N22): an untaken key enters its rows
    /// hash by the decision's place among the declaration's syntax, not by
    /// its line. Counted from the declaration's first line, a comment in the
    /// body above the `if`, or in its verify block, moved the key, and Step
    /// was mutated again.
    /// </summary>
    [Theory]
    [InlineData("{\n  if (up) {", "{\n  // A note.\n  if (up) {", 11)]
    [InlineData("verify \"step\" {\n    (1, true) == 2", "verify \"step\" {\n    // A note.\n    (1, true) == 2", 11)]
    public void ACommentInsideADeclarationWithAnUntakenArm_DoesNotMeasureItAgain(string at, string with, int line)
    {
        Write("Untaken.trulic", UntakenArmSource);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3005": "warning" } }""");
        var (written, writtenOutput) = Compile("--update-baseline");
        Assert.True(written == 0, writtenOutput);
        var stored = File.ReadAllText(BaselinePath);

        var edited = UntakenArmSource.Replace(at, with, StringComparison.Ordinal);
        Assert.NotEqual(UntakenArmSource, edited);
        Write("Untaken.trulic", edited);
        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Contains(
            $"  WRN TRULIC3005 Untaken.trulic({line},10): Step: else branch of `if (up)` (line {line}) is reached by no verify row",
            output, StringComparison.Ordinal);
        Assert.Equal(
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 0 accepted.\n"
            + "Build passed.\n",
            AfterSummary(output));
        Assert.Equal(stored, File.ReadAllText(BaselinePath));
    }

    // The two hashes of StrengthenedSource's ParcelFee, as the baseline stores them.
    private const string StrengthenedLogic = "1ffe730ce36fea5c";
    private const string StrengthenedRows = "ee312d92920b2c4b";

    [Fact]
    public void ANewRow_MutatesTheDeclarationAgain_ThoughItsLogicIsUnchanged()
    {
        Write("Strong.trulic", StrengthenedSource);
        Assert.Equal(0, Compile("--update-baseline").ExitCode);

        // Only the rows move: the Logic Hash is the same, the rows hash is not.
        Write("Strong.trulic", StrengthenedSource.Replace("(10) == 5", "(10) == 5\n    (21) == 12", StringComparison.Ordinal));
        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Equal(
            "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 0 accepted.\n"
            + "Build passed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void ARefusedSurvivor_FailsTheBuild_AndSaysItMayBeAccepted()
    {
        Write("Refused.trulic", RefusedSource);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            RefusedDiagnostic
            + "Add a verify row that pins the edited behavior, or accept it in mutation-baseline.json with a reason \n"
            + "(`trulic compile --update-baseline` records it).\n"
            + "Mutation: 2 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s), 0 accepted.\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void UpdateBaseline_RecordsARefusedSurvivor_WhichFailsUntilItHasAReason()
    {
        Write("Refused.trulic", RefusedSource);

        var (exit, output) = Compile("--update-baseline");

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat($"Mutation baseline written to {BaselinePath}.\n"
            + "Error: the acceptance in mutation-baseline.json of 'Examples.Refused.Cap': `> -> >=` (occurrence 1) has no reason. "
            + "Write why this survivor may stand in its `Reason`.\n"
            + "Mutation: 2 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s), 1 accepted.\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
        // CapError's rows hash is Cap's: Cap's rows construct its error.
        Assert.Equal(
            """
            {
              "SchemaVersion": "0.3",
              "Catalog": 2,
              "Declarations": {
                "Examples.Refused.Cap": {
                  "Logic": "0c3bbc841170c737",
                  "Rows": "f22f231537ed747f",
                  "Accepted": [
                    {
                      "Op": "RelationalSwap",
                      "Edit": "> -> >=",
                      "Occurrence": 1,
                      "Reason": ""
                    }
                  ]
                },
                "Examples.Refused.CapError": {
                  "Logic": "fb2e6d3346e2a60b",
                  "Rows": "f22f231537ed747f"
                }
              }
            }

            """.ReplaceLineEndings("\n"),
            File.ReadAllText(BaselinePath));
    }

    [Fact]
    public void AnAcceptedSurvivor_WithAReason_PassesTheBuild_AndIsCounted()
    {
        Write("Refused.trulic", RefusedSource);
        Compile("--update-baseline");
        GiveTheReason();

        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Equal(
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 1 accepted.\n"
            + "Build passed.\n",
            AfterSummary(output));
    }

    /// <summary>
    /// A baseline an older catalog measured (#755): every declaration is
    /// mutated again, so the new edits meet code the old catalog held as
    /// measured, and an acceptance whose two hashes still match holds through
    /// that build and keeps its reason when the baseline is written again.
    /// </summary>
    [Fact]
    public void ABaselineAnOlderCatalogMeasured_IsMeasuredAgain_AndItsAcceptancesHold()
    {
        Write("Refused.trulic", RefusedSource);
        Compile("--update-baseline");
        GiveTheReason();
        var current = File.ReadAllText(BaselinePath);
        var older = current.Replace("\"SchemaVersion\": \"0.3\",\n  \"Catalog\": 2,", "\"SchemaVersion\": \"0.2\",", StringComparison.Ordinal);
        Assert.NotEqual(current, older);
        File.WriteAllText(BaselinePath, older);

        // A plain build does not write the baseline, so each one measures
        // again and says how to stop it.
        foreach (var _ in new[] { 1, 2 })
        {
            var (exit, output) = Compile();

            Assert.Equal(0, exit);
            Assert.Equal(
                OlderCatalogNote
                + "Mutation: 2 variant(s) from 1 declaration(s) measured again for the catalog with variants "
                + "(against mutation-baseline.json), 1 survivor(s), 1 accepted.\n"
                + "Build passed.\n",
                AfterSummary(output));
            Assert.Equal(older, File.ReadAllText(BaselinePath));
        }

        var (written, _) = Compile("--update-baseline");
        Assert.Equal(0, written);
        Assert.Equal(current, File.ReadAllText(BaselinePath));
    }

    private const string OlderCatalogNote =
        "Note: mutation-baseline.json was measured with mutation catalog 1; this build measures every declaration again with "
        + "catalog 2. `trulic compile --update-baseline` records the new catalog.\n";

    /// <summary>The baseline file at catalog 1, with its acceptances replaced
    /// by <paramref name="accepted"/> for <c>Examples.Refused.Cap</c>.</summary>
    private void WriteCatalog1Baseline(params System.Text.Json.Nodes.JsonObject[] accepted)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(BaselinePath))!.AsObject();
        root["SchemaVersion"] = "0.2";
        root.Remove("Catalog");
        var cap = root["Declarations"]!["Examples.Refused.Cap"]!.AsObject();
        cap.Remove("Accepted");
        if (accepted.Length > 0) cap["Accepted"] = new System.Text.Json.Nodes.JsonArray(accepted);
        File.WriteAllText(BaselinePath, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    [Fact]
    public void ABaselineAnOlderCatalogMeasured_ReportsASurvivorItsUnchangedHashesHid()
    {
        // The older catalog never derived this survivor, so its baseline holds
        // no acceptance for it. The hashes alone would skip the declaration.
        Write("Refused.trulic", RefusedSource);
        Compile("--update-baseline");
        WriteCatalog1Baseline();

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains(RefusedDiagnostic, AfterSummary(output), StringComparison.Ordinal);
    }

    [Fact]
    public void ABaselineAnOlderCatalogMeasured_DoesNotAcceptAStaleAcceptance()
    {
        Write("Refused.trulic", RefusedSource);
        Compile("--update-baseline");
        WriteCatalog1Baseline(
            new System.Text.Json.Nodes.JsonObject
            {
                ["Op"] = "RelationalSwap", ["Edit"] = "> -> >=", ["Occurrence"] = 1, ["Reason"] = "n == 10 is the boundary",
            },
            new System.Text.Json.Nodes.JsonObject
            {
                ["Op"] = "RelationalSwap", ["Edit"] = "< -> <=", ["Occurrence"] = 1, ["Reason"] = "no such edit",
            });

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var after = AfterSummary(output);
        Assert.Contains("stale acceptance in mutation-baseline.json for 'Examples.Refused.Cap': `< -> <=`", after, StringComparison.Ordinal);
        Assert.Contains("1 survivor(s), 1 accepted.", after, StringComparison.Ordinal);
    }

    [Fact]
    public void AChangeToTheDeclarationOrItsRows_VoidsTheAcceptance()
    {
        Write("Refused.trulic", RefusedSource);
        Compile("--update-baseline");
        GiveTheReason();

        // Another row that still leaves n == 10 unprobed: the survivor
        // stands, but the acceptance was pinned to the old rows.
        Write("Refused.trulic", RefusedSource.Replace("(5) == 5", "(5) == 5\n    (7) == 7", StringComparison.Ordinal));
        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            RefusedDiagnostic
                .Replace("(14,7)", "(15,7)", StringComparison.Ordinal)
                .Replace("2 oracle row(s)", "3 oracle row(s)", StringComparison.Ordinal)
            + "Its acceptance in mutation-baseline.json no longer holds, because the declaration or the rows that \n"
            + "judge it changed; `trulic compile --update-baseline` records the survivors again.\n"
            + "Mutation: 2 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s), 0 accepted.\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void TheAcceptanceAWrittenBaselineRecords_IsInTheSameBuildsTrustReport()
    {
        // The docs render after the mutation step, so one build agrees with
        // itself: no second build is needed before the docs can be committed.
        Write("Refused.trulic", RefusedSource);

        Compile("--update-baseline");

        Assert.Equal(
            """
            ## Trust

            | Kind | Declaration | Rests on | Reason |
            |------|-------------|----------|--------|
            | accepted survivor | `Cap` | `RelationalSwap > -> >= #1` | _none stated_ |


            """.ReplaceLineEndings("\n"),
            TrustSection("Examples.Refused"));
    }

    [Fact]
    public void AVoidedAcceptance_IsNotInTheTrustReport()
    {
        Write("Refused.trulic", RefusedSource);
        Compile("--update-baseline");
        GiveTheReason();

        // The acceptance was pinned to the old rows, so the build does not
        // honour it, and the docs do not list it.
        Write("Refused.trulic", RefusedSource.Replace("(5) == 5", "(5) == 5\n    (7) == 7", StringComparison.Ordinal));
        Compile();

        Assert.Equal("## Trust\n\nNo trust entries.\n\n", TrustSection("Examples.Refused"));
    }

    [Fact]
    public void SameNamedOwners_CountBothDeclarationsWithVariants()
    {
        const string source = "module Examples.OwnerCount\nerror Fault { Bad }\n"
            + "type Item: Integer check value > 0 rejects Fault.Bad verify \"alias\" { (1) == 1\n (0) rejects Fault.Bad }\n"
            + "pure Item(n: Integer): Integer verify \"function\" { (1) == 2 } { return n + 1; }\n";
        Write("Count.trulic", Assert.IsType<string>(Trulic.Compiler.Formatting.Formatter.Format(source).Output));
        Write("mutation-baseline.json", EmptyBaseline);
        var (exit, output) = Compile("--update-baseline");
        Assert.Equal(0, exit);
        Assert.Equal(Flat($"Mutation baseline written to {BaselinePath}.\n"
            + "Mutation: 2 variant(s) from 2 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 0 accepted.\nBuild passed.\n"), Flat(AfterSummary(output)));
    }

    [Theory]
    [InlineData("alias", false)]
    [InlineData("alias", true)]
    [InlineData("shape", false)]
    [InlineData("entity", false)]
    public void SameNamedOwner_FailedRowsSkipOnlyTheirDeclaration(string kind, bool failedAlias)
    {
        var type = kind == "alias"
            ? "type Item: Integer check value > 0 rejects Fault.Bad\n verify \"alias\" { (1) == " + (failedAlias ? "2" : "1") + "\n (0) rejects Fault.Bad }\n"
            : kind + " Item { Id: Integer\n check Id > 0 rejects Fault.Bad }\n"
                + "pure Build(n: Integer): Integer rejects Fault verify \"record\" { (1) == 1\n (0) rejects Fault.Bad } { let item = Item { Id: n }; return n; }\n";
        var source = "module Examples.SkipOwner\nerror Fault { Bad }\n" + type
            + "pure Item(flag: Boolean): Integer verify \"function\" { (false) == " + (failedAlias ? "0" : "1") + " } { return 0; }\n";
        Write("Skip.trulic", Assert.IsType<string>(Trulic.Compiler.Formatting.Formatter.Format(source).Output));
        Write("mutation-baseline.json", EmptyBaseline);
        var (exit, output) = Compile();
        Assert.Equal(1, exit);
        var count = failedAlias ? 0 : 1;
        Assert.Equal(Flat($"Mutation: {count} variant(s) from {count} changed declaration(s) with variants (against mutation-baseline.json), "
            + "0 survivor(s), 0 accepted; 1 declaration(s) skipped because their rows failed.\nBuild failed.\n"), Flat(AfterSummary(output)));
        Assert.Equal(EmptyBaseline, File.ReadAllText(BaselinePath));
    }

    [Fact]
    public void ADeclarationWhoseRowsFailed_HasNoAcceptanceInTheTrustReport()
    {
        // An extern's host code can change under an unchanged declaration:
        // its hashes still match the baseline, but its row now fails. The step
        // skips that declaration (Q48), so it does not judge the acceptance.
        Write("Failing.trulic", FailingRowSource);
        var modules = new[] { TrulicParser.Parse(FailingRowSource) };
        var logic = LogicHasher.ComputeTargetHashes(modules)["Examples.FailingRow.Fee"];
        var rows = LogicHasher.ComputeRowHashes(modules)["Examples.FailingRow.Fee"];
        Write("mutation-baseline.json", $$"""
            { "SchemaVersion": "0.3", "Catalog": 2, "Declarations": { "Examples.FailingRow.Fee": {
              "Logic": "{{logic:x16}}", "Rows": "{{rows:x16}}",
              "Accepted": [ { "Op": "RelationalSwap", "Edit": "> -> >=", "Occurrence": 1, "Reason": "the boundary is unobservable" } ]
            } } }
            """);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), "
            + "0 survivor(s), 0 accepted; 1 declaration(s) skipped because their rows failed.\n"
            + "Build failed.\n",
            AfterSummary(output));
        Assert.Equal("## Trust\n\nNo trust entries.\n\n", TrustSection("Examples.FailingRow"));
    }

    [Fact]
    public void ABuildThatSkipsTheMutationStep_ListsNoAcceptance()
    {
        Write("Refused.trulic", RefusedSource);
        Compile("--update-baseline");
        GiveTheReason();

        // The rows change, which voids the acceptance, and the config raises
        // a hint to an error, so the claims run but the step does not, and
        // judges nothing. The docs then cannot say the build honours the
        // acceptance.
        Write("Refused.trulic", RefusedSource.Replace("(5) == 5", "(5) == 5\n    (7) == 7", StringComparison.Ordinal));
        Write("trulic.json", """{ "diagnostics": { "TRULIC6001": "error" } }""");
        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("Mutation analysis skipped: the build has errors.", output, StringComparison.Ordinal);
        Assert.Equal("## Trust\n\nNo trust entries.\n\n", TrustSection("Examples.Refused"));
    }

    [Fact]
    public void AnAcceptanceNoSurvivorNeeds_IsAStaleAcceptanceError()
    {
        Write("Refused.trulic", RefusedSource);
        Compile("--update-baseline");
        GiveTheReason();

        // The boundary row kills the variant the baseline accepted.
        Write("Refused.trulic", RefusedSource.Replace("(5) == 5", "(5) == 5\n    (10) == 10", StringComparison.Ordinal));
        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "Error: stale acceptance in mutation-baseline.json for 'Examples.Refused.Cap': `> -> >=` (occurrence 1) no longer survives. "
            + "Remove it; `trulic compile --update-baseline` drops it.\n"
            + "Mutation: 2 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 0 accepted.\n"
            + "Build failed.\n",
            AfterSummary(output));

        // The next written baseline drops it.
        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        Assert.DoesNotContain("Accepted", File.ReadAllText(BaselinePath), StringComparison.Ordinal);
    }

    // A baseline written while the equivalence check still refused ParcelFee's
    // survivor: both hashes match WeakSource, so the declaration is unchanged
    // and no row runs.
    private const string AcceptedWhileRefusedBaseline = $$"""
        {
          "SchemaVersion": "0.3",
          "Catalog": 2,
          "Declarations": {
            "Examples.MutationUnderConstrained.ParcelFee": {
              "Logic": "{{WeakLogic}}",
              "Rows": "{{WeakRows}}",
              "Accepted": [
                {
                  "Op": "RelationalSwap",
                  "Edit": "> -> >=",
                  "Occurrence": 1,
                  "Reason": "accepted while the equivalence check refused it"
                }
              ]
            }
          }
        }
        """;

    [Fact]
    public void AnAcceptanceTheProverNowDisproves_IsStale_OnAColdBuild()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", AcceptedWhileRefusedBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "Error: stale acceptance in mutation-baseline.json for 'Examples.MutationUnderConstrained.ParcelFee': `> -> >=` (occurrence 1) "
            + "is now disproved, and a disproved survivor is never accepted. Z3 found an \n"
            + "input that tells it apart (weightKg = 20): add the row `(20) == 5` to a verify block of `ParcelFee`. Its expected side is read from the code, so check it against the rule first.\n"
            + "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 0 accepted.\n"
            + "Build failed.\n",
            AfterSummary(output));

        // A written baseline leaves the declaration out, so the next build
        // mutates it and reports the survivor in full.
        Assert.Equal(1, Compile("--update-baseline").ExitCode);
        Assert.Equal(
            "{\n  \"SchemaVersion\": \"0.3\",\n  \"Catalog\": 2,\n  \"Declarations\": {}\n}\n",
            File.ReadAllText(BaselinePath));
    }

    // `>=` -> `>` changes only x == 10, where both branches give 10.
    private const string FloorSource = """
        module Examples.Minimum

        pure AtLeastTen(x: Integer): Integer
          verify "floors at ten" {
            (20) == 20
            (3) == 10
          }
        {
          return if (x >= 10) { x } else { 10 };
        }
        """;

    [Fact]
    public void AnAcceptanceTheProverNowProves_IsStale_AndAWrittenBaselineDropsIt()
    {
        Write("Floor.trulic", FloorSource);
        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        var written = File.ReadAllText(BaselinePath);
        File.WriteAllText(
            BaselinePath,
            written.Replace(
                "\"\n    }\n  }",
                "\",\n      \"Accepted\": [ { \"Op\": \"RelationalSwap\", \"Edit\": \">= -> >\", \"Occurrence\": 1, "
                + "\"Reason\": \"accepted while the equivalence check refused it\" } ]\n    }\n  }",
                StringComparison.Ordinal));

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "Error: stale acceptance in mutation-baseline.json for 'Examples.Minimum.AtLeastTen': `>= -> >` (occurrence 1) is now proved "
            + "equivalent, so no survivor needs it. Remove it; `trulic compile \n"
            + "--update-baseline` drops it.\n"
            + "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 0 accepted.\n"
            + "Build failed.\n",
            AfterSummary(output));

        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        Assert.Equal(written, File.ReadAllText(BaselinePath));
    }

    [Fact]
    public void AWithdrawnAcceptance_LeavesTheResults_AsAFreshMeasurementWould()
    {
        Write("Floor.trulic", FloorSource);
        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        var resultsPath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        var measured = File.ReadAllText(resultsPath);
        // As a prover that refused `>=` -> `>` left both files: the survivor
        // accepted with a reason, and the editor's results listing it.
        File.WriteAllText(
            BaselinePath,
            File.ReadAllText(BaselinePath).Replace(
                "\"\n    }\n  }",
                "\",\n      \"Accepted\": [ { \"Op\": \"RelationalSwap\", \"Edit\": \">= -> >\", \"Occurrence\": 1, "
                + "\"Reason\": \"accepted while the equivalence check refused it\" } ]\n    }\n  }",
                StringComparison.Ordinal));
        File.WriteAllText(
            resultsPath,
            measured.Replace(
                "\"Equivalent\": 1,\n      \"Survivors\": []",
                "\"Equivalent\": 0,\n      \"Survivors\": [ { \"Op\": \"RelationalSwap\", \"Edit\": \">= -> >\", \"Occurrence\": 1, "
                + "\"Verdict\": \"Refused\", \"Witness\": null, \"Row\": null, \"Accepted\": true } ]",
                StringComparison.Ordinal));
        Assert.NotEqual(measured, File.ReadAllText(resultsPath));

        // The prover now proves the variant equivalent, so the written
        // baseline drops the acceptance, and the declaration, unchanged, is
        // not mutated again: the results must not keep the accepted survivor.
        Assert.Equal(0, Compile("--update-baseline").ExitCode);

        Assert.Equal(measured, File.ReadAllText(resultsPath));
    }

    [Fact]
    public void TheBuildRecordsItsResults_ForTheEditor()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", EmptyBaseline);

        Compile();

        Assert.Equal(
            "{\n  \"SchemaVersion\": \"1\",\n  \"Declarations\": {\n"
            + "    \"Examples.MutationUnderConstrained.ParcelFee\": {\n"
            + $"      \"Logic\": \"{WeakLogic}\",\n"
            + $"      \"Rows\": \"{WeakRows}\",\n"
            + "      \"Variants\": 1,\n      \"Killed\": 0,\n      \"Equivalent\": 0,\n"
            + "      \"Survivors\": [\n        {\n"
            + "          \"Op\": \"RelationalSwap\",\n"
            + "          \"Edit\": \"> -> >=\",\n          \"Occurrence\": 1,\n"
            + "          \"Verdict\": \"Disproved\",\n          \"Witness\": \"weightKg = 20\",\n"
            + "          \"Row\": \"(20) == 5\",\n          \"Accepted\": false,\n"
            + "          \"Severity\": \"Error\",\n"
            + "          \"Message\": \"Indistinguishable mutation variant of 'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — "
            + "2 oracle row(s) ran and passed. Z3 found an input that tells it apart (weightKg = 20): add the row `(20) == 5` to a verify block "
            + "of `ParcelFee`. Its expected side is read from the code, so check it against the rule first.\"\n"
            + "        }\n      ]\n"
            + "    }\n  }\n}\n",
            File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
    }

    // ParcelFee's logic is StrengthenedSource's; only the rows differ.
    private const string WeakLogic = StrengthenedLogic;
    private const string WeakRows = "ce8c697f13d5179a";

    private void GiveTheReason() =>
        File.WriteAllText(
            BaselinePath,
            File.ReadAllText(BaselinePath).Replace(
                "\"Reason\": \"\"",
                "\"Reason\": \"n == 10 is the documented boundary; it is covered by the cap rule's own row in Pricing\"",
                StringComparison.Ordinal));

    [Fact]
    public void Trulic3017_DemotedToWarning_DoesNotFailTheBuild()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", EmptyBaseline);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3017": "warning" } }""");

        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Contains("WRN TRULIC3017 Weak.trulic(10,14)", output, StringComparison.Ordinal);
        Assert.EndsWith("1 survivor(s), 0 accepted.\nBuild passed.\n", AfterSummary(output), StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateBaseline_UnderADemotedTrulic3017_StillLeavesADisprovedSurvivorOut()
    {
        // The baseline does not depend on the severity: a written Logic Hash
        // would stop the declaration being mutated under any later config.
        Write("Weak.trulic", WeakSource);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3017": "warning" } }""");
        var (updateExit, _) = Compile("--update-baseline");
        var written = File.ReadAllText(BaselinePath);
        Write("trulic.json", "{}");

        var (exit, output) = Compile();

        Assert.Equal(0, updateExit);
        Assert.Equal("{\n  \"SchemaVersion\": \"0.3\",\n  \"Catalog\": 2,\n  \"Declarations\": {}\n}\n", written);
        Assert.Equal(1, exit);
        Assert.Equal(
            "  ERR TRULIC3017 Weak.trulic(10,14): Indistinguishable mutation variant of "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. Z3 found an input that tells it \n"
            + "apart (weightKg = 20): add the row `(20) == 5` to a verify block of `ParcelFee`. Its expected side is read from the code, so check it against the rule first.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s), 0 accepted.\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void UpdateBaseline_UnderADemotedTrulic3017_StillRecordsARefusedSurvivor()
    {
        Write("Refused.trulic", RefusedSource);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3017": "none" } }""");
        Compile("--update-baseline");
        Write("trulic.json", "{}");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "Error: the acceptance in mutation-baseline.json of 'Examples.Refused.Cap': `> -> >=` (occurrence 1) has no reason. "
            + "Write why this survivor may stand in its `Reason`.\n"
            + "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 1 accepted.\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void AVoidedAcceptance_RecordedAgain_KeepsNoReason_AndTheErrorNamesTheOldOne()
    {
        Write("Refused.trulic", RefusedSource);
        Compile("--update-baseline");
        GiveTheReason();
        Write("Refused.trulic", RefusedSource.Replace("(5) == 5", "(5) == 5\n    (7) == 7", StringComparison.Ordinal));

        var (exit, output) = Compile("--update-baseline");

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat($"Mutation baseline written to {BaselinePath}.\n"
            + "Error: the acceptance in mutation-baseline.json of 'Examples.Refused.Cap': `> -> >=` (occurrence 1) has no reason. "
            + "It was accepted before the declaration changed, because \"n == 10 is the documented \n"
            + "boundary; it is covered by the cap rule's own row in Pricing\". Write why it may still stand in its `Reason`.\n"
            + "Mutation: 2 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s), 1 accepted.\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
        Assert.Contains("\"Reason\": \"\"", File.ReadAllText(BaselinePath), StringComparison.Ordinal);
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
            "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s), 0 accepted.\n"
            + "Build passed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void MalformedBaseline_FailsTheBuild()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", "not a baseline");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat($"Error: {BaselinePath} is not a readable mutation baseline. "
            + "`trulic compile --update-baseline` rewrites it.\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
    }

    [Fact]
    public void ASchema01Baseline_FailsTheBuild_AndSaysWhy()
    {
        // The B2 file stored Logic Hashes only, and took every survivor of an
        // unchanged declaration as settled without a reason.
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", """{ "SchemaVersion": "0.1", "Declarations": { } }""");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat($"Error: {BaselinePath} is a schema 0.1 baseline, which stores no rows hash and no accepted survivors. `trulic compile "
            + "\n--update-baseline` rewrites it.\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
    }

    [Fact]
    public void BaselineWithAMalformedHash_IsAMalformedBaseline()
    {
        // Valid JSON and schema version, but not a 16-hex hash: gating
        // against it would misread the declaration as changed.
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", """
            { "SchemaVersion": "0.3", "Catalog": 2, "Declarations": { "Examples.MutationUnderConstrained.ParcelFee": { "Logic": "not-a-hash", "Rows": "0000000000000000" } } }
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
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s), 0 accepted.\n"
            + "Build failed.\n",
            AfterSummary(output));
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
            "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s), 0 accepted; "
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
            "Error: mutation-baseline.json not written: the build fails, so its hashes would record "
            + "logic no passing row measured.\n"
            + "Build failed.\n",
            AfterSummary(output));
        Assert.False(File.Exists(BaselinePath));
    }

    [Fact]
    public void UpdateBaseline_IsRefusedWhenARowFails_EvenOutsideFailOn()
    {
        // An empty failing set passes the build, but the failing row still
        // measured nothing: the baseline would accept the logic it judges.
        // A failed row takes no outcome, so TRULIC3005 names both sides of
        // the `if`; as a warning it leaves the build to the failing set.
        Write("trulic.json", """{ "verify": { "failOn": [] }, "diagnostics": { "TRULIC3005": "warning" } }""");
        Write("Failing.trulic", FailingRowSource);

        var (exit, output) = Compile("--update-baseline");

        Assert.Equal(1, exit);
        Assert.Equal(
            "Error: mutation-baseline.json not written: 1 verify row(s) failed or did not run, so its hashes "
            + "would record logic no passing row measured, whatever verify.failOn says.\n"
            + "Build failed (1 failed excluded by verify.failOn — see the rows above).\n",
            AfterSummary(output));
        Assert.False(File.Exists(BaselinePath));
    }

    [Theory]
    [InlineData("warning", 0)]
    [InlineData("error", 1)]
    [InlineData("none", 0)]
    public void SampledEquivalence_UsesEffectiveTRULIC3006Severity(string severity, int expectedExit)
    {
        Write("trulic.json", "{ \"diagnostics\": { \"TRULIC3006\": \"" + severity + "\" } }");
        Write("Sample.trulic", """
            module Probe.SampledGate
            pure Adjust(n: Decimal): Decimal
              verify "quotient" {
                (0.0) == 0.0
                (3.0) == 1.0
              }
            { return (n + 0.0) / 3.0; }
            """);
        var result = Compile("--update-baseline");
        Assert.Equal(expectedExit, result.ExitCode);
        var diagnostic = severity == "none" ? "" : $"  {(severity == "error" ? "ERR" : "WRN")} TRULIC3006 Sample.trulic(7,11): Sampled mutation equivalence of 'Probe.SampledGate.Adjust': equivalent on 1000 sampled inputs; seed 1285.\n";
        var measured = severity == "error" ? "declaration(s) measured for TRULIC3006 severity" : "changed declaration(s)";
        var verdict = expectedExit == 0 ? "Build passed.\n" : "Build failed.\n";
        var summary = $"Mutation: 2 variant(s) from 1 {measured} with variants (against mutation-baseline.json), 0 survivor(s), 0 accepted.\n";
        Assert.Equal(diagnostic + $"Mutation baseline written to {Path.Combine("ROOT", "mutation-baseline.json")}.\n" + summary + verdict,
            AfterSummary(result.Output).Replace(_dir, "ROOT", StringComparison.Ordinal));
        if (severity == "error")
        {
            var unchanged = Compile();
            Assert.Equal(1, unchanged.ExitCode);
            Assert.Equal(diagnostic + summary + verdict, AfterSummary(unchanged.Output));
        }
    }

    [Fact]
    public void SampledCounterexample_LeavesExpectedSideBlankInTRULIC3017()
    {
        Write("Sample.trulic", """
            module Probe.SampledWitness
            pure Grade(n: Decimal): Decimal
              verify "sides" {
                (3.0) == 1.0
                (20.0) == 5.0
              }
            { return if (n < 10.0) { n / 3.0 } else { n / 4.0 }; }
            """);
        Write("mutation-baseline.json", EmptyBaseline);
        var result = Compile();
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            "  ERR TRULIC3017 Sample.trulic(7,14): Indistinguishable mutation variant of 'Probe.SampledWitness.Grade': `<` -> `<=` \u2014 2 oracle row(s) ran and passed. Sampling found an input that tells it apart (n =\n"
            + "10.0): add the row `(10.0) == ___` to a verify block of `Grade` and fill its expected side from the rule.\n"
            + "Mutation: 3 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s), 0 accepted.\nBuild failed.\n",
            AfterSummary(result.Output));
    }
}
