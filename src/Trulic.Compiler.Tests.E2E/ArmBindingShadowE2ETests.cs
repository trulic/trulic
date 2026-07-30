using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round-trip pins for match-arm bindings that shadow an enclosing binding
/// (#596): emit → Roslyn compile → execute. Shadowing is legal Trulic (the
/// binder's <c>ExpressionTypes.ExtendWithArmBindings</c> models arm bindings
/// as shadowing on purpose), but a C# pattern variable cannot shadow an
/// enclosing local (CS0136), so the emitter renames the shadowing pattern
/// variable (<c>__armN_&lt;name&gt;</c>) and rewrites its references.
/// <para>
/// Every test here asserts VALUES, not just compilation: a naive rename could
/// silently swap the bindings — the arm reading the outer value and the
/// fall-through reading the payload — and still compile. Each fixture
/// function is built so the payload and the outer binding differ, making a
/// swap change the answer.
/// </para>
/// <para>
/// The module under test is the codegen snapshot fixture
/// <c>match-arm-shadow.trulic</c>, so the exact source whose emitted text is
/// pinned byte-for-byte by <c>CodegenSnapshotTests</c> is also the source
/// executed here: the golden cannot drift away from behaviour that is proven.
/// </para>
/// </summary>
public class ArmBindingShadowE2ETests
{
    private static readonly string FixturePath =
        Path.Combine(AppContext.BaseDirectory, "snapshots", "match-arm-shadow.trulic");

    private static readonly Lazy<Assembly> Compiled = new(() =>
        CompileToAssembly(File.ReadAllText(FixturePath)));

    private const string ModuleName = "Test.MatchArmShadow";

    // -----------------------------------------------------------------------
    // Positional spelling — the issue's exact repro. `Circle(r)` shadows
    // `let r = factor * 2`.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(7L, 2L, 7L)]     // arm: the payload, NOT factor * 2 = 4
    [InlineData(0L, 50L, 0L)]    // payload 0 vs outer 100 — a swap flips this
    public void PositionalArm_ReadsTheArmBinding_NotTheShadowedLet(
        long radius, long factor, long expected)
    {
        Assert.Equal(expected, Invoke("Describe", Circle(radius), factor));
    }

    [Theory]
    [InlineData(2L, 4L)]     // fall-through: the OUTER let (factor * 2)
    [InlineData(50L, 100L)]
    public void FallThroughArm_ReadsTheOuterLet(long factor, long expected)
    {
        Assert.Equal(expected, Invoke("Describe", Point(), factor));
    }

    // -----------------------------------------------------------------------
    // Named-record spelling — `Rect { Width: w }` shadows parameter `w`.
    // -----------------------------------------------------------------------

    [Fact]
    public void NamedRecordArm_ReadsTheArmBinding_FallThroughReadsTheParameter()
    {
        Assert.Equal(3L, Invoke("Pick", Rect(3, 9), 100L));
        Assert.Equal(100L, Invoke("Pick", Point(), 100L));
    }

    // -----------------------------------------------------------------------
    // Guards — the shadowing arm's guard reads the ARM binding; a later
    // guarded wildcard reads the outer (shadowed) name.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(20L, 1L, "big")]     // guard sees payload 20, not outer 1
    [InlineData(2L, 30L, "small")]   // guard sees payload 2, not outer 30
    public void GuardOnShadowingArm_ReadsTheArmBinding(long radius, long outer, string expected)
    {
        Assert.Equal(expected, Invoke("Classify", Circle(radius), outer));
    }

    [Theory]
    [InlineData(1L, "pos")]    // wildcard guard reads the OUTER binding
    [InlineData(0L, "other")]
    public void GuardAfterShadowingArm_ReadsTheOuterBinding(long outer, string expected)
    {
        Assert.Equal(expected, Invoke("Classify", Point(), outer));
    }

    // -----------------------------------------------------------------------
    // Nested matches — the inner arm shadows the OUTER ARM's binding.
    // -----------------------------------------------------------------------

    [Fact]
    public void InnerArm_ReadsItsOwnBinding_InnerFallThroughReadsTheOuterArms()
    {
        Assert.Equal(9L, Invoke("Nested", Circle(5), Circle(9)));   // inner payload
        Assert.Equal(5L, Invoke("Nested", Circle(5), Point()));     // outer arm's payload
        Assert.Equal(0L, Invoke("Nested", Point(), Point()));
    }

    // -----------------------------------------------------------------------
    // Statement-shaped match — case-label pattern variables, two shadowing
    // arms in one match.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(9L, 1L, 90L)]    // guarded arm: payload * 10
    [InlineData(2L, 7L, 2L)]     // unguarded arm: payload, NOT outer 7
    public void StatementShapedArms_ReadTheirOwnBinding(long radius, long outer, long expected)
    {
        Assert.Equal(expected, Invoke("Bucket", Circle(radius), outer));
    }

    [Fact]
    public void StatementShapedFallThrough_ReadsTheOuterBinding()
    {
        Assert.Equal(5L, Invoke("Bucket", Point(), 5L));
    }

    // -----------------------------------------------------------------------
    // Declaration-space collisions that are NOT in-scope shadowing: a let
    // AFTER the match, and a let INSIDE the arm body re-binding the name.
    // Both are CS0136 in C# even though nothing is shadowed at the match.
    // -----------------------------------------------------------------------

    [Fact]
    public void ArmBinding_CollidingWithALaterLet_StillReadsThePayload()
    {
        Assert.Equal(13L, Invoke("Later", Circle(3)));   // 3 + 10
        Assert.Equal(10L, Invoke("Later", Point()));     // 0 + 10
    }

    [Fact]
    public void ArmBinding_ReboundByALetInTheArmBody_ReadsInDeclarationOrder()
    {
        // doubled = payload * 2; r (the let) = doubled + 1 — the reference
        // BEFORE the let reads the payload, the one AFTER reads the let.
        Assert.Equal(9L, Invoke("Rebound", Circle(4)));
        Assert.Equal(0L, Invoke("Rebound", Point()));
    }

    // -----------------------------------------------------------------------
    // Table rows — same pattern grammar, same rename.
    // -----------------------------------------------------------------------

    [Fact]
    public void TableRowBinding_ReadsTheRowBinding_FallThroughReadsTheOuter()
    {
        Assert.Equal(18L, Invoke("Score", Circle(9), 1L));   // row binding * 2
        Assert.Equal(4L, Invoke("Score", Point(), 4L));      // outer parameter
    }

    // -----------------------------------------------------------------------
    // Generated locals (#625 review round 2): a shape check binder named
    // `errors` collides with the `var errors` of Validate() AND ParseAt; a
    // function check binder collides with a `let` in the body's block.
    // -----------------------------------------------------------------------

    [Fact]
    public void ShapeCheckBinding_NamedErrors_ReadsThePayloadInValidate()
    {
        // `Circle(errors) => errors >= 0` — a negative radius must FAIL the
        // check (the binder reads the payload, not the generated list).
        var boxType = Compiled.Value.GetType($"{ModuleName}.Box")!;
        object Validate(long radius)
        {
            var box = Activator.CreateInstance(boxType, Circle(radius))!;
            return boxType.GetMethod("Validate")!.Invoke(box, null)!;
        }
        Assert.Empty((System.Collections.IEnumerable)Validate(2L));
        var failed = ((System.Collections.IEnumerable)Validate(-1L)).Cast<string>().ToList();
        Assert.Single(failed);
    }

    [Fact]
    public void FunctionCheckBinding_CollidingWithABodyLet_ReadsThePayload()
    {
        // check `Circle(r) => r > 0` with body `let r = 5`: the check binder
        // reads the PAYLOAD (Circle(-1) trips it), the body let keeps `r`.
        Assert.Equal(8L, Invoke("Gate", Circle(3)));    // q(3) + let r(5)
        Assert.Equal(5L, Invoke("Gate", Point()));      // let r
        var ex = Assert.Throws<System.Reflection.TargetInvocationException>(
            () => Invoke("Gate", Circle(-1)));
        Assert.NotNull(ex.InnerException);
    }

    // -----------------------------------------------------------------------
    // Refuted claim, pinned (#625 review round 2): a C# lambda parameter MAY
    // shadow the arm's pattern variable — a guard lambda re-binding the arm
    // binder needs no rename, and the lambda's parameter binds the ELEMENTS.
    // -----------------------------------------------------------------------

    [Fact]
    public void GuardLambda_RebindingTheArmBinder_IsLegalAndBindsTheElements()
    {
        // Radius 5 with elements [0, 7]: if the lambda's `r` were misbound to
        // the radius, `5 > 5` would be false — the true result proves the
        // lambda parameter binds the list elements.
        Assert.Equal(true, Invoke("AnyBig", Circle(5), Longs(0, 7)));
        Assert.Equal(false, Invoke("AnyBig", Circle(5), Longs(0)));
        Assert.Equal(false, Invoke("AnyBig", Point(), Longs(7)));
    }

    private static Trulic.Runtime.TrulicList<long> Longs(params long[] values) =>
        Trulic.Runtime.TrulicList.Of(values);

    // -----------------------------------------------------------------------
    // Refined alias (#625 review round 3): the check is emitted into
    // Create/Validate AND the boundary parser's ParseAt, which declares
    // `errors` — a binder of that name must dodge all three.
    // -----------------------------------------------------------------------

    [Fact]
    public void AliasCheckBinding_NamedErrors_GatesConstructionOnThePayload()
    {
        // `check match value { Circle(errors) => errors >= 0 }` — the binder
        // reads the radius, so a negative circle must be refused by Create.
        var ratingType = Compiled.Value.GetType($"{ModuleName}.Rating")!;
        var validate = ratingType.GetMethod("Validate", BindingFlags.Public | BindingFlags.Static)!;
        Assert.True((bool)validate.Invoke(null, [Circle(2)])!);
        Assert.False((bool)validate.Invoke(null, [Circle(-1)])!);
        Assert.True((bool)validate.Invoke(null, [Point()])!);
    }

    // -----------------------------------------------------------------------
    // Repeated binders in one pattern (#625 review round 3): legal Trulic,
    // duplicate declaration in C# — each occurrence gets its own name and the
    // LAST is authoritative, matching ExtendWithArmBindings.
    // -----------------------------------------------------------------------

    [Fact]
    public void RepeatedBinder_InOnePattern_ResolvesToTheLastOccurrence()
    {
        // Left=1, Right=2 — a first-wins lowering would answer 1.
        Assert.Equal(2L, Invoke("Rightmost", Both(1, 2)));
        Assert.Equal(9L, Invoke("Rightmost", Both(4, 9)));
        Assert.Equal(0L, Invoke("Rightmost", Neither()));
    }

    // -----------------------------------------------------------------------
    // One declaration space (#625 review round 4): a table row's columns lower
    // to ONE tuple pattern, so a name repeated across columns is a repeat in a
    // single space; a nested binder position joins that space too.
    // -----------------------------------------------------------------------

    [Fact]
    public void RepeatedBinder_AcrossTableRowColumns_ResolvesToTheLastColumn()
    {
        // `(Both { Left: r, … }, Both { Left: r, … }) => r` — the SECOND
        // column's binder is authoritative, so the answer is b's Left (3),
        // not a's (1). A per-column reset would emit two `var r` (CS0128);
        // a first-wins lowering would answer 1.
        Assert.Equal(3L, Invoke("Rightward", Both(1, 2), Both(3, 4)));
        Assert.Equal(0L, Invoke("Rightward", Neither(), Neither()));
    }

    [Fact]
    public void NestedBinder_ShadowingAParameter_ReadsTheNestedPayload()
    {
        // `Holds(One(r)) => r` with an enclosing parameter `r`: the nested
        // binder must be renamed (CS0136 otherwise) and must read the CELL's
        // payload (5), while the fall-through reads the parameter (9).
        Assert.Equal(5L, Invoke("Unwrap", Holds(5), 9L));
        Assert.Equal(9L, Invoke("Unwrap", Nothing(), 9L));
    }

    // -----------------------------------------------------------------------
    // Capability parameters emit camelCased (`Moment` → `moment`, ADR-0011):
    // an arm binding named `moment` collides with the EMITTED spelling.
    // -----------------------------------------------------------------------

    [Fact]
    public void ArmBinding_NamedLikeTheEmittedCapabilityParameter_IsRenamed()
    {
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        Assert.Equal(7L, Invoke("Stamp", Circle(7), 1L, now));    // arm: the payload
        Assert.Equal(4L, Invoke("Stamp", Point(), 4L, now));      // fall-through: the parameter
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static object Circle(long radius) =>
        ShapeType().GetMethod("Circle", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [radius])!;

    private static object Rect(long width, long height) =>
        ShapeType().GetMethod("Rect", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [width, height])!;

    private static object Point() =>
        ShapeType().GetField("Point", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

    private static object Both(long left, long right) =>
        PairingType().GetMethod("Both", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [left, right])!;

    private static object Neither() =>
        PairingType().GetField("Neither", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

    private static Type PairingType() =>
        Compiled.Value.GetType($"{ModuleName}.Pairing")
        ?? throw new InvalidOperationException($"Type '{ModuleName}.Pairing' not found");

    private static object Holds(long value)
    {
        var cell = UnionType("Cell").GetMethod("One", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [value])!;
        return UnionType("Wrapper").GetMethod("Holds", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [cell])!;
    }

    private static object Nothing() =>
        UnionType("Wrapper").GetField("Nothing", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

    private static Type UnionType(string name) =>
        Compiled.Value.GetType($"{ModuleName}.{name}")
        ?? throw new InvalidOperationException($"Type '{ModuleName}.{name}' not found");

    private static Type ShapeType() =>
        Compiled.Value.GetType($"{ModuleName}.Shape")
        ?? throw new InvalidOperationException($"Type '{ModuleName}.Shape' not found");

    private static object Invoke(string function, params object[] args)
    {
        var typeName = $"{ModuleName}.MatchArmShadowFunctions";
        var type = Compiled.Value.GetType(typeName)
            ?? throw new InvalidOperationException($"Type '{typeName}' not found");
        var method = type.GetMethod(function, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Method '{function}' not found");
        return method.Invoke(null, args)!;
    }

    private static Assembly CompileToAssembly(string trulicSource)
    {
        ModuleDecl module = TrulicParser.Parse(trulicSource);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Unexpected analysis errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "ArmBindingShadow_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "Arm-binding shadowing emitted C# that does not compile");
        pe.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(pe.ToArray());
    }
}
