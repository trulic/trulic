using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>What a row input binds into. A consumer that checks only declared
/// parameters says so by NAME rather than by re-deriving which positions are
/// parameters, which is the alignment this file owns.</summary>
internal enum RowInputSlotKind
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

/// <summary>One input of a verify-shaped row, paired with the slot it binds
/// into: the slot's declared type, its name (for a message), and what kind of
/// slot it is.</summary>
internal readonly record struct RowInputSlot(
    AstNode Input,
    TypeRef Type,
    string Name,
    RowInputSlotKind Kind);

/// <summary>A slot named by POSITION rather than by an input node: what the
/// declaration puts at that index. <see cref="Type"/> is null where the slot is
/// declared but its type is not — an undeclared capability name — so a consumer
/// that only needs to know WHICH slot a position consumes is answered without
/// being handed a type nothing declares.</summary>
internal readonly record struct RowSlot(
    TypeRef? Type,
    string Name,
    RowInputSlotKind Kind);

/// <summary>
/// The single owner of "which slot does each input of a verify-shaped row bind
/// into". A row's implicit tuple is a CALL of the enclosing function, and the
/// alignment is not the raw index: a NAMED capability input
/// (<c>moment: "…"</c>) does NOT advance the parameter index, because
/// <c>ManifestEmitter.BuildFunctionCall</c> moves capabilities after the
/// positional arguments. A raw index pairs a leading capability with the first
/// parameter and skips the real argument entirely.
/// <para>
/// Consumers ask here rather than re-deriving it: a second copy is a second
/// chance to drift from what the emitter lowers and the encoder
/// (<c>SmtEncoder.EncodeAssertion</c>) binds.
/// </para>
/// </summary>
internal static class RowInputSlots
{
    public static IEnumerable<RowInputSlot> Of(VerifyAssertion assertion, TypeAliasDecl alias)
    {
        if (assertion.Inputs.Count == 1 && assertion.Inputs[0] is not FieldAssignment)
            yield return new RowInputSlot(
                assertion.Inputs[0], alias.BaseType, "value", RowInputSlotKind.Parameter);
    }

    /// <summary>
    /// Every input of <paramref name="assertion"/> that binds into a slot whose
    /// declared type is knowable: the positional inputs against the declared
    /// parameters and then the declaration's capabilities, in order, followed by
    /// the named capability inputs against the capability's declared type.
    /// <para>
    /// A NAMED input does not advance the positional index, because
    /// <c>ManifestEmitter.BuildFunctionCall</c> moves named capabilities after
    /// the positional arguments.
    /// </para>
    /// </summary>
    public static IEnumerable<RowInputSlot> Of(VerifyAssertion assertion, FunctionDecl fn)
    {
        var positionalIndex = 0;
        foreach (var input in assertion.Inputs)
        {
            if (input is FieldAssignment)
                continue;
            if (PositionalSlot(fn, positionalIndex++) is { Type: { } type } slot)
                yield return new RowInputSlot(input, type, slot.Name, slot.Kind);
        }

        // A NAMED input supplies a capability, whose declared type the manifest
        // coerces the value against exactly as it does a parameter — the same
        // `EmitCoerced` call. Pairing by NAME rather than by position is what
        // the emitter does, so the two agree.
        foreach (var input in assertion.Inputs)
        {
            if (input is not FieldAssignment { Path.Count: 1 } named)
                continue;
            if (CapabilityType(named.Path[0]) is not { } type)
                continue;
            yield return new RowInputSlot(named.Value, type, named.Path[0], RowInputSlotKind.Capability);
        }
    }

    /// <summary>
    /// The slot a function verify row's positional input at
    /// <paramref name="positionalIndex"/> binds into: the declared parameters in
    /// order, then the declaration's capabilities in declaration order. Null
    /// past both.
    /// <para>
    /// <c>ManifestEmitter.BuildFunctionCall</c> target-types each positional
    /// argument from this answer rather than from a second copy of the
    /// arithmetic, so a trailing capability position is typed by analysis and
    /// lowered by codegen as one slot.
    /// <c>CapabilityVocabularyAgreementTests</c> crosses the supply form with
    /// every surface that declares a capability.
    /// </para>
    /// </summary>
    public static RowSlot? PositionalSlot(FunctionDecl fn, int positionalIndex)
    {
        if (positionalIndex < fn.Params.Count)
        {
            var param = fn.Params[positionalIndex];
            return new RowSlot(param.Type, param.Name, RowInputSlotKind.Parameter);
        }
        return CapabilitySlot(fn.Capabilities, positionalIndex - fn.Params.Count);
    }

    /// <summary>
    /// The slot a TRANSITION verify row's positional argument at
    /// <paramref name="positionalIndex"/> binds into: position 0 is the
    /// receiver, 1..N are the ENTRY's declared parameters, and the rest are the
    /// block's capabilities in declaration order — the alignment
    /// <c>ManifestEmitter.EmitTransitionRunBody</c> lowers, read from here
    /// rather than restated there.
    /// <para>
    /// The caller supplies the entry, because the two tiers resolve a row's
    /// head differently on purpose: both take the overload the row's
    /// arguments select (<see cref="ResolveEntry(TransitionsBlock, CallExpr)"/>),
    /// and where overloads of one arity leave it ambiguous analysis declines
    /// while the emitter takes the host's first match. An unresolved entry
    /// declines here — pairing a positional against
    /// the capability list while the entry's parameter count is unknown states
    /// a slot the row never selected.
    /// </para>
    /// <para>
    /// A creation entry (<c>Start: init =&gt; Draft</c>, #744) takes no state,
    /// so its position 0 is its first parameter.
    /// </para>
    /// </summary>
    public static RowSlot? PositionalSlot(
        string declName, TransitionEntry? entry, TransitionsBlock transitions, int positionalIndex)
    {
        var receivers = entry is { IsCreation: true } ? 0 : 1;
        if (positionalIndex == 0 && receivers == 1)
            return new RowSlot(TypeRef.Simple(declName), declName, RowInputSlotKind.Receiver);
        if (entry is null)
            return null;

        var paramOffset = positionalIndex - receivers;
        if (paramOffset < entry.Params.Count)
        {
            var param = entry.Params[paramOffset];
            return new RowSlot(param.Type, param.Name, RowInputSlotKind.Parameter);
        }
        return CapabilitySlot(transitions.Capabilities, paramOffset - entry.Params.Count);
    }

    /// <summary>The capability at <paramref name="offset"/> of a declaration's
    /// capability list, or null past its end. The slot is named even when
    /// <see cref="Capabilities"/> declares no type for it, so a consumer asking
    /// which capability a position consumes is not answered "none" by a name it
    /// cannot type.</summary>
    private static RowSlot? CapabilitySlot(IReadOnlyList<string> capabilities, int offset)
    {
        if (offset < 0 || offset >= capabilities.Count)
            return null;
        var capability = capabilities[offset];
        return new RowSlot(CapabilityType(capability), capability, RowInputSlotKind.Capability);
    }

    /// <summary>
    /// The slots of a TRANSITION verify row. Its single input is a SYNTHESIZED
    /// <see cref="CallExpr"/> over the entry's name
    /// (<c>ParseTransitionVerifyAssertion</c>), and it is not a call of any
    /// function: positional 0 is the receiver, 1..N are the ENTRY's declared
    /// parameters, and the rest are the block's capabilities in declaration
    /// order — the alignment <c>PositionalSlot</c> states and the manifest
    /// emitter lowers from. Reading it as a function call pairs the receiver
    /// with the first parameter and resolves the entry's name against whatever
    /// function happens to share it.
    /// </summary>
    public static IEnumerable<RowInputSlot> OfTransition(
        VerifyAssertion assertion, string declName, TransitionsBlock transitions)
    {
        if (assertion.Inputs.Count == 0
            || assertion.Inputs[0] is not CallExpr call
            || call.Target is not IdentifierExpr target)
        {
            yield break;
        }

        var entry = ResolveEntry(transitions, call);
        var positionalIndex = 0;
        foreach (var arg in call.Arguments)
        {
            if (arg is FieldAssignment { Path.Count: 1 } named)
            {
                if (CapabilityType(named.Path[0]) is { } namedType)
                    yield return new RowInputSlot(
                        named.Value, namedType, named.Path[0], RowInputSlotKind.Capability);
                continue;
            }
            if (arg is FieldAssignment)
                continue;

            if (PositionalSlot(declName, entry, transitions, positionalIndex++) is { Type: { } type } slot)
                yield return new RowInputSlot(arg, type, slot.Name, slot.Kind);
        }
    }

    /// <summary>
    /// The transition entry a row's call selects (#744): of the entries its
    /// head names, the one whose signature takes its positional arguments,
    /// the state (none for a creation entry) and the entry's parameters,
    /// then any of the block's capabilities. A name declared once is that
    /// entry. Overloads of one arity, which the arguments cannot tell
    /// apart, decline as <see cref="ResolveEntry(TransitionsBlock, string)"/>
    /// does (<c>probes/839-ambiguous-transition-entry-in-a-row</c>).
    /// </summary>
    public static TransitionEntry? ResolveEntry(TransitionsBlock transitions, CallExpr call)
    {
        if (call.Target is not IdentifierExpr target)
            return null;
        var named = new List<TransitionEntry>();
        foreach (var entry in transitions.Entries)
            if (string.Equals(entry.Name, target.Name, System.StringComparison.Ordinal))
                named.Add(entry);
        if (named.Count <= 1)
            return named.Count == 1 ? named[0] : null;

        var positional = 0;
        foreach (var argument in call.Arguments)
            if (argument is not FieldAssignment)
                positional++;
        static int Least(TransitionEntry entry) => (entry.IsCreation ? 0 : 1) + entry.Params.Count;
        var exact = named.FindAll(entry => Least(entry) == positional);
        if (exact.Count > 0)
            return exact.Count == 1 ? exact[0] : null;
        var withCapabilities = named.FindAll(entry =>
            positional > Least(entry) && positional <= Least(entry) + transitions.Capabilities.Count);
        return withCapabilities.Count == 1 ? withCapabilities[0] : null;
    }

    /// <summary>
    /// The transition entry a row's head names, or <see langword="null"/> when
    /// the name does not identify exactly one. Two entries in a block may share
    /// a name — nothing reports that today — and the row binds to whichever the
    /// host's overload resolution picks, which a name alone cannot predict. So
    /// the answer is "exactly one claimant, or decline". Taking the FIRST
    /// match pairs arguments against a signature the row never selected and
    /// reports against it; <c>probes/839-ambiguous-transition-entry-in-a-row</c>
    /// pins that this declines instead.
    /// </summary>
    public static TransitionEntry? ResolveEntry(TransitionsBlock transitions, string name)
    {
        TransitionEntry? found = null;
        foreach (var entry in transitions.Entries)
        {
            if (!string.Equals(entry.Name, name, System.StringComparison.Ordinal))
                continue;
            if (found is not null)
                return null;
            found = entry;
        }
        return found;
    }

    /// <summary>
    /// The head <c>ParseTransitionVerifyAssertion</c> synthesizes for a row in a
    /// TRANSITION verify block, or null when the assertion carries no such head.
    /// <para>
    /// It answers about the shape of the assertion, not about where it sits:
    /// the caller supplies the position by only asking for rows inside a
    /// <see cref="TransitionsBlock"/>. A function verify row whose first input
    /// happens to be a call would answer here too, and would be a real call.
    /// </para>
    /// <para>
    /// At a transition row this node is call-SHAPED and is not a call, so a
    /// consumer that classifies <see cref="CallExpr"/> nodes must decline on
    /// it: resolving its target by name and pairing by arity answers about a
    /// declaration the row never names.
    /// </para>
    /// </summary>
    public static CallExpr? TransitionRowHead(VerifyAssertion assertion) =>
        assertion.Inputs.Count > 0 && assertion.Inputs[0] is CallExpr { Target: IdentifierExpr } call
            ? call
            : null;

    /// <summary>The declared type of a capability slot, from the one owner of
    /// the capability vocabulary (<see cref="Capabilities"/>). The set is
    /// CLOSED: an unrecognised name resolves to nothing rather than to a type
    /// named after itself, so a consumer states a slot type only where one is
    /// declared.</summary>
    public static TypeRef? CapabilityType(string name) => Capabilities.DeclaredType(name);
}
