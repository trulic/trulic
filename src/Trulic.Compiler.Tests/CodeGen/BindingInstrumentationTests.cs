using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// #344 — value-trace binding instrumentation. Functions under verification
/// emit <c>RecordBinding</c> calls (reset with <c>#line default</c>) for
/// their parameters and <c>let</c> bindings, so a failed entry can be re-run
/// to capture the values that explain the failure.
/// </summary>
public class BindingInstrumentationTests
{
    private static string Emit(string source, string? sourceFile = "T.trulic")
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<FunctionDecl>().Single();
        var inferredEmits = IntentInferrer.InferEmits(module);
        return FunctionEmitter.Emit(decl, inferredEmits: inferredEmits, sourceFile: sourceFile);
    }

    private static string EmitTyped(string source) =>
        string.Join("\n", CSharpEmitter.Emit(TrulicParser.Parse(source)).Select(output => output.SourceText));

    [Fact]
    public void VerifiedFunction_RecordsParametersThenLets_InOrder()
    {
        var code = EmitTyped("""
            module Test.F
            pure Add(a: Integer, b: Integer): Integer
              verify "smoke" {
                (1, 2) == 3
              }
            {
              let sum = a + b;
              return sum;
            }
            """);

        // Parameters get ids 0..n-1, then `let` bindings continue.
        Assert.Contains("VerificationContext.RecordBinding<long>(0, \"a\", a)", code);
        Assert.Contains("VerificationContext.RecordBinding<long>(1, \"b\", b)", code);
        Assert.Contains("VerificationContext.RecordBinding<long>(2, \"sum\", sum)", code);
    }

    [Fact]
    public void LetRecord_WithoutTheTypedTable_LeavesTheTypeToTheHost()
    {
        // A function emitted on its own has no typed table, so its `let` is
        // `var`; the record then names no type argument rather than `<var>`.
        var code = Emit("""
            module Test.F
            pure Add(a: Integer, b: Integer): Integer
              verify "smoke" {
                (1, 2) == 3
              }
            {
              let sum = a + b;
              return sum;
            }
            """);

        Assert.Contains("VerificationContext.RecordBinding(2, \"sum\", sum)", code);
        Assert.DoesNotContain("<var>", code);
    }

    [Fact]
    public void EveryBindingRecord_IsPrecededByLineDefault()
    {
        var code = Emit("""
            module Test.F
            pure Add(a: Integer, b: Integer): Integer
              verify "smoke" {
                (1, 2) == 3
              }
            {
              let sum = a + b;
              return sum;
            }
            """);

        var idx = 0;
        var count = 0;
        while ((idx = code.IndexOf("VerificationContext.RecordBinding", idx, StringComparison.Ordinal)) >= 0)
        {
            var precedingReset = code.LastIndexOf("#line default", idx, StringComparison.Ordinal);
            Assert.True(precedingReset >= 0, "RecordBinding not preceded by #line default");
            // No real `#line N "path"` directive leaked between the reset and the call.
            var between = code.Substring(precedingReset + "#line default".Length,
                idx - (precedingReset + "#line default".Length));
            Assert.DoesNotContain(".trulic\"", between);
            idx += 1;
            count++;
        }
        Assert.True(count >= 3, "expected param + let binding records");
    }

    [Fact]
    public void PiiTaggedParameter_UsesRecordBindingPii()
    {
        var code = Emit("""
            module Test.F
            tag PII propagates
            pure Echo(email: @PII String): String
              verify "smoke" {
                ("x") == "x"
              }
            {
              return email;
            }
            """);

        Assert.Contains("VerificationContext.RecordBindingPii<string>(0, \"email\", email)", code);
        Assert.DoesNotContain("RecordBinding<string>(0, \"email\"", code);
    }

    [Fact]
    public void UnverifiedFunction_EmitsNoBindingInstrumentation()
    {
        var code = Emit("""
            module Test.F
            pure Add(a: Integer, b: Integer): Integer {
              let sum = a + b;
              return sum;
            }
            """);

        Assert.DoesNotContain("RecordBinding", code);
    }
}
