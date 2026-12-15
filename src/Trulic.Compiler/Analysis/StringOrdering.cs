using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class StringOrdering
{
    internal static IReadOnlyDictionary<TemporalMembers.Site, string> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var shapes = new Dictionary<TemporalMembers.Site, string>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in HirReader.After.Collect(root, analysis, IsCandidate))
            {
                var binary = (BinaryExpressionSyntax)site.Node;
                if (binary.Left is null || binary.Right is null
                    || !LowersToText(binary.Left, site.Scope, analysis)
                    || !LowersToText(binary.Right, site.Scope, analysis))
                {
                    continue;
                }
                shapes[new TemporalMembers.Site(binary.Location, binary.End, 0)] =
                    $"({CSharpSpelling.OrderingCall(null, "{0}", "{1}")} {binary.Operator} 0)";
            }
        }
        return shapes;
    }

    private static bool LowersToText(
        SyntaxView operand, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (operand is LiteralExpressionSyntax { LiteralKind: LiteralKind.String }) return true;
        if (HirReader.After.TypeNameOf(operand, scope, analysis) == "String") return true;

        var hops = 0;
        var node = operand;
        while (node is MemberAccessExpressionSyntax { MemberName: "Value", Object: { } obj })
        {
            var objectType = HirReader.After.TypeNameOf(obj, scope, analysis);
            if (objectType is not null && !analysis.IsAliasName(objectType)) break;
            node = obj;
            hops++;
        }
        if (hops == 0) return false;
        return HirReader.After.TypeNameOf(node, scope, analysis) is { } declared
            && analysis.IsAliasName(declared)
            && analysis.BaseTypeName(declared, hops) == "String";
    }

    private static bool IsCandidate(SyntaxView node) =>
        node is BinaryExpressionSyntax { Operator: "<" or "<=" or ">" or ">=" };
}
