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
    /// <summary>
    /// Every input of <paramref name="assertion"/> that binds into a slot whose
    /// declared type is knowable: the positional inputs against the declared
    /// parameters in order, then the named capability inputs against the
    /// capability's declared type.
    /// <para>
    /// Positional inputs past the declared parameters supply capabilities in
    /// declaration order. They are not yielded: the capability's declared type
    /// is only knowable by NAME (<see cref="CapabilityType"/>), and the name at
    /// a positional index is the enclosing function's own capability list,
    /// which a consumer that needs it should read from the declaration rather
    /// than have guessed here.
    /// </para>
    /// </summary>
    public static IEnumerable<RowInputSlot> Of(VerifyAssertion assertion, FunctionDecl fn)
    {
        var paramIndex = 0;
        foreach (var input in assertion.Inputs)
        {
            if (input is FieldAssignment)
                continue;
            if (paramIndex >= fn.Params.Count)
                break;
            var param = fn.Params[paramIndex];
            yield return new RowInputSlot(input, param.Type, param.Name, RowInputSlotKind.Parameter);
            paramIndex++;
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
    /// The slots of a TRANSITION verify row. Its single input is a SYNTHESIZED
    /// <see cref="CallExpr"/> over the entry's name
    /// (<c>ParseTransitionVerifyAssertion</c>), and it is not a call of any
    /// function: positional 0 is the receiver, 1..N are the ENTRY's declared
    /// parameters, and the rest are the block's capabilities in declaration
    /// order — the alignment <c>ManifestEmitter.ResolveTransitionPositionalType</c>
    /// lowers. Reading it as a function call pairs the receiver with the first
    /// parameter and resolves the entry's name against whatever function
    /// happens to share it.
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

        var entry = ResolveEntry(transitions, target.Name);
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

            var index = positionalIndex++;
            if (index == 0)
            {
                yield return new RowInputSlot(
                    arg, TypeRef.Simple(declName), declName, RowInputSlotKind.Receiver);
                continue;
            }
            if (entry is null)
                continue;

            var paramOffset = index - 1;
            if (paramOffset < entry.Params.Count)
            {
                var param = entry.Params[paramOffset];
                yield return new RowInputSlot(arg, param.Type, param.Name, RowInputSlotKind.Parameter);
                continue;
            }

            var capOffset = paramOffset - entry.Params.Count;
            if (capOffset >= transitions.Capabilities.Count)
                continue;
            var capability = transitions.Capabilities[capOffset];
            if (CapabilityType(capability) is { } type)
                yield return new RowInputSlot(arg, type, capability, RowInputSlotKind.Capability);
        }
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

    /// <summary>The declared type of a capability, matched case-insensitively
    /// — a verify block labels its capability inputs in camelCase
    /// (<c>moment:</c>), the declaration in PascalCase. The set is CLOSED: an
    /// unrecognised name resolves to nothing rather than to a type named after
    /// itself, so a consumer states a slot type only where one is declared.</summary>
    public static TypeRef? CapabilityType(string name) => name switch
    {
        "moment" or "Moment" => TypeRef.Simple("Instant"),
        "causeId" or "CauseId" => TypeRef.Simple("Uuid"),
        _ => null,
    };
}
