using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// #344 — value-trace binding instrumentation. Functions under verification
/// emit <c>RecordBinding</c> calls (bracketed with <c>#line hidden</c>) for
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

    [Fact]
    public void VerifiedFunction_RecordsParametersThenLets_InOrder()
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

        // Parameters get ids 0..n-1, then `let` bindings continue.
        Assert.Contains("VerificationContext.RecordBinding(0, \"a\", a)", code);
        Assert.Contains("VerificationContext.RecordBinding(1, \"b\", b)", code);
        Assert.Contains("VerificationContext.RecordBinding(2, \"sum\", sum)", code);
    }

    [Fact]
    public void EveryBindingRecord_IsPrecededByLineHidden()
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
            var precedingHidden = code.LastIndexOf("#line hidden", idx, StringComparison.Ordinal);
            Assert.True(precedingHidden >= 0, "RecordBinding not preceded by #line hidden");
            // No real `#line N "path"` directive leaked between the hidden marker and the call.
            var between = code.Substring(precedingHidden + "#line hidden".Length,
                idx - (precedingHidden + "#line hidden".Length));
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

        Assert.Contains("VerificationContext.RecordBindingPii(0, \"email\", email)", code);
        Assert.DoesNotContain("RecordBinding(0, \"email\"", code);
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
