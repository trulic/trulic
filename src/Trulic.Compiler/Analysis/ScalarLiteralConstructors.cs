using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class ScalarLiteralConstructors
{
    public static IReadOnlyCollection<string> Names { get; } =
        new HashSet<string>(
            HostTypeMapping.StringLiteralScalarNames,
            System.StringComparer.Ordinal);

    internal static (string TypeName, LiteralExpressionSyntax Literal)? Classify(
        CallExpressionSyntax call, ModuleAnalysis analysis)
    {
        if (call is null) return null;
        if (analysis is null) return null;
        if (call.Target is not NameExpressionSyntax { Name: { } headName }) return null;
        if (!Names.Contains(headName)) return null;
        if (call.Arguments.Count != 1) return null;
        if (analysis.DeclarationClaimsBuiltInName(headName)) return null;
        return call.Arguments[0] is LiteralExpressionSyntax { LiteralKind: LiteralKind.String } literal
            ? (headName, literal)
            : null;
    }

    public readonly record struct Spelling(string TypeName, LiteralExpressionSyntax Literal, CallExpressionSyntax Call);

    internal static IReadOnlyList<Spelling> Collect(ModuleDecl module, ModuleAnalysis analysis)
    {
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        if (roots.Count == 0) return [];

        var found = new List<Spelling>();
        var seen = new HashSet<SourceLocation>();
        foreach (var root in roots)
        {
            foreach (var node in Descendants(root.Node))
            {
                if (node is not CallExpressionSyntax call) continue;
                if (Classify(call, analysis) is not { } hit) continue;
                if (seen.Add(call.Location))
                    found.Add(new Spelling(hit.TypeName, hit.Literal, call));
            }
        }
        return found;
    }

    private static IEnumerable<SyntaxView> Descendants(SyntaxView root)
    {
        yield return root;
        foreach (var child in SyntaxWalk.Children(root))
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }
}
