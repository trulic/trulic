using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The values that build a list and take the list type of the slot they
/// fill: the <c>[...]</c> literal, <c>List.Repeat(item, count)</c>, and an
/// <c>add</c> onto either. The
/// emitter writes such a value at its slot's element type, so a consumer
/// that types a value by its slot checks the elements such a value holds
/// against that element. One shared owner, so a builder that gains a slot
/// reaches the analyzer and the emitter at once (docs/agents/compiler.md,
/// "Expression binder").
/// </summary>
internal static class ListBuilders
{
    /// <summary>Whether a value is the <c>List.Repeat(item, count)</c> call
    /// by shape: two arguments under the qualified name. Whether the name
    /// is the built-in itself is the caller's question.</summary>
    public static bool IsRepeat(AstNode node) =>
        node is CallExpr { Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] }, Arguments.Count: 2 };

    /// <summary>The receiver and the item of <c>builder.add(item)</c> whose
    /// receiver builds a list on some result path (<see cref="Leaves"/>, so
    /// an <c>if</c> or <c>match</c> of list literals counts, as it does for
    /// the emitter), so the added item takes the slot's element as the
    /// receiver's elements do; else null.</summary>
    public static (AstNode Receiver, AstNode Item)? AddedTo(AstNode node) =>
        node is CallExpr
        {
            Target: MemberAccessExpr { Object: var receiver, MemberName: "add" },
            Arguments: [var item],
        }
        && Leaves(receiver).Any()
            ? (receiver, item)
            : null;

    /// <summary>Whether a value builds a list: a list literal, a
    /// <c>List.Repeat</c>, or an <c>add</c> onto either.</summary>
    public static bool Builds(AstNode node) => node is ListExpr || IsRepeat(node) || AddedTo(node) is not null;

    /// <summary>The list builders a value's result is one of: the builder
    /// itself, or each result of an <c>if</c>, <c>match</c>, <c>table</c> or
    /// block it routes through (<see cref="ResultFlow.Leaves"/>). Empty for
    /// a value that builds no list on any path.</summary>
    public static IEnumerable<AstNode> Leaves(AstNode value) =>
        ResultFlow.Leaves(value).Where(Builds);

    /// <summary>Whether every result of a value is an empty <c>[]</c>: a list
    /// that holds nothing and that no element of its own types.</summary>
    public static bool AlwaysEmpty(AstNode value) =>
        ResultFlow.Leaves(value).ToList() is { Count: > 0 } leaves
        && leaves.All(leaf => leaf is ListExpr { Elements.Count: 0 });
}
