using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DotNet.Globbing;
using Trulic.Compiler.Analysis.Mutation;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The gate under <c>docs/testing/mutation-blind-spot-map.md</c>.
///
/// <para>A map of what a mutation catalog cannot reach is worth nothing if the
/// catalog can grow without the map noticing — that is the same defect the map
/// describes, wearing the map's own clothes. So the map states its COVERED half
/// in marker-delimited blocks and this class re-derives each one from the owner
/// rather than from the map: the operator catalog from <see cref="MutationOp"/>
/// by reflection, Stryker's scope and exclusion globs from
/// <c>stryker-config.json</c>, its triggers and shard matrix from
/// <c>mutation.yml</c>, and its triggers, the per-PR gate modes and the
/// projects in neither catalog from <c>dotnet-tests.yml</c> crossed with the
/// source tree. Every comparison is exact set or sequence equality, never
/// containment: a block that lists nothing must fail, a block that lists
/// something the owner dropped must fail too, and a block naming one key twice
/// must fail rather than letting the last row win.</para>
///
/// <para><b>It asks the libraries rather than deciding for them.</b> Globs go
/// to DotNet.Glob, which is what Stryker's own <c>FilePattern</c> parses with,
/// and the workflows are read as YAML by YamlDotNet. A gate must not
/// re-implement the dialect it reads: a private matcher written from
/// DotNet.Glob's documentation produced three rounds of defects from one cause
/// here, and it is the same finding #815 recorded for a hand-rolled YAML
/// reader. Both sides of a comparison must come from a real owner, and a
/// re-implementation is one more copy of the author's model, not an owner.</para>
///
/// <para><b>Why this sits in the E2E project.</b> Most of the owners are repo
/// files and the subject is another, so the gate is file I/O throughout;
/// <c>Trulic.Compiler.Tests</c> is the no-file-I/O unit project (AGENTS.md
/// § Compiler). This project already reads the tree through
/// <c>GoldenFile.RepoRoot()</c> and already sees <c>Trulic.Compiler</c>'s
/// internals, so no new plumbing is needed for the reflection side.</para>
///
/// <para><b>What it does not hold.</b> The map's UNCOVERED half — the fault
/// classes each catalog cannot derive — is judgement, and nothing here re-takes
/// it. Neither is a member of the operator union widened IN PLACE, which
/// changes what an operator edits while the member set stands. Both asymmetries
/// are stated in the map rather than hidden.</para>
/// </summary>
public class MutationBlindSpotMapTests
{
    [Fact]
    public void MapOwnershipSummary_NamesBothStrykerConfigs()
        => AssertMapOwnershipSummaryNames(WorkflowMutationThresholdTests.ActiveConfigPaths());

    [Fact]
    public void MapOwnershipSummary_RejectsANewInvokedConfig()
    {
        var active = WorkflowMutationThresholdTests.ActiveConfigPaths(
            ["--config-file", "stryker-runtime-config.json", "--config-file", "third-stryker-config.json"]);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertMapOwnershipSummaryNames(active));
    }

    private static void AssertMapOwnershipSummaryNames(IEnumerable<string> expected)
    {
        var map = File.ReadAllText(RepoFile(MapPath));
        var start = map.IndexOf("**Gated.**", StringComparison.Ordinal);
        Assert.True(start >= 0, MapPath + " has no **Gated.** ownership paragraph.");
        var paragraph = map[start..];
        var end = Regex.Match(paragraph, @"\r?\n\r?\n").Index;
        var configs = Regex.Matches(paragraph[..end], @"`(?<path>[^`]*stryker[^`]*-config\.json)`")
            .Select(match => match.Groups["path"].Value)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(expected, configs);
    }

    private const string MapPath = "docs/testing/mutation-blind-spot-map.md";
    private const string StrykerConfigPath = "stryker-config.json";
    private const string MutationWorkflowPath = ".github/workflows/mutation.yml";
    private const string TestWorkflowPath = ".github/workflows/dotnet-tests.yml";
    private const string ToolManifestPath = ".config/dotnet-tools.json";
    private const string PackageVersionsPath = "src/Directory.Packages.props";

    /// <summary>Every token the map wraps in backticks, in source order.</summary>
    private static readonly Regex BacktickToken = new(@"`([^`\n]+)`", RegexOptions.Compiled);

    /// <summary>
    /// One <c>--mutate "&lt;glob&gt;"</c> argument. This and the gate pattern
    /// below read a SHELL command line, which YAML hands over as one opaque
    /// scalar; the document structure around them is read by YamlDotNet.
    /// </summary>
    private static readonly Regex MutateGlob = new(@"--mutate\s+""([^""]+)""", RegexOptions.Compiled);

    /// <summary>
    /// Every mention of the fault set, anywhere on a line. This is the
    /// POPULATION the derived fault modes are taken over, and each occurrence
    /// must match one of the permitted forms below or the line is refused.
    /// </summary>
    /// <remarks>
    /// The fallthrough is refusal, for the reason AGENTS.md § Testing gives for
    /// deriving a gate's axis rather than enumerating it: what is permitted
    /// here is a handful of forms and can be listed, what is forbidden is the
    /// rest of Python and cannot.
    /// </remarks>
    private static readonly Regex FaultToken = new(@"\bfaults\b", RegexOptions.Compiled);

    /// <summary>
    /// The canonical raise: a whole statement, keyed by the mode its annotation
    /// names. Anchored deliberately — a raise sharing its line with anything
    /// else is not this form, so <c>if cond: faults["mode"] = …</c> is refused
    /// rather than read, and the guard this gate states stays the guard the
    /// script enforces.
    /// </summary>
    private static readonly Regex FaultMode = new(@"^faults\[""(?<mode>[^""]+)""\] = ", RegexOptions.Compiled);

    /// <summary>The condition a fault is raised under, at the script's top level.</summary>
    private static readonly Regex FaultGuard = new(@"^if (?<condition>.+):$", RegexOptions.Compiled);

    /// <summary>The one line that may create the fault set.</summary>
    private static readonly Regex FaultInit = new(@"^faults = \{\}$", RegexOptions.Compiled);

    /// <summary>
    /// The permitted READS. The accessor forms are suffixes of the token, since
    /// the summary line carries prose around its join and prose is free to move;
    /// the two truth tests are whole statements, because <c>faults:</c> is also
    /// how Python spells an annotated assignment and a walrus, and a read that
    /// admits a write is not a read.
    /// </summary>
    private static readonly Regex FaultRead = new(
        @"\bfaults(\.values\(\)|\.items\(\)|\.keys\(\))|^if (not )?faults:$", RegexOptions.Compiled);

    /// <summary>
    /// A binding of the name past its single creation — plain, augmented,
    /// annotated, walrus. The read allowlist below refuses every one of these on
    /// its own, so this adds NO refusal power: it exists for the message, since
    /// "not a permitted read" is a poor description of a rebind that replaces the
    /// set with whatever an expression produced. Deleting it changes no verdict.
    /// </summary>
    private static readonly Regex FaultRebind = new(
        @"\bfaults\s*(:\s*[^=]*)?[-+*/|&^%@]?(?<![=!<>])=(?!=)", RegexOptions.Compiled);

    /// <summary>
    /// The spellings of stopping early that the publishing job's scripts use.
    /// A refusal reached without the fault set declines publication with no mode
    /// to state, so the job gets one exit and it is held to the faults it
    /// reports — in the shell steps as much as in the Python, since both run
    /// before the commit.
    /// </summary>
    /// <remarks>
    /// <b>This is an enumeration and cannot be total.</b> A language offers
    /// unbounded ways to stop — a call, an uncaught raise, a failing builtin —
    /// so no pattern over the text closes the set, and a new spelling passes.
    /// The property is held behaviourally instead, by the grid in
    /// <see cref="WorkflowMutationHonestyTests"/> — but only over the AGGREGATE
    /// step, which is the step that grid runs: a run whose aggregate does not
    /// publish must annotate and fail, whatever it stopped with. A later step
    /// stopping early is outside both, and is named in "What it cannot reach"
    /// below. This scan earns its place by firing at the edit rather than at the
    /// scheduled run, and is worth extending when a new spelling appears — but it
    /// is a helper, and over the step it covers the grid is the gate.
    /// </remarks>
    private static readonly Regex ScriptExit = new(
        @"\b(sys\.exit|os\._exit|SystemExit|exit|quit)\b", RegexOptions.Compiled);

    /// <summary>A <c>compile mutate</c> invocation, with the mode it runs in.</summary>
    private static readonly Regex MutateGate = new(
        @"compile mutate --input src/(?<project>[\w.]+).*?(?<mode>--fail-on-new|--fail-on indistinguishable)",
        RegexOptions.Compiled);

    /// <summary>One name of the aggregate's <c>MARKERS</c> tuple.</summary>
    private static readonly Regex MarkerName = new(@"""([\w-]+)""", RegexOptions.Compiled);

    /// <summary>A Markdown link whose target is a path in this repository.</summary>
    private static readonly Regex RelativeMarkdownLink = new(
        @"\]\((?!https?:|mailto:)([^)#]+)(?:#[^)]*)?\)", RegexOptions.Compiled);


    [Fact]
    public void MapsOperatorCatalog_IsExactlyTheMutationOpMembers()
    {
        var declared = Enum.GetNames<MutationOp>()
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var mapped = TokensIn("derived:mutation-op")
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(mapped);
        Assert.Equal(declared, mapped);
    }

    [Fact]
    public void MapsStrykerScope_IsExactlyTheConfiguredScope() =>
        AssertBlockMatches("derived:stryker-scope", ConfiguredScope());

    [Fact]
    public void MapsRuntimeStrykerScope_IsExactlyTheConfiguredScope() =>
        AssertBlockMatches("derived:runtime-stryker-scope", ConfiguredScope("stryker-runtime-config.json"));

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void SummaryNamesBothStrykerMeasurementsAndTheirPublishedSurfaces(string newline)
    {
        var rows = SummaryRows(File.ReadAllText(RepoFile(MapPath)).ReplaceLineEndings(newline));

        Assert.Equal("C# source of `Trulic.Compiler` and `Trulic.Runtime`", rows["Mutates"][0]);
        Assert.Equal(
            "the README badge and per-shard table; separate Runtime report artifact",
            rows["Published as"][0]);
        Assert.Equal(
            "the compiler badge and table are withheld when the aggregate raises a derived fault; "
            + "the Runtime job fails on an invalid report and uploads it for inspection",
            rows["Can fail the build"][0]);
    }

    private static Dictionary<string, string[]> SummaryRows(string source)
    {
        var map = source.ReplaceLineEndings("\n");
        var tableStart = map.IndexOf("| | Stryker.NET |", StringComparison.Ordinal);
        var tableEnd = map.IndexOf("\n\n", tableStart, StringComparison.Ordinal);
        Assert.True(tableStart >= 0 && tableEnd > tableStart, "The mutation summary table is absent or unterminated.");
        var summary = map[tableStart..tableEnd];
        return summary.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith('|') && !line.StartsWith("|---", StringComparison.Ordinal))
            .Select(line => line.Trim('|').Split('|').Select(cell => cell.Trim()).ToArray())
            .Where(cells => cells.Length == 3 && cells[0].Length > 0)
            .ToDictionary(cells => cells[0], cells => cells[1..], StringComparer.Ordinal);
    }

    /// <summary>
    /// The badge sentence states a SCOPE — which project is mutated, and which
    /// suites judge it — and <c>stryker-config.json</c> owns both.
    ///
    /// <para>Without this the block is derived in name only.
    /// <see cref="Readme_QuotesTheMapsBadgeSentenceOutsideTheRewrittenBlocks"/>
    /// holds the map's copy and the README's EQUAL, which reports a drift
    /// between them and cannot report a scope that is wrong in both at once:
    /// one claim compared with itself, in a block whose marker says derived.
    /// The reading the sentence then draws from that scope — floor, not
    /// measure — has no owner to ask and is stated in the map as ungated.</para>
    ///
    /// <para>The comparison is over the block's backticked tokens and is exact,
    /// which is this class's rule for every other block and the only form that
    /// closes three escapes at once. Containment cannot see a name the config
    /// does not set, and the sentence claims to state the scope rather than to
    /// mention it. A substring cannot see an identifier BOUNDARY either, and
    /// this scope has the trap at both ends: the project's name is a prefix of
    /// its suite's, and the suite's name is a prefix of a real sibling project's
    /// (<c>Trulic.Compiler.Tests.E2E</c>) — while a leading word boundary is
    /// satisfied by a preceding dot, so a qualified impostor passes that too. A
    /// token compared whole has no ends to escape past.</para>
    /// </summary>
    [Fact]
    public void MapsBadgeSentence_NamesTheScopeTheConfigSets()
    {
        var scope = ConfiguredScope();
        var owned = scope["project"]
            .Concat(scope["test-projects"])
            .Select(path => Path.GetFileNameWithoutExtension(path)!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        var named = TokensIn("derived:badge-sentence")
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(owned);
        Assert.Equal(owned, named);
    }

    [Fact]
    public void MapsStrykerTriggers_AreExactlyTheWorkflowsOwn() =>
        AssertBlockMatches("derived:stryker-triggers", TriggerKeys(MutationWorkflowPath));

    [Fact]
    public void MapsStrykerSchedule_IsExactlyTheWorkflowsCron() =>
        AssertBlockMatches("derived:stryker-schedule", ScheduleCrons());

    [Fact]
    public void MapsStrykerFailModes_AreExactlyTheAggregatesOwn() =>
        AssertBlockMatches("derived:stryker-fail-modes", StrykerFailModes());

    [Fact]
    public void MapsGateTriggers_AreExactlyTheTestWorkflowsOwn() =>
        AssertBlockMatches("derived:gate-triggers", TriggerKeys(TestWorkflowPath));

    [Fact]
    public void MapsGateModes_AreExactlyThePerPullRequestGates() =>
        AssertBlockMatches("derived:mutate-gate", GateModes());

    /// <summary>
    /// The shard matrix is a hand-written list of subtree globs and
    /// <c>stryker-config.json</c>'s <c>project</c> says nothing about it, so a
    /// file added to the mutated project is inside <c>project</c> and outside
    /// every shard until someone edits the matrix — silently unmutated while
    /// the badge keeps reading "Trulic.Compiler".
    ///
    /// <para>The comparison is per FILE, not per directory. A shard glob
    /// narrowed within a subtree it already names (<c>**/Analysis/**/*.cs</c>
    /// to <c>**/Analysis/Binding/**/*.cs</c>) leaves the subtree list
    /// unchanged, so only file identity can see it.</para>
    ///
    /// <para>The shards must PARTITION the mutable set, not merely cover it.
    /// The aggregate sums every shard's report, so a file two shards both
    /// mutate has its mutants counted twice in the published score — and a
    /// dropped exclusion is exactly how that arises.</para>
    /// </summary>
    [Fact]
    public void ShardMatrix_PartitionsEveryMutableSourceFile()
    {
        var mutable = MutableSourceFiles(MutatedProjectDirectory());
        var shards = ShardEntries();
        var shardsPerFile = mutable.ToDictionary(
            path => path,
            path => shards.Where(shard => shard.Reaches(path)).Select(shard => shard.Name).ToList(),
            StringComparer.Ordinal);

        Assert.NotEmpty(mutable);
        Assert.Empty(shardsPerFile
            .Where(entry => entry.Value.Count == 0)
            .Select(entry => entry.Key + " is inside the mutated project and outside every shard"));
        Assert.Empty(shardsPerFile
            .Where(entry => entry.Value.Count > 1)
            .Select(entry => entry.Key + " is mutated by " + string.Join(" and ", entry.Value)));
    }

    [Fact]
    public void MapsMutatedSubtrees_AreExactlyTheShardedOnes()
    {
        var project = MutatedProjectDirectory();
        var sharded = ShardedSubtrees();
        var mapped = TokensIn("derived:stryker-subtrees")
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(sharded);
        Assert.Equal(sharded, mapped);
        // A glob naming a directory the project does not have would otherwise
        // pass: the map would list it and the file sweep would never miss it.
        Assert.All(sharded, name => Assert.True(
            Directory.Exists(Path.Combine(project, name)),
            "Shard glob names '" + name + "', which is not a directory of the mutated project."));
    }

    /// <summary>
    /// The projects neither gate touches. A hand-kept list here would go stale
    /// on the day a project is added — which is the one edit that puts new
    /// source outside both catalogs, and so the one the map exists to report.
    /// </summary>
    [Fact]
    public void MapsUnmeasuredProjects_AreExactlyThoseInNeitherCatalog()
    {
        var unmeasured = ProjectsInNeitherCatalog();
        var mapped = TokensIn("derived:neither-catalog")
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(unmeasured);
        Assert.Equal(unmeasured, mapped);
    }

    /// <summary>
    /// The README's one-sentence reading of the badge is the map's own
    /// sentence, quoted. Two copies of one claim with nothing comparing them is
    /// the defect the map is about, so the map owns the wording and the README
    /// is checked against it.
    ///
    /// <para>The sentence and the pointer both sit outside the marker blocks on
    /// purpose: the aggregate rewrites everything between those markers and
    /// commits it to <c>main</c>, so neither would survive a run from inside
    /// one. Which markers those are comes from the aggregate rather than from a
    /// pair of names written here, so a rename moves this with it.</para>
    /// </summary>
    [Fact]
    public void Readme_QuotesTheMapsBadgeSentenceOutsideTheRewrittenBlocks()
    {
        var readme = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "README.md"));
        var outsideMarkers = StripMarkerBlocks(readme, [.. AggregateMarkers()]);
        var sentence = string.Join(" ", BlockLines("derived:badge-sentence"));

        // A Regex.Replace that matches nothing is a silent no-op, which would
        // leave this asserting only that the README mentions the map somewhere.
        Assert.NotEqual(readme, outsideMarkers);

        Assert.NotEmpty(sentence);
        Assert.Contains(sentence, outsideMarkers, StringComparison.Ordinal);
        Assert.Contains(MapPath, outsideMarkers, StringComparison.Ordinal);
    }

    /// <summary>
    /// The committed README carries exactly one writable block per marker the
    /// aggregate rewrites: one start, one end, opened before it closes, and clear
    /// of the other marker's block.
    ///
    /// <para><b>Why here and not only in the grid.</b>
    /// <see cref="WorkflowMutationHonestyTests"/> runs the aggregate's own script
    /// over synthetic surfaces and is the authority on what a run DOES with one.
    /// It never reads this file. A README that loses its surface therefore merges
    /// green, and from the next scheduled run onward the aggregate refuses to
    /// publish — correctly — so the badge freezes at its last value with nothing
    /// but an annotation in a run summary to say why. This fires at the edit
    /// instead, which is the argument <see cref="ScriptExit"/> already makes for
    /// the scan beside it.</para>
    ///
    /// <para>Counted by DELIMITER, not by matched pair: the aggregate's pattern
    /// is non-greedy, so it returns one match for <c>start start end end</c> as
    /// well as for <c>start end</c>, and only a count of the delimiters
    /// distinguishes them.</para>
    ///
    /// <para><b>What it does not hold.</b> This states the shape a run can write
    /// to; it does not run the aggregate, so it cannot report that the aggregate
    /// began demanding more of the file than this asks. The grid holds the rule,
    /// this holds the file, and the two are separate claims on purpose — a copy
    /// of the script here would be one more private model of it.</para>
    ///
    /// <para><b>The grid is the backstop for that, and only where a fixture
    /// distinguishes the new demand.</b> A demand some cell violates reddens
    /// there; a demand every fixture happens to satisfy — and the committed
    /// README does not — leaves both gates green together. That takes a
    /// deliberate script edit rather than an ordinary README edit, which is why
    /// it is narrow, and it is a residual rather than a covered case.</para>
    ///
    /// <para><b>And a shape on neither side is held by neither.</b> The grid
    /// answers for the arrangements its axis names; this answers for the three
    /// properties above. An arrangement that is on no axis value and violates
    /// none of these three passes both. Adding an axis value
    /// closes the instance; nothing here closes the class.</para>
    /// </summary>
    [Fact]
    public void Readme_CarriesOneWritableBlockPerMarker()
    {
        var readme = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "README.md"));
        var blocks = new List<(string Marker, int Start, int End)>();

        foreach (var marker in AggregateMarkers())
        {
            var opens = Occurrences(readme, "<!-- " + marker + ":start -->");
            var closes = Occurrences(readme, "<!-- " + marker + ":end -->");

            Assert.True(
                opens.Count == 1 && closes.Count == 1,
                "README.md carries " + opens.Count + " '" + marker + ":start' and " + closes.Count
                + " '" + marker + ":end'. The aggregate rewrites the first pair and leaves every "
                + "other delimiter where it is, so any other count publishes a fresh block beside "
                + "one no run will ever refresh.");

            Assert.True(
                opens[0] < closes[0],
                "README.md closes the " + marker + " block at " + closes[0] + " and opens it at "
                + opens[0] + ". A rewrite spans start to end, so a reversed pair accepts nothing "
                + "while every marker it looks for is in the file.");

            blocks.Add((marker, opens[0], closes[0]));
        }

        Assert.NotEmpty(blocks);
        Assert.Empty(blocks
            .SelectMany(block => blocks
                .Where(other => other.Marker != block.Marker
                    && block.Start < other.End && other.Start < block.End)
                .Select(other => "README.md runs the " + block.Marker + " block through the "
                    + other.Marker + " block. The two rewrites run in sequence over one text, so "
                    + "the first swallows the second's markers and the second matches nothing."))
            .Distinct(StringComparer.Ordinal));
    }

    /// <summary>
    /// Every relative Markdown link in the README resolves. The map is named
    /// from two places in that file — the sentence beside the badge and the
    /// closing caveat — and the assertion above is satisfied by either alone,
    /// so renaming the map while updating one copy would leave the other
    /// pointing at nothing.
    /// </summary>
    [Fact]
    public void Readme_LinksToFilesThatExist()
    {
        var root = GoldenFile.RepoRoot();
        var targets = RelativeMarkdownLink
            .Matches(File.ReadAllText(Path.Combine(root, "README.md")))
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(targets);
        Assert.Empty(targets
            .Where(target => !File.Exists(Path.Combine(root, target.Replace('/', Path.DirectorySeparatorChar))))
            .Select(target => "README.md links to " + target + ", which does not exist"));
    }

    /// <summary>
    /// The sweep matches globs with DotNet.Glob because that is what Stryker's
    /// own <c>FilePattern</c> parses with — which is only true of the version
    /// Stryker actually carries. Nothing in the build graph enforces that:
    /// <c>dotnet-stryker</c> is a tool, so its dependencies never enter the
    /// solution, and this package reference is resolved independently.
    ///
    /// <para>So the correspondence is recorded as a pair and asserted. Bumping
    /// either pin alone fails here, naming the other; that is the moment to
    /// re-check which DotNet.Glob the new Stryker resolves and move both.</para>
    /// </summary>
    [Fact]
    public void GlobLibrary_IsPinnedAgainstTheStrykerItMirrors()
    {
        const string strykerVersion = "4.14.2";
        const string globVersion = "3.1.3";

        using var tools = JsonDocument.Parse(File.ReadAllText(RepoFile(ToolManifestPath)));
        var pinnedStryker = tools.RootElement
            .GetProperty("tools").GetProperty("dotnet-stryker").GetProperty("version").GetString();

        var pinnedGlob = PackageVersionOf("DotNet.Glob");

        Assert.True(
            pinnedStryker == strykerVersion && pinnedGlob == globVersion,
            $"This gate mirrors dotnet-stryker {strykerVersion}, which matches globs with DotNet.Glob "
            + $"{globVersion}. The tree now pins stryker {pinnedStryker} and DotNet.Glob {pinnedGlob}. "
            + "Check which DotNet.Glob the new Stryker resolves, move both pins and this pair together.");
    }

    // ---- the owners ----------------------------------------------------------

    private static string MutatedProjectDirectory() => Path.Combine(
        GoldenFile.RepoRoot(),
        "src",
        Path.GetFileNameWithoutExtension(ConfiguredScope()["project"][0]));

    private static SortedDictionary<string, List<string>> ConfiguredScope(string path = StrykerConfigPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(RepoFile(path)));
        var config = doc.RootElement.GetProperty("stryker-config");

        return new SortedDictionary<string, List<string>>(StringComparer.Ordinal)
        {
            ["project"] = [config.GetProperty("project").GetString()!],
            ["test-projects"] = [.. config.GetProperty("test-projects").EnumerateArray().Select(e => e.GetString()!)],
            ["mutation-level"] = [config.GetProperty("mutation-level").GetString()!],
            ["thresholds.break"] = [config.GetProperty("thresholds").GetProperty("break").GetRawText()],
            ["mutate"] = [.. config.GetProperty("mutate").EnumerateArray().Select(e => e.GetString()!)],
        };
    }

    /// <summary>
    /// The keys of a workflow's <c>on:</c> mapping. Trigger KEYS only — a
    /// branch filter or a job-level draft guard lives elsewhere in the file and
    /// is cited in the map rather than derived here.
    /// </summary>
    private static SortedDictionary<string, List<string>> TriggerKeys(string workflowPath)
    {
        // Through the representation model rather than a deserializer: `on` is
        // a YAML 1.1 boolean, and a typed load hands back True as the key.
        var on = Child(WorkflowRoot(workflowPath), "on") as YamlMappingNode;
        Assert.True(on is not null, workflowPath + " has no top-level 'on:' mapping to read triggers from.");

        var triggers = KeysOf(on!);

        Assert.NotEmpty(triggers);
        return new SortedDictionary<string, List<string>>(StringComparer.Ordinal) { ["on"] = triggers };
    }

    /// <summary>
    /// The cron expressions the workflow schedules itself on. The trigger block
    /// above derives that <c>schedule</c> is a key; this derives the cadence that
    /// key sets, so the one word a reader would otherwise write for it in prose
    /// has an owner that fails when the cron moves.
    ///
    /// <para>Every entry must carry a <c>cron</c>. A schedule entry read as
    /// nothing would drop a cadence the workflow runs on out of the block while
    /// the comparison stayed green, which is the same silence as omitting it.</para>
    /// </summary>
    private static SortedDictionary<string, List<string>> ScheduleCrons()
    {
        var on = Child(WorkflowRoot(MutationWorkflowPath), "on") as YamlMappingNode;
        Assert.True(on is not null, MutationWorkflowPath + " has no top-level 'on:' mapping.");

        var entries = Child(on!, "schedule") as YamlSequenceNode;
        Assert.True(
            entries is not null,
            MutationWorkflowPath + " has no 'on.schedule' sequence, so the map's cadence block "
            + "would state a cadence nothing runs on.");

        var crons = entries!.Children
            .Select(entry => Scalar(entry, "cron"))
            .OfType<string>()
            .OrderBy(cron => cron, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            crons.Count == entries.Children.Count && crons.Count > 0,
            MutationWorkflowPath + " schedules " + entries.Children.Count + " entries and "
            + crons.Count + " of them carry a `cron`. An entry this reads as nothing is a "
            + "cadence the workflow keeps and the map does not state.");

        return new SortedDictionary<string, List<string>>(StringComparer.Ordinal) { ["schedule"] = crons };
    }

    /// <summary>
    /// Every way the scheduled run can refuse to publish: the mode the aggregate
    /// keys its fault under, and the condition that raises it.
    ///
    /// <para>Reading the guard rather than the message is deliberate: a message
    /// carries interpolated run values and would compare a different string on
    /// every run, and it is the CONDITION that says when the run refuses.</para>
    ///
    /// <para><b>The population is every line of the publishing job's scripts
    /// that names the set.</b> Each must match a permitted form — the one
    /// creation, a whole-statement raise under a top-level <c>if</c>, or one of
    /// the reads — and an unrecognised one fails by name. A rebind is refused
    /// before that only to name what it is; the reads would refuse it anyway.</para>
    ///
    /// <para><b>What it cannot reach</b>, and none of it is inside that
    /// population. A write through a name never spelled literally,
    /// <c>globals()["fau" + "lts"]</c>. A step that is an action rather than a
    /// <c>run</c> script, which is not read. A step's own <c>if:</c>, which can
    /// skip the commit with every line here intact. A later step replacing its
    /// own shell — <c>exec /bin/true</c> as the commit step's first line — which
    /// this scan admits and the grid does not run. And the exit spellings above,
    /// which are an enumeration rather than a closed set. Inside the
    /// population every shape probed refuses; the probes are listed in the pull
    /// request, since a list of shapes here could not fail when the forms
    /// move.</para>
    /// </summary>
    private static SortedDictionary<string, List<string>> StrykerFailModes()
    {
        var lines = string.Join("\n", PublishingJobScripts()).Split('\n');
        var modes = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        var created = 0;
        var exits = 0;

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();

            // A comment cannot write, and prose about the fault set is allowed
            // to name it.
            if (line.StartsWith('#'))
            {
                continue;
            }

            if (ScriptExit.IsMatch(line))
            {
                exits++;
                Assert.True(
                    line == "sys.exit(1)" && (index > 0 ? lines[index - 1].Trim() : "") == "if faults:",
                    "A step of the publishing job stops at '" + line + "', under '"
                    + (index > 0 ? lines[index - 1].Trim() : "<nothing>")
                    + "'. The job gets one exit, `sys.exit(1)` under `if faults:`, because a refusal "
                    + "reached any other way — a shell `exit`, a raised SystemExit — declines "
                    + "publication with no mode for the map to state.");
            }

            if (!FaultToken.IsMatch(line))
            {
                continue;
            }

            if (FaultInit.IsMatch(line))
            {
                created++;
                continue;
            }

            var fault = FaultMode.Match(line);
            if (!fault.Success)
            {
                Assert.False(
                    FaultRebind.IsMatch(line),
                    "The aggregate binds the fault set again at '" + line
                    + "'. It is created once and added to under a guard; a rebind replaces it with "
                    + "whatever an expression produced, so the modes the run can annotate stop being "
                    + "the modes this gate derives — and the expression need not name the set.");
            }

            if (fault.Success)
            {
                var mode = fault.Groups["mode"].Value;
                Assert.False(
                    FaultToken.IsMatch(line[fault.Length..]),
                    "The aggregate raises '" + mode + "' on a line that names the fault set again: '"
                    + line + "'. A raise is a whole statement here, so this gate reads no further.");

                var guard = FaultGuard.Match(index > 0 ? lines[index - 1].Trim() : "");
                Assert.True(
                    guard.Success,
                    "The aggregate raises '" + mode + "' on a line whose predecessor is '"
                    + (index > 0 ? lines[index - 1].Trim() : "<nothing>")
                    + "', not a single `if <condition>:`. This gate reads the guard directly above "
                    + "each raise, and states that guard in the map.");

                Assert.True(
                    IndentOf(lines[index - 1]) == 0,
                    "The aggregate raises '" + mode + "' under a guard nested at column "
                    + IndentOf(lines[index - 1])
                    + ". The map would then state the inner condition alone, which is strictly weaker "
                    + "than what the script enforces, so this gate refuses rather than deriving half a "
                    + "guard. Raise the mode at the script's top level, or teach this to compose the "
                    + "enclosing conditions.");

                Assert.False(
                    modes.ContainsKey(mode),
                    "The aggregate raises '" + mode + "' from two places, so one condition cannot describe it.");

                modes[mode] = [guard.Groups["condition"].Value];
                continue;
            }

            // Every remaining mention must be one of the permitted reads. This
            // is the inverted fallthrough: an unrecognised neighbourhood is
            // refused, not passed over, so a mode raised in a shape nobody
            // predicted fails here instead of going unstated in the map.
            Assert.True(
                FaultRead.Count(line) == FaultToken.Count(line),
                "The aggregate mentions the fault set at '" + line
                + "' in a form this gate does not recognise. The permitted forms are its one "
                + "creation, a whole-statement `faults[\"<mode>\"] = ` raise under a top-level `if`, "
                + "and the reads `faults.values()`, `faults.items()`, `faults.keys()` anywhere on "
                + "a line, or `if faults:` / `if not faults:` as the whole line. "
                + "Anything else could raise a mode the map would not state, so it is refused rather "
                + "than read: add the raise in the canonical form, or teach this gate the new form "
                + "and say in the map what it means.");
        }

        // A second creation would silently discard every mode raised before it.
        // The SIZE of the set is held by the comparison against the map: a mode
        // dropped from the script leaves the block stating one the script cannot
        // raise, and the exact-set comparison fails on it.
        Assert.True(
            created == 1 && exits == 1 && modes.Count > 0,
            "The publishing job creates its fault set " + created + " times, stops early " + exits
            + " times and raises " + modes.Count + " modes. It creates the set once, stops once, and "
            + "a run with no way to refuse publication would leave the map's derived block with "
            + "nothing to compare.");

        return modes;
    }

    private static int IndentOf(string line) => line.Length - line.TrimStart().Length;

    /// <summary>
    /// Every <c>run:</c> script of the job that writes to <c>main</c>. Scoped to
    /// that job because it is the one whose early exit costs a publication;
    /// a shard stopping early is what the matrix verdict already reports.
    /// </summary>
    private static List<string> PublishingJobScripts()
    {
        var job = Child(Child(WorkflowRoot(MutationWorkflowPath), "jobs"), "mutation-aggregate");
        Assert.True(job is not null, MutationWorkflowPath + " has no mutation-aggregate job to read.");

        var scripts = (Child(job, "steps") as YamlSequenceNode)?.Children
            .OfType<YamlMappingNode>()
            .Select(step => Scalar(step, "run"))
            .OfType<string>()
            .ToList() ?? [];

        Assert.NotEmpty(scripts);
        return scripts;
    }

    /// <summary>
    /// Which projects the per-PR <c>compile mutate</c> gate runs in which mode.
    /// The map's opening table contrasts the two gates, and the mode a project
    /// runs in is the whole content of that contrast.
    /// </summary>
    private static SortedDictionary<string, List<string>> GateModes()
    {
        var modes = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (Match gate in MutateGate.Matches(string.Join("\n", RunScripts(TestWorkflowPath))))
        {
            var mode = gate.Groups["mode"].Value;
            if (!modes.TryGetValue(mode, out var projects))
            {
                projects = [];
                modes[mode] = projects;
            }

            projects.Add(gate.Groups["project"].Value);
        }

        Assert.NotEmpty(modes);
        foreach (var projects in modes.Values)
        {
            projects.Sort(StringComparer.Ordinal);
        }

        return modes;
    }

    /// <summary>
    /// Every project directly under <c>src/</c> that carries source of its own
    /// and is named by neither gate. Non-test, because a suite is not a subject;
    /// source-carrying, because <c>Trulic.Testing.Probe</c> holds no file to
    /// mutate and reporting it as unmeasured would be a false alarm; top-level,
    /// because the fixture corpora nested inside the test projects are inputs
    /// rather than projects the build ships.
    /// </summary>
    private static List<string> ProjectsInNeitherCatalog()
    {
        var strykerProjects = new[] { StrykerConfigPath, "stryker-runtime-config.json" }
            .Select(path => Path.GetFileNameWithoutExtension(ConfiguredScope(path)["project"][0]))
            .ToHashSet(StringComparer.Ordinal);
        var gated = GateModes().Values.SelectMany(projects => projects).ToHashSet(StringComparer.Ordinal);

        return [.. Directory
            .EnumerateDirectories(Path.Combine(GoldenFile.RepoRoot(), "src"))
            .Select(SoleProjectIn)
            .OfType<string>()
            .Where(path => !IsTestProject(path))
            .Where(path => MutableSourceFiles(Path.GetDirectoryName(path)!).Count > 0)
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(name => !strykerProjects.Contains(name))
            .Where(name => !gated.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The one project a <c>src/</c> subdirectory holds, or none. Two would
    /// make "the project in this directory" ambiguous, and every claim built on
    /// it — which project is named by a gate, and which files belong to it —
    /// would silently follow whichever the enumeration happened to yield first.
    /// </summary>
    private static string? SoleProjectIn(string directory)
    {
        var projects = Directory.EnumerateFiles(directory, "*.csproj").ToList();
        Assert.True(
            projects.Count <= 1,
            "src/" + Path.GetFileName(directory) + " holds " + projects.Count + " projects ("
            + string.Join(", ", projects.Select(Path.GetFileName))
            + "). This gate reads one project per directory to decide which gate names it.");

        return projects.FirstOrDefault();
    }

    /// <summary>
    /// Every <c>.cs</c> file of a project that Stryker's own <c>mutate</c>
    /// exclusions leave in place, as project-relative forward-slash paths. The
    /// exclusions are read from the config rather than restated here: they are
    /// what the map's claim about <c>Generated/</c> rests on, and a copy of them
    /// could not report that the config had moved.
    /// </summary>
    private static List<string> MutableSourceFiles(string projectDirectory)
    {
        var excludes = MutateExclusions();

        return [.. Directory
            .EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)
            .Select(path => Path
                .GetRelativePath(projectDirectory, path)
                .Replace(Path.DirectorySeparatorChar, '/'))
            .Where(relative => !excludes.Any(exclude => exclude.IsMatch(relative)))
            .OrderBy(relative => relative, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The config's <c>mutate</c> entries, every one of which must be a
    /// negation. A positive entry would make the mutated set an allow-list
    /// rather than "everything but these", and deriving exclusions alone would
    /// then overstate what Stryker mutates — so this refuses rather than guesses.
    /// </summary>
    private static List<Glob> MutateExclusions()
    {
        var globs = ConfiguredScope()["mutate"];
        Assert.NotEmpty(globs);
        Assert.All(globs, glob => Assert.True(
            glob.StartsWith('!'),
            "stryker-config.json 'mutate' carries the positive glob '" + glob
            + "'. This gate derives exclusions only; a positive entry changes what the list means."));

        return [.. globs.Select(glob => Glob.Parse(glob[1..]))];
    }

    /// <summary>One row of the shard matrix, as the file sweep needs it.</summary>
    private sealed record Shard(string Name, List<Glob> Included, List<Glob> Excluded)
    {
        public bool Reaches(string relativePath) =>
            Included.Exists(glob => glob.IsMatch(relativePath))
            && !Excluded.Exists(glob => glob.IsMatch(relativePath));
    }

    /// <summary>
    /// The shard matrix, read as YAML. Each row's <c>mutate</c> value is one
    /// shell command line, and the globs come out of it by argument; the row
    /// itself, its name, and the matrix it sits in come from the document.
    /// </summary>
    private static List<Shard> ShardEntries()
    {
        var shards = ShardRows().Select(row =>
        {
            var globs = ShardGlobs(row);
            return new Shard(
                Scalar(row, "name")!,
                [.. globs.Where(glob => !glob.StartsWith('!')).Select(Glob.Parse)],
                [.. globs.Where(glob => glob.StartsWith('!')).Select(glob => Glob.Parse(glob[1..]))]);
        }).ToList();

        Assert.NotEmpty(shards);
        Assert.All(shards, shard => Assert.NotNull(shard.Name));
        Assert.All(shards, shard => Assert.NotEmpty(shard.Included));
        return shards;
    }

    private static List<string> ShardGlobs(YamlMappingNode row)
    {
        var command = Scalar(row, "mutate");
        Assert.True(command is not null, "A shard row carries no 'mutate' command line.");

        return [.. MutateGlob.Matches(command!).Select(match => match.Groups[1].Value)];
    }

    /// <summary>
    /// The subtree each shard's POSITIVE globs reach: the first segment that is
    /// not the recursive wildcard. A negation subtracts files from a shard that
    /// already covers the subtree, so it names no subtree of its own.
    /// </summary>
    private static List<string> ShardedSubtrees() =>
        [.. ShardRows()
            .SelectMany(ShardGlobs)
            .Where(glob => !glob.StartsWith('!'))
            .Select(SubtreeOf)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)];

    private static string SubtreeOf(string glob)
    {
        var subtree = glob.Split('/').FirstOrDefault(segment => segment != "**");
        Assert.True(
            subtree is not null,
            "The shard glob '" + glob + "' is recursive wildcards only, so it names no subtree. "
            + "The subtree list this backs would have nothing to say about it; give the shard a glob that "
            + "names one, or stop deriving the list from the globs.");

        return subtree!;
    }

    /// <summary>The rows of the baseline job's shard axis.</summary>
    private static List<YamlMappingNode> ShardRows()
    {
        var matrix = Child(
            Child(Child(Child(WorkflowRoot(MutationWorkflowPath), "jobs"), "mutation-baseline"), "strategy"),
            "matrix");
        Assert.True(matrix is not null, MutationWorkflowPath + " has no jobs.mutation-baseline.strategy.matrix.");

        var rows = Child(matrix, "shard") as YamlSequenceNode;
        Assert.True(rows is not null, MutationWorkflowPath + " has no shard axis in its baseline matrix.");

        return [.. rows!.Children.OfType<YamlMappingNode>()];
    }

    /// <summary>Every step's <c>run:</c> script, across every job.</summary>
    private static List<string> RunScripts(string workflowPath)
    {
        var jobs = Child(WorkflowRoot(workflowPath), "jobs") as YamlMappingNode;
        Assert.True(jobs is not null, workflowPath + " has no jobs.");

        var scripts = jobs!.Children.Values
            .OfType<YamlMappingNode>()
            .Select(job => Child(job, "steps"))
            .OfType<YamlSequenceNode>()
            .SelectMany(steps => steps.Children.OfType<YamlMappingNode>())
            .Select(step => Scalar(step, "run"))
            .OfType<string>()
            .ToList();

        Assert.NotEmpty(scripts);
        return scripts;
    }

    /// <summary>
    /// The document root. Workflows are read as YAML rather than by pattern:
    /// a gate must not re-implement the format it reads, which is why this
    /// project already carries YamlDotNet (see `src/Directory.Packages.props`).
    /// </summary>
    private static YamlMappingNode WorkflowRoot(string workflowPath)
    {
        var stream = new YamlStream();
        using var reader = new StringReader(File.ReadAllText(RepoFile(workflowPath)));
        stream.Load(reader);

        var root = stream.Documents.Count > 0 ? stream.Documents[0].RootNode as YamlMappingNode : null;
        Assert.True(root is not null, workflowPath + " is not a YAML mapping.");
        return root!;
    }

    private static YamlNode? Child(YamlNode? node, string key) =>
        node is YamlMappingNode mapping && mapping.Children.TryGetValue(new YamlScalarNode(key), out var child)
            ? child
            : null;

    private static string? Scalar(YamlNode? node, string key) =>
        Child(node, key) is YamlScalarNode scalar ? scalar.Value : null;

    private static List<string> KeysOf(YamlMappingNode node) =>
        [.. node.Children.Keys
            .OfType<YamlScalarNode>()
            .Select(key => key.Value)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)];

    // ---- the subject ---------------------------------------------------------

    private static void AssertBlockMatches(string marker, SortedDictionary<string, List<string>> owned)
    {
        var mapped = MappedEntries(marker);

        Assert.NotEmpty(mapped);
        Assert.Equal(
            owned.Keys.OrderBy(key => key, StringComparer.Ordinal),
            mapped.Keys.OrderBy(key => key, StringComparer.Ordinal));
        foreach (var (key, values) in owned)
        {
            Assert.Equal(values, mapped[key]);
        }
    }

    /// <summary>
    /// A block of <c>- `key` → `value` `value`</c> lines. The first backticked
    /// token on a line is the key an owner names; the rest are its values, in
    /// the order the owner states them.
    /// </summary>
    private static SortedDictionary<string, List<string>> MappedEntries(string marker)
    {
        var entries = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var line in BlockLines(marker))
        {
            var tokens = BacktickToken.Matches(line).Select(m => m.Groups[1].Value).ToList();
            Assert.True(
                tokens.Count >= 2,
                "Every line of the " + marker + " block names a key and at least one value in backticks. Offending line: " + line);

            // Assigning by index would let a stale row survive above a current
            // one: the block would then carry two contradictory claims and only
            // the last would ever be compared.
            Assert.False(
                entries.ContainsKey(tokens[0]),
                "The " + marker + " block names '" + tokens[0]
                + "' twice. A key states one claim, so a repeat is a stale row rather than an addition.");
            entries[tokens[0]] = [.. tokens.Skip(1)];
        }

        return entries;
    }

    private static List<string> TokensIn(string marker) =>
        [.. BlockLines(marker).SelectMany(line => BacktickToken.Matches(line).Select(m => m.Groups[1].Value))];

    /// <summary>
    /// The lines of the one block a marker delimits. Exactly one, because a
    /// first match would be compared while a second — left behind by a copy or
    /// a move — published a contradictory claim nothing looked at.
    /// </summary>
    private static List<string> BlockLines(string marker)
    {
        var map = File.ReadAllText(RepoFile(MapPath));
        var blocks = Regex.Matches(
            map,
            $"<!-- {Regex.Escape(marker)} begin -->(.*?)<!-- {Regex.Escape(marker)} end -->",
            RegexOptions.Singleline);

        Assert.True(blocks.Count > 0, MapPath + " carries no '" + marker + "' block; the gate has nothing to hold.");
        Assert.True(
            blocks.Count == 1,
            MapPath + " carries " + blocks.Count + " '" + marker
            + "' blocks. Only the first is ever compared, so the rest publish claims nothing re-takes.");

        return [.. blocks[0].Groups[1].Value
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)];
    }

    /// <summary>
    /// The marker pairs the aggregate rewrites, read from the tuple its own
    /// script declares. A pair of names written here would outlive the
    /// markers the aggregate writes.
    /// </summary>
    private static List<string> AggregateMarkers()
    {
        var declaration = string.Join("\n", PublishingJobScripts())
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("MARKERS = (", StringComparison.Ordinal));

        Assert.True(
            declaration is not null,
            MutationWorkflowPath + "'s aggregate declares no `MARKERS = (…)` tuple, so nothing here "
            + "knows which blocks of the README it writes.");

        var markers = MarkerName.Matches(declaration!).Select(match => match.Groups[1].Value).ToList();
        Assert.NotEmpty(markers);
        return markers;
    }

    /// <summary>Every index at which one string occurs in another.</summary>
    private static List<int> Occurrences(string text, string value)
    {
        var found = new List<int>();
        for (var at = text.IndexOf(value, StringComparison.Ordinal);
             at >= 0;
             at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
        {
            found.Add(at);
        }

        return found;
    }

    private static string StripMarkerBlocks(string text, params string[] markers)
    {
        foreach (var marker in markers)
        {
            text = Regex.Replace(
                text,
                $"<!-- {Regex.Escape(marker)}:start -->.*?<!-- {Regex.Escape(marker)}:end -->",
                string.Empty,
                RegexOptions.Singleline);
        }

        return text;
    }

    /// <summary>
    /// The version central package management pins for a package. Read as XML
    /// for the same reason the workflows are read as YAML: the format has an
    /// owner, and a pattern over it is one more private model of a dialect.
    /// </summary>
    private static string? PackageVersionOf(string package) =>
        XDocument.Load(RepoFile(PackageVersionsPath))
            .Descendants()
            .Where(element => element.Name.LocalName == "PackageVersion")
            .Where(element => (string?)element.Attribute("Include") == package)
            .Select(element => (string?)element.Attribute("Version"))
            .FirstOrDefault();

    private static bool IsTestProject(string projectPath) =>
        XDocument.Load(projectPath)
            .Descendants()
            .Where(element => element.Name.LocalName == "IsTestProject")
            .Any(element => bool.TryParse(element.Value.Trim(), out var flag) && flag);

    private static string RepoFile(string relative) =>
        Path.Combine(GoldenFile.RepoRoot(), relative.Replace('/', Path.DirectorySeparatorChar));
}
