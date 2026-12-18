using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Spectre.Console;
using Spectre.Console.Testing;
using Trulic.Cli.Build;
using Trulic.Cli.Commands;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The mutation step of <c>trulic compile</c> (ADR-0019) measures declarations
/// even without <c>mutation-baseline.json</c>. A declaration needs matching,
/// complete evidence from the current producer to reuse verdicts. A surviving
/// public variant reports TRULIC3017 and names a distinguishing row when one
/// can be written. The output pins cover the mutation step and verdict after
/// the build summary.
/// </summary>
[Collection("CliConsole")]
public sealed class MutationGateTests : IDisposable
{
    [Fact]
    public void OutcomeResourceLoss_DoesNotSkipChangedCheckedDeclaration()
    {
        Write("trulic.json", """{ "verify": { "failOn": ["failed"] } }""");
        Write("Probe.trulic", """
            module Probe
            error NotFine { Coarse }
            type Fine: Rational
              check value rounded Floor to 2000 == value rejects NotFine.Coarse
              verify "fine" {
                (1) == 1
                (1 / 3) rejects NotFine.Coarse
              }
            """);
        var (exit, output) = Compile("--update-baseline");
        var reportPath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        Assert.True(File.Exists(reportPath), output);
        using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(reportPath));
        var declaration = report.RootElement.GetProperty("Declarations").GetProperty("Probe.Fine");
        Assert.Equal(5, declaration.GetProperty("Variants").GetInt32());
        Assert.Equal(5, declaration.GetProperty("Details").GetArrayLength());
        Assert.Equal(declaration.GetProperty("Survivors").GetArrayLength() > 0 ? 1 : 0, exit);
        Assert.DoesNotContain("skipped because their rows failed", output, StringComparison.Ordinal);
        Assert.DoesNotContain("verify row(s) failed or did not run", output, StringComparison.Ordinal);
    }

    private const string EmptyBaseline = """{ "SchemaVersion": "0.5", "Catalog": 9, "Declarations": { } }""";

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

    /// <summary>The plan line the mutation step prints before it measures,
    /// or nothing when it measures no variant.</summary>
    private static string Plan(int variants, int declarations = 1) =>
        variants == 0 ? "" : $"Mutation: measuring {variants} variant(s) in {declarations} declaration(s).\n";

    /// <summary>The lines after the build's summary table. By default, keep
    /// only the mutation step and the verdict.</summary>
    private string AfterSummary(string output, bool includeDocs = false)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var table = lines.FindLastIndex(l => l.StartsWith('╰'));
        Assert.True(table >= 0, $"no summary table in:\n{output}");
        if (includeDocs)
            return string.Join("\n", lines.Skip(table + 1));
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
        System.Text.RegularExpressions.Regex.Replace(text, @"[ \t]*\r?\n[ \t]*", " ");

    private string SurvivorDiagnostic(string output, string subject, string? mutation = null)
    {
        var flat = Flat(AfterSummary(output));
        var subjectAt = flat.IndexOf($"'{subject}'", StringComparison.Ordinal);
        Assert.True(subjectAt >= 0, $"no survivor for {subject} in:\n{output}");
        var anchor = mutation is null ? subjectAt : flat.IndexOf(mutation, subjectAt, StringComparison.Ordinal);
        Assert.True(anchor >= 0, $"no {mutation} survivor for {subject} in:\n{output}");
        var start = flat.LastIndexOf("ERR TRULIC3017 ", anchor, StringComparison.Ordinal);
        Assert.True(start >= 0, $"no TRULIC3017 before {subject} in:\n{output}");
        var nextDiagnostic = flat.IndexOf("ERR TRULIC", anchor + 1, StringComparison.Ordinal);
        var summary = flat.IndexOf("Mutation:", anchor, StringComparison.Ordinal);
        var end = nextDiagnostic >= 0 && nextDiagnostic < summary ? nextDiagnostic : summary;
        Assert.True(end > start, $"no end to the survivor for {subject} in:\n{output}");
        return flat[start..end].TrimEnd();
    }

    private static string Spaceless(string text) => Flat(text).Replace(" ", "", StringComparison.Ordinal);

    private const string WeakSource = """
        module Examples.MutationUnderConstrained

        /// Flat shipping fee: parcels over 20 kg pay the bulk rate.
        pure ParcelFee(weightKg: Integer): Integer
          verify "Bulk and standard rates" {
            (30) == 12
            (10) == 5
          }
        {
          return weightKg > 20 ? 12 : 5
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
          return weightKg > 20 ? 12 : 5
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
          return w.Balance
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
          return weightKg > 20 ? 12 : 5
        }
        """;

    // A survivor the equivalence check refuses: the body reads the Text
    // projection of a list, which the Core-IR evaluator does not run, and no row probes n == 10.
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
          let shown = [n].Text
          if (n > 10) {
            reject CapError.TooBig
          }
          return n
        }
        """;

    [Fact]
    public void ARefusedSurvivor_RemainsAnErrorOnAnUnchangedBuild()
    {
        Write("Refused.trulic", RefusedSource);
        var initial = Compile("--update-baseline");
        Assert.Equal(1, initial.ExitCode);
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(BaselinePath));
        var variants = json.RootElement.GetProperty("Declarations").GetProperty("Examples.Refused.Cap").GetProperty("Variants").EnumerateArray().ToArray();
        Assert.Equal(2, variants.Length);
        var removedGuard = Assert.Single(variants, variant => variant.GetProperty("Op").GetString() == "GuardDeletion");
        Assert.Equal("DistinguishedByAnalysis", removedGuard.GetProperty("Verdict").GetString());
        var survivor = Assert.Single(variants, variant => variant.GetProperty("Op").GetString() == "RelationalSwap");
        Assert.Equal("Indistinguishable", survivor.GetProperty("Verdict").GetString());
        Assert.Equal("Refused", survivor.GetProperty("Equivalence").GetString());
        var warm = Compile();
        Assert.Equal(1, warm.ExitCode);
        Assert.Equal(
            "ERR TRULIC3017 Refused.trulic(15,7): Indistinguishable mutation variant of 'Examples.Refused.Cap': `>` -> `>=` — "
            + "2 oracle row(s) ran and passed. The equivalence check refused: TRULIC3006 — equivalence interpreter cannot compare: "
            + "the Text projection of a TrulicList`1 at line 14, column 15. Add a verify row that pins the intended outcome.",
            SurvivorDiagnostic(warm.Output, "Examples.Refused.Cap"));
        Assert.Contains("Mutation: 0 variant(s) from 0 changed declaration(s)", warm.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("accept it", warm.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void NoBaseline_AnUnderConstrainedRuleFailsAndNamesTheRow()
    {
        Write("Fee.trulic", """
            module Probe.Fee

            pure ParcelFee(weightKg: Integer): Integer
              verify "fees" {
                (10) == 5
                (30) == 9
              }
            {
              if (weightKg > 20) {
                return 9
              }
              return 5
            }
            """);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "Mutation: measuring 2 variant(s) in 1 declaration(s). "
            + "ERR TRULIC3017 Fee.trulic(9,7): Indistinguishable mutation variant of "
            + "'Probe.Fee.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. An input tells it apart "
            + "(weightKg = 20): add the row `(20) == 5` to a verify block of `ParcelFee`. Its expected side is read from the code, so check it against the rule first. "
            + "Mutation: 2 variant(s) from 1 changed declaration(s) with variants (use --update-baseline to record a baseline), 1 survivor(s). "
            + "Build failed. ",
            Flat(AfterSummary(output)));
        Assert.False(File.Exists(BaselinePath));
    }

    /// <summary>Cancels the build as the step starts to run the variants the evaluator did not run in their
    /// preparation, as Ctrl+C does, and records each Execute phase it sees.</summary>
    private sealed class CancelAtFirstRun(CancellationTokenSource? cancellation) : IMutationProgress
    {
        public List<(int Items, int Cached)> Executes { get; } = [];

        public int Planned { get; private set; }

        void IMutationProgress.Planned(IReadOnlyList<MutationVariant> variants) => Planned = variants.Count;

        public void PhaseStarted(MutationPhase phase, int items, int cached)
        {
            if (phase != MutationPhase.Execute) return;
            lock (Executes) Executes.Add((items, cached));
            cancellation?.Cancel();
        }

        public void Advanced(MutationPhase phase) { }

        public void Assessed(MutationVariantResult result, TimeSpan spent) { }
    }

    [Fact]
    public void ABuildCancelledWhileItMeasures_KeepsItsResultsAndBaseline_AndTheNextBuildReusesTheFinishedRuns()
    {
        const string fee = """
            module Probe.CancelledFee

            pure Fee(weightKg: Integer, express: Boolean): Integer
              verify "fees" {
                (30, false) == 12
                (10, false) == 5
                (10, true) == 8
              }
            {
              let base = weightKg > 20 ? 12 : 5
              return express ? base + 3 : base
            }
            """;
        Write("Fee.trulic", fee);
        Compile("--update-baseline");
        // New logic, so the step measures the declaration again.
        Write("Fee.trulic", fee.Replace("base + 3", "base + 4", StringComparison.Ordinal).Replace("(10, true) == 8", "(10, true) == 9", StringComparison.Ordinal));
        var results = Path.Combine(_dir, ".trulic", "mutation-results.json");
        var resultsBefore = File.ReadAllBytes(results);
        var baselineBefore = File.ReadAllBytes(BaselinePath);

        using var cancellation = new CancellationTokenSource();
        var cancelled = new CancelAtFirstRun(cancellation);
        int exit;
        string output;
        using (MutationGate.Observe(cancelled))
            (exit, output, _) = CliCommandHarness.RunCapturingStreamsIn<CompileCommand>(_dir, "compile", ["--update-baseline"], cancellation.Token);
        var resultsAfter = File.ReadAllBytes(results);
        var baselineAfter = File.ReadAllBytes(BaselinePath);
        var snapshotLeft = File.Exists(Path.Combine(_dir, MutationProgressFile.RelativePath));
        var next = new CancelAtFirstRun(null);
        using (MutationGate.Observe(next))
            Compile("--update-baseline");

        Assert.Equal(CompileCommand.CancelledExitCode, exit);
        var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        Assert.Equal("Build cancelled.", lines[^1]);
        Assert.Matches(
            $@"^Mutation cancelled while (running|assessing) \d+/\d+ variant\(s\); \d+ of {cancelled.Planned} variant\(s\) assessed( \(.*\))?\. "
            + @"The outcome cache keeps the finished runs it can key for the next build\.$",
            lines[^2]);
        Assert.Equal(resultsBefore, resultsAfter);
        Assert.Equal(baselineBefore, baselineAfter);
        // The same build, not cancelled, does change both files.
        Assert.NotEqual(resultsBefore, File.ReadAllBytes(results));
        Assert.NotEqual(baselineBefore, File.ReadAllBytes(BaselinePath));
        Assert.False(snapshotLeft);
        var (items, cached) = Assert.Single(next.Executes);
        Assert.True(cached >= 1, $"the next build reran every variant: {items} run, {cached} cached");
        Assert.True(cancelled.Planned > 1, "the fixture needs more than one variant");
        Assert.Equal(cancelled.Planned, next.Planned);
        Assert.True(items + cached <= next.Planned);
    }

    [Fact]
    public void NoBaseline_AFullyConstrainedRulePassesAndRecordsEvidence()
    {
        Write("Strong.trulic", StrengthenedSource);

        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Equal(
            Plan(1)
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (use --update-baseline to record a baseline), 0 survivor(s).\n"
            + "Build passed.\n",
            AfterSummary(output));
        using var report = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
        var declaration = report.RootElement.GetProperty("Declarations").GetProperty("Examples.MutationStrengthened.ParcelFee");
        Assert.Equal(1, declaration.GetProperty("Variants").GetInt32());
        Assert.Equal(0, declaration.GetProperty("Survivors").GetArrayLength());
        Assert.False(File.Exists(BaselinePath));
    }

    [Fact]
    public void EmptyBaseline_ChangesOnlyTheSummaryHint()
    {
        Write("Weak.trulic", WeakSource);

        var missing = Compile();
        // The first build's local results are not evidence without a baseline.
        var again = Compile();
        Write("mutation-baseline.json", EmptyBaseline);
        var empty = Compile();

        Assert.Equal(empty.ExitCode, missing.ExitCode);
        var missingLines = AfterSummary(missing.Output, includeDocs: true).Split('\n');
        Assert.Equal(missingLines, AfterSummary(again.Output, includeDocs: true).Split('\n'));
        var emptyLines = AfterSummary(empty.Output, includeDocs: true).Split('\n');
        Assert.Equal(
            "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (use --update-baseline to record a baseline), 1 survivor(s).",
            Assert.Single(missingLines, IsSummary));
        Assert.Equal(
            "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s).",
            Assert.Single(emptyLines, IsSummary));
        Assert.Equal(emptyLines.Where(line => !IsSummary(line)), missingLines.Where(line => !IsSummary(line)));
        Assert.Single(emptyLines, line => line + "\n" == Plan(1));

        static bool IsSummary(string line) => line.StartsWith("Mutation:", StringComparison.Ordinal)
            && line.Contains(" with variants", StringComparison.Ordinal);
    }

    [Fact]
    public void NoBaseline_AFailingBuild_OmitsTheUpdateBaselineHint()
    {
        // An untaken outcome fails the build, so --update-baseline would refuse.
        Write("a.trulic", Assert.IsType<string>(Trulic.Compiler.Formatting.Formatter.Format("""
            module M

            type Item: Integer
                check value > 0 rejects Bad("positive")
                verify "positive" {
                    (1) == 1
                }

            """).Output));

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC3005", output, StringComparison.Ordinal);
        var mutation = AfterSummary(output).Split('\n').Where(line => line.StartsWith("Mutation:", StringComparison.Ordinal));
        Assert.Equal(
            [Plan(2).TrimEnd('\n'), "Mutation: 2 variant(s) from 1 changed declaration(s) with variants, 2 survivor(s)."],
            mutation);
    }

    [Fact]
    public void ARunWithoutModules_FailsTheMutationGate()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", EmptyBaseline);
        var system = Assert.IsType<TrulicRoot>(TrulicRoot.Find(_dir));
        Assert.False(system.HasErrors);
        var original = AnsiConsole.Console;
        var console = new TestConsole();
        AnsiConsole.Console = console;
        try
        {
            var result = MutationGate.Run(system, new VerifyRun([], []), updateBaseline: false,
                hasErrorDiagnostics: false, hasFailingStates: false, default);
            Assert.Equal(1, result.Errors);
            Assert.Null(result.Evidence);
            Assert.Equal("Error: mutation analysis could not run: baseline run carries no modules.\n",
                console.Output.ReplaceLineEndings("\n"));
        }
        finally
        {
            AnsiConsole.Console = original;
        }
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
          return n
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
            "Cross-check: the run confirmed 1 of 1 Z3 answer(s).\n"
            + Plan(1)
            + "  ERR TRULIC3017 Weak.trulic(10,10): Indistinguishable mutation variant of "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. An input tells it apart \n"
            + "(weightKg = 20): add the row `(20) == 5` to a verify block of `ParcelFee`. Its expected side is read from the code, so check it against the rule first.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s).\n"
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
            Plan(1)
            + "  ERR TRULIC3017 Weak.trulic(10,10): Indistinguishable mutation variant of "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. An input tells it apart \n"
            + "(weightKg = 20): add the row `(20) == 5` to a verify block of `ParcelFee`. Its expected side is read from the code, so check it against the rule first.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s).\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void ACheckOperandDrop_RendersTheRemovalAndItsAliasRow()
    {
        Write("Percentage.trulic", """
            module Probe.PercentageDrop

            type Percentage: Decimal
              check value >= 0.0 && value <= 1.0 rejects InvalidPercentage
              verify "range" {
                (-0.1) rejects InvalidPercentage
                (0.0) == 0.0
                (1.0) == 1.0
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat(Plan(5) + "  ERR TRULIC3017 Percentage.trulic(4,9): Indistinguishable mutation variant of 'Probe.PercentageDrop.Percentage': "
                + "drop `&& value <= 1.0` from its check — 3 oracle row(s) ran and passed. An input tells it apart "
                + "(value = 1.1): add the row `(1.1) rejects InvalidPercentage` to a verify block of `Percentage`. Its expected side is read "
                + "from the code, so check it against the rule first. If the rule should accept that input, delete the operand instead.\n"
                + "Mutation: 5 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s).\n"
                + "Build failed.\n"),
            Flat(AfterSummary(output)));
    }

    [Fact]
    public void CheckOperandDrop_GuidanceNamesAlternativesAndParenthesizesNestedOperands()
    {
        Write("trulic.json", """{ "diagnostics": { "TRULIC3022": "warning" } }""");
        const string source = """
            module Probe.OperandGuidance

            type Big: Integer
              check value > 0 || value > 10 rejects InvalidBig
              verify "big" {
                (11) == 11
                (0) rejects InvalidBig
              }

            type Choice: Integer
              check (value == 1 || value == 2) && value < 3 rejects InvalidChoice
              verify "choice" {
                (1) == 1
                (2) == 2
                (3) rejects InvalidChoice
              }

            type Small: Integer
              check !(value > 10 && value > 0) rejects InvalidSmall
              verify "small" {
                (0) == 0
                (11) rejects InvalidSmall
              }
            """;
        Write("Guidance.trulic", source);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("If the rule should reject that input with InvalidBig, delete the alternative instead.", Flat(output),
            StringComparison.Ordinal);
        Assert.Contains("drop `(value == 1 || value == 2) &&` from its check", Flat(output), StringComparison.Ordinal);
        Assert.Matches("drop `value > 10 &&` from its check.*"
            + "If the rule should reject that input with InvalidSmall, delete the operand instead\\.", Flat(output));
        var smallDiag = SurvivorDiagnostic(output, "Probe.OperandGuidance.Small", "drop `value > 10 &&`");
        var smallMatch = System.Text.RegularExpressions.Regex.Match(
            smallDiag,
            @"^ERR TRULIC3017 Guidance\.trulic\(19,11\): Indistinguishable mutation variant of 'Probe\.OperandGuidance\.Small': drop `value > 10 &&` from its check — 2 oracle row\(s\) ran and passed\. An input tells it apart \(value = (-?\d+)\): add the row `\(\1\) == \1` to a verify block of `Small`\. Its expected side is read from the code, so check it against the rule first\. If the rule should reject that input with InvalidSmall, delete the operand instead\.$");
        Assert.True(smallMatch.Success, $"Unexpected diagnostic:\n{smallDiag}");
        var smallWitness = long.Parse(smallMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(smallWitness >= 0 && smallWitness <= 10, $"Expected 0 <= witness <= 10, got {smallWitness}");

        Write("Guidance.trulic", source.Replace("(11) rejects InvalidSmall",
            $"({smallWitness}) == {smallWitness}\n    (11) rejects InvalidSmall", StringComparison.Ordinal));
        var killed = Compile();
        Assert.DoesNotContain("skipped because their rows failed", killed.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("'Probe.OperandGuidance.Small': drop `value > 10 &&`", Flat(killed.Output), StringComparison.Ordinal);
    }

    [Fact]
    public void ACheckOperandDrop_MaskedByACalleeDoesNotSuggestThePassingRow()
    {
        Write("Masked.trulic", """
            module Probe.MaskedOperand

            error BoundsError { Crossed }

            pure Clamp(value: Integer, lo: Integer, hi: Integer): Integer
              rejects BoundsError
              check lo <= hi rejects BoundsError.Crossed
              verify "bounds" {
                (0, 1, 0) rejects BoundsError.Crossed
                (0, 0, 1) == 0
              }
            { return value }

            pure Bounded(raw: Integer, lo: Integer, hi: Integer): Integer
              rejects BoundsError
              check lo <= hi rejects BoundsError.Crossed
              verify "bounds" {
                (0, 1, 0) rejects BoundsError.Crossed
                (0, 0, 1) == 0
              }
            { return Clamp(raw, lo, hi) }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("Whole-subject sampling compared 1000 input(s) and found no outcome difference", Flat(output), StringComparison.Ordinal);
        Assert.DoesNotContain("add the row `(0, 1, 0) rejects BoundsError.Crossed`", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ACheckOperandDrop_PartiallyMaskedByACalleeSuggestsTheKillingBoundaryRow()
    {
        const string source = """
            module Probe.Cap

            error CapError { TooBig }

            pure Inner(n: Integer): Integer
              rejects CapError
              check n <= 101 rejects CapError.TooBig
              verify "cap" {
                (101) == 101
                (102) rejects CapError.TooBig
              }
            { return n }

            pure Outer(n: Integer): Integer
              rejects CapError
              check n <= 100 rejects CapError.TooBig
              verify "cap" {
                (100) == 100
                (1000) rejects CapError.TooBig
              }
            { return Inner(n) }
            """;
        Write("Cap.trulic", source);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("add the row `(101) rejects CapError.TooBig`", Flat(output), StringComparison.Ordinal);
        Assert.DoesNotContain("repeats a rejection that a later step makes the same way", output, StringComparison.Ordinal);
        Assert.Matches(
            @"^ERR TRULIC3017 Cap\.trulic\(16,9\): Indistinguishable mutation variant of 'Probe\.Cap\.Outer': "
            + @"drop `n <= 100` from its check — 2 oracle row\(s\) ran and passed\. (An input tells it apart|Sampling found an input that tells it apart) "
            + @"\(n = 101\): add the row `\(101\) rejects CapError\.TooBig` to a verify block of `Outer`\. Its expected side is read "
            + @"from the code, so check it against the rule first\. If the rule should accept that input, delete the check instead\.$",
            SurvivorDiagnostic(output, "Probe.Cap.Outer"));

        Write("Cap.trulic", source.Replace("(1000) rejects CapError.TooBig",
            "(101) rejects CapError.TooBig\n    (1000) rejects CapError.TooBig", StringComparison.Ordinal));
        var killed = Compile();
        Assert.DoesNotContain("skipped because their rows failed", killed.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("'Probe.Cap.Outer': drop `n <= 100`", Flat(killed.Output), StringComparison.Ordinal);
    }

    [Fact]
    public void ACheckOperandDrop_PartiallyMaskedByALaterBoundSuggestsTheKillingBoundaryRow()
    {
        const string source = """
            module Probe.Partial

            error E { Bad }

            pure Bar(n: Integer): Integer
              rejects E
              check n <= 1000 rejects E.Bad
              verify "bar" {
                (0) == 0
                (1001) rejects E.Bad
              }
            { return n }

            pure Foo(n: Integer): Integer
              rejects E
              check n >= 0 && n <= 100 rejects E.Bad
              verify "foo" {
                (-1) rejects E.Bad
                (0) == 0
                (5) == 5
                (100) == 100
              }
            { return Bar(n) }
            """;
        Write("Partial.trulic", source);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.DoesNotContain("repeats a rejection that a later step makes the same way", output, StringComparison.Ordinal);
        var partialDiag = SurvivorDiagnostic(output, "Probe.Partial.Foo", "drop `&& n <= 100`");
        var partialMatch = System.Text.RegularExpressions.Regex.Match(
            partialDiag,
            @"^ERR TRULIC3017 Partial\.trulic\(16,9\): Indistinguishable mutation variant of 'Probe\.Partial\.Foo': "
            + @"drop `&& n <= 100` from its check — 4 oracle row\(s\) ran and passed\. (An input tells it apart|Sampling found an input that tells it apart) "
            + @"\(n = (-?\d+)\): add the row `\(\2\) rejects E\.Bad` to a verify block of `Foo`\. Its expected side is read from the code, so "
            + @"check it against the rule first\. If the rule should accept that input, delete the operand instead\.$");
        Assert.True(partialMatch.Success, $"Unexpected diagnostic:\n{partialDiag}");
        var partialWitness = long.Parse(partialMatch.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(partialWitness > 100 && partialWitness <= 1000, $"Expected 100 < witness <= 1000, got {partialWitness}");

        Write("Partial.trulic", source.Replace("(100) == 100",
            $"(100) == 100\n    ({partialWitness}) rejects E.Bad", StringComparison.Ordinal));
        var killed = Compile();
        Assert.DoesNotContain("skipped because their rows failed", killed.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("'Probe.Partial.Foo': drop `&& n <= 100`", Flat(killed.Output), StringComparison.Ordinal);
    }

    [Fact]
    public void ACheckOperandDrop_NamesTheCandidatesDifferentRejectionPayload()
    {
        Write("Payload.trulic", """
            module Probe.Payload

            error CapError { TooBig(Limit: Integer) }

            private pure Inner(n: Integer): Integer
              rejects CapError
              check n <= 100 rejects CapError.TooBig(200)
              verify "inner" {
                (100) == 100
                (101) rejects CapError.TooBig(200)
              }
            { return n }

            pure Outer(n: Integer): Integer
              rejects CapError
              check n >= 0 && n <= 100 rejects CapError.TooBig(100)
              verify "outer" {
                (-1) rejects CapError.TooBig(100)
                (0) == 0
                (100) == 100
              }
            { return Inner(n) }
            """);
        Write("mutation-baseline.json", EmptyBaseline);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3005": "warning" } }""");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var payloadDiag = SurvivorDiagnostic(output, "Probe.Payload.Outer", "drop `&& n <= 100`");
        var payloadMatch = System.Text.RegularExpressions.Regex.Match(
            payloadDiag,
            @"^ERR TRULIC3017 Payload\.trulic\(16,9\): Indistinguishable mutation variant of 'Probe\.Payload\.Outer': "
            + @"drop `&& n <= 100` from its check — 3 oracle row\(s\) ran and passed\. An input tells it apart "
            + @"\(n = (-?\d+)\): add the row `\(\1\) rejects CapError\.TooBig\(100\)` to a verify block of `Outer`\. Its expected side is read "
            + @"from the code, so check it against the rule first\. If the rule should reject that input with CapError\.TooBig\(200\), "
            + @"delete the operand instead\.$");
        Assert.True(payloadMatch.Success, $"Unexpected diagnostic:\n{payloadDiag}");
        Assert.True(long.Parse(payloadMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100);
    }

    [Fact]
    public void ACheckOperandDrop_DisplaysTheCandidatesMultiFieldRejection()
    {
        Write("Wide.trulic", """
            module Probe.OutcomeSpelling

            error CapError { TooBig(Limit: Integer, Seen: Integer) }

            private pure InnerWide(n: Integer): Integer
              rejects CapError
              check n <= 100 rejects CapError.TooBig { Limit: 200, Seen: 1 }
              verify "inner" {
                (100) == 100
                (101) rejects CapError.TooBig { Limit: 200, Seen: 1 }
              }
            { return n }

            pure OuterWide(n: Integer): Integer
              rejects CapError
              check n >= 0 && n <= 100 rejects CapError.TooBig { Limit: 100, Seen: 1 }
              verify "wide" {
                (-1) rejects CapError.TooBig { Limit: 100, Seen: 1 }
                (0) == 0
                (100) == 100
              }
            { return InnerWide(n) }
            """);
        Write("mutation-baseline.json", EmptyBaseline);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3005": "warning" } }""");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var wideDiag = SurvivorDiagnostic(output, "Probe.OutcomeSpelling.OuterWide", "drop `&& n <= 100`");
        var wideMatch = System.Text.RegularExpressions.Regex.Match(
            wideDiag,
            @"^ERR TRULIC3017 Wide\.trulic\(16,9\): Indistinguishable mutation variant of 'Probe\.OutcomeSpelling\.OuterWide': "
            + @"drop `&& n <= 100` from its check — 3 oracle row\(s\) ran and passed\. An input tells it apart "
            + @"\(n = (-?\d+)\): add the row `\(\1\) rejects CapError\.TooBig \{ Limit: 100, Seen: 1 \}` "
            + @"to a verify block of `OuterWide`\. Its expected side is read from the code, so check it against the rule first\. "
            + @"If the rule should reject that input with CapError\.TooBig \{ Limit: 200, Seen: 1 \}, delete the operand instead\.$");
        Assert.True(wideMatch.Success, $"Unexpected diagnostic:\n{wideDiag}");
        Assert.True(long.Parse(wideMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100);
    }

    [Fact]
    public void ACheckOperandDrop_DisplaysTheCandidatesShapePayload()
    {
        Write("Place.trulic", """
            module Probe.OutcomeSpelling

            shape Point { X: Integer, Y: Integer }
            error PlaceError { Off(Place: Point) }

            private pure InnerPlace(n: Integer): Integer
              rejects PlaceError
              check n <= 100 rejects PlaceError.Off(Point { X: 200, Y: 1 })
              verify "inner" {
                (100) == 100
                (101) rejects PlaceError.Off(Point { X: 200, Y: 1 })
              }
            { return n }

            pure OuterPlace(n: Integer): Integer
              rejects PlaceError
              check n >= 0 && n <= 100 rejects PlaceError.Off(Point { X: 100, Y: 1 })
              verify "place" {
                (-1) rejects PlaceError.Off(Point { X: 100, Y: 1 })
                (0) == 0
                (100) == 100
              }
            { return InnerPlace(n) }
            """);
        Write("mutation-baseline.json", EmptyBaseline);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3005": "warning" } }""");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var placeDiag = SurvivorDiagnostic(output, "Probe.OutcomeSpelling.OuterPlace", "drop `&& n <= 100`");
        var placeMatch = System.Text.RegularExpressions.Regex.Match(
            placeDiag,
            @"^ERR TRULIC3017 Place\.trulic\(17,9\): Indistinguishable mutation variant of 'Probe\.OutcomeSpelling\.OuterPlace': "
            + @"drop `&& n <= 100` from its check — 3 oracle row\(s\) ran and passed\. An input tells it apart "
            + @"\(n = (-?\d+)\): add the row `\(\1\) rejects PlaceError\.Off\(Point \{ X: 100, Y: 1 \}\)` "
            + @"to a verify block of `OuterPlace`\. Its expected side is read from the code, so check it against the rule first\. "
            + @"If the rule should reject that input with PlaceError\.Off\(Point \{ X: 200, Y: 1 \}\), delete the operand instead\.$");
        Assert.True(placeMatch.Success, $"Unexpected diagnostic:\n{placeDiag}");
        Assert.True(long.Parse(placeMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100);
    }

    [Theory]
    [InlineData(false, 7)]
    [InlineData(true, 9)]
    public void ACheckOperandDrop_DisplaysAHiddenCandidateShapeWithoutClaimingSource(
        bool localShapeWithTheSameName,
        int diagnosticLine)
    {
        Write("Lib.trulic", """
            module Probe.Lib

            shape Point { X: Integer }
            error E { Blocked, Bad(Place: Point) }

            pure Inner(n: Integer): Integer
              rejects E
              check n > -1000 rejects E.Blocked
              check n <= 100 rejects E.Bad(Point { X: 200 })
              verify "inner" {
                (-1000) rejects E.Blocked
                (100) == 100
                (101) rejects E.Bad(Point { X: 200 })
              }
            { return n }
            """);
        Write("Use.trulic", $$"""
            module Probe.Use

            import Probe.Lib { E, Inner }
            {{(localShapeWithTheSameName ? "\nshape Point { X: Integer }\n" : "")}}
            pure Outer(n: Integer): Integer
              rejects E
              check n >= 0 && n <= 100 rejects E.Blocked
              verify "outer" {
                (-1) rejects E.Blocked
                (0) == 0
                (100) == 100
              }
            { return Inner(n) }
            """);
        Write("mutation-baseline.json", EmptyBaseline);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3005": "warning" } }""");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var hiddenDiag = SurvivorDiagnostic(output, "Probe.Use.Outer", "drop `&& n <= 100`");
        var hiddenMatch = System.Text.RegularExpressions.Regex.Match(
            hiddenDiag,
            $@"^ERR TRULIC3017 Use\.trulic\({diagnosticLine},9\): Indistinguishable mutation variant of 'Probe\.Use\.Outer': "
            + @"drop `&& n <= 100` from its check — 3 oracle row\(s\) ran and passed\. An input tells it apart "
            + @"\(n = (-?\d+)\): add the row `\(\1\) rejects E\.Blocked` "
            + @"to a verify block of `Outer`\. Its expected side is read from the code, so check it against the rule first\. "
            + @"If the rule should reject that input with E\.Bad\(Point \{ X: 200 \}\), delete the operand instead\.$");
        Assert.True(hiddenMatch.Success, $"Unexpected diagnostic:\n{hiddenDiag}");
        Assert.True(long.Parse(hiddenMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100);
    }

    [Fact]
    public void AGenericShapeWitness_OffersAValidatedEqualityRow()
    {
        Write("GenericReturn.trulic", """
            module Probe.GenericReturn

            shape Box<T> { Value: T }

            pure F(b: Box<Integer>): Integer
              verify "f" {
                (Box { Value: 5 }) == 1
                (Box { Value: -5 }) == 0
              }
            { return b.Value > 0 ? 1 : 0 }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 GenericReturn.trulic(10,10): Indistinguishable mutation variant of 'Probe.GenericReturn.F': "
            + "`>` -> `>=` — 2 oracle row(s) ran and passed. Sampling found an input that tells it apart "
            + "(b = Box { Value: 0 }): add the row `(Box { Value: 0 }) == 0` to a verify block of `F`. "
            + "Its expected side is read from the code, so check it against the rule first.",
            SurvivorDiagnostic(output, "Probe.GenericReturn.F", "`>` -> `>=`"));
    }

    [Fact]
    public void ACheckOperandDrop_WithAGenericShapePayload_OffersAValidatedRejectionRow()
    {
        Write("GenericPayload.trulic", """
            module Probe.GenericPayload

            shape Page<T> { Item: T }
            error E { Bad(Item: Page<Integer>) }

            pure Direct(n: Integer): Integer
              rejects E
              check n >= 0 && n <= 100 rejects E.Bad(Page { Item: 200 })
              verify "direct" {
                (-1) rejects E.Bad(Page { Item: 200 })
                (0) == 0
                (100) == 100
              }
            { return n }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var genericDiag = SurvivorDiagnostic(output, "Probe.GenericPayload.Direct", "drop `&& n <= 100`");
        var genericMatch = System.Text.RegularExpressions.Regex.Match(
            genericDiag,
            @"^ERR TRULIC3017 GenericPayload\.trulic\(8,9\): Indistinguishable mutation variant of 'Probe\.GenericPayload\.Direct': "
            + @"drop `&& n <= 100` from its check — 3 oracle row\(s\) ran and passed\. An input tells it apart "
            + @"\(n = (-?\d+)\): add the row `\(\1\) rejects E\.Bad\(Page \{ Item: 200 \}\)` "
            + @"to a verify block of `Direct`\. Its expected side is read from the code, so check it against the rule first\. "
            + @"If the rule should accept that input, delete the operand instead\.$");
        Assert.True(genericMatch.Success, $"Unexpected diagnostic:\n{genericDiag}");
        Assert.True(long.Parse(genericMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100);
    }

    [Fact]
    public void ACheckOperandDrop_SpellsAnAliasRejectionAsItsMember()
    {
        Write("Alias.trulic", """
            module Probe.OutcomeSpelling

            type Level: Integer
              check value >= 0 || value == -1 rejects InvalidLevel
              verify "level" {
                (0) == 0
                (-2) rejects InvalidLevel
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 Alias.trulic(4,9): Indistinguishable mutation variant of 'Probe.OutcomeSpelling.Level': "
            + "drop `|| value == -1` from its check — 2 oracle row(s) ran and passed. An input tells it apart (value = -1): "
            + "add the row `(-1) == -1` to a verify block of `Level`. Its expected side is read from the code, so check it against the rule first. "
            + "If the rule should reject that input with InvalidLevel, delete the alternative instead.",
            SurvivorDiagnostic(output, "Probe.OutcomeSpelling.Level", "drop `|| value == -1`"));
    }

    [Fact]
    public void ACheckOperandDrop_SpellsADecimalRejectionFieldAsDecimalSource()
    {
        Write("Decimal.trulic", """
            module Probe.OutcomeSpelling

            error RateError { Off(Value: Decimal) }

            private pure InnerRate(n: Integer): Integer
              rejects RateError
              check n <= 100 rejects RateError.Off(n)
              verify "inner" {
                (100) == 100
                (101) rejects RateError.Off(101.0)
              }
            { return n }

            pure OuterRate(n: Integer): Integer
              rejects RateError
              check n >= 0 && n <= 100 rejects RateError.Off(1)
              verify "rate" {
                (-1) rejects RateError.Off(1.0)
                (0) == 0
                (100) == 100
              }
            { return InnerRate(n) }
            """);
        Write("mutation-baseline.json", EmptyBaseline);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3005": "warning" } }""");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var decimalDiag = SurvivorDiagnostic(output, "Probe.OutcomeSpelling.OuterRate", "drop `&& n <= 100`");
        var decimalMatch = System.Text.RegularExpressions.Regex.Match(
            decimalDiag,
            @"^ERR TRULIC3017 Decimal\.trulic\(16,9\): Indistinguishable mutation variant of 'Probe\.OutcomeSpelling\.OuterRate': "
            + @"drop `&& n <= 100` from its check — 3 oracle row\(s\) ran and passed\. An input tells it apart "
            + @"\(n = (-?\d+)\): add the row `\(\1\) rejects RateError\.Off\(1\.0\)` "
            + @"to a verify block of `OuterRate`\. Its expected side is read from the code, so check it against the rule first\. "
            + @"If the rule should reject that input with RateError\.Off\(\1(?:\.0)?\), delete the operand instead\.$");
        Assert.True(decimalMatch.Success, $"Unexpected diagnostic:\n{decimalDiag}");
        Assert.True(long.Parse(decimalMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100);
    }

    [Theory]
    [InlineData("Faulted")]
    [InlineData("Unknown")]
    public void AComparedFaultedOrUnknownCandidate_WithARowOffersNoDeletionSentence(string candidateOutcome)
    {
        Write("Cap.trulic", """
            module Probe.Cap
            error CapError { TooBig }
            pure Inner(n: Integer): Integer
              rejects CapError
              check n <= 101 rejects CapError.TooBig
              verify "inner" { (101) == 101
                (102) rejects CapError.TooBig }
            { return n }
            pure Outer(n: Integer): Integer
              rejects CapError
              check n <= 100 rejects CapError.TooBig
              verify "outer" { (100) == 100
                (1000) rejects CapError.TooBig }
            { return Inner(n) }
            """);
        Write("mutation-baseline.json", EmptyBaseline);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3017": "warning" } }""");
        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        Write("trulic.json", "{}");
        var measuredPath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        var measured = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(measuredPath))!;
        var survivor = measured["Declarations"]!["Probe.Cap.Outer"]!["Details"]!.AsArray()
            .Single(variant => (string?)variant!["Op"] == "CheckOperandDrop" && (string?)variant["Verdict"] == "Indistinguishable")!;
        survivor["Comparison"] = "DistinguishedAtInput";
        survivor["OriginalOutcome"] = "Rejected";
        survivor["VariantOutcome"] = candidateOutcome;
        survivor["ComparedInput"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["Name"] = "n", ["Display"] = "101" });
        File.WriteAllText(measuredPath, measured.ToJsonString());

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Matches(
            @"^ERR TRULIC3017 Cap\.trulic\(11,9\): Indistinguishable mutation variant of 'Probe\.Cap\.Outer': "
            + @"drop `n <= 100` from its check — 2 oracle row\(s\) ran and passed\. (An input tells it apart|Sampling found an input that tells it apart) \(n = 101\): "
            + @"add the row `\(101\) rejects CapError\.TooBig` to a verify block of `Outer`\. Its expected side is read from the code, so check it against the rule first\.$",
            SurvivorDiagnostic(output, "Probe.Cap.Outer", "drop `n <= 100`"));
    }

    [Fact]
    public void AnOperationalLossReachedThroughComparison_KeepsTheRefusalAndNeutralActions()
    {
        Write("Cap.trulic", """
            module Probe.Cap
            error CapError { TooBig }
            pure Inner(n: Integer): Integer
              rejects CapError
              check n <= 101 rejects CapError.TooBig
              verify "inner" { (101) == 101
                (102) rejects CapError.TooBig }
            { return n }
            pure Outer(n: Integer): Integer
              rejects CapError
              check n <= 100 rejects CapError.TooBig
              verify "outer" { (100) == 100
                (1000) rejects CapError.TooBig }
            { return Inner(n) }
            """);
        Write("mutation-baseline.json", EmptyBaseline);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3017": "warning" } }""");
        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        Write("trulic.json", "{}");
        var measuredPath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        var measured = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(measuredPath))!;
        var survivor = measured["Declarations"]!["Probe.Cap.Outer"]!["Details"]!.AsArray()
            .Single(variant => (string?)variant!["Op"] == "CheckOperandDrop" && (string?)variant["Verdict"] == "Indistinguishable")!;
        survivor["Equivalence"] = "Refused";
        survivor["DiagnosticCode"] = "TRULIC3006";
        survivor["Cause"] = "seeded operational loss";
        survivor["Comparison"] = "OperationalLoss";
        survivor["OriginalOutcome"] = "Rejected";
        survivor["VariantOutcome"] = "Unknown";
        survivor["ComparedInput"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["Name"] = "n", ["Display"] = "101" });
        File.WriteAllText(measuredPath, measured.ToJsonString());

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 Cap.trulic(11,9): Indistinguishable mutation variant of 'Probe.Cap.Outer': "
            + "drop `n <= 100` from its check — 2 oracle row(s) ran and passed. The equivalence check refused: TRULIC3006 — seeded operational loss. "
            + "The compared input was n = 101. Add a verify row that pins the intended outcome. Delete the check if the rule does not need it.",
            SurvivorDiagnostic(output, "Probe.Cap.Outer", "drop `n <= 100`"));
    }

    [Fact]
    public void ACheckOperandDrop_MaskedByALaterAliasCheckDoesNotSuggestThePassingRow()
    {
        Write("Ratio.trulic", """
            module Probe.Ratio

            type Ratio: Decimal
              check value >= 0.0 && value <= 1.0 rejects InvalidRatio("first")
              check value >= 0.0 rejects InvalidRatio("second")
              verify "ratio" {
                (-0.1) rejects InvalidRatio
                (0.0) == 0.0
                (1.0) == 1.0
                (1.1) rejects InvalidRatio
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("Whole-subject sampling compared 1000 input(s) and found no outcome difference", Flat(output), StringComparison.Ordinal);
        Assert.DoesNotContain("add the row `(-0.1) rejects InvalidRatio", output, StringComparison.Ordinal);
        Assert.Equal(
            "ERR TRULIC3017 Ratio.trulic(4,9): Indistinguishable mutation variant of 'Probe.Ratio.Ratio': "
            + "drop `value >= 0.0 &&` from its check — 4 oracle row(s) ran and passed. Whole-subject sampling compared 1000 input(s) "
            + "and found no outcome difference. Delete the operand if the rule does not need it.",
            SurvivorDiagnostic(output, "Probe.Ratio.Ratio"));
    }

    [Fact]
    public void AStringParameterCheckEdit_SamplesAnUnreadableSolverInput()
    {
        Write("StringCheck.trulic", """
            module Probe.StringCheck

            error NameError { Invalid }

            pure Use(name: String): Integer
              rejects NameError
              check name.Length > 0 && name.Length < 5 rejects NameError.Invalid
              verify "name" {
                ("a") == 1
                ("") rejects NameError.Invalid
              }
            { return 1 }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 StringCheck.trulic(7,9): Indistinguishable mutation variant of 'Probe.StringCheck.Use': "
            + "drop `&& name.Length < 5` from its check — 2 oracle row(s) ran and passed. Sampling found an input that tells it apart "
            + "(name = __trulic_unseen): add the row `(\"__trulic_unseen\") rejects NameError.Invalid` to a verify block of `Use`. "
            + "Its expected side is read from the code, so check it against the rule first. If the rule should accept that input, "
            + "delete the operand instead.",
            SurvivorDiagnostic(output, "Probe.StringCheck.Use", "drop `&& name.Length < 5`"));
        using var evidence = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
        var persisted = Assert.Single(evidence.RootElement.GetProperty("Declarations").GetProperty("Probe.StringCheck.Use")
            .GetProperty("Details").EnumerateArray(), variant =>
                variant.TryGetProperty("Row", out var row)
                && row.GetString() == "(\"__trulic_unseen\") rejects NameError.Invalid");
        Assert.Equal("Disproved", persisted.GetProperty("Equivalence").GetString());
        Assert.Equal("DistinguishedAtInput", persisted.GetProperty("Comparison").GetString());
    }

    [Fact]
    public void AnUnconfirmedSolverDisproof_CannotBecomeSampledEquivalence()
    {
        Write("LongSwap.trulic", """
            module Probe.LongSwap

            error NameError { Invalid }

            pure Use(name: String): String
              rejects NameError
              check name.Length < 20 rejects NameError.Invalid
              verify "name" {
                ("a") == "a"
                ("aaaaaaaaaaaaaaaaaaaaaaaaa") rejects NameError.Invalid
              }
            { return name }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 LongSwap.trulic(7,9): Indistinguishable mutation variant of 'Probe.LongSwap.Use': "
            + "`<` -> `<=` — 2 oracle row(s) ran and passed. The equivalence check refused: TRULIC3006 — "
            + "Z3's input holds a value the interpreter cannot build. Add a verify row that pins the intended outcome.",
            SurvivorDiagnostic(output, "Probe.LongSwap.Use", "`<` -> `<=`"));
        using var evidence = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
        var variant = Assert.Single(evidence.RootElement.GetProperty("Declarations").GetProperty("Probe.LongSwap.Use")
            .GetProperty("Details").EnumerateArray(), item =>
                item.GetProperty("Op").GetString() == "RelationalSwap"
                && item.GetProperty("Edit").GetString() == "< -> <=");
        Assert.Equal("Refused", variant.GetProperty("Equivalence").GetString());
        Assert.Equal("Z3's input holds a value the interpreter cannot build",
            variant.GetProperty("Sampling").GetProperty("ProverCause").GetString());
    }

    [Theory]
    [InlineData(" rejects ")]
    [InlineData("Malmö")]
    [InlineData("plain")]
    public void AStringOperandDrop_UsesTheObservedOutcome_NotTheRenderedRow(string admitted)
    {
        Write("StringRow.trulic", $$"""
            module Probe.StringRow

            error E { Bad }

            pure Echo(value: String): String
              rejects E
              check value == "{{admitted}}" || value == "other" rejects E.Bad
              verify "echo" {
                ("other") == "other"
                ("outside") rejects E.Bad
              }
            { return value }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            $"ERR TRULIC3017 StringRow.trulic(7,9): Indistinguishable mutation variant of 'Probe.StringRow.Echo': "
            + $"drop `value == \"{admitted}\" ||` from its check — 2 oracle row(s) ran and passed. Sampling found an input that tells it apart "
            + $"(value = {admitted}): add the row `(\"{admitted}\") == \"{admitted}\"` to a verify block of `Echo`. Its expected side is read "
            + "from the code, so check it against the rule first. If the rule should reject that input with E.Bad, delete the alternative instead.",
            SurvivorDiagnostic(output, "Probe.StringRow.Echo", $"drop `value == \"{admitted}\" ||`"));
    }

    [Fact]
    public void AComparedButUndecidedEdit_GivesOneNormalizedInconclusiveAction()
    {
        Write("Inconclusive.trulic", """
            module Probe.Inconclusive

            type Code: Integer
              check value == 1 || value == 2 rejects InvalidCode
              check value == 1 rejects InvalidCode
              verify "code" {
                (1) == 1
                (3) rejects InvalidCode
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var inconclusiveDiag = SurvivorDiagnostic(output, "Probe.Inconclusive.Code", "`==` -> `!=`");
        var inconclusiveMatch = System.Text.RegularExpressions.Regex.Match(
            inconclusiveDiag,
            @"^ERR TRULIC3017 Inconclusive\.trulic\(4,23\): Indistinguishable mutation variant of 'Probe\.Inconclusive\.Code': "
            + @"`==` -> `!=` — 1 oracle row\(s\) ran and passed\. The whole-subject comparison was inconclusive: the edited "
            + @"predicates differ, and whole-subject sampling found no distinguishing input\. The compared input was value = (-?\d+)\. "
            + @"Add a verify row that pins the intended outcome\.$");
        Assert.True(inconclusiveMatch.Success, $"Unexpected diagnostic:\n{inconclusiveDiag}");
        var comparedVal = long.Parse(inconclusiveMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(comparedVal != 1 && comparedVal != 2);
    }

    [Fact]
    public void AHiddenOrAlternative_AdvisesDeletionWithoutCallingItARepeatedRejection()
    {
        Write("HiddenAlternative.trulic", """
            module Probe.HiddenAlternative

            type Level: Integer
              check value >= 0 || value == -1 rejects InvalidLevel
              check value >= 0 rejects InvalidLevel
              verify "level" {
                (-1) rejects InvalidLevel
                (0) == 0
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 HiddenAlternative.trulic(4,9): Indistinguishable mutation variant of "
            + "'Probe.HiddenAlternative.Level': drop `|| value == -1` from its check — 2 oracle row(s) ran and passed. "
            + "Whole-subject sampling compared 1000 input(s) and found no outcome difference. Delete the alternative if the rule does not need it.",
            SurvivorDiagnostic(output, "Probe.HiddenAlternative.Level", "drop `|| value == -1`"));
    }

    [Fact]
    public void AHiddenNegatedOrAlternative_AccountsForTheEnclosingNegation()
    {
        Write("HiddenNegatedAlternative.trulic", """
            module Probe.HiddenNegatedAlternative

            type Level: Integer
              check !(value > 10 || value < 0) rejects InvalidLevel
              check value <= 10 rejects InvalidLevel
              verify "level" {
                (0) == 0
                (11) rejects InvalidLevel
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 HiddenNegatedAlternative.trulic(4,11): Indistinguishable mutation variant of "
            + "'Probe.HiddenNegatedAlternative.Level': drop `value > 10 ||` from its check — 2 oracle row(s) ran and passed. "
            + "Whole-subject sampling compared 1000 input(s) and found no outcome difference. Delete the alternative if the rule does not need it.",
            SurvivorDiagnostic(output, "Probe.HiddenNegatedAlternative.Level", "drop `value > 10 ||`"));
    }

    [Fact]
    public void AHiddenNegatedAndOperand_AccountsForTheEnclosingNegation()
    {
        Write("HiddenNegatedOperand.trulic", """
            module Probe.HiddenNegatedOperand

            type Level: Integer
              check !(value > 10 && value > 0) rejects InvalidLevel
              check value <= 0 rejects InvalidLevel
              verify "level" {
                (0) == 0
                (1) rejects InvalidLevel
                (11) rejects InvalidLevel
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 HiddenNegatedOperand.trulic(4,11): Indistinguishable mutation variant of "
            + "'Probe.HiddenNegatedOperand.Level': drop `value > 10 &&` from its check — 3 oracle row(s) ran and passed. "
            + "Whole-subject sampling compared 1000 input(s) and found no outcome difference. Delete the operand if the rule does not need it.",
            SurvivorDiagnostic(output, "Probe.HiddenNegatedOperand.Level", "drop `value > 10 &&`"));
    }

    [Fact]
    public void UpdateBaseline_NeverAcceptsADisprovedSurvivor()
    {
        Write("Weak.trulic", WeakSource);

        var (exit, output) = Compile("--update-baseline");

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat(Plan(1) + "  ERR TRULIC3017 Weak.trulic(10,10): Indistinguishable mutation variant of "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. An input tells it apart \n"
            + "(weightKg = 20): add the row `(20) == 5` to a verify block of `ParcelFee`. Its expected side is read from the code, so check it against the rule first.\n"
            + $"Mutation baseline written to {BaselinePath}.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s).\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(BaselinePath));
        var persisted = json.RootElement.GetProperty("Declarations").GetProperty("Examples.MutationUnderConstrained.ParcelFee");
        Assert.Equal(1, persisted.GetProperty("Verdicts").GetProperty("Survivors").GetInt32());
        Assert.Equal("Disproved", Assert.Single(persisted.GetProperty("Variants").EnumerateArray()).GetProperty("Equivalence").GetString());
        Assert.DoesNotContain("Accepted", File.ReadAllText(BaselinePath), StringComparison.Ordinal);
        var replay = Compile();
        Assert.Equal(1, replay.ExitCode);
        Assert.Contains("Mutation: 0 variant(s)", replay.Output, StringComparison.Ordinal);
        Assert.Contains("TRULIC3017", replay.Output, StringComparison.Ordinal);

    }

    [Theory]
    [InlineData("missing")]
    [InlineData("Toolchain")]
    [InlineData("Catalog")]
    [InlineData("SchemaVersion")]
    public void CommittedEvidence_RequiresCurrentRuntimeMeasurement(string invalidated)
    {
        Write("Strong.trulic", StrengthenedSource);
        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        var livePath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        Assert.True(File.Exists(livePath));
        if (invalidated == "missing") File.Delete(livePath);
        else
        {
            var live = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(livePath))!;
            live[invalidated] = invalidated == "Catalog"
                ? System.Text.Json.Nodes.JsonValue.Create(-1)
                : System.Text.Json.Nodes.JsonValue.Create("retired-producer");
            File.WriteAllText(livePath, live.ToJsonString());
        }
        var (exit, output) = Compile();
        Assert.Equal(0, exit);
        Assert.Equal(
            Plan(1)
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
            + "Build passed.\n", AfterSummary(output));
        var warm = Compile();
        Assert.Equal(0, warm.ExitCode);
        Assert.Equal(
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
            + "Build passed.\n", AfterSummary(warm.Output));
    }

    [Fact]
    public void UpdateBaseline_StoresBothHashes_AndAnUnchangedBuildMutatesNothing()
    {
        Write("Strong.trulic", StrengthenedSource);

        var (writeExit, writeOutput) = Compile("--update-baseline");
        Assert.Equal(0, writeExit);
        Assert.Equal(
            Flat(Plan(1) + $"Mutation baseline written to {BaselinePath}.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 0 survivor(s).\n"
            + "Build passed.\n"),
            Flat(AfterSummary(writeOutput)));
        using (var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(BaselinePath)))
        {
            var entry = json.RootElement.GetProperty("Declarations").GetProperty("Examples.MutationStrengthened.ParcelFee");
            Assert.Equal(StrengthenedLogic, entry.GetProperty("Logic").GetString());
            Assert.Equal(StrengthenedRows, entry.GetProperty("Rows").GetString());
            Assert.Equal("{\"Variants\":1,\"ByRow\":1,\"ByDefect\":0,\"ByAnalysis\":0,\"ByProof\":0,\"EquivalentZ3\":0,\"EquivalentExhaustive\":0,\"Survivors\":0,\"NoIndependentOracle\":0,\"Unassessed\":0}",
                System.Text.Json.JsonSerializer.Serialize(entry.GetProperty("Verdicts")));
            Assert.Single(entry.GetProperty("Variants").EnumerateArray());
        }

        const string replaySummary =
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
            + "Build passed.\n";
        var (exit, output) = Compile();
        Assert.Equal(0, exit);
        Assert.Equal(replaySummary, AfterSummary(output));

        var (rewriteExit, rewriteOutput) = Compile("--update-baseline");
        Assert.Equal(0, rewriteExit);
        Assert.Equal(
            Flat($"Mutation baseline written to {BaselinePath}.\n" + replaySummary),
            Flat(AfterSummary(rewriteOutput)));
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
            return n + 1
          } else {
            return n - 1
          }
        }
        """.ReplaceLineEndings("\n");

    /// <summary>
    /// The rows hash folds in the untaken else arm, whose variant is omitted.
    /// Only the condition's negation and the then arm's `+` are measured and
    /// stored; the row kills both.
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
            Flat(Plan(2) + $"Mutation baseline written to {BaselinePath}.\n"
            + "Mutation: 2 variant(s) from 1 changed declaration(s) with variants, 0 survivor(s).\n"
            + "Build passed.\n"),
            Flat(AfterSummary(output)));
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(BaselinePath));
        var persisted = json.RootElement.GetProperty("Declarations").GetProperty("Examples.MutationUntakenArm.Step");
        Assert.Equal(2, persisted.GetProperty("Verdicts").GetProperty("Variants").GetInt32());
        Assert.Equal(2, persisted.GetProperty("Verdicts").GetProperty("ByRow").GetInt32());
        Assert.Equal(
            ["if (up) -> if (!up)", "+ -> -"],
            persisted.GetProperty("Variants").EnumerateArray().Select(variant => variant.GetProperty("Edit").GetString()));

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
        var actualAfter = Flat(AfterSummary(output));
        var untakenArmMatch = System.Text.RegularExpressions.Regex.Match(
            actualAfter,
            "^" + System.Text.RegularExpressions.Regex.Escape(Flat(Plan(3)))
            + @"\s*ERR TRULIC3017 Untaken\.trulic\(11,12\): Indistinguishable mutation variant of "
            + @"'Examples\.MutationUntakenArm\.Step': `-` -> `\+` — no oracle row reaches the edited site \(1 row\(s\) in its oracle\)\. "
            + @"An input tells it apart \(n = (-?\d+), up = False\)(?:: add the row `\(\1, false\) == (-?\d+)` to a verify block of `Step`\. Its expected side is read from the code, so check it against the rule first|, but no row could be written at that input\. Add a verify row that pins the intended outcome)\. "
            + @"Mutation: 3 variant\(s\) from 1 changed declaration\(s\) with variants \(against mutation-baseline\.json\), 1 survivor\(s\)\. "
            + @"Build failed\.?\s*$");
        Assert.True(untakenArmMatch.Success, $"Unexpected output:\n{actualAfter}");
        var witness = long.Parse(untakenArmMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        if (untakenArmMatch.Groups[2].Success)
            Assert.Equal(witness - 1, long.Parse(untakenArmMatch.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
        else
            Assert.Equal(long.MinValue, witness);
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
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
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
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
            + "Build passed.\n",
            AfterSummary(output));
        Assert.Equal(stored, File.ReadAllText(BaselinePath));
    }

    // The two hashes of StrengthenedSource's ParcelFee, as the baseline stores them.
    private const string StrengthenedLogic = "c4346c39cd7d0bcb";
    private const string StrengthenedRows = "0bec7547803c5501";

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
            Plan(1)
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
            + "Build passed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void SameNamedOwners_CountBothDeclarationsWithVariants()
    {
        const string source = "module Examples.OwnerCount\nerror Fault { Bad }\n"
            + "type Item: Integer check value > 0 rejects Fault.Bad verify \"alias\" { (1) == 1\n (0) rejects Fault.Bad }\n"
            + "pure Item(n: Integer): Integer verify \"function\" { (1) == 2 } { return n + 1 }\n";
        Write("Count.trulic", Assert.IsType<string>(Trulic.Compiler.Formatting.Formatter.Format(source).Output));
        Write("mutation-baseline.json", EmptyBaseline);
        var (exit, output) = Compile("--update-baseline");
        Assert.Equal(0, exit);
        Assert.Equal(Flat(Plan(3, 2) + $"Mutation baseline written to {BaselinePath}.\n"
            + "Mutation: 3 variant(s) from 2 changed declaration(s) with variants, 0 survivor(s).\nBuild passed.\n"), Flat(AfterSummary(output)));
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
                + "pure Build(n: Integer): Integer rejects Fault verify \"record\" { (1) == 1\n (0) rejects Fault.Bad } { let item = Item { Id: n }; return n }\n";
        var source = "module Examples.SkipOwner\nerror Fault { Bad }\n" + type
            + "pure Item(flag: Boolean): Integer verify \"function\" { (false) == " + (failedAlias ? "0" : "1") + " } { return 0; }\n";
        Write("Skip.trulic", Assert.IsType<string>(Trulic.Compiler.Formatting.Formatter.Format(source).Output));
        Write("mutation-baseline.json", EmptyBaseline);
        var (exit, output) = Compile();
        Assert.Equal(1, exit);
        var variants = failedAlias ? 0 : 2;
        var declarations = failedAlias ? 0 : 1;
        Assert.Equal(Flat(Plan(variants, declarations) + $"Mutation: {variants} variant(s) from {declarations} changed declaration(s) with variants, "
            + "0 survivor(s); 1 declaration(s) skipped because their rows failed.\nBuild failed.\n"), Flat(AfterSummary(output)));
        Assert.Equal(EmptyBaseline, File.ReadAllText(BaselinePath));
    }

    [Fact]
    public void TheBuildRecordsItsResults_ForTheEditor()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", EmptyBaseline);

        Compile();

        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
        Assert.Equal("4", json.RootElement.GetProperty("SchemaVersion").GetString());
        var entry = json.RootElement.GetProperty("Declarations").GetProperty("Examples.MutationUnderConstrained.ParcelFee");
        Assert.Equal(1, entry.GetProperty("Variants").GetInt32());
        Assert.Equal(1, entry.GetProperty("Verdicts").GetProperty("Survivors").GetInt32());
        var survivor = Assert.Single(entry.GetProperty("Survivors").EnumerateArray());
        Assert.Equal("Disproved", survivor.GetProperty("Verdict").GetString());
        Assert.Equal("weightKg = 20", survivor.GetProperty("Witness").GetString());
        Assert.Equal("(20) == 5", survivor.GetProperty("Row").GetString());
        Assert.False(survivor.TryGetProperty("Accepted", out _));
        var detail = Assert.Single(entry.GetProperty("Details").EnumerateArray());
        Assert.Equal("Indistinguishable", detail.GetProperty("Verdict").GetString());
    }

    // ParcelFee's logic is StrengthenedSource's; only the rows differ.
    private const string WeakLogic = StrengthenedLogic;
    private const string WeakRows = "4a844555bda3830c";

    [Fact]
    public void Trulic3017_DemotedToWarning_DoesNotFailTheBuild()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", EmptyBaseline);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3017": "warning" } }""");

        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Contains("WRN TRULIC3017 Weak.trulic(10,10)", output, StringComparison.Ordinal);
        Assert.EndsWith("1 survivor(s).\nBuild passed.\n", AfterSummary(output), StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateBaseline_UnderADemotedTrulic3017_StillReplaysADisprovedSurvivor()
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
        using var json = System.Text.Json.JsonDocument.Parse(written);
        Assert.Equal(1, json.RootElement.GetProperty("Declarations").GetProperty("Examples.MutationUnderConstrained.ParcelFee").GetProperty("Verdicts").GetProperty("Survivors").GetInt32());
        Assert.Equal(1, exit);
        Assert.Equal(
            "  ERR TRULIC3017 Weak.trulic(10,10): Indistinguishable mutation variant of "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. An input tells it apart \n"
            + "(weightKg = 20): add the row `(20) == 5` to a verify block of `ParcelFee`. Its expected side is read from the code, so check it against the rule first.\n"
            + "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void ADisputedVariant_FailsTheBuild_WithTrulic3024_ThoughTrulic3017IsOff()
    {
        // #1049: a variant whose Z3 verdict the run contradicts carries
        // TRULIC3024 in its current-producer measurement. The gate must report
        // it as a locked error the survivor's own code cannot hide.
        Write("Weak.trulic", WeakSource);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3017": "none" } }""");
        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        var measuredPath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        var baseline = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(measuredPath))!;
        var survivor = baseline["Declarations"]!["Examples.MutationUnderConstrained.ParcelFee"]!["Details"]!.AsArray()
            .Single(variant => (string?)variant!["Verdict"] == "Indistinguishable")!;
        survivor["Equivalence"] = "Refused";
        survivor["Row"] = null;
        survivor["DiagnosticCode"] = "TRULIC3024";
        survivor["Cause"] = "Z3 found an input that tells the variant apart, and the run gives the same result for both there: "
            + "weightKg = 20: the original returns 5, the variant returns 5";
        var projection = baseline["Declarations"]!["Examples.MutationUnderConstrained.ParcelFee"]!["Survivors"]!.AsArray().Single()!;
        projection["Verdict"] = survivor["Equivalence"]!.DeepClone();
        projection["Witness"] = survivor["Witness"]?.DeepClone();
        projection["Row"] = survivor["Row"]?.DeepClone();
        File.WriteAllText(measuredPath, baseline.ToJsonString());

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat("  ERR TRULIC3024 Weak.trulic(10,10): Mutation equivalence of 'Examples.MutationUnderConstrained.ParcelFee' (`>` -> `>=`): Z3 found an "
            + "input that tells the variant apart, and the run gives the same result for both there: weightKg = 20: the original returns 5, the variant "
            + "returns 5. Z3 and the run disagree, so the toolchain is wrong here. Report it with this variant; trulic.json cannot lower it.\n"
            + "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
    }

    [Fact]
    public void AVariantTheRunTellsApartAfterZ3ProvedIt_FailsWithTrulic3024_AndKeepsTheRowThatKillsIt()
    {
        // #1049: Z3 proved the variant equivalent and a sample told it apart.
        // The variant is a survivor at that input, so beside the locked
        // TRULIC3024 it keeps the guidance to add the killing row.
        Write("Weak.trulic", WeakSource);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3017": "none" } }""");
        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        var measuredPath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        var baseline = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(measuredPath))!;
        var survivor = baseline["Declarations"]!["Examples.MutationUnderConstrained.ParcelFee"]!["Details"]!.AsArray()
            .Single(variant => (string?)variant!["Verdict"] == "Indistinguishable")!;
        survivor["Equivalence"] = "Disproved";
        survivor["DiagnosticCode"] = "TRULIC3024";
        survivor["Cause"] = "Z3 proved the variant equivalent, and the run tells it apart at weightKg = 20";
        survivor["Witness"] = "weightKg = 20";
        survivor["Row"] = "(20) == 5";
        survivor["Sampling"] = System.Text.Json.Nodes.JsonNode.Parse("""
            { "Seed": 1, "Requested": 10, "Attempted": 10, "Compared": 10, "Excluded": 0, "Lost": 0,
              "RequiredBoundaryCases": 0, "BoundariesComplete": false, "BoundaryInputs": [], "InputDigest": "0000000000000000000000000000000000000000000000000000000000000000",
              "ParameterDomains": [], "Limitation": null, "ProverDiagnosticCode": null, "ProverCause": null }
            """);
        var projection = baseline["Declarations"]!["Examples.MutationUnderConstrained.ParcelFee"]!["Survivors"]!.AsArray().Single()!;
        projection["Verdict"] = survivor["Equivalence"]!.DeepClone();
        projection["Witness"] = survivor["Witness"]?.DeepClone();
        projection["Row"] = survivor["Row"]?.DeepClone();
        File.WriteAllText(measuredPath, baseline.ToJsonString());

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat("  ERR TRULIC3024 Weak.trulic(10,10): Mutation equivalence of 'Examples.MutationUnderConstrained.ParcelFee' (`>` -> `>=`): Z3 proved "
            + "the variant equivalent, and the run tells it apart at weightKg = 20. Z3 and the run disagree, so the toolchain is wrong here. Report it "
            + "with this variant; trulic.json cannot lower it. Sampling found an input that tells it apart (weightKg = 20): add the row `(20) == 5` "
            + "to a verify block of `ParcelFee`. Its expected side is read from the code, so check it against the rule first.\n"
            + "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 1)]
    [InlineData(5, 1)]
    [InlineData(6, 1)]
    [InlineData(7, 1)]
    [InlineData(8, 1)]
    [InlineData(9, 0)]
    public void ACommittedDisagreement_IsNotCurrentProducerEvidence(int catalog, int measured)
    {
        Write("Weak.trulic", WeakSource);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3017": "none" } }""");
        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        var baseline = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(BaselinePath))!;
        baseline["Catalog"] = catalog;
        var survivor = baseline["Declarations"]!["Examples.MutationUnderConstrained.ParcelFee"]!["Variants"]!.AsArray()
            .Single(variant => (string?)variant!["Verdict"] == "Indistinguishable")!;
        survivor["Equivalence"] = "Refused";
        survivor["DiagnosticCode"] = "TRULIC3024";
        survivor["Cause"] = "stored before the cross-check";
        File.WriteAllText(BaselinePath, baseline.ToJsonString());

        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Equal(
            Plan(measured)
            + $"Mutation: {measured} variant(s) from {measured} changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).\n"
            + "Build passed.\n",
            AfterSummary(output));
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
            Plan(1)
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s).\n"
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
            Flat($"Error: {BaselinePath} uses retired mutation evidence (#1285). `trulic compile "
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
            { "SchemaVersion": "0.5", "Catalog": 3, "Declarations": { "Examples.MutationUnderConstrained.ParcelFee": { "Logic": "not-a-hash", "Rows": "0000000000000000" } } }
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
            Plan(2)
            + "Mutation analysis assessed nothing: 2 of 2 variant(s) report no independent oracle "
            + "and none entered the denominator.\n"
            + "Mutation: 2 variant(s) from 1 changed declaration(s) with variants, 0 survivor(s).\n"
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
        Assert.Equal(
            Plan(1)
            + "  ERR TRULIC3017 Weak.trulic(10,10): Indistinguishable mutation variant of "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — 2 oracle row(s) ran and passed. An input tells it apart \n"
            + "(weightKg = 20): add the row `(20) == 5` to a verify block of `ParcelFee`. Its expected side is read from the code, so check it against the rule first.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s); "
            + "1 declaration(s) skipped because their rows failed.\n"
            + "Build failed.\n",
            AfterSummary(output));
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
    public void SampleAgreementReportsASurvivorOnEveryBuild(string severity, int expectedExit)
    {
        Write("trulic.json", "{ \"diagnostics\": { \"TRULIC3017\": \"" + severity + "\" } }");
        Write("Sample.trulic", """
            module Probe.SampledGate
            pure Adjust(n: Decimal): Rational
              verify "quotient" {
                (0.0) == 0.0
                (3.0) == 1.0
              }
            { return table (n) { (_) => (n + 0.0) / 3.0 } }
            """);
        var result = Compile("--update-baseline");
        Assert.Equal(expectedExit, result.ExitCode);
        var diagnostic = severity == "none" ? "" : $"  {(severity == "error" ? "ERR" : "WRN")} TRULIC3017 Sample.trulic(7,30): Indistinguishable mutation variant of 'Probe.SampledGate.Adjust': `+` -> `-` — 2 oracle row(s) ran and passed. The equivalence check refused: TRULIC3006 — no difference found on 1000 of 1000 sampled inputs (seed 1285); equivalence remains unresolved. Add a verify row that pins the intended outcome.\n";
        var measured = "changed declaration(s)";
        var verdict = expectedExit == 0 ? "Build passed.\n" : "Build failed.\n";
        var summary = $"Mutation: 2 variant(s) from 1 {measured} with variants, 1 survivor(s).\n";
        Assert.Equal(Flat(Plan(2) + diagnostic + $"Mutation baseline written to {Path.Combine("ROOT", "mutation-baseline.json")}.\n" + summary + verdict),
            Flat(AfterSummary(result.Output).Replace(_dir, "ROOT", StringComparison.Ordinal)));
        if (severity == "error")
        {
            var unchanged = Compile();
            Assert.Equal(1, unchanged.ExitCode);
            Assert.Equal(Flat(diagnostic + "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).\n" + verdict), Flat(AfterSummary(unchanged.Output)));
        }
    }

    [Fact]
    public void SampledCounterexample_OffersTheExecutedOriginalRowInTRULIC3017()
    {
        Write("Sample.trulic", """
            module Probe.SampledWitness
            pure Grade(n: Decimal): Rational
              verify "sides" {
                (3.0) == 1.0
                (20.0) == 5.0
              }
            { return table (n) { (_) => (n < 10.0 ? n / 3.0 : n / 4.0) } }
            """);
        Write("mutation-baseline.json", EmptyBaseline);
        var result = Compile();
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            Plan(3)
            + "  ERR TRULIC3017 Sample.trulic(7,30): Indistinguishable mutation variant of 'Probe.SampledWitness.Grade': `<` -> `<=` \u2014 2 oracle row(s) ran and passed. Sampling found an input that tells it apart (n =\n"
            + "10): add the row `(10.0) == (5.0 / 2.0)` to a verify block of `Grade`. Its expected side is read from the code, so check it against the rule first.\n"
            + "Mutation: 3 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s).\nBuild failed.\n",
            AfterSummary(result.Output));
    }
}
