using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Reports <see cref="DiagnosticCodes.BodyEndsWithoutValue"/>: a function body
/// with a path that ends with no <c>return</c> and no <c>reject</c> (#1355).
/// <see cref="ExpressionEmitter.FallOff"/> owns the rule, and the statement
/// lowering reads it too, so the host never sees a body that this analyzer passed and
/// CS0161 refuses.
/// </summary>
internal static class FallOffAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            if (function.Body is not { } body
                || ExpressionEmitter.FallOff(body, analysis) is not { } point)
                continue;
            yield return new Diagnostic(
                DiagnosticCodes.BodyEndsWithoutValue,
                $"Function '{function.Name}' can end without a value: {Path(point, body)}.",
                DiagnosticSeverity.Error,
                function.Location)
            {
                Help = "end every path of the body with `return` or `reject`",
            };
        }
    }

    private static string Path(AstNode point, Block body) => point switch
    {
        IfStatement => $"the `if` at line {point.Location.Line} has no `else`, so the body ends when its condition is false",
        Block when ReferenceEquals(point, body) => "the body is empty",
        Block => $"the block at line {point.Location.Line} is empty",
        _ => $"the body ends after the statement at line {point.Location.Line}",
    };
}
