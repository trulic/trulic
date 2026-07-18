using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class TransitionGraphAnalyzerTests
{
    private static (ShapeDecl Shape, SymbolTable Symbols) ParseShapeWithUnion(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var shape = module.Declarations.OfType<ShapeDecl>().First(s => s.Transitions is not null);
        return (shape, symbols);
    }

    // =========================================================================
    // Unreachable states
    // =========================================================================

    [Fact]
    public void UnreachableState_Produces_TRULIC2021()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Active
              Archived
              Orphan
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
                Archive() {
                  Active => Archived
                }
              }
            }
            """);
        // "Orphan" is never a target of any transition and not an initial state
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.Contains(diags, d =>
            d.Code == DiagnosticCodes.UnreachableState &&
            d.Message.Contains("Orphan"));
    }

    [Fact]
    public void AllStatesReachable_NoWarning()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Active
              Archived
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
                Archive() {
                  Active => Archived
                }
                Reopen() {
                  Archived => Draft
                }
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UnreachableState);
    }

    // =========================================================================
    // Dead-end states
    // =========================================================================

    [Fact]
    public void DeadEndState_NonTerminal_Produces_TRULIC2022()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Active
              Stuck
              Completed
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
                GetStuck() {
                  Active => Stuck
                }
                Complete() {
                  Active => Completed
                }
              }
            }
            """);
        // "Stuck" has no outgoing transitions but is not a natural terminal
        // (Completed is also a dead end, but may be considered terminal)
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.Contains(diags, d =>
            d.Code == DiagnosticCodes.DeadEndState &&
            d.Message.Contains("Stuck"));
    }

    // =========================================================================
    // Forbidden transitions
    // =========================================================================

    [Fact]
    public void ForbiddenTransition_Direct_Produces_TRULIC2020()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Active
              Shipped
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
                Ship() {
                  Active => Shipped
                }
                Revert() {
                  Shipped => Draft
                }
                forbidden Shipped => Draft because "Cannot revert shipped orders"
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.ForbiddenTransition);
    }

    [Fact]
    public void ForbiddenTransition_NotViolated_NoError()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Active
              Shipped
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
                Ship() {
                  Active => Shipped
                }
                forbidden Shipped => Active because "Cannot reactivate shipped"
              }
            }
            """);
        // No direct Shipped => Active transition exists, and no transitive path
        // from Shipped to Active exists in this graph
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.ForbiddenTransition);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitiveForbiddenPath);
    }

    [Fact]
    public void ForbiddenTransition_MultipleSources()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Active
              Shipped
              Cancelled
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
                Ship() {
                  Active => Shipped
                }
                Cancel() {
                  [Draft, Active] => Cancelled
                }
                Reopen() {
                  [Shipped, Cancelled] => Draft
                }
                forbidden [Shipped, Cancelled] => Draft because "Terminal states"
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.ForbiddenTransition);
    }

    [Fact]
    public void ForbiddenTransition_Transitive_Produces_TRULIC2026()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Review
              Published
            }

            shape Article {
              Status: Status
              transitions on Status {
                Submit() {
                  Draft => Review
                }
                Publish() {
                  Review => Published
                }
                Revert() {
                  Published => Draft
                }
                forbidden Published => Review because "Cannot re-review"
              }
            }
            """);
        // Published => Draft => Review creates a transitive path that violates
        // the forbidden Published => Review constraint
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.TransitiveForbiddenPath);
    }

    // =========================================================================
    // #494: payload-carrying variant targets (Cancelled(reason)) must feed the
    // transition graph. Resolving only bare/qualified identifiers dropped the
    // edge — voiding forbidden-path enforcement and firing a false unreachable.
    // =========================================================================

    private static int CountOf(IReadOnlyList<Diagnostic> diags, string code) =>
        diags.Count(d => d.Code == code);

    [Fact]
    public void PayloadCarryingTarget_ForbiddenPath_DirectlyAllowed_Produces_TRULIC2020()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Submitted
              Cancelled(Reason: String)
            }

            shape Order {
              Status: Status
              transitions on Status {
                Submit() {
                  Draft => Submitted
                }
                Cancel(reason: String) {
                  Submitted => Cancelled(reason)
                }
                forbidden Submitted => Cancelled because "hard constraint"
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);

        // The payload-carrying `Submitted => Cancelled(reason)` edge directly
        // allows the forbidden `Submitted => Cancelled`, so exactly one TRULIC2020
        // must fire. Pre-fix the edge was dropped and zero fired.
        Assert.Equal(1, CountOf(diags, DiagnosticCodes.ForbiddenTransition));
        var forbidden = diags.Single(d => d.Code == DiagnosticCodes.ForbiddenTransition);
        Assert.Contains("Submitted", forbidden.Message);
        Assert.Contains("Cancelled", forbidden.Message);
    }

    [Fact]
    public void PayloadCarryingTarget_IsReachable_NoFalse_TRULIC2021()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Submitted
              Cancelled(Reason: String)
            }

            shape Order {
              Status: Status
              transitions on Status {
                Submit() {
                  Draft => Submitted
                }
                Cancel(reason: String) {
                  [Draft, Submitted] => Cancelled(reason)
                }
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);

        // `Cancelled` is entered by the payload-carrying arrow, so it is not
        // unreachable. Pre-fix the edge was invisible and TRULIC2021 fired.
        Assert.Equal(0, CountOf(diags, DiagnosticCodes.UnreachableState));
        // Cancelled is the sole terminal (Submitted has an outgoing edge), so the
        // dead-end heuristic stays silent too.
        Assert.Equal(0, CountOf(diags, DiagnosticCodes.DeadEndState));
    }

    [Fact]
    public void QualifiedPayloadCarryingTarget_IsResolved()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Cancelled(Reason: String)
            }

            shape Order {
              Status: Status
              transitions on Status {
                Cancel(reason: String) {
                  Draft => Status.Cancelled(reason)
                }
                forbidden Draft => Cancelled because "hard constraint"
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);

        // A qualified payload-carrying call (Status.Cancelled(reason)) resolves to
        // the `Cancelled` variant just like the bare call form.
        Assert.Equal(1, CountOf(diags, DiagnosticCodes.ForbiddenTransition));
        Assert.Equal(0, CountOf(diags, DiagnosticCodes.UnreachableState));
    }

    [Fact]
    public void UnrecognizedTarget_ConstructorBlock_Produces_TRULIC2065()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Submitted
            }

            shape Order {
              Status: Status
              Reason: String
              transitions on Status {
                Submit() {
                  Draft => Submitted { Reason: "x" }
                }
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);

        // A constructor-block target is not a variant reference — it must be
        // reported (not silently dropped), so the graph's guarantees stay honest.
        Assert.Equal(1, CountOf(diags, DiagnosticCodes.UnrecognizedTransitionTarget));
        var diag = diags.Single(d => d.Code == DiagnosticCodes.UnrecognizedTransitionTarget);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Order", diag.Message);
    }

    // =========================================================================
    // Dead-end heuristic: a state named as a source in a `forbidden` clause is an
    // intended terminal, not a suspect dead end. This keeps multi-terminal state
    // machines (e.g. Shipped + Cancelled) quiet once payload targets are visible.
    // =========================================================================

    [Fact]
    public void ForbiddenSourceTerminals_AreNotFlaggedAsDeadEnds()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Active
              Shipped
              Cancelled
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
                Ship() {
                  Active => Shipped
                }
                Cancel() {
                  [Draft, Active] => Cancelled
                }
                forbidden {
                  Shipped => Draft because "shipped is terminal"
                  Cancelled => Active because "cancelled is terminal"
                }
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);

        // Both terminals are declared forbidden-sources → intended terminals →
        // zero dead-end warnings, even though there are two of them.
        Assert.Equal(0, CountOf(diags, DiagnosticCodes.DeadEndState));
    }

    [Fact]
    public void MultipleTerminals_WithoutForbidden_StillFlaggedAsDeadEnds()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph

            union Status {
              Draft
              Active
              Shipped
              Cancelled
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
                Ship() {
                  Active => Shipped
                }
                Cancel() {
                  [Draft, Active] => Cancelled
                }
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);

        // Contrast case: without a forbidden clause marking intent, the two
        // terminals trip the ">1 dead-end" heuristic (one warning each).
        Assert.Equal(2, CountOf(diags, DiagnosticCodes.DeadEndState));
    }
}
