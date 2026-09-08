using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// One rejection form the author wrote, resolved into the parts every consumer
/// needs: the error member it names, the owner spelled before that member (null
/// when the member was written bare), and the payload the form carries.
/// <para>
/// <see cref="Owner"/> is the SPELLING, not a resolved declaration — it may be
/// an import qualifier followed by the error type. A consumer that turns it
/// into a type resolves it in its own scope.
/// </para>
/// </summary>
internal readonly record struct RejectionForm(
    string Variant,
    string? Owner,
    IReadOnlyList<AstNode>? PositionalPayload,
    IReadOnlyList<FieldAssignment>? NamedPayload)
{
    /// <summary>Whether the form writes a payload at all. A form without one
    /// names the member and says nothing about its fields.</summary>
    public bool HasPayload => PositionalPayload is not null || NamedPayload is not null;

    /// <summary>
    /// The error TYPE the form spells, or null when the member is bare. An
    /// import qualifier may sit in front of the type — <c>L.E.Alpha</c> gives
    /// an <see cref="Owner"/> of <c>"L.E"</c> — so the type is the owner's last
    /// segment. Stated here once, rather than at each consumer that needs a
    /// type where the record carries a spelling.
    /// </summary>
    public string? OwnerType => Owner is null ? null : RejectionForms.LastSegment(Owner);

    /// <summary>The member as the author wrote it, qualifier included.</summary>
    public string Spelling => Owner is null ? Variant : $"{Owner}.{Variant}";
}

/// <summary>How far a rejection spelling resolves against a declared error
/// channel.</summary>
internal enum RejectionTargetKind
{
    /// <summary>The expression names no error member.</summary>
    NoForm,

    /// <summary>The subject's own error channel resolves to no domain, so
    /// nothing here is determined. A channel that names no error declaration is
    /// already refused where it is written — TRULIC2004 on a function's clause,
    /// TRULIC2103 on a transitions block's, TRULIC2056 when a block rejects two
    /// unions — so saying it again at the row would report one defect
    /// twice.</summary>
    UnknownChannel,

    /// <summary>An owner is written and no visible type declares it.</summary>
    UnknownOwner,

    /// <summary>The owner is known and declares no such member — or the
    /// spelling is bare and the declared channel declares no such member.</summary>
    UnknownMember,

    /// <summary>The member resolves in a type OTHER than the declared channel.
    /// The claim can never hold, and it is a false claim rather than a
    /// malformed program.</summary>
    ForeignOwner,

    /// <summary>The member resolves in the declared channel.</summary>
    Resolved,
}

/// <summary>
/// A rejection spelling resolved against a channel: what it names, and the
/// declaration it names.
/// </summary>
internal readonly record struct RejectionTarget(
    RejectionTargetKind Kind,
    RejectionForm Form,
    VariantDomain? Domain,
    UnionVariant? Member)
{
    /// <summary>Whether the spelling names a member of the declared channel.</summary>
    public bool IsResolved => Kind == RejectionTargetKind.Resolved;
}

/// <summary>
/// The single owner of "which error member does this rejection spell, and which
/// declaration does it name". One syntax spells a rejection four ways — a bare
/// member (<c>Forbidden</c>), a qualified member (<c>Error.Forbidden</c>), a
/// positional payload (<c>Forbidden(x)</c>) and a braced payload
/// (<c>Forbidden { Field: x }</c>) — and each of the four appears in a
/// <c>reject</c> statement, a <c>check … rejects</c> clause and a
/// <c>verify</c> row alike.
/// <para>
/// The list comes from the parser: a rejection expression is
/// <c>ParseExpr</c>, and the name-headed forms it produces are
/// <see cref="IdentifierExpr"/>, <see cref="QualifiedIdentifierExpr"/>,
/// <see cref="CallExpr"/> over either, and <see cref="ConstructExpr"/>.
/// Anything else names no member and this owner declines.
/// </para>
/// <para>
/// <see cref="Resolve"/> answers the SPELLING and <see cref="ResolveTarget"/>
/// the DECLARATION. A consumer that needs the declaration asks for it here
/// rather than finishing the job with its own dotted-string surgery, so
/// <see cref="RejectionRowAnalyzer"/> (which reports what a row names wrongly)
/// and <c>ManifestEmitter</c> (which emits the row's check) can never disagree
/// about which member a row addresses.
/// </para>
/// <para>
/// <see cref="ContractValidator"/> counts the members a module verifies through
/// <see cref="VariantOf"/>, and <c>RejectionWitnessIndex</c> credits a passing
/// row to the member it names through the same call.
/// </para>
/// <para>
/// WHAT IT DOES NOT OWN. Four other sites answer a question of the same shape
/// against a different obligation, and none reads this:
/// <c>RejectionProducibility</c> and <c>RejectionCompletenessGenerator</c> in
/// the verification tier, <see cref="TransitionRejections"/>, and
/// <c>Mutation.MutationVariantGenerator</c>. Each carries a scope or an owner
/// pair this owner has no parameter for. So the claim here is the narrow one:
/// the four consumers named above, and nothing wider.
/// </para>
/// </summary>
internal static class RejectionForms
{
    /// <summary>The form <paramref name="node"/> spells, or null when it names
    /// no member.</summary>
    public static RejectionForm? Resolve(AstNode node)
    {
        switch (node)
        {
            case IdentifierExpr id:
                return new RejectionForm(id.Name, null, null, null);

            case QualifiedIdentifierExpr qualified:
                return new RejectionForm(
                    qualified.Parts[qualified.Parts.Count - 1],
                    OwnerOf(qualified.Parts),
                    null,
                    null);

            case CallExpr call when Resolve(call.Target) is { } target:
                return target with { PositionalPayload = call.Arguments };

            case ConstructExpr construct:
                {
                    var parts = construct.Type.Name.Split('.');
                    return new RejectionForm(
                        parts[parts.Length - 1],
                        OwnerOf(parts),
                        null,
                        construct.Assignments);
                }

            default:
                return null;
        }
    }

    /// <summary>The member name <paramref name="node"/> spells, or null. The
    /// short answer for a consumer that needs no payload.</summary>
    public static string? VariantOf(AstNode node) => Resolve(node)?.Variant;

    /// <summary>
    /// The declaration <paramref name="node"/> names, against the error channel
    /// <paramref name="declaredChannel"/> the subject returns.
    /// <para>
    /// A BARE member is a member of the declared channel and of nothing else.
    /// That is what the language reference states, and it is what makes the
    /// spelling total: a second visible error type sharing the member's name
    /// changes no answer, so no spelling is ever ambiguous and no candidate list
    /// is ever reported. A bare member the channel does not carry is
    /// <see cref="RejectionTargetKind.UnknownMember"/>, never a search of the
    /// other domains in scope.
    /// </para>
    /// <para>
    /// A WRITTEN owner may carry an import qualifier in front of the type
    /// (<c>L.E.Alpha</c>), so the type is the owner's last segment.
    /// </para>
    /// </summary>
    public static RejectionTarget ResolveTarget(
        AstNode node, string? declaredChannel, VariantDomainIndex index)
    {
        if (Resolve(node) is not { } form)
            return new RejectionTarget(RejectionTargetKind.NoForm, default, null, null);

        var channel = declaredChannel is null ? null : ErrorDomainFor(declaredChannel, index);
        if (channel is null)
            return new RejectionTarget(RejectionTargetKind.UnknownChannel, form, null, null);

        if (form.Owner is null)
        {
            return channel.Variant(form.Variant) is { } inChannel
                ? new RejectionTarget(RejectionTargetKind.Resolved, form, channel, inChannel)
                : new RejectionTarget(RejectionTargetKind.UnknownMember, form, channel, null);
        }

        var written = ErrorDomainFor(form.OwnerType!, index);
        if (written is null)
            return new RejectionTarget(RejectionTargetKind.UnknownOwner, form, null, null);
        if (written.Variant(form.Variant) is not { } member)
            return new RejectionTarget(RejectionTargetKind.UnknownMember, form, written, null);
        var kind = written.SameAs(channel)
            ? RejectionTargetKind.Resolved
            : RejectionTargetKind.ForeignOwner;
        return new RejectionTarget(kind, form, written, member);
    }

    /// <summary>
    /// The domain a rejection channel's NAME denotes: a declared error the
    /// module can see, a built-in error union, or the synthesized
    /// <c>InvalidStateError</c> a <c>transitions</c> block returns when no arrow
    /// rejects a domain error. The last two carry no AST declaration, so the
    /// name-keyed index cannot hold them and asking it alone would call every
    /// built-in channel unknown.
    /// </summary>
    private static VariantDomain? ErrorDomainFor(string name, VariantDomainIndex index)
    {
        if (index.DomainOf(name) is { } declared)
            return declared;
        foreach (var builtIn in VariantDomains.BuiltInErrorDomains)
            if (string.Equals(builtIn.Name, name, StringComparison.Ordinal))
                return builtIn;
        return string.Equals(name, TransitionRejections.FallbackErrorType, StringComparison.Ordinal)
            ? VariantDomains.InvalidStateErrorDomain()
            : null;
    }

    /// <summary>The last dotted segment of a spelling — one statement of the
    /// rule that a qualifier sits in FRONT of the name it qualifies.</summary>
    public static string LastSegment(string dotted)
    {
        var index = dotted.LastIndexOf('.');
        return index < 0 ? dotted : dotted.Substring(index + 1);
    }

    private static string? OwnerOf(IReadOnlyList<string> parts) =>
        parts.Count < 2 ? null : string.Join(".", parts.Take(parts.Count - 1));
}
