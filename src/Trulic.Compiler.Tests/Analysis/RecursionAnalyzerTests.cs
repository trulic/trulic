using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="RecursionAnalyzer"/>. Trulic functions must terminate
/// by construction — direct, indirect, and mutual recursion are all rejected
/// with <c>TRULIC2038</c>, while recursive *type* definitions and non-recursive
/// code remain accepted.
/// </summary>
public class RecursionAnalyzerTests
{
    private static List<Diagnostic> AnalyzeSources(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        return SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.RecursiveCallGraph)
            .ToList();
    }

    [Fact]
    public void NonRecursiveCode_ProducesNoDiagnostics()
    {
        var diags = AnalyzeSources("""
            module Test.Rec
            pure Add(a: Integer, b: Integer): Integer { return a + b; }
            pure Double(x: Integer): Integer { return Add(x, x); }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void DirectSelfCall_IsRejected()
    {
        var diags = AnalyzeSources("""
            module Test.Rec
            pure Loop(n: Integer): Integer {
              return Loop(n);
            }
            """);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.RecursiveCallGraph, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Loop", diag.Message);
        Assert.Contains("terminate by construction", diag.Message);
        Assert.True(diag.Location.Line > 0);
    }

    [Fact]
    public void MutualRecursion_IsRejected_AllFunctionsInCycleReported()
    {
        var diags = AnalyzeSources("""
            module Test.Rec
            pure A(n: Integer): Integer { return B(n); }
            pure B(n: Integer): Integer { return A(n); }
            """);

        // Both A and B participate in the cycle and must be reported so the
        // user can break the recursion at either point.
        Assert.Equal(2, diags.Count);
        Assert.Contains(diags, d => d.Message.Contains("`A`"));
        Assert.Contains(diags, d => d.Message.Contains("`B`"));

        // The cycle path must enumerate both functions.
        Assert.All(diags, d => Assert.Contains("A", d.Message));
        Assert.All(diags, d => Assert.Contains("B", d.Message));
    }

    [Fact]
    public void IndirectRecursion_ThroughThreeHops_IsRejected()
    {
        var diags = AnalyzeSources("""
            module Test.Rec
            pure A(n: Integer): Integer { return B(n); }
            pure B(n: Integer): Integer { return C(n); }
            pure C(n: Integer): Integer { return A(n); }
            """);

        Assert.Equal(3, diags.Count);
        Assert.Contains(diags, d => d.Message.Contains("`A`"));
        Assert.Contains(diags, d => d.Message.Contains("`B`"));
        Assert.Contains(diags, d => d.Message.Contains("`C`"));
    }

    [Fact]
    public void RecursiveTypeDefinition_IsAllowed()
    {
        // The ban applies only to call graphs; self-referential unions stay
        // legal — the user simply cannot write a Trulic function that walks
        // them recursively.
        var diags = AnalyzeSources("""
            module Test.Rec
            union Tree {
              Leaf(Value: Integer)
              Node(Left: Tree, Right: Tree)
            }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void ContextualFunction_IsAlsoChecked()
    {
        var diags = AnalyzeSources("""
            module Test.Rec
            contextual Loop(n: Integer): Integer using [Moment] {
              return Loop(n);
            }
            """);

        Assert.Single(diags);
        Assert.Contains("Loop", diags[0].Message);
    }

    [Fact]
    public void CrossModuleRecursion_IsRejected_WhenImportedThroughCallChain()
    {
        var diags = AnalyzeSources(
            """
            module Test.A
            import Test.B
            pure CallB(n: Integer): Integer {
              return InB(n);
            }
            """,
            """
            module Test.B
            import Test.A
            pure InB(n: Integer): Integer {
              return CallB(n);
            }
            """);

        Assert.Equal(2, diags.Count);
        Assert.Contains(diags, d => d.Message.Contains("`CallB`"));
        Assert.Contains(diags, d => d.Message.Contains("`InB`"));
    }

    [Fact]
    public void CrossModuleRecursion_AttributesEachDiagnosticToItsOwningModule()
    {
        // Each function in a cross-module cycle belongs to its own module, so
        // the diagnostic must carry that module's identity — the LSP routes on
        // it to avoid broadcasting the error to every open file.
        var modules = new[]
        {
            """
            module Test.A
            import Test.B
            pure CallB(n: Integer): Integer {
              return InB(n);
            }
            """,
            """
            module Test.B
            import Test.A
            pure InB(n: Integer): Integer {
              return CallB(n);
            }
            """,
        }.Select(TrulicParser.Parse).ToList();

        var diags = RecursionAnalyzer.Analyze(modules).ToList();

        Assert.Equal(2, diags.Count);
        var callB = Assert.Single(diags, d => d.Diagnostic.Message.Contains("`CallB`"));
        Assert.Equal("Test.A", callB.ModuleName);
        var inB = Assert.Single(diags, d => d.Diagnostic.Message.Contains("`InB`"));
        Assert.Equal("Test.B", inB.ModuleName);
    }

    [Fact]
    public void DisjointFunctions_NotInACycle_AreNotReported()
    {
        // Each function calls Helper but Helper does not call back, so
        // Helper participates in no cycle. Only an actual cycle should
        // surface a diagnostic.
        var diags = AnalyzeSources("""
            module Test.Rec
            pure Helper(n: Integer): Integer { return n + 1; }
            pure First(n: Integer): Integer { return Helper(n); }
            pure Second(n: Integer): Integer { return Helper(n); }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void MultipleCyclesInOneModule_AreAllReported()
    {
        // Two independent cycles A↔B and C↔D should both surface; the
        // analyser must not report only the first cycle and stop.
        var diags = AnalyzeSources("""
            module Test.Rec
            pure A(n: Integer): Integer { return B(n); }
            pure B(n: Integer): Integer { return A(n); }
            pure C(n: Integer): Integer { return D(n); }
            pure D(n: Integer): Integer { return C(n); }
            """);

        Assert.Equal(4, diags.Count);
        Assert.Contains(diags, d => d.Message.Contains("`A`"));
        Assert.Contains(diags, d => d.Message.Contains("`B`"));
        Assert.Contains(diags, d => d.Message.Contains("`C`"));
        Assert.Contains(diags, d => d.Message.Contains("`D`"));
    }

    [Fact]
    public void UfcsCall_StillCountsAsRecursion()
    {
        // UFCS form: `n.Loop()` desugars to `Loop(n)`. The recursion
        // analyzer runs before UfcsRewriter, so it sees the pre-rewrite
        // `CallExpr(MemberAccessExpr(...))` form. The fix in this commit
        // teaches it to follow UFCS targets.
        var diags = AnalyzeSources("""
            module Test.Rec
            pure Loop(n: Integer): Integer {
              return n.Loop();
            }
            """);

        var diag = Assert.Single(diags);
        Assert.Contains("Loop", diag.Message);
    }

    [Fact]
    public void RecursionInCheckClause_IsRejected()
    {
        // Recursion hidden in a precondition `check` still breaks the
        // termination guarantee — the analyzer must walk FunctionDecl.Checks
        // in addition to the body.
        var diags = AnalyzeSources("""
            module Test.Rec
            pure IsValid(n: Integer): Boolean
              check IsValid(n) rejects ValidationError
            {
              return n > 0;
            }
            error ValidationError { Bad }
            """);

        Assert.NotEmpty(diags);
        Assert.Contains(diags, d => d.Message.Contains("`IsValid`"));
    }

    [Fact]
    public void AliasedImport_QualifiedCall_IsResolvedToUnderlyingModule()
    {
        // `import Test.B as B; pure CallB() { return B.InB(0); }` —
        // the qualifier `B` is an import alias, and must resolve to
        // module `Test.B`. The other half of the cycle is in Test.B
        // calling back into Test.A. Without alias handling the analyzer
        // would fail to register the edge from Test.A.CallB → Test.B.InB.
        var diags = AnalyzeSources(
            """
            module Test.A
            import Test.B as B
            pure CallB(n: Integer): Integer {
              return B.InB(n);
            }
            """,
            """
            module Test.B
            import Test.A
            pure InB(n: Integer): Integer {
              return CallB(n);
            }
            """);

        Assert.Equal(2, diags.Count);
        Assert.Contains(diags, d => d.Message.Contains("`CallB`"));
        Assert.Contains(diags, d => d.Message.Contains("`InB`"));
    }

    [Fact]
    public void RecursionThroughBinaryAndIfAndMatch_IsRejected()
    {
        // Covers the BinaryExpr / IfStatement / MatchExpr arms of
        // CollectCalleeRefs in one shot — recursion hidden in any
        // structural position must still surface.
        var diags = AnalyzeSources("""
            module Test.Rec
            pure Loop(n: Integer): Integer {
              return match n {
                0 => Loop(n) + 1,
                _ => if (n > 0) { Loop(n - 1) } else { 0 },
              };
            }
            """);

        Assert.Single(diags);
        Assert.Contains("Loop", diags[0].Message);
    }

    [Fact]
    public void QualifiedCall_DirectModulePath_ResolvesWithoutAlias()
    {
        // Qualifier matches an imported module path directly (no alias).
        // Exercises the `importedModules.Contains(qualifier)` branch of
        // ResolveCallee.
        var diags = AnalyzeSources(
            """
            module Test.A
            import Test.B
            pure Hop(n: Integer): Integer {
              return Test.B.Back(n);
            }
            """,
            """
            module Test.B
            import Test.A
            pure Back(n: Integer): Integer {
              return Hop(n);
            }
            """);

        Assert.Equal(2, diags.Count);
    }

    [Fact]
    public void RecursionInVerifyBlock_IsRejected()
    {
        // Recursive calls hidden inside a verify assertion still break the
        // termination guarantee — the analyzer must walk func.VerifyBlocks
        // alongside func.Body and func.Checks.
        var diags = AnalyzeSources("""
            module Test.Rec
            pure Loop(n: Integer): Integer
              verify "self-call hidden in a verify input" {
                (Loop(0)) == 0
              }
            {
              return n;
            }
            """);

        Assert.NotEmpty(diags);
        Assert.Contains(diags, d => d.Message.Contains("`Loop`"));
    }

    [Fact]
    public void UnionVariantConstructor_DoesNotCreateFalseRecursionEdge()
    {
        // Regression: `Status.Cancelled(arg)` is a union variant constructor
        // (the qualifier is the type, not a module). Pre-fix, ResolveCallee
        // would fall through to look up the bare short name `Cancelled` and
        // find any same-named function in scope — adding a spurious edge
        // that could materialise as a self-loop diagnostic. Post-fix, an
        // unresolved qualifier returns null and no edge is added.
        var diags = AnalyzeSources("""
            module Test.Rec

            union Status {
              Cancelled(Reason: String)
            }

            pure Cancelled(s: String): String { return s; }
            pure Caller(s: String): Status { return Status.Cancelled(s); }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void DefaultAliasImport_QualifiedCall_IsResolved()
    {
        // `import Test.B` implicitly aliases as `B`, so a qualified call
        // `B.InB(...)` should resolve to `Test.B.InB`. Pre-fix, only
        // explicit `as`-aliases were tracked; default aliases fell through
        // to the unqualified lookup and could mis-resolve in ambiguous
        // multi-import scenarios.
        var diags = AnalyzeSources(
            """
            module Test.A
            import Test.B
            pure CallB(n: Integer): Integer {
              return B.InB(n);
            }
            """,
            """
            module Test.B
            import Test.A
            pure InB(n: Integer): Integer {
              return CallB(n);
            }
            """);

        Assert.Equal(2, diags.Count);
        Assert.Contains(diags, d => d.Message.Contains("`CallB`"));
        Assert.Contains(diags, d => d.Message.Contains("`InB`"));
    }

    [Fact]
    public void IntrinsicCall_DoesNotCreateSpuriousEdges()
    {
        // Built-in collection ops (.map, .filter, etc.) are not user
        // functions, so they shouldn't register call edges. A function
        // that uses them with a lambda whose body is non-recursive must
        // produce zero diagnostics.
        var diags = AnalyzeSources("""
            module Test.Rec
            pure Doubled(items: List<Integer>): List<Integer> {
              return items.map(x => x * 2);
            }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void CyclePath_ReflectsActualCallOrder()
    {
        // For A→B→C→A the message must show that path (in some rotation),
        // not just an alphabetised name list. Pre-fix the cycle was
        // rendered by sorting SCC members alphabetically, which could
        // produce "A → B → C → A" even when the real call order was
        // different.
        var diags = AnalyzeSources("""
            module Test.Rec
            pure A(n: Integer): Integer { return B(n); }
            pure B(n: Integer): Integer { return C(n); }
            pure C(n: Integer): Integer { return A(n); }
            """);

        Assert.Equal(3, diags.Count);
        // The reconstructed path uses lexicographic start (A here) and
        // follows actual edges. All three diagnostics share the same
        // path string.
        var path = diags[0].Message;
        Assert.Contains("A → B → C → A", path);
        Assert.All(diags, d => Assert.Contains("A → B → C → A", d.Message));
    }

    // -------------------------------------------------------------------------
    // #432: construction re-runs a type's checks, so a check that (transitively)
    // constructs the type is a recursion vector the call graph must see.
    // -------------------------------------------------------------------------

    [Fact]
    public void CheckMediatedCycle_ViaAliasCreate_IsRejected()
    {
        // T's check calls Reenter; Reenter constructs T via T.Create, which
        // re-runs T's check → unbounded recursion the detector must catch.
        var diags = AnalyzeSources("""
            module Test.Rec
            type T: Integer
              check Reenter(value) rejects E
            pure Reenter(d: Integer): Boolean {
              let x = T.Create(d);
              return true;
            }
            """);

        Assert.NotEmpty(diags);
        Assert.Contains(diags, d => d.Message.Contains("Reenter"));
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
    }

    [Fact]
    public void CheckMediatedCycle_ViaShapeLiteral_IsRejected()
    {
        // The shape-literal construction form (`S { ... }`) re-runs S's checks
        // exactly as a factory call does, so the same cycle must be caught.
        var diags = AnalyzeSources("""
            module Test.Rec
            shape S {
              Count: Integer
              check Valid(Count) rejects E
            }
            pure Valid(n: Integer): Boolean {
              let x = S { Count: n };
              return true;
            }
            """);

        Assert.NotEmpty(diags);
    }

    [Fact]
    public void CheckMediatedCycle_ViaQualifiedShapeLiteral_AcrossModules_IsRejected()
    {
        // Main constructs Lib's constrained shape with a qualified literal
        // (`Lib.S { ... }`); S's check calls back into Main.Reenter. The dotted
        // construct target must resolve to Lib's S check node, or the
        // cross-module construction cycle is missed (#432).
        var diags = AnalyzeSources(
            """
            module Lib
            import Main
            shape S {
              Count: Integer
              check Main.Reenter(Count) rejects E
            }
            """,
            """
            module Main
            import Lib
            pure Reenter(n: Integer): Boolean {
              let x = Lib.S { Count: n };
              return true;
            }
            """);

        Assert.NotEmpty(diags);
    }

    [Fact]
    public void Construction_WithoutCheckCallback_IsNotRecursion()
    {
        // Make constructs T, but T's check does not call back into Make, so
        // there is no cycle — the construction edge must not over-report.
        var diags = AnalyzeSources("""
            module Test.Rec
            type T: Integer
              check value > 0 rejects E
            pure Make(d: Integer): Boolean {
              let x = T.Create(d);
              return true;
            }
            """);

        Assert.Empty(diags);
    }
}
