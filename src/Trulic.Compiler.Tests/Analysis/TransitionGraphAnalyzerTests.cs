using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Analysis;

public class TransitionGraphAnalyzerTests
{
    private static (ShapeDeclarationSyntax Shape, SymbolTable Symbols) ParseShapeWithUnion(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().First(s => s.Transitions is not null);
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
                Activate {
                  Draft => Active
                }
                Archive {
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
                Activate {
                  Draft => Active
                }
                Archive {
                  Active => Archived
                }
                Reopen {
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

    // =========================================================================
    // Forbidden transitions
    // =========================================================================

    [Fact]
    public void Never_DirectArrow_Produces_TRULIC2020()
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
                Activate {
                  Draft => Active
                }
                Ship {
                  Active => Shipped
                }
                Revert {
                  Shipped => Draft
                }
                never Shipped => Draft because "Cannot revert shipped orders"
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.NeverArrowExists);
    }

    [Fact]
    public void Never_NotViolated_NoError()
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
                Activate {
                  Draft => Active
                }
                Ship {
                  Active => Shipped
                }
                never Shipped => Active because "Cannot reactivate shipped"
              }
            }
            """);
        // No direct Shipped => Active transition exists, and no transitive path
        // from Shipped to Active exists in this graph
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NeverArrowExists);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NeverEverRouteExists);
    }

    [Fact]
    public void Never_MultipleSources()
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
                Activate {
                  Draft => Active
                }
                Ship {
                  Active => Shipped
                }
                Cancel {
                  [Draft, Active] => Cancelled
                }
                Reopen {
                  [Shipped, Cancelled] => Draft
                }
                never [Shipped, Cancelled] => Draft because "Terminal states"
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.NeverArrowExists);
    }

    [Fact]
    public void NeverEver_Transitive_Produces_TRULIC2026_ErrorPrintingTheRoute()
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
                Submit {
                  Draft => Review
                }
                Publish {
                  Review => Published
                }
                Revert {
                  Published => Draft
                }
                never ever Published => Review because "Cannot re-review"
              }
            }
            """);
        // Published => Draft => Review is a route that falsifies the claim.
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);
        var hit = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.NeverEverRouteExists, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Equal(
            "'never ever Published => Review' is false: the route Published => Draft => Review reaches 'Review' (Cannot re-review)",
            hit.Message);
    }

    [Fact]
    public void Never_HoldsButRouteExists_Produces_TRULIC2162_HintNamingNeverEver()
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
                Submit: Draft => Review
                Publish: Review => Published
                Revert: Published => Draft
                never Published => Review
              }
            }
            """);
        var hit = Assert.Single(TransitionGraphAnalyzer.Analyze(shape, symbols));
        Assert.Equal(DiagnosticCodes.NeverHoldsButRouteExists, hit.Code);
        Assert.Equal(DiagnosticSeverity.Info, hit.Severity);
        Assert.Equal(
            "'Published' still reaches 'Review' through Published => Draft => Review; write `never ever` to rule out the route",
            hit.Message);
    }

    [Fact]
    public void NeverEver_NoRoute_IsSilent()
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
                Submit: Draft => Review
                Publish: Review => Published
                never ever [Published, Review] => Draft
              }
            }
            """);
        Assert.Empty(TransitionGraphAnalyzer.Analyze(shape, symbols));
    }

    // =========================================================================
    // #494: payload-carrying variant targets (Cancelled(reason)) must feed the
    // transition graph. Resolving only bare/qualified identifiers dropped the
    // edge — voiding `never`-claim enforcement and firing a false unreachable.
    // =========================================================================

    private static int CountOf(IReadOnlyList<Diagnostic> diags, string code) =>
        diags.Count(d => d.Code == code);

    [Fact]
    public void PayloadCarryingTarget_NeverClaim_DirectlyAllowed_Produces_TRULIC2020()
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
                Submit {
                  Draft => Submitted
                }
                Cancel(reason: String) {
                  Submitted => Cancelled(reason)
                }
                never Submitted => Cancelled because "hard constraint"
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);

        // The payload-carrying `Submitted => Cancelled(reason)` edge directly
        // allows the ruled-out `Submitted => Cancelled`, so exactly one TRULIC2020
        // must fire. Pre-fix the edge was dropped and zero fired.
        Assert.Equal(1, CountOf(diags, DiagnosticCodes.NeverArrowExists));
        var claim = diags.Single(d => d.Code == DiagnosticCodes.NeverArrowExists);
        Assert.Contains("Submitted", claim.Message);
        Assert.Contains("Cancelled", claim.Message);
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
                Submit {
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
                never Draft => Cancelled because "hard constraint"
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);

        // A qualified payload-carrying call (Status.Cancelled(reason)) resolves to
        // the `Cancelled` variant just like the bare call form.
        Assert.Equal(1, CountOf(diags, DiagnosticCodes.NeverArrowExists));
        Assert.Equal(0, CountOf(diags, DiagnosticCodes.UnreachableState));
    }

    [Fact]
    public void UnrecognizedTarget_ListLiteral_Produces_TRULIC2066()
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
                Submit {
                  Draft => [Submitted]
                }
              }
            }
            """);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);

        // A target that is not a variant reference must be reported (not
        // silently dropped), so the graph's guarantees stay honest.
        Assert.Equal(1, CountOf(diags, DiagnosticCodes.UnrecognizedTransitionTarget));
        var diag = diags.Single(d => d.Code == DiagnosticCodes.UnrecognizedTransitionTarget);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Order", diag.Message);
    }

    /// <summary>
    /// A case's record literal names its case (#744; local review N5): it is
    /// how ADR-0013 spells a state with two or more payload fields, and the
    /// form <c>compile fix</c> writes for a positional one, so the graph
    /// places it. Until then it was TRULIC2066, which this test pinned as
    /// "a constructor block is not a variant reference"; a field the case
    /// does not declare is now the record literal's own TRULIC2070, at the
    /// field, as it is anywhere else.
    /// </summary>
    [Fact]
    public void ARecordLiteralTarget_EntersItsCase_AndItsFieldsAreTheCases()
    {
        const string source = """
            module Test.Graph

            union Status {
              Draft
              Submitted
            }

            shape Order {
              Status: Status
              Reason: String
              transitions on Status {
                Submit {
                  Draft => Submitted { Reason: "x" }
                }
                never Draft => Submitted
              }
            }
            """;
        var (shape, symbols) = ParseShapeWithUnion(source);
        var diags = TransitionGraphAnalyzer.Analyze(shape, symbols);

        Assert.Equal(0, CountOf(diags, DiagnosticCodes.UnrecognizedTransitionTarget));
        Assert.Equal(1, CountOf(diags, DiagnosticCodes.NeverArrowExists));
        var field = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.NeverArrowExists);
        Assert.Equal(DiagnosticCodes.InvalidVariantConstructionField, field.Code);
        Assert.Equal((13, 28), (field.Location.Line, field.Location.Column));
    }

    /// <summary>
    /// A record-literal target's field values are typed at the case's
    /// payload fields, as a call's arguments are (#744; local recheck R2 of
    /// 5d25a5ed, repro e18b): <c>Checking { Rid: "x", Nights: n }</c> was
    /// accepted and failed in the generated C#, because the bare case named
    /// no type whose fields the typer could read. A field the case does not
    /// declare and a field left out are TRULIC2070, and a bare case's
    /// literal elsewhere, as a function's result, is typed the same way.
    /// </summary>
    [Theory]
    [InlineData("Check(n: Integer): Booking(rid) => Checking { Rid: \"x\", Nights: n }", "", "TRULIC2115 11:56 a `String` cannot fill the `Integer` slot required here by field 'Rid' of 'Room'")]
    [InlineData("Check(n: Integer): Booking(rid) => Room.Checking { Rid: \"x\", Nights: n }", "", "TRULIC2115 11:61 ")]
    [InlineData("Check(n: Integer): Booking(rid) => Checking { Rid: rid, Night: n }", "", "TRULIC2070 11:61 Variant 'Room.Checking' has no field 'Night'")]
    [InlineData("Check(n: Integer): Booking(rid) => Checking { Rid: rid }", "", "TRULIC2070 11:40 Variant 'Room.Checking' construction is missing field 'Nights'")]
    [InlineData("Check(n: Integer): Booking(rid) => Booking(\"x\")", "", "TRULIC2115 11:48 a `String` cannot fill the `Integer` slot required here by payload 1 of variant 'Booking'")]
    [InlineData("Check(n: Integer): Booking(rid) => Checking { Rid: rid, Nights: n }",
        "pure Stay(n: Integer): Room\n{\n  return Checking { Rid: \"x\", Nights: n };\n}\n", "TRULIC2115 21:26 a `String` cannot fill the `Integer` slot required here by field 'Rid' of 'Room'")]
    public void ARecordLiteralTarget_TypesEachFieldAtItsPayloadSlot(string arrow, string extra, string expected)
    {
        var source = "module Exp.R\n\nunion Room {\n  Free\n  Booking(Rid: Integer)\n  Checking(Rid: Integer, Nights: Integer)\n\n"
            + "  transitions {\n    init Free\n    Book(rid: Integer): Free => Booking(rid)\n    " + arrow + "\n\n"
            + "    verify \"v\" {\n      Book(Free, 7) == Booking(7)\n    }\n  }\n}\n\n" + extra;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}")
            .ToList();
        // Once, by one owner, at the value.
        var at = string.Join(' ', expected.Split(' ').Take(2)) + " ";
        Assert.True(errors.Count(error => error.StartsWith(at, StringComparison.Ordinal)) == 1
                && errors.Any(error => error.StartsWith(expected, StringComparison.Ordinal)),
            $"expected `{expected}…` once, got:\n" + string.Join("\n", errors));
    }

    // =========================================================================
    // #744: a union's own block — the entry (`init`), creation arrows, and the
    // graph the analyzer, IsTerminal and the docs read.
    // =========================================================================

    private static UnionDeclarationSyntax ParseUnion(string source) =>
        TrulicParser.Parse(source).Declarations.OfType<UnionDeclarationSyntax>().Single(u => u.Transitions is not null);

    [Fact]
    public void Union_InitDeclaredAndUsedAsSource_Produces_TRULIC2161()
    {
        var union = ParseUnion("""
            module Test.Graph
            union Status {
              Draft
              Active
              transitions {
                init Draft
                Start: init => Active
              }
            }
            """);
        var hit = Assert.Single(TransitionGraphAnalyzer.Analyze(union));
        Assert.Equal(DiagnosticCodes.InitDeclaredAndUsed, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Equal(
            "Transition 'Start' in union 'Status' enters its target from `init`, but the block also " +
                "declares `init Draft`; the entry is declared or made by creation arrows, not both",
            hit.Message);
    }

    [Fact]
    public void Union_InitDeclaredOnly_IsSilent()
    {
        var union = ParseUnion("""
            module Test.Graph
            union Status {
              Draft
              Active
              transitions {
                init Draft
                Activate: Draft => Active
              }
            }
            """);
        Assert.Empty(TransitionGraphAnalyzer.Analyze(union));
    }

    [Fact]
    public void Union_CreationArrowMixedWithStateArrow_Produces_TRULIC2163()
    {
        var union = ParseUnion("""
            module Test.Graph
            union Status {
              Draft
              Active
              transitions {
                Start {
                  init => Draft
                  Active => Draft
                }
                Activate: Draft => Active
              }
            }
            """);
        var hit = Assert.Single(TransitionGraphAnalyzer.Analyze(union));
        Assert.Equal(DiagnosticCodes.CreationArrowNotAllowed, hit.Code);
        Assert.Equal(
            "Transition 'Start' in union 'Status' mixes a creation arrow (`init => ...`) with arrows from states; "
            + "a creation transition takes no state",
            hit.Message);
    }

    [Fact]
    public void Union_SeveralCreationArrowsInOneTransition_Produce_TRULIC2163()
    {
        var union = ParseUnion("""
            module Test.Graph
            union Status {
              Draft
              Active
              transitions {
                Start {
                  init => Draft
                  init => Active
                }
                Activate: Draft => Active
              }
            }
            """);
        var hit = Assert.Single(TransitionGraphAnalyzer.Analyze(union));
        Assert.Equal(DiagnosticCodes.CreationArrowNotAllowed, hit.Code);
        Assert.Equal(
            "Transition 'Start' in union 'Status' has 2 creation arrows and no `when` guard, "
            + "so only the first is ever taken",
            hit.Message);
        Assert.Equal(8, hit.Location.Line);
    }

    [Fact]
    public void Union_CreationArrowToUnchanged_Produces_TRULIC2163()
    {
        var union = ParseUnion("""
            module Test.Graph
            union Status {
              Draft
              Active
              transitions {
                init Draft
                Start: init => unchanged
                Activate: Draft => Active
              }
            }
            """);
        var hits = TransitionGraphAnalyzer.Analyze(union)
            .Where(d => d.Code == DiagnosticCodes.CreationArrowNotAllowed)
            .ToList();
        var hit = Assert.Single(hits);
        Assert.Equal(
            "Transition 'Start' in union 'Status' writes `init => unchanged`, "
            + "but there is no state to keep before the value exists",
            hit.Message);
    }

    [Fact]
    public void Shape_CreationArrow_Produces_TRULIC2163()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Graph
            union Status {
              Draft
              Active
            }
            shape Order {
              Status: Status
              transitions on Status {
                Start: init => Draft
                Activate: Draft => Active
              }
            }
            """);
        var hit = Assert.Single(TransitionGraphAnalyzer.Analyze(shape, symbols));
        Assert.Equal(DiagnosticCodes.CreationArrowNotAllowed, hit.Code);
        Assert.Contains("cannot create its state", hit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Union_CreationArrowsOnly_AreTheEntry_AndSilent()
    {
        var union = ParseUnion("""
            module Test.Graph
            union Status {
              Draft
              Active
              transitions {
                Start: init => Draft
                Activate: Draft => Active
              }
            }
            """);
        Assert.Empty(TransitionGraphAnalyzer.Analyze(union));
        var graph = TransitionGraph.Of(union.Transitions!, union);
        Assert.Equal(["Draft"], graph.StartStates);
        Assert.Equal(["Active"], graph.FinalStates);
    }

    [Fact]
    public void Union_WithInit_StateNoRouteFromInitEnters_Produces_TRULIC2021()
    {
        // `Archived` is a source, so the old rule called it reachable; from
        // the entry no route enters it.
        var union = ParseUnion("""
            module Test.Graph
            union Status {
              Draft
              Active
              Archived
              transitions {
                init Draft
                Activate: Draft => Active
                Restore: Archived => Draft
              }
            }
            """);
        var hit = Assert.Single(TransitionGraphAnalyzer.Analyze(union));
        Assert.Equal(DiagnosticCodes.UnreachableState, hit.Code);
        Assert.Equal(
            "State 'Archived' in union 'Status' is unreachable: no route from `init` enters it", hit.Message);
    }

    [Fact]
    public void Union_NeverFromInit_ChecksTheEntryRoute()
    {
        var union = ParseUnion("""
            module Test.Graph
            union Status {
              Draft
              Active
              transitions {
                init Draft
                Activate: Draft => Active
                never ever init => Active
              }
            }
            """);
        var hit = Assert.Single(TransitionGraphAnalyzer.Analyze(union));
        Assert.Equal(DiagnosticCodes.NeverEverRouteExists, hit.Code);
        Assert.Contains("the route init => Draft => Active", hit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FinalStates_UnchangedAndSelfArrowsLeaveAStateFinal()
    {
        var union = ParseUnion("""
            module Test.Graph
            union Status {
              Draft
              Done
              Failed
              transitions {
                init Draft
                Finish: Draft => Done
                Fail: Draft => Failed
                Touch: Done => unchanged
                Retry: Failed => Failed
              }
            }
            """);
        var graph = TransitionGraph.Of(union.Transitions!, union);
        Assert.Equal(["Done", "Failed"], graph.FinalStates);
        Assert.Equal(["Draft"], graph.StartStates);
        Assert.Null(graph.Route("Done", "Draft"));
        Assert.Equal(["Draft", "Done"], graph.Route("Draft", "Done"));
    }

    [Fact]
    public void FinalStates_WithoutInit_AStateOnlyASelfArrowEntersIsFinal()
    {
        // No arrow leaves `Active` for another state, so it is final even
        // though only its own self-arrow enters it.
        var union = ParseUnion("""
            module Test.Graph
            union Status {
              Draft
              Done
              Active
              transitions {
                Finish: Draft => Done
                Stay: Active => Active
              }
            }
            """);
        var graph = TransitionGraph.Of(union.Transitions!, union);
        Assert.Equal(["Done", "Active"], graph.FinalStates);
    }

    [Fact]
    public void FinalStates_WithInit_AStateNoRouteEnters_IsNotFinal()
    {
        // `Orphan` enters itself, but no route from `init` reaches it, so the
        // generated `IsTerminal` must not answer true for it.
        var union = ParseUnion("""
            module Test.Graph
            union Status {
              Draft
              Done
              Orphan
              transitions {
                init Draft
                Finish: Draft => Done
                Stay: Orphan => Orphan
              }
            }
            """);
        var graph = TransitionGraph.Of(union.Transitions!, union);
        Assert.Equal(["Done"], graph.FinalStates);
    }

    [Fact]
    public void FinalStates_ASingleSourceUnchangedArrow_EntersItsStateLikeASelfArrow()
    {
        var union = ParseUnion("""
            module Test.Graph
            union Status {
              Draft
              Done
              Active
              transitions {
                Finish: Draft => Done
                Hold: Active => unchanged
              }
            }
            """);
        var graph = TransitionGraph.Of(union.Transitions!, union);
        Assert.Equal(["Done", "Active"], graph.FinalStates);
        // An `unchanged` arrow still adds no edge.
        Assert.Empty(graph.Successors("Active"));
    }
}
