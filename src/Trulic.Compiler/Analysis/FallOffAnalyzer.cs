using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class FallOffAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ParsedModule module, ModuleAnalysis analysis) =>
        Analyze(HirBinder.Bind([module])[0]);

    public static IEnumerable<Diagnostic> Analyze(BoundModule hir)
    {
        foreach (var function in hir.Declarations.OfType<BoundFunctionDecl>())
        {
            if (function.Body is not { } body)
                continue;
            foreach (var unreachable in Unreachable(function, body, hir))
                yield return unreachable;
            if (BodyFlow.FallOff(body, hir) is not { } point)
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

    /// <summary>The first statement of each block that follows a statement on which every path returns or rejects.</summary>
    private static IEnumerable<Diagnostic> Unreachable(BoundFunctionDecl function, BoundBlock body, BoundModule hir)
    {
        foreach (var block in HirWalk.DescendantsAndSelf(body).OfType<BoundBlock>())
        {
            for (var i = 0; i + 1 < block.Statements.Length; i++)
            {
                if (BodyFlow.FallOff(block.Statements[i], hir) is not null)
                    continue;
                var exit = block.Statements[i];
                var dead = block.Statements[i + 1];
                yield return new Diagnostic(
                    DiagnosticCodes.UnreachableStatement,
                    $"Function '{function.Name}': the statement at line {dead.Location.Line} is unreachable: "
                    + $"{Exits(exit)}.",
                    DiagnosticSeverity.Error,
                    dead.Location)
                {
                    Help = "remove it and the statements after it",
                };
                break;
            }
        }
    }

    private static string Exits(BoundNode statement) => statement switch
    {
        BoundReturn => $"the `return` at line {statement.Location.Line} leaves the function",
        BoundReject => $"the `reject` at line {statement.Location.Line} leaves the function",
        BoundIf => $"both branches of the `if` at line {statement.Location.Line} return or reject",
        _ => $"every arm of the `match` at line {statement.Location.Line} returns or rejects",
    };

    private static string Path(BoundNode point, BoundBlock body) => point switch
    {
        BoundIf => $"the `if` at line {point.Location.Line} has no `else`, so the body ends when its condition is false",
        BoundBlock when ReferenceEquals(point, body) => "the body is empty",
        BoundBlock => $"the block at line {point.Location.Line} is empty",
        _ => $"the body ends after the statement at line {point.Location.Line}",
    };
}
