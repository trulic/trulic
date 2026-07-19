using System.Text;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The docs-snippets gate (ADR-0017): every fenced <c>```trulic</c> block in
/// <c>docs/**</c> and the top-level <c>README.md</c> must parse and pass
/// semantic analysis. This is the mechanical enforcement of "nothing is
/// documented as shipped unless it is implemented" — a documented construct that
/// does not exist fails to parse or fails to resolve, and this test goes red.
///
/// A block that is a deliberately-invalid example, an illustrative fragment, or
/// pseudo-code opts out with an <c>ignore</c> flag on its info string
/// (<c>```trulic ignore</c>).
/// </summary>
public class DocsSnippetsCompilationTests
{
    [Fact]
    public void EveryDocTrulicSnippet_PassesCompileCheck()
    {
        var root = GoldenFile.RepoRoot();
        var failures = new StringBuilder();
        var checkedCount = 0;
        var ignoredCount = 0;

        foreach (var file in DocMarkdownFiles(root))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var snippets = DocSnippetExtractor.Extract(relative, File.ReadAllText(file));

            foreach (var snippet in snippets)
            {
                if (snippet.IsIgnored)
                {
                    ignoredCount++;
                    continue;
                }

                checkedCount++;
                var fatal = DocSnippetChecker.Check(snippet.Code);
                if (fatal.Count == 0)
                    continue;

                failures.AppendLine(
                    $"{snippet.RelativePath}: block #{snippet.BlockIndex} (opens at line {snippet.StartLine})");
                foreach (var d in fatal)
                    failures.AppendLine($"    {d.Code} @ {d.Location.Line}:{d.Location.Column}: {d.Message}");
            }
        }

        Assert.True(
            failures.Length == 0,
            $"Documentation contains ```trulic blocks that do not compile " +
            $"(checked {checkedCount}, ignored {ignoredCount}). Fix the example, or mark " +
            $"an illustrative fragment with ```trulic ignore.\n\n{failures}");
    }

    // Filesystem path case behavior: Linux paths are case-sensitive, Windows and
    // macOS are case-insensitive. Match the host so the docs/generated exclusion
    // holds regardless of how the enumerated path's case happens to be reported.
    private static readonly StringComparison PathPrefixComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private static IEnumerable<string> DocMarkdownFiles(string root)
    {
        // docs/generated/** is machine-emitted from real .trulic sources that
        // already pass the compiler, and is separately pinned by the docs-drift
        // gate. Its per-declaration pages are fragments by construction (a shape
        // without its dependencies), so exclude it — this gate is for the
        // hand-authored reference and guides.
        var generated = Path.Combine(root, "docs", "generated") + Path.DirectorySeparatorChar;
        var docs = Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories)
            .Where(p => !p.StartsWith(generated, PathPrefixComparison));
        var readme = Path.Combine(root, "README.md");
        return File.Exists(readme) ? docs.Append(readme) : docs;
    }
}
