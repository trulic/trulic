using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.SmtEncodingPolicy;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The refusal census (#897): which refusals the tracked corpus reaches, how
/// often, and over how many modules.
/// </summary>
/// <remarks>
/// <para>The engine already reports <see cref="VerificationState.Refused"/> as
/// one of four states and then discards it, so the census takes the same
/// production run — <see cref="VerifyRunner.RunFiles"/>, the path
/// <c>compile verify</c> takes — over every <c>.trulic</c> file git tracks, and
/// keeps the refusals. Running this class re-takes the measurement, and the
/// ranking below is the assertion, so a corpus change that moves a count fails
/// here rather than leaving a stale table in prose.</para>
/// <para><b>The population is git's, not this class's.</b> The file list comes
/// from <c>git ls-files</c>, and every file in it is either MEASURED or
/// EXCLUDED with the diagnostic that stopped it, so a file cannot leave the
/// reading by being unreachable. An empty population throws: a census over no
/// files reports no refusals and reads as a corpus the encoder never
/// refuses.</para>
/// <para><b>A refusal no cause places fails the census.</b>
/// <see cref="CauseOf"/> maps a refused row onto the demand-side
/// <see cref="RefusalCause"/> set declared in
/// <c>src/Trulic.Verification/SmtEncodingPolicy.trulic</c>, and answers null
/// for a message no variant names. Those rows are kept rather than dropped, so
/// a new refusal enters the ranking as a red test instead of disappearing from
/// it.</para>
/// <para><b>The instrument lives in this class on purpose.</b>
/// <c>HarnessAltitudeAuditTests.NoHelperStandsBetweenAClassAndAnEntryPoint</c>
/// bounds the audited project so no type but a test class reaches
/// <see cref="VerifyRunner"/>; a helper class holding the run would leave that
/// audit's per-class census reading this class as running nothing.</para>
/// <para>Running the class writes the rendered ranking to the directory named
/// by the <c>CENSUS_OUT</c> environment variable when one is set, so a report
/// can carry the same numbers the assertions hold.</para>
/// </remarks>
public class RefusalCensusTests
{
    private static readonly Lazy<CorpusCensus> Taken = new(() =>
    {
        var root = RecordedProjectMetadata.RepositoryRoot;
        var census = Take(TrackedModules(root), root);
        var destination = Environment.GetEnvironmentVariable("CENSUS_OUT");
        if (!string.IsNullOrEmpty(destination) && Directory.Exists(destination))
        {
            File.WriteAllText(Path.Combine(destination, "refusal-census.md"), Render(census));
        }
        return census;
    });

    // ---- R3: the population ------------------------------------------------

    /// <summary>
    /// The population is git's answer, and every file in it is accounted for.
    /// </summary>
    /// <remarks>
    /// The two halves are derived independently: the left from
    /// <c>git ls-files</c>, the right from what the run did with each file. A
    /// file the census could not reach leaves the sum short instead of leaving
    /// the ranking quietly thinner.
    /// </remarks>
    [Fact]
    public void EveryTrackedModule_IsMeasuredOrExcludedWithItsBlocker()
    {
        var census = Taken.Value;

        Assert.Equal(census.Population.Count, census.Units.Count);
        Assert.Equal(census.Population.Count, census.Measured + census.Excluded);
        Assert.Equal(
            census.Population.OrderBy(m => m, StringComparer.Ordinal).ToList(),
            census.Units.Select(u => u.Module).OrderBy(m => m, StringComparer.Ordinal).ToList());
        Assert.All(
            census.Units.Where(u => !u.Measured),
            unit => Assert.False(string.IsNullOrWhiteSpace(unit.ExcludedBecause)));
    }

    /// <summary>
    /// The corpus is large, and a large part of it is measurable. Floors rather
    /// than exact counts: a fixture added to the repository moves both numbers,
    /// while the defect these catch — a census that stopped reaching the corpus,
    /// or an instrument that stopped measuring it — moves them to the floor.
    /// </summary>
    [Fact]
    public void ThePopulationAndTheMeasuredPart_AreBothSubstantial()
    {
        var census = Taken.Value;

        Assert.True(census.Population.Count >= 600,
            $"the tracked corpus answered {census.Population.Count} files; `git ls-files -- *.trulic` "
            + "held 682 when the census was written, so a number near zero means the population is no "
            + "longer git's.");
        Assert.True(census.Measured >= 250,
            $"only {census.Measured} of {census.Population.Count} tracked files produced any verdict; "
            + "the census was written with 314, so a collapse means the instrument stopped running the "
            + "corpus rather than that the corpus stopped verifying.");
    }

    /// <summary>
    /// An empty population fails rather than reporting a corpus that refuses
    /// nothing.
    /// </summary>
    [Fact]
    public void AnEmptyPopulation_FailsTheCensus()
    {
        var failure = Assert.Throws<InvalidOperationException>(
            () => Take(Array.Empty<string>(), RecordedProjectMetadata.RepositoryRoot));

        Assert.Contains("EMPTY population", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The guard is reachable through the real path too: a pattern the
    /// repository matches with nothing produces the empty list the guard
    /// refuses, so the guard is not an unreachable branch.
    /// </summary>
    [Fact]
    public void APatternTheRepositoryDoesNotMatch_ProducesTheEmptyPopulation()
    {
        var empty = TrackedModules(RecordedProjectMetadata.RepositoryRoot, "*.no-such-extension");

        Assert.Empty(empty);
    }

    // ---- R4: the classification --------------------------------------------

    /// <summary>
    /// Every refusal the corpus produced names a declared cause.
    /// </summary>
    /// <remarks>
    /// A refusal no variant names is the census's own blind spot, so it fails
    /// here with its message rather than being counted under a catch-all.
    /// </remarks>
    [Fact]
    public void EveryRefusal_NamesADeclaredCause()
    {
        var census = Taken.Value;

        Assert.True(census.Unclassified.Count == 0,
            "the corpus produced refusals no `RefusalCause` variant names:\n  "
            + string.Join("\n  ", census.Unclassified
                .Select(r => $"{r.Module} [{r.Reason?.ToString() ?? "no reason"}] {r.Entry}: {r.Message}")));
    }

    /// <summary>
    /// The other direction: a cause nothing reaches is as wrong as a refusal
    /// nothing places, because the set is the measured one.
    /// </summary>
    [Fact]
    public void EveryDeclaredCause_IsReachedByTheCorpus()
    {
        var census = Taken.Value;
        var reached = census.Ranking()
            .Select(r => NameOf(r.Cause))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(DeclaredCauses().Select(NameOf).ToList(), reached);
    }

    /// <summary>
    /// A message no site writes is unclassified, so the null answer the census
    /// treats as a failure is one the classifier can actually give.
    /// </summary>
    [Fact]
    public void AMessageNoRefusalSiteWrites_IsUnclassified()
    {
        Assert.Null(CauseOf(
            VerificationFailureReason.RefusedOperator,
            "refused by a site this census has never read"));
    }

    /// <summary>
    /// Every declared cause carries an ownership, and the two sides are the ones
    /// the recommendation ranks over.
    /// </summary>
    /// <remarks>
    /// The population is read off the generated union rather than listed here,
    /// so a variant added to <c>SmtEncodingPolicy.trulic</c> without an
    /// ownership arm fails this instead of defaulting to one.
    /// </remarks>
    [Fact]
    public void EveryDeclaredCause_CarriesAnOwnership()
    {
        var owned = new[]
        {
            "StringRefinementBeyondEquality",
            "UnencodableTableColumn",
            "UnencodedExpressionForm",
        };
        var intended = new[]
        {
            "CivilConversion",
            "DefectFreedomUnproven",
            "NonExactDecimalDivision",
        };

        var byOwnership = DeclaredCauses()
            .GroupBy(c => NameOf(SmtEncodingPolicyFunctions.RefusalOwnershipOf(c)), StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.Select(NameOf).OrderBy(n => n, StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal);

        Assert.Equal(2, byOwnership.Count);
        Assert.Equal(owned, byOwnership["EncoderOwned"]);
        Assert.Equal(intended, byOwnership["LanguageIntended"]);
    }

    // ---- R2: the ranking ---------------------------------------------------

    /// <summary>
    /// The census itself: refusal cause, count, and distinct reaching modules,
    /// ranked by frequency.
    /// </summary>
    /// <remarks>
    /// Exact counts, per AGENTS.md § Testing guidelines: an existence assertion
    /// passes while a refusal moves between causes. A corpus change that moves a
    /// count is meant to fail here — the census is a measurement the repository
    /// re-takes, not a floor.
    /// </remarks>
    [Fact]
    public void TheCensus_RanksTheCorpusRefusals_ByFrequency()
    {
        var census = Taken.Value;

        var expected = new (string Cause, int Count, int Modules)[]
        {
            ("UnencodedExpressionForm", 14, 10),
            ("StringRefinementBeyondEquality", 4, 1),
            ("DefectFreedomUnproven", 2, 2),
            ("NonExactDecimalDivision", 2, 1),
            ("CivilConversion", 1, 1),
            ("UnencodableTableColumn", 1, 1),
        };

        Assert.Equal(
            expected,
            census.Ranking().Select(r => (NameOf(r.Cause), r.Count, r.Modules.Count)).ToArray());
        Assert.Equal(expected.Sum(e => e.Count), census.Rows.Count);
    }

    /// <summary>
    /// The split the recommendation ranks over: only an encoder-owned refusal is
    /// a candidate for encoder work.
    /// </summary>
    [Fact]
    public void TheCorpusRefusals_SplitIntoOwnedAndIntended()
    {
        var census = Taken.Value;

        var byOwnership = census.Ranking()
            .GroupBy(r => NameOf(r.Ownership), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(r => r.Count), StringComparer.Ordinal);

        Assert.Equal(2, byOwnership.Count);
        Assert.Equal(19, byOwnership["EncoderOwned"]);
        Assert.Equal(5, byOwnership["LanguageIntended"]);
    }

    /// <summary>
    /// The finding about the example corpus, not about the engine (#897): the
    /// shipped examples do reach refusals, and every one of them is a
    /// whole-module VC. No <c>verify</c>, <c>proof</c> or <c>conjecture</c>
    /// claim in <c>examples/</c> refuses, which is why
    /// <c>docs/generated/examples/docs.json</c> documents no refused claim and
    /// the documentation surface exercises no refusal at all.
    /// </summary>
    [Fact]
    public void TheExampleCorpus_RefusesOnlyModuleVcs_SoItsDocumentedClaimsShowNone()
    {
        var census = Taken.Value;
        var fromExamples = census.Rows
            .Where(r => r.Module.StartsWith("examples/", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(5, fromExamples.Count);
        Assert.DoesNotContain(fromExamples, r =>
            r.Entry.StartsWith("proof_", StringComparison.Ordinal)
            || r.Entry.StartsWith("conjecture_", StringComparison.Ordinal));
        Assert.All(fromExamples, r => Assert.StartsWith("vc.", r.Entry, StringComparison.Ordinal));
    }

    // ---- the instrument ----------------------------------------------------

    /// <summary>The tracked <c>.trulic</c> files, as repository-relative paths.</summary>
    /// <remarks>
    /// Asked of git rather than of a directory walk. A walk answers "what is on
    /// this disk", which includes build output and excludes nothing, and it
    /// cannot certify that the set it returns is the repository's.
    /// </remarks>
    internal static IReadOnlyList<string> TrackedModules(string repositoryRoot, string pattern = "*.trulic")
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        var invocation = new ProcessStartInfo
        {
            FileName = "git",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        invocation.ArgumentList.Add("-C");
        invocation.ArgumentList.Add(repositoryRoot);
        invocation.ArgumentList.Add("ls-files");
        invocation.ArgumentList.Add("-z");
        invocation.ArgumentList.Add("--");
        invocation.ArgumentList.Add(pattern);

        Process started;
        try
        {
            started = Process.Start(invocation)
                ?? throw new InvalidOperationException("no process was started");
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception
                                            or InvalidOperationException
                                            or PlatformNotSupportedException)
        {
            throw new InvalidOperationException(
                "`git ls-files` could not be run, so the census population cannot be taken from the "
                + "repository: " + failure.Message);
        }

        var listing = started.StandardOutput.ReadToEnd();
        started.StandardError.ReadToEnd();
        started.WaitForExit();
        if (started.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"`git ls-files` exited {started.ExitCode}, so the census population cannot be taken "
                + "from the repository.");
        }

        return listing
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(relative => File.Exists(Path.Combine(repositoryRoot, relative)))
            .Select(relative => relative.Replace('\\', '/'))
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Run the corpus and keep every refusal.
    /// </summary>
    /// <remarks>
    /// The unit of a run is a DIRECTORY, because that is the unit
    /// <c>compile verify --input</c> takes and the unit whose cross-file imports
    /// resolve. A directory whose run reports an error diagnostic is re-run one
    /// file at a time, so a fixture that only shares a folder with a
    /// deliberately-broken one is still measured. A file is measured at most
    /// once: the per-file pass runs only where the directory pass kept nothing.
    /// </remarks>
    internal static CorpusCensus Take(IReadOnlyList<string> population, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(population);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        if (population.Count == 0)
        {
            throw new InvalidOperationException(
                "the refusal census was asked for an EMPTY population. A census over no files reports "
                + "no refusals, which reads as a corpus the encoder never refuses. "
                + "`git ls-files -- *.trulic` must answer the tracked corpus.");
        }

        var units = new List<CensusUnit>();
        var rows = new List<RefusalRow>();
        var unclassified = new List<RefusalRow>();

        void Keep(VerifyRun run)
        {
            foreach (var result in run.Results.Where(r => r.State == VerificationState.Refused))
            {
                var message = result.Message ?? string.Empty;
                var cause = CauseOf(result.Reason, message);
                var row = new RefusalRow(
                    cause, Relative(repositoryRoot, result.SourceFile), result.EntryName,
                    result.Reason, message);
                if (cause is null) unclassified.Add(row); else rows.Add(row);
            }
        }

        foreach (var directory in population
            .GroupBy(DirectoryOf, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var members = directory.OrderBy(m => m, StringComparer.Ordinal).ToList();
            var (run, blocker) = Attempt(
                members.Select(m => Path.Combine(repositoryRoot, m)).ToList());

            if (blocker is null)
            {
                foreach (var member in members) units.Add(new CensusUnit(member, directory.Key, null));
                Keep(run!);
                continue;
            }

            if (members.Count == 1)
            {
                units.Add(new CensusUnit(members[0], directory.Key, blocker));
                continue;
            }

            foreach (var member in members)
            {
                var (single, singleBlocker) = Attempt(new[] { Path.Combine(repositoryRoot, member) });
                units.Add(new CensusUnit(member, member, singleBlocker));
                if (singleBlocker is null) Keep(single!);
            }
        }

        return new CorpusCensus(population, units, rows, unclassified);
    }

    /// <summary>
    /// Run one unit, returning either its results or the reason it produced
    /// none.
    /// </summary>
    /// <remarks>
    /// An error diagnostic stops the pipeline before any obligation is
    /// discharged, so such a unit contributes no verdict and is recorded as
    /// excluded rather than as a corpus that refuses nothing. A throw is
    /// recorded the same way: the census must not turn a crashed unit into a
    /// silent zero.
    /// </remarks>
    private static (VerifyRun? Run, string? Blocker) Attempt(IReadOnlyList<string> paths)
    {
        try
        {
            var run = VerifyRunner.RunFiles(paths);
            var error = run.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
            return error is null ? (run, null) : (null, $"{error.Code}: {Flatten(error.Message)}");
        }
#pragma warning disable CA1031 // A unit that throws is recorded, not rethrown: one broken fixture cannot end the census.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return (null, $"{failure.GetType().Name}: {Flatten(failure.Message)}");
        }
    }

    /// <summary>
    /// The demand-side cause a refused row names, or null when no variant of
    /// <see cref="RefusalCause"/> names it.
    /// </summary>
    /// <remarks>
    /// Each arm reads what the refusing SITE owns, so the classification follows
    /// the engine rather than restating it: the defect-freedom arm reads the
    /// reason the discharge already carries, and every other arm reads the
    /// phrase its generator writes. A refusal reworded at its site stops
    /// matching, which empties that cause and fails
    /// <see cref="EveryDeclaredCause_IsReachedByTheCorpus"/> — the direction
    /// that keeps the table honest, since a cause nothing reaches is as wrong as
    /// a refusal nothing places.
    /// </remarks>
    internal static RefusalCause? CauseOf(VerificationFailureReason? reason, string message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (reason == VerificationFailureReason.DefectFreedomUnproven)
            return RefusalCause.DefectFreedomUnproven;

        if (message.Contains("is not encoded by the SMT expression encoder", StringComparison.Ordinal))
            return RefusalCause.UnencodedExpressionForm;

        if (message.Contains("table columns could not be resolved to encodable types", StringComparison.Ordinal))
            return RefusalCause.UnencodableTableColumn;

        if (message.Contains("cannot be modeled by the string-hybrid solver", StringComparison.Ordinal))
            return RefusalCause.StringRefinementBeyondEquality;

        if (message.Contains("over Decimal is refused unless the operands are statically exact", StringComparison.Ordinal))
            return RefusalCause.NonExactDecimalDivision;

        if (message.Contains("civil conversion is not linear integer arithmetic", StringComparison.Ordinal))
            return RefusalCause.CivilConversion;

        return null;
    }

    /// <summary>The variant name a union value carries.</summary>
    internal static string NameOf(object variant)
    {
        ArgumentNullException.ThrowIfNull(variant);
        return variant.GetType().Name;
    }

    /// <summary>
    /// Every variant <see cref="RefusalCause"/> declares, read off the generated
    /// type rather than listed here.
    /// </summary>
    internal static IReadOnlyList<RefusalCause> DeclaredCauses() =>
        typeof(RefusalCause.Variants)
            .GetNestedTypes()
            .Select(variant => (RefusalCause)Activator.CreateInstance(variant)!)
            .OrderBy(NameOf, StringComparer.Ordinal)
            .ToList();

    /// <summary>The ranking, its population, and its exclusions, as Markdown.</summary>
    private static string Render(CorpusCensus census)
    {
        var text = new StringBuilder(census.RenderMarkdown());

        text.Append("\n## Reaching modules\n\n");
        foreach (var rank in census.Ranking())
        {
            text.Append(CultureInfo.InvariantCulture, $"### {NameOf(rank.Cause)} — {rank.Count}\n\n");
            foreach (var module in rank.Modules) text.Append(CultureInfo.InvariantCulture, $"- `{module}`\n");
            text.Append('\n');
        }

        text.Append("## Excluded units, by blocking diagnostic\n\n");
        foreach (var group in census.Units
            .Where(u => !u.Measured)
            .GroupBy(u => u.ExcludedBecause!.Split(':')[0], StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"- `{group.Key}` — {group.Count()} file(s)\n");
        }

        return text.ToString();
    }

    private static string DirectoryOf(string relative)
    {
        var cut = relative.LastIndexOf('/');
        return cut < 0 ? string.Empty : relative[..cut];
    }

    private static string Relative(string repositoryRoot, string sourceFile)
    {
        if (string.IsNullOrEmpty(sourceFile)) return "(unattributed)";
        return Path.IsPathRooted(sourceFile)
            ? Path.GetRelativePath(repositoryRoot, sourceFile).Replace('\\', '/')
            : sourceFile.Replace('\\', '/');
    }

    private static string Flatten(string text) =>
        text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');

    /// <summary>One tracked file and what the census did with it.</summary>
    /// <param name="Module">The file, repository-relative.</param>
    /// <param name="Unit">The run unit it was measured in.</param>
    /// <param name="ExcludedBecause">
    /// The diagnostic that stopped the unit, or null when the file was measured.
    /// </param>
    internal sealed record CensusUnit(string Module, string Unit, string? ExcludedBecause)
    {
        public bool Measured => ExcludedBecause is null;
    }

    /// <summary>One refused obligation.</summary>
    internal sealed record RefusalRow(
        RefusalCause? Cause, string Module, string Entry,
        VerificationFailureReason? Reason, string Message);

    /// <summary>One line of the ranking.</summary>
    internal sealed record CensusRank(
        RefusalCause Cause, RefusalOwnership Ownership, int Count, IReadOnlyList<string> Modules);

    /// <summary>What the corpus was refused, and over which population.</summary>
    internal sealed record CorpusCensus(
        IReadOnlyList<string> Population,
        IReadOnlyList<CensusUnit> Units,
        IReadOnlyList<RefusalRow> Rows,
        IReadOnlyList<RefusalRow> Unclassified)
    {
        public int Measured => Units.Count(u => u.Measured);

        public int Excluded => Units.Count(u => !u.Measured);

        /// <summary>
        /// The causes the corpus reached, most frequent first. Ties break on the
        /// cause name so the ranking is an order, not a set.
        /// </summary>
        public IReadOnlyList<CensusRank> Ranking() =>
            Rows
                .GroupBy(r => NameOf(r.Cause!), StringComparer.Ordinal)
                .Select(g => new CensusRank(
                    g.First().Cause!,
                    SmtEncodingPolicyFunctions.RefusalOwnershipOf(g.First().Cause!),
                    g.Count(),
                    g.Select(r => r.Module).Distinct(StringComparer.Ordinal)
                        .OrderBy(m => m, StringComparer.Ordinal).ToList()))
                .OrderByDescending(r => r.Count)
                .ThenBy(r => NameOf(r.Cause), StringComparer.Ordinal)
                .ToList();

        /// <summary>The ranking and the population it was taken over, as Markdown.</summary>
        public string RenderMarkdown()
        {
            var text = new StringBuilder();
            text.Append(CultureInfo.InvariantCulture,
                $"Population: {Population.Count} tracked `.trulic` files — {Measured} measured, {Excluded} excluded.\n\n");
            text.Append("| Rank | Refusal cause | Ownership | Count | Reaching modules |\n");
            text.Append("|---|---|---|---|---|\n");
            var rank = 0;
            foreach (var line in Ranking())
            {
                rank++;
                text.Append(CultureInfo.InvariantCulture,
                    $"| {rank} | `{NameOf(line.Cause)}` | {NameOf(line.Ownership)} | {line.Count} | {line.Modules.Count} |\n");
            }
            text.Append(CultureInfo.InvariantCulture,
                $"\nTotal refused obligations: {Rows.Count}. Unclassified: {Unclassified.Count}.\n\n");
            return text.ToString();
        }
    }
}
