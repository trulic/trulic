using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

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
