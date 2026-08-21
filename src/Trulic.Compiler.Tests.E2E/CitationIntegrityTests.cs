using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The gate for cite-do-not-restate (#813). AGENTS.md states a design rule in
/// one place. Every other surface cites that place instead of paraphrasing it.
///
/// <para><b>What the compiler already covers.</b> A <c>see cref</c> resolves at
/// build time, because <c>GenerateDocumentationFile</c> is on and this repo
/// treats a warning as an error. Move the target and the build breaks.</para>
///
/// <para><b>What it cannot cover.</b> A cref points one way along the reference
/// graph. Production code cannot cite a test, and AGENTS.md asks exactly that:
/// name the test that re-takes a measurement. Such a citation is plain comment
/// text, so nothing resolves it. The same holds for a probe directory.</para>
///
/// <para>This test closes those two gaps. It reads every comment-bearing file
/// under <c>src/</c> — <c>.cs</c>, <c>.trulic</c> and the project files alike —
/// and every live Markdown design surface. It collects each token that names a
/// test type and each <c>probes/</c> path, then resolves them against what the
/// projects actually compile and what the corpus actually runs. Those two sets
/// are narrower than the files it reads, deliberately: see
/// <see cref="CompiledFiles"/>.</para>
///
/// <para><b>The limit.</b> No gate here finds an uncited paraphrase. See
/// <see cref="Citation_LimitIsRecordedNotHidden"/> for the evidence.</para>
/// </summary>
public class CitationIntegrityTests
{
    private static readonly Regex TestTypeCitation = new(@"\b([A-Z]\w*Tests)\b", RegexOptions.Compiled);
    private static readonly Regex CompileRemove = new(
        @"<Compile\s+Remove=""([^""]+)""", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ProbeCitation = new(@"\bprobes/([A-Za-z0-9][\w.-]*)", RegexOptions.Compiled);

    /// <summary>
    /// The floor under each extractor. A regex that silently stops matching
    /// turns this gate green while every citation goes unchecked, so each test
    /// asserts it still found roughly what the tree holds. The numbers are a
    /// floor, not a count, so ordinary growth never touches them.
    /// </summary>
    private const int LeastTestTypeCitations = 80;

    private const int LeastProbeCitations = 5;

    [Fact]
    public void EveryCitedTestTypeExists()
    {
        var declared = CitableTypeNames();
        var report = new StringBuilder();
        var cited = 0;

        foreach (var (path, line, text) in Comments())
        {
            foreach (Match match in TestTypeCitation.Matches(text))
            {
                cited++;
                if (!declared.Contains(match.Groups[1].Value))
                {
                    report.AppendLine(
                        $"{Show(path)}:{line} cites '{match.Groups[1].Value}', which no type declares.");
                }
            }
        }

        Assert.True(
            cited >= LeastTestTypeCitations,
            $"Found only {cited} cited test types, below the floor of {LeastTestTypeCitations}. "
            + "The extractor stopped matching, so this gate proves nothing. Repair it before you lower the floor.");

        Assert.True(report.Length == 0, $"A cited test does not exist:\n{report}");
    }

    [Fact]
    public void EveryCitedProbeExists()
    {
        // A probe is a DIRECTORY, because that is what ProbeCorpusTests runs.
        // A same-named file left behind by a deleted probe would otherwise keep
        // this green while nothing executes it. probes/README.md is a file and
        // a real citation target, so it is named rather than glob-accepted.
        var probesDir = Path.Combine(GoldenFile.RepoRoot(), "probes");
        var probes = Directory
            .EnumerateDirectories(probesDir)
            .Select(entry => Path.GetFileName(entry) ?? string.Empty)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var documentation in Directory.EnumerateFiles(probesDir, "*.md"))
        {
            probes.Add(Path.GetFileName(documentation));
        }

        var report = new StringBuilder();
        var cited = 0;

        foreach (var (path, line, text) in Comments())
        {
            foreach (Match match in ProbeCitation.Matches(text))
            {
                var name = match.Groups[1].Value.TrimEnd('.', ',', ';', ')');
                var end = match.Index + match.Length;
                var isGlob = end < text.Length && text[end] == '*';
                if (name.Length == 0)
                {
                    continue;
                }

                cited++;
                if (isGlob)
                {
                    // A glob is a citation too. It holds while the corpus keeps a
                    // probe it names, and it rots the same way when none is left.
                    if (!probes.Any(entry => entry.StartsWith(name, StringComparison.Ordinal)))
                    {
                        report.AppendLine(
                            $"{Show(path)}:{line} cites probe glob '{name}', which matches no probe.");
                    }
                }
                else if (!probes.Contains(name))
                {
                    report.AppendLine($"{Show(path)}:{line} cites probe '{name}', which does not exist.");
                }
            }
        }

        Assert.True(
            cited >= LeastProbeCitations,
            $"Found only {cited} probe citations, below the floor of {LeastProbeCitations}. "
            + "The extractor stopped matching, so this gate proves nothing. Repair it, do not lower the floor.");

        Assert.True(report.Length == 0, $"A cited probe does not exist:\n{report}");
    }

    /// <summary>
    /// Why a paraphrase detector is declined, computed rather than asserted.
    /// #813 reports one rule restated across three surfaces whose wordings
    /// share no phrase beyond the subject noun. A lexical rule wide enough to
    /// join them fires on ordinary prose.
    ///
    /// <para>This counts the corpus the figure names — comment lines under
    /// <c>src/</c>, not Markdown — and reports the ratio it implies. It guards
    /// nothing, and reading it as a health check on the extractors would be the
    /// aggregate-vacuity error this repository has already made once. The floor
    /// that guards each extractor lives inside that extractor's own test.</para>
    /// </summary>
    [Fact]
    public void Citation_LimitIsRecordedNotHidden()
    {
        string[] genericVocabulary = ["refuse", "surface", "member"];

        var candidates = CommentsInSource()
            .Select(c => c.Text)
            .Where(t => t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 5)
            .Count(t => genericVocabulary.Any(word =>
                t.Contains(word, StringComparison.OrdinalIgnoreCase)));

        // Three surfaces is what #813 measured, and it is the numerator the
        // ratio is about. The assertion is on the RATIO, so shrinking the
        // corpus cannot quietly turn a bad detector into an acceptable one.
        var noisePerSignal = candidates / 3;

        Assert.True(
            noisePerSignal >= 100,
            $"A detector on that vocabulary triages {candidates} comment lines to find three, "
            + $"a ratio of {noisePerSignal} to 1. If that ratio has collapsed, the corpus changed "
            + "enough that a paraphrase gate is worth re-opening. Do not lower this to pass.");
    }

    /// <summary>
    /// The pin under <see cref="CompiledFiles"/>. A generated snapshot declares
    /// a type whose name ends in Tests, and no assembly runs it, so a citation
    /// to one must not resolve. This fails if the exclusions stop being read.
    /// </summary>
    [Fact]
    public void CompiledSet_HonoursEachProjectsExclusions()
    {
        var citable = CitableTypeNames();

        foreach (var excluded in new[] { "DoubleTests", "IncrementTests", "SafeRootTests" })
        {
            Assert.False(
                citable.Contains(excluded),
                $"'{excluded}' is declared only in a directory its project removes from "
                + "compilation, so nothing runs it and no citation to it can be honest. "
                + "The Compile Remove derivation has stopped working.");
        }

        // The same derivation must still admit a type that IS compiled.
        Assert.Contains("CitationIntegrityTests", citable);
    }

    /// <summary>
    /// The second limit, as committed evidence rather than an intention.
    /// Cross-surface VERBATIM duplication is detectable, unlike a paraphrase,
    /// and this PR does not detect it.
    ///
    /// <para>The corpus below is SYNTHETIC on purpose. A duplication the tree
    /// happens to hold today can be repaired by any unrelated change, and this
    /// test would then pass with no detector existing. A fixed corpus keeps it
    /// red until one does.</para>
    ///
    /// <para>#829 owns the detector. Its implementer runs this grouping over
    /// the live corpus and deletes these rows.</para>
    /// </summary>
    [Fact(Skip = "Requires #829: no gate finds verbatim cross-surface duplication")]
    public void EveryRuleIsStatedVerbatimInOnePlaceOnly()
    {
        const string Rule =
            "A module is a program root when two facts hold: no other module in the "
            + "directory imports it, and it carries at least one expression the compiler lowers.";

        (string Surface, string Text)[] corpus =
        [
            ("probes/README.md", Rule),
            ("src/Trulic.Compiler.Tests.E2E/ProbeCorpusTests.cs", Rule),
            ("src/Trulic.Compiler/Trulic.Compiler.csproj", Rule),
        ];

        var duplicated = corpus
            .GroupBy(row => row.Text, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => string.Join(", ", group.Select(row => row.Surface)))
            .ToList();

        Assert.True(
            duplicated.Count == 0,
            "One rule is stated verbatim in several surfaces:\n" + string.Join('\n', duplicated));
    }

    private static string Show(string path) =>
        Path.GetRelativePath(GoldenFile.RepoRoot(), path).Replace('\\', '/');

    /// <summary>
    /// "What types exist to be cited?" — the files the projects actually
    /// compile, so a type nothing builds cannot satisfy a citation.
    ///
    /// <para>Derived from each project's own <c>Compile Remove</c> rather than
    /// from a list here. Two directories of generated snapshots are excluded
    /// that way today, and they declare test-shaped type names that no assembly
    /// runs; <see cref="CompiledSet_HonoursEachProjectsExclusions"/> names them
    /// and fails if they become citable. A plain glob would let a citation to
    /// one of those pass. The next artifact directory someone excludes is
    /// picked up with no edit to this file.</para>
    ///
    /// <para>The residual limit: only <c>Compile Remove</c> is read, which is
    /// how this repo excludes a generated source.
    /// <see cref="CompiledSet_HonoursEachProjectsExclusions"/> fails if that
    /// stops being true.</para>
    /// </summary>
    private static IEnumerable<string> CompiledFiles()
    {
        foreach (var project in Directory.EnumerateFiles(
            Path.Combine(GoldenFile.RepoRoot(), "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var directory = Path.GetDirectoryName(project)!;
            var removals = CompileRemovals(project);

            foreach (var path in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                if (IsBuildArtifact(path))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
                if (!removals.Any(pattern => pattern.IsMatch(relative)))
                {
                    yield return path;
                }
            }
        }
    }

    /// <summary>
    /// The files a project removes from compilation. A generated snapshot is
    /// not an authored surface: nobody maintains its text, and a name inside it
    /// is emitted rather than cited. So it supplies no citable type and holds
    /// no citation either. One derivation answers both.
    /// </summary>
    private static HashSet<string> ExcludedFromCompilation()
    {
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var project in Directory.EnumerateFiles(
            Path.Combine(GoldenFile.RepoRoot(), "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var directory = Path.GetDirectoryName(project)!;
            var removals = CompileRemovals(project);
            if (removals.Count == 0)
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
                if (removals.Any(pattern => pattern.IsMatch(relative)))
                {
                    excluded.Add(path);
                }
            }
        }

        return excluded;
    }

    private static List<Regex> CompileRemovals(string project)
    {
        var patterns = new List<Regex>();
        foreach (Match match in CompileRemove.Matches(File.ReadAllText(project)))
        {
            var glob = match.Groups[1].Value.Replace('\\', '/');
            var expression = "^" + Regex.Escape(glob)
                .Replace(@"\*\*/", "(.*/)?")
                .Replace(@"\*\*", ".*")
                .Replace(@"\*", "[^/]*")
                .Replace(@"\?", "[^/]") + "$";
            patterns.Add(new Regex(expression, RegexOptions.IgnoreCase));
        }

        return patterns;
    }

    /// <summary>
    /// "Where do citations live?" — every comment-bearing file under
    /// <c>src/</c>, which is a wider set than the compiled one. A generated
    /// snapshot cannot supply a citable name but can still carry a citation,
    /// and a <c>.trulic</c> module or a project file carries one too.
    /// </summary>
    private static IEnumerable<string> CommentBearingFiles()
    {
        var root = Path.Combine(GoldenFile.RepoRoot(), "src");
        var generated = ExcludedFromCompilation();

        foreach (var path in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
        {
            if (IsBuildArtifact(path) || generated.Contains(path))
            {
                continue;
            }

            if (Path.GetExtension(path) is ".cs" or ".trulic" or ".csproj" or ".props" or ".targets")
            {
                yield return path;
            }
        }
    }

    private static bool IsBuildArtifact(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/bin/", StringComparison.Ordinal)
            || normalized.Contains("/obj/", StringComparison.Ordinal)
            || normalized.EndsWith(".g.cs", StringComparison.Ordinal);
    }

    /// <summary>
    /// Prose lives in a C# comment and in Markdown alike, and #813 is about a
    /// rule restated across both. AGENTS.md cites this test by name, so that
    /// citation is checked here too.
    /// </summary>
    private static IEnumerable<(string Path, int Line, string Text)> Comments() =>
        CommentsInSource().Concat(LinesInMarkdown());

    private static IEnumerable<(string Path, int Line, string Text)> LinesInMarkdown()
    {
        var root = GoldenFile.RepoRoot();
        var paths = Directory
            .EnumerateFiles(root, "*.md", SearchOption.AllDirectories)
            .Where(InScope);

        foreach (var path in paths)
        {
            var lines = File.ReadAllText(path).Replace("\r\n", "\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                yield return (path, i + 1, lines[i]);
            }
        }
    }

    /// <summary>
    /// Derived from the whole tree, never an allow-list of directories: a
    /// listed set silently omits the next Markdown file someone adds, and
    /// <c>probes/README.md</c> was already outside one.
    ///
    /// <para>Two kinds drop out, for two different reasons. Derived or
    /// vendored trees are not ours to repair: build output, an installed
    /// package, and machine-rendered docs. A dated record is not wrong to name
    /// a thing that has gone: CHANGELOG.md and an ADR both say what was true on
    /// one day, so "we deleted X" stays correct after X goes. A live design
    /// surface gets neither excuse.</para>
    /// </summary>
    private static bool InScope(string path)
    {
        var normalized = path.Replace('\\', '/');

        string[] derivedOrVendored =
        [
            "/bin/", "/obj/", "/node_modules/", "/docs/generated/", "/.git/",
        ];

        if (derivedOrVendored.Any(normalized.Contains))
        {
            return false;
        }

        return !normalized.Contains("/docs/adr/", StringComparison.Ordinal)
            && !normalized.EndsWith("/CHANGELOG.md", StringComparison.Ordinal);
    }

    /// <summary>
    /// Every type name a compiled file declares, read from the syntax tree
    /// rather than from raw text. A regex over file text counts a name inside a
    /// comment or a string literal, so a citation could satisfy itself.
    /// </summary>
    private static HashSet<string> CitableTypeNames()
    {
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in CompiledFiles())
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot();
            foreach (var node in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                declared.Add(node.Identifier.ValueText);
            }
        }

        return declared;
    }

    private static IEnumerable<(string Path, int Line, string Text)> CommentsInSource()
    {
        foreach (var path in CommentBearingFiles())
        {
            var text = File.ReadAllText(path);
            if (Path.GetExtension(path) is not ".cs")
            {
                // A .trulic module and a project file both carry citations, and
                // neither parses as C#. Every line is a candidate, and the
                // citation regex selects, exactly as it does for Markdown.
                var lines = text.Replace("\r\n", "\n").Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    yield return (path, i + 1, lines[i]);
                }

                continue;
            }

            var root = CSharpSyntaxTree.ParseText(text).GetRoot();

            foreach (var trivia in root.DescendantTrivia())
            {
                if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
                    && !trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)
                    && !trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                    && !trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
                {
                    continue;
                }

                var first = trivia.GetLocation().GetLineSpan().StartLinePosition.Line;
                var lines = trivia.ToFullString().Replace("\r\n", "\n").Split('\n');
                for (var offset = 0; offset < lines.Length; offset++)
                {
                    yield return (path, first + offset + 1, lines[offset]);
                }
            }
        }
    }
}
