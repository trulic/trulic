using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.CoreIr;

/// <summary>The one traversal of the core IR: the direct children of each node kind, in evaluation order.</summary>
internal static class CoreWalk
{
    public static IEnumerable<CoreNode> DescendantsAndSelf(CoreNode node)
    {
        var pending = new Stack<CoreNode>();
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

    /// <summary>The id under which a run records the value of each parameter and each <c>let</c> of
    /// <paramref name="function"/>, inside a lambda too. The emitted C# and the evaluator both number them here.</summary>
    public static IReadOnlyDictionary<CoreLocal, int> BindingIdsOf(CoreFunction function)
    {
        var ids = new Dictionary<CoreLocal, int>(Analysis.RejectionSites.ReferenceComparer<CoreLocal>.Instance);
        foreach (var parameter in function.Parameters)
            ids[parameter] = ids.Count;
        if (function.Body is { } body)
            foreach (var let in DescendantsAndSelf(body).OfType<CoreLet>())
                ids[let.Local] = ids.Count;
        return ids;
    }

    public static IEnumerable<CoreNode> DescendantsAndSelf(CoreModule module) =>
        module.Declarations.SelectMany(DescendantsAndSelf);

    public static IEnumerable<CoreNode> Children(CoreNode node)
    {
        switch (node)
        {
            case CoreFunction function:
                foreach (var child in Concat(function.Checks)) yield return child;
                if (function.Body is not null) yield return function.Body;
                foreach (var child in Concat(function.Verify, function.Forall)) yield return child;
                break;
            case CoreTypeAlias alias:
                foreach (var child in Concat(alias.Checks, alias.Verify)) yield return child;
                break;
            case CoreConstant constant:
                yield return constant.Value;
                break;
            case CoreRecordDecl record:
                foreach (var child in Concat(record.Fields, record.Checks)) yield return child;
                if (record.Transitions is not null) yield return record.Transitions;
                foreach (var child in record.Examples) yield return child;
                break;
            case CoreUnion union:
                foreach (var child in union.Variants) yield return child;
                if (union.Transitions is not null) yield return union.Transitions;
                break;
            case CoreError error:
                foreach (var child in error.Variants) yield return child;
                break;
            case CoreEnum @enum:
                foreach (var child in @enum.Members) yield return child;
                break;
            case CoreTrait trait:
                foreach (var child in trait.Fields) yield return child;
                break;
            case CoreTag tag:
                foreach (var child in tag.Fields) yield return child;
                break;
            case CoreProjection projection:
                yield return projection.Init;
                foreach (var child in Concat(projection.Handlers, projection.Verify)) yield return child;
                break;
            case CoreProjectionHandler handler:
                yield return handler.Body;
                break;
            case CoreVariant variant:
                foreach (var child in variant.Fields) yield return child;
                break;
            case CoreField field:
                if (field.Default is not null) yield return field.Default;
                break;
            case CoreExample example:
                foreach (var child in example.Fields) yield return child;
                break;
            case CoreVerifyBlock verify:
                foreach (var child in verify.Rows) yield return child;
                break;
            case CoreVerifyRow row:
                foreach (var child in row.Inputs) yield return child;
                yield return row.Expectation;
                break;
            case CoreRowInput input:
                yield return input.Value;
                break;
            case CoreExpectation expectation:
                if (expectation.Value is not null) yield return expectation.Value;
                if (expectation.Law is not null) yield return expectation.Law;
                foreach (var child in expectation.Items ?? []) yield return child;
                if (expectation.Rejects is not null) yield return expectation.Rejects;
                foreach (var child in expectation.Emits ?? []) yield return child;
                break;
            case CoreExpectationItem item:
                if (item.Read is not null) yield return item.Read;
                if (item.Value is not null) yield return item.Value;
                if (item.Predicate is not null) yield return item.Predicate;
                break;
            case CoreForallBlock forall:
                if (forall.Where is not null) yield return forall.Where;
                foreach (var child in forall.Rows) yield return child;
                break;
            case CoreStateMachine machine:
                if (machine.Init is not null) yield return machine.Init;
                foreach (var child in Concat(machine.Operations, machine.Facts, machine.Never, machine.Verify, machine.Forall))
                    yield return child;
                break;
            case CoreInit init:
                if (init.Record is not null) yield return init.Record;
                break;
            case CoreOperation operation:
                if (operation.Delegation is not null) yield return operation.Delegation;
                foreach (var child in operation.Arms) yield return child;
                if (operation.OtherwiseRejects is not null) yield return operation.OtherwiseRejects;
                break;
            case CoreDelegation delegation:
                yield return delegation.Call;
                break;
            case CoreTransitionArm arm:
                yield return arm.Source;
                foreach (var child in arm.Bindings) yield return child;
                if (arm.Guard is not null) yield return arm.Guard;
                foreach (var child in arm.Checks) yield return child;
                yield return arm.NextState;
                foreach (var value in arm.Events) yield return value;
                break;
            case CoreFactDispatch dispatch:
                foreach (var child in dispatch.Handlers) yield return child;
                break;
            case CoreFactHandler handler:
                yield return handler.Head;
                foreach (var child in handler.Bindings) yield return child;
                yield return handler.Operation;
                break;
            case CoreBody body:
                yield return body.Block;
                break;
            case CoreCheck check:
                yield return check.Condition;
                yield return check.Rejects;
                break;
            case CoreLet let:
                yield return let.Value;
                break;
            case CoreReturn @return:
                yield return @return.Value;
                break;
            case CoreReject reject:
                yield return reject.Error;
                break;
            case CoreEmit emit:
                yield return emit.Event;
                break;
            case CoreIf @if:
                yield return @if.Condition;
                yield return @if.Then;
                if (@if.Else is not null) yield return @if.Else;
                break;
            case CoreExprStatement statement:
                yield return statement.Expression;
                break;
            case CoreMember member:
                yield return member.Object;
                break;
            case CoreIndex index:
                yield return index.Collection;
                yield return index.Index;
                break;
            case CoreBinary binary:
                yield return binary.Left;
                yield return binary.Right;
                break;
            case CoreUnary unary:
                yield return unary.Operand;
                break;
            case CoreRounding rounding:
                yield return rounding.Operand;
                if (rounding.Increment is not null) yield return rounding.Increment;
                break;
            case CoreConversion conversion:
                yield return conversion.Operand;
                break;
            case CoreLanding landing:
                yield return landing.Operand;
                break;
            case CoreAliasCreate create:
                yield return create.Argument;
                break;
            case CoreCall call:
                for (var i = 0; i < call.Arguments.Length; i++)
                    yield return call.Arguments[call.SlotAt(i)];
                break;
            case CoreIndirectCall call:
                yield return call.Callee;
                foreach (var child in call.Arguments) yield return child;
                break;
            case CoreIntrinsicCall call:
                foreach (var child in call.Arguments) yield return child;
                break;
            case CoreTransitionCall call:
                foreach (var child in call.Arguments) yield return child;
                break;
            case CoreCaseConstruct construct:
                foreach (var child in construct.Payload) yield return child;
                foreach (var child in construct.Items) yield return child;
                break;
            case CoreFieldValue field:
                yield return field.Value;
                break;
            case CoreRecord record:
                foreach (var child in record.Fields) yield return child;
                break;
            case CoreRecordUpdate update:
                yield return update.Receiver;
                foreach (var child in update.Updates) yield return child;
                break;
            case CoreListUpdate update:
                yield return update.List;
                yield return update.Index;
                yield return update.Value;
                break;
            case CoreMapUpdate update:
                yield return update.Map;
                yield return update.Key;
                yield return update.Value;
                break;
            case CoreMapEntry entry:
                yield return entry.Key;
                yield return entry.Value;
                break;
            case CoreMapLiteral map:
                foreach (var child in map.Entries) yield return child;
                break;
            case CoreSetLiteral set:
                foreach (var child in set.Elements) yield return child;
                break;
            case CoreListLiteral list:
                foreach (var child in list.Elements) yield return child;
                break;
            case CoreSome some:
                yield return some.Value;
                break;
            case CoreConditional conditional:
                yield return conditional.Condition;
                yield return conditional.Then;
                yield return conditional.Else;
                break;
            case CoreLambda lambda:
                yield return lambda.Body;
                break;
            case CoreBlock block:
                foreach (var child in block.Statements) yield return child;
                if (block.Result is not null) yield return block.Result;
                break;
            case CorePayload payload:
                yield return payload.Value;
                break;
            case CoreOptionValue option:
                yield return option.Option;
                break;
            case CoreResultValue result:
                yield return result.Result;
                break;
            case CoreResultError error:
                yield return error.Result;
                break;
            case CoreRejectionKind kind:
                yield return kind.Rejection;
                break;
            case CoreNarrowed narrowed:
                yield return narrowed.Value;
                break;
            case CoreDecision decision:
                foreach (var child in Concat(decision.Scrutinees, decision.Branches)) yield return child;
                break;
            case CoreScrutinee scrutinee:
                yield return scrutinee.Value;
                break;
            case CoreBranch branch:
                yield return branch.Test;
                foreach (var child in branch.Bindings) yield return child;
                if (branch.Guard is not null) yield return branch.Guard;
                yield return branch.Body;
                break;
            case CoreBinding binding:
                yield return binding.Value;
                break;
            case CoreUnresolved unresolved:
                foreach (var child in unresolved.Children) yield return child;
                break;
            case CoreAll all:
                foreach (var child in all.Tests) yield return child;
                break;
            case CoreCaseTest test:
                yield return test.Value;
                break;
            case CoreEnumTest test:
                yield return test.Value;
                break;
            case CoreOptionTest test:
                yield return test.Value;
                break;
            case CoreResultTest test:
                yield return test.Value;
                break;
            case CoreEqualsTest test:
                yield return test.Value;
                yield return test.Expected;
                break;
            case CoreCompareTest test:
                yield return test.Value;
                yield return test.Operand;
                break;
            case CoreTypeCaseTest test:
                yield return test.Value;
                break;
        }
    }

    private static IEnumerable<CoreNode> Concat(params IEnumerable<CoreNode>[] lists) => lists.SelectMany(list => list);
}
