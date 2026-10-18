using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The result-flow walk: the expressions a value's result is one of. A value
/// that branches — an <c>if</c>, a <c>match</c>, a <c>table</c>, a block with
/// a trailing expression — produces whichever of its results the path takes,
/// and the emitter lowers each result where the value stands, so a consumer
/// that types a value by the slot it fills types each result by that slot.
/// One shared walk, so a node kind that gains a result position reaches every
/// slot consumer at once (docs/agents/compiler.md, "Expression binder").
/// </summary>
internal static class ResultFlow
{
    /// <summary>Whether a value branches: its result is one of several
    /// leaves rather than the value itself, through the <c>ExprStatement</c>
    /// an arm body is stored in. A consumer that types a value by its slot
    /// asks this and then types each of <see cref="Leaves"/>.</summary>
    public static bool Branches(AstNode value) => value switch
    {
        ExprStatement statement => Branches(statement.Expression),
        IfExpr or MatchExpr or TableExpr or Block => true,
        _ => false,
    };

    /// <summary>
    /// Every leaf a value's result flows from: each branch of an <c>if</c>,
    /// each arm body of a <c>match</c>, each row result of a <c>table</c>, the
    /// trailing expression of a block, through the <c>ExprStatement</c> an
    /// arm body is stored in. A value that does not branch is its own leaf; a
    /// block with no trailing expression has none.
    /// </summary>
    public static IEnumerable<AstNode> Leaves(AstNode value) => value switch
    {
        ExprStatement statement => Leaves(statement.Expression),
        IfExpr conditional => Leaves(conditional.ThenBranch).Concat(Leaves(conditional.ElseBranch)),
        MatchExpr match => match.Arms.SelectMany(arm => Leaves(arm.Body)),
        TableExpr table => table.Rows.SelectMany(row => Leaves(row.Result)),
        Block { TrailingExpr: { } trailing } => Leaves(trailing),
        Block => [],
        _ => [value],
    };
}
