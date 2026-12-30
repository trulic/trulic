using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax.Tree;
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

    internal static bool UnmatchedHistoryState(SyntaxNode input, bool takesState) =>
        !takesState && input.Kind == SyntaxKind.HistoryState;

    private static IEnumerable<(SyntaxView Input, SyntaxView Value, CallInput Binding)> FunctionInputs(
        FunctionDeclarationSyntax fn, IReadOnlyList<SyntaxView> inputs, bool allowCapabilities)
    {
        var position = 0;
        foreach (var input in inputs)
        {
            if (allowCapabilities && UnmatchedHistoryState(input.Node, fn.Params.Count > 0)) continue;
            if (input is FieldAssignmentSyntax { Path: [var label], Value: { } value })
            {
                var slot = IndexOf(fn.Params, label);
                if (slot < 0 && allowCapabilities && IndexOf(fn.Capabilities, label) is var cap && cap >= 0)
                    slot = fn.Params.Count + cap;
                yield return (input, value, new CallInput(slot, label, input.Location));
            }
            else
                yield return (input, input, new CallInput(position++, null, input.Location));
        }
    }

    private static ImmutableArray<CallInput> CallInputs(
        CallExpressionSyntax call, FunctionDeclarationSyntax? fn, BoundFacts facts)
    {
        var errors = facts.CallLabelErrors;
        if (fn is null)
        {
            var first = call.Arguments.First(a => a is FieldAssignmentSyntax);
            errors.Add(new Diagnostic(DiagnosticCodes.UnknownRowLabel,
                "Only a declared function accepts parameter labels", DiagnosticSeverity.Error, first.Location));
            return [];
        }

        var inputs = ImmutableArray.CreateBuilder<CallInput>(call.Arguments.Count);
        var filled = new HashSet<int>();
        var labelled = false;
        var before = errors.Count;
        foreach (var (_, _, binding) in FunctionInputs(fn, call.Arguments, allowCapabilities: false))
        {
            var (slot, label, at) = binding;
            if (label is null && labelled)
                errors.Add(new Diagnostic(DiagnosticCodes.PositionalRowInputAfterLabel,
                    "A positional argument cannot follow a labelled argument", DiagnosticSeverity.Error, at)
                    { Help = "Move positional arguments before labels, or label this argument." });
            labelled |= label is not null;
            if (slot < 0)
                errors.Add(new Diagnostic(DiagnosticCodes.UnknownRowLabel,
                    $"'{label}' is not a parameter of function '{fn.Name}'", DiagnosticSeverity.Error, at)
                    { Length = label!.Length });
            else if (slot >= fn.Params.Count)
                errors.Add(new Diagnostic(DiagnosticCodes.ExtraPositionalRowInput,
                    $"Function '{fn.Name}' has no parameter for this argument", DiagnosticSeverity.Error, at));
            else if (!filled.Add(slot))
                errors.Add(new Diagnostic(DiagnosticCodes.DuplicateRowInput,
                    $"Call supplies '{fn.Params[slot].Name}' more than once", DiagnosticSeverity.Error, at)
                    { Length = label?.Length ?? 1 });
            inputs.Add(binding);
        }
        for (var i = 0; i < fn.Params.Count; i++)
            if (!filled.Contains(i))
                errors.Add(new Diagnostic(DiagnosticCodes.MissingRowParameter,
                    $"Call does not supply parameter '{fn.Params[i].Name}' of function '{fn.Name}'", DiagnosticSeverity.Error,
                    call.Node.LastToken()?.Location ?? call.Location)
                    { Help = $"Add `{fn.Params[i].Name}: value`." });

        if (errors.Count != before) return [];
        var result = inputs.MoveToImmutable();
        facts.RecordCallInputs(call, result);
        return result;
    }

    private IEnumerable<(SyntaxView Argument, RowSlot Slot)> FunctionRowSlots(VerifyRowSyntax assertion, FunctionDeclarationSyntax fn)
    {
        var bound = new List<(int Order, SyntaxView Argument, RowSlot Slot)>();
        var occupied = new HashSet<int>();
        foreach (var (input, value, binding) in FunctionInputs(fn, assertion.Inputs, allowCapabilities: true))
        {
            if (binding.Slot >= 0 && occupied.Add(binding.Slot)
                && PositionalRowSlot(fn, binding.Slot) is var (type, name, kind))
                bound.Add((binding.Slot, input, Bound(value, type, name, kind)));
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
        CallExpressionSyntax head, string declName, TransitionsBlockSyntax transitions, TransitionFold.Decoration? decoration, int? index,
        bool forOverload = false)
    {
        bool isCreation;
        IReadOnlyList<ParameterSyntax>? parameters = null;
        IReadOnlyList<TransitionFold.LentParameter>? lentParameters = null;
        IReadOnlyList<string> capabilities;
        if (decoration is not null)
        {
            isCreation = false;
            lentParameters = index is { } lent ? decoration.Transitions[lent].Parameters : null;
            capabilities = decoration.CapabilitiesInForce;
        }
        else
        {
            var entry = index is { } at ? transitions.Entries[at] : null;
            isCreation = entry is { IsCreation: true };
            parameters = entry?.Params;
            capabilities = transitions.Capabilities;
        }
        var position = 0;
        foreach (var argument in head.Arguments)
        {
            // Overload resolution needs the carried state to rule out creation candidates.
            if (!forOverload && UnmatchedHistoryState(argument.Node, !isCreation)) continue;
            if (argument is FieldAssignmentSyntax { Path: [var capability], Value: { } value })
            {
                var capType = Capabilities.DeclaredTypeName(capability) is { } tn ? WrittenType.Of(tn) : null;
                yield return (argument, Bound(value, capType, capability, RowSlotKind.Capability));
                continue;
            }
            if (argument is FieldAssignmentSyntax)
                continue;
            var slot = decoration is not null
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
