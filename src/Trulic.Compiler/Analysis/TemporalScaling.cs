using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

public static class TemporalScaling
{
    private const string Shape =
        "System.TimeSpan.FromTicks(checked(({0}).Ticks * ({1})))";

    internal static IReadOnlyDictionary<TemporalMembers.Site, string> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var shapes = new Dictionary<TemporalMembers.Site, string>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsCandidate))
            {
                var binary = (BinaryExpr)site.Node;
                var (left, right) = ExpressionTypes.OperandBaseTypes(
                    binary, site.Scope, analysis);
                if (ExpressionTypes.ClassifyTemporalArithmetic("*", left, right)
                    is not { IsTemporal: true, Result: "Duration" })
                {
                    continue;
                }
                shapes[new TemporalMembers.Site(binary.Location, binary.End, 0)] =
                    left == "Duration" ? Shape : Swapped;
            }
        }
        return shapes;
    }

    private const string Swapped =
        "System.TimeSpan.FromTicks(checked(({1}).Ticks * ({0})))";

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr { Operator: "*" };
}
