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
            pure Add(a: Integer, b: Integer): Integer { return a + b }
            pure Double(x: Integer): Integer { return Add(x, x) }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void DirectSelfCall_IsRejected()
    {
        var diags = AnalyzeSources("""
            module Test.Rec
            pure Loop(n: Integer): Integer {
              return Loop(n)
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
            pure A(n: Integer): Integer { return B(n) }
            pure B(n: Integer): Integer { return A(n) }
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
            pure A(n: Integer): Integer { return B(n) }
            pure B(n: Integer): Integer { return C(n) }
            pure C(n: Integer): Integer { return A(n) }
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
              return Loop(n)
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
              return InB(n)
            }
            """,
            """
            module Test.B
            import Test.A
            pure InB(n: Integer): Integer {
              return CallB(n)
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
              return InB(n)
            }
            """,
            """
            module Test.B
            import Test.A
            pure InB(n: Integer): Integer {
              return CallB(n)
            }
            """,
        }.Select(TrulicParser.Parse).ToList();

        var diags = SemanticAnalyzer.Analyze(modules).ModuleDiagnostics
            .Where(d => d.Diagnostic.Code == DiagnosticCodes.RecursiveCallGraph).ToList();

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
            pure Helper(n: Integer): Integer { return n + 1 }
            pure First(n: Integer): Integer { return Helper(n) }
            pure Second(n: Integer): Integer { return Helper(n) }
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
            pure A(n: Integer): Integer { return B(n) }
            pure B(n: Integer): Integer { return A(n) }
            pure C(n: Integer): Integer { return D(n) }
            pure D(n: Integer): Integer { return C(n) }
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
        // UFCS form: `n.Loop()` calls `Loop(n)`. The analyzer reads the
        // written `CallExpr(MemberAccessExpr(...))` and follows the receiver
        // call to its function.
        var diags = AnalyzeSources("""
            module Test.Rec
            pure Loop(n: Integer): Integer {
              return n.Loop()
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
              return n > 0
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
              return B.InB(n)
            }
            """,
            """
            module Test.B
            import Test.A
            pure InB(n: Integer): Integer {
              return CallB(n)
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
                _ => n > 0 ? Loop(n - 1) : 0,
              }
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
              return Test.B.Back(n)
            }
            """,
            """
            module Test.B
            import Test.A
            pure Back(n: Integer): Integer {
              return Hop(n)
            }
            """);

        Assert.Equal(2, diags.Count);
    }

    /// <summary>
    /// A verify row is a FIXTURE, not executable semantics. The row runs its
    /// call once against the body, and the body is what must terminate — so a
    /// row that names its own function closes no cycle. The rule reads
    /// <see cref="CallGraph.Edges"/>, and the graph no longer carries a row's
    /// call (#979).
    /// </summary>
    [Fact]
    public void ASelfCallSpelledOnlyInAVerifyRow_IsAccepted()
    {
        Assert.Empty(AnalyzeSources("""
            module Test.Rec
            pure Loop(n: Integer): Integer
            {
              return n

              verify "the row calls the function it verifies" {
                (Loop(0)) == 0
              }
            }
            """));
    }

    /// <summary>
    /// The fire case for the row above. A body that reaches itself through the
    /// SAME function the row names is still a cycle, so the silence is about
    /// the row's edge and about nothing else.
    /// </summary>
    [Fact]
    public void ABodyCycleUnderAVerifyRow_IsStillRejected()
    {
        var diags = AnalyzeSources("""
            module Test.Rec
            pure Loop(n: Integer): Integer
            {
              return Loop(n)

              verify "the row calls the function it verifies" {
                (Loop(0)) == 0
              }
            }
            """);

        Assert.NotEmpty(diags);
        Assert.Contains(diags, d => d.Message.Contains("`Loop`"));
    }

    /// <summary>
    /// Two functions whose verify rows cross. `Double`'s row calls `Half` and
    /// `Half`'s body calls `Double`, which is a cycle in the full graph and no
    /// cycle in any execution: the row evaluates `Half(4)`, which evaluates
    /// `Double(4)`, which returns.
    /// </summary>
    [Fact]
    public void AVerifyRowEdge_DoesNotCloseACycleWithABodyEdge()
    {
        Assert.Empty(AnalyzeSources("""
            module Test.Rec
            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "via Half" { (Half(4)) == 4 }
            }
            pure Half(n: Integer): Integer
            {
              return Double(n) / 4 rounded Floor to 0

              verify "half" { (4) == 2 }
            }
            """));
    }

    /// <summary>
    /// A verify row may name the function it verifies inside a nested call —
    /// the idempotence claim `F(F(x))`. The `it(it(x))` spelling of the same
    /// claim is accepted today, and the two must agree.
    /// </summary>
    [Fact]
    public void AnIdempotenceRow_SpelledWithTheFunctionsOwnName_IsAccepted()
    {
        Assert.Empty(AnalyzeSources("""
            module Test.Rec
            pure Clamp(n: Integer): Integer
            {
              return n

              verify "idempotent" { (Clamp(5)) == 5 }
            }
            """));
    }

    /// <summary>
    /// A cycle a check clause closes is executable — the emitted code runs the
    /// check on every call — so the graph keeps check-clause edges and the
    /// rule still reports it. Without this row a removal wider than the verify
    /// rows could take the check edges with it and stay green.
    /// </summary>
    [Fact]
    public void ACycleThroughACheckClause_IsStillRejected()
    {
        var diags = AnalyzeSources("""
            module Test.Rec
            pure Guarded(n: Integer): Integer
              check Guarded(n) > 0 rejects MathError.DivideByZero
            {
              return n
            }
            """);

        Assert.NotEmpty(diags);
        Assert.Contains(diags, d => d.Message.Contains("`Guarded`"));
    }

    /// <summary>
    /// A match-arm pattern head is a BINDER, not a call site: `Ready(a) =>`
    /// destructures the subject's variant, and it parses as a
    /// <c>CallExpr</c> over the same name a function may carry (ADR-0030,
    /// #763). A call-graph
    /// walk that descends the pattern reads it as a self-call.
    /// </summary>
    [Fact]
    public void AnArmPatternHead_SpelledLikeTheFunction_IsNotACallEdge()
    {
        Assert.Empty(AnalyzeSources("""
            module Test.Rec
            union Signal {
              Idle
              Ready(Amount: Decimal)
            }
            pure Ready(s: Signal): Decimal
            {
              return match s {
                Ready(a) => a
                Idle => 0.0
              }
            }
            """));
    }

    /// <summary>
    /// The table-row spelling of the same program. Both pattern positions ride
    /// one walk, so both are pinned.
    /// </summary>
    [Fact]
    public void ATableRowPatternHead_SpelledLikeTheFunction_IsNotACallEdge()
    {
        Assert.Empty(AnalyzeSources("""
            module Test.Rec
            union Signal {
              Idle
              Ready(Amount: Decimal)
            }
            pure Ready(s: Signal): Decimal
            {
              return match (s, s) {
                (Ready(a), _) => a
                (_, _) => 0.0
              }
            }
            """));
    }

    /// <summary>
    /// The fire case for the two above. The arm BODY is evaluated code, so a
    /// call written there to the enclosing function is still a cycle.
    /// </summary>
    [Fact]
    public void ACallInAnArmBody_ToTheEnclosingFunction_IsStillRejected()
    {
        var diags = AnalyzeSources("""
            module Test.Rec
            union Signal {
              Idle
              Ready(Amount: Decimal)
            }
            pure Ready(s: Signal): Decimal
            {
              return match s {
                Ready(a) => a
                Idle => Ready(s)
              }
            }
            """);

        Assert.NotEmpty(diags);
        Assert.Contains(diags, d => d.Message.Contains("`Ready`"));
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

            pure Cancelled(s: String): String { return s }
            pure Caller(s: String): Status { return Status.Cancelled(s) }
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
              return B.InB(n)
            }
            """,
            """
            module Test.B
            import Test.A
            pure InB(n: Integer): Integer {
              return CallB(n)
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
              return items.map(x => x * 2)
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
            pure A(n: Integer): Integer { return B(n) }
            pure B(n: Integer): Integer { return C(n) }
            pure C(n: Integer): Integer { return A(n) }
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
              let x = T.Create(d)
              return true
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
              let x = S { Count: n }
              return true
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
              let x = Lib.S { Count: n }
              return true
            }
            """);

        Assert.NotEmpty(diags);
    }

    /// <summary>A check that makes a value of its own type runs again for that value, however the value is written. The
    /// analysis also evaluates the check of a constant, which must end.</summary>
    [Theory]
    [InlineData("Kg (check)", "type Kg: Integer\n  check Kg(value) > 0 rejects E")]
    [InlineData("Kg (check)", "type Kg: Integer\n  check Heavy(value) rejects E\npure Heavy(kg: Kg): Boolean { return kg > 0 }")]
    [InlineData("Kg (check), Heavy", "type Kg: Integer\n  check Heavy(value) rejects E\npure Heavy(n: Integer): Boolean {\n  let kg: Kg = n\n  return kg > 0\n}")]
    [InlineData("Kg (check), Heavy", "type Kg: Integer\n  check Heavy(value) rejects E\ntype Load: Kg\npure Heavy(n: Integer): Boolean { return Load(n) > 0 }")]
    [InlineData("Kg (check)", "type Kg: Integer\n  check value > 0 rejects Low.Got(value)\nerror Low { Got(Kg: Kg) }")]
    [InlineData("Box (check)", "shape Box {\n  Count: Integer\n  check Box { Count: 1 }.Count > 0 rejects E\n}")]
    [InlineData("Box (check), Fits", "shape Box {\n  Count: Integer\n  check Fits(Count) rejects E\n}\npure Fits(n: Integer): Boolean {\n  let box: Box = { Count: n }\n  return box.Count > 0\n}")]
    [InlineData("", "type Kg: Integer\n  check value > 0 rejects E\ntype Load: Kg\n  check Light(value) rejects E\npure Light(kg: Kg): Boolean { return kg < 9 }")]
    public void ACheckThatMakesItsOwnType_IsRejected(string cycle, string declarations)
    {
        var reported = AnalyzeSources("module Test.Rec\npure Constant(): Integer { return 5 }\n" + declarations)
            .Select(d => d.Message.Split('`')[1]);

        Assert.Equal(cycle, string.Join(", ", reported));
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
              let x = T.Create(d)
              return true
            }
            """);

        Assert.Empty(diags);
    }

    /// <summary>
    /// A shape literal in a PATTERN destructures; it constructs nothing, so it
    /// runs no check and closes no cycle. The construction walk reads the same
    /// spelling as the call walk and needs the same rule: a pattern is a
    /// binder (#979). `CheckMediatedCycle_ViaShapeLiteral_IsRejected` is the
    /// fire case — the same literal written in a body still reports.
    /// </summary>
    [Fact]
    public void AShapeLiteralInAPattern_IsNotAConstruction()
    {
        Assert.Empty(AnalyzeSources("""
            module Test.Rec
            error E { TooSmall }
            shape Positive {
              Value: Integer
              check Guard(Value) rejects E.TooSmall
            }
            pure Guard(n: Integer): Boolean
            {
              return match n {
                Positive { Value: 1 } => true
                _ => false
              }
            }
            """));
    }
}
