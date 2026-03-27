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

    [Fact(Skip = "Requires v0.4: transition graph analysis")]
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

    [Fact(Skip = "Requires v0.4: transition graph analysis")]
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

    [Fact(Skip = "Requires v0.4: transition graph analysis")]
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

    [Fact(Skip = "Requires v0.4: forbidden transitions")]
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
                forbidden Shipped => Draft because "Cannot revert shipped orders"
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.ForbiddenTransition);
    }

    [Fact(Skip = "Requires v0.4: forbidden transitions")]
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
                forbidden Draft => Shipped because "Must activate first"
              }
            }
            """);
        // No direct Draft => Shipped transition exists, and no transitive path exists
        // that violates the forbidden rule (Draft => Active => Shipped is allowed)
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.ForbiddenTransition);
    }

    [Fact(Skip = "Requires v0.4: forbidden transitions")]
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
                forbidden [Shipped, Cancelled] => Draft because "Terminal states"
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.ForbiddenTransition);
    }

    [Fact(Skip = "Requires v0.4: transitive forbidden paths")]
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
}
