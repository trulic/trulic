using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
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
    private const string LifecycleSource = """
        module Probe.Lifecycle

        union FailureReason {
          Transient, Permanent
        }

        /// Whether a record's deletion went through, as the host's status column stores it.
        union DeletionStatus {
          NotAttempted, DeletionCandidate, Deleted, Failed, NeedsManualDeletion
          transitions {
            init NotAttempted
            MarkForReview: NotAttempted => DeletionCandidate
            InvalidateReview: DeletionCandidate => NotAttempted
            Succeed: DeletionCandidate => Deleted
            Fail(reason: FailureReason, attempts: Integer) {
              DeletionCandidate => NeedsManualDeletion when reason == Permanent || attempts >= 3
              DeletionCandidate => Failed
            }
            Retry: Failed => DeletionCandidate
            Resolve: NeedsManualDeletion => Deleted
            never ever Deleted => Failed because "a late failure never undoes a deletion"
            never Deleted => NotAttempted because "a deleted record is not reviewed again"
            verify "review" {
              MarkForReview(NotAttempted) is DeletionCandidate
              InvalidateReview(DeletionCandidate) is NotAttempted
              MarkForReview(Deleted) rejects NotAllowed
            }
            verify "deletion" {
              Succeed(DeletionCandidate) is Deleted
              Succeed(NotAttempted) rejects NotAllowed
              Resolve(NeedsManualDeletion) is Deleted
            }
            verify "failures" {
              Fail(DeletionCandidate, FailureReason.Permanent, 1) is NeedsManualDeletion
              Fail(DeletionCandidate, FailureReason.Transient, 3) is NeedsManualDeletion
              Fail(DeletionCandidate, FailureReason.Transient, 2) is Failed
              Fail(Deleted, FailureReason.Transient, 1) rejects NotAllowed
            }
            verify "retries" {
              Retry(Failed) is DeletionCandidate
              Retry(Deleted) rejects NotAllowed
              Retry(NeedsManualDeletion) rejects NotAllowed
            }
            verify "final" {
              Resolve(Failed) rejects NotAllowed
              InvalidateReview(Deleted) rejects NotAllowed
              Succeed(Deleted) rejects NotAllowed
            }
          }
        }
        """;

    private static (ModuleDecl Module, UnionDeclarationSyntax Lifecycle, string Source) Load()
    {
        var source = LifecycleSource.ReplaceLineEndings("\n");
        var module = TrulicParser.Parse(source);
        return (module, module.Declarations.OfType<UnionDeclarationSyntax>().Single(u => u.Name == "DeletionStatus"), source);
    }

    [Fact]
    public void TheLifecycle_IsDeclaredOnItsUnion_InAtMost45Lines()
    {
        var (module, lifecycle, source) = Load();
        var block = lifecycle.Transitions!;

        Assert.DoesNotContain(module.Declarations, d => d is ShapeDeclarationSyntax or EntityDeclarationSyntax);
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

        var page = DocRender.Markdown(module);

        Assert.DoesNotContain('\r', page);
        Assert.Contains("```mermaid\nflowchart LR\n", page);
        Assert.Contains("    __start --> NotAttempted\n", page);
        Assert.Contains("**Starts as:** `NotAttempted`", page);
        Assert.Contains("**Final states:** `Deleted`", page);
        Assert.Contains(
            "| State | `MarkForReview` | `InvalidateReview` | `Succeed` | `Fail` | `Retry` | `Resolve` |", page);
    }
}
