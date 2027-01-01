using System.Collections.Generic;
using System.Collections.Immutable;

namespace Trulic.Compiler.Hir;

/// <summary>The one traversal of the typed IR: the direct children of each node kind, in written order.</summary>
internal static class HirWalk
{
    private static readonly BoundNode[] EmptyNodes = System.Array.Empty<BoundNode>();

    private sealed class WalkPool
    {
        public readonly (Stack<BoundNode> Pending, List<BoundNode> Scratch)[] Slots = new (Stack<BoundNode>, List<BoundNode>)[4];
        public int Count;
    }

    [System.ThreadStatic]
    private static WalkPool? _pool;

    private static (Stack<BoundNode> Pending, List<BoundNode> Scratch) Rent()
    {
        var pool = _pool;
        if (pool is not null && pool.Count > 0)
        {
            var item = pool.Slots[--pool.Count];
            pool.Slots[pool.Count] = default;
            return item;
        }
        return (new Stack<BoundNode>(16), new List<BoundNode>(8));
    }

    private static void Return(Stack<BoundNode> pending, List<BoundNode> scratch)
    {
        pending.Clear();
        scratch.Clear();
        var pool = _pool ??= new WalkPool();
        if (pool.Count < pool.Slots.Length)
            pool.Slots[pool.Count++] = (pending, scratch);
    }

    private static bool IsLeaf(BoundNode node) => node is
        BoundLiteral or BoundReference or BoundPath or BoundIt or BoundNone
        or BoundWildcardPattern or BoundEnumMember;

    public static IEnumerable<BoundNode> DescendantsAndSelf(BoundNode node)
    {
        if (IsLeaf(node))
            return [node];
        return DescendantsAndSelfCore(node);
    }

    private static IEnumerable<BoundNode> DescendantsAndSelfCore(BoundNode node)
    {
        var (pending, scratch) = Rent();
        try
        {
            pending.Push(node);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                yield return current;
                if (IsLeaf(current)) continue;
                scratch.Clear();
                AppendChildren(current, scratch);
                for (var i = scratch.Count - 1; i >= 0; i--)
                    pending.Push(scratch[i]);
            }
        }
        finally
        {
            Return(pending, scratch);
        }
    }

    public static IEnumerable<BoundNode> Children(BoundNode node)
    {
        if (IsLeaf(node))
            return EmptyNodes;
        var result = new List<BoundNode>(8);
        AppendChildren(node, result);
        return result.Count == 0 ? EmptyNodes : result;
    }

    public static void AppendChildren(BoundNode node, List<BoundNode> destination)
    {
        switch (node)
        {
            case BoundRecordDecl record:
                AddAll(record.Traits, destination);
                AddAll(record.Fields, destination);
                AddAll(record.Checks, destination);
                if (record.Transitions is not null) destination.Add(record.Transitions);
                AddAll(record.Examples, destination);
                AddAll(record.Tags, destination);
                AddAll(record.Implementations, destination);
                break;
            case BoundUnionDecl union:
                AddAll(union.Variants, destination);
                AddAll(union.TypeCases, destination);
                if (union.Transitions is not null) destination.Add(union.Transitions);
                break;
            case BoundErrorDecl error:
                AddAll(error.Variants, destination);
                break;
            case BoundEnumDecl @enum:
                AddAll(@enum.Members, destination);
                break;
            case BoundTypeAliasDecl alias:
                destination.Add(alias.Base);
                AddAll(alias.Checks, destination);
                AddAll(alias.Verify, destination);
                break;
            case BoundTraitDecl trait:
                AddAll(trait.Fields, destination);
                break;
            case BoundTagDecl tag:
                AddAll(tag.Fields, destination);
                break;
            case BoundConstDecl constant:
                destination.Add(constant.Type);
                AddAll(constant.Tags, destination);
                destination.Add(constant.Value);
                break;
            case BoundFunctionDecl function:
                AddAll(function.Parameters, destination);
                destination.Add(function.ReturnType);
                AddAll(function.Tags, destination);
                AddAll(function.ReturnTags, destination);
                AddAll(function.Rejects, destination);
                AddAll(function.Checks, destination);
                AddAll(function.Verify, destination);
                AddAll(function.Forall, destination);
                if (function.Body is not null) destination.Add(function.Body);
                break;
            case BoundProjectionDecl projection:
                destination.Add(projection.EventUnion);
                if (projection.Rejects is not null) destination.Add(projection.Rejects);
                destination.Add(projection.Init);
                AddAll(projection.Handlers, destination);
                AddAll(projection.Verify, destination);
                break;
            case BoundWhenHandler handler:
                destination.Add(handler.Body);
                break;
            case BoundField field:
                destination.Add(field.Type);
                AddAll(field.Tags, destination);
                if (field.Default is not null) destination.Add(field.Default);
                break;
            case BoundParameter parameter:
                destination.Add(parameter.Type);
                AddAll(parameter.Tags, destination);
                break;
            case BoundVariant variant:
                AddAll(variant.Fields, destination);
                break;
            case BoundTag tag:
                AddAll(tag.Arguments, destination);
                break;
            case BoundCheck check:
                destination.Add(check.Condition);
                destination.Add(check.Rejects);
                break;
            case BoundExample example:
                if (example.Type is not null) destination.Add(example.Type);
                AddAll(example.Fields, destination);
                break;
            case BoundVerify verify:
                AddAll(verify.Rows, destination);
                break;
            case BoundVerifyRow row:
                AddAll(row.Inputs, destination);
                destination.Add(row.Expectation);
                AddAll(row.Participants, destination);
                break;
            case BoundRowInput input:
                destination.Add(input.Value);
                break;
            case BoundExpectation expectation:
                if (expectation.Equality is not null) destination.Add(expectation.Equality);
                if (expectation.Law is not null) destination.Add(expectation.Law);
                if (expectation.PatternItems is { } items) AddAll(items, destination);
                if (expectation.Rejects is not null) destination.Add(expectation.Rejects);
                if (expectation.Emits is { } emits) AddAll(emits, destination);
                break;
            case BoundExpectationItem item:
                if (item.Field is not null) destination.Add(item.Field);
                if (item.Predicate is not null) destination.Add(item.Predicate);
                break;
            case BoundForall forall:
                AddAll(forall.Bindings, destination);
                if (forall.Where is not null) destination.Add(forall.Where);
                AddAll(forall.Rows, destination);
                break;
            case BoundTransitions transitions:
                if (transitions.InitRecord is { } initRecord) AddAll(initRecord, destination);
                AddAll(transitions.Entries, destination);
                AddAll(transitions.Never, destination);
                AddAll(transitions.Handles, destination);
                AddAll(transitions.Verify, destination);
                AddAll(transitions.Forall, destination);
                break;
            case BoundTransitionEntry entry:
                AddAll(entry.Parameters, destination);
                if (entry.HeadPattern is not null) destination.Add(entry.HeadPattern);
                AddAll(entry.Arrows, destination);
                if (entry.Clauses is not null) destination.Add(entry.Clauses);
                if (entry.OtherwiseRejects is not null) destination.Add(entry.OtherwiseRejects);
                break;
            case BoundTransitionArrow arrow:
                AddAll(arrow.SourcePatterns, destination);
                if (arrow.Guard is not null) destination.Add(arrow.Guard);
                if (arrow.Target is not null) destination.Add(arrow.Target);
                AddAll(arrow.Checks, destination);
                AddAll(arrow.Updates, destination);
                AddAll(arrow.Events, destination);
                break;
            case BoundHandlesGroup group:
                destination.Add(group.Union);
                AddAll(group.Facts, destination);
                break;
            case BoundLet let:
                if (let.Annotation is not null) destination.Add(let.Annotation);
                destination.Add(let.Value);
                break;
            case BoundReturn @return:
                destination.Add(@return.Value);
                break;
            case BoundReject reject:
                destination.Add(reject.Error);
                break;
            case BoundEmit emit:
                destination.Add(emit.Event);
                break;
            case BoundIf @if:
                destination.Add(@if.Condition);
                destination.Add(@if.Then);
                if (@if.Else is not null) destination.Add(@if.Else);
                break;
            case BoundExpressionStatement statement:
                destination.Add(statement.Expression);
                break;
            case BoundMemberAccess member:
                destination.Add(member.Object);
                break;
            case BoundBinary binary:
                destination.Add(binary.Left);
                destination.Add(binary.Right);
                break;
            case BoundUnary unary:
                destination.Add(unary.Operand);
                break;
            case BoundCall call:
                destination.Add(call.Callee);
                for (var i = 0; i < call.Arguments.Length; i++)
                    destination.Add(call.Arguments[call.SlotAt(i)]);
                break;
            case BoundIndex index:
                destination.Add(index.Collection);
                destination.Add(index.Index);
                break;
            case BoundFieldInit init:
                if (init.Key is not null) destination.Add(init.Key);
                destination.Add(init.Value);
                break;
            case BoundPathSegment segment:
                if (segment.Index is not null) destination.Add(segment.Index);
                break;
            case BoundIndexedFieldUpdate update:
                AddAll(update.Segments, destination);
                destination.Add(update.Value);
                break;
            case BoundWith with:
                destination.Add(with.Base);
                AddAll(with.Updates, destination);
                break;
            case BoundMatch match:
                destination.Add(match.Subject);
                AddAll(match.Arms, destination);
                break;
            case BoundMatchArm arm:
                destination.Add(arm.Pattern);
                if (arm.Guard is not null) destination.Add(arm.Guard);
                destination.Add(arm.Body);
                break;
            case BoundTable table:
                AddAll(table.Inputs, destination);
                AddAll(table.Rows, destination);
                break;
            case BoundTableRow row:
                AddAll(row.Patterns, destination);
                destination.Add(row.Result);
                break;
            case BoundRecord record:
                destination.Add(record.Written);
                AddAll(record.Fields, destination);
                AddAll(record.Items, destination);
                break;
            case BoundMap map:
                destination.Add(map.Written);
                AddAll(map.Entries, destination);
                break;
            case BoundSome some:
                destination.Add(some.Value);
                break;
            case BoundConditional conditional:
                destination.Add(conditional.Condition);
                destination.Add(conditional.Then);
                destination.Add(conditional.Else);
                break;
            case BoundSet set:
                destination.Add(set.Written);
                AddAll(set.Elements, destination);
                break;
            case BoundList list:
                AddAll(list.Elements, destination);
                break;
            case BoundLambda lambda:
                destination.Add(lambda.Body);
                break;
            case BoundRounded rounded:
                destination.Add(rounded.Operand);
                if (rounded.Increment is not null) destination.Add(rounded.Increment);
                break;
            case BoundBlock block:
                AddAll(block.Statements, destination);
                if (block.Result is not null) destination.Add(block.Result);
                break;
            case BoundConversion conversion:
                destination.Add(conversion.Operand);
                break;
            case BoundPresentRead read:
                destination.Add(read.Operand);
                break;
            case BoundLanding landing:
                destination.Add(landing.Operand);
                break;
            case BoundErrorExpr error:
                AddAll(error.Children, destination);
                break;
            case BoundAsPattern @as:
                destination.Add(@as.Inner);
                destination.Add(@as.Binder);
                break;
            case BoundVariantPattern variant:
                if (variant.Head is not null) destination.Add(variant.Head);
                AddAll(variant.Payload, destination);
                break;
            case BoundSomePattern some:
                destination.Add(some.Value);
                break;
            case BoundRecordPattern record:
                if (record.Head is not null) destination.Add(record.Head);
                AddAll(record.Fields, destination);
                break;
            case BoundRecordPatternField field:
                destination.Add(field.Pattern);
                break;
            case BoundComparisonPattern comparison:
                destination.Add(comparison.Subject);
                destination.Add(comparison.Positions.Length == 1 ? comparison.Positions[0].Pattern : comparison.Operand);
                break;
            case BoundTypeCasePattern typeCase:
                destination.Add(typeCase.CaseType);
                break;
            case BoundLiteralPattern literal:
                destination.Add(literal.Value);
                break;
            case BoundValuePattern value:
                destination.Add(value.Value);
                break;
        }
    }

    public static IEnumerable<BoundNode> EvaluatedDescendantsAndSelf(BoundNode node)
    {
        if (IsLeaf(node))
            return [node];
        return EvaluatedDescendantsAndSelfCore(node);
    }

    private static IEnumerable<BoundNode> EvaluatedDescendantsAndSelfCore(BoundNode node)
    {
        var (pending, scratch) = Rent();
        try
        {
            pending.Push(node);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                yield return current;
                if (IsLeaf(current)) continue;
                scratch.Clear();
                AppendEvaluatedChildren(current, scratch);
                for (var i = scratch.Count - 1; i >= 0; i--)
                    pending.Push(scratch[i]);
            }
        }
        finally
        {
            Return(pending, scratch);
        }
    }

    public static IEnumerable<BoundNode> EvaluatedChildren(BoundNode node)
    {
        if (IsLeaf(node))
            return EmptyNodes;
        var result = new List<BoundNode>(8);
        AppendEvaluatedChildren(node, result);
        return result.Count == 0 ? EmptyNodes : result;
    }

    public static void AppendEvaluatedChildren(BoundNode node, List<BoundNode> destination)
    {
        switch (node)
        {
            case BoundMatch match:
                destination.Add(match.Subject);
                for (var i = 0; i < match.Arms.Length; i++)
                {
                    var arm = match.Arms[i];
                    if (arm.Guard is not null) destination.Add(arm.Guard);
                    destination.Add(arm.Body);
                }
                break;
            case BoundTable table:
                AddAll(table.Inputs, destination);
                for (var i = 0; i < table.Rows.Length; i++)
                    destination.Add(table.Rows[i].Result);
                break;
            case BoundRecord record:
                AddAll(record.Fields, destination);
                AddAll(record.Items, destination);
                break;
            case BoundMap map:
                AddAll(map.Entries, destination);
                break;
            case BoundLet let:
                destination.Add(let.Value);
                break;
            case BoundPattern:
            case BoundTypeRef:
            case BoundTag:
                break;
            default:
                var start = destination.Count;
                AppendChildren(node, destination);
                for (var i = destination.Count - 1; i >= start; i--)
                {
                    if (destination[i] is BoundPattern or BoundTypeRef or BoundTag)
                        destination.RemoveAt(i);
                }
                break;
        }
    }

    private static void AddAll<T>(ImmutableArray<T> items, List<BoundNode> destination) where T : BoundNode
    {
        for (var i = 0; i < items.Length; i++)
            destination.Add(items[i]);
    }
}
