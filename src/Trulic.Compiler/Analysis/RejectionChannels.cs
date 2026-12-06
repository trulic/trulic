using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The rejections a constrained alias's checks name (#751). A check names
/// either a declared error member (<c>rejects RadiusError.NotPositive</c>) or a
/// name of its own (<c>rejects OutOfRange("a wire id is 32 bits")</c>). A name
/// of its own is an INLINE rejection: a real error member, scoped to the alias,
/// written <c>WireId.OutOfRange</c>, and bare where exactly one visible alias
/// declares the name. The text in parentheses is its message, not a payload.
/// A shape's or an entity's check names one the same way, scoped to the
/// record (<c>Account.Negative</c>).
/// </summary>
internal static class AliasRejectionKinds
{
    /// <summary>The stable identity of an inline rejection: the declaring
    /// module, the alias and the name. A declared member's identity has the
    /// same three parts, with the error type in the middle.</summary>
    public static string IdentityOf(string module, string alias, string variant) =>
        $"{module}.{alias}.{variant}";

    /// <summary>
    /// The identity a check's rejection carries at run time
    /// (<c>AliasValidationException.RejectionKind</c>): module, alias and
    /// name for an inline name, module, error and member for a declared one.
    /// </summary>
    public static string? CheckIdentity(
        AstNode rejectsExpr, string module, string alias, RejectionScope scope) =>
        RejectionForms.Resolve(rejectsExpr) is { Owner: null } form
            ? IdentityOf(module, alias, form.Variant)
            : RejectionForms.IdentityOf(rejectsExpr, scope);

    /// <summary>
    /// The identity an alias's verify row names: a bare name is the inline
    /// rejection of the first alias on the chain whose check declares it, and
    /// a qualified one resolves as anywhere else. A bare name no check declares
    /// keeps its spelling, which matches no identity.
    /// </summary>
    public static string? RowIdentity(
        AstNode rowValue,
        IReadOnlyList<(string Module, TypeAliasDecl Alias)> chain,
        RejectionScope scope)
    {
        if (RejectionForms.Resolve(rowValue) is not { Owner: null } form)
            return RejectionForms.IdentityOf(rowValue, scope);
        foreach (var (module, alias) in chain)
            foreach (var check in alias.Checks)
                if (RejectionForms.Resolve(check.RejectsExpr) is { Owner: null } declared
                    && string.Equals(declared.Variant, form.Variant, StringComparison.Ordinal))
                    return IdentityOf(module, alias.Name, form.Variant);
        return form.Variant;
    }

    /// <summary>The alias and every alias on its base chain, each with the
    /// module that declares it, outermost first.</summary>
    public static IReadOnlyList<(string Module, TypeAliasDecl Alias)> ChainOf(
        TypeAliasDecl alias, ModuleDecl module, ModuleAnalysis analysis)
    {
        var chain = new List<(string, TypeAliasDecl)> { (module.Name, alias) };
        foreach (var declaration in analysis.AliasDeclarationsOf(alias.BaseType))
            if (declaration.Declaration is TypeAliasDecl further)
                chain.Add((declaration.Module.Name, further));
        return chain;
    }

    /// <summary>
    /// The owners the checks of <paramref name="alias"/>, declared in
    /// <paramref name="aliasModule"/>, name, in the order the checks first
    /// name them, each narrowed to the kinds the checks name: the alias's own
    /// inline rejections, or the domain a written owner denotes in the
    /// alias's module (<see cref="RejectionForms.WrittenOwner"/>), one per
    /// declaration. Null when the alias has no check, when a check names no
    /// rejection (a bare text), or when an owner names no error domain. Two
    /// owners may declare a member of one name: a handling-form arm then names
    /// its owner (<c>Low.Bad</c>), and a bare one is TRULIC2170.
    /// </summary>
    public static IReadOnlyList<VariantDomain>? HandledOwners(
        TypeAliasDecl alias, ModuleDecl aliasModule, ModuleAnalysis analysis)
    {
        if (alias.Checks.Count == 0)
            return null;
        var scope = RejectionChannels.ScopeOf(aliasModule, analysis);
        var owners = new List<(VariantDomain Domain, HashSet<string> Named)>();
        foreach (var check in alias.Checks)
        {
            if (RejectionForms.Resolve(check.RejectsExpr) is not { } form)
                return null;
            var owner = form.Owner is null
                ? DomainOf(aliasModule.Name, alias)
                : RejectionForms.WrittenOwner(form, scope);
            if (owner is not { IsError: true })
                return null;
            var at = owners.FindIndex(entry => entry.Domain.SameAs(owner));
            if (at < 0)
            {
                owners.Add((owner, new HashSet<string>(StringComparer.Ordinal)));
                at = owners.Count - 1;
            }
            owners[at].Named.Add(form.Variant);
        }
        return owners
            .Select(entry => entry.Domain.EffectiveVariants.All(v => entry.Named.Contains(v.Name))
                ? entry.Domain
                : entry.Domain with
                {
                    EffectiveVariants = entry.Domain.EffectiveVariants.Where(v => entry.Named.Contains(v.Name)).ToList(),
                })
            .ToList();
    }

    /// <summary>
    /// The owners the checks of a declaration (an alias, a shape or an entity)
    /// name, in the order the checks first name them, each with the first form
    /// that names it. A check names the declaration's own rejections where its
    /// head is bare or resolves to <paramref name="ownKey"/>, the identity
    /// <paramref name="read"/> gives the declaration itself, however it is
    /// spelled (<c>Zed.Small</c> or <c>Test.M.Zed.Small</c> in <c>Zed</c>'s
    /// checks); those key as the empty string, and any other owner keys as its
    /// identity. <paramref name="read"/> gives a check's rejection and its
    /// owner's identity, or null where the check names no owner it resolves (a
    /// text, or an owner nothing declares), which sets <c>Unnamed</c>. The one
    /// reading of the owners <c>Create</c> rejects with: the one owner's type,
    /// or the <c>CreateRejection</c> union of several.
    /// </summary>
    public static (IReadOnlyList<(string Key, RejectionForm Form)> Owners, bool Unnamed) CreateRejectionOwners(
        string ownKey, IReadOnlyList<CheckClause> checks, Func<CheckClause, (RejectionForm Form, string Owner)?> read)
    {
        var owners = new List<(string Key, RejectionForm Form)>();
        var unnamed = false;
        foreach (var check in checks)
        {
            if (read(check) is not { } named)
            {
                unnamed = true;
                continue;
            }
            var own = named.Form.Owner is null || string.Equals(named.Owner, ownKey, StringComparison.Ordinal);
            var key = own ? string.Empty : named.Owner;
            if (!owners.Any(o => string.Equals(o.Key, key, StringComparison.Ordinal)))
                owners.Add((key, named.Form));
        }
        return (owners, unnamed);
    }

    /// <summary>Whether <paramref name="check"/> names a rejection of its own
    /// rather than a member of a declared error.</summary>
    public static bool IsInline(CheckClause check) =>
        RejectionForms.Resolve(check.RejectsExpr) is { Owner: null };

    /// <summary>
    /// A shape or an entity that has checks, by name: its checks may name
    /// inline rejections as an alias's do, scoped to the record
    /// (<c>Account.Negative</c>). Null for any other declaration.
    /// </summary>
    public static (string Kind, string Name, IReadOnlyList<CheckClause> Checks, IReadOnlyList<FieldDecl> Fields)?
        CheckedRecordOf(AstNode declaration) => declaration switch
        {
            ShapeDecl { Checks.Count: > 0 } shape => ("shape", shape.Name, shape.Checks, shape.Fields),
            EntityDecl { Checks.Count: > 0 } entity => ("entity", entity.Name, entity.Checks, entity.Fields),
            _ => null,
        };

    /// <summary>
    /// The domain of the alias's inline rejections, or null when every check
    /// names a declared member (or the alias has no check). Each name is a
    /// member with no fields, in the order the checks first name it.
    /// </summary>
    public static VariantDomain? DomainOf(string declaringModule, TypeAliasDecl alias) =>
        DomainOf(declaringModule, alias.Name, alias.Checks);

    /// <summary>
    /// The domain of the inline rejections the checks of
    /// <paramref name="owner"/> (an alias, a shape or an entity) name, or
    /// null when they name none.
    /// </summary>
    public static VariantDomain? DomainOf(string declaringModule, string owner, IReadOnlyList<CheckClause> checks)
    {
        var variants = new List<UnionVariant>();
        foreach (var check in checks)
        {
            if (RejectionForms.Resolve(check.RejectsExpr) is not { Owner: null } form)
                continue;
            if (variants.Any(v => string.Equals(v.Name, form.Variant, StringComparison.Ordinal)))
                continue;
            variants.Add(new UnionVariant(form.Variant, [], null, check.RejectsExpr.Location));
        }
        return variants.Count == 0
            ? null
            : new VariantDomain(owner, IsError: true, variants)
            {
                DeclaringModule = declaringModule,
                IsAliasRejection = true,
            };
    }

    /// <summary>
    /// The message a check states for its rejection: the <c>because</c> text,
    /// or else the string written in parentheses after an inline name. It
    /// reaches the host exception, the hover and the docs (#751).
    /// </summary>
    public static string? MessageOf(CheckClause check) =>
        check.Because
        ?? (check.RejectsExpr is CallExpr { Arguments: [LiteralExpr { Kind: LiteralKind.String } literal, ..] }
            ? literal.RawValue
            : null);

    /// <summary>
    /// The rejection a check names, resolved in the scope of the module that
    /// declares the alias: the alias's own inline domain, or the declared error
    /// the qualified owner names. Null when the owner names nothing visible.
    /// </summary>
    public static RejectionKind? KindOf(
        CheckClause check, string declaringModule, TypeAliasDecl alias, RejectionScope ownerScope) =>
        KindOf(check.RejectsExpr, declaringModule, alias.Name, alias.Checks, ownerScope);

    /// <summary>The rejection a check of a checked type (an alias, a shape or
    /// an entity) names, as for an alias.</summary>
    public static RejectionKind? KindOf(
        CheckClause check, string declaringModule, CheckedType type, RejectionScope ownerScope) =>
        KindOf(check.RejectsExpr, declaringModule, type.Name, type.Checks, ownerScope);

    /// <summary>The rejection <paramref name="head"/> names in a check or a
    /// verify row of <paramref name="owner"/>: a bare name its own inline
    /// rejection, a qualified one the owner it writes.</summary>
    public static RejectionKind? KindOf(
        AstNode head, string declaringModule, string owner, IReadOnlyList<CheckClause> checks,
        RejectionScope ownerScope)
    {
        if (RejectionForms.Resolve(head) is not { } form)
            return null;
        if (form.Owner is null)
        {
            var own = DomainOf(declaringModule, owner, checks);
            return own?.Variant(form.Variant) is { } inline ? new RejectionKind(own, inline) : null;
        }
        var target = RejectionForms.ResolveTarget(head, form.OwnerType, ownerScope);
        return target is { Domain: { } domain, Member: { } member } ? new RejectionKind(domain, member) : null;
    }
}

/// <summary>One rejection: a member of an error type or of an alias's inline
/// rejections, with the domain that declares it.</summary>
internal sealed record RejectionKind(VariantDomain Group, UnionVariant Variant)
{
    /// <summary>The module-qualified identity: module, owner, member.</summary>
    public string Identity => $"{Group.DeclaringModule}.{Group.Name}.{Variant.Name}";

    /// <summary>The spelling an author writes: <c>Owner.Member</c>.</summary>
    public string Spelling => $"{Group.Name}.{Variant.Name}";

    /// <summary>Whether two kinds are the same member of the same declared
    /// owner.</summary>
    public bool SameAs(RejectionKind other) =>
        Group.SameAs(other.Group)
        && string.Equals(Variant.Name, other.Variant.Name, StringComparison.Ordinal);
}

/// <summary>Why one channel of a <c>rejects</c> clause names nothing usable.</summary>
internal enum ChannelProblem
{
    /// <summary>The channel resolves.</summary>
    None,

    /// <summary>The name is not an error type, and no visible alias names a
    /// rejection by it. The type checker's existing TRULIC2004 path owns
    /// it.</summary>
    NotAnError,

    /// <summary>The name is a constrained alias. An alias is not an error
    /// type: a clause names one of its rejections, <c>WireId.OutOfRange</c>.</summary>
    AliasAsWhole,

    /// <summary><c>Owner.Name</c> where the owner declares no such
    /// rejection, or is a type or behind a module qualifier and declares no
    /// rejections.</summary>
    UnknownMember,

    /// <summary>A qualified owner, <c>L.E.Low</c>, whose qualifier binds the
    /// type and whose import does not bring it in (TRULIC2001, as for a
    /// check's head).</summary>
    UnknownOwner,

    /// <summary>A qualified owner, <c>L.Ee</c>, whose qualifier names a module
    /// that declares no type of that name.</summary>
    UnknownType,

    /// <summary><c>Z.E</c> or <c>Z.E.Low</c>, where the name starts with no
    /// module qualifier and no type the module or its imports declare
    /// (TRULIC2001, as for a check's head).</summary>
    UnresolvedOwner,

    /// <summary>A bare name more than one visible alias declares.</summary>
    Ambiguous,
}

/// <summary>One channel of a <c>rejects</c> clause, resolved: a whole error
/// type (<see cref="Member"/> null), or one member of an error type or of an
/// alias's inline rejections.</summary>
internal sealed record ChannelEntry(
    TypeRef Written,
    VariantDomain? Group,
    UnionVariant? Member,
    ChannelProblem Problem,
    IReadOnlyList<VariantDomain> Candidates)
{
    /// <summary>For <see cref="ChannelProblem.UnknownOwner"/> and
    /// <see cref="ChannelProblem.UnknownType"/>, the owner the
    /// clause wrote behind its qualifier: <see cref="RejectionForm.Owner"/>
    /// holds the qualifier and the type. For
    /// <see cref="ChannelProblem.UnresolvedOwner"/>, the owner as written,
    /// before the member.</summary>
    public RejectionForm? Owner { get; init; }

    /// <summary>For <see cref="ChannelProblem.UnknownType"/>, the module the
    /// qualifier names.</summary>
    public string? OwnerModule { get; init; }

    /// <summary>The kinds this channel carries.</summary>
    public IEnumerable<RejectionKind> Kinds =>
        Group is null
            ? []
            : Member is not null
                ? [new RejectionKind(Group, Member)]
                : Group.EffectiveVariants.Select(v => new RejectionKind(Group, v));
}

/// <summary>
/// Every channel a function's <c>rejects</c> clause names (#751):
/// <c>rejects MathError | WireId.OutOfRange</c>. The set is closed: the
/// function may reject with these kinds and no other, and a caller that
/// propagates them names each one (set inclusion).
/// </summary>
internal sealed class ChannelSet
{
    public ChannelSet(IReadOnlyList<ChannelEntry> entries)
    {
        Entries = entries;
        var groups = new List<VariantDomain>();
        var kinds = new List<RejectionKind>();
        foreach (var entry in entries)
        {
            if (entry.Group is null)
                continue;
            if (!groups.Any(g => g.SameAs(entry.Group)))
                groups.Add(entry.Group);
            foreach (var kind in entry.Kinds)
                if (!kinds.Any(k => k.SameAs(kind)))
                    kinds.Add(kind);
        }
        Groups = groups;
        Kinds = kinds;
    }

    /// <summary>A set with no channel: the function rejects nothing.</summary>
    public static ChannelSet Empty { get; } = new([]);

    public IReadOnlyList<ChannelEntry> Entries { get; }

    /// <summary>The distinct owners of the kinds, in the order written. One
    /// owner emits as that owner's own type; more emit as a generated union.</summary>
    public IReadOnlyList<VariantDomain> Groups { get; }

    /// <summary>Every kind the set carries, distinct, in the order written.</summary>
    public IReadOnlyList<RejectionKind> Kinds { get; }

    public bool IsEmpty => Entries.Count == 0;

    /// <summary>Whether a channel failed to resolve.</summary>
    public bool HasProblem => Entries.Any(e => e.Problem != ChannelProblem.None);

    /// <summary>Whether the set carries <paramref name="kind"/>.</summary>
    public bool Carries(RejectionKind kind) => Kinds.Any(k => k.SameAs(kind));

    /// <summary>Whether the set carries <paramref name="variant"/> of
    /// <paramref name="group"/>.</summary>
    public bool Carries(VariantDomain group, string variant) =>
        Kinds.Any(k => k.Group.SameAs(group) && string.Equals(k.Variant.Name, variant, StringComparison.Ordinal));

    /// <summary>The kinds named <paramref name="variant"/>, for a bare
    /// spelling: one is a resolution, more is an ambiguity.</summary>
    public IReadOnlyList<RejectionKind> KindsNamed(string variant) =>
        Kinds.Where(k => string.Equals(k.Variant.Name, variant, StringComparison.Ordinal)).ToList();

    /// <summary>The kinds of <paramref name="other"/> this set does not
    /// carry: empty when <paramref name="other"/> is included.</summary>
    public IReadOnlyList<RejectionKind> Missing(ChannelSet other) =>
        other.Kinds.Where(k => !Carries(k)).ToList();

    /// <summary>The written clause, as an author reads it: <c>A | B.K</c>.</summary>
    public string Spelling => string.Join(" | ", Entries.Select(e => e.Written.Name));

    /// <summary>Whether the clause lists channels instead of one whole error.</summary>
    public bool ListsChannels =>
        Groups.Count > 1
        || Entries.Any(entry => entry.Member is not null || entry.Group is { IsAliasRejection: true });
}

/// <summary>The verdict on one written rejection head
/// (<see cref="RejectionHeads.Judge(RejectionForm, ChannelSet, RejectionScope)"/>).</summary>
internal enum HeadVerdict
{
    /// <summary>The head names one kind the subject's channels carry.</summary>
    Resolved,

    /// <summary>A bare head two or more carried kinds have the name of
    /// (TRULIC2170).</summary>
    Ambiguous,

    /// <summary>The head names no kind the channels carry: a bare name none
    /// of them has, or a member of a written owner outside the set
    /// (TRULIC3004).</summary>
    Outside,

    /// <summary>A written owner no visible type declares.</summary>
    UnknownOwner,

    /// <summary>A written owner that declares no such member.</summary>
    UnknownMember,

}

/// <summary>Where a rejection head is written, as
/// <see cref="RejectionHeads.OwnedRejectionAt"/> reads it: a function's
/// channels (empty with no clause, then the functions it calls bare), or an
/// alias's or a record's own check or verify row.</summary>
internal sealed record RejectionHeadSite(
    ChannelSet? Channels = null,
    ISet<string>? BareFunctions = null,
    CheckedType? OwnType = null,
    string? OwnModule = null);

/// <summary>The reading of a clause-free <c>reject</c> head
/// (<see cref="RejectionHeads.ReadClauseFreeReject"/>): a value, or a rejection
/// form and its unclosed judgment.</summary>
internal sealed record ClauseFreeRejectReading(RejectionForm? Form, HeadJudgment? Judged)
{
    /// <summary>A head the binder reads as a value: it throws that value.</summary>
    public static readonly ClauseFreeRejectReading Value = new(null, null);

    /// <summary>The alias's or the record's rejection the head names, which it
    /// throws under its owner; null for a value or any other form.</summary>
    public RejectionKind? OwnedRejection =>
        Judged is { Verdict: HeadVerdict.Resolved, Kind: { Group.IsAliasRejection: true } kind } ? kind : null;
}

/// <summary>The judgment of one written rejection head: the verdict, the kind
/// it names (also for a member outside the set, where one is known), the
/// candidates of an ambiguous bare head, and the owner the head wrote.</summary>
internal sealed record HeadJudgment(
    HeadVerdict Verdict,
    RejectionForm Form,
    RejectionKind? Kind,
    IReadOnlyList<RejectionKind> Candidates,
    VariantDomain? WrittenOwner);

/// <summary>
/// The single owner of the judgment of a written rejection head against the
/// channels of its subject (language reference §4.2): a check, a
/// <c>reject</c>, a verify row, a handling arm. Every consumer — the typer's
/// slot, the contract rules, the row rule, the manifest and the emitter —
/// reads this answer, so none of them picks a channel of its own.
/// <list type="bullet">
///   <item>A BARE head is the one distinct carried kind of that name: one
///   resolves it, two are ambiguous, none is outside the set. Reading only
///   the first channel, or a channel's name, is the defect this replaces.</item>
///   <item>A QUALIFIED head resolves its whole written owner in the module's
///   scope (a module qualifier and the type as a pair), and is then a member
///   of the set or outside it.</item>
/// </list>
/// </summary>
internal static class RejectionHeads
{
    /// <summary>A rejection whose written owner no visible type declares
    /// (TRULIC2001, the code a row's unknown owner draws), at the head. A
    /// module qualifier reaches only the names its import brings in (language
    /// reference §4.2, §6.1.3).</summary>
    internal static Diagnostics.Diagnostic UnknownOwner(RejectionForm form, string subject, SourceLocation at) =>
        new(
            Diagnostics.DiagnosticCodes.UndefinedType,
            $"Rejection '{form.Spelling}' in {subject} names '{form.Owner}', which is not a declared error type.",
            Diagnostics.DiagnosticSeverity.Error,
            at)
        {
            Help = form.OwnerPrefix is { } prefix
                ? $"'{prefix}' does not bring '{form.OwnerType}' into scope. A qualifier reaches only the names its import brings in."
                : null,
        };

    /// <param name="scope">The scope of the module that writes the head: a
    /// written owner resolves there, its module qualifier and type as a pair
    /// (<see cref="RejectionForms.WrittenOwner"/>), so no reader resolves an
    /// owner by its last segment alone.</param>
    public static HeadJudgment Judge(
        RejectionForm form, ChannelSet channels, RejectionScope scope)
    {
        if (form.Owner is null)
        {
            var named = channels.KindsNamed(form.Variant);
            return named.Count switch
            {
                1 => new HeadJudgment(HeadVerdict.Resolved, form, named[0], [], null),
                0 => new HeadJudgment(HeadVerdict.Outside, form, null, [], null),
                _ => new HeadJudgment(HeadVerdict.Ambiguous, form, null, named, null),
            };
        }

        if (RejectionForms.WrittenOwner(form, scope) is not { } written)
            return new HeadJudgment(HeadVerdict.UnknownOwner, form, null, [], null);
        if (written.Variant(form.Variant) is not { } member)
            return new HeadJudgment(HeadVerdict.UnknownMember, form, null, [], written);
        var kind = new RejectionKind(written, member);
        return channels.Kinds.FirstOrDefault(k => k.SameAs(kind)) is { } carried
            ? new HeadJudgment(HeadVerdict.Resolved, form, carried, [], written)
            : new HeadJudgment(HeadVerdict.Outside, form, kind, [], written);
    }

    /// <summary>
    /// The judgment of a bare head that no <c>rejects</c> clause closes: a
    /// function's <c>check</c> when the function declares no clause (language
    /// reference §4.2). The emitter builds the head as a value, so it names the
    /// one visible union or error that declares the case: one resolves it, two
    /// are ambiguous (TRULIC2133), none is outside every declaration. Where no
    /// union or error declares it, it names the one alias's or record's
    /// rejection of that name, and two are ambiguous (TRULIC2170). A type
    /// case is its type's constructor and a built-in union is no declaration,
    /// so neither is a candidate. A qualified head names the member of the
    /// owner it writes (<see cref="RejectionForms.WrittenOwner"/>): no set
    /// leaves it outside, and an owner or a member no declaration has stays
    /// unknown.
    /// </summary>
    public static HeadJudgment JudgeUnclosed(RejectionForm form, RejectionScope scope)
    {
        if (form.Owner is not null)
        {
            var judged = Judge(form, ChannelSet.Empty, scope);
            return judged is { Verdict: HeadVerdict.Outside, Kind: not null }
                ? judged with { Verdict = HeadVerdict.Resolved }
                : judged;
        }
        var named = new List<RejectionKind>();
        var candidates = scope.Domains.CaseCandidates(form.Variant);
        foreach (var domain in candidates.Domains)
            if (domain.DeclaringModule is { } declaring
                && !string.Equals(declaring, VariantDomains.BuiltInModule, StringComparison.Ordinal)
                && domain.Variant(form.Variant) is { } variant
                && UnionCases.TypeOf(variant) is null
                && !named.Any(kind => kind.Group.SameAs(domain)))
                named.Add(new RejectionKind(domain, variant));
        // A name no union or error declares as a case is the rejection of the
        // one alias or record that does, which the emitter spells under its
        // owner. A type case or a built-in case of the name is no candidate.
        if (named.Count == 0)
            foreach (var owner in candidates.AliasRejections)
                if (owner.Variant(form.Variant) is { } rejection && !named.Any(kind => kind.Group.SameAs(owner)))
                    named.Add(new RejectionKind(owner, rejection));
        return named.Count switch
        {
            1 => new HeadJudgment(HeadVerdict.Resolved, form, named[0], [], null),
            0 => new HeadJudgment(HeadVerdict.Outside, form, null, [], null),
            _ => new HeadJudgment(HeadVerdict.Ambiguous, form, null, named, null),
        };
    }

    /// <summary>
    /// The alias's or record's rejection <paramref name="head"/> names where it
    /// is written, or null: under a function's clause the one channel that
    /// carries it (<see cref="Judge"/>), in a clause-free function's check the
    /// unclosed judgment (<see cref="JudgeUnclosed"/>), and in an alias's or a
    /// record's check or row its own rejection or the owner it writes
    /// (<see cref="AliasRejectionKinds.KindOf(AstNode, string, string, IReadOnlyList{CheckClause}, RejectionScope)"/>).
    /// The emitter spells the head from the same judgments, so such a rejection
    /// is named, never built: a braced head is refused wherever this answers.
    /// </summary>
    public static RejectionKind? OwnedRejectionAt(AstNode head, RejectionHeadSite site, RejectionScope scope)
    {
        if (RejectionForms.Resolve(head) is not { } form)
            return null;
        var kind = site switch
        {
            { OwnType: { } own } => AliasRejectionKinds.KindOf(head, site.OwnModule!, own.Name, own.Checks, scope),
            { Channels: { IsEmpty: false } channels } => Judge(form, channels, scope) is { Verdict: HeadVerdict.Resolved } judged ? judged.Kind : null,
            { BareFunctions: { } functions } => UnclosedHead(head, functions) is { } unclosed
                && JudgeUnclosed(unclosed, scope) is { Verdict: HeadVerdict.Resolved } judged ? judged.Kind : null,
            _ => null,
        };
        return kind is { Group.IsAliasRejection: true } ? kind : null;
    }

    /// <summary>The heads of <paramref name="function"/>'s checks that no
    /// clause closes (<see cref="JudgeUnclosed"/>): none when the function
    /// declares one. A bare call whose name is also a function the module
    /// calls bare is that call.</summary>
    public static IEnumerable<(AstNode Head, RejectionForm Form)> UnclosedHeads(
        FunctionDecl function, ModuleAnalysis analysis)
    {
        if (ExternContracts.GetEffectiveRejects(function) is not null)
            yield break;
        foreach (var check in function.Checks)
            foreach (var leaf in Binding.ResultFlow.Leaves(check.RejectsExpr))
                if (analysis.ClauseFreeReject(leaf).Form is { } form)
                    yield return (leaf, form);
    }

    /// <summary>
    /// The one reading of the head of a <c>reject</c> in a function with no
    /// <c>rejects</c> clause, which the contract rule, the visibility walk and
    /// the emitter read through <see cref="ModuleAnalysis.ClauseFreeReject"/>
    /// (language reference §4.2). The head is a value where the binder reads
    /// it as one: a name bound to a value, a call on a value, a call whose
    /// target, bare or qualified, the typed table binds to a declaration (a
    /// function or a constructor), a bare call to a function the module calls
    /// bare, or no rejection form at all. Any other head is a rejection form,
    /// judged as no clause closes it (<see cref="JudgeUnclosed"/>), whatever
    /// value shares its spelling.
    /// </summary>
    public static ClauseFreeRejectReading ReadClauseFreeReject(AstNode head, ModuleAnalysis analysis)
    {
        if (ReadsValue(head, analysis)
            || UnclosedHead(head, analysis.BareFunctionNames) is not { } form)
            return ClauseFreeRejectReading.Value;
        return new ClauseFreeRejectReading(form, JudgeUnclosed(form, analysis.RejectionScope));
    }

    /// <summary>The kinds a verify row may observe from the function's own throwing checks.</summary>
    internal static ChannelSet ThrowingCheckKinds(FunctionDecl function, ModuleAnalysis analysis)
    {
        if (ExternContracts.GetEffectiveRejects(function) is not null)
            return ChannelSet.Empty;
        var entries = new List<ChannelEntry>();
        foreach (var head in function.Checks.SelectMany(check => Binding.ResultFlow.Leaves(check.RejectsExpr)))
        {
            if (analysis.ClauseFreeReject(head).Judged is
                { Verdict: HeadVerdict.Resolved, Kind: { Group: { IsError: true } or { IsAliasRejection: true } } kind })
                entries.Add(new ChannelEntry(TypeRef.Simple(kind.Spelling), kind.Group, kind.Variant, ChannelProblem.None, []));
            else if (analysis.Typed.TypeOf(head) is { } type && TransitionRejections.ValueError(type, analysis) is { } error)
                entries.Add(new ChannelEntry(TypeRef.Simple(error.Name), error, null, ChannelProblem.None, []));
        }
        return new ChannelSet(entries);
    }

    internal static bool RefusesForeignOwnedRow(RejectionTarget target, bool isFunction) =>
        ObligationPolicy.ObligationPolicyFunctions.RefuseForeignOwnedRow(
            isFunction, target.Kind == RejectionTargetKind.ForeignOwner, target.Domain?.IsAliasRejection == true);

    internal static bool ReadsValue(AstNode head, ModuleAnalysis analysis) =>
        TransitionRejections.ReadsAValue(head, analysis.Typed)
        || analysis.Typed.SymbolOf(head) is Binding.Symbol.Example or Binding.Symbol.Member { ExampleOwner: not null }
        || head is CallExpr call && analysis.Typed.SymbolOf(call.Target) is Binding.Symbol.Declaration;

    internal static bool HasBoundValueSource(AstNode head, ModuleAnalysis analysis) =>
        ReadsValue(head, analysis)
        && (head is not CallExpr call || analysis.Typed.SymbolOf(call.Target) is not null);

    internal static bool RefusesParameterCheckHead(AstNode head, FunctionDecl function) =>
        head is IdentifierExpr identifier && function.Params.Any(parameter => parameter.Name == identifier.Name);

    /// <summary>Whether the existing bound results can move into a function check's rejection head.</summary>
    internal static bool FitsCheckHead(AstNode head, FunctionDecl function, ModuleAnalysis analysis)
    {
        if (RefusesParameterCheckHead(head, function))
            return false;
        var channels = RejectionChannels.Of(function, analysis.RejectionDomains);
        if (channels.IsEmpty || channels.HasProblem)
            return false;

        var hasResult = false;
        foreach (var leaf in Binding.ResultFlow.Leaves(head))
        {
            hasResult = true;
            if (!ReadsValue(leaf, analysis) && RejectionForms.Resolve(leaf) is { } member)
            {
                if (Judge(member, channels, analysis.RejectionScope) is not { Verdict: HeadVerdict.Resolved, Kind: { } kind }
                    || kind.Group.IsAliasRejection && leaf is ConstructExpr or CallExpr { Arguments.Count: > 0 })
                    return false;
            }
            else if (analysis.Typed.TypeOf(leaf) is null || UncarriedValueType(leaf, function, channels, analysis) is not null)
                return false;
        }
        return hasResult;
    }

    internal static RejectionKind? BareCallClash(AstNode head, FunctionDecl function, ModuleAnalysis analysis)
    {
        if (head is not CallExpr { Target: IdentifierExpr { Name: var name } }
            || !analysis.BareFunctionNames.Contains(name))
            return null;
        var judged = Judge(new RejectionForm(name, null, null, null),
            RejectionChannels.Of(function, analysis.RejectionDomains), analysis.RejectionScope);
        return judged.Kind ?? (judged.Candidates.Count > 0 ? judged.Candidates[0] : null);
    }

    /// <summary>The type of the first result that the function's channel cannot carry.</summary>
    internal static string? UncarriedValueType(
        AstNode head, FunctionDecl function, ChannelSet channels, ModuleAnalysis analysis)
    {
        if (channels.IsEmpty || channels.HasProblem)
            return null;
        if (!Binding.ResultFlow.Branches(head))
            return UncarriedType(head);

        foreach (var leaf in Binding.ResultFlow.Leaves(head))
        {
            if (!ReadsValue(leaf, analysis) && RejectionForms.Resolve(leaf) is { } member)
            {
                if (Judge(member, channels, analysis.RejectionScope) is { Verdict: HeadVerdict.Outside, Kind: { } kind })
                    return kind.Group.Name;
            }
            else if (UncarriedType(leaf) is { } type)
                return type;
        }
        return null;

        string? UncarriedType(AstNode value)
        {
            if (BareCallClash(value, function, analysis) is not null
                || !ReadsValue(value, analysis)
                    && (RejectionForms.Resolve(value) is not null || RejectionForms.IsMalformedApplication(value)))
                return null;
            if (analysis.Typed.TypeOf(value) is not { } type)
                return value switch
                {
                    ListExpr { Elements.Count: 0 } => "List",
                    NoneExpr or LiteralExpr { Kind: LiteralKind.None } => "Option",
                    _ => null,
                };
            var kinds = ErrorKinds(type, analysis, out var error);
            var carriesEveryMember = kinds.All(channels.Carries);
            return ObligationPolicy.ObligationPolicyFunctions.CarriesRejectionValue(error is not null, carriesEveryMember)
                ? null : type.Identity is BoundTypeIdentity.Case ? type.Type.Format() : error?.Name ?? type.Type.Format();
        }
    }

    internal static bool ContainsLocation(AstNode head, SourceLocation location)
    {
        var at = (location.Line, location.Column);
        return location == head.Location
            || head.End is { } end && at.CompareTo((head.Location.Line, head.Location.Column)) >= 0
                && at.CompareTo((end.Line, end.Column)) < 0;
    }

    /// <summary>The kinds a rejected value can hold, from its bound error
    /// type. The obligation rules enumerate these for bound names and calls
    /// with a bound target.</summary>
    internal static IReadOnlyList<RejectionKind> ValueKinds(AstNode head, ModuleAnalysis analysis) =>
        HasBoundValueSource(head, analysis) ? ComputedValueKinds(head, analysis) : [];

    internal static IReadOnlyList<RejectionKind> ComputedValueKinds(AstNode head, ModuleAnalysis analysis)
    {
        if (analysis.Typed.TypeOf(head) is not { } type)
            return [];
        var kinds = ErrorKinds(type, analysis, out var error);
        return error?.DeclaringModule is { } module && module != VariantDomains.BuiltInModule ? kinds : [];
    }

    private static List<RejectionKind> ErrorKinds(BoundType type, ModuleAnalysis analysis, out VariantDomain? domain)
    {
        domain = analysis.VariantDomainOf(analysis.UnionOfCase(type) ?? type, analysis.VariantInjectionScope())
            is { IsError: true } error ? error : null;
        if (domain is not { } owner)
            return [];
        if (type.Identity is BoundTypeIdentity.Case @case)
            return owner.Variant(@case.CaseName) is { } member ? [new RejectionKind(owner, member)] : [];
        return owner.EffectiveVariants.Select(member => new RejectionKind(owner, member)).ToList();
    }

    /// <summary>The form of one head that no clause closes, or null when it is
    /// a bare function call or not a rejection form.</summary>
    public static RejectionForm? UnclosedHead(AstNode head, ISet<string> bareFunctionNames)
    {
        if (RejectionForms.Resolve(head) is not { } form
            || (form.Owner is null && head is CallExpr && bareFunctionNames.Contains(form.Variant)))
            return null;
        return form;
    }

    /// <summary>Whether <paramref name="written"/> names a constrained
    /// alias's own rejection, bare or under its alias (#751), and no declared
    /// variant of that name is visible.</summary>
    public static bool NamesAliasRejection(RejectionForm written, VariantDomainIndex index) =>
        written.Owner is null
            ? index.CaseCandidates(written.Variant) is { Domains.Count: 0, AliasRejections.Count: > 0 }
            : index.AliasRejectionsOf(written.OwnerType!) is { } alias
              && alias.Declares(written.Variant)
              && RejectionForms.DeclaredErrorDomainFor(written.OwnerType!, index) is null;

    /// <summary>The channel set of one written channel — a transitions
    /// block's error type, a fact group's union, the owner a check wrote — or
    /// null when the name denotes no error domain.</summary>
    public static ChannelSet? SingleChannel(string channel, VariantDomainIndex index) =>
        RejectionForms.ErrorDomainFor(channel, index) is { } domain
            ? new ChannelSet([new ChannelEntry(TypeRef.Simple(channel), domain, null, ChannelProblem.None, [])])
            : null;

    /// <summary>The channel set of one resolved error, such as a transitions
    /// block's (<see cref="TransitionRejections.BlockError"/>), which the
    /// module that judges a row may not name.</summary>
    public static ChannelSet SingleChannel(VariantDomain error) =>
        new([new ChannelEntry(TypeRef.Simple(error.Name), error, null, ChannelProblem.None, [])]);
}

/// <summary>
/// The single owner of "which kinds does this <c>rejects</c> clause name"
/// (#751). Every consumer that needs more than the first channel's name asks
/// here, so the type checker, the row analyzer and the emitter cannot disagree
/// about a clause.
/// </summary>
internal static class RejectionChannels
{
    /// <summary>The channels <paramref name="fn"/> declares, resolved in its
    /// own module's scope. An extern's effective channel stands in for the
    /// first.</summary>
    public static ChannelSet Of(FunctionDecl fn, VariantDomainIndex index)
    {
        if (ExternContracts.GetEffectiveRejects(fn) is not { } first)
            return ChannelSet.Empty;
        var entries = new List<ChannelEntry> { Resolve(first, index) };
        foreach (var more in fn.MoreRejects)
            entries.Add(Resolve(more, index));
        return new ChannelSet(entries);
    }

    /// <summary>The channel <paramref name="written"/> names.</summary>
    public static ChannelEntry Resolve(TypeRef written, VariantDomainIndex index)
    {
        var name = written.Name;
        var dot = name.LastIndexOf('.');
        if (dot < 0)
        {
            if (RejectionForms.DeclaredErrorDomainFor(name, index) is { } whole)
            {
                return whole.IsError
                    ? new ChannelEntry(written, whole, null, ChannelProblem.None, [])
                    : new ChannelEntry(written, null, null, ChannelProblem.NotAnError, []);
            }
            if (index.AliasRejectionsOf(name) is { } aliasNamed)
                return new ChannelEntry(written, null, null, ChannelProblem.AliasAsWhole, [aliasNamed]);
            var owners = index.CaseCandidates(name).AliasRejections
                .GroupBy(d => (d.DeclaringModule, d.Name))
                .Select(g => g.First())
                .ToList();
            return owners.Count switch
            {
                1 => new ChannelEntry(written, owners[0], owners[0].Variant(name), ChannelProblem.None, []),
                0 => new ChannelEntry(written, null, null, ChannelProblem.NotAnError, []),
                _ => new ChannelEntry(written, null, null, ChannelProblem.Ambiguous, owners),
            };
        }

        // The owner resolves as a check's does (language reference, "Qualified
        // names"): a module qualifier and the type as a pair, in the module
        // that writes the clause.
        var form = new RejectionForm(name.Substring(dot + 1), name.Substring(0, dot), null, null);
        var scope = new RejectionScope(index, index.Bindings ?? ImportBindings.Empty);
        var owner = RejectionForms.WrittenOwner(form, scope);
        if (owner is { IsError: true } && owner.Variant(form.Variant) is { } member)
            return new ChannelEntry(written, owner, member, ChannelProblem.None, []);
        if (owner is not null)
            return new ChannelEntry(written, null, null, ChannelProblem.UnknownMember, [owner]);

        // A whole type behind a module qualifier: `rejects L.MathError`.
        var wholeForm = new RejectionForm(string.Empty, name, null, null);
        if (RejectionForms.WrittenOwner(wholeForm, scope) is { } qualified)
        {
            return qualified switch
            {
                { IsAliasRejection: true } => new ChannelEntry(written, null, null, ChannelProblem.AliasAsWhole, [qualified]),
                { IsError: true } => new ChannelEntry(written, qualified, null, ChannelProblem.None, []),
                _ => new ChannelEntry(written, null, null, ChannelProblem.NotAnError, []),
            };
        }

        var unresolved = new[] { form, wholeForm };

        // A qualifier that binds the type while its import leaves it out.
        foreach (var hidden in unresolved)
            if (hidden.OwnerPrefix is { } prefix && scope.Bindings.Hides(prefix, hidden.OwnerType!))
                return new ChannelEntry(written, null, null, ChannelProblem.UnknownOwner, []) { Owner = hidden };

        // A whole type the qualifier binds and brings in, which declares no
        // rejections: a shape, an enum, an alias without checks.
        if (wholeForm.OwnerPrefix is { } wholePrefix && scope.Bindings.Bind(wholePrefix, wholeForm.OwnerType!) is not null)
            return new ChannelEntry(written, null, null, ChannelProblem.NotAnError, []);

        // A qualifier that names a module whose declarations hold no such type.
        foreach (var typo in unresolved)
            if (typo.OwnerPrefix is { } prefix && scope.Bindings.ModuleOf(prefix) is { } named
                && scope.Bindings.Bind(prefix, typo.OwnerType!) is null)
                return new ChannelEntry(written, null, null, ChannelProblem.UnknownType, [])
                    { Owner = typo, OwnerModule = named };

        // A name that starts with a module qualifier or a known type names an
        // owner that is not a rejection owner: `L.Shape.N`, `Integer.Low`.
        for (var at = name.IndexOf('.'); at >= 0; at = name.IndexOf('.', at + 1))
            if (scope.Bindings.IsQualifier(name.Substring(0, at)))
                return new ChannelEntry(written, null, null, ChannelProblem.UnknownMember, []);
        return index.KnowsType(name.Substring(0, name.IndexOf('.')))
            ? new ChannelEntry(written, null, null, ChannelProblem.UnknownMember, [])
            : new ChannelEntry(written, null, null, ChannelProblem.UnresolvedOwner, []) { Owner = form };
    }

    /// <summary>
    /// The kinds of <paramref name="channels"/> a landing at
    /// <paramref name="alias"/>, declared in <paramref name="aliasModule"/>,
    /// leaves the function as (#751): each rejection a check names that the
    /// clause carries. A check whose rejection the clause does not carry keeps
    /// its throw. The emitter's <c>Land</c> and the contract obligations both
    /// read this list, so a landing the code turns into a rejection is the
    /// landing a verify row owes.
    /// <para>
    /// A check's rejection is resolved in the alias's own module and compared
    /// by identity (#714): two modules that each declare <c>error
    /// MathError</c> declare two errors, and a check of one is no rejection of
    /// a clause that names the other.
    /// </para>
    /// </summary>
    public static IReadOnlyList<RejectionKind> AcceptedAt(
        ChannelSet channels, TypeAliasDecl alias, ModuleDecl aliasModule, ModuleAnalysis analysis) =>
        AcceptedAt(channels, CheckedType.Of(alias), aliasModule, analysis);

    /// <summary>The kinds the clause carries of those a landing at
    /// <paramref name="type"/>, an alias, a shape or an entity, can reject
    /// with, as for an alias.</summary>
    public static IReadOnlyList<RejectionKind> AcceptedAt(
        ChannelSet channels, CheckedType type, ModuleDecl typeModule, ModuleAnalysis analysis)
    {
        var kinds = new List<RejectionKind>();
        if (channels.IsEmpty)
            return kinds;
        foreach (var kind in LandingKinds(type, typeModule.Name, ScopeOf(typeModule, analysis)))
            if (channels.Kinds.FirstOrDefault(k => k.SameAs(kind)) is { } carried
                && !kinds.Any(k => k.SameAs(carried)))
                kinds.Add(carried);
        return kinds;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        ModuleAnalysis, Dictionary<ModuleDecl, RejectionScope>> Scopes = new();

    /// <summary>The rejection scope of <paramref name="module"/> as
    /// <paramref name="analysis"/> sees it, built once per pair.</summary>
    internal static RejectionScope ScopeOf(ModuleDecl module, ModuleAnalysis analysis)
    {
        var byModule = Scopes.GetValue(analysis, _ => new Dictionary<ModuleDecl, RejectionScope>(RejectionSites.ReferenceComparer<ModuleDecl>.Instance));
        lock (byModule)
        {
            if (!byModule.TryGetValue(module, out var scope))
                byModule[module] = scope = RejectionScope.For(module, analysis.VisibleModules.ToList());
            return scope;
        }
    }

    /// <summary>
    /// The kinds a landing at <paramref name="type"/> (an alias, a shape or an
    /// entity) can reject with: one per check, through the alias chain is the
    /// caller's concern. Resolved in the scope of the module that declares
    /// the type.
    /// </summary>
    public static IReadOnlyList<RejectionKind> LandingKinds(
        CheckedType type, string declaringModule, RejectionScope ownerScope)
    {
        var kinds = new List<RejectionKind>();
        foreach (var check in type.Checks)
            if (AliasRejectionKinds.KindOf(check, declaringModule, type, ownerScope) is { } kind
                && !kinds.Any(k => k.SameAs(kind)))
                kinds.Add(kind);
        return kinds;
    }
}
