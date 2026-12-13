using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class ScalarLiteralConstructors
{
    public static IReadOnlyCollection<string> Names { get; } =
        new HashSet<string>(
            HostTypeMapping.StringLiteralScalarNames,
            System.StringComparer.Ordinal);

    internal static (string TypeName, LiteralExpr Literal)? Classify(
        CallExpr call, ModuleAnalysis analysis)
    {
        if (call is null) return null;
        if (analysis is null) return null;
        if (call.Target is not IdentifierExpr head) return null;
        if (!Names.Contains(head.Name)) return null;
        if (call.Arguments.Count != 1) return null;
        if (analysis.DeclarationClaimsBuiltInName(head.Name)) return null;
        return call.Arguments[0] is LiteralExpr { Kind: LiteralKind.String } literal
            ? (head.Name, literal)
            : null;
    }

    public readonly record struct Spelling(string TypeName, LiteralExpr Literal, CallExpr Call);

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
                if (node is not CallExpr call) continue;
                if (Classify(call, analysis) is not { } hit) continue;
                if (seen.Add(call.Location))
                    found.Add(new Spelling(hit.TypeName, hit.Literal, call));
            }
        }
        return found;
    }

    private static IEnumerable<AstNode> Descendants(AstNode root)
    {
        yield return root;
        foreach (var child in AstWalk.Children(root))
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }
}
