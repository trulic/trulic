using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
    /// A <c>trulic compile</c> invocation: the build whose mutation step
    /// ratchets against the root <c>mutation-baseline.json</c> (#922).
    /// <c>compile fix</c> runs no mutation.
    /// </summary>
    private static readonly Regex MutateGate = new(@"-- compile(?! fix)\b", RegexOptions.Compiled);

    /// <summary>The module a <c>.trulic</c> file declares.</summary>
    private static readonly Regex ModuleDeclaration = new(
        @"^module\s+(?<name>[\w.]+)", RegexOptions.Compiled | RegexOptions.Multiline);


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
            "the whole compiler score has a floor; the hosted aggregate also refuses incomplete runs; "
            + "Runtime fails only on an invalid report",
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
    /// green, and from the next manually dispatched run onward the aggregate refuses to
    /// publish — correctly — so the badge freezes at its last value with nothing
    /// but an annotation in a run summary to say why. This fires at the edit
    /// instead, which is the argument <see cref="StrykerFailModes"/> already makes for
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
        const string strykerVersion = "5.0.0";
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

    /// <summary>Derive every direct fault assignment and its complete guard from the adapter syntax tree.</summary>
    private static SortedDictionary<string, List<string>> StrykerFailModes()
    {
        return StrykerFailModes(File.ReadAllText(RepoFile("src/Trulic.BuildTools/MutationReportAdapter.cs")));
    }

    private static SortedDictionary<string, List<string>> StrykerFailModes(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source).GetRoot();
        var writes = tree.DescendantNodes().OfType<AssignmentExpressionSyntax>()
            .Where(n => n.Left.ToString().StartsWith("faults", StringComparison.Ordinal)).ToArray();
        Assert.Equal(5, writes.Length);
        foreach (var reference in tree.DescendantNodes().OfType<IdentifierNameSyntax>().Where(n => n.Identifier.ValueText == "faults"))
        {
            Assert.True(reference.Parent is ElementAccessExpressionSyntax or ForEachVariableStatementSyntax
                || reference.Parent is MemberAccessExpressionSyntax member && member.Name.Identifier.ValueText is "Count" or "Values" or "TryGetValue",
                "Unrecognised use of the fault set: " + reference.Parent);
        }
        var modes = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var write in writes)
        {
            var key = Assert.IsType<ElementAccessExpressionSyntax>(write.Left);
            Assert.Equal("faults", key.Expression.ToString());
            var literal = Assert.IsType<LiteralExpressionSyntax>(Assert.Single(key.ArgumentList.Arguments).Expression);
            var guard = Assert.IsType<IfStatementSyntax>(write.Parent!.Parent);
            Assert.IsType<MethodDeclarationSyntax>(guard.Parent!.Parent);
            modes.Add(literal.Token.ValueText, [guard.Condition.ToString()]);
        }
        Assert.Equal(1, tree.DescendantNodes().OfType<VariableDeclaratorSyntax>().Count(n => n.Identifier.ValueText == "faults"));
        return modes;
    }

    [Theory]
    [InlineData("faults.Clear();")]
    [InlineData("faults.Remove(\"matrix-result\");")]
    [InlineData("faults.Add(\"new-fault\", \"detail\");")]
    [InlineData("var alias = faults;")]
    [InlineData("faults = new();")]
    [InlineData("faults[unknown] = \"detail\";")]
    public void FaultModeDerivation_RejectsUnfamiliarUses(string statement)
    {
        var source = File.ReadAllText(RepoFile("src/Trulic.BuildTools/MutationReportAdapter.cs"));
        source = source.Replace("return faults.Count > 0 ? 1 : 0;", statement + " return faults.Count > 0 ? 1 : 0;", StringComparison.Ordinal);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => StrykerFailModes(source));
    }

    /// <summary>
    /// Which projects the per-PR mutation gate of <c>trulic compile</c> runs in which mode.
    /// The map's opening table contrasts the two gates, and the mode a project
    /// runs in is the whole content of that contrast. The gate is one run over
    /// the whole system (#922): a project whose modules the baseline names is
    /// ratcheted, and one it does not name is new to the ratchet, so any
    /// indistinguishable variant of it fails.
    /// </summary>
    private static SortedDictionary<string, List<string>> GateModes()
    {
        var gates = MutateGate.Matches(string.Join("\n", RunScripts(TestWorkflowPath)));
        Assert.Single(gates);

        var baseline = RepoFile("mutation-baseline.json");
        using var document = JsonDocument.Parse(File.ReadAllText(baseline));
        var ratcheted = document.RootElement.GetProperty("Declarations")
            .EnumerateObject()
            .Select(declaration => declaration.Name)
            .ToList();

        var system = Trulic.Compiler.Config.TrulicRoot.Find(GoldenFile.RepoRoot());
        Assert.True(system is { HasErrors: false }, "The repository root trulic.json does not load.");

        // A project is ratcheted when the baseline names any of its modules; a
        // module it does not name is new to the ratchet and strict either way.
        var ratchetedByProject = new SortedDictionary<string, bool>(StringComparer.Ordinal);
        var src = Path.Combine(GoldenFile.RepoRoot(), "src") + Path.DirectorySeparatorChar;
        foreach (var source in system!.Sources.Where(path => path.StartsWith(src, StringComparison.Ordinal)))
        {
            var project = source[src.Length..].Split(Path.DirectorySeparatorChar)[0];
            var module = ModuleDeclaration.Match(File.ReadAllText(source)).Groups["name"].Value;
            var named = ratcheted.Any(name => name.StartsWith(module + ".", StringComparison.Ordinal));
            ratchetedByProject[project] = ratchetedByProject.GetValueOrDefault(project) || named;
        }

        var modes = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (project, named) in ratchetedByProject)
        {
            var mode = named ? "ratcheted" : "strict";
            if (!modes.TryGetValue(mode, out var projects))
            {
                projects = [];
                modes[mode] = projects;
            }

            projects.Add(project);
        }

        Assert.NotEmpty(modes);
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
    /// The marker pairs the aggregate rewrites, read from its C# initializer. A pair of names written here would outlive the
    /// markers the aggregate writes.
    /// </summary>
    private static List<string> AggregateMarkers()
    {
        var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(RepoFile("src/Trulic.BuildTools/MutationReportAdapter.cs"))).GetRoot();
        var declaration = Assert.Single(tree.DescendantNodes().OfType<VariableDeclaratorSyntax>(), n => n.Identifier.ValueText == "Markers");
        var values = declaration.Initializer!.Value.DescendantNodes().OfType<LiteralExpressionSyntax>().Select(n => n.Token.ValueText).ToList();
        Assert.Equal(2, values.Count);
        return values;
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
