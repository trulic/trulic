using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public sealed class IntegerRangeE2ETests
{
    /// <summary>
    /// The lower-bound axis passes the exact minimum as a host value and uses
    /// the adjacent literal. The exact minimum literal spelling remains owned
    /// by <c>probes/676-negative-minvalue-literal</c>; its repair spans every
    /// target-typed literal position, outside this comparison-analysis change.
    /// </summary>
    [Fact]
    public void RepresentableIntegerBoundariesAndLargeDecimals_CompileAndExecute()
    {
        var module = TrulicParser.Parse("""
            module Test.IntegerRange

            pure LongBounds(v: Integer): Boolean
              verify "near minimum" { (-9223372036854775807) == false }
              verify "maximum" { (9223372036854775807) == true }
            {
              return v < -9223372036854775807 || v == 9223372036854775807;
            }

            pure IntBounds(v: Int32): Boolean
              verify "near minimum" { (-2147483647) == false }
              verify "maximum" { (2147483647) == true }
            {
              return v < -2147483647 || v == 2147483647;
            }

            pure DecimalRange(v: Decimal): Boolean
              verify "inside" { (1.0) == true }
            {
              return v < 79228162514264337593543950335;
            }

            pure Total(): Boolean
              verify "all boundaries" { () == true }
            {
              return DecimalRange(1.0);
            }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        Assert.Empty(diagnostics);

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);
        var compilation = CSharpCompilation.Create(
            "IntegerRange_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success,
            string.Join(Environment.NewLine, result.Diagnostics
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));

        var assembly = Assembly.Load(stream.ToArray());
        var functions = assembly.GetType("Test.IntegerRange.IntegerRangeFunctions");
        Assert.NotNull(functions);
        var flags = BindingFlags.Public | BindingFlags.Static;
        Assert.Equal(true, functions!.GetMethod("LongBounds", flags)!.Invoke(null, [long.MinValue]));
        Assert.Equal(true, functions.GetMethod("LongBounds", flags)!.Invoke(null, [long.MaxValue]));
        Assert.Equal(true, functions.GetMethod("IntBounds", flags)!.Invoke(null, [int.MinValue]));
        Assert.Equal(true, functions.GetMethod("IntBounds", flags)!.Invoke(null, [int.MaxValue]));
        Assert.Equal(true, functions.GetMethod("Total", flags)!.Invoke(null, Array.Empty<object>()));
    }
}
