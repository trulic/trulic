using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal enum RowSlotKind
{
    Parameter,

    Receiver,

    Capability,
}

internal sealed record RowSlot(
    AstNode Input,
    TypeRef? Declared,
    BoundType? Type,
    string Name,
    RowSlotKind Kind)
{
    public string SourceIn(string ownerPhrase) => SourceIn(Kind, Name, ownerPhrase);

    public static string SourceIn(RowSlotKind kind, string name, string ownerPhrase) => kind switch
    {
        RowSlotKind.Capability => $"capability '{name}' of {ownerPhrase}",
        RowSlotKind.Receiver => $"the receiver of {ownerPhrase}",
        _ => $"parameter '{name}' of {ownerPhrase}",
    };
}

internal sealed partial class Typer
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
        string declName, TransitionEntry? entry, TransitionsBlock transitions, int position)
    {
        var receivers = entry is { IsCreation: true } ? 0 : 1;
        if (position == 0 && receivers == 1)
            return (TypeRef.Simple(declName), declName, RowSlotKind.Receiver);
        if (entry is null)
            return null;
        var offset = position - receivers;
        if (offset < entry.Params.Count)
        {
            var param = entry.Params[offset];
            return (param.Type, param.Name, RowSlotKind.Parameter);
        }
        return CapabilityRowSlot(transitions.Capabilities, offset - entry.Params.Count);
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
        CallExpr head, string declName, TransitionsBlock transitions)
    {
        var entry = transitions.EntryCalledBy(head);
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
            if (PositionalRowSlot(declName, entry, transitions, position++) is var (type, name, kind))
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
