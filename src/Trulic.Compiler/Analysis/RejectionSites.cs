using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>A call of a function by <paramref name="Name"/>; <paramref name="OnReceiver"/> when the call is written on
/// the function's first argument, such as <c>n.Risky()</c>.</summary>
internal readonly record struct RejectionCallSite(CallExpressionSyntax Call, string? Qualifier, string Name, bool OnReceiver = false);

public enum NoHandlingForm
{
    NoRejection,

    SeveralOwners,

    UnresolvedErrors,
}

internal readonly record struct UnhandledSites(
    IReadOnlyList<RejectionCallSite> Calls,
    IReadOnlyList<(CallExpressionSyntax Call, TemporalMembers.Member Member)> Conversions);

internal static class RejectionSites
{
    public static IEnumerable<SyntaxView> HeadsOf(FunctionDeclarationSyntax function) =>
        function.Checks.Select(c => c.RejectsExpr).OfType<SyntaxView>()
            .Concat(function.Body is null ? [] : FindRejectStatements(function.Body).Select(r => r.Error).OfType<SyntaxView>());

    public static IEnumerable<SyntaxView> CallRootsOf(FunctionDeclarationSyntax function) =>
        function.Checks.Select(c => c.RejectsExpr).OfType<SyntaxView>()
            .Concat(function.Body is null ? [] : new SyntaxView[] { function.Body });

    public static UnhandledSites UnhandledInFunction(
        FunctionDeclarationSyntax function, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions, ModuleAnalysis? analysis)
    {
        var roots = CallRootsOf(function);
        var sites = roots.Select(root => Unhandled(root, conversions, analysis)).ToList();
        return new UnhandledSites(sites.SelectMany(s => s.Calls).ToList(), sites.SelectMany(s => s.Conversions).ToList());
    }

    public static IEnumerable<RejectStatementSyntax> FindRejectStatements(SyntaxView node)
    {
        if (node is RejectStatementSyntax reject)
            yield return reject;
        foreach (var child in SyntaxWalk.Children(node))
            foreach (var nested in FindRejectStatements(child))
                yield return nested;
    }

    public static IEnumerable<RejectStatementSyntax> FindRejectStatements(SyntaxNode node) =>
        SyntaxView.Of(node) is { } view ? FindRejectStatements(view) : [];

    public static IEnumerable<CallExpressionSyntax> FindMatchSubjectCallSites(SyntaxView node, ModuleAnalysis? analysis)
    {
        if (node is MatchExpressionSyntax { Subject: CallExpressionSyntax subjectCall } match && analysis?.HandlingOf(match) is not null)
            yield return subjectCall;
        foreach (var child in SyntaxWalk.Children(node))
            foreach (var site in FindMatchSubjectCallSites(child, analysis))
                yield return site;
    }

    public static UnhandledSites Unhandled(
        SyntaxView? root, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions, ModuleAnalysis? analysis)
    {
        if (root is null) return new UnhandledSites([], []);
        var handled = NewCallSiteSet();
        foreach (var subject in FindMatchSubjectCallSites(root, analysis))
            handled.Add(subject);
        return new UnhandledSites(
            FindCallSites(root, analysis).Where(site => !handled.Contains(site.Call)).ToList(),
            TemporalRejectionSites.Under(root, conversions).Where(site => !handled.Contains(site.Call)).ToList());
    }

    public static UnhandledSites Unhandled(
        SyntaxNode? root, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions, ModuleAnalysis? analysis) =>
        Unhandled(SyntaxView.Of(root), conversions, analysis);

    /// <summary>The calls under <paramref name="node"/> that can reject: each call of a function by name, and each
    /// receiver call the typing of <paramref name="analysis"/> resolves to a declared function.</summary>
    public static IEnumerable<RejectionCallSite> FindCallSites(SyntaxView node, ModuleAnalysis? analysis)
    {
        if (node is CallExpressionSyntax call && CallSiteOf(call, analysis) is { } site)
            yield return site;

        foreach (var child in SyntaxWalk.Children(node))
            foreach (var found in FindCallSites(child, analysis))
                yield return found;
    }

    public static IEnumerable<RejectionCallSite> FindCallSites(SyntaxNode node, ModuleAnalysis? analysis) =>
        SyntaxView.Of(node) is { } view ? FindCallSites(view, analysis) : [];

    /// <summary>The function <paramref name="call"/> calls: for a receiver call, the function the typing of
    /// <paramref name="analysis"/> resolves; otherwise the function its spelling names.</summary>
    public static RejectionCallSite? CallSiteOf(CallExpressionSyntax call, ModuleAnalysis? analysis)
    {
        // A case construction calls no function, whatever function its spelling would also name.
        if (analysis is not null
            && (analysis.Facts.SymbolOf(call) ?? (call.Target is { } target ? analysis.Facts.SymbolOf(target) : null)) is Binding.Symbol.Variant)
            return null;
        if (analysis?.ReceiverCallOf(call) is { Function: var function })
            return new RejectionCallSite(
                call, string.Equals(function.Module, analysis.Module.Name, StringComparison.Ordinal) ? null : function.Module,
                function.Name, OnReceiver: true);
        return call.Target switch
        {
            NameExpressionSyntax { Name: { } name } => new RejectionCallSite(call, null, name),
            QualifiedNameExpressionSyntax { Parts.Count: >= 2 } qid => new RejectionCallSite(
                call, string.Join(".", qid.Parts.Take(qid.Parts.Count - 1)), qid.Parts[qid.Parts.Count - 1]),
            _ => null,
        };
    }

    public static RejectionHandling? HandlingFormOf(
        FunctionDeclarationSyntax callee, bool emits, VariantDomainIndex calleeScope, out VariantDomain? errors)
    {
        errors = null;
        if (WhyNoHandlingForm(callee, calleeScope) is not null)
            return null;
        errors = HandledErrors(callee, calleeScope)!;
        var rejects = ExternContracts.GetEffectiveRejects(callee)!;
        return new RejectionHandling(
            ExternContracts.GetSuccessType(callee),
            string.Equals(rejects.Head, errors.Name, StringComparison.Ordinal)
                ? rejects
                : WrittenType.Simple(errors.Name, rejects.Location),
            errors.DeclaringModule,
            errors.EffectiveVariants.Select(v => v.Name).ToList())
        {
            SubjectEmits = emits,
        };
    }

    public static NoHandlingForm? WhyNoHandlingForm(FunctionDeclarationSyntax callee, VariantDomainIndex calleeScope)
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

    public static VariantDomain? HandledErrors(FunctionDeclarationSyntax callee, VariantDomainIndex calleeScope)
    {
        var channels = RejectionChannels.Of(callee, calleeScope);
        if (channels.HasProblem || channels.Groups.Count != 1)
            return channels.Entries.Count == 1 && channels.HasProblem
                ? calleeScope.DomainOf(ExternContracts.GetEffectiveRejects(callee)!.Head)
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
                WrittenType.Simple(member.Result, location), WrittenType.Simple(rejects, location),
                VariantDomains.BuiltInModule, errors.EffectiveVariants.Select(v => v.Name).ToList())
            : null;

    public static RejectionHandling? HandlingFormOfAlias(
        CallExpressionSyntax call,
        ModuleAnalysis analysis,
        out IReadOnlyList<VariantDomain>? domains,
        Func<string?, string?>? emittedNamespaceOf = null)
    {
        domains = null;
        if (!LandingSites.IsHandledAliasCall(call, analysis)
            || call.Target is not { } target
            || analysis.AliasCall(target) is not { } plan
            || analysis.DeclarationOf(plan.AliasType) is not { Declaration: TypeAliasDeclarationSyntax alias } declaration
            || alias.Name is not { } aliasName
            || AliasRejectionKinds.HandledOwners(alias, declaration.Module, analysis) is not { } owners)
            return null;

        domains = owners;
        var success = WrittenType.Simple(plan.AliasType.Name.Head, plan.AliasType.Location);
        var parts = owners.Select(domain => new RejectionHandling(
            success,
            WrittenType.Simple(domain.Name, call.Location),
            domain.DeclaringModule,
            domain.EffectiveVariants.Select(v => v.Name).ToList())
        {
            SuccessBound = plan.AliasType,
            ErrorsNamespace = emittedNamespaceOf?.Invoke(domain.DeclaringModule),
        }).ToList();
        if (parts.Count == 1)
            return parts[0];

        var merged = new VariantDomain(
            aliasName, IsError: true, DistinctByName(owners.SelectMany(d => d.EffectiveVariants)))
        {
            DeclaringModule = declaration.Module.Name,
        };
        return new RejectionHandling(
            success,
            WrittenType.Simple(aliasName + ".CreateRejection", call.Location),
            declaration.Module.Name,
            merged.EffectiveVariants.Select(v => v.Name).ToList())
        {
            SuccessBound = plan.AliasType,
            ErrorsNamespace = emittedNamespaceOf?.Invoke(declaration.Module.Name),
            Owners = parts,
        };
    }

    public static VariantDomain? ErrorDomainOf(
        RejectionHandling handling,
        IReadOnlyDictionary<string, ParsedModule> moduleLookup)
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
            return new VariantDomain(handling.Success.Head, IsError: true, DistinctByName(parts.SelectMany(p => p.EffectiveVariants)))
            {
                DeclaringModule = handling.ErrorsModule,
            };
        }
        if (string.Equals(handling.ErrorsModule, VariantDomains.BuiltInModule, StringComparison.Ordinal))
            return VariantDomains.BuiltInErrorDomains.FirstOrDefault(d =>
                string.Equals(d.Name, handling.Errors.Head, StringComparison.Ordinal));
        if (handling.ErrorsModule is not { } owner || !moduleLookup.TryGetValue(owner, out var module))
            return null;
        var index = VariantDomains.BuildIndex(module, null, moduleLookup);
        var domain = index.DomainOf(handling.Errors.Head) ?? index.AliasRejectionsOf(handling.Errors.Head);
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
        SyntaxView? pattern,
        IReadOnlyDictionary<string, ParsedModule> moduleLookup)
    {
        if (handling.Owners is null)
            return ErrorDomainOf(handling, moduleLookup);
        if (ArmOwner(handling, pattern) is { } owner)
            return ErrorDomainOf(owner, moduleLookup);
        return QualifierOf(pattern) is not { } qualifier || OwnersNamed(handling, qualifier) > 1
            ? null
            : ErrorDomainOf(handling, moduleLookup);
    }

    public static VariantDomain? ErrorDomainOfArm(
        RejectionHandling handling,
        SyntaxNode pattern,
        IReadOnlyDictionary<string, ParsedModule> moduleLookup) =>
        ErrorDomainOfArm(handling, SyntaxView.Of(pattern), moduleLookup);

    public static RejectionHandling? ArmOwner(RejectionHandling handling, SyntaxView? pattern)
    {
        if (handling.Owners is not { } owners || MatchArmSubsumption.VariantName(pattern) is not { } variant)
            return null;
        if (QualifierOf(pattern) is { } qualifier)
            return OwnersNamed(handling, qualifier) == 1
                ? owners.First(o => string.Equals(o.Errors.Head, qualifier, StringComparison.Ordinal))
                : null;
        var declaring = owners.Where(o => o.Kinds.Contains(variant)).ToList();
        return declaring.Count == 1 ? declaring[0] : null;
    }

    public static RejectionHandling? ArmOwner(RejectionHandling handling, SyntaxNode pattern) =>
        ArmOwner(handling, SyntaxView.Of(pattern));

    private static int OwnersNamed(RejectionHandling handling, string name) =>
        handling.Owners?.Count(o => string.Equals(o.Errors.Head, name, StringComparison.Ordinal)) ?? 0;

    public static IReadOnlyList<RejectionHandling> OwnersSharing(RejectionHandling handling, string variant) =>
        handling.Owners is { } owners && owners.Count(o => o.Kinds.Contains(variant)) > 1
            ? owners.Where(o => o.Kinds.Contains(variant)).ToList()
            : [];

    public static string? KindKey(RejectionHandling handling, SyntaxView? pattern)
    {
        if (MatchArmSubsumption.VariantName(pattern) is not { } variant)
            return null;
        return OwnersSharing(handling, variant).Count > 0 && ArmOwner(handling, pattern) is { } owner
            ? $"{owner.Errors.Head}.{variant}"
            : variant;
    }

    public static string? KindKey(RejectionHandling handling, SyntaxNode pattern) =>
        KindKey(handling, SyntaxView.Of(pattern));

    public static IReadOnlyList<string> KindKeys(RejectionHandling handling) =>
        handling.Owners is not { } owners
            ? handling.Kinds
            : owners.SelectMany(owner => owner.Kinds.Select(kind => OwnersSharing(handling, kind).Count > 0
                    ? $"{owner.Errors.Head}.{kind}"
                    : kind))
                .Distinct(StringComparer.Ordinal)
                .ToList();

    internal static string? QualifierOf(SyntaxView? pattern)
    {
        switch (UnwrapParens(pattern))
        {
            case BoundCasePatternSyntax binding:
                return QualifierOf(binding.Case);
            case CasePayloadPatternSyntax payload:
                return QualifierOf(payload.Target);
            case CallExpressionSyntax call:
                return QualifierOf(call.Target);
            case RecordPatternSyntax { Type.Name: { } name }:
                return OwnerSegment(name.Split('.'));
            case ConstructExpressionSyntax { Type.Name: { } name }:
                return OwnerSegment(name.Split('.'));
            case TypeCasePatternSyntax { Type.Name: { } name }:
                return OwnerSegment(name.Split('.'));
            case CasePatternSyntax { Parts.Count: >= 2 } path:
                return OwnerSegment(path.Parts);
            case QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path:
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

    internal static string? QualifierOf(SyntaxNode pattern) => QualifierOf(SyntaxView.Of(pattern));

    internal static List<VariantCase> DistinctByName(IEnumerable<VariantCase> variants)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return variants.Where(v => seen.Add(v.Name)).ToList();
    }

    /// <summary>The rejection handling the typing of <paramref name="analysis"/> decides for <paramref name="match"/>;
    /// none while the typing pass runs.</summary>
    public static RejectionHandling? HandlingOf(MatchExpressionSyntax match, ModuleAnalysis? analysis) =>
        analysis is { IsTyping: false } ? analysis.Facts.HandlingOf(match) : null;

    public static RejectionHandling? HandlingOf(SyntaxNode match, ModuleAnalysis? analysis) =>
        analysis is { IsTyping: false } ? analysis.Facts.HandlingOf(match) : null;

    public static PatternBinder? ValueBinding(RejectionHandling? handling, SyntaxView? pattern)
    {
        if (handling is null || pattern is null)
            return null;
        var unwrapped = UnwrapParens(pattern);
        if (unwrapped is null || SyntaxPatternHelpers.TopBinderToken(unwrapped) is not { } token)
            return null;
        return new PatternBinder(token.Value, token.Location, token.EndLocation, unwrapped.Node);
    }

    public static PatternBinder? ValueBinding(RejectionHandling? handling, SyntaxNode pattern) =>
        ValueBinding(handling, SyntaxView.Of(pattern));

    public static bool IsValueArm(RejectionHandling handling, SyntaxView? pattern, ModuleAnalysis? analysis)
    {
        if (pattern is null)
            return false;
        var matched = SyntaxPatternHelpers.CaseOf(pattern);
        if (matched is null)
            return false;
        if (SyntaxPatternHelpers.TopBinderToken(pattern) is null && SyntaxPatternHelpers.IsWildcard(matched))
            return false;
        return !(MatchArmSubsumption.VariantName(matched) is { } kind
                 && (Binding.WrittenOwners.PatternUnionOwner(matched, analysis) is null
                     ? handling.Kinds.Contains(kind)
                     : QualifiedByTheErrors(handling, matched, analysis))
                 && matched is not (SomePatternSyntax or NonePatternSyntax or SomeExpressionSyntax or NoneExpressionSyntax
                     or RecordPatternSyntax { Bare: true } or ConstructExpressionSyntax { Bare: true }));
    }

    public static bool IsValueArm(RejectionHandling handling, SyntaxNode pattern, ModuleAnalysis? analysis) =>
        IsValueArm(handling, SyntaxView.Of(pattern), analysis);

    private static bool QualifiedByTheErrors(RejectionHandling handling, SyntaxView matched, ModuleAnalysis? analysis)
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

    private static (string Module, string Owner)? EmittedQualifierOwner(SyntaxView matched)
    {
        var head = UnwrapParens(matched) switch
        {
            RecordPatternSyntax { Type.Name: { } name } => name,
            ConstructExpressionSyntax { Type.Name: { } name } => name,
            CasePayloadPatternSyntax { Target: CasePatternSyntax { Parts.Count: >= 2 } c } => string.Join(".", c.Parts),
            CallExpressionSyntax { Target: QualifiedNameExpressionSyntax q } => string.Join(".", q.Parts),
            CasePatternSyntax { Parts.Count: >= 2 } c => string.Join(".", c.Parts),
            QualifiedNameExpressionSyntax q => string.Join(".", q.Parts),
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
        if (handling.SuccessType(analysis) is not { } success)
            return false;
        var successBase = analysis.ResolveBaseType(success)?.Base ?? success;
        return bound.Identity == success.Identity
               || renamed is not null && (renamed.Identity == success.Identity
                   || renamed.Identity == successBase.Identity
                      && analysis.VariantDomainOf(successBase, analysis.VariantInjectionScope()) is not null);
    }

    private static bool NamesOwner(RejectionHandling handling, string owner) =>
        string.Equals(owner, handling.Errors.Head.Split('.')[^1], StringComparison.Ordinal);

    public static HashSet<CallExpressionSyntax> NewCallSiteSet() =>
        new(ReferenceComparer<CallExpressionSyntax>.Instance);

    public static FunctionDeclarationSyntax? ResolveCallee(
        string? qualifier,
        string name,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDeclarationSyntax> moduleFunctions) =>
        ResolveCallee(qualifier, name, symbols, moduleFunctions, out _);

    public static FunctionDeclarationSyntax? ResolveCallee(
        string? qualifier,
        string name,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDeclarationSyntax> moduleFunctions,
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
            if (entry?.Syntax is not FunctionDeclarationSyntax imported)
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
        if (qualified?.Syntax is FunctionDeclarationSyntax direct)
        {
            declaringModule = qualified.ModuleName;
            return direct;
        }

        var lastSegment = LastSegment(qualifier);
        if (!string.Equals(lastSegment, qualifier, StringComparison.Ordinal))
        {
            var viaLast = symbols.ResolveFunction(lastSegment + "." + name);
            if (viaLast?.Syntax is FunctionDeclarationSyntax viaLastSegment)
            {
                declaringModule = viaLast.ModuleName;
                return viaLastSegment;
            }
        }

        return null;
    }

    public static Dictionary<string, FunctionDeclarationSyntax> IndexModuleFunctions(ParsedModule module) =>
        module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax
            ? IndexModuleFunctions(syntax)
            : new Dictionary<string, FunctionDeclarationSyntax>(StringComparer.Ordinal);

    public static Dictionary<string, FunctionDeclarationSyntax> IndexModuleFunctions(ModuleSyntax module)
    {
        var byName = new Dictionary<string, FunctionDeclarationSyntax>(StringComparer.Ordinal);
        foreach (var f in module.Declarations.OfType<FunctionDeclarationSyntax>())
            if (f.Name is { } name && !byName.ContainsKey(name))
                byName[name] = f;
        return byName;
    }

    private static SyntaxView? UnwrapParens(SyntaxView? view)
    {
        while (true)
        {
            if (view is ParenthesizedPatternSyntax parenPat)
                view = parenPat.Pattern;
            else if (view is ParenthesizedExpressionSyntax parenExpr)
                view = parenExpr.Expression;
            else
                return view;
        }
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
