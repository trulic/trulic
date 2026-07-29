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
/// Round-trip pins for union payload destructuring (#586): emit → Roslyn
/// compile → execute, asserting the destructured payload is the value the
/// pattern bound — not merely that the emitted C# compiles.
/// <para>
/// The generated <c>Union.Variants.X</c> records are plain sealed records with
/// no <c>Deconstruct</c>, so a positional Trulic pattern (<c>Circle(r)</c>) must
/// lower to a C# property pattern over the variant's declared payload fields.
/// Emitting a C# positional pattern instead produced source Roslyn rejects.
/// </para>
/// <para>
/// The module under test is the codegen snapshot fixture
/// <c>match-destructure.trulic</c>, so the exact source whose emitted text is
/// pinned byte-for-byte by <c>CodegenSnapshotTests</c> is also the source
/// executed here: the golden cannot drift away from behaviour that is proven.
/// </para>
/// </summary>
public class UnionPayloadDestructuringE2ETests
{
    private static readonly string FixturePath =
        Path.Combine(AppContext.BaseDirectory, "snapshots", "match-destructure.trulic");

    private static readonly Lazy<Assembly> Compiled = new(() =>
        CompileToAssembly(File.ReadAllText(FixturePath)));

    private const string ModuleName = "Test.MatchDestructure";

    // -----------------------------------------------------------------------
    // Unguarded positional destructuring — the bound payload drives the result.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(2L, 12L)]
    [InlineData(5L, 75L)]
    public void PositionalArm_BindsPayload_IntoArmBody(long radius, long expected)
    {
        // `Circle(r) => r * r * 3` — the arm body reads the bound radius, so a
        // wrong (or unbound) payload changes the answer rather than merely
        // failing to compile.
        var area = Invoke("Area", Circle(radius));
        Assert.Equal(expected, area);
    }

    [Fact]
    public void NamedArm_And_UnitVariantArm_StillBindAndMatch()
    {
        // The named-record form (two-field variant, ADR-0013) and the bare unit
        // variant share the arm list with the positional arms; all three lower
        // to property / type patterns over the same `Variants` records.
        Assert.Equal(12L, Invoke("Area", Rect(3, 4)));
        Assert.Equal(0L, Invoke("Area", Point()));
    }

    // -----------------------------------------------------------------------
    // Guarded positional destructuring — §4.7.6's documented form.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(20L, "big circle")]
    [InlineData(11L, "big circle")]
    [InlineData(10L, "circle")]   // guard false → falls through to `Circle(_)`
    [InlineData(2L, "circle")]
    public void GuardedPositionalArm_GuardReadsBoundPayload(long radius, string expected)
    {
        // `Circle(r) when r > 10` — the guard is a predicate over the payload the
        // pattern bound. A guard that could not see `r` would not compile; one
        // reading the wrong field would misclassify the boundary cases pinned here.
        Assert.Equal(expected, Invoke("Label", Circle(radius)));
    }

    [Fact]
    public void ZeroArityPositionalArm_MatchesUnitVariant()
    {
        // `Point()` — positional destructuring of a variant with no payload.
        Assert.Equal("point", Invoke("Label", Point()));
    }

    [Theory]
    [InlineData(3L, 3L, "square")]
    [InlineData(3L, 4L, "rect")]   // guard false → falls through
    [InlineData(4L, 3L, "rect")]
    public void GuardedNamedRecordArm_GuardReadsBothBoundFields(
        long width, long height, string expected)
    {
        // `Rect { Width: w, Height: h } when w == h` — a two-field variant CANNOT
        // be destructured positionally (TRULIC2067), so the named form is the only
        // way to guard on its payload. Both bindings must reach the guard.
        Assert.Equal(expected, Invoke("Label", Rect(width, height)));
    }

    // -----------------------------------------------------------------------
    // Statement-shaped match — a switch STATEMENT, not a switch expression.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(0L, "flat")]    // literal sub-pattern in payload position
    [InlineData(9L, "big")]     // guarded positional arm
    [InlineData(4L, "big")]
    [InlineData(3L, "small")]   // guard false → next arm on the same variant
    [InlineData(1L, "small")]
    public void StatementShapedMatch_PositionalArmsBindAndGuard(long radius, string expected)
    {
        Assert.Equal(expected, Invoke("Describe", Circle(radius)));
    }

    [Theory]
    [InlineData(2L, 7L, "tall")]
    [InlineData(7L, 2L, "wide")]   // guard false → next arm on the same variant
    [InlineData(5L, 5L, "wide")]
    public void StatementShapedMatch_GuardedNamedRecordArm(
        long width, long height, string expected)
    {
        Assert.Equal(expected, Invoke("Describe", Rect(width, height)));
    }

    [Fact]
    public void StatementShapedMatch_CoversRemainingVariants()
    {
        Assert.Equal("dot", Invoke("Describe", Point()));
    }

    // -----------------------------------------------------------------------
    // `table` rows use the same pattern grammar as match arms.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(9L, true, 18L)]    // row 1: `(Circle(r), true) => r * 2`
    [InlineData(9L, false, 9L)]    // row 2: `(Circle(r), false) => r`
    [InlineData(0L, true, 0L)]
    [InlineData(7L, false, 7L)]
    public void TableRow_PositionalPattern_BindsPayloadIntoTheRowResult(
        long radius, bool urgent, long expected)
    {
        // The row RESULT reads the payload the row pattern bound. A discarding
        // row (`Circle(_) => 2`) would exercise the emitted pattern but not the
        // binding — which is exactly what hid the row-scope defect, so these
        // rows bind and the expectations differ per radius.
        Assert.Equal(expected, Invoke("Score", Circle(radius), urgent));
    }

    [Theory]
    [InlineData(3L, 4L, 12L)]
    [InlineData(5L, 6L, 30L)]
    public void TableRow_NamedRecordPattern_BindsBothFields(
        long width, long height, long expected)
    {
        // `(Rect { Width: w, Height: h }, _) => w * h` — both bindings must
        // reach the result, and the product distinguishes a field swap only if
        // the operands differ, which is why no square is used here.
        Assert.Equal(expected, Invoke("Score", Rect(width, height), true));
    }

    [Fact]
    public void TableRow_FallsThroughToCatchAll_ForOtherVariants()
    {
        Assert.Equal(0L, Invoke("Score", Point(), true));
        Assert.Equal(0L, Invoke("Score", Point(), false));
    }

    // -----------------------------------------------------------------------
    // A variant name shared by two unions resolves through the match SUBJECT.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(9L, "wide blob")]
    [InlineData(4L, "wide blob")]
    [InlineData(3L, "blob")]   // guard false → falls through
    [InlineData(1L, "blob")]
    public void SameNamedVariant_ResolvesThroughTheSubjectsUnion(long radius, string expected)
    {
        // `Blob.Circle` and `Shape.Circle` share a name AND a payload shape.
        // Resolving the positional pattern through a bare-name registry picked
        // whichever union was declared first, emitting `Shape.Variants.Circle`
        // for a `Blob` subject — CS8121. Executing proves the arm both compiles
        // and selects, and the guard proves the payload is the Blob's radius.
        Assert.Equal(expected, Invoke("BlobKind", Blob("Circle", radius)));
    }

    [Fact]
    public void SameNamedVariant_ZeroArityArm_ResolvesThroughTheSubjectsUnion()
    {
        Assert.Equal("blank", Invoke("BlobKind", BlobBlank()));
    }

    [Fact]
    public void ShapeAndBlob_AreDistinctTypes_SoTheArmsCannotBeInterchangeable()
    {
        // Guards the test above against being satisfied by an accidental
        // single-type model: if the emitter collapsed both unions onto one
        // backing record the assertion above would pass vacuously.
        Assert.NotEqual(ShapeType(), BlobType());
        Assert.Equal("circle", Invoke("Label", Circle(2)));
        Assert.Equal("blob", Invoke("BlobKind", Blob("Circle", 2)));
    }

    // -----------------------------------------------------------------------
    // Error path: a pattern the lowering cannot serve must be refused by
    // Trulic, not leaked as a Roslyn error over generated C# nobody wrote.
    // -----------------------------------------------------------------------

    [Theory]
    // Too many bindings for the declared payload.
    [InlineData("Circle(a, b)", "Shape.Circle", 8, 9)]
    // Payload bindings on a unit variant.
    [InlineData("Point(x)", "Shape.Point", 8, 9)]
    public void WrongArityDestructure_IsRefusedByTheAnalysisPipeline(
        string pattern, string variant, int line, int column)
    {
        // Asserted through the whole SemanticAnalyzer (not the analyzer in
        // isolation) so the wiring is pinned too: without it the pipeline stayed
        // silent and codegen produced source Roslyn rejected.
        var module = TrulicParser.Parse($$"""
            module Test.BadDestructure
            union Shape {
                Circle(Radius: Integer)
                Point
            }
            pure Area(s: Shape): Integer {
                return match s {
                    {{pattern}} => 1
                    _ => 0
                };
            }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.PositionalVariantArity)
            .ToList();

        var d = Assert.Single(errors);
        Assert.Contains(variant, d.Message, StringComparison.Ordinal);
        Assert.Equal(line, d.Location.Line);
        Assert.Equal(column, d.Location.Column);
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static object Circle(long radius) => Variant("Circle", radius);

    private static object Rect(long width, long height) => Variant("Rect", width, height);

    private static object Point() =>
        ShapeType().GetField("Point", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

    private static Type ShapeType() => UnionType("Shape");

    private static Type BlobType() => UnionType("Blob");

    private static Type UnionType(string name) =>
        Compiled.Value.GetType($"{ModuleName}.{name}")
        ?? throw new InvalidOperationException($"Type '{ModuleName}.{name}' not found");

    private static object Blob(string variant, long radius) =>
        BlobType().GetMethod(variant, BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [radius])!;

    private static object BlobBlank() =>
        BlobType().GetField("Blank", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

    private static object Variant(string name, params object[] args) =>
        ShapeType().GetMethod(name, BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, args)!;

    private static object Invoke(string function, params object[] args)
    {
        var typeName = $"{ModuleName}.MatchDestructureFunctions";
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
            "UnionPayloadDestructuring_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "Union payload destructuring emitted C# that does not compile");
        pe.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(pe.ToArray());
    }
}
