using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.Hir;

/// <summary>The one traversal of the typed IR: the direct children of each node kind, in written order.</summary>
internal static class HirWalk
{
    public static IEnumerable<BoundNode> DescendantsAndSelf(BoundNode node)
    {
        var pending = new Stack<BoundNode>();
        pending.Push(node);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            yield return current;
            var children = Children(current).ToList();
            for (var i = children.Count - 1; i >= 0; i--)
                pending.Push(children[i]);
        }
    }

    public static IEnumerable<BoundNode> Children(BoundNode node)
    {
        switch (node)
        {
            case BoundRecordDecl record:
                foreach (var child in Concat(record.Traits, record.Fields, record.Checks)) yield return child;
                if (record.Transitions is not null) yield return record.Transitions;
                foreach (var child in Concat(record.Examples, record.Tags, record.Implementations)) yield return child;
                break;
            case BoundUnionDecl union:
                foreach (var child in Concat(union.Variants, union.TypeCases)) yield return child;
                if (union.Transitions is not null) yield return union.Transitions;
                break;
            case BoundErrorDecl error:
                foreach (var child in error.Variants) yield return child;
                break;
            case BoundEnumDecl @enum:
                foreach (var child in @enum.Members) yield return child;
                break;
            case BoundTypeAliasDecl alias:
                yield return alias.Base;
                foreach (var child in Concat(alias.Checks, alias.Verify)) yield return child;
                break;
            case BoundTraitDecl trait:
                foreach (var child in trait.Fields) yield return child;
                break;
            case BoundTagDecl tag:
                foreach (var child in tag.Fields) yield return child;
                break;
            case BoundFunctionDecl function:
                foreach (var child in function.Parameters) yield return child;
                yield return function.ReturnType;
                foreach (var child in Concat(function.ReturnTags, function.Rejects, function.Checks, function.Verify, function.Forall))
                    yield return child;
                if (function.Body is not null) yield return function.Body;
                break;
            case BoundProjectionDecl projection:
                yield return projection.EventUnion;
                if (projection.Rejects is not null) yield return projection.Rejects;
                yield return projection.Init;
                foreach (var child in Concat(projection.Handlers, projection.Verify)) yield return child;
                break;
            case BoundWhenHandler handler:
                yield return handler.Body;
                break;
            case BoundField field:
                yield return field.Type;
                foreach (var child in field.Tags) yield return child;
                if (field.Default is not null) yield return field.Default;
                break;
            case BoundParameter parameter:
                yield return parameter.Type;
                foreach (var child in parameter.Tags) yield return child;
                break;
            case BoundVariant variant:
                foreach (var child in variant.Fields) yield return child;
                break;
            case BoundTag tag:
                foreach (var child in tag.Arguments) yield return child;
                break;
            case BoundCheck check:
                yield return check.Condition;
                yield return check.Rejects;
                break;
            case BoundExample example:
                if (example.Type is not null) yield return example.Type;
                foreach (var child in example.Fields) yield return child;
                break;
            case BoundVerify verify:
                foreach (var child in verify.Rows) yield return child;
                break;
            case BoundVerifyRow row:
                foreach (var child in row.Inputs) yield return child;
                yield return row.Expectation;
                break;
            case BoundRowInput input:
                yield return input.Value;
                break;
            case BoundExpectation expectation:
                if (expectation.Equality is not null) yield return expectation.Equality;
                foreach (var child in expectation.PatternItems ?? []) yield return child;
                if (expectation.Rejects is not null) yield return expectation.Rejects;
                foreach (var child in expectation.Emits ?? []) yield return child;
                foreach (var child in expectation.TaggedWith ?? []) yield return child;
                break;
            case BoundExpectationItem item:
                if (item.Field is not null) yield return item.Field;
                if (item.Predicate is not null) yield return item.Predicate;
                break;
            case BoundForall forall:
                foreach (var child in forall.Bindings) yield return child;
                if (forall.Where is not null) yield return forall.Where;
                foreach (var child in forall.Rows) yield return child;
                break;
            case BoundTransitions transitions:
                foreach (var child in transitions.InitRecord ?? []) yield return child;
                foreach (var child in Concat(transitions.Entries, transitions.Never, transitions.Handles, transitions.Verify, transitions.Forall))
                    yield return child;
                break;
            case BoundTransitionEntry entry:
                foreach (var child in entry.Parameters) yield return child;
                if (entry.HeadPattern is not null) yield return entry.HeadPattern;
                foreach (var child in entry.Arrows) yield return child;
                if (entry.Clauses is not null) yield return entry.Clauses;
                if (entry.OtherwiseRejects is not null) yield return entry.OtherwiseRejects;
                break;
            case BoundTransitionArrow arrow:
                foreach (var child in arrow.SourcePatterns) yield return child;
                if (arrow.Guard is not null) yield return arrow.Guard;
                if (arrow.Target is not null) yield return arrow.Target;
                foreach (var child in Concat(arrow.Checks, arrow.Updates)) yield return child;
                break;
            case BoundHandlesGroup group:
                yield return group.Union;
                foreach (var child in group.Facts) yield return child;
                break;
            case BoundLet let:
                if (let.Annotation is not null) yield return let.Annotation;
                yield return let.Value;
                break;
            case BoundReturn @return:
                yield return @return.Value;
                break;
            case BoundReject reject:
                yield return reject.Error;
                break;
            case BoundEmit emit:
                yield return emit.Event;
                break;
            case BoundIf @if:
                yield return @if.Condition;
                yield return @if.Then;
                if (@if.Else is not null) yield return @if.Else;
                break;
            case BoundExpressionStatement statement:
                yield return statement.Expression;
                break;
            case BoundMemberAccess member:
                yield return member.Object;
                break;
            case BoundBinary binary:
                yield return binary.Left;
                yield return binary.Right;
                break;
            case BoundUnary unary:
                yield return unary.Operand;
                break;
            case BoundCall call:
                yield return call.Callee;
                foreach (var child in call.Arguments) yield return child;
                break;
            case BoundIndex index:
                yield return index.Collection;
                yield return index.Index;
                break;
            case BoundFieldInit init:
                if (init.Key is not null) yield return init.Key;
                yield return init.Value;
                break;
            case BoundPathSegment segment:
                if (segment.Index is not null) yield return segment.Index;
                break;
            case BoundIndexedFieldUpdate update:
                foreach (var child in update.Segments) yield return child;
                yield return update.Value;
                break;
            case BoundWith with:
                yield return with.Base;
                foreach (var child in with.Updates) yield return child;
                break;
            case BoundMatch match:
                yield return match.Subject;
                foreach (var child in match.Arms) yield return child;
                break;
            case BoundMatchArm arm:
                yield return arm.Pattern;
                if (arm.Guard is not null) yield return arm.Guard;
                yield return arm.Body;
                break;
            case BoundTable table:
                foreach (var child in table.Inputs) yield return child;
                foreach (var child in table.Rows) yield return child;
                break;
            case BoundTableRow row:
                foreach (var child in row.Patterns) yield return child;
                yield return row.Result;
                break;
            case BoundRecord record:
                yield return record.Written;
                foreach (var child in record.Fields) yield return child;
                break;
            case BoundMap map:
                yield return map.Written;
                foreach (var child in map.Entries) yield return child;
                break;
            case BoundSome some:
                yield return some.Value;
                break;
            case BoundConditional conditional:
                yield return conditional.Condition;
                yield return conditional.Then;
                yield return conditional.Else;
                break;
            case BoundList list:
                foreach (var child in list.Elements) yield return child;
                break;
            case BoundLambda lambda:
                yield return lambda.Body;
                break;
            case BoundRounded rounded:
                yield return rounded.Operand;
                if (rounded.Increment is not null) yield return rounded.Increment;
                break;
            case BoundBlock block:
                foreach (var child in block.Statements) yield return child;
                if (block.Result is not null) yield return block.Result;
                break;
            case BoundConversion conversion:
                yield return conversion.Operand;
                break;
            case BoundPresentRead read:
                yield return read.Operand;
                break;
            case BoundLanding landing:
                yield return landing.Operand;
                break;
            case BoundErrorExpr error:
                foreach (var child in error.Children) yield return child;
                break;
            case BoundAsPattern @as:
                yield return @as.Inner;
                yield return @as.Binder;
                break;
            case BoundVariantPattern variant:
                if (variant.Head is not null) yield return variant.Head;
                foreach (var child in variant.Payload) yield return child;
                break;
            case BoundSomePattern some:
                yield return some.Value;
                break;
            case BoundRecordPattern record:
                if (record.Head is not null) yield return record.Head;
                foreach (var child in record.Fields) yield return child;
                break;
            case BoundRecordPatternField field:
                yield return field.Pattern;
                break;
            case BoundComparisonPattern comparison:
                yield return comparison.Subject;
                yield return comparison.Positions.Length == 1 ? comparison.Positions[0].Pattern : comparison.Operand;
                break;
            case BoundTypeCasePattern typeCase:
                yield return typeCase.CaseType;
                break;
            case BoundLiteralPattern literal:
                yield return literal.Value;
                break;
            case BoundValuePattern value:
                yield return value.Value;
                break;
        }
    }

    public static IEnumerable<BoundNode> EvaluatedDescendantsAndSelf(BoundNode node)
    {
        var pending = new Stack<BoundNode>();
        pending.Push(node);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            yield return current;
            var children = EvaluatedChildren(current).ToList();
            for (var i = children.Count - 1; i >= 0; i--)
                pending.Push(children[i]);
        }
    }

    public static IEnumerable<BoundNode> EvaluatedChildren(BoundNode node)
    {
        switch (node)
        {
            case BoundMatch match:
                yield return match.Subject;
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is not null) yield return arm.Guard;
                    yield return arm.Body;
                }
                break;
            case BoundTable table:
                foreach (var input in table.Inputs) yield return input;
                foreach (var row in table.Rows) yield return row.Result;
                break;
            case BoundRecord record:
                foreach (var field in record.Fields) yield return field;
                break;
            case BoundMap map:
                foreach (var entry in map.Entries) yield return entry;
                break;
            case BoundLet let:
                yield return let.Value;
                break;
            case BoundPattern:
            case BoundTypeRef:
            case BoundTag:
                break;
            default:
                foreach (var child in Children(node))
                    if (child is not (BoundPattern or BoundTypeRef or BoundTag))
                        yield return child;
                break;
        }
    }

    private static IEnumerable<BoundNode> Concat(params IEnumerable<BoundNode>[] lists) => lists.SelectMany(list => list);
}
