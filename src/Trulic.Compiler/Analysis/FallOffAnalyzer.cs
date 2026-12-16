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
        var lambdas = hir.Declarations.SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundLambda>()
            .Where(lambda => lambda.HasBlockBody).ToList();
        var inLambda = new HashSet<BoundNode>(
            lambdas.SelectMany(lambda => HirWalk.DescendantsAndSelf(lambda.Body)),
            RejectionSites.ReferenceComparer<BoundNode>.Instance);
        var judged = new HashSet<BoundNode>(RejectionSites.ReferenceComparer<BoundNode>.Instance);
        foreach (var lambda in lambdas)
        {
            if (HirBinder.Unwrap(lambda.Body) is not BoundBlock lambdaBody
                || BodyFlow.FallOff(lambdaBody, hir) is not { } open)
                continue;
            yield return new Diagnostic(
                DiagnosticCodes.BodyEndsWithoutValue,
                $"The lambda can end without a value: {Path(open, lambdaBody)}.",
                DiagnosticSeverity.Error,
                lambda.Location)
            {
                Help = "end every path of the lambda's body with `return`",
            };
        }
        foreach (var function in hir.Declarations.OfType<BoundFunctionDecl>())
        {
            if (function.Body is not { } body)
                continue;
            foreach (var unreachable in Unreachable($"Function '{function.Name}': the", body, hir, inLambda, judged))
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
        // A lambda outside a function body, such as one in a `verify` row.
        foreach (var lambda in lambdas)
        {
            foreach (var unreachable in Unreachable("The", lambda.Body, hir, inLambda, judged))
                yield return unreachable;
        }
    }

    /// <summary>The first statement of each block that follows a statement on which every path returns or rejects.</summary>
    private static IEnumerable<Diagnostic> Unreachable(
        string opening, BoundNode body, BoundModule hir, HashSet<BoundNode> inLambda, HashSet<BoundNode> judged)
    {
        foreach (var block in HirWalk.DescendantsAndSelf(body).OfType<BoundBlock>())
        {
            if (!judged.Add(block))
                continue;
            for (var i = 0; i + 1 < block.Statements.Length; i++)
            {
                if (BodyFlow.FallOff(block.Statements[i], hir) is not null)
                    continue;
                var exit = block.Statements[i];
                var dead = block.Statements[i + 1];
                yield return new Diagnostic(
                    DiagnosticCodes.UnreachableStatement,
                    $"{opening} statement at line {dead.Location.Line} is unreachable: "
                    + $"{Exits(exit, inLambda.Contains(block) ? "the lambda" : "the function")}.",
                    DiagnosticSeverity.Error,
                    dead.Location)
                {
                    Help = "remove it and the statements after it",
                };
                break;
            }
        }
    }

    private static string Exits(BoundNode statement, string owner) => statement switch
    {
        BoundReturn => $"the `return` at line {statement.Location.Line} leaves {owner}",
        BoundReject => $"the `reject` at line {statement.Location.Line} leaves {owner}",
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
