using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal static class ListBuilders
{
    public static bool IsRepeat(AstNode node) =>
        node is CallExpr { Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] }, Arguments.Count: 2 };

    public static (AstNode Receiver, AstNode Item)? AddedTo(AstNode node) =>
        node is CallExpr
        {
            Target: MemberAccessExpr { Object: var receiver, MemberName: "add" },
            Arguments: [var item],
        }
        && Leaves(receiver).Any()
            ? (receiver, item)
            : null;

    public static bool Builds(AstNode node) => node is ListExpr || IsRepeat(node) || AddedTo(node) is not null;

    public static IEnumerable<AstNode> Leaves(AstNode value) =>
        ResultFlow.Leaves(value).Where(Builds);

    public static bool AlwaysEmpty(AstNode value) =>
        ResultFlow.Leaves(value).ToList() is { Count: > 0 } leaves
        && leaves.All(leaf => leaf is ListExpr { Elements.Count: 0 });
}
