using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis.Mutation;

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
/// <para><b>The glob matcher decodes a subset and refuses the rest.</b>
/// <see cref="GlobToRegex"/> reads the three wildcard forms the owners write
/// today and throws on anything else, because a mis-read glob fails OPEN —
/// an exclusion that matches nothing here, but matches under Stryker, hands
/// the shard sweep coverage it never measured.</para>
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
    private const string MapPath = "docs/testing/mutation-blind-spot-map.md";
    private const string StrykerConfigPath = "stryker-config.json";
    private const string MutationWorkflowPath = ".github/workflows/mutation.yml";
    private const string TestWorkflowPath = ".github/workflows/dotnet-tests.yml";

    /// <summary>Every token the map wraps in backticks, in source order.</summary>
    private static readonly Regex BacktickToken = new(@"`([^`\n]+)`", RegexOptions.Compiled);

    /// <summary>One <c>--mutate "&lt;glob&gt;"</c> argument of a shard's command line.</summary>
    private static readonly Regex MutateGlob = new(@"--mutate\s+""([^""]+)""", RegexOptions.Compiled);

    /// <summary>One row of the shard matrix: its name and its whole command line.</summary>
    private static readonly Regex ShardRow = new(
        @"-\s+name:\s*(?<name>[\w-]+)\s*\r?\n\s*mutate:\s*(?<globs>.*)", RegexOptions.Compiled);

    /// <summary>A <c>compile mutate</c> gate step, with the mode it runs in.</summary>
    private static readonly Regex MutateGate = new(
        @"compile mutate --input src/(?<project>[\w.]+).*?(?<mode>--fail-on-new|--fail-on indistinguishable)",
        RegexOptions.Compiled);

    /// <summary>A Markdown link whose target is a path in this repository.</summary>
    private static readonly Regex RelativeMarkdownLink = new(
        @"\]\((?!https?:|mailto:)([^)#]+)(?:#[^)]*)?\)", RegexOptions.Compiled);

    private static readonly Regex TestProjectFlag = new(
        @"<IsTestProject>\s*true\s*</IsTestProject>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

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
    public void MapsStrykerTriggers_AreExactlyTheWorkflowsOwn() =>
        AssertBlockMatches("derived:stryker-triggers", TriggerKeys(MutationWorkflowPath));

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
    /// <para>The sentence and the pointer both sit outside the
    /// <c>mutation-score</c> / <c>mutation-shards</c> marker blocks on purpose:
    /// the weekly aggregate rewrites everything between those markers and
    /// commits it to <c>main</c>, so neither would survive a run from inside
    /// one.</para>
    /// </summary>
    [Fact]
    public void Readme_QuotesTheMapsBadgeSentenceOutsideTheRewrittenBlocks()
    {
        var readme = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "README.md"));
        var outsideMarkers = StripMarkerBlocks(readme, "mutation-score", "mutation-shards");
        var sentence = string.Join(" ", BlockLines("derived:badge-sentence"));

        // A Regex.Replace that matches nothing is a silent no-op, which would
        // leave this asserting only that the README mentions the map somewhere.
        Assert.NotEqual(readme, outsideMarkers);

        Assert.NotEmpty(sentence);
        Assert.Contains(sentence, outsideMarkers, StringComparison.Ordinal);
        Assert.Contains(MapPath, outsideMarkers, StringComparison.Ordinal);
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

    [Theory]
    // `**/` matches zero directories as well as many, so a subtree glob reaches
    // a file sitting directly in that subtree.
    [InlineData("**/CodeGen/**/*.cs", "CodeGen/Emitter.cs", true)]
    [InlineData("**/CodeGen/**/*.cs", "CodeGen/Nested/Emitter.cs", true)]
    [InlineData("**/CodeGen/**/*.cs", "Analysis/Emitter.cs", false)]
    // `*` stops at a separator; `**` does not.
    [InlineData("**/CodeGen/Documentation*.cs", "CodeGen/DocumentationJsonEmitter.cs", true)]
    [InlineData("**/CodeGen/Documentation*.cs", "CodeGen/Nested/DocumentationJsonEmitter.cs", false)]
    [InlineData("**/*.g.cs", "Generated/ConfigSeverity.g.cs", true)]
    [InlineData("**/*.g.cs", "Generated/ConfigSeverity.cs", false)]
    [InlineData("**/obj/**/*.cs", "obj/Release/AssemblyInfo.cs", true)]
    [InlineData("**/obj/**/*.cs", "obj/AssemblyInfo.cs", true)]
    [InlineData("?.cs", "A.cs", true)]
    [InlineData("?.cs", "AB.cs", false)]
    public void GlobMatcher_DecodesTheFormsItClaims(string glob, string path, bool matches) =>
        Assert.Equal(matches, GlobToRegex(glob).IsMatch(path));

    /// <summary>
    /// The forms it does not decode must throw, never quietly become literals.
    /// A silently-narrowed exclusion is the one failure mode that makes the
    /// shard sweep report coverage it has not measured.
    /// </summary>
    [Theory]
    [InlineData("**/CodeGen/[D]ocumentation*.cs")]
    [InlineData("**/[a-z]*.cs")]
    [InlineData("**/[!D]ocumentation*.cs")]
    public void GlobMatcher_RefusesTheFormsItDoesNot(string glob) =>
        Assert.Throws<NotSupportedException>(() => GlobToRegex(glob));

    // ---- the owners ----------------------------------------------------------

    private static string MutatedProjectDirectory() => Path.Combine(
        GoldenFile.RepoRoot(),
        "src",
        Path.GetFileNameWithoutExtension(ConfiguredScope()["project"][0]));

    private static SortedDictionary<string, List<string>> ConfiguredScope()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(RepoFile(StrykerConfigPath)));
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
        var workflow = File.ReadAllText(RepoFile(workflowPath));
        var block = Regex.Match(workflow, @"(?m)^on:\r?\n((?:[ \t]+.*\r?\n|\r?\n)+)");
        Assert.True(block.Success, workflowPath + " has no top-level 'on:' block to read triggers from.");

        var triggers = Regex.Matches(block.Groups[1].Value, @"(?m)^  (\w+):")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(triggers);
        return new SortedDictionary<string, List<string>>(StringComparer.Ordinal) { ["on"] = triggers };
    }

    /// <summary>
    /// Which projects the per-PR <c>compile mutate</c> gate runs in which mode.
    /// The map's opening table contrasts the two gates, and the mode a project
    /// runs in is the whole content of that contrast.
    /// </summary>
    private static SortedDictionary<string, List<string>> GateModes()
    {
        var modes = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (Match gate in MutateGate.Matches(File.ReadAllText(RepoFile(TestWorkflowPath))))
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
        var strykerProject = Path.GetFileNameWithoutExtension(ConfiguredScope()["project"][0]);
        var gated = GateModes().Values.SelectMany(projects => projects).ToHashSet(StringComparer.Ordinal);

        return [.. Directory
            .EnumerateDirectories(Path.Combine(GoldenFile.RepoRoot(), "src"))
            .Select(dir => Directory.EnumerateFiles(dir, "*.csproj").SingleOrDefault())
            .OfType<string>()
            .Where(path => !TestProjectFlag.IsMatch(File.ReadAllText(path)))
            .Where(path => MutableSourceFiles(Path.GetDirectoryName(path)!).Count > 0)
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(name => !string.Equals(name, strykerProject, StringComparison.Ordinal))
            .Where(name => !gated.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)];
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
    private static List<Regex> MutateExclusions()
    {
        var globs = ConfiguredScope()["mutate"];
        Assert.NotEmpty(globs);
        Assert.All(globs, glob => Assert.True(
            glob.StartsWith('!'),
            "stryker-config.json 'mutate' carries the positive glob '" + glob
            + "'. This gate derives exclusions only; a positive entry changes what the list means."));

        return [.. globs.Select(glob => GlobToRegex(glob[1..]))];
    }

    /// <summary>One row of the shard matrix, as the file sweep needs it.</summary>
    private sealed record Shard(string Name, List<Regex> Included, List<Regex> Excluded)
    {
        public bool Reaches(string relativePath) =>
            Included.Exists(glob => glob.IsMatch(relativePath))
            && !Excluded.Exists(glob => glob.IsMatch(relativePath));
    }

    private static List<Shard> ShardEntries()
    {
        var workflow = File.ReadAllText(RepoFile(MutationWorkflowPath));
        var shards = ShardRow.Matches(workflow).Select(row =>
        {
            var globs = MutateGlob.Matches(row.Groups["globs"].Value)
                .Select(match => match.Groups[1].Value)
                .ToList();

            return new Shard(
                row.Groups["name"].Value,
                [.. globs.Where(glob => !glob.StartsWith('!')).Select(GlobToRegex)],
                [.. globs.Where(glob => glob.StartsWith('!')).Select(glob => GlobToRegex(glob[1..]))]);
        }).ToList();

        Assert.NotEmpty(shards);
        Assert.All(shards, shard => Assert.NotEmpty(shard.Included));
        return shards;
    }

    /// <summary>
    /// The subtree each shard's POSITIVE globs reach: the first segment that is
    /// not the recursive wildcard. A negation subtracts files from a shard that
    /// already covers the subtree, so it names no subtree of its own.
    /// </summary>
    private static List<string> ShardedSubtrees() =>
        [.. MutateGlob
            .Matches(File.ReadAllText(RepoFile(MutationWorkflowPath)))
            .Select(match => match.Groups[1].Value)
            .Where(glob => !glob.StartsWith('!'))
            .Select(glob => glob.Split('/').First(segment => segment != "**"))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)];

    /// <summary>
    /// The three wildcard forms this class decodes: <c>**</c> crosses directory
    /// separators, <c>*</c> and <c>?</c> do not, and a <c>**/</c> segment
    /// matches zero directories, so <c>**/CodeGen/**/*.cs</c> reaches
    /// <c>CodeGen/Emitter.cs</c>. Paths are matched project-relative with
    /// forward slashes.
    ///
    /// <para><b>It is a strict subset of Stryker's dialect, and says so out
    /// loud.</b> Stryker matches with DotNet.Glob, which also has bracket
    /// expressions — <c>[abc]</c>, <c>[a-z]</c>, <c>[!abc]</c>, <c>[!a-z]</c>.
    /// Escaping those to literals would make an exclusion match nothing here
    /// while Stryker applied it normally, which fails OPEN: the shard sweep
    /// would credit a shard with files Stryker excludes from it. Writing
    /// <c>!**/CodeGen/[D]ocumentation*.cs</c> — the same glob, spelled with a
    /// one-character list — is enough to turn the sweep green on a project half
    /// of which nothing mutates. So an undecodable glob throws rather than
    /// silently meaning something narrower, and the sweep's guarantee holds for
    /// every glob it accepts.</para>
    /// </summary>
    /// <exception cref="NotSupportedException">
    /// The glob uses a form this class does not decode.
    /// </exception>
    private static Regex GlobToRegex(string glob)
    {
        var pattern = new StringBuilder("^");
        for (var i = 0; i < glob.Length; i++)
        {
            if (glob[i] is '[' or ']')
            {
                throw new NotSupportedException(
                    $"The glob '{glob}' uses a bracket expression. This gate decodes '*', '**' and '?' only, "
                    + "and Stryker's matcher (DotNet.Glob) also accepts [abc], [a-z] and [!abc]. Treating one as "
                    + "a literal would make the sweep read the glob as narrower than Stryker does and report "
                    + "coverage that is not there, so it refuses instead. Teach GlobToRegex the form, or spell "
                    + "the glob without it.");
            }

            if (glob[i] == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                var segment = i + 2 < glob.Length && glob[i + 2] == '/';
                pattern.Append(segment ? "(?:[^/]+/)*" : ".*");
                i += segment ? 2 : 1;
            }
            else if (glob[i] == '*')
            {
                pattern.Append("[^/]*");
            }
            else if (glob[i] == '?')
            {
                pattern.Append("[^/]");
            }
            else
            {
                pattern.Append(Regex.Escape(glob[i].ToString()));
            }
        }

        return new Regex(pattern.Append('$').ToString(), RegexOptions.Compiled);
    }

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

    private static List<string> BlockLines(string marker)
    {
        var map = File.ReadAllText(RepoFile(MapPath));
        var block = Regex.Match(
            map,
            $"<!-- {Regex.Escape(marker)} begin -->(.*?)<!-- {Regex.Escape(marker)} end -->",
            RegexOptions.Singleline);

        Assert.True(block.Success, MapPath + " carries no '" + marker + "' block; the gate has nothing to hold.");

        return [.. block.Groups[1].Value
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)];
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

    private static string RepoFile(string relative) =>
        Path.Combine(GoldenFile.RepoRoot(), relative.Replace('/', Path.DirectorySeparatorChar));
}
