using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>What a row input binds into. A consumer that checks only declared
/// parameters says so by NAME rather than by re-deriving which positions are
/// parameters.</summary>
internal enum RowSlotKind
{
    /// <summary>A declared parameter of the function or transition entry.</summary>
    Parameter,

    /// <summary>Positional 0 of a transition row: the shape or entity instance
    /// the entry runs against. Not a parameter of anything — the entry declares
    /// no such name, so a message must not call it one.</summary>
    Receiver,

    /// <summary>A capability the row supplies, named or positional.</summary>
    Capability,
}

/// <summary>One input of a verify-shaped row and the slot it binds into, as
/// the typing pass records it (<see cref="TypedModule.RowSlotsOf"/>): the
/// value checked there, the slot's declared type and its bound type (both
/// null where nothing declares one, an undeclared capability name), its name
/// for a message, and what kind of slot it is.</summary>
internal sealed record RowSlot(
    AstNode Input,
    TypeRef? Declared,
    BoundType? Type,
    string Name,
    RowSlotKind Kind)
{
    /// <summary>How a refusal names the slot, as the sibling rule does
    /// (<c>TypeChecker.CheckVerifyRowInputs</c>), so an author who greps the
    /// message finds the declaration that carries it. A transition row's
    /// owner is the entry, not the record the block hangs off.</summary>
    public string SourceIn(string ownerPhrase) => SourceIn(Kind, Name, ownerPhrase);

    /// <summary>How a refusal names a slot of <paramref name="kind"/> called
    /// <paramref name="name"/>, for a value that is not a row input.</summary>
    public static string SourceIn(RowSlotKind kind, string name, string ownerPhrase) => kind switch
    {
        RowSlotKind.Capability => $"capability '{name}' of {ownerPhrase}",
        RowSlotKind.Receiver => $"the receiver of {ownerPhrase}",
        _ => $"parameter '{name}' of {ownerPhrase}",
    };
}

/// <summary>
/// Which slot each input of a verify-shaped row binds into (#1241, AC4). A
/// row's implicit tuple is a CALL of the enclosing function, and the
/// alignment is not the raw index: a NAMED capability input
/// (<c>Moment: "…"</c>) does NOT advance the parameter index, because
/// <c>ManifestEmitter.BuildFunctionCall</c> moves capabilities after the
/// positional arguments. The typing pass checks each input at its slot and
/// records it, so a rule, the emitter and the encoder read the table
/// (<see cref="TypedModule.RowSlotsOf"/>) rather than a second copy of the
/// alignment.
/// </summary>
internal sealed partial class Typer
{
    /// <summary>
    /// The slot a function verify row's positional input at
    /// <paramref name="position"/> binds into: the declared parameters in
    /// order, then the declaration's capabilities in declaration order. Null
    /// past both. A row's leading inputs are read from the table. A subject
    /// application <c>it(…)</c> pairs its arguments here too: the typing pass,
    /// the two analyzers that judge them, the lowerer and the trust report ask
    /// with the function under test and the argument's position.
    /// </summary>
    internal static (TypeRef? Type, string Name, RowSlotKind Kind)? PositionalRowSlot(FunctionDecl fn, int position)
    {
        if (position < fn.Params.Count)
        {
            var param = fn.Params[position];
            return (param.Type, param.Name, RowSlotKind.Parameter);
        }
        return CapabilityRowSlot(fn.Capabilities, position - fn.Params.Count);
    }

    /// <summary>
    /// The slot a TRANSITION verify row's positional argument at
    /// <paramref name="position"/> binds into: position 0 is the receiver,
    /// 1..N are the ENTRY's declared parameters, and the rest are the block's
    /// capabilities in declaration order — the alignment
    /// <c>ManifestEmitter.EmitTransitionRunBody</c> lowers. An unresolved
    /// entry declines past the receiver: pairing a positional against the
    /// capability list while the entry's parameter count is unknown states a
    /// slot the row never selected. The emitter, which takes the host's first
    /// match for a name two entries share, asks here with that entry. A
    /// creation entry (<c>Start: init =&gt; Draft</c>, #744) takes no state,
    /// so its position 0 is its first parameter.
    /// </summary>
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

    /// <summary>The capability at <paramref name="offset"/> of a declaration's
    /// capability list, or null past its end. The slot is named even when
    /// <see cref="Capabilities"/> declares no type for it, so a reader asking
    /// which capability a position consumes is answered.</summary>
    private static (TypeRef? Type, string Name, RowSlotKind Kind)? CapabilityRowSlot(
        IReadOnlyList<string> capabilities, int offset)
    {
        if (offset < 0 || offset >= capabilities.Count)
            return null;
        var capability = capabilities[offset];
        return (Capabilities.DeclaredType(capability), capability, RowSlotKind.Capability);
    }

    /// <summary>
    /// The slots of a function row, keyed by the argument written: the
    /// positional inputs against the declared parameters and then the
    /// declaration's capabilities, followed by the named capability inputs
    /// against the capability's declared type. A NAMED input pairs by NAME, as
    /// the emitter does, and its value is the input checked.
    /// </summary>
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

    /// <summary>The slot of a type alias row: its one positional input is a
    /// value of the alias's base.</summary>
    private IEnumerable<(AstNode Argument, RowSlot Slot)> AliasRowSlots(VerifyAssertion assertion, TypeAliasDecl alias)
    {
        if (assertion.Inputs is [var input] && input is not FieldAssignment)
            yield return (input, Bound(input, alias.BaseType, "value", RowSlotKind.Parameter));
    }

    /// <summary>
    /// The slots of a TRANSITION row. Its single input is a SYNTHESIZED
    /// <see cref="CallExpr"/> over the entry's name
    /// (<see cref="VerifyAssertion.TransitionHead"/>), and it is not a call of
    /// any function: positional 0 is the receiver, 1..N are the ENTRY's
    /// declared parameters, and the rest are the block's capabilities in
    /// declaration order. Reading it as a function call pairs the receiver
    /// with the first parameter. Among overloads of the name, the entry is the
    /// one the row's arguments select (<see cref="TransitionsBlock.EntryCalledBy"/>, #744).
    /// </summary>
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

    /// <summary>Records a row's slots in the table, and gives each input a
    /// declared type is known for, with its slot.</summary>
    private List<RowSlot> Row(VerifyAssertion assertion, IEnumerable<(AstNode Argument, RowSlot Slot)> slots)
    {
        var list = new List<(AstNode Argument, RowSlot Slot)>(slots);
        _typed.RecordRow(assertion, list);
        // An input whose slot's written type names nothing follows that
        // type's refusal, as a read of the parameter does (#1365).
        foreach (var (_, slot) in list)
            if (slot is { Declared: not null, Type: null })
                _undefinedSlots.Add(slot.Input);
        return list.ConvertAll(entry => entry.Slot).FindAll(slot => slot.Declared is not null);
    }
}
