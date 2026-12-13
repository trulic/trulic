using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class AliasRejectionKinds
{
    public static string IdentityOf(string module, string alias, string variant) =>
        $"{module}.{alias}.{variant}";

    public static string? CheckIdentity(
        AstNode rejectsExpr, string module, string alias, RejectionScope scope) =>
        RejectionForms.Resolve(rejectsExpr) is { Owner: null } form
            ? IdentityOf(module, alias, form.Variant)
            : RejectionForms.IdentityOf(rejectsExpr, scope);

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

    public static IReadOnlyList<(string Module, TypeAliasDecl Alias)> ChainOf(
        TypeAliasDecl alias, ModuleDecl module, ModuleAnalysis analysis)
    {
        var chain = new List<(string, TypeAliasDecl)> { (module.Name, alias) };
        foreach (var declaration in analysis.AliasDeclarationsOf(alias.BaseType))
            if (declaration.Declaration is TypeAliasDecl further)
                chain.Add((declaration.Module.Name, further));
        return chain;
    }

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

    public static (IReadOnlyList<(string Key, RejectionForm Form)> Owners, bool Unnamed) CreateRejectionOwners<TCheck>(
        string ownKey, IEnumerable<TCheck> checks, Func<TCheck, (RejectionForm Form, string Owner)?> read)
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

    public static bool IsInline(CheckClause check) =>
        RejectionForms.Resolve(check.RejectsExpr) is { Owner: null };

    public static (string Kind, string Name, IReadOnlyList<CheckClause> Checks, IReadOnlyList<FieldDecl> Fields)?
        CheckedRecordOf(AstNode declaration) => declaration switch
        {
            ShapeDecl { Checks.Count: > 0 } shape => ("shape", shape.Name, shape.Checks, shape.Fields),
            EntityDecl { Checks.Count: > 0 } entity => ("entity", entity.Name, entity.Checks, entity.Fields),
            _ => null,
        };

    public static VariantDomain? DomainOf(string declaringModule, TypeAliasDecl alias) =>
        DomainOf(declaringModule, alias.Name, alias.Checks);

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

    /// <summary>As <see cref="MessageOf(CheckClause)"/>, for the written check.</summary>
    public static string? MessageOf(Syntax.Views.CheckClauseSyntax check) =>
        check.Because
        ?? (check.RejectsExpr is Syntax.Views.CallExpressionSyntax { Arguments: [Syntax.Views.LiteralExpressionSyntax { LiteralKind: LiteralKind.String } literal, ..] }
            ? literal.RawValue
            : null);

    public static string? MessageOf(CheckClause check) =>
        check.Because
        ?? (check.RejectsExpr is CallExpr { Arguments: [LiteralExpr { Kind: LiteralKind.String } literal, ..] }
            ? literal.RawValue
            : null);

    public static RejectionKind? KindOf(
        CheckClause check, string declaringModule, TypeAliasDecl alias, RejectionScope ownerScope) =>
        KindOf(check.RejectsExpr, declaringModule, alias.Name, alias.Checks, ownerScope);

    public static RejectionKind? KindOf(
        CheckClause check, string declaringModule, CheckedType type, RejectionScope ownerScope) =>
        KindOf(check.RejectsExpr, declaringModule, type.Name, type.Checks, ownerScope);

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

internal sealed record RejectionKind(VariantDomain Group, UnionVariant Variant)
{
    public string Identity => $"{Group.DeclaringModule}.{Group.Name}.{Variant.Name}";

    public string Spelling => $"{Group.Name}.{Variant.Name}";

    public bool SameAs(RejectionKind other) =>
        Group.SameAs(other.Group)
        && string.Equals(Variant.Name, other.Variant.Name, StringComparison.Ordinal);
}

internal enum ChannelProblem
{
    None,

    NotAnError,

    AliasAsWhole,

    UnknownMember,

    UnknownOwner,

    UnknownType,

    UnresolvedOwner,

    Ambiguous,
}

internal sealed record ChannelEntry(
    TypeRef Written,
    VariantDomain? Group,
    UnionVariant? Member,
    ChannelProblem Problem,
    IReadOnlyList<VariantDomain> Candidates)
{
    public RejectionForm? Owner { get; init; }

    public string? OwnerModule { get; init; }

    /// <summary>The channel as written, without type arguments.</summary>
    public string Spelling => Written.Name;

    public SourceLocation Location => Written.Location;

    public IEnumerable<RejectionKind> Kinds =>
        Group is null
            ? []
            : Member is not null
                ? [new RejectionKind(Group, Member)]
                : Group.EffectiveVariants.Select(v => new RejectionKind(Group, v));
}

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

    public static ChannelSet Empty { get; } = new([]);

    public IReadOnlyList<ChannelEntry> Entries { get; }

    public IReadOnlyList<VariantDomain> Groups { get; }

    public IReadOnlyList<RejectionKind> Kinds { get; }

    public bool IsEmpty => Entries.Count == 0;

    public bool HasProblem => Entries.Any(e => e.Problem != ChannelProblem.None);

    public bool Carries(RejectionKind kind) => Kinds.Any(k => k.SameAs(kind));

    public bool Carries(VariantDomain group, string variant) =>
        Kinds.Any(k => k.Group.SameAs(group) && string.Equals(k.Variant.Name, variant, StringComparison.Ordinal));

    public IReadOnlyList<RejectionKind> KindsNamed(string variant) =>
        Kinds.Where(k => string.Equals(k.Variant.Name, variant, StringComparison.Ordinal)).ToList();

    public IReadOnlyList<RejectionKind> Missing(ChannelSet other) =>
        other.Kinds.Where(k => !Carries(k)).ToList();

    public string Spelling => string.Join(" | ", Entries.Select(e => e.Written.Name));

    public bool ListsChannels =>
        Groups.Count > 1
        || Entries.Any(entry => entry.Member is not null || entry.Group is { IsAliasRejection: true });
}

internal enum HeadVerdict
{
    Resolved,

    Ambiguous,

    Outside,

    UnknownOwner,

    UnknownMember,

}

internal sealed record RejectionHeadSite(
    ChannelSet? Channels = null,
    ISet<string>? BareFunctions = null,
    CheckedType? OwnType = null,
    string? OwnModule = null);

internal sealed record ClauseFreeRejectReading(RejectionForm? Form, HeadJudgment? Judged)
{
    public static readonly ClauseFreeRejectReading Value = new(null, null);

    public RejectionKind? OwnedRejection =>
        Judged is { Verdict: HeadVerdict.Resolved, Kind: { Group.IsAliasRejection: true } kind } ? kind : null;
}

internal sealed record HeadJudgment(
    HeadVerdict Verdict,
    RejectionForm Form,
    RejectionKind? Kind,
    IReadOnlyList<RejectionKind> Candidates,
    VariantDomain? WrittenOwner);

internal static class RejectionHeads
{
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

    public static ClauseFreeRejectReading ReadClauseFreeReject(AstNode head, ModuleAnalysis analysis)
    {
        if (ReadsValue(head, analysis)
            || UnclosedHead(head, analysis.BareFunctionNames) is not { } form)
            return ClauseFreeRejectReading.Value;
        return new ClauseFreeRejectReading(form, JudgeUnclosed(form, analysis.RejectionScope));
    }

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
            else if (analysis.Facts.TypeOf(head) is { } type && TransitionRejections.ValueError(type, analysis) is { } error)
                entries.Add(new ChannelEntry(TypeRef.Simple(error.Name), error, null, ChannelProblem.None, []));
        }
        return new ChannelSet(entries);
    }

    internal static bool RefusesForeignOwnedRow(RejectionTarget target, bool isFunction) =>
        ObligationPolicy.ObligationPolicyFunctions.RefuseForeignOwnedRow(
            isFunction, target.Kind == RejectionTargetKind.ForeignOwner, target.Domain?.IsAliasRejection == true);

    internal static bool ReadsValue(AstNode head, ModuleAnalysis analysis) =>
        TransitionRejections.ReadsAValue(head, analysis.Facts)
        || analysis.Facts.SymbolOf(head) is Binding.Symbol.Example or Binding.Symbol.Member { ExampleOwner: not null }
        || head is CallExpr call && analysis.Facts.SymbolOf(call.Target) is Binding.Symbol.Declaration;

    internal static bool HasBoundValueSource(AstNode head, ModuleAnalysis analysis) =>
        ReadsValue(head, analysis)
        && (head is not CallExpr call || analysis.Facts.SymbolOf(call.Target) is not null);

    internal static bool RefusesParameterCheckHead(AstNode head, FunctionDecl function) =>
        head is IdentifierExpr identifier && function.Params.Any(parameter => parameter.Name == identifier.Name);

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
            else if (analysis.Facts.TypeOf(leaf) is null || UncarriedValueType(leaf, function, channels, analysis) is not null)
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
            if (analysis.Facts.TypeOf(value) is not { } type)
                return value switch
                {
                    ListExpr { Elements.Count: 0 } => "List",
                    NoneExpr or LiteralExpr { Kind: LiteralKind.None } => "Option",
                    _ => null,
                };
            var kinds = ErrorKinds(type, analysis, out var error);
            var carriesEveryMember = kinds.All(channels.Carries);
            return ObligationPolicy.ObligationPolicyFunctions.CarriesRejectionValue(error is not null, carriesEveryMember)
                ? null : type.Identity is BoundTypeIdentity.Case ? type.Name.Format() : error?.Name ?? type.Name.Format();
        }
    }

    internal static bool ContainsLocation(AstNode head, SourceLocation location)
    {
        var at = (location.Line, location.Column);
        return location == head.Location
            || head.End is { } end && at.CompareTo((head.Location.Line, head.Location.Column)) >= 0
                && at.CompareTo((end.Line, end.Column)) < 0;
    }

    internal static IReadOnlyList<RejectionKind> ValueKinds(AstNode head, ModuleAnalysis analysis) =>
        HasBoundValueSource(head, analysis) ? ComputedValueKinds(head, analysis) : [];

    internal static IReadOnlyList<RejectionKind> ComputedValueKinds(AstNode head, ModuleAnalysis analysis)
    {
        if (analysis.Facts.TypeOf(head) is not { } type)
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

    public static RejectionForm? UnclosedHead(AstNode head, ISet<string> bareFunctionNames)
    {
        if (RejectionForms.Resolve(head) is not { } form
            || (form.Owner is null && head is CallExpr && bareFunctionNames.Contains(form.Variant)))
            return null;
        return form;
    }

    public static bool NamesAliasRejection(RejectionForm written, VariantDomainIndex index) =>
        written.Owner is null
            ? index.CaseCandidates(written.Variant) is { Domains.Count: 0, AliasRejections.Count: > 0 }
            : index.AliasRejectionsOf(written.OwnerType!) is { } alias
              && alias.Declares(written.Variant)
              && RejectionForms.DeclaredErrorDomainFor(written.OwnerType!, index) is null;

    public static ChannelSet? SingleChannel(string channel, VariantDomainIndex index) =>
        RejectionForms.ErrorDomainFor(channel, index) is { } domain
            ? new ChannelSet([new ChannelEntry(TypeRef.Simple(channel), domain, null, ChannelProblem.None, [])])
            : null;

    public static ChannelSet SingleChannel(VariantDomain error) =>
        new([new ChannelEntry(TypeRef.Simple(error.Name), error, null, ChannelProblem.None, [])]);
}

internal static class RejectionChannels
{
    public static ChannelSet Of(FunctionDecl fn, VariantDomainIndex index)
    {
        if (ExternContracts.GetEffectiveRejects(fn) is not { } first)
            return ChannelSet.Empty;
        var entries = new List<ChannelEntry> { Resolve(first, index) };
        foreach (var more in fn.MoreRejects)
            entries.Add(Resolve(more, index));
        return new ChannelSet(entries);
    }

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

        if (wholeForm.OwnerPrefix is { } wholePrefix && scope.Bindings.Bind(wholePrefix, wholeForm.OwnerType!) is not null)
            return new ChannelEntry(written, null, null, ChannelProblem.NotAnError, []);

        // A qualifier that names a module whose declarations hold no such type.
        foreach (var typo in unresolved)
            if (typo.OwnerPrefix is { } prefix && scope.Bindings.ModuleOf(prefix) is { } named
                && scope.Bindings.Bind(prefix, typo.OwnerType!) is null)
                return new ChannelEntry(written, null, null, ChannelProblem.UnknownType, [])
                    { Owner = typo, OwnerModule = named };

        return scope.Bindings.HasQualifierPrefix(name) || index.KnowsType(name.Substring(0, name.IndexOf('.')))
            ? new ChannelEntry(written, null, null, ChannelProblem.UnknownMember, [])
            : new ChannelEntry(written, null, null, ChannelProblem.UnresolvedOwner, []) { Owner = form };
    }

    public static IReadOnlyList<RejectionKind> AcceptedAt(
        ChannelSet channels, TypeAliasDecl alias, ModuleDecl aliasModule, ModuleAnalysis analysis) =>
        AcceptedAt(channels, CheckedType.Of(alias), aliasModule, analysis);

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
