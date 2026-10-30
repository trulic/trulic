using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A body call's arguments must be coerced to the callee's DECLARED parameter
/// types, exactly as a verify row's inputs already are (#665 item 8 fallout).
/// <para>
/// <c>EmitList</c> pins an untargeted all-integer-literal list to
/// <c>TrulicList.Of&lt;long&gt;(…)</c> — right for every <c>Integer</c>
/// position, and wrong for a call handing that literal to a
/// <c>List&lt;Decimal&gt;</c> parameter: <c>EmitCall</c> emitted arguments
/// through the untargeted <c>Emit</c>, so <c>Count([1, 2])</c> against
/// <c>Count(xs: List&lt;Decimal&gt;)</c> produced <c>TrulicList&lt;long&gt;</c>
/// against <c>TrulicList&lt;decimal&gt;</c> — CS1503 on an analysis-clean
/// program. (The first case found was a narrower whole-number width, which
/// the language no longer has, #1246.) The fix routes call arguments through the
/// SAME <c>EmitCoerced</c> targeted path the verify-row inputs and construct
/// fields use, with the callee's declared parameter type as the target.
/// </para>
/// </summary>
public class CallArgumentCoercionE2ETests
{
    [Fact]
    public void BodyCall_IntegerLiteralList_AgainstIntegerListParameter_CompilesAndExecutes()
    {
        // The regression: [1, 2] in a BODY call. The same literal in the verify
        // row is targeted (EmitCoerced against the declared parameter) and
        // always worked; the body-call spelling is the untargeted position.
        var result = ExecuteTotal("""
            module Test.CallWidth

            pure Count(xs: List<Integer>): Integer
              verify "counts" {
                ([1, 2]) == 2
              }
            {
              return xs.Length;
            }

            pure Total(): Integer
              verify "total" {
                () == 2
              }
            {
              return Count([1, 2]);
            }
            """, "Test.CallWidth.CallWidthFunctions");

        Assert.Equal(2L, (long)result);
    }

    [Fact]
    public void BodyCall_IntegerLiteralList_AgainstDecimalListParameter_CompilesAndExecutes()
    {
        // The sibling width: [1, 2] against List<Decimal> was broken BEFORE the
        // long pin too (Of(1, 2) inferred TrulicList<int>); the declared-type
        // coercion covers every width the parameter can spell, not just the
        // one the pin regressed.
        var result = ExecuteTotal("""
            module Test.CallWidthDec

            pure Count(xs: List<Decimal>): Integer
              verify "counts" {
                ([1, 2]) == 2
              }
            {
              return xs.Length;
            }

            pure Total(): Integer
              verify "total" {
                () == 2
              }
            {
              return Count([1, 2]);
            }
            """, "Test.CallWidthDec.CallWidthDecFunctions");

        Assert.Equal(2L, (long)result);
    }

    [Fact]
    public void BodyCall_IntegerLiteralList_AgainstIntegerListParameter_StillCompilesAndExecutes()
    {
        // The case the pin was added FOR must stay fixed: an Integer-element
        // parameter takes the long-pinned literal unchanged.
        var result = ExecuteTotal("""
            module Test.CallWidthLong

            pure Count(xs: List<Integer>): Integer
              verify "counts" {
                ([1, 2]) == 2
              }
            {
              return xs.Length;
            }

            pure Total(): Integer
              verify "total" {
                () == 2
              }
            {
              return Count([1, 2]);
            }
            """, "Test.CallWidthLong.CallWidthLongFunctions");

        Assert.Equal(2L, (long)result);
    }

    private static object ExecuteTotal(string source, string functionsTypeName)
    {
        var module = TrulicParser.Parse(source);

        // The claim is "analysis-clean program", so pin the premise before
        // asserting anything about the emit.
        var analysis = SemanticAnalyzer.Analyze([module]);
        var analysisErrors = analysis.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "CallArgCoercion_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var functionsType = assembly.GetType(functionsTypeName);
        Assert.NotNull(functionsType);
        var total = functionsType!.GetMethod("Total", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(total);
        var result = total!.Invoke(null, Array.Empty<object>());
        Assert.NotNull(result);
        return result!;
    }
}
