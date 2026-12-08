using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal static class AstWalk
{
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
            case RoundedExpr rounded:
                yield return rounded.Operand;
                if (rounded.Increment is not null) yield return rounded.Increment;
                break;
            case WithExpr with:
                yield return with.Base;
                foreach (var a in with.Assignments) yield return a;
                break;
            case FieldAssignment field:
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
