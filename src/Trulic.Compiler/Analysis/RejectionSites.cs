using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>A resolvable call written in a body: the call node (its identity
/// distinguishes sites that share a callee name), the optional qualifier
/// written before the name (an import alias or module path), and the short
/// callee name.</summary>
internal readonly record struct RejectionCallSite(CallExpr Call, string? Qualifier, string Name);

/// <summary>Why a <c>match</c> on a call is not the handling form
/// (<see cref="RejectionSites.WhyNoHandlingForm"/>).</summary>
public enum NoHandlingForm
{
    /// <summary>The callee declares no rejection.</summary>
    NoRejection,

    /// <summary>The callee's clause names more than one owner.</summary>
    SeveralOwners,

    /// <summary>The callee also emits.</summary>
    Emits,

    /// <summary>The callee's error domain does not resolve.</summary>
    UnresolvedErrors,
}

/// <summary>The rejecting sites under a body that no <c>match</c> handles
/// (<see cref="RejectionSites.Unhandled"/>).</summary>
internal readonly record struct UnhandledSites(
    IReadOnlyList<RejectionCallSite> Calls,
    IReadOnlyList<(CallExpr Call, TemporalMembers.Member Member)> Conversions);

/// <summary>
/// The single owner of "which operations in this body can reject". Both the
/// rejection call graph (<see cref="TypeChecker"/>, which turns the answer into
/// <see cref="Diagnostics.DiagnosticCodes.UnhandledRejection"/> /
/// <see cref="Diagnostics.DiagnosticCodes.ProjectionRejectionWithoutContract"/>)
/// and the coverage obligations (<see cref="ContractValidator"/>) read it from
/// here, so the two can never disagree about what "reject-capable" means.
/// </summary>
internal static class RejectionSites
{
    public static IEnumerable<AstNode> HeadsOf(FunctionDecl function) =>
        function.Checks.Select(c => c.RejectsExpr)
            .Concat(function.Body is null ? [] : FindRejectStatements(function.Body).Select(r => r.Error));

    public static IEnumerable<AstNode> CallRootsOf(FunctionDecl function) =>
        function.Checks.Select(c => c.RejectsExpr)
            .Concat(function.Body is null ? [] : new AstNode[] { function.Body });

    /// <summary>Calls in rejection heads propagate on their failed-check
    /// path, just as calls in the body do.</summary>
    public static UnhandledSites UnhandledInFunction(
        FunctionDecl function, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions)
    {
        var roots = CallRootsOf(function);
        var sites = roots.Select(root => Unhandled(root, conversions)).ToList();
        return new UnhandledSites(sites.SelectMany(s => s.Calls).ToList(), sites.SelectMany(s => s.Conversions).ToList());
    }

    /// <summary>Every <c>reject</c> statement under a node, via the shared
    /// <see cref="AstWalk.Children"/> surface so a reject nested in any
    /// expression or statement form is reached.</summary>
    public static IEnumerable<RejectStatement> FindRejectStatements(AstNode node)
    {
        if (node is RejectStatement reject)
            yield return reject;
        foreach (var child in AstWalk.Children(node))
            foreach (var nested in FindRejectStatements(child))
                yield return nested;
    }

    /// <summary>
    /// Yields every <see cref="CallExpr"/> that is the direct subject of a
    /// <c>match</c> read as the handling form (<see cref="MatchExpr.Handling"/>
    /// set) — these are explicitly handled. A match over a call the handling
    /// form excludes, such as a callee that both rejects and emits, handles
    /// nothing, so its call stays a rejecting site. Yields the call node itself
    /// (not its name), so the caller keys handled state on site identity, and
    /// regardless of whether the subject was written bare (<c>Parse(x)</c>) or
    /// qualified (<c>E1.Parse(x)</c>). The traversal recurses through the shared
    /// <see cref="AstWalk.Children"/> surface, so a match nested in any
    /// expression form is reached.
    /// </summary>
    public static IEnumerable<CallExpr> FindMatchSubjectCallSites(AstNode node)
    {
        if (node is MatchExpr { Subject: CallExpr subjectCall, Handling: not null })
            yield return subjectCall;
        foreach (var child in AstWalk.Children(node))
            foreach (var site in FindMatchSubjectCallSites(child))
                yield return site;
    }

    /// <summary>
    /// The rejecting sites under <paramref name="root"/> that no <c>match</c>
    /// handles: every resolvable call (<see cref="FindCallSites"/>) and every
    /// rejecting civil conversion in <paramref name="conversions"/>, less the
    /// direct subjects of a handling-form <c>match</c>. The rejection call graph
    /// (<see cref="TypeChecker"/>) and the coverage obligations
    /// (<see cref="ContractValidator"/>) both read this one collector.
    /// </summary>
    public static UnhandledSites Unhandled(
        AstNode? root, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions)
    {
        if (root is null) return new UnhandledSites([], []);
        var handled = NewCallSiteSet();
        foreach (var subject in FindMatchSubjectCallSites(root))
            handled.Add(subject);
        return new UnhandledSites(
            FindCallSites(root).Where(site => !handled.Contains(site.Call)).ToList(),
            TemporalRejectionSites.Under(root, conversions).Where(site => !handled.Contains(site.Call)).ToList());
    }

    /// <summary>
    /// Yields every resolvable call site in an expression tree: calls whose
    /// target is a bare identifier (<c>Fn(x)</c>) or a qualified identifier
    /// (<c>E1.Fn(x)</c> — an import alias or module path). UFCS member calls
    /// are lowered to bare static calls before this runs, so member-access
    /// targets carry no resolvable rejection callee.
    /// <para>
    /// The walk recurses through the shared <see cref="AstWalk.Children"/>
    /// surface — including the call's own children (target and arguments) — so
    /// a rejecter reached through any expression form (if-expression branch,
    /// list element, unary/index/table position, …) is seen.
    /// </para>
    /// </summary>
    public static IEnumerable<RejectionCallSite> FindCallSites(AstNode node)
    {
        if (node is CallExpr call)
        {
            switch (call.Target)
            {
                case IdentifierExpr id:
                    yield return new RejectionCallSite(call, null, id.Name);
                    break;
                case QualifiedIdentifierExpr qid when qid.Parts.Count >= 2:
                    yield return new RejectionCallSite(
                        call,
                        string.Join(".", qid.Parts.Take(qid.Parts.Count - 1)),
                        qid.Parts[qid.Parts.Count - 1]);
                    break;
            }
        }

        foreach (var child in AstWalk.Children(node))
            foreach (var site in FindCallSites(child))
                yield return site;
    }

    /// <summary>
    /// The handling form (language reference §4.2) of a call to
    /// <paramref name="callee"/> as a <c>match</c> subject: the callee's
    /// success type and its effective error union (<paramref name="errors"/>,
    /// <see cref="HandledErrors"/>), whose kinds the arms name. Null where
    /// <see cref="WhyNoHandlingForm"/> gives a reason, which reads the clause
    /// in <paramref name="calleeScope"/>, the scope of the callee's module.
    /// </summary>
    public static RejectionHandling? HandlingFormOf(
        FunctionDecl callee, bool emits, VariantDomainIndex calleeScope, out VariantDomain? errors)
    {
        errors = null;
        if (WhyNoHandlingForm(callee, emits, calleeScope) is not null)
            return null;
        errors = HandledErrors(callee, calleeScope)!;
        var rejects = ExternContracts.GetEffectiveRejects(callee)!;
        return new RejectionHandling(
            ExternContracts.GetSuccessType(callee),
            string.Equals(rejects.Name, errors.Name, StringComparison.Ordinal)
                ? rejects
                : new TypeRef(errors.Name, [], rejects.Location),
            errors.DeclaringModule,
            errors.EffectiveVariants.Select(v => v.Name).ToList());
    }

    /// <summary>
    /// The one decision whether a <c>match</c> on a call to
    /// <paramref name="callee"/> is the handling form (language reference
    /// §4.2), and if not, why; null when it is. The rewriter marks the form by
    /// it, the typing pass reads an unmarked tree by it, and TRULIC2028 words
    /// its remedy by it. <paramref name="calleeScope"/> is the scope of the
    /// module that declares the callee. A call of a callee that also emits is
    /// <c>Result&lt;DomainOutcome&lt;T&gt;, E&gt;</c>, whose emitted value no arm
    /// can name (<c>probes/860-b-a-match-over-a-rejecting-and-emitting-call</c>).
    /// An error domain that does not resolve gives no kind list, which would
    /// read every bare name as a binding.
    /// </summary>
    public static NoHandlingForm? WhyNoHandlingForm(FunctionDecl callee, bool emits, VariantDomainIndex calleeScope)
    {
        if (ExternContracts.GetEffectiveRejects(callee) is null)
            return NoHandlingForm.NoRejection;
        if (RejectionChannels.Of(callee, calleeScope).Groups.Count > 1)
            return NoHandlingForm.SeveralOwners;
        if (emits)
            return NoHandlingForm.Emits;
        return HandledErrors(callee, calleeScope) is null ? NoHandlingForm.UnresolvedErrors : null;
    }

    /// <summary>The words a diagnostic states <paramref name="reason"/> in,
    /// for a call that rejects; null for any other reason.</summary>
    public static string? Describe(NoHandlingForm? reason) => reason switch
    {
        NoHandlingForm.SeveralOwners => "a match does not handle a call whose rejects clause names more than one owner",
        NoHandlingForm.Emits => "a match does not handle a call that also emits",
        _ => null,
    };

    /// <summary>
    /// The error domain a <c>match</c> over a call to <paramref name="callee"/>
    /// handles, read in <paramref name="calleeScope"/>, the scope of the module
    /// that declares the callee: the one owner its <c>rejects</c> clause names,
    /// narrowed to the kinds the clause carries (#751). A clause of one whole
    /// error is that error. Null when the clause names no owner, or more than
    /// one: a match over several owners has no single union to qualify its
    /// arms against.
    /// </summary>
    public static VariantDomain? HandledErrors(FunctionDecl callee, VariantDomainIndex calleeScope)
    {
        var channels = RejectionChannels.Of(callee, calleeScope);
        if (channels.HasProblem || channels.Groups.Count != 1)
            return channels.Entries.Count == 1 && channels.HasProblem
                ? calleeScope.DomainOf(ExternContracts.GetEffectiveRejects(callee)!.Name)
                : null;
        var group = channels.Groups[0];
        return channels.Kinds.Count == group.EffectiveVariants.Count
            ? group
            : group with { EffectiveVariants = channels.Kinds.Select(k => k.Variant).ToList() };
    }

    /// <summary>The handling form of a rejecting civil conversion
    /// (<see cref="TemporalRejectionSites"/>), whose error union is built in.</summary>
    public static RejectionHandling? HandlingFormOf(TemporalMembers.Member member, SourceLocation location) =>
        member.Rejects is { } rejects
        && VariantDomains.BuiltInErrorDomains.FirstOrDefault(d =>
               string.Equals(d.Name, rejects, StringComparison.Ordinal)) is { } errors
            ? new RejectionHandling(
                new TypeRef(member.Result, [], location), new TypeRef(rejects, [], location),
                VariantDomains.BuiltInModule, errors.EffectiveVariants.Select(v => v.Name).ToList())
            : null;

    /// <summary>
    /// The error union a handling form's kinds belong to, read in the module
    /// that declares it (<see cref="RejectionHandling.ErrorsModule"/>), never
    /// by its name in the reading module: a consumer may declare a union of
    /// the same name, or not see the callee's union at all.
    /// </summary>
    public static VariantDomain? ErrorDomainOf(
        RejectionHandling handling,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        // Several owners (#751): every owner's kinds, under the name of the
        // type whose call it is.
        if (handling.Owners is { } owners)
        {
            var parts = new List<VariantDomain>();
            foreach (var form in owners)
            {
                if (ErrorDomainOf(form, moduleLookup) is not { } part)
                    return null;
                parts.Add(part);
            }
            return new VariantDomain(handling.Success.Name, IsError: true, DistinctByName(parts.SelectMany(p => p.EffectiveVariants)))
            {
                DeclaringModule = handling.ErrorsModule,
            };
        }
        if (string.Equals(handling.ErrorsModule, VariantDomains.BuiltInModule, StringComparison.Ordinal))
            return VariantDomains.BuiltInErrorDomains.FirstOrDefault(d =>
                string.Equals(d.Name, handling.Errors.Name, StringComparison.Ordinal));
        if (handling.ErrorsModule is not { } owner || !moduleLookup.TryGetValue(owner, out var module))
            return null;
        var index = VariantDomains.BuildIndex(module, null, moduleLookup);
        var domain = index.DomainOf(handling.Errors.Name) ?? index.AliasRejectionsOf(handling.Errors.Name);
        // The kinds the callee's clause carries (#751): a clause that names
        // some members of an error handles those alone.
        return domain is null || domain.EffectiveVariants.Count == handling.Kinds.Count
            ? domain
            : domain with
            {
                EffectiveVariants = domain.EffectiveVariants
                    .Where(v => handling.Kinds.Contains(v.Name)).ToList(),
            };
    }

    /// <summary>
    /// The error domain a kind arm of the handling form answers to, where the
    /// call rejects on several owners: the owner the arm's qualifier names,
    /// or for a bare arm the one owner that declares the kind (#751). A
    /// qualifier that names no owner answers to every owner's kinds, under
    /// the name of the type whose call it is. Null for a bare arm two owners
    /// declare, which TRULIC2170 reports, and for a qualifier two owners
    /// share, which only a module refused for the clash can hold. Over one
    /// error union, that union.
    /// </summary>
    public static VariantDomain? ErrorDomainOfArm(
        RejectionHandling handling,
        AstNode pattern,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        if (handling.Owners is null)
            return ErrorDomainOf(handling, moduleLookup);
        if (ArmOwner(handling, pattern) is { } owner)
            return ErrorDomainOf(owner, moduleLookup);
        return QualifierOf(pattern) is not { } qualifier || OwnersNamed(handling, qualifier) > 1
            ? null
            : ErrorDomainOf(handling, moduleLookup);
    }

    /// <summary>
    /// The owner a kind arm of a call of several owners names (#751): the one
    /// its qualifier names, as written (<c>Low.Bad</c>) or as the rewriter
    /// re-rooted it (<c>Low.Variants.Bad</c>), else for a bare arm the one
    /// owner that declares the kind. Null for a qualifier that names no
    /// owner, a qualifier two owners share (two declarations of one name, a
    /// clash TRULIC2003 or TRULIC2082 refuses), a bare name two owners
    /// declare, and a call of one owner.
    /// </summary>
    public static RejectionHandling? ArmOwner(RejectionHandling handling, AstNode pattern)
    {
        if (handling.Owners is not { } owners || MatchArmSubsumption.VariantName(pattern) is not { } variant)
            return null;
        if (QualifierOf(pattern) is { } qualifier)
            return OwnersNamed(handling, qualifier) == 1
                ? owners.First(o => string.Equals(o.Errors.Name, qualifier, StringComparison.Ordinal))
                : null;
        var declaring = owners.Where(o => o.Kinds.Contains(variant)).ToList();
        return declaring.Count == 1 ? declaring[0] : null;
    }

    private static int OwnersNamed(RejectionHandling handling, string name) =>
        handling.Owners?.Count(o => string.Equals(o.Errors.Name, name, StringComparison.Ordinal)) ?? 0;

    /// <summary>
    /// The owners of a call of several owners that declare
    /// <paramref name="variant"/>, when more than one does (#751); empty
    /// otherwise.
    /// </summary>
    public static IReadOnlyList<RejectionHandling> OwnersSharing(RejectionHandling handling, string variant) =>
        handling.Owners is { } owners && owners.Count(o => o.Kinds.Contains(variant)) > 1
            ? owners.Where(o => o.Kinds.Contains(variant)).ToList()
            : [];

    /// <summary>
    /// The identity of the kind a handling-form arm names, for coverage and
    /// redundancy: the member name, or <c>Owner.Name</c> where two owners of
    /// the call declare that name (#751), so <c>Low.Bad</c> and
    /// <c>High.Bad</c> are two kinds. A bare arm over a shared name keeps the
    /// bare name and covers neither.
    /// </summary>
    public static string? KindKey(RejectionHandling handling, AstNode pattern)
    {
        if (MatchArmSubsumption.VariantName(pattern) is not { } variant)
            return null;
        return OwnersSharing(handling, variant).Count > 0 && ArmOwner(handling, pattern) is { } owner
            ? $"{owner.Errors.Name}.{variant}"
            : variant;
    }

    /// <summary>Every kind of a handling form under <see cref="KindKey"/>'s
    /// identity, in the order the owners name them.</summary>
    public static IReadOnlyList<string> KindKeys(RejectionHandling handling) =>
        handling.Owners is not { } owners
            ? handling.Kinds
            : owners.SelectMany(owner => owner.Kinds.Select(kind => OwnersSharing(handling, kind).Count > 0
                    ? $"{owner.Errors.Name}.{kind}"
                    : kind))
                .Distinct(StringComparer.Ordinal)
                .ToList();

    /// <summary>The owner segment a kind pattern writes, or null for a bare
    /// one: <c>Low</c> for <c>Low.Bad</c> and for the re-rooted
    /// <c>global::Ns.Low.Variants.Bad</c>.</summary>
    internal static string? QualifierOf(AstNode pattern)
    {
        switch (pattern)
        {
            case CallExpr call:
                return QualifierOf(call.Target);
            case ConstructExpr ctor:
                return OwnerSegment(ctor.Type.Name.Split('.'));
            case QualifiedIdentifierExpr { Parts.Count: >= 2 } path:
                return OwnerSegment(path.Parts);
            default:
                return null;
        }

        static string? OwnerSegment(IReadOnlyList<string> parts)
        {
            if (parts.Count < 2)
                return null;
            if (!string.Equals(parts[^2], "Variants", StringComparison.Ordinal))
                return parts[^2];
            if (parts.Count < 3)
                return null;
            var emitted = parts[^3];
            return emitted[(emitted.LastIndexOf('.') + 1)..];
        }
    }

    /// <summary>
    /// The owner and kind a re-rooted kind arm names: the spelling
    /// <c>Owner.Variants.Kind</c> the rewriter writes once the arm's qualifier
    /// names the owner (<see cref="QualifiedIdentifierExpr.ReRootedOnTheSubjectUnion"/>),
    /// with the owner read in the module that declares it
    /// (<see cref="ErrorDomainOfArm"/>). The module of the <c>match</c> need
    /// not see that owner: an import list may leave it out. Null for a
    /// spelling the rewriter did not write, even one an author wrote alike,
    /// and for a kind the owner does not declare.
    /// </summary>
    public static (VariantDomain Owner, string Kind)? RerootedKind(
        RejectionHandling handling, AstNode pattern, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        if (pattern is not QualifiedIdentifierExpr { Parts.Count: >= 3, ReRootedOnTheSubjectUnion: true } path
            || !string.Equals(path.Parts[^2], "Variants", StringComparison.Ordinal)
            || ErrorDomainOfArm(handling, pattern, moduleLookup) is not { } owner
            || !string.Equals(QualifierOf(pattern), owner.Name, StringComparison.Ordinal)
            || !owner.Declares(path.Parts[^1]))
            return null;
        return (owner, path.Parts[^1]);
    }

    /// <summary>Each variant once, by name, first spelling kept: two owners
    /// may declare a member of one name (#751).</summary>
    internal static List<UnionVariant> DistinctByName(IEnumerable<UnionVariant> variants)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return variants.Where(v => seen.Add(v.Name)).ToList();
    }

    /// <summary>
    /// The handling form a <c>match</c> is over, or null. The rewritten tree
    /// carries it on the node; a consumer of the tree as written passes the
    /// rewritten module's forms by location (<see cref="HandlingFormsByLocation"/>).
    /// </summary>
    public static RejectionHandling? HandlingOf(
        MatchExpr match, IReadOnlyDictionary<SourceLocation, RejectionHandling>? byLocation = null) =>
        match.Handling
        ?? (byLocation is not null && byLocation.TryGetValue(match.Location, out var handling) ? handling : null);

    /// <summary>Every handling form in a rewritten module, keyed by the
    /// location of its <c>match</c>.</summary>
    public static IReadOnlyDictionary<SourceLocation, RejectionHandling> HandlingFormsByLocation(ModuleDecl rewritten)
    {
        var forms = new Dictionary<SourceLocation, RejectionHandling>();
        foreach (var root in Binding.ExpressionRootEnumerator.Enumerate(rewritten))
            Collect(root.Node);
        return forms;

        void Collect(AstNode node)
        {
            if (node is MatchExpr { Handling: { } handling } match)
                forms[match.Location] = handling;
            foreach (var child in AstWalk.Children(node))
                Collect(child);
        }
    }

    /// <summary>
    /// The binding of the success value an arm of the handling form writes:
    /// a lowercase name at the top of the arm, as at the top of any arm
    /// (#1241, D16). Every other pattern binds no success value.
    /// </summary>
    public static IdentifierExpr? ValueBinding(RejectionHandling? handling, AstNode pattern) =>
        handling is not null && Binding.ExpressionTypes.TopBinder(pattern) is { } binder ? binder : null;

    /// <summary>
    /// Whether an arm of the handling form matches the success value rather
    /// than a kind (#1241, D16): every arm but a kind of the error union and
    /// the wildcard. A kind is a case the error union declares, bare,
    /// qualified, with a payload or bound (<c>DivideByZero d</c>); a binding,
    /// a literal, a comparison, a destructure and any other case (<c>Some</c>,
    /// <c>None</c>, a variant of the success type) test the success value.
    /// A case qualified by the error union's name is a kind even where the
    /// union declares no such kind, so <c>Fault.Nope</c> is refused as a kind
    /// the union lacks rather than judged against the success type.
    /// </summary>
    public static bool IsValueArm(RejectionHandling handling, AstNode pattern, ModuleAnalysis? analysis) =>
        Binding.ExpressionTypes.CaseOf(pattern) is var matched
        && (Binding.ExpressionTypes.TopBinder(pattern) is not null || matched is not IdentifierExpr { Name: "_" })
        && !(MatchArmSubsumption.VariantName(matched) is { } kind
             && (handling.Kinds.Contains(kind) || QualifiedByTheErrors(handling, matched, analysis))
             && matched is not (SomeExpr or NoneExpr or ConstructExpr { Bare: true }));

    /// <summary>Whether a case's qualifier names the error union, or over a
    /// call of several owners any one of them (#751), so
    /// <c>MathError.DivideByZero</c> over an alias whose checks name
    /// <c>MathError</c> is a kind the call never rejects with, not a case of
    /// the success value. A qualifier the analysis binds names the error where
    /// it, or the type it renames, is the error or one of its owners by
    /// declaration (an alias owns the rejections its checks name). Else it is
    /// a case of the success value where it, or the type it renames, is the
    /// success type, or shares its base when that base has cases
    /// (<c>Alias.Other</c> where the call returns <c>Alias</c>, beside an error
    /// of the name <c>Alias</c> renames). Else it names the error where it or
    /// the type it renames bears the error's name (<c>L.Alias.Nope</c> over a
    /// library's <c>type Alias: Fault</c>), so a namesake of the error in
    /// another module is a kind of the wrong owner, as the written name is.
    /// The written owner is compared where it binds nothing.</summary>
    private static bool QualifiedByTheErrors(RejectionHandling handling, AstNode matched, ModuleAnalysis? analysis)
    {
        IReadOnlyList<string> names;
        if (analysis?.BindPatternQualifier(matched) is { } bound)
        {
            var renamed = analysis.ResolveBaseType(bound)?.Base;
            // The error itself, or one of its owners, by declaration (an alias
            // owns the rejections its checks name, and is also the success type).
            if (new[] { bound, renamed }.Any(type => IsTheErrorDeclaration(handling, type)))
                return true;
            if (IsTheSuccess(analysis, handling, bound, renamed))
                return false;
            names = new[] { bound, renamed }
                .Select(type => type?.Identity switch
                {
                    BoundTypeIdentity.Declared declared => declared.Name,
                    BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
                    _ => null,
                })
                .OfType<string>()
                .ToList();
        }
        else
        {
            names = Binding.ExpressionTypes.PatternUnionOwner(matched, analysis) is { } owner ? [owner] : [];
        }
        return names.Any(name => NamesOwner(handling, name)
            || handling.Owners is { } owners && owners.Any(o => NamesOwner(o, name)));
    }

    /// <summary>Whether a bound type is, by declaring module and name, the
    /// error a handling form's call rejects with or one of its owners; a form
    /// that records no declaring module compares the name.</summary>
    private static bool IsTheErrorDeclaration(RejectionHandling handling, BoundType? type)
    {
        var (module, name) = type?.Identity switch
        {
            BoundTypeIdentity.Declared declared => (declared.ModuleName, declared.Name),
            BoundTypeIdentity.BuiltIn builtIn => (VariantDomains.BuiltInModule, builtIn.Name),
            _ => ((string?)null, (string?)null),
        };
        if (name is null)
            return false;
        bool Is(RejectionHandling owner) =>
            NamesOwner(owner, name)
            && (owner.ErrorsModule is null || string.Equals(owner.ErrorsModule, module, StringComparison.Ordinal));
        return Is(handling) || handling.Owners is { } owners && owners.Any(Is);
    }

    /// <summary>Whether a bound qualifier, or the type it renames, is the
    /// success type of a handling form's call or shares its base.</summary>
    private static bool IsTheSuccess(ModuleAnalysis analysis, RejectionHandling handling, BoundType bound, BoundType? renamed)
    {
        if (analysis.BindType(handling.Success) is not { } success)
            return false;
        var successBase = analysis.ResolveBaseType(success)?.Base ?? success;
        return bound.Identity == success.Identity
               || renamed is not null && (renamed.Identity == success.Identity
                   || renamed.Identity == successBase.Identity
                      && analysis.VariantDomainOf(successBase, analysis.VariantInjectionScope()) is not null);
    }

    private static bool NamesOwner(RejectionHandling handling, string owner) =>
        string.Equals(owner, handling.Errors.Name.Split('.')[^1], StringComparison.Ordinal);

    /// <summary>A set keyed on call-site identity rather than the structural
    /// equality every AST record has — one handled <c>match Parse(x)</c> must
    /// not suppress a different, unhandled <c>Parse(x)</c> (#468(a)).</summary>
    public static HashSet<CallExpr> NewCallSiteSet() =>
        new(ReferenceComparer<CallExpr>.Instance);

    /// <summary>
    /// Resolve a written call target to its declaring function. Bare names
    /// prefer a module-local function, then any imported one. A qualified
    /// target (<c>E1.Risky</c>) resolves through the alias-qualified name the
    /// symbol table registers on import (<c>"{alias}.{name}"</c>), falling back
    /// to the qualifier's last segment for a direct module-path call
    /// (<c>Lib.Validation.Risky</c>). Returns <c>null</c> when nothing resolves
    /// — a variant constructor or an out-of-scope name.
    /// </summary>
    public static FunctionDecl? ResolveCallee(
        string? qualifier,
        string name,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDecl> moduleFunctions) =>
        ResolveCallee(qualifier, name, symbols, moduleFunctions, out _);

    /// <summary>
    /// As <see cref="ResolveCallee(string?, string, SymbolTable, IReadOnlyDictionary{string, FunctionDecl})"/>,
    /// additionally reporting the module that DECLARED the resolved function
    /// (<c>null</c> when nothing resolves). The declaring module is what a
    /// caller needs to read the callee's signature in the vocabulary it was
    /// written in — a parameter's type name means whatever THAT module's
    /// import closure says it means, not whatever the calling module can see.
    /// Kept here so the declaring module and the
    /// declaration itself always come from one resolution order.
    /// </summary>
    public static FunctionDecl? ResolveCallee(
        string? qualifier,
        string name,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDecl> moduleFunctions,
        out string? declaringModule)
    {
        declaringModule = null;
        if (qualifier is null)
        {
            if (moduleFunctions.TryGetValue(name, out var local))
            {
                declaringModule = symbols.ModuleName;
                return local;
            }
            var entry = symbols.ResolveFunction(name);
            if (entry?.Declaration is not FunctionDecl imported)
                return null;
            declaringModule = entry.ModuleName;
            return imported;
        }

        // The module's own name qualifies its own functions
        // (`Tc.Clash.Held(n)`), which the symbol table registers bare only
        // (#744; Codex 4408041126 sweep): the call is the local one.
        if (string.Equals(qualifier, symbols.ModuleName, StringComparison.Ordinal)
            && moduleFunctions.TryGetValue(name, out var own))
        {
            declaringModule = symbols.ModuleName;
            return own;
        }

        var qualified = symbols.ResolveFunction(qualifier + "." + name);
        if (qualified?.Declaration is FunctionDecl direct)
        {
            declaringModule = qualified.ModuleName;
            return direct;
        }

        var lastSegment = LastSegment(qualifier);
        if (!string.Equals(lastSegment, qualifier, StringComparison.Ordinal))
        {
            var viaLast = symbols.ResolveFunction(lastSegment + "." + name);
            if (viaLast?.Declaration is FunctionDecl viaLastSegment)
            {
                declaringModule = viaLast.ModuleName;
                return viaLastSegment;
            }
        }

        return null;
    }

    /// <summary>Index a module's own functions by short name, first declaration
    /// winning — the map <see cref="ResolveCallee"/> prefers over imports.</summary>
    public static Dictionary<string, FunctionDecl> IndexModuleFunctions(ModuleDecl module)
    {
        var byName = new Dictionary<string, FunctionDecl>(StringComparer.Ordinal);
        foreach (var f in module.Declarations.OfType<FunctionDecl>())
            if (!byName.ContainsKey(f.Name))
                byName[f.Name] = f;
        return byName;
    }

    private static string LastSegment(string qualified)
    {
        var idx = qualified.LastIndexOf('.');
        return idx < 0 ? qualified : qualified.Substring(idx + 1);
    }

    /// <summary>Reference-identity comparer so a value-equality record (every
    /// AST node) can key a set on node identity rather than structural
    /// equality.</summary>
    internal sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
    {
        public static readonly ReferenceComparer<T> Instance = new();
        public bool Equals(T? a, T? b) => ReferenceEquals(a, b);
        public int GetHashCode(T obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
