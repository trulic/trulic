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

    /// <summary>
    /// The MODULE prefix written in front of the error type, or null when the
    /// owner is the type alone. The other half of <see cref="OwnerType"/>: a
    /// qualified owner is a module reference followed by a type, and the two
    /// halves only mean anything together.
    /// </summary>
    public string? OwnerPrefix
    {
        get
        {
            if (Owner is null)
                return null;
            var dot = Owner.LastIndexOf('.');
            return dot < 0 ? null : Owner.Substring(0, dot);
        }
    }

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

    /// <summary>A bare member two channels of the clause carry
    /// (TRULIC2170, the contract rules' to report).</summary>
    Ambiguous,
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
/// The scope one module resolves a rejection spelling in: the variant domains
/// it can see, and the module prefixes it binds.
/// <para>
/// The two travel together because the two halves of a qualified owner must be
/// answered about the SAME scope. A prefix validated as a string and a type
/// resolved by name independently can name different modules — the failure
/// <see cref="ImportBindings"/> exists to stop — and a consumer handed only an
/// index has no way to notice.
/// </para>
/// </summary>
internal readonly record struct RejectionScope(
    VariantDomainIndex Domains, ImportBindings Bindings)
{
    /// <summary>
    /// The scope <paramref name="module"/> resolves in: its own declarations,
    /// then the ones its IMPORTS bring in. Both halves are built from one module
    /// list and one lookup, so they cannot be built over different sets.
    /// <para>
    /// The index is the import-aware one, not the flat sweep of every module
    /// handed in. A caller may pass the whole project — <c>EmitProject</c> does
    /// — and a flat index would then let a module this one never imports supply
    /// a domain by name, so a row could resolve against a declaration the module
    /// cannot see. The filtered overload applies the same import edges and
    /// selective lists <see cref="ImportBindings"/> applies, which is what makes
    /// the two halves answer about one scope.
    /// </para>
    /// </summary>
    public static RejectionScope For(
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        var scope = new List<ModuleDecl>(importedModules.Count + 1) { module };
        scope.AddRange(importedModules);
        var lookup = UfcsRewriter.BuildModuleLookup(scope);
        return new RejectionScope(
            VariantDomains.BuildIndex(module, scope, lookup),
            ImportBindings.For(module, lookup));
    }
}

/// <summary>
/// The single owner of "which error member does this rejection spell, and which
/// declaration does it name". One syntax spells a rejection four ways — a bare
/// member (<c>Forbidden</c>), a qualified member (<c>Error.Never</c>), a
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

            // A member application takes a NAME, so the head is not itself an
            // application: a chained `Boom(1)(2)` states two payloads for one
            // member and names no form. `IsMalformedApplication` tells it apart
            // from a value that names no member at all.
            case CallExpr { Target: IdentifierExpr or QualifiedIdentifierExpr } call
                when Resolve(call.Target) is { } target:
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
    /// Returns the payload in field order, an empty payload for a fieldless
    /// member, or null unless <paramref name="form"/> writes exactly one value
    /// for each field of <paramref name="kind"/>.
    /// </summary>
    public static IReadOnlyList<AstNode>? PayloadOf(RejectionForm form, RejectionKind kind)
    {
        if (kind.Variant.Fields.Count == 0) return [];
        if (form.PositionalPayload is { } positional)
            return positional.Count == kind.Variant.Fields.Count ? positional : null;
        if (form.NamedPayload is not { } named) return null;
        var payload = new List<AstNode>();
        foreach (var field in kind.Variant.Fields)
        {
            var values = named.Where(value => value.Path.Count == 1 && value.Path[0] == field.Name).ToArray();
            if (values.Length != 1) return null;
            payload.Add(values[0].Value);
        }
        return payload;
    }

    /// <summary>
    /// The stable identity of an authored rejection in this scope. A qualified
    /// owner resolves to its declaration; a bare shorthand remains the member
    /// name because it intentionally declares no error channel.
    /// </summary>
    public static string? IdentityOf(AstNode node, RejectionScope scope)
    {
        if (Resolve(node) is not { } form)
            return null;
        if (form.Owner is null)
            return form.Variant;
        var owner = WrittenOwner(form, scope);
        return owner is null
            ? form.Spelling
            : $"{owner.DeclaringModule}.{owner.Name}.{form.Variant}";
    }

    /// <summary>
    /// The member name a spelling that CARRIES ITS OWNER names: a qualified
    /// name, a call over one, or a braced construction. A BARE spelling —
    /// <c>A</c>, <c>A(1)</c> — answers null.
    /// <para>
    /// The narrower question exists because a bare head is only decidable where
    /// a SLOT decides it (ADR-0030), and a consumer that has no slot must not
    /// guess. <c>ContractValidator</c>'s tally of the facts a row takes is such
    /// a consumer: a bare head there could equally name a module function, and
    /// crediting the fact that shares its spelling silences the fact's own
    /// obligation over a row that never took it.
    /// </para>
    /// <para>
    /// The line is the OWNER's, not each consumer's: a spelling that names its
    /// type is one no scope can re-root. A bare spelling the row's slot
    /// resolves reaches the tally already qualified: the analysis rewrite
    /// writes in the union <see cref="BareVariants"/> gives it.
    /// </para>
    /// </summary>
    public static string? QualifiedVariantOf(AstNode node) =>
        node is ConstructExpr || Resolve(node)?.Owner is not null
            ? VariantOf(node)
            : null;

    /// <summary>
    /// The member a name-headed expression NAMES, however many argument lists
    /// follow it. <see cref="Resolve"/> declines a chained application because
    /// it states two payloads for one member and neither can be believed; this
    /// answers the narrower question a PRODUCER asks — which union does this
    /// name — for which the chaining is beside the point.
    /// <para>
    /// The closed-set rule is the consumer: <c>reject Other.Boom(1)(2)</c> in a
    /// function declaring <c>rejects Mine</c> names a member of another union
    /// whether or not the application is well formed, and that is the defect
    /// worth reporting first.
    /// </para>
    /// <para>
    /// It returns the INNERMOST form with its own payload, so no argument list
    /// silently replaces another.
    /// </para>
    /// </summary>
    public static RejectionForm? ResolveNamed(AstNode node) =>
        Resolve(node) ?? (node is CallExpr call ? ResolveNamed(call.Target) : null);

    /// <summary>
    /// Whether <paramref name="node"/> is a NAME-HEADED application that
    /// <see cref="Resolve"/> nonetheless declines — today exactly a CHAINED one
    /// (<c>Boom(1)(2)</c>). It LOOKS like a member with a payload and is
    /// neither of the two spellings the language defines, so it is refused
    /// where it is written rather than declined in silence — a silent decline
    /// at the manifest reports <c>Unverified</c> on a spelling whose author
    /// plainly meant a member, and says nothing about the payload it states
    /// twice.
    /// <para>
    /// A value that was never a member — a literal, an <c>if</c> expression —
    /// is not this: it names nothing, and the row declines at the manifest.
    /// </para>
    /// </summary>
    public static bool IsMalformedApplication(AstNode node) =>
        node is CallExpr call && Resolve(call) is null && NamesAMember(call.Target);

    private static bool NamesAMember(AstNode node) => node switch
    {
        IdentifierExpr or QualifiedIdentifierExpr => true,
        CallExpr call => NamesAMember(call.Target),
        _ => false,
    };

    /// <summary>
    /// The declaration <paramref name="node"/> names, against the one error
    /// channel <paramref name="declaredChannel"/> the subject returns: a
    /// transitions block's, a fact group's, the owner a check wrote. The
    /// judgment is <see cref="RejectionHeads"/>'; this adapts it to the
    /// consumers that hold one channel name.
    /// </summary>
    public static RejectionTarget ResolveTarget(
        AstNode node, string? declaredChannel, RejectionScope scope)
    {
        if (Resolve(node) is not { } form)
            return new RejectionTarget(RejectionTargetKind.NoForm, default, null, null);
        var channels = declaredChannel is null ? null : RejectionHeads.SingleChannel(declaredChannel, scope.Domains);
        if (channels is null)
            return new RejectionTarget(RejectionTargetKind.UnknownChannel, form, null, null);
        return TargetOf(RejectionHeads.Judge(form, channels, scope), channels);
    }

    /// <summary>The declaration <paramref name="node"/> names, against every
    /// channel of a function's clause (<see cref="RejectionChannels.Of"/>).</summary>
    public static RejectionTarget ResolveTarget(AstNode node, ChannelSet channels, RejectionScope scope)
    {
        if (Resolve(node) is not { } form)
            return new RejectionTarget(RejectionTargetKind.NoForm, default, null, null);
        if (channels.Groups.Count == 0)
            return new RejectionTarget(RejectionTargetKind.UnknownChannel, form, null, null);
        return TargetOf(RejectionHeads.Judge(form, channels, scope), channels);
    }

    /// <summary>The target a judgment states. A bare name outside the set is
    /// an unknown member of the subject's first channel, which a single
    /// channel's message names.</summary>
    private static RejectionTarget TargetOf(HeadJudgment judged, ChannelSet channels) => judged.Verdict switch
    {
        HeadVerdict.Resolved => new RejectionTarget(
            RejectionTargetKind.Resolved, judged.Form, judged.Kind!.Group, judged.Kind.Variant),
        HeadVerdict.Ambiguous => new RejectionTarget(RejectionTargetKind.Ambiguous, judged.Form, null, null),
        HeadVerdict.UnknownOwner => new RejectionTarget(RejectionTargetKind.UnknownOwner, judged.Form, null, null),
        HeadVerdict.UnknownMember => new RejectionTarget(
            RejectionTargetKind.UnknownMember, judged.Form, judged.WrittenOwner, null),
        HeadVerdict.Outside when judged.Kind is { } foreign => new RejectionTarget(
            RejectionTargetKind.ForeignOwner, judged.Form, foreign.Group, foreign.Variant),
        _ => new RejectionTarget(RejectionTargetKind.UnknownMember, judged.Form, channels.Groups[0], null),
    };

    /// <summary>
    /// The domain the owner a rejection WROTE denotes.
    /// <para>
    /// A bare owner (<c>E.Alpha</c>) is a type name, resolved in the module's
    /// visible scope, where its own declaration shadows a same-named import.
    /// </para>
    /// <para>
    /// A QUALIFIED owner (<c>L.E.Alpha</c>) is a module reference followed by a
    /// type, and the pair resolves through <see cref="ImportBindings"/>: the
    /// prefix says which module, and the domain is that module's declaration of
    /// the name. A prefix the module binds to nothing, and one whose selective
    /// import leaves the type out, both name no owner, also where another
    /// import brings that type in bare (#1458) —
    /// <c>probes/967-rejection-owner-behind-a-qualifier</c> holds the
    /// selective-import face.
    /// </para>
    /// </summary>
    internal static VariantDomain? WrittenOwner(RejectionForm form, RejectionScope scope)
    {
        if (form.OwnerPrefix is not { } prefix)
            return ErrorDomainFor(form.OwnerType!, scope.Domains);

        if (scope.Bindings.Bind(prefix, form.OwnerType!) is not { } declaringModule
            || scope.Bindings.Hides(prefix, form.OwnerType!))
            return null;

        foreach (var domain in scope.Domains.Domains.Concat(scope.Domains.AliasRejections))
        {
            if (string.Equals(domain.Name, form.OwnerType, StringComparison.Ordinal)
                && string.Equals(domain.DeclaringModule, declaringModule, StringComparison.Ordinal))
            {
                return domain;
            }
        }

        return null;
    }

    /// <summary>The rejection <paramref name="check"/> names and its owner's
    /// identity, the declaration <see cref="WrittenOwner"/> resolves (the empty
    /// string for an inline name), or null where the check names none, reads
    /// a value (<see cref="TransitionRejections.ReadsAValue"/>, a field-headed
    /// path a record's check refuses) or writes an owner the module does not
    /// resolve (already TRULIC2001), so such a check names no owner a count
    /// can read.</summary>
    internal static (RejectionForm Form, string Owner)? DeclaredOwner(CheckClause check, ModuleAnalysis analysis) =>
        TransitionRejections.ReadsAValue(check.RejectsExpr, analysis.Typed)
            ? null
            : Resolve(check.RejectsExpr) switch
            {
                { Owner: null } inline => (inline, string.Empty),
                { } form when WrittenOwner(form, analysis.RejectionScope) is { } owner
                    => (form, OwnerKey(owner.DeclaringModule, owner.Name)),
                _ => null,
            };

    /// <summary>The identity <see cref="DeclaredOwner"/> gives the owner
    /// <paramref name="name"/> that <paramref name="module"/> declares.</summary>
    internal static string OwnerKey(string? module, string name) => $"{module}.{name}";

    /// <summary>
    /// The domain a rejection owner's NAME denotes: a declared error the
    /// module can see, a built-in error union, or the inline rejections of a
    /// visible constrained alias (#751). A built-in carries no AST
    /// declaration, so the name-keyed index cannot hold it and asking it alone
    /// would call every built-in channel unknown.
    /// </summary>
    internal static VariantDomain? ErrorDomainFor(string name, VariantDomainIndex index) =>
        DeclaredErrorDomainFor(name, index) ?? index.AliasRejectionsOf(name);

    /// <summary>
    /// Whether a record check's rejection <paramref name="form"/> reads a
    /// field of the record, rather than naming a rejection: a path, or the
    /// head of a payload call, whose first segment is a field. A dotted name
    /// is a member path exactly when its head is a value (language reference,
    /// "Qualified names"), whatever else shares its name, except where the
    /// field holds the type of its own name and the path names one of that
    /// type's variants (Color Color). A named construction (<c>E.M { … }</c>)
    /// always names its owner. The typer reads this to type the head as a
    /// value, and every rule then reads the table
    /// (<see cref="TransitionRejections.ReadsAValue"/>, D38).
    /// </summary>
    internal static bool FieldHeaded(
        AstNode form, Func<string, bool> isField, Func<string, TypeRef?> fieldType, ModuleAnalysis analysis) =>
        (form is CallExpr call ? call.Target : form) is QualifiedIdentifierExpr { Parts.Count: >= 2 } path
        && isField(path.Parts[0])
        && Resolve(form) is { Owner: not null }
        && !Binding.ValueHeadedQualifiedNames.KeepsTheStaticReading(path.Parts, fieldType(path.Parts[0]), analysis);

    /// <summary>The domain <paramref name="name"/> denotes as a whole ERROR
    /// TYPE: a declared error or a built-in error union, never an alias. A
    /// <c>rejects</c> clause may name a whole error type, and an alias only
    /// one rejection at a time (#751).</summary>
    internal static VariantDomain? DeclaredErrorDomainFor(string name, VariantDomainIndex index)
    {
        if (index.DomainOf(name) is { } declared)
            return declared;
        foreach (var builtIn in VariantDomains.BuiltInErrorDomains)
            if (string.Equals(builtIn.Name, name, StringComparison.Ordinal))
                return builtIn;
        return null;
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
