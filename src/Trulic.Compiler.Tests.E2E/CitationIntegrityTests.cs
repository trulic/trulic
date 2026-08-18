using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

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
    private static readonly Regex DeclaredType = new(
        @"\b(?:class|record|struct|interface)\s+([A-Za-z_]\w*)", RegexOptions.Compiled);

    [Fact]
    public void EveryCitedTestTypeExists()
    {
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in SourceFiles())
        {
            foreach (Match match in DeclaredType.Matches(File.ReadAllText(path)))
            {
                declared.Add(match.Groups[1].Value);
            }
        }

        var report = new StringBuilder();
        foreach (var (path, line, text) in Comments())
        {
            foreach (Match match in TestTypeCitation.Matches(text))
            {
                if (!declared.Contains(match.Groups[1].Value))
                {
                    report.AppendLine(
                        $"{Show(path)}:{line} cites '{match.Groups[1].Value}', which no type declares.");
                }
            }
        }

        Assert.True(report.Length == 0, $"A cited test does not exist:\n{report}");
    }

    [Fact]
    public void EveryCitedProbeExists()
    {
        // A probe citation names a probe directory, but probes/README.md is a
        // file. Both are real targets, so accept any entry.
        var probes = Directory
            .EnumerateFileSystemEntries(Path.Combine(GoldenFile.RepoRoot(), "probes"))
            .Select(Path.GetFileName)
            .ToHashSet(StringComparer.Ordinal)!;

        var report = new StringBuilder();
        foreach (var (path, line, text) in Comments())
        {
            foreach (Match match in ProbeCitation.Matches(text))
            {
                var after = match.Index + match.Length;
                if (after < text.Length && text[after] == '*')
                {
                    continue;
                }

                var name = match.Groups[1].Value.TrimEnd('.', ',', ';', ')', '-');
                if (name.Length > 0 && !probes.Contains(name))
                {
                    report.AppendLine($"{Show(path)}:{line} cites probe '{name}', which does not exist.");
                }
            }
        }

        Assert.True(report.Length == 0, $"A cited probe does not exist:\n{report}");
    }

    /// <summary>
    /// A paraphrase detector is declined, with the measurement that declines
    /// it. #813 reports one rule restated across three surfaces. The three
    /// wordings share no phrase beyond the subject noun. A lexical rule wide
    /// enough to join them fires on ordinary prose, so it reports far more
    /// noise than signal. This test records that number so the limit cannot be
    /// forgotten, and fails if the corpus stops supporting it.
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
        var paths = Directory.EnumerateFiles(root, "*.md", SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories))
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
    /// A dated record is out of scope. CHANGELOG.md and an ADR both say what
    /// was true on one day, and "we deleted X" stays correct after X goes. A
    /// live design surface must not name a thing that no longer exists.
    /// </summary>
    private static bool InScope(string path)
    {
        var normalized = path.Replace('\\', '/');
        return !normalized.Contains("/docs/generated/", StringComparison.Ordinal)
            && !normalized.Contains("/docs/adr/", StringComparison.Ordinal)
            && !normalized.EndsWith("/CHANGELOG.md", StringComparison.Ordinal);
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
