using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Compiler.Hir;

internal sealed partial class HirTyping
{
    internal static (TypeRef? Type, string Name, RowSlotKind Kind)? PositionalRowSlot(FunctionDecl fn, int position)
    {
        if (position < fn.Params.Count)
        {
            var param = fn.Params[position];
            return (param.Type, param.Name, RowSlotKind.Parameter);
        }
        return CapabilityRowSlot(fn.Capabilities, position - fn.Params.Count);
    }

    internal static (TypeRef? Type, string Name, RowSlotKind Kind)? PositionalRowSlot(
        string declName, TransitionEntry? entry, TransitionsBlock transitions, int position) =>
        PositionalRowSlot(declName, entry is { IsCreation: true }, entry?.Params, transitions.Capabilities, position);

    internal static (TypeRef? Type, string Name, RowSlotKind Kind)? PositionalRowSlot(
        string declName, bool isCreation, IReadOnlyList<ParamDecl>? parameters, IReadOnlyList<string> capabilities, int position)
    {
        var receivers = isCreation ? 0 : 1;
        if (position == 0 && receivers == 1)
            return (TypeRef.Simple(declName), declName, RowSlotKind.Receiver);
        if (parameters is null)
            return null;
        var offset = position - receivers;
        if (offset < parameters.Count)
        {
            var param = parameters[offset];
            return (param.Type, param.Name, RowSlotKind.Parameter);
        }
        return CapabilityRowSlot(capabilities, offset - parameters.Count);
    }

    internal static (string Name, RowSlotKind Kind)? PositionalRowSlot(
        string declName, bool isCreation, IReadOnlyList<string>? parameterNames, IReadOnlyList<string> capabilities, int position)
    {
        var receivers = isCreation ? 0 : 1;
        if (position == 0 && receivers == 1)
            return (declName, RowSlotKind.Receiver);
        if (parameterNames is null)
            return null;
        var offset = position - receivers;
        if (offset < parameterNames.Count)
            return (parameterNames[offset], RowSlotKind.Parameter);
        var capOffset = offset - parameterNames.Count;
        if (capOffset < 0 || capOffset >= capabilities.Count)
            return null;
        return (capabilities[capOffset], RowSlotKind.Capability);
    }

    private static (TypeRef? Type, string Name, RowSlotKind Kind)? CapabilityRowSlot(
        IReadOnlyList<string> capabilities, int offset)
    {
        if (offset < 0 || offset >= capabilities.Count)
            return null;
        var capability = capabilities[offset];
        return (Capabilities.DeclaredType(capability), capability, RowSlotKind.Capability);
    }

    private IEnumerable<(AstNode Argument, RowSlot Slot)> FunctionRowSlots(VerifyAssertion assertion, FunctionDecl fn)
    {
        var bound = new List<(int Order, AstNode Argument, RowSlot Slot)>();
        var occupied = new HashSet<int>();
        var position = 0;
        foreach (var input in assertion.Inputs)
        {
            if (input is FieldAssignment { Path: [var label] } named)
            {
                var parameterIndex = IndexOf(fn.Params, label);
                if (parameterIndex >= 0 && occupied.Add(parameterIndex))
                {
                    var parameter = fn.Params[parameterIndex];
                    bound.Add((parameterIndex, input,
                        Bound(named.Value, parameter.Type, parameter.Name, RowSlotKind.Parameter)));
                    continue;
                }

                var capabilityIndex = IndexOf(fn.Capabilities, label);
                var order = fn.Params.Count + capabilityIndex;
                if (capabilityIndex >= 0 && occupied.Add(order))
                    bound.Add((order, input,
                        Bound(named.Value, Capabilities.DeclaredType(label), label, RowSlotKind.Capability)));
                continue;
            }

            var positionalOrder = position++;
            if (!occupied.Add(positionalOrder))
                continue;
            if (PositionalRowSlot(fn, positionalOrder) is var (type, name, kind))
                bound.Add((positionalOrder, input, Bound(input, type, name, kind)));
        }

        bound.Sort((left, right) => left.Order.CompareTo(right.Order));
        foreach (var entry in bound)
            yield return (entry.Argument, entry.Slot);
    }

    private static int IndexOf(IReadOnlyList<ParamDecl> parameters, string name)
    {
        for (var i = 0; i < parameters.Count; i++)
            if (string.Equals(parameters[i].Name, name, System.StringComparison.Ordinal))
                return i;
        return -1;
    }

    private static int IndexOf(IReadOnlyList<string> names, string name)
    {
        for (var i = 0; i < names.Count; i++)
            if (string.Equals(names[i], name, System.StringComparison.Ordinal))
                return i;
        return -1;
    }

    private IEnumerable<(AstNode Argument, RowSlot Slot)> AliasRowSlots(VerifyAssertion assertion, TypeAliasDecl alias)
    {
        if (assertion.Inputs is [var input] && input is not FieldAssignment)
            yield return (input, Bound(input, alias.BaseType, "value", RowSlotKind.Parameter));
    }

    private IEnumerable<(AstNode Argument, RowSlot Slot)> TransitionRowSlots(
        CallExpr head, string declName, TransitionsBlock transitions, TransitionFold.Decoration? decoration = null)
    {
        bool isCreation;
        IReadOnlyList<ParamDecl>? parameters;
        IReadOnlyList<string> capabilities;
        if (decoration is { Refused: false })
        {
            var lent = decoration.EntryCalledBy(head);
            isCreation = false;
            parameters = lent?.Parameters;
            capabilities = decoration.CapabilitiesInForce;
        }
        else
        {
            var entry = transitions.EntryCalledBy(head);
            isCreation = entry is { IsCreation: true };
            parameters = entry?.Params;
            capabilities = transitions.Capabilities;
        }
        var position = 0;
        foreach (var argument in head.Arguments)
        {
            if (argument is FieldAssignment { Path: [var capability] } named)
            {
                yield return (argument, Bound(named.Value, Capabilities.DeclaredType(capability), capability, RowSlotKind.Capability));
                continue;
            }
            if (argument is FieldAssignment)
                continue;
            if (PositionalRowSlot(declName, isCreation, parameters, capabilities, position++) is var (type, name, kind))
                yield return (argument, Bound(argument, type, name, kind));
        }
    }

    private RowSlot Bound(AstNode input, TypeRef? declared, string name, RowSlotKind kind) =>
        new(input, declared, declared is null ? null : _analysis.BindType(declared), name, kind);

    private List<RowSlot> Row(VerifyAssertion assertion, IEnumerable<(AstNode Argument, RowSlot Slot)> slots)
    {
        var list = new List<(AstNode Argument, RowSlot Slot)>(slots);
        _typed.RecordRow(assertion, list);
        foreach (var (_, slot) in list)
            if (slot is { Declared: not null, Type: null })
                _undefinedSlots.Add(slot.Input);
        return list.ConvertAll(entry => entry.Slot).FindAll(slot => slot.Declared is not null);
    }
}
