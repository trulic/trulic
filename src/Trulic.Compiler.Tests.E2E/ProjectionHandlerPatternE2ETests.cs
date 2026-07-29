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
/// Round-trip pins for bare variant patterns inside a projection <c>when</c>
/// handler (#595): emit → Roslyn compile → execute, asserting the arm the
/// pattern selected — not merely that the emitted C# compiles.
/// <para>
/// A bare pattern is qualified to <c>Union.Variants.Name</c> from the match
/// subject's resolved type. In handler scope neither subject spelling resolved:
/// the event-payload binding is typed by its event VARIANT name (whose payload
/// fields are not shape fields), and the implicit <c>state</c> accumulator was
/// not in scope at all. Both left the pattern bare, so the emitted C# named
/// something that does not exist (CS0103).
/// </para>
/// <para>
/// The module under test is the codegen snapshot fixture
/// <c>projection-match.trulic</c>, so the exact source whose emitted text is
/// pinned byte-for-byte by <c>CodegenSnapshotTests</c> is also the source
/// executed here.
/// </para>
/// </summary>
public class ProjectionHandlerPatternE2ETests
{
    private static readonly string FixturePath =
        Path.Combine(AppContext.BaseDirectory, "snapshots", "projection-match.trulic");

    private static readonly Lazy<Assembly> Compiled = new(() =>
        CompileToAssembly(File.ReadAllText(FixturePath)));

    private const string ModuleName = "Test.ProjectionMatch";

    // -----------------------------------------------------------------------
    // Match EXPRESSION over the event payload binding (`match evt.G`).
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(true, 1L, 0L)]
    [InlineData(false, 0L, 1L)]
    public void ExpressionMatch_OverEventPayload_SelectsTheArmPerVariant(
        bool pass, long expectedPassed, long expectedFailed)
    {
        var next = Apply(State(0, 0, "Open"), Event("Scored", Grade(pass)));
        Assert.Equal(expectedPassed, Passed(next));
        Assert.Equal(expectedFailed, Failed(next));
    }

    // -----------------------------------------------------------------------
    // Guarded arm, plus a NESTED match whose subject is the `state` accumulator.
    // -----------------------------------------------------------------------

    [Fact]
    public void GuardedArm_OverEventPayload_FiresWhenTheGuardHolds()
    {
        // `Pass when evt.Weight > 10` adds the weight; the unguarded `Pass` arm
        // below it adds one. The two totals differ, so an arm mix-up is visible.
        var next = Apply(State(0, 0, "Open"), Event("Weighted", Grade(true), 20L));
        Assert.Equal(20L, Passed(next));
        Assert.Equal(0L, Failed(next));
    }

    [Theory]
    [InlineData("Open", 1L)]     // nested `Open` arm adds one
    [InlineData("Closed", 0L)]   // nested `Closed` arm returns the state as-is
    public void NestedMatch_OverStateAccumulator_SelectsTheArmPerStatePhase(
        string phase, long expectedPassed)
    {
        // Guard false (weight 5 <= 10) so control reaches the nested match on
        // `state.Stage`. `Phase.Closed` shares its name with `ReviewEvent.Closed`,
        // so an arm resolved by bare name would reach the wrong union entirely.
        var next = Apply(State(0, 0, phase), Event("Weighted", Grade(true), 5L));
        Assert.Equal(expectedPassed, Passed(next));
        Assert.Equal(0L, Failed(next));
    }

    [Fact]
    public void UnguardedArm_ForTheOtherVariant_IsUnaffectedByTheGuard()
    {
        var next = Apply(State(0, 0, "Open"), Event("Weighted", Grade(false), 20L));
        Assert.Equal(0L, Passed(next));
        Assert.Equal(1L, Failed(next));
    }

    // -----------------------------------------------------------------------
    // Decision `table` rows — the same pattern grammar, reached through a `let`
    // whose type is inferred from the event payload / state member access.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(true, "Open", 2L, 0L)]
    [InlineData(false, "Open", 0L, 2L)]
    [InlineData(true, "Closed", 0L, 0L)]    // falls through to the `(_, _)` row
    [InlineData(false, "Closed", 0L, 0L)]
    public void TableRow_BareVariantPatterns_SelectTheRow(
        bool pass, string phase, long expectedPassed, long expectedFailed)
    {
        var next = Apply(State(0, 0, phase), Event("Tabled", Grade(pass)));
        Assert.Equal(expectedPassed, Passed(next));
        Assert.Equal(expectedFailed, Failed(next));
    }

    // -----------------------------------------------------------------------
    // A `let`-bound match subject.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(true, 5L, 0L)]
    [InlineData(false, 0L, 5L)]
    public void LetBoundSubject_InheritsTheEventPayloadType(
        bool pass, long expectedPassed, long expectedFailed)
    {
        var next = Apply(State(0, 0, "Open"), Event("Bound", Grade(pass)));
        Assert.Equal(expectedPassed, Passed(next));
        Assert.Equal(expectedFailed, Failed(next));
    }

    // -----------------------------------------------------------------------
    // Statement-shaped match (block bodies) over the `state` accumulator.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Open", "Closed")]
    [InlineData("Closed", "Closed")]
    public void StatementMatch_OverStateAccumulator_SelectsTheArmPerStatePhase(
        string phase, string expectedPhase)
    {
        var next = Apply(State(0, 0, phase), UnitEvent("Closed"));
        Assert.Equal(expectedPhase, PhaseName(Stage(next)));
    }

    [Fact]
    public void StatementMatch_LeavesTheCountersAlone()
    {
        // Distinguishes "the right arm ran" from "some arm ran": the `Closed`
        // handler must not touch the tallies in either phase.
        var fromOpen = Apply(State(3, 4, "Open"), UnitEvent("Closed"));
        Assert.Equal(3L, Passed(fromOpen));
        Assert.Equal(4L, Failed(fromOpen));

        var fromClosed = Apply(State(3, 4, "Closed"), UnitEvent("Closed"));
        Assert.Equal(3L, Passed(fromClosed));
        Assert.Equal(4L, Failed(fromClosed));
    }

    // -----------------------------------------------------------------------
    // The whole fold, through the public `Replay` surface.
    // -----------------------------------------------------------------------

    [Fact]
    public void Replay_FoldsEveryHandlerFromTheInitialState()
    {
        var events = EventList(
            Event("Scored", Grade(true)),           // +1 passed
            Event("Weighted", Grade(true), 20L),    // +20 passed (guard holds)
            Event("Tabled", Grade(true)),           // +2 passed (Open row)
            Event("Bound", Grade(false)),           // +5 failed
            Event("Scored", Grade(false)),          // +1 failed
            UnitEvent("Closed"));                   // Stage -> Closed

        var final = Replay(events);
        Assert.Equal(23L, Passed(final));
        Assert.Equal(6L, Failed(final));
        Assert.Equal("Closed", PhaseName(Stage(final)));
    }

    [Fact]
    public void PhaseClosed_AndReviewEventClosed_AreDistinctTypes()
    {
        // Guards every assertion above against being satisfied by an accidental
        // single-type model: `Phase.Closed` and `ReviewEvent.Closed` share a
        // variant name, and resolving either by bare name must not conflate them.
        Assert.NotEqual(UnionType("Phase"), UnionType("ReviewEvent"));
        Assert.NotEqual(
            VariantBackingType("Phase", "Closed"),
            VariantBackingType("ReviewEvent", "Closed"));
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static Type UnionType(string name) =>
        Compiled.Value.GetType($"{ModuleName}.{name}")
        ?? throw new InvalidOperationException($"Type '{ModuleName}.{name}' not found");

    private static Type VariantBackingType(string union, string variant) =>
        Compiled.Value.GetType($"{ModuleName}.{union}+Variants+{variant}")
        ?? throw new InvalidOperationException($"Type '{union}.Variants.{variant}' not found");

    private static object Grade(bool pass) =>
        UnitVariant("Grade", pass ? "Pass" : "Fail");

    private static object UnitVariant(string union, string variant) =>
        UnionType(union).GetField(variant, BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;

    private static object Event(string variant, params object[] args) =>
        UnionType("ReviewEvent")
            .GetMethod(variant, BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, args)!;

    private static object UnitEvent(string variant) => UnitVariant("ReviewEvent", variant);

    private static object State(long passed, long failed, string phase) =>
        Activator.CreateInstance(
            Compiled.Value.GetType($"{ModuleName}.Tally")!,
            passed, failed, UnitVariant("Phase", phase))!;

    private static long Passed(object state) => (long)Member(state, "Passed");

    private static long Failed(object state) => (long)Member(state, "Failed");

    private static object Stage(object state) => Member(state, "Stage");

    private static string PhaseName(object phase) => phase.GetType().Name;

    private static object Member(object state, string name) =>
        state.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)!
            .GetValue(state)!;

    private static object EventList(params object[] events)
    {
        var eventType = UnionType("ReviewEvent");
        var list = (System.Collections.IList)Activator.CreateInstance(
            typeof(List<>).MakeGenericType(eventType))!;
        foreach (var e in events)
            list.Add(e);
        return list;
    }

    private static object Apply(object state, object @event) =>
        Projection().GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [state, @event])!;

    private static object Replay(object events)
    {
        var replay = Projection()
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "Replay" && m.GetParameters().Length == 1);
        return replay.Invoke(null, [events])!;
    }

    private static Type Projection() =>
        Compiled.Value.GetType($"{ModuleName}.TallyProjection")
        ?? throw new InvalidOperationException("Type 'TallyProjection' not found");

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
            "ProjectionHandlerPattern_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "A projection handler's bare variant patterns emitted C# that does not compile");
        pe.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(pe.ToArray());
    }
}
