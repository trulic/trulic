using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Immediate AST children of a node — the traversal surface analyzers recurse
/// over to find nested expressions/statements without each re-deriving the
/// child shape of every node kind. Shared by <see cref="CallGraph"/>'s
/// construction-edge walk and <see cref="IntegerRangeAnalyzer"/>'s
/// comparison walk so a new expression form is covered by both once it is
/// added here.
/// </summary>
internal static class AstWalk
{
    /// <summary>
    /// <see cref="Children"/> minus the PATTERN positions — the children a
    /// consumer that reasons about <em>evaluated</em> code should descend into.
    /// <para>
    /// A pattern is syntactically an expression and semantically a binder:
    /// `Ready(v) =&gt;` parses as a <see cref="CallExpr"/> over
    /// <c>IdentifierExpr("Ready")</c>, identical to a call. A call-graph walk
    /// that descends into it reports an edge to whatever function shares the
    /// variant's name, which is the round-23 defect (an unrelated emitting
    /// `Ready` changing an unrelated function's emitted signature) arriving
    /// through the traversal rather than through the classifier.
    /// </para>
    /// <para>
    /// Only <see cref="MatchExpr"/> and <see cref="TableExpr"/> hold pattern
    /// edges; every other node falls through to <see cref="Children"/>, so a
    /// new node kind is inherited here the moment it is added there. The
    /// AST-derived half of that claim is gated by
    /// <c>BindingWalkConvergenceTests.EveryPatternEdge_IsExcludedFromTheEvaluatedWalk</c>.
    /// </para>
    /// </summary>
    public static IEnumerable<AstNode> EvaluatedChildren(AstNode node)
    {
        switch (node)
        {
            case MatchExpr match:
                yield return match.Subject;
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is not null) yield return arm.Guard;
                    yield return arm.Body;
                }
                break;
            case TableExpr table:
                foreach (var v in table.InputVars) yield return v;
                foreach (var row in table.Rows) yield return row.Result;
                break;
            default:
                foreach (var child in Children(node)) yield return child;
                break;
        }
    }

    /// <summary>
    /// <see cref="EvaluatedChildren"/>, each edge flagged CONDITIONAL when the
    /// child is evaluated only on some paths: an if-expression branch, a
    /// match-expression arm body or guard, the right operand of
    /// <c>&amp;&amp;</c> / <c>||</c>, a lambda body, a decision-table row.
    /// <para>
    /// The one list of such positions (#694). The call-site lowering
    /// (<c>ExpressionEmitter.EmitHoistPrelude</c>) hoists an effectful call
    /// ahead of its statement only from an unconditional edge, and
    /// <see cref="TypeChecker"/> refuses one under a conditional edge
    /// (<see cref="Diagnostics.DiagnosticCodes.EffectfulCallInConditionalPosition"/>),
    /// so the two cannot disagree about a position. The statement forms of
    /// <c>if</c> and <c>match</c> are not here: their blocks are statement
    /// contexts of their own.
    /// </para>
    /// </summary>
    public static IEnumerable<(AstNode Child, bool Conditional)> ConditionalEdges(AstNode node)
    {
        switch (node)
        {
            case IfExpr ife:
                yield return (ife.Condition, false);
                yield return (ife.ThenBranch, true);
                yield return (ife.ElseBranch, true);
                break;
            case MatchExpr match:
                yield return (match.Subject, false);
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is not null) yield return (arm.Guard, true);
                    yield return (arm.Body, true);
                }
                break;
            case BinaryExpr { Operator: "&&" or "||" } chain:
                yield return (chain.Left, false);
                yield return (chain.Right, true);
                break;
            case LambdaExpr lambda:
                yield return (lambda.Body, true);
                break;
            case TableExpr table:
                foreach (var input in table.InputVars) yield return (input, false);
                foreach (var row in table.Rows) yield return (row.Result, true);
                break;
            default:
                foreach (var child in EvaluatedChildren(node))
                    yield return (child, false);
                break;
        }
    }

    /// <summary>
    /// The complement of <see cref="EvaluatedChildren"/>: the PATTERN edges,
    /// and nothing else. Together the two partition <see cref="Children"/>.
    /// <para>
    /// A consumer that must answer for a pattern position asks here rather
    /// than re-deriving which node kinds carry one — the same two, gated by
    /// <c>BindingWalkConvergenceTests.EveryPatternEdge_IsExcludedFromTheEvaluatedWalk</c>.
    /// </para>
    /// </summary>
    public static IEnumerable<AstNode> PatternChildren(AstNode node)
    {
        switch (node)
        {
            case MatchExpr match:
                foreach (var arm in match.Arms) yield return arm.Pattern;
                break;
            case TableExpr table:
                foreach (var row in table.Rows)
                    foreach (var pattern in row.Patterns)
                        yield return pattern;
                break;
        }
    }

    public static IEnumerable<AstNode> Children(AstNode node)
    {
        switch (node)
        {
            case Block block:
                foreach (var s in block.Statements) yield return s;
                if (block.TrailingExpr is not null) yield return block.TrailingExpr;
                break;
            case ExprStatement expr: yield return expr.Expression; break;
            case ReturnStatement ret: yield return ret.Value; break;
            case LetStatement let: yield return let.Value; break;
            case IfStatement ifs:
                yield return ifs.Condition;
                yield return ifs.ThenBlock;
                if (ifs.ElseBlock is not null) yield return ifs.ElseBlock;
                break;
            case MemberAccessExpr member: yield return member.Object; break;
            case BinaryExpr bin: yield return bin.Left; yield return bin.Right; break;
            case UnaryExpr una: yield return una.Operand; break;
            case IfExpr ife:
                yield return ife.Condition; yield return ife.ThenBranch; yield return ife.ElseBranch;
                break;
            case IndexExpr idx: yield return idx.Collection; yield return idx.Index; break;
            case ListExpr list:
                foreach (var e in list.Elements) yield return e;
                break;
            case TableExpr table:
                foreach (var v in table.InputVars) yield return v;
                foreach (var row in table.Rows)
                {
                    foreach (var p in row.Patterns) yield return p;
                    yield return row.Result;
                }
                break;
            case SomeExpr some: yield return some.Value; break;
            case BindingPattern binding:
                yield return binding.Case;
                yield return binding.Name;
                break;
            // The `by <increment>` grid is a child like any other. Today
            // `ParseRoundingIncrement` admits only a numeric literal, so
            // descending finds nothing — but the walkers own the SHAPE of the
            // node, not the parser's current restriction on it, and the two
            // rewriting walkers (SelfFieldNormalizer, MatchBindingShadowRenamer)
            // already descend here. Omitting it made this the one edge an
            // emitter lowers (`ExpressionEmitter.EmitRounded` calls
            // `Emit(rounded.Increment)`) that no binder walk reached.
            case RoundedExpr rounded:
                yield return rounded.Operand;
                if (rounded.Increment is not null) yield return rounded.Increment;
                break;
            case WithExpr with:
                yield return with.Base;
                foreach (var a in with.Assignments) yield return a;
                break;
            case FieldAssignment field:
                // A map entry's key is lowered, so it is a child. Without
                // this edge every binder and the emits walk are blind to it
                // (#729). The parser admits four literal kinds there.
                if (field.Key is not null) yield return field.Key;
                yield return field.Value;
                break;
            case IndexedFieldAssignment indexed:
                foreach (var seg in indexed.Segments)
                    if (seg.Index is not null) yield return seg.Index;
                yield return indexed.Value;
                break;
            case CallExpr call:
                yield return call.Target;
                foreach (var arg in call.Arguments) yield return arg;
                break;
            case ConstructExpr ctor:
                foreach (var a in ctor.Assignments) yield return a;
                break;
            case EmitStatement emit: yield return emit.Event; break;
            case RejectStatement rej: yield return rej.Error; break;
            case MatchExpr match:
                yield return match.Subject;
                foreach (var arm in match.Arms)
                {
                    yield return arm.Pattern;
                    if (arm.Guard is not null) yield return arm.Guard;
                    yield return arm.Body;
                }
                break;
            case LambdaExpr lambda: yield return lambda.Body; break;
        }
    }
}
