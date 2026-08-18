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
/// <para>This test closes those two gaps. It reads every comment under
/// <c>src/</c> and every live Markdown design surface. It collects each token
/// that names a test type and each <c>probes/</c> path, then resolves both
/// against the tree.</para>
///
/// <para><b>The limit.</b> No gate here finds an uncited paraphrase. See
/// <see cref="Citation_LimitIsRecordedNotHidden"/> for the evidence.</para>
/// </summary>
public class CitationIntegrityTests
{
    private static readonly Regex TestTypeCitation = new(@"\b([A-Z]\w*Tests)\b", RegexOptions.Compiled);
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
        var declared = DeclaredTypeNames();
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
        // A probe citation names a probe directory, but probes/README.md is a
        // file. Both are real targets, so accept any entry.
        var probes = Directory
            .EnumerateFileSystemEntries(Path.Combine(GoldenFile.RepoRoot(), "probes"))
            .Select(entry => Path.GetFileName(entry) ?? string.Empty)
            .ToHashSet(StringComparer.Ordinal);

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
    /// A paraphrase detector is declined, with the measurement that declines
    /// it. #813 reports one rule restated across three surfaces. The three
    /// wordings share no phrase beyond the subject noun. A lexical rule wide
    /// enough to join them fires on ordinary prose, so it reports far more
    /// noise than signal. This test records that number so the limit cannot be
    /// forgotten, and fails if the corpus stops supporting it.
    ///
    /// <para>This guards nothing. It is a record, and reading it as a health
    /// check on the extractors is the error the tree already made: one count
    /// over a whole corpus stays green while a member goes dark. The floor
    /// that guards each extractor lives inside that extractor's own test.</para>
    /// </summary>
    [Fact]
    public void Citation_LimitIsRecordedNotHidden()
    {
        var sentences = Comments()
            .Select(c => c.Text)
            .Where(t => t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 5)
            .ToList();

        var subjectOnly = sentences.Count(t => t.Contains("refuse", StringComparison.OrdinalIgnoreCase)
            || t.Contains("surface", StringComparison.OrdinalIgnoreCase)
            || t.Contains("member", StringComparison.OrdinalIgnoreCase));

        Assert.True(
            subjectOnly > 200,
            "The three wordings in #813 share only generic vocabulary. A detector built on that "
            + $"vocabulary must triage {subjectOnly} comment lines to find three. If this count has "
            + "collapsed, re-open the question of a paraphrase gate.");
    }

    /// <summary>
    /// The second limit, as committed evidence rather than an intention.
    /// Cross-surface VERBATIM duplication is detectable, unlike a paraphrase,
    /// and this PR does not detect it.
    ///
    /// <para>The corpus below is SYNTHETIC, and it is deliberately not read
    /// from the tree. PR #824 stated its program-root rule in three surfaces,
    /// and repairs that in the round which ships it. A test that read the live
    /// tree would pass the moment that lands. Unskipping it later would then
    /// certify nothing. The rule text is #824's own, recorded before its
    /// repair.</para>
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

    private static IEnumerable<string> SourceFiles()
    {
        var root = Path.Combine(GoldenFile.RepoRoot(), "src");
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var normalized = path.Replace('\\', '/');
            if (normalized.Contains("/bin/", StringComparison.Ordinal)
                || normalized.Contains("/obj/", StringComparison.Ordinal)
                || normalized.EndsWith(".g.cs", StringComparison.Ordinal))
            {
                continue;
            }

            yield return path;
        }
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
    /// Every type name the tree declares, read from the syntax tree rather than
    /// from raw text. A regex over file text counts a name inside a comment or
    /// a string literal, so a citation could satisfy itself.
    /// </summary>
    private static HashSet<string> DeclaredTypeNames()
    {
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in SourceFiles())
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
        foreach (var path in SourceFiles())
        {
            var text = File.ReadAllText(path);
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
