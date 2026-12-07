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
    /// The lower-bound axis crosses exact minimum and adjacent literals, plus
    /// the maximum and a large Decimal literal.
    /// </summary>
    [Fact]
    public void RepresentableIntegerBoundariesAndLargeDecimals_CompileAndExecute()
    {
        var module = TrulicParser.Parse("""
            module Test.IntegerRange

            pure LongBounds(v: Integer): Boolean
              verify "minimum" { (-9223372036854775808) == true }
              verify "near minimum" { (-9223372036854775807) == false }
              verify "maximum" { (9223372036854775807) == true }
            {
              return v < -9223372036854775807 || v == 9223372036854775807;
            }

            pure DecimalRange(v: Decimal): Boolean
              verify "inside" { (1.0) == true }
            {
              return v < 79228162514264337593543950335.0;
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
        Assert.Equal(true, functions.GetMethod("Total", flags)!.Invoke(null, Array.Empty<object>()));
    }

    /// <summary>
    /// Both ends of the range reach a generic case payload by each route the
    /// range rule covers (#1536), and a literal past the range fills a wider
    /// <c>Decimal</c> payload. Each function reads its payload back.
    /// </summary>
    [Fact]
    public void RepresentableGenericPayloadLiterals_CompileAndExecute()
    {
        var module = TrulicParser.Parse("""
            module Test.GenericPayloadRange

            union Box<T> { Full(V: T) }

            private pure Read(b: Box<Integer>): Integer { return match b { Box.Full(v) => v }; }
            private pure ReadDecimal(b: Box<Decimal>): Decimal { return match b { Box.Full(v) => v }; }

            private pure Explicit(): Integer { return Read(Box<Integer>.Full(9223372036854775807)); }
            private pure Context(): Integer { let b: Box<Integer> = Box.Full(-9223372036854775808); return Read(b); }
            private pure Make(): Box<Integer> { return Box.Full(9223372036854775807); }
            private pure Returned(): Integer { return Read(Make()); }
            private pure Inferred(): Integer { let b = Box.Full(-9223372036854775808); return Read(b); }
            private pure NamedContext(): Integer { let b: Box<Integer> = Box.Full { V: -9223372036854775808 }; return Read(b); }
            private pure NamedInferred(): Integer { let b = Box.Full { V: 9223372036854775807 }; return Read(b); }
            private pure Wider(): Decimal { return ReadDecimal(Box<Decimal>.Full(9223372036854775808)); }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        Assert.True(diagnostics.Count == 0, string.Join(Environment.NewLine, diagnostics.Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message}")));

        var compilation = CSharpCompilation.Create(
            "GenericPayloadRange_" + Guid.NewGuid().ToString("N"),
            CSharpEmitter.Emit(module).Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success,
            string.Join(Environment.NewLine, result.Diagnostics
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));

        var functions = Assembly.Load(stream.ToArray()).GetType("Test.GenericPayloadRange.GenericPayloadRangeFunctions")!;
        object? Run(string name) => functions.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, []);
        Assert.Equal(
            [long.MaxValue, long.MinValue, long.MaxValue, long.MinValue, long.MinValue, long.MaxValue, 9223372036854775808m],
            new[] { "Explicit", "Context", "Returned", "Inferred", "NamedContext", "NamedInferred", "Wider" }.Select(Run));
    }
}
