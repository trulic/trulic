using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

internal sealed partial class HirTyping
{
    internal static IEnumerable<(BoundExpr Value, WrittenType Type, string Source)> SubjectArguments(
        FunctionDeclarationSyntax fn, BoundCall call)
    {
        for (var i = 0; i < call.Arguments.Length; i++)
        {
            var argument = call.Arguments[i];
            var named = argument as BoundFieldInit;
            if (SubjectSlot(fn, i, named?.Path is [var label] ? label : null) is ({ } type, var name, var kind))
                yield return (named?.Value ?? argument, type, Analysis.Binding.RowSlot.SourceIn(kind, name, $"function '{fn.Name}'"));
        }
    }

    private static (WrittenType? Type, string Name, RowSlotKind Kind)? SubjectSlot(
        FunctionDeclarationSyntax fn, int position, string? label)
    {
        if (label is null)
            return PositionalRowSlot(fn, position);
        return CapabilityRowSlot(fn.Capabilities, IndexOf(fn.Capabilities, label));
    }

    private static (WrittenType? Type, string Name, RowSlotKind Kind)? PositionalRowSlot(
        FunctionDeclarationSyntax fn, int position)
    {
        if (position < fn.Params.Count)
        {
            var param = fn.Params[position];
            return (param.Type is { } t ? WrittenType.Of(t) : null, param.Name ?? "", RowSlotKind.Parameter);
        }
        return CapabilityRowSlot(fn.Capabilities, position - fn.Params.Count);
    }

    internal static (WrittenType? Type, string Name, RowSlotKind Kind)? PositionalRowSlot(
        string declName, TransitionSyntax? entry, TransitionsBlockSyntax transitions, int position) =>
        PositionalRowSlot(declName, entry is { IsCreation: true }, entry?.Params, transitions.Capabilities, position);

    internal static (WrittenType? Type, string Name, RowSlotKind Kind)? PositionalRowSlot(
        string declName, bool isCreation, IReadOnlyList<ParameterSyntax>? parameters, IReadOnlyList<string> capabilities, int position)
    {
        var receivers = isCreation ? 0 : 1;
        if (position == 0 && receivers == 1)
            return (WrittenType.Simple(declName), declName, RowSlotKind.Receiver);
        if (parameters is null)
            return null;
        var offset = position - receivers;
        if (offset < parameters.Count)
        {
            var param = parameters[offset];
            return (param.Type is { } t ? WrittenType.Of(t) : null, param.Name ?? "", RowSlotKind.Parameter);
        }
        return CapabilityRowSlot(capabilities, offset - parameters.Count);
    }

    internal static (WrittenType? Type, string Name, RowSlotKind Kind)? PositionalRowSlot(
        string declName, bool isCreation, IReadOnlyList<TransitionFold.LentParameter>? parameters, IReadOnlyList<string> capabilities, int position)
    {
        var receivers = isCreation ? 0 : 1;
        if (position == 0 && receivers == 1)
            return (WrittenType.Simple(declName), declName, RowSlotKind.Receiver);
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

    private static (WrittenType? Type, string Name, RowSlotKind Kind)? CapabilityRowSlot(
        IReadOnlyList<string> capabilities, int offset)
    {
        if (offset < 0 || offset >= capabilities.Count)
            return null;
        var capability = capabilities[offset];
        var declared = Capabilities.DeclaredTypeName(capability) is { } typeName ? WrittenType.Of(typeName) : null;
        return (declared, capability, RowSlotKind.Capability);
    }

    private IEnumerable<(SyntaxView Argument, RowSlot Slot)> FunctionRowSlots(VerifyRowSyntax assertion, FunctionDeclarationSyntax fn)
    {
        var bound = new List<(int Order, SyntaxView Argument, RowSlot Slot)>();
        var occupied = new HashSet<int>();
        var position = 0;
        foreach (var input in assertion.Inputs)
        {
            if (input is FieldAssignmentSyntax { Path: [var label], Value: { } value })
            {
                var parameterIndex = IndexOf(fn.Params, label);
                if (parameterIndex >= 0 && occupied.Add(parameterIndex))
                {
                    var parameter = fn.Params[parameterIndex];
                    var declared = parameter.Type is { } t ? WrittenType.Of(t) : null;
                    bound.Add((parameterIndex, input,
                        Bound(value, declared, parameter.Name ?? "", RowSlotKind.Parameter)));
                    continue;
                }

                var capabilityIndex = IndexOf(fn.Capabilities, label);
                var order = fn.Params.Count + capabilityIndex;
                if (capabilityIndex >= 0 && occupied.Add(order))
                {
                    var capType = Capabilities.DeclaredTypeName(label) is { } tn ? WrittenType.Of(tn) : null;
                    bound.Add((order, input,
                        Bound(value, capType, label, RowSlotKind.Capability)));
                }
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

    private static int IndexOf(IReadOnlyList<ParameterSyntax> parameters, string name)
    {
        for (var i = 0; i < parameters.Count; i++)
            if (string.Equals(parameters[i].Name, name, StringComparison.Ordinal))
                return i;
        return -1;
    }

    private static int IndexOf(IReadOnlyList<string> names, string name)
    {
        for (var i = 0; i < names.Count; i++)
            if (string.Equals(names[i], name, StringComparison.Ordinal))
                return i;
        return -1;
    }

    private IEnumerable<(SyntaxView Argument, RowSlot Slot)> AliasRowSlots(VerifyRowSyntax assertion, TypeAliasDeclarationSyntax alias)
    {
        if (assertion.Inputs is [var input] && input is not FieldAssignmentSyntax && alias.BaseType is { } baseType)
            yield return (input, Bound(input, WrittenType.Of(baseType), "value", RowSlotKind.Parameter));
    }

    private IEnumerable<(SyntaxView Argument, RowSlot Slot)> TransitionRowSlots(
        CallExpressionSyntax head, string declName, TransitionsBlockSyntax transitions, TransitionFold.Decoration? decoration = null)
    {
        bool isCreation;
        IReadOnlyList<ParameterSyntax>? parameters = null;
        IReadOnlyList<TransitionFold.LentParameter>? lentParameters = null;
        IReadOnlyList<string> capabilities;
        if (decoration is { Refused: false })
        {
            var lent = decoration.EntryCalledBy(head);
            isCreation = false;
            lentParameters = lent?.Parameters;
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
            if (argument is FieldAssignmentSyntax { Path: [var capability], Value: { } value })
            {
                var capType = Capabilities.DeclaredTypeName(capability) is { } tn ? WrittenType.Of(tn) : null;
                yield return (argument, Bound(value, capType, capability, RowSlotKind.Capability));
                continue;
            }
            if (argument is FieldAssignmentSyntax)
                continue;
            var slot = decoration is { Refused: false }
                ? PositionalRowSlot(declName, isCreation, lentParameters, capabilities, position++)
                : PositionalRowSlot(declName, isCreation, parameters, capabilities, position++);
            if (slot is var (type, name, kind))
                yield return (argument, Bound(argument, type, name, kind));
        }
    }

    private RowSlot Bound(SyntaxView input, WrittenType? declared, string name, RowSlotKind kind) =>
        new(input, declared, declared is null ? null : _analysis.BindType(declared), name, kind);

    private List<RowSlot> Row(VerifyRowSyntax assertion, IEnumerable<(SyntaxView Argument, RowSlot Slot)> slots)
    {
        var list = new List<(SyntaxView Argument, RowSlot Slot)>(slots);
        _typed.RecordRow(assertion, list);
        foreach (var (_, slot) in list)
            if (slot is { Declared: not null, Type: null })
                _undefinedSlots.Add(slot.Input);
        return list.ConvertAll(entry => entry.Slot).FindAll(slot => slot.Declared is not null);
    }
}
