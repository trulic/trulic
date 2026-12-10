using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>The decisions about written expressions that the verification engine shares with the C# writer.</summary>
public static class ExpressionEmitter
{
    /// <summary>The leaves of a guard's <c>&amp;&amp;</c> and <c>||</c> spine, in written order: each a branch outcome
    /// the writer records.</summary>
    internal static List<AstNode> GuardLeaves(AstNode guard)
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

    internal static string TypeUnionValuePattern(UnionDecl union, string casePattern) =>
        ExpressionEmitSession.TypeUnionValuePattern(union, casePattern);
}
