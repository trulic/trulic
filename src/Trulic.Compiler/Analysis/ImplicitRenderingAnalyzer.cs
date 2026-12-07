using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class ImplicitRenderingAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        if (roots.Count == 0)
            return diagnostics;

        foreach (var root in roots)
        {
            foreach (var site in BoundSites.Collect(root, analysis, static n => n is BinaryExpr { Operator: "+" }))
            {
                if (site.Node is BinaryExpr concat)
                    Check(concat, site, analysis, diagnostics);
            }
        }

        return diagnostics;
    }

    private static void Check(
        BinaryExpr node,
        BoundSite site,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var left = ExpressionTypes.ArithmeticOperand(node.Left, site, analysis);
        var right = ExpressionTypes.ArithmeticOperand(node.Right, site, analysis);
        if (left is null || right is null)
            return;

        var leftIsText = string.Equals(left, "String", System.StringComparison.Ordinal);
        var rightIsText = string.Equals(right, "String", System.StringComparison.Ordinal);
        if (leftIsText == rightIsText)
            return;

        var rendered = leftIsText ? right : left;
        var operation = MapEntry.DescribeName(rendered) is { } entry
            ? $"`+` over a `String` and {entry} renders it"
            : $"`String + {rendered}` renders the `{rendered}`";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ImplicitRendering,
            $"{operation} with a format the domain never chose. " +
            "The emitted concatenation calls the host's `ToString()` under the ambient culture, so " +
            "one value produces different text on different machines. Concatenate `String` with " +
            "`String`, and state the format where the text is built.",
            DiagnosticSeverity.Error,
            node.Location));
    }
}
