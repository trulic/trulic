using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Testing.Platform.Extensions.Messages;
using Trulic.Testing.Internal;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// The dogfood gate of ADR-0025. It diffs, it does not smoke-test: the
/// framework runs over a corpus and every row it reports is compared against
/// <c>trulic compile</c> over the same corpus, on name, state, file,
/// line and column.
/// <para>
/// "Exits zero" would also be satisfied by the failure this gate exists to
/// catch. A domain assembly bound to a different <c>Trulic.Runtime</c> makes
/// discovery return nothing, and a session with no rows in it looks exactly
/// like a passing session.
/// </para>
/// <para>
/// The green corpus alone cannot separate "both agree" from "both are broken
/// the same way", so the second corpus carries a row that is false on purpose
/// and both sides must fail on it identically.
/// </para>
/// <para>
/// Agreement is scoped to rows the manifest can name. A whole-module
/// verification condition is synthesised at discharge time with no owning
/// declaration (<c>VerifyEntryNaming</c>), so the framework does not reproduce
/// it; <see cref="The_Dropped_Cli_Rows_Are_Whole_Module_Vcs_The_Manifest_Cannot_Name"/>
/// holds that boundary where a reader can see it.
/// </para>
/// </summary>
[Collection(OutOfProcessBuilds.Name)]
public class DogfoodAgreementTests
    : IClassFixture<DogfoodAgreementTests.Examples>, IClassFixture<DogfoodAgreementTests.Broken>
{
    private readonly Examples _examples;
    private readonly Broken _broken;

    public DogfoodAgreementTests(Examples examples, Broken broken)
    {
        _examples = examples;
        _broken = broken;
    }

    /// <summary>The repository's own corpus, all of which discharges.</summary>
    public sealed class Examples() : DogfoodCorpus("examples/Examples.csproj", ".", "examples");

    /// <summary>
    /// The negative corpus: one row of it is false on purpose. Its build also
    /// fails two checks that have no row in Test Explorer (ADR-0002): the
    /// branch whose only row fails is not covered, and that row blocks the
    /// mutation step.
    /// </summary>
    public sealed class Broken()
        : DogfoodCorpus(
            "src/Trulic.Testing.Tests/Dogfood/Broken/BrokenCorpus.csproj",
            "src/Trulic.Testing.Tests/Dogfood/Broken",
            "src/Trulic.Testing.Tests/Dogfood/Broken",
            [UncoveredBranch, SkippedMutation])
    {
        public const string UncoveredBranch = "TRULIC3005 Dogfood.BrokenCorpus.Pricing.Fee (11,25)";
        public const string SkippedMutation = "Mutation skipped Dogfood.BrokenCorpus.Pricing.Fee";
    }

    [Fact]
    public Task The_Examples_Corpus_Reports_Every_Row_The_Cli_Names() =>
        AssertEveryNamedRowIsReportedAsync(_examples);

    [Fact]
    public Task The_Broken_Corpus_Reports_Every_Row_The_Cli_Names() =>
        AssertEveryNamedRowIsReportedAsync(_broken);

    [Fact]
    public Task The_Examples_Corpus_Reports_The_Same_Outcomes() =>
        AssertOutcomesAgreeAsync(_examples);

    [Fact]
    public Task The_Broken_Corpus_Reports_The_Same_Outcomes() =>
        AssertOutcomesAgreeAsync(_broken);

    /// <summary>
    /// Without this the diffs above could be comparing two empty sets, which is
    /// the silent-zero failure wearing the gate's own colours.
    /// </summary>
    [Fact]
    public async Task The_Examples_Corpus_Builds_With_Mutation_And_Puts_Rows_On_Both_Sides()
    {
        Assert.True(_examples.CliExitCode == 0, _examples.CliLog);
        Assert.True(_examples.CliRecordedMutations, _examples.CliLog);

        var run = await FrameworkRunAsync(_examples);

        Assert.NotEmpty(run.Executed);
        Assert.NotEmpty(run.Claims);
        Assert.NotEmpty(_examples.CliRows);
        Assert.Equal("Passed", _examples.CliSummary?.Outcome);
        AssertCountersMatchRows(_examples);
        Assert.DoesNotContain(run.Executed, row => row.State == "Failed");
        var examplesPrefix = Path.Combine(_examples.RepositoryRoot, "examples") + Path.DirectorySeparatorChar;
        Assert.All(_examples.CliRows, row => Assert.StartsWith(examplesPrefix, row.SourceFile, StringComparison.Ordinal));
    }

    /// <summary>
    /// The negative case. Both sides must fail, on the same row, at the same
    /// position — a gate that only ever sees green cannot tell agreement from a
    /// shared blind spot.
    /// </summary>
    [Fact]
    public async Task The_Broken_Corpus_Fails_On_The_Same_Row_On_Both_Sides()
    {
        var run = await FrameworkRunAsync(_broken);

        var frameworkFailures = run.Executed.Where(row => row.State == "Failed").ToList();
        var cliFailures = _broken.CliRows.Where(row => row.State == "Failed").ToList();

        Assert.Single(frameworkFailures);
        Assert.Single(cliFailures);
        Assert.Equal(cliFailures[0], frameworkFailures[0]);
        Assert.True(_broken.CliExitCode == 1,
            "the CLI must fail on a corpus that holds a false row:\n" + _broken.CliLog);
    }

    /// <summary>
    /// The build checks sit beside the examples in TRX, and the diffs above
    /// never see them. Each is pinned here by name, outcome and position, and
    /// the summary counts them with the two examples.
    /// </summary>
    [Fact]
    public void The_Broken_Corpus_Reports_Two_Build_Failures_Beside_Its_Examples()
    {
        var pricing = Path.Combine(_broken.ProjectDirectory, "Pricing.trulic");

        Assert.Equal(
            [
                new BuildCheckRow(Broken.UncoveredBranch, "Failed", pricing, 11, 25),
                new BuildCheckRow(Broken.SkippedMutation, "Failed", pricing, 14, 38),
            ],
            _broken.CliBuildChecks);
        Assert.Equal(new TrxSummary("Failed", Total: 4, Passed: 1, Failed: 3, Error: 0, NotExecuted: 0), _broken.CliSummary);
        AssertCountersMatchRows(_broken);
    }

    /// <summary>
    /// A <c>verify … forall</c> row exists on both sides and lands
    /// at the same place, and the two deliberately disagree on state: the CLI
    /// discharges the claim, the manifest cannot, so the framework skips it
    /// (ADR-0024). The location is therefore all that is comparable, and the
    /// skip itself is asserted rather than assumed.
    /// </summary>
    [Fact]
    public async Task Every_Claim_Row_Is_Skipped_At_The_Position_The_Cli_Reports()
    {
        var run = await FrameworkRunAsync(_examples);
        var cli = Named(_examples, run.ClaimNames);

        Assert.NotEmpty(run.Claims);
        Assert.All(run.Claims, row => Assert.Equal("Skipped", row.State));
        AssertSameRows(
            "forall claim rows",
            cli.Select(Position).ToList(),
            run.Claims.Select(Position).ToList());
    }

    /// <summary>
    /// The scope boundary, stated where it can fail. The gate drops the CLI's
    /// whole-module verification conditions before diffing, so it must also
    /// show that the drop hides nothing: no dropped row is a row the manifest
    /// could have named.
    /// </summary>
    [Fact]
    public async Task The_Dropped_Cli_Rows_Are_Whole_Module_Vcs_The_Manifest_Cannot_Name()
    {
        var run = await FrameworkRunAsync(_examples);

        var nameable = new HashSet<string>(
            run.EntryNames.Concat(run.ClaimNames), StringComparer.Ordinal);
        var dropped = _examples.CliRows.Where(row => !NamedByTheManifest(row)).ToList();

        Assert.NotEmpty(dropped);
        Assert.All(dropped, row => Assert.DoesNotContain(row.Name, nameable));
    }

    /// <summary>
    /// A manifest the framework could not read becomes an error row with no
    /// position, which no diff above can classify. Naming that state here keeps
    /// it from being read as agreement.
    /// </summary>
    [Fact]
    public async Task Neither_Corpus_Produces_A_Discovery_Problem()
    {
        foreach (var corpus in new DogfoodCorpus[] { _examples, _broken })
        {
            var run = await FrameworkRunAsync(corpus);
            Assert.Empty(run.Problems);
        }
    }

    /// <summary>
    /// Membership and position, with the CLI side read from the CLI alone. A
    /// row the framework silently loses cannot shrink this expectation with it
    /// — which is exactly the failure a set filtered by the framework's own
    /// findings would absorb.
    /// </summary>
    private async Task AssertEveryNamedRowIsReportedAsync(DogfoodCorpus corpus)
    {
        var run = await FrameworkRunAsync(corpus);

        AssertSameRows(
            "rows the manifest names",
            corpus.CliRows.Where(NamedByTheManifest).Select(Position).ToList(),
            run.Executed.Concat(run.Claims).Select(Position).ToList());
    }

    /// <summary>
    /// The outcome of every executed row. Claims are left out because the two
    /// sides differ on them by design, and membership is already pinned above.
    /// </summary>
    private async Task AssertOutcomesAgreeAsync(DogfoodCorpus corpus)
    {
        var run = await FrameworkRunAsync(corpus);

        AssertSameRows("verify rows", Named(corpus, run.EntryNames), run.Executed);
    }

    /// <summary>
    /// The TRX summary counts the same rows, with the same outcomes, as the
    /// examples and build checks the reader classified.
    /// </summary>
    private static void AssertCountersMatchRows(DogfoodCorpus corpus)
    {
        var summary = Assert.IsType<TrxSummary>(corpus.CliSummary);
        var outcomes = corpus.CliRows.Select(row => DogfoodCorpus.TrxOutcome(row.State))
            .Concat(corpus.CliBuildChecks.Select(check => check.Outcome))
            .ToList();
        int Count(string outcome) => outcomes.Count(o => o == outcome);

        Assert.Equal(
            summary,
            new TrxSummary(
                summary.Outcome,
                outcomes.Count,
                Count("Passed"),
                Count("Failed"),
                Count("Error"),
                Count("NotExecuted")));
    }

    /// <summary>
    /// Whether the manifest can hold a name for this row. A whole-module
    /// verification condition is synthesised at discharge time with no owning
    /// declaration (<c>VerifyEntryNaming</c>), and the discharge engine names it
    /// with this prefix.
    /// </summary>
    private static bool NamedByTheManifest(CorpusRow row) =>
        !row.Name.StartsWith("vc.", StringComparison.Ordinal);

    private static void AssertSameRows(
        string subject, List<CorpusRow> cli, List<CorpusRow> framework)
    {
        var onlyInCli = cli.Except(framework).ToList();
        var onlyInFramework = framework.Except(cli).ToList();

        Assert.True(
            onlyInCli.Count == 0 && onlyInFramework.Count == 0 && cli.Count == framework.Count,
            $"the framework and `trulic compile` disagree on {subject} "
            + $"({cli.Count} from the CLI, {framework.Count} from the framework)."
            + Listed("only `trulic compile` reports", onlyInCli)
            + Listed("only the framework reports", onlyInFramework));
    }

    private static string Listed(string heading, List<CorpusRow> rows) =>
        rows.Count == 0
            ? string.Empty
            : Environment.NewLine + heading + ":" + Environment.NewLine
              + string.Join(Environment.NewLine, rows.OrderBy(r => r.ToString(), StringComparer.Ordinal));

    /// <summary>The CLI rows the manifest also names.</summary>
    private static List<CorpusRow> Named(DogfoodCorpus corpus, IReadOnlyCollection<string> names)
    {
        var wanted = new HashSet<string>(names, StringComparer.Ordinal);
        return corpus.CliRows.Where(row => wanted.Contains(row.Name)).ToList();
    }

    private static CorpusRow Position(CorpusRow row) => row with { State = string.Empty };

    private static async Task<FrameworkRun> FrameworkRunAsync(DogfoodCorpus corpus)
    {
        Assert.True(corpus.BuildSucceeded, corpus.BuildLog);

        var sweep = ManifestSweepBuilder.Sweep(corpus.OutputDirectory);
        var entries = sweep.Entries.ToDictionary(
            entry => VerificationNodes.Uid(entry.TargetFunction, entry.Name),
            entry => entry.Name,
            StringComparer.Ordinal);
        var claims = sweep.Descriptors.ToDictionary(
            claim => VerificationNodes.Uid(claim.TargetFunction, claim.Name),
            claim => claim.Name,
            StringComparer.Ordinal);

        var nodes = await MtpHarness
            .RunAsync(new TrulicTestFramework(corpus.OutputDirectory))
            ;

        var executed = new List<CorpusRow>();
        var claimRows = new List<CorpusRow>();
        var problems = new List<string>();

        foreach (var node in nodes)
        {
            var uid = node.Uid.Value;
            if (entries.TryGetValue(uid, out var entryName))
                executed.Add(Row(node, entryName, corpus.RepositoryRoot));
            else if (claims.TryGetValue(uid, out var claimName))
                claimRows.Add(Row(node, claimName, corpus.RepositoryRoot));
            else
                problems.Add(uid);
        }

        return new FrameworkRun(
            executed, claimRows, problems, entries.Values.ToList(), claims.Values.ToList());
    }

    private static CorpusRow Row(TestNode node, string name, string baseDirectory)
    {
        var location = node.Properties.Single<TestFileLocationProperty>();
        return new CorpusRow(
            name,
            StateWord(node),
            DogfoodCorpus.Canonical(location.FilePath, baseDirectory),
            location.LineSpan.Start.Line,
            location.LineSpan.Start.Column);
    }

    /// <summary>
    /// The four-state word a platform state stands for. This is the inverse of
    /// the mapping the framework applies, written out here so the diff reads in
    /// the domain's vocabulary; <c>OutcomeMappingTests</c> pins the mapping
    /// itself against the policy.
    /// </summary>
    private static string StateWord(TestNode node) =>
        node.Properties.Single<TestNodeStateProperty>() switch
        {
            PassedTestNodeStateProperty => "Verified",
            FailedTestNodeStateProperty => "Failed",
            ErrorTestNodeStateProperty => "Unverified",
            SkippedTestNodeStateProperty => "Skipped",
            var other => throw new InvalidOperationException(
                $"the framework reported '{other.GetType().Name}', which no Trulic state names"),
        };

    private sealed record FrameworkRun(
        List<CorpusRow> Executed,
        List<CorpusRow> Claims,
        List<string> Problems,
        List<string> EntryNames,
        List<string> ClaimNames);
}
