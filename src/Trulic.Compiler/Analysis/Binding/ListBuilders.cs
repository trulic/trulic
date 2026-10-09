using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The values that build a list and take the list type of the slot they
/// fill: the <c>[...]</c> literal and <c>List.Repeat(item, count)</c>. The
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

    /// <summary>Whether a value builds a list: a list literal or a
    /// <c>List.Repeat</c>.</summary>
    public static bool Builds(AstNode node) => node is ListExpr || IsRepeat(node);

    /// <summary>The list builders a value's result is one of: the builder
    /// itself, or each result of an <c>if</c>, <c>match</c>, <c>table</c> or
    /// block it routes through (<see cref="ResultFlow.Leaves"/>). Empty for
    /// a value that builds no list on any path.</summary>
    public static IEnumerable<AstNode> Leaves(AstNode value) =>
        ResultFlow.Leaves(value).Where(Builds);
}
