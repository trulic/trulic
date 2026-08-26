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
/// in four marker-delimited blocks and this class re-derives each one from the
/// owner rather than from the map: the operator catalog from
/// <see cref="MutationOp"/> by reflection, Stryker's scope from
/// <c>stryker-config.json</c>, the mutated subtrees from <c>mutation.yml</c>'s
/// shard matrix crossed with the source tree, and the projects in neither
/// catalog from the solution's own project list less what the two gates name.
/// Every comparison is exact set or sequence equality, never containment: a
/// block that lists nothing must fail, and a block that lists something the
/// owner dropped must fail too.</para>
///
/// <para><b>Why this sits in the E2E project.</b> Two of the three owners are
/// repo files and the subject is a fourth, so the gate is file I/O throughout;
/// <c>Trulic.Compiler.Tests</c> is the no-file-I/O unit project (AGENTS.md
/// § Compiler). This project already reads the tree through
/// <c>GoldenFile.RepoRoot()</c> and already sees <c>Trulic.Compiler</c>'s
/// internals, so no new plumbing is needed for the reflection side.</para>
///
/// <para><b>What it does not hold.</b> The map's UNCOVERED half — the fault
/// classes each catalog cannot derive — is judgement, and nothing here re-takes
/// it. That asymmetry is the map's whole design and is stated in the map.</para>
/// </summary>
public class MutationBlindSpotMapTests
{
    private const string MapPath = "docs/testing/mutation-blind-spot-map.md";
    private const string StrykerConfigPath = "stryker-config.json";
    private const string MutationWorkflowPath = ".github/workflows/mutation.yml";
    private const string TestWorkflowPath = ".github/workflows/dotnet-tests.yml";

    /// <summary>Every token the map wraps in backticks, in source order.</summary>
    private static readonly Regex BacktickToken = new(@"`([^`\n]+)`", RegexOptions.Compiled);

    /// <summary>
    /// A <c>--mutate "&lt;glob&gt;"</c> argument in the shard matrix. The
    /// negated forms (<c>"!…"</c>) subtract from a shard that already reaches
    /// the subtree, so they name no subtree of their own.
    /// </summary>
    private static readonly Regex MutateGlob = new(@"--mutate\s+""([^""]+)""", RegexOptions.Compiled);

    /// <summary>A <c>compile mutate --input src/&lt;project&gt;</c> gate step.</summary>
    private static readonly Regex MutateInput = new(@"compile mutate --input src/([\w.]+)", RegexOptions.Compiled);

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

        Assert.NotEmpty(declared);
        Assert.Equal(declared, mapped);
    }

    [Fact]
    public void MapsStrykerScope_IsExactlyTheConfiguredScope()
    {
        var configured = ConfiguredScope();
        var mapped = MappedScope();

        Assert.NotEmpty(configured);
        Assert.Equal(configured.Keys.OrderBy(k => k, StringComparer.Ordinal), mapped.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var (key, values) in configured)
        {
            Assert.Equal(values, mapped[key]);
        }
    }

    /// <summary>
    /// The shard matrix is a hand-written list of subtree globs, and
    /// <c>stryker-config.json</c>'s <c>project</c> says nothing about it: a
    /// directory added to <c>Trulic.Compiler</c> is inside the mutated project
    /// and outside every shard until someone edits the matrix, so it would be
    /// silently unmutated while the badge kept reading "Trulic.Compiler".
    /// </summary>
    [Fact]
    public void ShardMatrix_ReachesEveryMutableSourceDirectory()
    {
        var sharded = ShardedSubtrees();
        var present = MutableSourceDirectories();

        Assert.NotEmpty(present);
        Assert.Equal(present, sharded);
    }

    [Fact]
    public void MapsMutatedSubtrees_AreExactlyTheShardedOnes()
    {
        var sharded = ShardedSubtrees();
        var mapped = TokensIn("derived:stryker-subtrees")
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(sharded);
        Assert.Equal(sharded, mapped);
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
    /// The README's one-sentence reading of the badge points at the map. The
    /// pointer is outside the <c>mutation-score</c> / <c>mutation-shards</c>
    /// marker blocks on purpose: the weekly aggregate rewrites everything
    /// between those markers and commits it to <c>main</c>, so a sentence
    /// inside one does not survive a run.
    /// </summary>
    [Fact]
    public void Readme_PointsAtTheMapFromOutsideTheRewrittenBlocks()
    {
        var readme = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "README.md"));
        var outsideMarkers = StripMarkerBlocks(readme, "mutation-score", "mutation-shards");

        Assert.Contains(MapPath, outsideMarkers, StringComparison.Ordinal);
        Assert.True(File.Exists(RepoFile(MapPath)), MapPath + " is referenced by README.md and does not exist.");
    }

    // ---- the owners ----------------------------------------------------------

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
        };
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
        var mutateInputs = MutateInput
            .Matches(File.ReadAllText(RepoFile(TestWorkflowPath)))
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(mutateInputs);

        return [.. Directory
            .EnumerateDirectories(Path.Combine(GoldenFile.RepoRoot(), "src"))
            .Select(dir => Directory.EnumerateFiles(dir, "*.csproj").SingleOrDefault())
            .OfType<string>()
            .Where(path => !TestProjectFlag.IsMatch(File.ReadAllText(path)))
            .Where(path => Directory
                .EnumerateFiles(Path.GetDirectoryName(path)!, "*.cs", SearchOption.AllDirectories)
                .Any(IsMutableSource))
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(name => !string.Equals(name, strykerProject, StringComparison.Ordinal))
            .Where(name => !mutateInputs.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The top-level directories of the mutated project that hold at least one
    /// <c>.cs</c> file Stryker's own <c>mutate</c> excludes do not remove. The
    /// bootstrap snapshot under <c>Generated/</c> is entirely <c>*.g.cs</c>, so
    /// it carries no mutable source and names no subtree.
    /// </summary>
    private static List<string> MutableSourceDirectories()
    {
        var project = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler");

        return [.. Directory.EnumerateDirectories(project)
            .Where(dir => Directory
                .EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
                .Any(IsMutableSource))
            .Select(dir => Path.GetFileName(dir)!)
            .OrderBy(name => name, StringComparer.Ordinal)];
    }

    private static bool IsMutableSource(string path)
    {
        var name = Path.GetFileName(path);
        if (name.EndsWith(".g.cs", StringComparison.Ordinal)
            || name.EndsWith(".Generated.cs", StringComparison.Ordinal))
        {
            return false;
        }

        var segments = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return !segments.Contains("obj") && !segments.Contains("bin");
    }

    /// <summary>
    /// The subtree each shard glob reaches: the first segment that is not the
    /// recursive wildcard. <c>**/CodeGen/Documentation*.cs</c> and
    /// <c>**/CodeGen/**/*.cs</c> both name <c>CodeGen</c>.
    /// </summary>
    private static List<string> ShardedSubtrees()
    {
        var workflow = File.ReadAllText(RepoFile(MutationWorkflowPath));

        return [.. MutateGlob.Matches(workflow)
            .Select(match => match.Groups[1].Value)
            .Where(glob => !glob.StartsWith('!'))
            .Select(glob => glob.Split('/').First(segment => segment != "**"))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)];
    }

    // ---- the subject ---------------------------------------------------------

    private static SortedDictionary<string, List<string>> MappedScope()
    {
        var scope = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var line in BlockLines("derived:stryker-scope"))
        {
            var tokens = BacktickToken.Matches(line).Select(m => m.Groups[1].Value).ToList();
            Assert.True(
                tokens.Count >= 2,
                "Every line of the derived:stryker-scope block names a config key and at least one value in backticks. Offending line: " + line);
            scope[tokens[0]] = [.. tokens.Skip(1)];
        }

        return scope;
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
