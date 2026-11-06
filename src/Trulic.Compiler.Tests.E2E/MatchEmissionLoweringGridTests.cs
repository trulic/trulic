using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// General matches emit ordered tests in every executable position. The grid
/// crosses representative derived-domain families, every authored fallback
/// spelling, and every distinct emission position. One project holds the full
/// cross so Roslyn judges interactions between generated members too.
/// </summary>
public class MatchEmissionLoweringGridTests
{
    [Fact]
    public void GenericAggregatePatterns_EmitTheClosedSubjectInstantiation()
    {
        const string source = """
            module Test.GenericAggregateEmission

            shape Pair<T> { Value: T }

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

        Assert.Equal(0L, (long)probeType.GetMethod("ReturnBytes")!.Invoke(null, null)!);
        Assert.Equal(0L, (long)probeType.GetMethod("LetBytes")!.Invoke(null, null)!);
        var functions = probeType.Assembly.GetType("Test.MatchAllocation.MatchAllocationFunctions")!;
        Assert.Equal(1L, functions.GetMethod("ShadowParam")!.Invoke(null, [1L]));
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
            * Enum.GetValues<EmissionPosition>().Length,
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
            declarations.Add(RenderCell(family, fallback, position));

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
