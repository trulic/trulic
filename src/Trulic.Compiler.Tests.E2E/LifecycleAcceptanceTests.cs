using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Testing;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #744 acceptance criterion 1: the deletion lifecycle (five states, six
/// commands, two <c>never</c> lines, sixteen verify rows in five named groups)
/// is declared on its union, with no carrier shape, in at most 45 lines, and
/// its page shows the diagram, the start node, the final states and the
/// coverage matrix. The source is <c>probes/744-the-lifecycle-on-its-union</c>,
/// which the probe sweep compiles through Roslyn; the page is pinned in
/// <c>LifecycleGoldens/</c>.
/// </summary>
public class LifecycleAcceptanceTests
{
    private static string ProbePath => Path.Combine(
        GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "probes", "744-the-lifecycle-on-its-union", "Lifecycle.trulic");

    private static string PagePath => Path.Combine(
        GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "LifecycleGoldens", "Probe.Lifecycle.md.golden");

    private static (ModuleDecl Module, UnionDecl Lifecycle, string Source) Load()
    {
        var source = File.ReadAllText(ProbePath).ReplaceLineEndings("\n");
        var module = TrulicParser.Parse(source);
        return (module, module.Declarations.OfType<UnionDecl>().Single(u => u.Name == "DeletionStatus"), source);
    }

    [Fact]
    public void TheLifecycle_IsDeclaredOnItsUnion_InAtMost45Lines()
    {
        var (module, lifecycle, source) = Load();
        var block = lifecycle.Transitions!;

        Assert.DoesNotContain(module.Declarations, d => d is ShapeDecl or EntityDecl);
        Assert.Equal(5, lifecycle.Variants.Count);
        Assert.Equal(6, block.Entries.Count);
        Assert.Equal(2, block.Never.Count);
        Assert.Equal(5, block.VerifyBlocks.Count);
        Assert.Equal(16, block.VerifyBlocks.Sum(v => v.Assertions.Count));

        var lines = source.Split('\n');
        var first = lifecycle.Location.Line;
        var last = Array.FindIndex(lines, first, line => line == "}") + 1;
        Assert.True(last - first + 1 <= 45, $"the union spans {last - first + 1} lines");
    }

    [Fact]
    public void TheLifecycle_AnalysesClean()
    {
        var (module, _, _) = Load();

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
    }

    [Fact]
    public void ThePage_ShowsTheDiagram_TheStartNode_TheFinalStates_AndTheMatrix()
    {
        var (module, _, _) = Load();

        var page = DocumentationMarkdownEmitter.Emit(module);

        Assert.DoesNotContain('\r', page);
        Assert.Contains("```mermaid\nflowchart LR\n", page);
        Assert.Contains("    __start --> NotAttempted\n", page);
        Assert.Contains("**Starts as:** `NotAttempted`", page);
        Assert.Contains("**Final states:** `Deleted`", page);
        Assert.Contains(
            "| State | `MarkForReview` | `InvalidateReview` | `Succeed` | `Fail` | `Retry` | `Resolve` |", page);
        GoldenFile.AssertMatches(
            PagePath, page,
            "The rendered page of the #744 lifecycle changed: the diagram, the start node, the final states or the matrix moved.");
    }
}
