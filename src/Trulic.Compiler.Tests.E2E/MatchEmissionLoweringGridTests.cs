using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// General matches and tables emit ordered tests in every executable position.
/// The grid crosses both constructs, representative derived-domain families,
/// every authored fallback spelling, and every distinct emission position. One project holds the full
/// cross so Roslyn judges interactions between generated members too.
/// </summary>
public class MatchEmissionLoweringGridTests
{
    [AxisWithNoOwner(
        "These are the rebinding scopes that can follow a staged let; no production enum names source scopes.")]
    public enum LetShadowRebinding
    {
        MapLambda,
        FilterLambda,
        FoldLambda,
        LaterLet,
        LaterRejectingLet,
        NestedBlock,
    }

    [Fact]
    public void LetShadowing_EndsAtEveryRebindingScope()
    {
        const string source = """
            module Test.LetShadowingScopes

            error E { Bad }

            pure Risky(n: Integer): Integer
              rejects E
              verify "accepts" { (1) == 6 }
              verify "rejects" { (-1) rejects E.Bad }
            {
              if (n < 0) { reject E.Bad; }
              return n + 5;
            }

            pure LambdaMap(k: Integer): List<Integer>
              verify "lambda parameter wins" { (0) == [3] }
            {
              let n = match k { _ => 10 };
              return [2].map(n => n + 1);
            }

            pure LambdaFilter(k: Integer): Integer
              verify "filter parameter wins" { (0) == 1 }
            {
              let n = match k { _ => 10 };
              return [1, 2].filter(n => n > 1).Length;
            }

            pure LambdaFold(k: Integer): Integer
              verify "fold parameter wins" { (0) == 3 }
            {
              let n = match k { _ => 10 };
              return [1, 2].fold(0, acc => n => acc + n);
            }

            pure LaterLet(k: Integer): Integer
              verify "later let wins" { (0) == 4 }
            {
              let n = match k { _ => 10 };
              let n = 4;
              return n;
            }

            pure LaterRejectingLet(k: Integer): Integer
              rejects E
              verify "later rejecting let wins" { (1) == 6 }
            {
              let picked = match k { _ => 100 };
              let picked = Risky(k);
              return picked;
            }

            pure NestedBlock(k: Integer): Integer
              verify "nested let wins only inside its block" { (0) == 3 }
            {
              let n = match k { _ => 10 };
              if (true) {
                let n = 3;
                return n;
              }
              return n;
            }

            pure PlainLetShadowsParameter(n: Integer): Integer
              verify "initializer reads the parameter" { (2) == 3 }
            {
              let n = n + 1;
              return n;
            }

            pure TraceLabels(n: Integer): Integer
              verify "source binding names" { (1) == 999 }
            {
              let n = n + 1;
              let n = match n { _ => n + 1 };
              if (true) {
                let n = n + 1;
                let event = n;
                return event;
              }
              return n;
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"{d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(
            analysis.Modules, ["LetShadowingScopes.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "LetShadowingScopes_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "Let shadowing scopes failed to compile");
        var entries = EmittedManifest.EntriesIn(Assembly.Load(pe.ToArray()));
        foreach (var rebinding in Enum.GetValues<LetShadowRebinding>())
        {
            var function = rebinding switch
            {
                LetShadowRebinding.MapLambda => "LambdaMap",
                LetShadowRebinding.FilterLambda => "LambdaFilter",
                LetShadowRebinding.FoldLambda => "LambdaFold",
                LetShadowRebinding.LaterLet => "LaterLet",
                LetShadowRebinding.LaterRejectingLet => "LaterRejectingLet",
                _ => "NestedBlock",
            };
            Assert.Contains(entries, entry =>
                entry.Name.StartsWith(function + "_", StringComparison.Ordinal));
        }
        foreach (var entry in entries.Where(entry =>
                     !entry.Name.StartsWith("TraceLabels_", StringComparison.Ordinal)))
        {
            var context = new RecordingRunContext();
            entry.Run(context);
            Assert.True(context.Outcome == VerifyOutcome.Pass, $"{entry.Name}: {context}");
        }

        var traceEntry = Assert.Single(entries,
            entry => entry.Name.StartsWith("TraceLabels_", StringComparison.Ordinal));
        var traceContext = new RecordingRunContext(capturesBindings: true);
        traceEntry.Run(traceContext);
        Assert.Equal(VerifyOutcome.Fail, traceContext.Outcome);
        Assert.Equal(["n", "n", "n", "n", "event"], traceContext.Bindings.Select(binding => binding.Name));
        Assert.Equal(
            ["values:", "  n = 1", "  n = 2", "  n = 3", "  n = 4", "  event = 4"],
            ExecutionTraceRenderer.Render(new ExecutionTrace(traceContext.Bindings, [])));
    }

    [Fact]
    public void GenericAggregatePatterns_EmitTheClosedSubjectInstantiation()
    {
        const string source = """
            module Test.GenericAggregateEmission

            shape Pair<T> { Value: T }
            type BoolPair: Pair<Boolean>
            type Flags: BoolPair

            pure Omitted(flag: Boolean): Integer
              verify "executes" { (false) == 2 }
            {
              return match Pair<Boolean> { Value: false } {
                _ when flag => 9
                Pair { Value: true } => 1
                Pair { Value: false } => 2
              };
            }

            pure Explicit(flag: Boolean): Integer
              verify "executes" { (false) == 2 }
            {
              return match Pair<Boolean> { Value: false } {
                _ when flag => 9
                Pair<Boolean> { Value: true } => 1
                Pair<Boolean> { Value: false } => 2
              };
            }

            pure AliasSubject(box: BoolPair, flag: Boolean): Integer
              verify "executes" { (Pair<Boolean> { Value: false }, false) == 2 }
            {
              return match box {
                _ when flag => 9
                Pair { Value: true } => 1
                Pair { Value: false } => 2
              };
            }

            pure AliasOfAliasSubject(box: Flags, flag: Boolean): Integer
              verify "executes" { (Pair<Boolean> { Value: false }, false) == 2 }
            {
              return match box {
                _ when flag => 9
                Pair { Value: true } => 1
                Pair { Value: false } => 2
              };
            }
            """;
        var module = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Modules.Single();
        var emitted = CodeGenPipeline.EmitProject([module], ["GenericAggregateEmission.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "GenericAggregateEmission_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "Generic aggregate patterns failed to compile");
        foreach (var entry in EmittedManifest.EntriesIn(Assembly.Load(pe.ToArray())))
        {
            var context = new RecordingRunContext();
            entry.Run(context);
            Assert.Equal(VerifyOutcome.Pass, context.Outcome);
        }
    }

    [AxisWithNoOwner("representative finite, recursive, interval, and product domains selected by the emission contract")]
    public enum ClosureFamily
    {
        Boolean,
        Option,
        Union,
        IntegerInterval,
        DecimalInterval,
        Product,
    }

    [AxisWithNoOwner("the three authored fallback spellings: absent, wildcard, and top binder")]
    public enum FallbackSpelling { None, Wildcard, Binder }

    [AxisWithNoOwner("the executable positions named by the attempt-2 emission contract")]
    public enum EmissionPosition
    {
        Return,
        Let,
        LetShadowing,
        NestedExpression,
        Statement,
        TransitionArrow,
        CheckClause,
        VerifyRow,
    }

    [AxisWithNoOwner("the two decision constructs that lower through the ordered-test path")]
    public enum DecisionConstruct { Match, Table }

    /// <summary>The positions a table cell takes. A table is never a
    /// statement, and a verify row names no value a table column could
    /// read, so a table has no Statement or VerifyRow cell.</summary>
    private static bool Admits(DecisionConstruct construct, EmissionPosition position) =>
        construct == DecisionConstruct.Match
        || position is not (EmissionPosition.Statement or EmissionPosition.VerifyRow);

    private sealed record Fixture(
        string Subject,
        string SubjectType,
        IReadOnlyList<(string Pattern, int Answer)> Arms,
        int Expected);

    [Fact]
    public void EveryClosureFamilyAndFallback_ExecutesInEveryEmissionPosition()
    {
        var source = RenderProject();
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"{d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject([module], ["Grid.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "MatchEmissionGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        var diagnostics = result.Diagnostics
            .Where(d => d.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Warning
                or Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(diagnostics.Count == 0,
            "Generated C# diagnostics:\n" + string.Join(
                Environment.NewLine, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));

        var entries = EmittedManifest.EntriesIn(Assembly.Load(pe.ToArray()));
        Assert.Equal(
            Enum.GetValues<ClosureFamily>().Length
            * Enum.GetValues<FallbackSpelling>().Length
            * Enum.GetValues<EmissionPosition>().Sum(position =>
                Enum.GetValues<DecisionConstruct>().Count(construct => Admits(construct, position))),
            entries.Count);
        foreach (var entry in entries)
        {
            var context = new RecordingRunContext();
            entry.Run(context);
            Assert.True(context.Outcome == VerifyOutcome.Pass, $"{entry.Name}: {context}");
        }
    }

    private static string RenderProject()
    {
        var declarations = new List<string>();
        foreach (var family in Enum.GetValues<ClosureFamily>())
        foreach (var fallback in Enum.GetValues<FallbackSpelling>())
        foreach (var position in Enum.GetValues<EmissionPosition>())
        foreach (var construct in Enum.GetValues<DecisionConstruct>().Where(construct => Admits(construct, position)))
            declarations.Add(construct == DecisionConstruct.Match
                ? RenderCell(family, fallback, position)
                : RenderTableCell(family, fallback, position));

        return ("""
            module Test.MatchEmissionGrid

            union Choice {
              A
              B
            }

            shape Pair {
              Left: Boolean
              Right: Boolean
            }

            error MatchFailure {
              Rejected
            }

            """ + string.Join("\n\n", declarations)).ReplaceLineEndings("\n");
    }

    private static string RenderCell(
        ClosureFamily family, FallbackSpelling fallback, EmissionPosition position)
    {
        var fixture = FixtureOf(family);
        var suffix = family + fallback.ToString() + position;
        var expression = MatchExpression(fixture, fallback, booleanBodies: false);
        return position switch
        {
            EmissionPosition.Return => $$"""
                pure Return{{suffix}}(): Integer
                  verify "executes" { () == {{fixture.Expected}} }
                {
                  return {{expression}};
                }
                """,
            EmissionPosition.Let => $$"""
                pure Let{{suffix}}(): Integer
                  verify "executes" { () == {{fixture.Expected}} }
                {
                  let picked = {{expression}};
                  return picked;
                }
                """,
            EmissionPosition.LetShadowing => $$"""
                pure LetShadowing{{suffix}}(picked: Integer): Integer
                  verify "executes" { (0) == {{fixture.Expected}} }
                {
                  let picked = {{expression}};
                  return picked;
                }
                """,
            EmissionPosition.NestedExpression => $$"""
                pure NestedExpression{{suffix}}(): Integer
                  verify "executes" { () == {{fixture.Expected + 100}} }
                {
                  return 100 + ({{expression}});
                }
                """,
            EmissionPosition.Statement => $$"""
                pure Statement{{suffix}}(): Integer
                  verify "executes" { () == {{fixture.Expected}} }
                {
                  match {{fixture.Subject}} {
                {{StatementArms(fixture, fallback)}}
                  };
                }
                """,
            EmissionPosition.TransitionArrow => $$"""
                union State{{suffix}} {
                  Start
                  Done
                }

                shape Flow{{suffix}} {
                  State: State{{suffix}}
                  Answer: Integer

                  example Initial {
                    State: State{{suffix}}.Start
                    Answer: 0
                  }

                  transitions on State {
                    Go {
                      Start => Done
                        with { Answer: {{expression}} }
                    }

                    verify "executes" {
                      Go(Flow{{suffix}}.Initial) is { Answer: {{fixture.Expected}} }
                    }
                  }
                }
                """,
            EmissionPosition.CheckClause => $$"""
                type Checked{{suffix}}: Integer
                  check {{MatchExpression(fixture, fallback, booleanBodies: true)}}
                    rejects MatchFailure.Rejected
                  verify "executes" { (1) == 1 }
                """,
            _ => $$"""
                pure Verify{{suffix}}(): Integer
                  verify "executes" { () == ({{expression}}) }
                {
                  return {{fixture.Expected}};
                }
                """,
        };
    }

    private static string RenderTableCell(
        ClosureFamily family, FallbackSpelling fallback, EmissionPosition position)
    {
        var fixture = FixtureOf(family);
        var suffix = family + fallback.ToString() + position;
        var table = TableExpression(fixture, fallback, booleanBodies: false, "s");
        return position switch
        {
            EmissionPosition.Return => $$"""
                pure TableReturn{{suffix}}(s: {{fixture.SubjectType}}): Integer
                  verify "executes" { ({{fixture.Subject}}) == {{fixture.Expected}} }
                {
                  return {{table}};
                }
                """,
            EmissionPosition.Let => $$"""
                pure TableLet{{suffix}}(s: {{fixture.SubjectType}}): Integer
                  verify "executes" { ({{fixture.Subject}}) == {{fixture.Expected}} }
                {
                  let picked = {{table}};
                  return picked;
                }
                """,
            EmissionPosition.LetShadowing => $$"""
                pure TableLetShadowing{{suffix}}(s: {{fixture.SubjectType}}, picked: Integer): Integer
                  verify "executes" { ({{fixture.Subject}}, 0) == {{fixture.Expected}} }
                {
                  let picked = {{table}};
                  return picked;
                }
                """,
            EmissionPosition.NestedExpression => $$"""
                pure TableNestedExpression{{suffix}}(s: {{fixture.SubjectType}}): Integer
                  verify "executes" { ({{fixture.Subject}}) == {{fixture.Expected + 100}} }
                {
                  return 100 + ({{table}});
                }
                """,
            EmissionPosition.TransitionArrow => $$"""
                union TableState{{suffix}} {
                  Start
                  Done
                }

                shape TableFlow{{suffix}} {
                  State: TableState{{suffix}}
                  Answer: Integer

                  example Initial {
                    State: TableState{{suffix}}.Start
                    Answer: 0
                  }

                  transitions on State {
                    Go(input: {{fixture.SubjectType}}) {
                      Start => Done
                        with { Answer: {{TableExpression(fixture, fallback, booleanBodies: false, "input")}} }
                    }

                    verify "executes" {
                      Go(TableFlow{{suffix}}.Initial, {{fixture.Subject}}) is { Answer: {{fixture.Expected}} }
                    }
                  }
                }
                """,
            _ => $$"""
                pure TableChecked{{suffix}}(s: {{fixture.SubjectType}}): Integer
                  check {{TableExpression(fixture, fallback, booleanBodies: true, "s")}}
                    rejects MatchFailure.Rejected
                  verify "executes" { ({{fixture.Subject}}) == 1 }
                {
                  return 1;
                }
                """,
        };
    }

    private static string TableExpression(
        Fixture fixture, FallbackSpelling fallback, bool booleanBodies, string input)
    {
        var rows = fixture.Arms.Select(arm =>
            $"    ({arm.Pattern}) => {(booleanBodies ? "true" : arm.Answer)}").ToList();
        if (Fallback(fallback) is { } catchAll)
            rows.Add($"    ({catchAll}) => {(booleanBodies ? "false" : 99)}");
        return "table (" + input + ") {\n" + string.Join("\n", rows) + "\n  }";
    }

    private static Fixture FixtureOf(ClosureFamily family) => family switch
    {
        ClosureFamily.Boolean => new("false", "Boolean", [("true", 7), ("false", 8)], 8),
        ClosureFamily.Option => new(
            "Some(false)", "Option<Boolean>", [("Some(true)", 7), ("Some(false)", 8), ("None", 9)], 8),
        ClosureFamily.Union => new("Choice.B", "Choice", [("Choice.A", 7), ("Choice.B", 8)], 8),
        ClosureFamily.IntegerInterval => new("0", "Integer", [("> 0", 7), ("<= 0", 8)], 8),
        ClosureFamily.DecimalInterval => new("0.0", "Decimal", [("> 0.0", 7), ("<= 0.0", 8)], 8),
        _ => new(
            "Pair { Left: false, Right: true }",
            "Pair",
            [("Pair { Left: true, Right: true }", 7),
             ("Pair { Left: true, Right: false }", 8),
             ("Pair { Left: false, Right: true }", 9),
             ("Pair { Left: false, Right: false }", 10)],
            9),
    };

    private static string MatchExpression(
        Fixture fixture, FallbackSpelling fallback, bool booleanBodies, string? subject = null)
    {
        var arms = fixture.Arms.Select(arm =>
            $"    {arm.Pattern} => {(booleanBodies ? "true" : arm.Answer)}").ToList();
        if (Fallback(fallback) is { } catchAll)
            arms.Add($"    {catchAll} => {(booleanBodies ? "false" : 99)}");
        return "match " + (subject ?? fixture.Subject) + " {\n" + string.Join("\n", arms) + "\n  }";
    }

    private static string StatementArms(Fixture fixture, FallbackSpelling fallback)
    {
        var arms = fixture.Arms.Select(arm =>
            $"    {arm.Pattern} => {{ return {arm.Answer}; }}").ToList();
        if (Fallback(fallback) is { } catchAll)
            arms.Add($"    {catchAll} => {{ return 99; }}");
        return string.Join("\n", arms);
    }

    private static string? Fallback(FallbackSpelling spelling) => spelling switch
    {
        FallbackSpelling.Wildcard => "_",
        FallbackSpelling.Binder => "rest",
        _ => null,
    };
}

/// <summary>Runs the allocation measurement alone. While any verification
/// run is open, <see cref="VerificationContext.IsActive"/> is true for the
/// whole process, and every generated call records itself, which allocates.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MatchAllocationIsolation
{
    public const string Name = "Match allocation";
}

/// <summary>A whole-value <c>return</c> or <c>let</c> match or table
/// allocates nothing on the hot path.</summary>
[Collection(MatchAllocationIsolation.Name)]
public class MatchEmissionAllocationTests
{
    [Fact]
    public void WholeStatementValueMatches_DoNotAllocate()
    {
        const string source = """
            module Test.MatchAllocation

            pure ReturnMatch(n: Integer): Integer {
              return match n {
                1 => 10
                _ => 20
              };
            }

            pure LetMatch(n: Integer): Integer {
              let picked = match n {
                1 => 10
                _ => 20
              };
              return picked;
            }

            pure ShadowParam(n: Integer): Integer {
              let n = match n {
                1 => n
                _ => 0
              };
              return n;
            }

            pure ReturnTable(n: Integer, flag: Boolean): Integer {
              return table (n, flag) {
                (1, true) => 10
                (_, _) => 20
              };
            }

            pure LetTable(n: Integer, flag: Boolean): Integer {
              let picked = table (n, flag) {
                (1, true) => 10
                (_, _) => 20
              };
              return picked;
            }
            """;
        var emitted = CodeGenPipeline.EmitProject(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Modules,
            ["Allocation.trulic"], config: null).ToList();
        const string probe = """
            public static class AllocationProbe
            {
                public static long ReturnBytes()
                {
                    for (int i = 0; i < 10_000; i++)
                        _ = Test.MatchAllocation.MatchAllocationFunctions.ReturnMatch(i);
                    long before = global::System.GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 10_000; i++)
                        _ = Test.MatchAllocation.MatchAllocationFunctions.ReturnMatch(i);
                    return global::System.GC.GetAllocatedBytesForCurrentThread() - before;
                }

                public static long LetBytes()
                {
                    for (int i = 0; i < 10_000; i++)
                        _ = Test.MatchAllocation.MatchAllocationFunctions.LetMatch(i);
                    long before = global::System.GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 10_000; i++)
                        _ = Test.MatchAllocation.MatchAllocationFunctions.LetMatch(i);
                    return global::System.GC.GetAllocatedBytesForCurrentThread() - before;
                }

                public static long ReturnTableBytes()
                {
                    for (int i = 0; i < 10_000; i++)
                        _ = Test.MatchAllocation.MatchAllocationFunctions.ReturnTable(i, i % 2 == 0);
                    long before = global::System.GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 10_000; i++)
                        _ = Test.MatchAllocation.MatchAllocationFunctions.ReturnTable(i, i % 2 == 0);
                    return global::System.GC.GetAllocatedBytesForCurrentThread() - before;
                }

                public static long LetTableBytes()
                {
                    for (int i = 0; i < 10_000; i++)
                        _ = Test.MatchAllocation.MatchAllocationFunctions.LetTable(i, i % 2 == 0);
                    long before = global::System.GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 10_000; i++)
                        _ = Test.MatchAllocation.MatchAllocationFunctions.LetTable(i, i % 2 == 0);
                    return global::System.GC.GetAllocatedBytesForCurrentThread() - before;
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            "MatchAllocation_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName))
                .Append(CSharpSyntaxTree.ParseText(probe, path: "AllocationProbe.cs")),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "Allocation probe failed to compile");
        var probeType = Assembly.Load(pe.ToArray()).GetType("AllocationProbe")!;

        Assert.False(VerificationContext.IsActive,
            "a verification run is open, so every generated call records itself and allocates");
        Assert.Equal(0L, (long)probeType.GetMethod("ReturnBytes")!.Invoke(null, null)!);
        Assert.Equal(0L, (long)probeType.GetMethod("LetBytes")!.Invoke(null, null)!);
        Assert.Equal(0L, (long)probeType.GetMethod("ReturnTableBytes")!.Invoke(null, null)!);
        Assert.Equal(0L, (long)probeType.GetMethod("LetTableBytes")!.Invoke(null, null)!);
        var functions = probeType.Assembly.GetType("Test.MatchAllocation.MatchAllocationFunctions")!;
        Assert.Equal(1L, functions.GetMethod("ShadowParam")!.Invoke(null, [1L]));
    }
}
