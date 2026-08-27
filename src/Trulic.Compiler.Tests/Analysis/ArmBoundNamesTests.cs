using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The binder's single reader for "which names does this pattern bind"
/// (<c>ExpressionTypes.ArmBoundNames</c>) and the scope it produces. Both
/// consumers ride on it — <see cref="BoundSites"/> shadow-dropping and the
/// emit-time <c>MatchBindingShadowRenamer</c> — so an under-reported binder
/// is a silent wrong-narrowing in one and uncompilable C# in the other
/// (#596 review round 4).
/// <para>
/// Asserted as WHOLE SEQUENCES, in source order: the order is load-bearing
/// (it decides which occurrence of a repeated name is authoritative), so a
/// containment assertion would not pin it.
/// </para>
/// </summary>
public class ArmBoundNamesTests
{
    private static List<string> BoundNames(string pattern) =>
        ExpressionTypes.ArmBoundNames(TrulicParser.ParseExpression(pattern)).ToList();

    [Fact]
    public void TopLevelPositionalBinders_AreReadInOrder()
    {
        Assert.Equal(["a", "b"], BoundNames("Both(a, b)"));
    }

    [Fact]
    public void TopLevelNamedBinders_AreReadInOrder()
    {
        Assert.Equal(["w", "h"], BoundNames("Rect { Width: w, Height: h }"));
    }

    [Fact]
    public void DiscardsAndLiterals_BindNothing()
    {
        Assert.Equal([], BoundNames("Both(_, _)"));
        Assert.Equal([], BoundNames("Circle(0)"));
        Assert.Equal(["r"], BoundNames("Both(_, r)"));
    }

    [Fact]
    public void RepeatedName_IsReportedOncePerOCCURRENCE()
    {
        // Not de-duplicated: the emitter renames per occurrence, so both
        // slots must be visible.
        Assert.Equal(["r", "r"], BoundNames("Both { Left: r, Right: r }"));
    }

    /// <summary>
    /// `Some(x)` parses to its own `SomeExpr` node rather than a call over
    /// `Some`, and a reader switching on call shapes alone saw no binder at
    /// all (#725, #874 review). Every `CallExpr` row above has a twin here.
    /// </summary>
    [Fact]
    public void OptionPayloadBinder_IsRead()
    {
        Assert.Equal(["v"], BoundNames("Some(v)"));
    }

    [Fact]
    public void DiscardInAnOptionPayload_BindsNothing()
    {
        Assert.Equal([], BoundNames("Some(_)"));
    }

    [Fact]
    public void NestedBinderInsideAnOptionPayload_IsRead()
    {
        Assert.Equal(["r"], BoundNames("Some(One(r))"));
        Assert.Equal(["r"], BoundNames("Some(Box { X: r })"));
    }

    [Fact]
    public void AnOptionPayloadNestedInACall_IsRead()
    {
        Assert.Equal(["r"], BoundNames("Holds(Some(r))"));
    }

    [Fact]
    public void NestedPositionalBinder_IsRead()
    {
        // Round 4: a reader that stopped at the top level missed this, so the
        // emitter left the binder un-renamed (CS0136) and shadow-dropping
        // kept a guard the arm had rebound.
        Assert.Equal(["r"], BoundNames("Holds(One(r))"));
    }

    [Fact]
    public void NestedNamedBinder_IsRead()
    {
        Assert.Equal(["r"], BoundNames("Holds { Slot: Box { X: r } }"));
    }

    [Fact]
    public void NestedAndTopLevelBinders_AreReadInSourceOrder()
    {
        Assert.Equal(["outer", "inner"], BoundNames("Pair(outer, One(inner))"));
        Assert.Equal(["inner", "outer"], BoundNames("Pair(One(inner), outer)"));
    }

    [Fact]
    public void DeeplyNestedBinder_IsRead()
    {
        Assert.Equal(["r"], BoundNames("A(B(C(r)))"));
    }

    // ---- the scope those names produce -------------------------------------

    [Fact]
    public void NestedBinder_IsDroppedFromTheArmScope_NotLeftWithTheOuterType()
    {
        // A nested binder rebinds its name, but typing it needs the INNER
        // variant's payload, which this reader does not resolve. It must be
        // DROPPED rather than left carrying the shadowed outer type — a
        // consumer then refuses honestly instead of reasoning over the wrong
        // domain (the module's stated rule for un-resolvable bindings).
        var module = TrulicParser.Parse("""
            module Test.NestedScope
            union Cell {
              One(Value: Integer)
              Empty
            }
            union Wrapper {
              Holds(Slot: Cell)
              Nothing
            }
            pure Peek(w: Wrapper, r: String): Integer
              verify "p" {
                (Wrapper.Nothing, "x") == 0
              }
            {
              return 0;
            }
            """);
        var analysis = ModuleAnalysis.Build(module);
        var outer = new Dictionary<string, string>(System.StringComparer.Ordinal) { ["r"] = "String" };

        var armScope = ExpressionTypes.ExtendWithArmBindings(
            TrulicParser.ParseExpression("Holds(One(r))"), outer, analysis, subjectOwner: "Wrapper");

        Assert.False(armScope.ContainsKey("r"));
    }

    [Fact]
    public void TopLevelBinder_IsTypedFromTheVariantPayload()
    {
        // The differential partner of the test above: the same shape of
        // pattern, but with the binder in a position this reader CAN type —
        // so a drop here would be a regression, not conservatism.
        var module = TrulicParser.Parse("""
            module Test.TopLevelScope
            union Cell {
              One(Value: Integer)
              Empty
            }
            pure Peek(c: Cell, r: String): Integer
              verify "p" {
                (Cell.Empty, "x") == 0
              }
            {
              return 0;
            }
            """);
        var analysis = ModuleAnalysis.Build(module);
        var outer = new Dictionary<string, string>(System.StringComparer.Ordinal) { ["r"] = "String" };

        var armScope = ExpressionTypes.ExtendWithArmBindings(
            TrulicParser.ParseExpression("One(r)"), outer, analysis, subjectOwner: "Cell");

        Assert.Equal("Integer", armScope["r"]);
    }
}
