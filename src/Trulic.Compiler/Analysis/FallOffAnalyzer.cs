using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

internal static class FallOffAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis) =>
        Analyze(HirBinder.Bind([module])[0]);

    public static IEnumerable<Diagnostic> Analyze(BoundModule hir)
    {
        foreach (var function in hir.Declarations.OfType<BoundFunctionDecl>())
        {
            if (function.Body is not { } body
                || BodyFlow.FallOff(body, hir) is not { } point)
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

    private static string Path(BoundNode point, BoundBlock body) => point switch
    {
        BoundIf => $"the `if` at line {point.Location.Line} has no `else`, so the body ends when its condition is false",
        BoundBlock when ReferenceEquals(point, body) => "the body is empty",
        BoundBlock => $"the block at line {point.Location.Line} is empty",
        _ => $"the body ends after the statement at line {point.Location.Line}",
    };
}
