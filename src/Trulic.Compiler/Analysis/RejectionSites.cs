using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

/// <summary>A call of a function by <paramref name="Name"/>; <paramref name="OnReceiver"/> when the call is written on
/// the function's first argument, such as <c>n.Risky()</c>.</summary>
internal readonly record struct RejectionCallSite(CallExpr Call, string? Qualifier, string Name, bool OnReceiver = false);

public enum NoHandlingForm
{
    NoRejection,

    SeveralOwners,

    UnresolvedErrors,
}

internal readonly record struct UnhandledSites(
    IReadOnlyList<RejectionCallSite> Calls,
    IReadOnlyList<(CallExpr Call, TemporalMembers.Member Member)> Conversions);

internal static class RejectionSites
{
    public static IEnumerable<AstNode> HeadsOf(FunctionDecl function) =>
        function.Checks.Select(c => c.RejectsExpr)
            .Concat(function.Body is null ? [] : FindRejectStatements(function.Body).Select(r => r.Error));

    public static IEnumerable<AstNode> CallRootsOf(FunctionDecl function) =>
        function.Checks.Select(c => c.RejectsExpr)
            .Concat(function.Body is null ? [] : new AstNode[] { function.Body });

    public static UnhandledSites UnhandledInFunction(
        FunctionDecl function, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions, ModuleAnalysis? analysis)
    {
        var roots = CallRootsOf(function);
        var sites = roots.Select(root => Unhandled(root, conversions, analysis)).ToList();
        return new UnhandledSites(sites.SelectMany(s => s.Calls).ToList(), sites.SelectMany(s => s.Conversions).ToList());
    }

    public static IEnumerable<RejectStatement> FindRejectStatements(AstNode node)
    {
        if (node is RejectStatement reject)
            yield return reject;
        foreach (var child in AstWalk.Children(node))
            foreach (var nested in FindRejectStatements(child))
                yield return nested;
    }

    public static IEnumerable<CallExpr> FindMatchSubjectCallSites(AstNode node, ModuleAnalysis? analysis)
    {
        if (node is MatchExpr { Subject: CallExpr subjectCall } match && analysis?.HandlingOf(match) is not null)
            yield return subjectCall;
        foreach (var child in AstWalk.Children(node))
            foreach (var site in FindMatchSubjectCallSites(child, analysis))
                yield return site;
    }

    public static UnhandledSites Unhandled(
        AstNode? root, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions, ModuleAnalysis? analysis)
    {
        if (root is null) return new UnhandledSites([], []);
        var handled = NewCallSiteSet();
        foreach (var subject in FindMatchSubjectCallSites(root, analysis))
            handled.Add(subject);
        return new UnhandledSites(
            FindCallSites(root, analysis).Where(site => !handled.Contains(site.Call)).ToList(),
            TemporalRejectionSites.Under(root, conversions).Where(site => !handled.Contains(site.Call)).ToList());
    }

    /// <summary>The calls under <paramref name="node"/> that can reject: each call of a function by name, and each
    /// receiver call the typing of <paramref name="analysis"/> resolves to a declared function.</summary>
    public static IEnumerable<RejectionCallSite> FindCallSites(AstNode node, ModuleAnalysis? analysis)
    {
        if (node is CallExpr call && CallSiteOf(call, analysis) is { } site)
            yield return site;

        foreach (var child in AstWalk.Children(node))
            foreach (var found in FindCallSites(child, analysis))
                yield return found;
    }

    /// <summary>The function <paramref name="call"/> calls: for a receiver call, the function the typing of
    /// <paramref name="analysis"/> resolves; otherwise the function its spelling names.</summary>
    public static RejectionCallSite? CallSiteOf(CallExpr call, ModuleAnalysis? analysis)
    {
        if (analysis?.ReceiverCallOf(call) is { Function: var function })
            return new RejectionCallSite(
                call, string.Equals(function.Module, analysis.Module.Name, StringComparison.Ordinal) ? null : function.Module,
                function.Name, OnReceiver: true);
        return call.Target switch
        {
            IdentifierExpr id => new RejectionCallSite(call, null, id.Name),
            QualifiedIdentifierExpr { Parts.Count: >= 2 } qid => new RejectionCallSite(
                call, string.Join(".", qid.Parts.Take(qid.Parts.Count - 1)), qid.Parts[qid.Parts.Count - 1]),
            _ => null,
        };
    }

    public static RejectionHandling? HandlingFormOf(
        FunctionDecl callee, bool emits, VariantDomainIndex calleeScope, out VariantDomain? errors)
    {
        errors = null;
        if (WhyNoHandlingForm(callee, calleeScope) is not null)
            return null;
        errors = HandledErrors(callee, calleeScope)!;
        var rejects = ExternContracts.GetEffectiveRejects(callee)!;
        return new RejectionHandling(
            ExternContracts.GetSuccessType(callee),
            string.Equals(rejects.Name, errors.Name, StringComparison.Ordinal)
                ? rejects
                : new TypeRef(errors.Name, [], rejects.Location),
            errors.DeclaringModule,
            errors.EffectiveVariants.Select(v => v.Name).ToList())
        {
            SubjectEmits = emits,
        };
    }

    public static NoHandlingForm? WhyNoHandlingForm(FunctionDecl callee, VariantDomainIndex calleeScope)
    {
        if (ExternContracts.GetEffectiveRejects(callee) is null)
            return NoHandlingForm.NoRejection;
        if (RejectionChannels.Of(callee, calleeScope).Groups.Count > 1)
            return NoHandlingForm.SeveralOwners;
        return HandledErrors(callee, calleeScope) is null ? NoHandlingForm.UnresolvedErrors : null;
    }

    public static string? Describe(NoHandlingForm? reason) => reason switch
    {
        NoHandlingForm.SeveralOwners => "a match does not handle a call whose rejects clause names more than one owner",
        _ => null,
    };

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

    public static RejectionHandling? HandlingFormOf(TemporalMembers.Member member, SourceLocation location) =>
        member.Rejects is { } rejects
        && VariantDomains.BuiltInErrorDomains.FirstOrDefault(d =>
               string.Equals(d.Name, rejects, StringComparison.Ordinal)) is { } errors
            ? new RejectionHandling(
                new TypeRef(member.Result, [], location), new TypeRef(rejects, [], location),
                VariantDomains.BuiltInModule, errors.EffectiveVariants.Select(v => v.Name).ToList())
            : null;

    public static RejectionHandling? HandlingFormOfAlias(
        CallExpr call,
        ModuleAnalysis analysis,
        out IReadOnlyList<VariantDomain>? domains,
        Func<string?, string?>? emittedNamespaceOf = null)
    {
        domains = null;
        if (!LandingSites.IsHandledAliasCall(call, analysis)
            || analysis.AliasCall(call.Target) is not { } plan
            || analysis.DeclarationOf(plan.AliasType) is not { Declaration: TypeAliasDecl alias } declaration
            || AliasRejectionKinds.HandledOwners(alias, declaration.Module, analysis) is not { } owners)
            return null;

        domains = owners;
        var parts = owners.Select(domain => new RejectionHandling(
            plan.AliasType.Type,
            TypeRef.Simple(domain.Name, call.Location),
            domain.DeclaringModule,
            domain.EffectiveVariants.Select(v => v.Name).ToList())
        {
            ErrorsNamespace = emittedNamespaceOf?.Invoke(domain.DeclaringModule),
        }).ToList();
        if (parts.Count == 1)
            return parts[0];

        var merged = new VariantDomain(
            alias.Name, IsError: true, DistinctByName(owners.SelectMany(d => d.EffectiveVariants)))
        {
            DeclaringModule = declaration.Module.Name,
        };
        return new RejectionHandling(
            plan.AliasType.Type,
            TypeRef.Simple(alias.Name + ".CreateRejection", call.Location),
            declaration.Module.Name,
            merged.EffectiveVariants.Select(v => v.Name).ToList())
        {
            ErrorsNamespace = emittedNamespaceOf?.Invoke(declaration.Module.Name),
            Owners = parts,
        };
    }

    public static VariantDomain? ErrorDomainOf(
        RejectionHandling handling,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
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
        return domain is null || domain.EffectiveVariants.Count == handling.Kinds.Count
            ? domain
            : domain with
            {
                EffectiveVariants = domain.EffectiveVariants
                    .Where(v => handling.Kinds.Contains(v.Name)).ToList(),
            };
    }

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

    public static IReadOnlyList<RejectionHandling> OwnersSharing(RejectionHandling handling, string variant) =>
        handling.Owners is { } owners && owners.Count(o => o.Kinds.Contains(variant)) > 1
            ? owners.Where(o => o.Kinds.Contains(variant)).ToList()
            : [];

    public static string? KindKey(RejectionHandling handling, AstNode pattern)
    {
        if (MatchArmSubsumption.VariantName(pattern) is not { } variant)
            return null;
        return OwnersSharing(handling, variant).Count > 0 && ArmOwner(handling, pattern) is { } owner
            ? $"{owner.Errors.Name}.{variant}"
            : variant;
    }

    public static IReadOnlyList<string> KindKeys(RejectionHandling handling) =>
        handling.Owners is not { } owners
            ? handling.Kinds
            : owners.SelectMany(owner => owner.Kinds.Select(kind => OwnersSharing(handling, kind).Count > 0
                    ? $"{owner.Errors.Name}.{kind}"
                    : kind))
                .Distinct(StringComparer.Ordinal)
                .ToList();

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

    internal static List<UnionVariant> DistinctByName(IEnumerable<UnionVariant> variants)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return variants.Where(v => seen.Add(v.Name)).ToList();
    }

    /// <summary>The rejection handling the typing of <paramref name="analysis"/> decides for <paramref name="match"/>;
    /// none while the typing pass runs.</summary>
    public static RejectionHandling? HandlingOf(MatchExpr match, ModuleAnalysis? analysis) =>
        analysis is { IsTyping: false } ? analysis.Facts.HandlingOf(match) : null;

    public static IdentifierExpr? ValueBinding(RejectionHandling? handling, AstNode pattern) =>
        handling is not null && HirReader.TopBinder(pattern) is { } binder ? binder : null;

    public static bool IsValueArm(RejectionHandling handling, AstNode pattern, ModuleAnalysis? analysis) =>
        HirReader.CaseOf(pattern) is var matched
        && (HirReader.TopBinder(pattern) is not null || matched is not IdentifierExpr { Name: "_" })
        && !(MatchArmSubsumption.VariantName(matched) is { } kind
             && (Binding.WrittenOwners.PatternUnionOwner(matched, analysis) is null
                 ? handling.Kinds.Contains(kind)
                 : QualifiedByTheErrors(handling, matched, analysis))
             && matched is not (SomeExpr or NoneExpr or ConstructExpr { Bare: true }));

    private static bool QualifiedByTheErrors(RejectionHandling handling, AstNode matched, ModuleAnalysis? analysis)
    {
        IReadOnlyList<string> names;
        if (analysis?.BindPatternQualifier(matched) is { } bound)
        {
            var resolved = analysis.ResolveBaseType(bound);
            var renamed = resolved?.Base;
            var chain = resolved is not null ? resolved.AliasPath.Append(resolved.Base) : [bound];
            if (chain.Any(type => IsTheErrorDeclaration(handling, type)))
                return true;
            if (IsTheSuccess(analysis, handling, bound, renamed))
                return false;
            names = chain
                .Select(type => type.Identity switch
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
            if (EmittedQualifierOwner(matched) is var (emittedModule, emittedOwner))
                return MatchesEmittedError(handling, emittedModule, emittedOwner);
            names = Binding.WrittenOwners.PatternUnionOwner(matched, analysis) is { } owner ? [owner] : [];
        }
        return names.Any(name => NamesOwner(handling, name)
            || handling.Owners is { } owners && owners.Any(o => NamesOwner(o, name)));
    }

    private static (string Module, string Owner)? EmittedQualifierOwner(AstNode matched)
    {
        var head = matched switch
        {
            ConstructExpr ctor => ctor.Type.Name,
            CallExpr { Target: QualifiedIdentifierExpr q } => string.Join(".", q.Parts),
            QualifiedIdentifierExpr q => string.Join(".", q.Parts),
            _ => null,
        };
        if (head is null || !head.StartsWith("global::", StringComparison.Ordinal))
            return null;
        var rest = head["global::".Length..];
        var parts = rest.Split('.');
        if (parts.Length < 3)
            return null;
        var ownerIndex = parts.Length >= 3 && string.Equals(parts[^2], "Variants", StringComparison.Ordinal)
            ? parts.Length - 3
            : parts.Length - 2;
        return ownerIndex >= 0 ? (string.Join(".", parts.Take(ownerIndex)), parts[ownerIndex]) : null;
    }

    private static bool MatchesEmittedError(RejectionHandling handling, string emittedNamespace, string? ownerName)
    {
        if (ownerName is null)
            return false;
        bool Matches(RejectionHandling target) =>
            NamesOwner(target, ownerName)
            && (target.ErrorsModule is null
                || string.Equals(emittedNamespace, target.ErrorsNamespace ?? target.ErrorsModule, StringComparison.Ordinal));
        return Matches(handling) || handling.Owners is { } owners && owners.Any(Matches);
    }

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

    public static HashSet<CallExpr> NewCallSiteSet() =>
        new(ReferenceComparer<CallExpr>.Instance);

    public static FunctionDecl? ResolveCallee(
        string? qualifier,
        string name,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDecl> moduleFunctions) =>
        ResolveCallee(qualifier, name, symbols, moduleFunctions, out _);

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

    internal sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
    {
        public static readonly ReferenceComparer<T> Instance = new();
        public bool Equals(T? a, T? b) => ReferenceEquals(a, b);
        public int GetHashCode(T obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
