using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #645. An alias emits an implicit conversion from its IMMEDIATE base only,
/// and C# never chains user-defined conversions — so a value entering a
/// <em>two</em>-hop chain (<c>type Bit: Boolean; type Flag: Bit</c>) needed a
/// conversion that does not exist, and the program failed Roslyn with
/// <c>CS1503</c> after passing <c>compile check</c>.
/// <para>
/// The grid is derived from its two axes — chain DEPTH and the lowered
/// POSITION — with <b>clean as the default</b>: a new depth or a new position
/// crosses everything already here rather than needing a cell added by hand.
/// Both axes matter and neither alone reproduces it: depth 1 was always clean,
/// and the defect showed up identically in a verify row, a shape example and a
/// construct field because all three lower through
/// <c>ExpressionEmitter.EmitCoerced</c>.
/// </para>
/// <para>
/// Compiling is not the claim — the coercion has to produce the right VALUE, so
/// the chain is executed: the emitted example is read back and unwrapped hop by
/// hop, and the chain-typed function is called with a value built through the
/// emitted conversions.
/// </para>
/// </summary>
public class AliasChainCoercionE2ETests
{
    /// <summary>The lowered positions <c>EmitCoerced</c> serves with a
    /// declared target type. Each renders one module over an
    /// <paramref name="depth"/>-hop chain of aliases over
    /// <c>Integer</c>.</summary>
    private static string Module(string position, int depth)
    {
        var chain = string.Join("\n", Enumerable.Range(0, depth).Select(i =>
            i == 0 ? "type H0: Integer" : $"type H{i}: H{i - 1}"));
        var top = $"H{depth - 1}";
        return position switch
        {
            "verify-row" => $$"""
                module Chain.Cell
                {{chain}}
                pure Pick(n: {{top}}): Integer
                  verify "smoke" {
                    (7) == 7
                  }
                { return 7; }
                """,
            "shape-example" => $$"""
                module Chain.Cell
                {{chain}}
                shape Doc {
                  F: {{top}}
                  example D { F: 7 }
                }
                """,
            "construct-field" => $$"""
                module Chain.Cell
                {{chain}}
                shape Doc {
                  F: {{top}}
                }
                pure Make(n: Integer): Doc
                  verify "smoke" {
                    (7) == Doc { F: 7 }
                  }
                {
                  return Doc { F: n };
                }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(position), position, "unknown position"),
        };
    }

    public static TheoryData<string, int> Grid()
    {
        var data = new TheoryData<string, int>();
        foreach (var position in new[] { "verify-row", "shape-example", "construct-field" })
            foreach (var depth in new[] { 1, 2, 3 })
                data.Add(position, depth);
        return data;
    }

    [Theory]
    [MemberData(nameof(Grid))]
    public void EveryPositionAndDepth_AnalysesCleanAndCompiles(string position, int depth)
    {
        var module = TrulicParser.Parse(Module(position, depth));

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        var emitted = CodeGenPipeline.EmitProject([module], ["Chain.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "AliasChainCoercion_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        // The WHOLE error-id set, so a cell that trades one failure for another
        // drifts visibly instead of staying "still broken".
        Assert.Equal(
            [],
            CompilationCache.Diagnostics(compilation)
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => d.Id)
                .Distinct()
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TheCoercedValueSurvivesEveryHop(int depth)
    {
        var assembly = Compile(Module("shape-example", depth));

        var doc = assembly.GetType("Chain.Cell.Doc");
        Assert.NotNull(doc);
        var example = doc!.GetField("D", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(example);

        // Unwrap `H{depth-1}` → … → `H0` → long. A cast that landed on the
        // wrong hop would still compile and would fail here.
        object? current = example!.GetValue(null);
        current = doc.GetProperty("F")!.GetValue(current);
        for (var i = 0; i < depth; i++)
        {
            Assert.Equal($"H{depth - 1 - i}", current!.GetType().Name);
            current = current.GetType().GetProperty("Value")!.GetValue(current);
        }

        Assert.Equal(7L, current);
    }

    [Fact]
    public void AChainTypedParameterAcceptsAValueBuiltThroughTheEmittedConversions()
    {
        var assembly = Compile("""
            module Chain.Cell
            type Bit: Boolean
            type Flag: Bit
            pure Pick(n: Flag): Integer
              verify "smoke" {
                (true) == 1
                (false) == 2
              }
            {
              return match n {
                true => 1
                false => 2
              };
            }
            """);

        var bit = assembly.GetType("Chain.Cell.Bit")!;
        var flag = assembly.GetType("Chain.Cell.Flag")!;
        var pick = assembly.GetType("Chain.Cell.CellFunctions")!
            .GetMethod("Pick", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(pick);

        // The argument array is spelled out: `Activator.CreateInstance(t, true)`
        // binds the `bool nonPublic` overload and silently builds a DEFAULT
        // struct, which reads as the emitted match taking the wrong arm.
        object Build(bool value) =>
            Activator.CreateInstance(flag, [Activator.CreateInstance(bit, new object[] { value })!])!;

        Assert.Equal(1L, pick!.Invoke(null, [Build(true)]));
        Assert.Equal(2L, pick.Invoke(null, [Build(false)]));
    }

    private static Assembly Compile(string source)
    {
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        var emitted = CodeGenPipeline.EmitProject([module], ["Chain.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "AliasChainExec_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "alias-chain coercion");
        return Assembly.Load(peStream.ToArray());
    }
}
