using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round-trip pins for bare variant patterns inside a read model's facts
/// (#595, re-expressed from projection <c>when</c> handlers under #744 D5):
/// emit → Roslyn compile → execute, asserting the arm the pattern selected —
/// not merely that the emitted C# compiles.
/// <para>
/// A bare pattern is qualified to <c>Union.Variants.Name</c> from the match
/// subject's resolved type. The two subject spellings a fold reads are the
/// event-payload binding, typed by its event VARIANT name (whose payload
/// fields are not shape fields), and the record's own fields. When either was
/// left unresolved the pattern stayed bare, so the emitted C# named something
/// that does not exist (CS0103).
/// </para>
/// <para>
/// The module under test is the codegen snapshot fixture
/// <c>readmodel-match.trulic</c>, so the exact source whose emitted text is
/// pinned byte-for-byte by <c>CodegenSnapshotTests</c> is also the source
/// executed here.
/// </para>
/// </summary>
public class ProjectionHandlerPatternE2ETests
{
    private static readonly string FixturePath =
        Path.Combine(AppContext.BaseDirectory, "snapshots", "readmodel-match.trulic");

    private static readonly Lazy<Assembly> Compiled = new(() =>
        CompileToAssembly(File.ReadAllText(FixturePath)));

    private const string ModuleName = "Test.ReadModelMatch";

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
    // Guarded arm, plus a NESTED match whose subject is the record's own field.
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
    [InlineData("Closed", 0L)]   // nested `Closed` arm leaves the tally as-is
    public void NestedMatch_OverTheRecordsField_SelectsTheArmPerStatePhase(
        string phase, long expectedPassed)
    {
        // Guard false (weight 5 <= 10) so control reaches the nested match on
        // `Stage`. `Phase.Closed` shares its name with `ReviewEvent.Closed`,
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
    // Decision `table` rows — the same pattern grammar, reached through a pure
    // helper whose parameters are the event payload and the record's field.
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
    // A second match over the payload, with a larger step per arm.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(true, 5L, 0L)]
    [InlineData(false, 0L, 5L)]
    public void PayloadMatch_WithALargerStep_SelectsTheArm(
        bool pass, long expectedPassed, long expectedFailed)
    {
        var next = Apply(State(0, 0, "Open"), Event("Bound", Grade(pass)));
        Assert.Equal(expectedPassed, Passed(next));
        Assert.Equal(expectedFailed, Failed(next));
    }

    // -----------------------------------------------------------------------
    // A match over the record's own field, writing that field.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Open", "Closed")]
    [InlineData("Closed", "Closed")]
    public void FieldMatch_OverTheRecordsField_SelectsTheArmPerStatePhase(
        string phase, string expectedPhase)
    {
        var next = Apply(State(0, 0, phase), UnitEvent("Closed"));
        Assert.Equal(expectedPhase, PhaseName(Stage(next)));
    }

    [Fact]
    public void FieldMatch_LeavesTheCountersAlone()
    {
        // Distinguishes "the right arm ran" from "some arm ran": the `Closed`
        // fact must not touch the tallies in either phase.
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
    public void Replay_FoldsEveryFactFromTheInitialState()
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
    // The neighbouring scope with the same defect: a refined alias's `check`
    // ranges over the implicit subject `value`, which UfcsRewriter also left
    // untyped. Over a union base that made a bare arm pattern emit unqualified.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Pass", true)]
    [InlineData("Merit", true)]
    [InlineData("Fail", false)]
    public void RefinedAliasOverAUnion_ValidatesThroughItsMatchArms(
        string variant, bool expected)
    {
        var aliasAssembly = AliasCompiled.Value;
        var accepted = aliasAssembly.GetType("Test.AliasUnionCheck.Accepted")!;
        var grade = aliasAssembly.GetType("Test.AliasUnionCheck.Grade")!;
        var value = grade.GetField(variant, BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;

        var validate = accepted.GetMethod("Validate", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(expected, (bool)validate.Invoke(null, [value])!);
    }

    [Fact]
    public void RefinedAliasOverAUnion_CreateRejectsTheExcludedVariant()
    {
        var aliasAssembly = AliasCompiled.Value;
        var accepted = aliasAssembly.GetType("Test.AliasUnionCheck.Accepted")!;
        var grade = aliasAssembly.GetType("Test.AliasUnionCheck.Grade")!;
        var create = accepted.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;

        // `Create` answers with a Result (#751); the constructor throws.
        static bool IsOk(object result) => (bool)result.GetType().GetProperty("IsOk")!.GetValue(result)!;
        var pass = grade.GetField("Pass", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        Assert.True(IsOk(create.Invoke(null, [pass])!));

        var fail = grade.GetField("Fail", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        Assert.False(IsOk(create.Invoke(null, [fail])!));
        var thrown = Assert.Throws<TargetInvocationException>(() => Activator.CreateInstance(accepted, fail));
        Assert.IsType<AliasValidationException>(thrown.InnerException);
    }

    // -----------------------------------------------------------------------
    // An alias- or module-qualified pattern spelling. `QualifyVariantPattern`
    // accepted only the two-part `Union.Variant`, so a three-part
    // `L.Union.Variant` fell through and the alias — a Trulic-level name with
    // no C# counterpart — was spliced verbatim into the type pattern (CS0103).
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Bare", "Started", "s")]
    [InlineData("Bare", "Stopped", "x")]
    [InlineData("TwoPart", "Started", "s")]
    [InlineData("TwoPart", "Stopped", "x")]
    [InlineData("AliasQualified", "Started", "s")]
    [InlineData("AliasQualified", "Stopped", "x")]
    [InlineData("ModuleQualified", "Started", "s")]
    [InlineData("ModuleQualified", "Stopped", "x")]
    public void QualifiedPatternSpellings_AllSelectTheSameArm(
        string function, string variant, string expected)
    {
        // The two module namespaces share no root segment, so the imported
        // union resolves through the emitted `using Alpha.Lib;` rather than by
        // C# enclosing-namespace lookup rescuing a coincidental prefix.
        var assembly = CrossModuleCompiled.Value;
        var ev = assembly.GetType("Alpha.Lib.Ev")!;
        var value = ev.GetField(variant, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var functions = assembly.GetType("Beta.App.AppFunctions")!;
        var method = functions.GetMethod(function, BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(expected, method.Invoke(null, [value]));
    }

    // -----------------------------------------------------------------------
    // The event union declared in ANOTHER module. Both paths pass `allModules`
    // to the rewrite (#622), so the imported union's variants and payload fields
    // are visible and the fact lowers exactly as a local one does. Pinned by
    // execution: an analysis-clean fact that resolves the payload to the
    // wrong record still emits, so only running the reducer distinguishes "code
    // gen resolves it" from "code gen resolves something else".
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Pass", 1L)]
    [InlineData("Fail", 0L)]
    public void ImportedEventUnion_FactPatternsLowerAndSelectTheArm(
        string grade, long expectedPassed)
    {
        var assembly = ImportedEventCompiled.Value;
        var gradeType = assembly.GetType("Alpha.Lib.Grade")!;
        var value = gradeType.GetField(grade, BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;
        var ev = assembly.GetType("Alpha.Lib.Ev")!;
        var scored = ev.GetMethod("Scored", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [value])!;

        var transitions = assembly.GetType("Beta.App.TallyTransitions")!;
        var initial = transitions.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;
        var next = transitions.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [initial, scored])!;

        var passed = next.GetType()
            .GetProperty("Passed", BindingFlags.Public | BindingFlags.Instance)!
            .GetValue(next)!;
        Assert.Equal(expectedPassed, (long)passed);
    }

    // -----------------------------------------------------------------------
    // A match-arm binding that shares a shape-field name must SHADOW the field
    // inside a transition, where an unqualified field reference is rewritten to
    // `self.<field>` before scope is consulted — the guard the `LambdaExpr`
    // case already had, which the arm walk did not. Both spellings compile, so
    // this is asserted by EXECUTION: the shape field and the payload binding
    // answer the predicate oppositely, so a shadowing failure inverts every row.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Seal", "BigPayloadSmallField", true)]      // payload 500 > 100; field V is 1
    [InlineData("Seal", "SmallPayloadBigField", false)]     // payload 5 <= 100; field V is 999
    [InlineData("Guarded", "BigPayloadSmallField", true)]
    [InlineData("Guarded", "SmallPayloadBigField", false)]
    public void TransitionArmBinding_ShadowsTheSameNamedShapeField(
        string transition, string example, bool expectOk)
    {
        var assembly = ShadowCompiled.Value;
        var box = assembly.GetType("Test.TransitionPatternShadow.Box")!;
        var self = box.GetProperty(example, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        var transitions = assembly.GetType("Test.TransitionPatternShadow.BoxTransitions")!;
        var result = transitions.GetMethod(transition, BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [self])!;

        var isError = (bool)result.GetType()
            .GetProperty("IsError", BindingFlags.Public | BindingFlags.Instance)!
            .GetValue(result)!;
        Assert.Equal(expectOk, !isError);
    }

    // -----------------------------------------------------------------------
    // Sub-patterns NEST — `Wrap(Box(v))` — so the binder that must shadow the
    // field is not always the outermost one. Same fixture design, one level
    // deeper: the field and the payload answer the predicate oppositely, so a
    // missed nested binding inverts every row while still compiling.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Seal", "BigPayloadSmallField", true)]      // payload 500 > 100; field V is 1
    [InlineData("Seal", "SmallPayloadBigField", false)]     // payload 5 <= 100; field V is 999
    [InlineData("Guarded", "BigPayloadSmallField", true)]
    [InlineData("Guarded", "SmallPayloadBigField", false)]
    public void NestedTransitionArmBinding_ShadowsTheSameNamedShapeField(
        string transition, string example, bool expectOk)
    {
        var assembly = NestedShadowCompiled.Value;
        var crate = assembly.GetType("Test.TransitionNestedPatternShadow.Crate")!;
        var self = crate.GetProperty(example, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        var transitions = assembly.GetType("Test.TransitionNestedPatternShadow.CrateTransitions")!;
        var result = transitions.GetMethod(transition, BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [self])!;

        var isError = (bool)result.GetType()
            .GetProperty("IsError", BindingFlags.Public | BindingFlags.Instance)!
            .GetValue(result)!;
        Assert.Equal(expectOk, !isError);
    }

    [Fact]
    public void NestedTransitionArmBinding_EmitsThePayloadBinder_NotTheField()
    {
        // Both spellings compile, so the emitted text is pinned as well as the
        // outcome: `self.V` here would silently read the shape's field.
        var emitted = string.Concat(EmitFixture("transition-nested-pattern-shadow").Select(e => e.SourceText));
        Assert.Contains(
            "Payload.Variants.Wrap { I: Inner.Variants.Box { V: long v } } => (v > 100)",
            emitted, StringComparison.Ordinal);
        Assert.Contains(
            "Payload.Variants.Wrap { I: Inner.Variants.Box { V: long v } } when (v > 100) => true",
            emitted, StringComparison.Ordinal);
        Assert.DoesNotContain("self.V > 100", emitted, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static readonly Lazy<Assembly> ShadowCompiled = new(() =>
        CompileToAssembly(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "snapshots", "transition-pattern-shadow.trulic"))));

    private static readonly Lazy<Assembly> NestedShadowCompiled = new(() =>
        CompileToAssembly(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "snapshots", "transition-nested-pattern-shadow.trulic"))));

    private static List<(string HintName, string SourceText)> EmitFixture(string fixture)
    {
        ModuleDecl module = TrulicParser.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "snapshots", fixture + ".trulic")));
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Unexpected analysis errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));
        return CSharpEmitter.Emit(module).ToList();
    }

    private const string ImportedEventLibrarySource = """
        module Alpha.Lib

        union Grade {
            Pass
            Fail
        }

        union Ev {
            Scored(G: Grade)
        }
        """;

    private const string ImportedEventConsumerSource = """
        module Beta.App

        import Alpha.Lib

        shape Tally {
            Passed: Integer

            transitions {
                init { Passed: 0 }

                Ev {
                    Scored evt: _ => with {
                        Passed: match evt.G {
                            Pass => Passed + 1
                            Fail => Passed
                        }
                    }
                }

                verify "counts a passing score" {
                    [ Ev.Scored { G: Grade.Pass } ] is { Passed: 1 }
                }
            }
        }
        """;

    private static readonly Lazy<Assembly> ImportedEventCompiled = new(() =>
        CompileModulesToAssembly(ImportedEventLibrarySource, ImportedEventConsumerSource));

    private const string CrossModuleLibrarySource = """
        module Alpha.Lib

        union Ev {
            Started
            Stopped
        }
        """;

    private const string CrossModuleConsumerSource = """
        module Beta.App

        import Alpha.Lib as L

        pure Bare(e: Ev): String
            verify "bare spelling" {
                (Ev.Started) == "s"
                (Ev.Stopped) == "x"
            }
        {
            return match e {
                Started => "s"
                Stopped => "x"
            };
        }

        pure TwoPart(e: Ev): String
            verify "union-qualified spelling" {
                (Ev.Started) == "s"
                (Ev.Stopped) == "x"
            }
        {
            return match e {
                Ev.Started => "s"
                Ev.Stopped => "x"
            };
        }

        pure AliasQualified(e: Ev): String
            verify "alias-qualified spelling" {
                (Ev.Started) == "s"
                (Ev.Stopped) == "x"
            }
        {
            return match e {
                L.Ev.Started => "s"
                L.Ev.Stopped => "x"
            };
        }

        pure ModuleQualified(e: Ev): String
            verify "module-qualified spelling" {
                (Ev.Started) == "s"
                (Ev.Stopped) == "x"
            }
        {
            return match e {
                Alpha.Lib.Ev.Started => "s"
                Alpha.Lib.Ev.Stopped => "x"
            };
        }
        """;

    private static readonly Lazy<Assembly> CrossModuleCompiled = new(() =>
        CompileModulesToAssembly(CrossModuleLibrarySource, CrossModuleConsumerSource));

    private static Assembly CompileModulesToAssembly(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Unexpected analysis errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = modules.SelectMany(m => CSharpEmitter.Emit(m, modules)).ToList();
        Assert.NotEmpty(emitted);

        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "QualifiedVariantPattern_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "A qualified variant pattern emitted C# that does not compile");
        pe.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(pe.ToArray());
    }

    private static readonly Lazy<Assembly> AliasCompiled = new(() =>
        CompileToAssembly(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "snapshots", "alias-union-check.trulic"))));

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
        Transitions().GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [state, @event])!;

    private static object Replay(object events)
    {
        var replay = Transitions()
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "Replay" && m.GetParameters().Length == 1);
        return replay.Invoke(null, [events])!;
    }

    private static Type Transitions() =>
        Compiled.Value.GetType($"{ModuleName}.TallyTransitions")
        ?? throw new InvalidOperationException("Type 'TallyTransitions' not found");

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
            "ReadModelFactPattern_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "A read model fact's bare variant patterns emitted C# that does not compile");
        pe.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(pe.ToArray());
    }
}
