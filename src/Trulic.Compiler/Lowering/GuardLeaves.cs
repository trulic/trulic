using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Lowering;

/// <summary>The leaves of a guard's <c>&amp;&amp;</c> and <c>||</c> spine, in written order. Each leaf is a branch
/// site's pair of outcomes (false, then true), the coverage table records it by, and the verification rules read.</summary>
internal static class GuardLeaves
{
    public static List<AstNode> Of(AstNode guard)
    {
        var leaves = new List<AstNode>();
        Collect(guard, leaves);
        return leaves;

        static void Collect(AstNode node, List<AstNode> leaves)
        {
            if (node is BinaryExpr { Operator: "&&" or "||" } binary)
            {
                Collect(binary.Left, leaves);
                Collect(binary.Right, leaves);
                return;
            }
            leaves.Add(node);
        }
    }

    /// <summary>As <see cref="Of(AstNode)"/>, for a guard of the typed IR: each leaf keeps the slot it fills.</summary>
    public static List<BoundExpr> Of(BoundExpr guard)
    {
        var leaves = new List<BoundExpr>();
        Collect(guard, leaves);
        return leaves;

        static void Collect(BoundExpr node, List<BoundExpr> leaves)
        {
            if (HirBinder.Unwrap(node) is BoundBinary { Operator: "&&" or "||" } binary)
            {
                Collect(binary.Left, leaves);
                Collect(binary.Right, leaves);
                return;
            }
            leaves.Add(node);
        }
    }

    public static List<CoreExpr> Of(CoreExpr guard)
    {
        var leaves = new List<CoreExpr>();
        Collect(guard, leaves);
        return leaves;

        static void Collect(CoreExpr node, List<CoreExpr> leaves)
        {
            if (node is CoreBinary { Operator: CoreBinaryOperator.And or CoreBinaryOperator.Or } chain)
            {
                Collect(chain.Left, leaves);
                Collect(chain.Right, leaves);
                return;
            }
            leaves.Add(node);
        }
    }
}
