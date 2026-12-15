using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal static class ListBuilders
{
    public static bool IsRepeat(SyntaxView node) =>
        node is CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts: ["List", "Repeat"] }, Arguments.Count: 2 };

    public static (SyntaxView Receiver, SyntaxView Item)? AddedTo(SyntaxView node) =>
        node is CallExpressionSyntax
        {
            Target: MemberAccessExpressionSyntax { Object: { } receiver, MemberName: "add" },
            Arguments: [var item],
        }
        && Leaves(receiver).Any()
            ? (receiver, item)
            : null;

    public static bool Builds(SyntaxView node) => node is ListExpressionSyntax || IsRepeat(node) || AddedTo(node) is not null;

    public static IEnumerable<SyntaxView> Leaves(SyntaxView value) =>
        ResultFlow.Leaves(value).Where(Builds);

    public static bool AlwaysEmpty(SyntaxView value) =>
        ResultFlow.Leaves(value).ToList() is { Count: > 0 } leaves
        && leaves.All(leaf => leaf is ListExpressionSyntax { Elements.Count: 0 });
}
