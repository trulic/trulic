using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// #344 — `#line` source mapping. Emitted function bodies carry
/// <c>#line N "path"</c> directives back to the originating <c>.trulic</c>
/// statement, and compiler-synthesized scaffolding / instrumentation is
/// reset with <c>#line default</c> so it claims no source location.
/// </summary>
public class SourceMappingTests
{
    private static string Emit(string source, string? sourceFile)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<FunctionDecl>().Single();
        var inferredEmits = IntentInferrer.InferEmits(module);
        return FunctionEmitter.Emit(decl, inferredEmits: inferredEmits, sourceFile: sourceFile);
    }

    [Fact]
    public void NoSourceFile_EmitsNoLineDirectives()
    {
        var code = Emit("""
            module Test.F
            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """, sourceFile: null);

        Assert.DoesNotContain("#line", code);
    }

    [Fact]
    public void WithSourceFile_StatementsCarryLineDirectivesToTrulicSource()
    {
        // `let` on line 3, `return` (trailing) on line 4.
        var code = Emit("""
            module Test.F
            pure Add(a: Integer, b: Integer): Integer {
              let sum = a + b;
              return sum;
            }
            """, sourceFile: "Math.trulic");

        Assert.Contains("#line 3 \"Math.trulic\"", code);
        Assert.Contains("#line 4 \"Math.trulic\"", code);
        // The mapping precedes the user statement it maps to.
        var lineIdx = code.IndexOf("#line 3 \"Math.trulic\"", StringComparison.Ordinal);
        var stmtIdx = code.IndexOf("var sum", StringComparison.Ordinal);
        Assert.True(lineIdx >= 0 && lineIdx < stmtIdx);
    }

    [Fact]
    public void InjectedBranchInstrumentation_IsResetWithLineDefault()
    {
        // A function under verification gets RecordBranch instrumentation;
        // every synthetic call must be immediately preceded by `#line default`
        // (which resets diagnostics to the generated file — `#line hidden` would
        // leave the prior .trulic mapping active), with no real `#line N "file"`
        // directive sitting between the reset and the call.
        var code = Emit("""
            module Test.F
            pure Classify(n: Integer): Integer
              verify "smoke" {
                (1) == 1
              }
            {
              if (n > 0) {
                return n;
              }
              return 0;
            }
            """, sourceFile: "Classify.trulic");

        Assert.Contains("RecordBranch(", code);
        Assert.Contains("#line default", code);

        var idx = 0;
        var count = 0;
        while ((idx = code.IndexOf("VerificationContext.RecordBranch(", idx, StringComparison.Ordinal)) >= 0)
        {
            var precedingReset = code.LastIndexOf("#line default", idx, StringComparison.Ordinal);
            Assert.True(precedingReset >= 0, "RecordBranch not preceded by #line default");
            // No real `#line N "file"` directive leaked between the reset and the call.
            var between = code.Substring(precedingReset + "#line default".Length,
                idx - (precedingReset + "#line default".Length));
            Assert.DoesNotContain(".trulic\"", between);
            idx += 1;
            count++;
        }
        Assert.True(count > 0, "expected at least one RecordBranch instrumentation call");
    }

    [Fact]
    public void SyntheticNode_WithNonPositiveLine_EmitsNoLineDirective()
    {
        // A synthetic / desugared node can carry a default (0,0) location.
        // `#line 0` is invalid C#, so no directive must be emitted for it.
        ExpressionEmitter.SetSourceFile("x.trulic");
        try
        {
            var stmt = new ReturnStatement(
                new LiteralExpr(LiteralKind.Integer, "0", new SourceLocation(0, 0)),
                new SourceLocation(0, 0));
            var code = ExpressionEmitter.EmitStatement(stmt, "    ");

            Assert.DoesNotContain("#line 0", code);
            Assert.DoesNotContain("#line -", code);
            // No valid directive either — a line-0 node inherits the prevailing map.
            Assert.DoesNotContain("x.trulic", code);
        }
        finally
        {
            ExpressionEmitter.SetSourceFile(null);
        }
    }

    [Fact]
    public void Body_IsResealedWithLineDefault()
    {
        // Compiler scaffolding precedes the body and the body is resealed
        // afterward, so neither the method's opening plumbing nor its closing
        // brace inherits a user .trulic mapping.
        var code = Emit("""
            module Test.F
            pure Add(a: Integer, b: Integer): Integer {
              let sum = a + b;
              return sum;
            }
            """, sourceFile: "Math.trulic");

        Assert.Contains("#line default", code);
        var lastReset = code.LastIndexOf("#line default", StringComparison.Ordinal);
        var lastReal = code.LastIndexOf("#line 4 \"Math.trulic\"", StringComparison.Ordinal);
        Assert.True(lastReal >= 0, "expected a real #line directive for the return statement");
        Assert.True(lastReset > lastReal, "body not resealed with #line default after the last user statement");
    }
}
