using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal sealed class AggregateEquality
{
    public AggregateEquality(
        string name, bool isEntity,
        IReadOnlyList<(string Name, string Type)> declaredFields, IReadOnlyList<string> identityFields)
    {
        Name = name;
        IsEntity = isEntity;
        FieldSignature = declaredFields;
        DeclaredFields = declaredFields.Select(f => f.Name).ToList();
        IdentityFields = identityFields;
    }

    public string Name { get; }
    public bool IsEntity { get; }

    public IReadOnlyList<(string Name, string Type)> FieldSignature { get; }

    public IReadOnlyList<string> DeclaredFields { get; }
    public IReadOnlyList<string> IdentityFields { get; }

    public IReadOnlyList<string> EqualityFields => IsEntity ? IdentityFields : DeclaredFields;

    public bool SameModelAs(AggregateEquality other) =>
        other is not null
        && IsEntity == other.IsEntity
        && FieldSignature.SequenceEqual(other.FieldSignature)
        && IdentityFields.SequenceEqual(other.IdentityFields, StringComparer.Ordinal);
}

internal readonly record struct ResolvedTypeRef(TypeRef Base, int AliasHops);

internal readonly record struct CalleeCapabilities(string Name, IReadOnlyList<string> Capabilities);

internal readonly record struct BoundAliasCall(
    BoundType AliasType,
    BoundType ParameterType,
    BoundType ResultType);

internal sealed record EffectiveVariant(string Name, IReadOnlyList<string> PayloadFields, TypeRef? Holds = null)
{
    public bool IsPayloadFree => PayloadFields.Count == 0 && Holds is null;
}

internal readonly record struct ExampleType(TypeRef? Written, TypeName Name, SourceLocation Location)
{
    public static ExampleType Of(TypeRef written) => new(written, TypeName.Of(written), written.Location);

    public static ExampleType Simple(string name, SourceLocation location) => new(null, TypeName.Simple(name), location);
}

internal readonly record struct ExampleRootReading(
    ExampleType Type, int Length, string? Qualifier, string? DeclaringModule);

internal sealed class ModuleAnalysis
{
    private static readonly SourceLocation NoLocation = new(0, 0);
    private static readonly Dictionary<string, string> EmptyScope = new();
    private static readonly Dictionary<string, TypeRef> EmptyTypes = new();

    private readonly ModuleDecl _module;

    internal ModuleDecl Module => _module;

    private BoundFacts? _typed;

    private readonly object _typingGate = new();

    private int _typingThread;

    /// <summary>The facts the binder's typing pass decides for this module, typed once on first read.</summary>
    internal BoundFacts Facts
    {
        get
        {
            if (System.Threading.Volatile.Read(ref _typed) is { } built) return built;
            if (IsTyping)
                throw new InvalidOperationException("The typed table is read while the typing pass builds it.");
            lock (_typingGate)
            {
                if (_typed is not null) return _typed;
                _typingThread = Environment.CurrentManagedThreadId;
                try
                {
                    var typed = HirTyping.Type(_module, this);
                    System.Threading.Volatile.Write(ref _typed, typed);
                    return typed;
                }
                finally
                {
                    _typingThread = 0;
                }
            }
        }
    }

    /// <summary>The rejection handling the typing decides for <paramref name="match"/>; null while the typing pass runs.</summary>
    internal RejectionHandling? HandlingOf(MatchExpr match) => IsTyping ? null : Facts.HandlingOf(match);

    internal BoundFacts TypedWithout(LetStatement let)
    {
        _ = Facts;
        lock (_typingGate)
        {
            _typingThread = Environment.CurrentManagedThreadId;
            try
            {
                return HirTyping.Type(_module, this, let);
            }
            finally
            {
                _typingThread = 0;
            }
        }
    }

    internal IReadOnlyList<ModuleDecl> BuiltOver { get; private init; } = [];

    internal TransitionFold TransitionFold { get; private init; } = TransitionFold.Empty;

    /// <summary>
    /// Whether the typing reads a row's <c>it(…)</c> the way the proof tier read it before it walked rows as written: as
    /// a call spelled with the function's name, which a member, binder or parameter in scope shadows. Only the
    /// property tiers' claim readers set it (<c>ProofClaimKeys.Bind</c>), to keep the verdicts of claims that read
    /// <c>it(…)</c> where a name in scope shadows the function; every other reader, the direct proof API included,
    /// types <c>it(…)</c> as the function.
    /// </summary>
    internal bool ReadsShadowedSubjectsByName { get; private set; }

    /// <summary>Sets <see cref="ReadsShadowedSubjectsByName"/> before anything reads the typed table.</summary>
    internal ModuleAnalysis ReadingShadowedSubjectsByName()
    {
        if (_typed is not null)
            throw new InvalidOperationException("The reading of a row's subject is set before the typing runs.");
        ReadsShadowedSubjectsByName = true;
        return this;
    }

    /// <summary>
    /// The fact head this analysis reads as a whole binding while <c>RetiredFactBindings</c> decides whether the
    /// author meant one, with the name it binds; null on every other analysis.
    /// </summary>
    internal (AstNode Head, IdentifierExpr Name)? HeadReadWhole { get; private set; }

    /// <summary>Sets <see cref="HeadReadWhole"/> before anything reads the typed table.</summary>
    internal ModuleAnalysis ReadingHeadWhole(AstNode head, IdentifierExpr name)
    {
        if (_typed is not null)
            throw new InvalidOperationException("The reading of a fact's head is set before the typing runs.");
        HeadReadWhole = (head, name);
        return this;
    }

    internal bool WithCallReturnTypes { get; private init; }

    internal bool IsTyping => System.Threading.Volatile.Read(ref _typingThread) == Environment.CurrentManagedThreadId;

    private ConcurrentDictionary<ExprRootCacheKey, BoundSite[]>? _exprRootSites;
    private ConcurrentDictionary<CodeRootCacheKey, BoundSite[]>? _codeRootSites;
    private ConcurrentDictionary<AstNode, HashSet<AstNode>>? _evaluatedNodeSets;

    internal bool TryGetCachedSites(ExpressionRoot root, out BoundSite[] sites)
    {
        var cache = _exprRootSites;
        if (cache is not null && cache.TryGetValue(new ExprRootCacheKey(root), out sites!))
            return true;
        sites = null!;
        return false;
    }

    internal BoundSite[] CacheSites(ExpressionRoot root, BoundSite[] sites)
    {
        var cache = _exprRootSites ?? Interlocked.CompareExchange(
            ref _exprRootSites, new ConcurrentDictionary<ExprRootCacheKey, BoundSite[]>(), null) ?? _exprRootSites!;
        return cache.GetOrAdd(new ExprRootCacheKey(root), sites);
    }

    internal bool TryGetCachedSites(CodeRoot root, out BoundSite[] sites)
    {
        var cache = _codeRootSites;
        if (cache is not null && cache.TryGetValue(new CodeRootCacheKey(root), out sites!))
            return true;
        sites = null!;
        return false;
    }

    internal BoundSite[] CacheSites(CodeRoot root, BoundSite[] sites)
    {
        var cache = _codeRootSites ?? Interlocked.CompareExchange(
            ref _codeRootSites, new ConcurrentDictionary<CodeRootCacheKey, BoundSite[]>(), null) ?? _codeRootSites!;
        return cache.GetOrAdd(new CodeRootCacheKey(root), sites);
    }

    internal HashSet<AstNode> GetOrAddEvaluatedNodes(AstNode root, Func<AstNode, HashSet<AstNode>> factory)
    {
        var cache = _evaluatedNodeSets ?? Interlocked.CompareExchange(
            ref _evaluatedNodeSets, new ConcurrentDictionary<AstNode, HashSet<AstNode>>(AstNodeReferenceComparer.Instance), null) ?? _evaluatedNodeSets!;
        return cache.GetOrAdd(root, factory);
    }

    private sealed class AstNodeReferenceComparer : IEqualityComparer<AstNode>
    {
        public static readonly AstNodeReferenceComparer Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => RuntimeHelpers.GetHashCode(obj);
    }

    private readonly struct ExprRootCacheKey(ExpressionRoot root) : IEquatable<ExprRootCacheKey>
    {
        private readonly AstNode _node = root.Node;
        private readonly IReadOnlyDictionary<string, string> _scope = root.Scope;
        private readonly IReadOnlyDictionary<string, TypeRef>? _types = root.Types;
        private readonly TypeRef? _predicateSubject = root.PredicateSubject;

        public bool Equals(ExprRootCacheKey other) =>
            ReferenceEquals(_node, other._node)
            && ReferenceEquals(_scope, other._scope)
            && ReferenceEquals(_types, other._types)
            && ReferenceEquals(_predicateSubject, other._predicateSubject);

        public override bool Equals(object? obj) => obj is ExprRootCacheKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var h = RuntimeHelpers.GetHashCode(_node);
                h = (h * 397) ^ RuntimeHelpers.GetHashCode(_scope);
                if (_types is not null) h = (h * 397) ^ RuntimeHelpers.GetHashCode(_types);
                if (_predicateSubject is not null) h = (h * 397) ^ RuntimeHelpers.GetHashCode(_predicateSubject);
                return h;
            }
        }
    }

    private readonly struct CodeRootCacheKey(CodeRoot root) : IEquatable<CodeRootCacheKey>
    {
        private readonly AstNode _node = root.Node;
        private readonly IReadOnlyDictionary<string, string> _scope = root.Scope;
        private readonly IReadOnlyDictionary<string, TypeRef>? _types = root.Types;
        private readonly IReadOnlyList<PathGuard> _guards = root.InitialGuards;

        public bool Equals(CodeRootCacheKey other) =>
            ReferenceEquals(_node, other._node)
            && ReferenceEquals(_scope, other._scope)
            && ReferenceEquals(_types, other._types)
            && ReferenceEquals(_guards, other._guards);

        public override bool Equals(object? obj) => obj is CodeRootCacheKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var h = RuntimeHelpers.GetHashCode(_node);
                h = (h * 397) ^ RuntimeHelpers.GetHashCode(_scope);
                if (_types is not null) h = (h * 397) ^ RuntimeHelpers.GetHashCode(_types);
                h = (h * 397) ^ RuntimeHelpers.GetHashCode(_guards);
                return h;
            }
        }
    }

    internal IEnumerable<ModuleDecl> VisibleModules => _moduleLookup.Values;

    private readonly ConditionalWeakTable<AstNode, ClauseFreeRejectReading> _clauseFreeRejects = new();

    internal ClauseFreeRejectReading ClauseFreeReject(AstNode head) =>
        _clauseFreeRejects.GetValue(head, h => RejectionHeads.ReadClauseFreeReject(h, this));

    private HashSet<string>? _bareFunctionNames;

    internal HashSet<string> BareFunctionNames =>
        Volatile.Read(ref _bareFunctionNames) ?? InitializeBareFunctionNames();

    private HashSet<string> InitializeBareFunctionNames()
    {
        var built = InlineRejectionClash.BareFunctionNames(_module, VisibleModules.ToList());
        return Interlocked.CompareExchange(ref _bareFunctionNames, built, null) ?? built;
    }

    private VariantDomainIndex? _rejectionDomains;

    internal VariantDomainIndex RejectionDomains =>
        Volatile.Read(ref _rejectionDomains) ?? InitializeRejectionDomains();

    private VariantDomainIndex InitializeRejectionDomains()
    {
        var built = VariantDomains.BuildIndex(_module, _moduleLookup.Values.ToList(), _moduleLookup);
        return Interlocked.CompareExchange(ref _rejectionDomains, built, null) ?? built;
    }

    internal IReadOnlyDictionary<string, ModuleDecl> ModuleLookup => _moduleLookup;

    internal ModuleDecl? ModuleNamed(string name) =>
        _moduleLookup.TryGetValue(name, out var module) ? module : null;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, VariantDomainIndex> _domainsByModule =
        new(StringComparer.Ordinal);

    internal ModuleAnalysis WithSingleFunction(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> allModules,
        FunctionDecl? replacedFunction = null,
        bool paramsPermuted = false,
        BoundFacts? prebuiltTyped = null)
    {
        if (paramsPermuted && replacedFunction is { Capabilities.Count: > 0 })
            return Build(module, allModules, WithCallReturnTypes, TransitionFold, computeFold: false);

        var functions = new Dictionary<string, FunctionDecl>(FunctionsByName.Count, StringComparer.Ordinal);
        foreach (var decl in module.Declarations)
        {
            if (decl is FunctionDecl fn && !functions.ContainsKey(fn.Name))
                functions[fn.Name] = fn;
        }

        var byName = new Dictionary<string, ModuleDecl>(_moduleLookup.Count, StringComparer.Ordinal);
        foreach (var kv in _moduleLookup)
            byName[kv.Key] = kv.Value;
        byName[module.Name] = module;

        var callParameterSlots = _callParameterSlots;
        var declaredCallParameters = _declaredCallParameters;
        if (paramsPermuted && replacedFunction is not null)
        {
            var newSlots = new Dictionary<string, IReadOnlyList<ParamDecl?>>(_callParameterSlots.Count, StringComparer.Ordinal);
            foreach (var kv in _callParameterSlots) newSlots[kv.Key] = kv.Value;
            var newDeclared = new Dictionary<string, IReadOnlyList<ParamDecl?>>(_declaredCallParameters.Count, StringComparer.Ordinal);
            foreach (var kv in _declaredCallParameters) newDeclared[kv.Key] = kv.Value;

            var paramArray = new ParamDecl?[replacedFunction.Params.Count];
            for (var i = 0; i < paramArray.Length; i++) paramArray[i] = replacedFunction.Params[i];
            if (newSlots.ContainsKey(replacedFunction.Name)) newSlots[replacedFunction.Name] = paramArray;
            if (newDeclared.ContainsKey(replacedFunction.Name)) newDeclared[replacedFunction.Name] = paramArray;
            var qual = module.Name + "." + replacedFunction.Name;
            if (newSlots.ContainsKey(qual)) newSlots[qual] = paramArray;
            if (newDeclared.ContainsKey(qual)) newDeclared[qual] = paramArray;
            callParameterSlots = newSlots;
            declaredCallParameters = newDeclared;
        }

        var sharedRejectionDomains = RejectionDomains;
        var sharedBareFunctions = BareFunctionNames;
        var sharedImportBindings = ImportBindings;
        var sharedInjectionScope = VariantInjectionScope();

        return new ModuleAnalysis(
            module, byName, _typeScopes, _typeParameters,
            functions, AliasesByName, _fieldTypes, _exampleTypes, _fieldAliasBase, _allAliasesByName, _ambiguousFieldAliases,
            _variantPositionalFieldTypes, _variantNamedFieldTypes, _ownerPositionalFieldTypes, _ownerNamedFieldTypes, _ownerEffectiveVariants,
            _equalityModels, _ambiguousAggregates, _declaredAggregates, _declaredNonAggregates,
            _callReturnTypes, callParameterSlots, _callCapabilities, _emittedCalleeCapabilities,
            _reboundBuiltInNames, _declarationClaimedBuiltInNames, _aliasCalls, _domainsByModule)
        {
            _callSpellings = _callSpellings,
            _hiddenCallSpellings = _hiddenCallSpellings,
            _declaredCallParameters = declaredCallParameters,
            _declaredCallReturnTypes = _declaredCallReturnTypes,
            BuiltOver = allModules is ModuleDecl[] arr ? arr : allModules.ToArray(),
            TransitionFold = TransitionFold,
            WithCallReturnTypes = WithCallReturnTypes,
            _receiverCallees = _receiverCallees,
            _emittingCallSpellings = _emittingCallSpellings,
            _emittingFunctions = _emittingFunctions,
            _rejectionDomains = sharedRejectionDomains,
            _bareFunctionNames = sharedBareFunctions,
            _importBindings = sharedImportBindings,
            _variantInjectionScope = sharedInjectionScope,
            _bareVariantCandidateNames = Volatile.Read(ref _bareVariantCandidateNames),
            _typed = prebuiltTyped,
        };
    }

    internal VariantDomainIndex? DomainsOfModule(string moduleName)
    {
        if (_domainsByModule.TryGetValue(moduleName, out var cached))
            return cached;
        if (!_moduleLookup.TryGetValue(moduleName, out var module))
            return null;
        return _domainsByModule.GetOrAdd(moduleName, _ => VariantDomains.BuildIndex(module, null, _moduleLookup));
    }

    /// <summary>The type the bare name <paramref name="name"/> spells where this module reads it, as a type written at
    /// <paramref name="location"/> would bind.</summary>
    internal BoundType? BindTypeNamed(string name, SourceLocation? location = null) =>
        BindType(TypeName.Simple(name), location);

    /// <summary>The type <paramref name="name"/> spells where <paramref name="moduleName"/> reads it, or where this module
    /// reads it when that module is not one this analysis reads.</summary>
    internal BoundType? BindTypeNamedIn(string name, string? moduleName) =>
        BindTypeIn(TypeName.Simple(name), moduleName);

    /// <summary>The type declaration <paramref name="name"/> of the module <paramref name="moduleName"/>, among the modules
    /// this analysis reads; null when that module declares no type of that name.</summary>
    internal BoundTypeDeclaration? TypeDeclarationIn(string moduleName, string name) =>
        (ModuleNamed(moduleName) ?? (moduleName == Module.Name ? Module : null)) is { } module
        && module.Declarations.FirstOrDefault(candidate => string.Equals(DeclaredTypeName(candidate), name, StringComparison.Ordinal)) is { } found
        && found is TypeAliasDecl or ShapeDecl or EntityDecl or UnionDecl or EnumDecl or TraitDecl or ErrorDecl
            ? new BoundTypeDeclaration(module, found, found switch
            {
                ShapeDecl shape => shape.TypeParams.Count,
                EntityDecl entity => entity.TypeParams.Count,
                UnionDecl union => union.TypeParams.Count,
                _ => 0,
            })
            : null;

    /// <summary>The function <paramref name="name"/> of the module <paramref name="moduleName"/>, among the modules this
    /// analysis reads; null when that module declares no function of that name.</summary>
    internal DeclaredFunction? FunctionIn(string moduleName, string name) =>
        (ModuleNamed(moduleName) ?? (moduleName == Module.Name ? Module : null)) is { } module
        && module.Declarations.OfType<FunctionDecl>().FirstOrDefault(function => function.Name == name) is { } found
            ? new DeclaredFunction(module, found)
            : null;

    /// <summary>The type of the field <paramref name="field"/> of the case <paramref name="caseName"/> of the union or
    /// error <paramref name="owner"/> resolves to, bound where that declaration is written.</summary>
    internal BoundType? CaseFieldType(BoundType owner, string caseName, string field) =>
        (ResolvedDeclarationOf(owner)?.Declaration switch
        {
            UnionDecl union => union.Variants,
            ErrorDecl error => error.Variants,
            _ => null,
        })?.FirstOrDefault(variant => variant.Name == caseName)?.Fields.FirstOrDefault(declared => declared.Name == field) is { } found
            ? BindTypeIn(found.Type, (owner.Identity as BoundTypeIdentity.Declared)?.ModuleName)
            : null;

    /// <summary>The base type of the alias <paramref name="declaration"/>, bound where it is written; null for any other
    /// declaration.</summary>
    internal BoundType? AliasBaseOf(BoundTypeDeclaration declaration) =>
        declaration.Declaration is TypeAliasDecl alias ? BindTypeIn(alias.BaseType, declaration.Module.Name) : null;

    /// <summary>The type of the field <paramref name="field"/> of the shape or entity <paramref name="declaration"/>, bound
    /// where it is written.</summary>
    internal BoundType? FieldTypeIn(BoundTypeDeclaration declaration, string field) =>
        (declaration.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            _ => null,
        })?.FirstOrDefault(declared => declared.Name == field) is { } found
            ? BindTypeIn(found.Type, declaration.Module.Name)
            : null;

    /// <summary>The type of the field <paramref name="field"/> of the case <paramref name="caseName"/> of the union or
    /// error <paramref name="declaration"/>, bound where it is written.</summary>
    internal BoundType? CaseFieldTypeIn(BoundTypeDeclaration declaration, string caseName, string field) =>
        (declaration.Declaration switch
        {
            UnionDecl union => union.Variants,
            ErrorDecl error => error.Variants,
            _ => null,
        })?.FirstOrDefault(variant => variant.Name == caseName)?.Fields.FirstOrDefault(declared => declared.Name == field) is { } found
            ? BindTypeIn(found.Type, declaration.Module.Name)
            : null;

    /// <summary>The type of the field <paramref name="field"/> of the kind <paramref name="variant"/> of
    /// <paramref name="domain"/>, bound where <paramref name="moduleName"/> reads it.</summary>
    internal BoundType? PayloadFieldTypeIn(VariantDomain domain, string variant, string field, string? moduleName) =>
        domain.PayloadOf(variant)?.FirstOrDefault(declared => declared.Name == field) is { } found
            ? BindTypeIn(found.Type, moduleName)
            : null;

    /// <summary>The kinds the checks of the function <paramref name="function"/> of this module throw; null when this
    /// module declares no such function.</summary>
    internal ChannelSet? ThrowingCheckKindsOf(string function) =>
        FunctionsByName.TryGetValue(function, out var authored) ? RejectionHeads.ThrowingCheckKinds(authored, this) : null;

    internal BoundType? BindTypeIn(TypeRef type, string? moduleName) =>
        moduleName is not null && _moduleLookup.TryGetValue(moduleName, out var scope)
            ? BindType(type, scope)
            : BindType(type);

    internal BoundType? BindTypeIn(TypeName name, string? moduleName, SourceLocation? location = null) =>
        moduleName is not null && _moduleLookup.TryGetValue(moduleName, out var scope)
            ? BindType(name, location ?? NoLocation, scope)
            : BindType(name, location ?? NoLocation, _module);

    internal BoundType? BindTypeIn(string name, string? moduleName, SourceLocation? location = null) =>
        BindTypeIn(TypeName.Simple(name), moduleName, location);
    private readonly IReadOnlyDictionary<string, ModuleDecl> _moduleLookup;
    private ImportBindings? _importBindings;
    private HashSet<string>? _bareVariantCandidateNames;

    internal ImportBindings ImportBindings =>
        Volatile.Read(ref _importBindings)
        ?? Interlocked.CompareExchange(ref _importBindings, ImportBindings.For(_module, _moduleLookup), null)
        ?? _importBindings!;

    internal HashSet<string> GetOrAddBareVariantCandidateNames(Func<HashSet<string>> build) =>
        Volatile.Read(ref _bareVariantCandidateNames)
        ?? Interlocked.CompareExchange(ref _bareVariantCandidateNames, build(), null)
        ?? _bareVariantCandidateNames!;

    internal RejectionScope RejectionScope => new(RejectionDomains, ImportBindings);
    private readonly IReadOnlyDictionary<TypeRef, ModuleDecl> _typeScopes;
    private readonly IReadOnlyDictionary<TypeRef, BoundTypeIdentity.TypeParameter> _typeParameters;
    private readonly ConcurrentDictionary<TypeRef, BoundType> _boundTypes =
        new(TypeRefReferenceComparer.Instance);
    public IReadOnlyDictionary<string, FunctionDecl> FunctionsByName { get; }
    public IReadOnlyDictionary<string, TypeAliasDecl> AliasesByName { get; }

    private readonly IReadOnlyDictionary<(string Type, string Field), TypeRef> _fieldTypes;
    private readonly IReadOnlyDictionary<string, ExampleType> _exampleTypes;

    private readonly IReadOnlyDictionary<string, string> _fieldAliasBase;
    private readonly IReadOnlyDictionary<string, TypeAliasDecl> _allAliasesByName;

    private readonly IReadOnlyCollection<string> _ambiguousFieldAliases;

    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _variantPositionalFieldTypes;

    private readonly IReadOnlyDictionary<string, Dictionary<string, string>> _variantNamedFieldTypes;

    private readonly IReadOnlyDictionary<(string Union, string Variant), IReadOnlyList<TypeRef>> _ownerPositionalFieldTypes;
    private readonly IReadOnlyDictionary<(string Union, string Variant), Dictionary<string, TypeRef>> _ownerNamedFieldTypes;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<EffectiveVariant>> _ownerEffectiveVariants;

    private readonly IReadOnlyDictionary<string, AggregateEquality> _equalityModels;
    private readonly IReadOnlyCollection<string> _ambiguousAggregates;

    private readonly IReadOnlyCollection<string> _declaredAggregates;
    private readonly IReadOnlyCollection<string> _declaredNonAggregates;

    private readonly IReadOnlyDictionary<string, TypeRef> _callReturnTypes;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<ParamDecl?>> _callParameterSlots;

    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _callCapabilities;

    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _emittedCalleeCapabilities;

    private readonly IReadOnlyCollection<string> _reboundBuiltInNames;

    private readonly IReadOnlyCollection<string> _declarationClaimedBuiltInNames;
    private readonly IReadOnlyDictionary<string, (TypeAliasDecl Alias, ModuleDecl Owner)> _aliasCalls;

    private ModuleAnalysis(
        ModuleDecl module,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        IReadOnlyDictionary<TypeRef, ModuleDecl> typeScopes,
        IReadOnlyDictionary<TypeRef, BoundTypeIdentity.TypeParameter> typeParameters,
        IReadOnlyDictionary<string, FunctionDecl> functions,
        IReadOnlyDictionary<string, TypeAliasDecl> aliases,
        IReadOnlyDictionary<(string, string), TypeRef> fieldTypes,
        IReadOnlyDictionary<string, ExampleType> exampleTypes,
        IReadOnlyDictionary<string, string> fieldAliasBase,
        IReadOnlyDictionary<string, TypeAliasDecl> allAliasesByName,
        IReadOnlyCollection<string> ambiguousFieldAliases,
        IReadOnlyDictionary<string, IReadOnlyList<string>> variantPositionalFieldTypes,
        IReadOnlyDictionary<string, Dictionary<string, string>> variantNamedFieldTypes,
        IReadOnlyDictionary<(string, string), IReadOnlyList<TypeRef>> ownerPositionalFieldTypes,
        IReadOnlyDictionary<(string, string), Dictionary<string, TypeRef>> ownerNamedFieldTypes,
        IReadOnlyDictionary<string, IReadOnlyList<EffectiveVariant>> ownerEffectiveVariants,
        IReadOnlyDictionary<string, AggregateEquality> equalityModels,
        IReadOnlyCollection<string> ambiguousAggregates,
        IReadOnlyCollection<string> declaredAggregates,
        IReadOnlyCollection<string> declaredNonAggregates,
        IReadOnlyDictionary<string, TypeRef> callReturnTypes,
        IReadOnlyDictionary<string, IReadOnlyList<ParamDecl?>> callParameterSlots,
        IReadOnlyDictionary<string, IReadOnlyList<string>> callCapabilities,
        IReadOnlyDictionary<string, IReadOnlyList<string>> emittedCalleeCapabilities,
        IReadOnlyCollection<string> reboundBuiltInNames,
        IReadOnlyCollection<string> declarationClaimedBuiltInNames,
        IReadOnlyDictionary<string, (TypeAliasDecl Alias, ModuleDecl Owner)> aliasCalls,
        System.Collections.Concurrent.ConcurrentDictionary<string, VariantDomainIndex>? domainsByModule = null)
    {
        if (domainsByModule is not null) _domainsByModule = domainsByModule;
        _module = module;
        _moduleLookup = moduleLookup;
        _typeScopes = typeScopes;
        _typeParameters = typeParameters;
        FunctionsByName = functions;
        AliasesByName = aliases;
        _fieldTypes = fieldTypes;
        _exampleTypes = exampleTypes;
        _fieldAliasBase = fieldAliasBase;
        _allAliasesByName = allAliasesByName;
        _ambiguousFieldAliases = ambiguousFieldAliases;
        _variantPositionalFieldTypes = variantPositionalFieldTypes;
        _variantNamedFieldTypes = variantNamedFieldTypes;
        _ownerPositionalFieldTypes = ownerPositionalFieldTypes;
        _ownerNamedFieldTypes = ownerNamedFieldTypes;
        _ownerEffectiveVariants = ownerEffectiveVariants;
        _equalityModels = equalityModels;
        _ambiguousAggregates = ambiguousAggregates;
        _declaredAggregates = declaredAggregates;
        _declaredNonAggregates = declaredNonAggregates;
        _callReturnTypes = callReturnTypes;
        _callParameterSlots = callParameterSlots;
        _callCapabilities = callCapabilities;
        _emittedCalleeCapabilities = emittedCalleeCapabilities;
        _reboundBuiltInNames = reboundBuiltInNames;
        _declarationClaimedBuiltInNames = declarationClaimedBuiltInNames;
        _aliasCalls = aliasCalls;
    }

    public static ModuleAnalysis Build(ModuleDecl module) => Build(module, new[] { module });

    private static List<ModuleDecl> ImportClosure(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        var visible = new List<ModuleDecl>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { module.Name };
        var queue = new Queue<ModuleDecl>();
        queue.Enqueue(module);
        while (queue.Count > 0)
        {
            var m = queue.Dequeue();
            visible.Add(m);
            foreach (var import in m.Imports)
                if (seen.Add(import.ModulePath) && byName.TryGetValue(import.ModulePath, out var target))
                    queue.Enqueue(target);
        }
        return visible;
    }

    private static IEnumerable<AstNode> VisibleUnions(
        ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl> byName)
    {
        foreach (var u in module.Declarations.Where(IsUnionOrEnum))
            yield return u;
        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null; // bare import → all of the source's own unions
            foreach (var u in source.Declarations.Where(IsUnionOrEnum).Where(VisibilityRules.IsImportable))
                if (selected is null || selected.Contains(VariantDomains.DeclaredTypeName(u)!))
                    yield return u;
        }
    }

    private static bool IsUnionOrEnum(AstNode declaration) => declaration is UnionDecl or EnumDecl;

    private static IEnumerable<(string DeclaringModule, ErrorDecl Error)> VisibleErrors(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        foreach (var e in module.Declarations.OfType<ErrorDecl>())
            yield return (module.Name, e);
        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null; // bare import → all of the source's own errors
            foreach (var e in source.Declarations.OfType<ErrorDecl>().Where(VisibilityRules.IsImportable))
                if (selected is null || selected.Contains(e.Name))
                    yield return (import.ModulePath, e);
        }
    }

    private static IEnumerable<VariantDomain> VisibleVariantOwners(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        var scope = VariantDomains.InjectionScope.Build(byName.Values.ToList());
        foreach (var u in VisibleUnions(module, byName))
            yield return VariantDomains.DomainOf(module.Name, u, scope)!;
        foreach (var (declaringModule, e) in VisibleErrors(module, byName))
            yield return VariantDomains.DomainOf(declaringModule, e, scope)!;
        yield return VariantDomains.ExternFaultDomain(scope);
        foreach (var builtIn in VariantDomains.BuiltInErrorDomains)
            yield return builtIn;
        foreach (var builtIn in VariantDomains.BuiltInUnionDomains)
            yield return builtIn;
    }

    private static IEnumerable<(string Name, IReadOnlyList<FieldDecl> Fields, EntityDecl? Entity,
        IReadOnlyList<ExampleBlock> Examples, SourceLocation Location)> VisibleAggregates(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        foreach (var s in module.Declarations.OfType<ShapeDecl>())
            yield return (s.Name, s.Fields, null, s.Examples, s.Location);
        foreach (var e in module.Declarations.OfType<EntityDecl>())
            yield return (e.Name, e.Fields, e, e.Examples, e.Location);
        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null; // bare import → all of the source's own aggregates
            foreach (var s in source.Declarations.OfType<ShapeDecl>())
                if (selected is null || selected.Contains(s.Name))
                    yield return (s.Name, s.Fields, null, s.Examples, s.Location);
            foreach (var e in source.Declarations.OfType<EntityDecl>())
                if (selected is null || selected.Contains(e.Name))
                    yield return (e.Name, e.Fields, e, e.Examples, e.Location);
        }
    }

    private static IEnumerable<TraitDecl> VisibleTraits(ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        foreach (var t in module.Declarations.OfType<TraitDecl>())
            yield return t;
        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var t in source.Declarations.OfType<TraitDecl>())
                if (selected is null || selected.Contains(t.Name))
                    yield return t;
        }
    }

    public static ModuleAnalysis Build(ModuleDecl module, IReadOnlyList<ModuleDecl> allModules) =>
        Build(module, allModules, withCallReturnTypes: true, transitionFold: null, computeFold: true);

    internal static ModuleAnalysis Build(ModuleDecl module, IReadOnlyList<ModuleDecl> allModules, TransitionFold transitionFold) =>
        Build(module, allModules, withCallReturnTypes: true, transitionFold: transitionFold, computeFold: false);

    internal static ModuleAnalysis BuildWithoutFold(ModuleDecl module, IReadOnlyList<ModuleDecl> allModules) =>
        Build(module, allModules, withCallReturnTypes: true, transitionFold: TransitionFold.WithoutFold, computeFold: false);

    public static ModuleAnalysis BuildWithoutCallReturnTypes(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules) =>
        Build(module, allModules, withCallReturnTypes: false, transitionFold: null, computeFold: true);

    private static ModuleAnalysis Build(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules, bool withCallReturnTypes,
        TransitionFold? transitionFold, bool computeFold)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));
        var fold = transitionFold ?? (computeFold ? TransitionDecoration.Fold(allModules) : TransitionFold.Empty);
        var functions = module.Declarations
            .OfType<FunctionDecl>()
            .GroupBy(f => f.Name)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var aliases = module.Declarations
            .OfType<TypeAliasDecl>()
            .GroupBy(a => a.Name)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var fieldTypes = new Dictionary<(string, string), TypeRef>();
        var exampleTypes = new Dictionary<string, ExampleType>(StringComparer.Ordinal);
        var fieldAliasBase = new Dictionary<string, string>(StringComparer.Ordinal);

        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var m in allModules)
        {
            if (!byName.ContainsKey(m.Name))
                byName[m.Name] = m;
        }
        var visibleModules = ImportClosure(module, byName);
        var typeScopes = BuildTypeScopes(visibleModules, fold, out var typeParameters);

        var ambiguousFields = new HashSet<(string, string)>();
        foreach (var (name, fields, _, examples, location) in VisibleAggregates(module, byName))
        {
            var exampleType = ExampleType.Simple(name, location);
            foreach (var example in examples)
                exampleTypes[$"{name}.{example.Name}"] = example.Type is { } explicitType
                    ? ExampleType.Of(explicitType)
                    : exampleType;
            foreach (var f in fields)
            {
                var key = (name, f.Name);
                if (fieldTypes.TryGetValue(key, out var prior))
                {
                    if (!SameDeclaredType(prior, f.Type)) ambiguousFields.Add(key);
                    continue;
                }
                fieldTypes[key] = f.Type;
            }
        }
        foreach (var poisoned in ambiguousFields)
            fieldTypes.Remove(poisoned);

        var ambiguousTraitFields = new HashSet<(string, string)>();
        var traitFields = new Dictionary<(string, string), TypeRef>();
        foreach (var trait in VisibleTraits(module, byName))
        {
            foreach (var f in trait.Fields)
            {
                var key = (trait.Name, f.Name);
                if (fieldTypes.ContainsKey(key))
                    continue;
                if (traitFields.TryGetValue(key, out var prior))
                {
                    if (!SameDeclaredType(prior, f.Type)) ambiguousTraitFields.Add(key);
                    continue;
                }
                traitFields[key] = f.Type;
            }
        }
        foreach (var entry in traitFields)
            if (!ambiguousTraitFields.Contains(entry.Key))
                fieldTypes[entry.Key] = entry.Value;

        var equalityModels = new Dictionary<string, AggregateEquality>(StringComparer.Ordinal);
        var ambiguousAggregates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, fields, entity, _, _) in VisibleAggregates(module, byName))
        {
            var model = new AggregateEquality(
                name,
                entity is not null,
                fields.Select(f => (f.Name, RenderTypeRef(f.Type))).ToList(),
                entity is null
                    ? Array.Empty<string>()
                    : EntityIdentityAnalyzer.IdentityFieldsOf(entity));
            if (equalityModels.TryGetValue(name, out var existing))
            {
                if (!existing.SameModelAs(model)) ambiguousAggregates.Add(name);
                continue;
            }
            equalityModels[name] = model;
        }

        var declaredAggregates = new HashSet<string>(StringComparer.Ordinal);
        var declaredNonAggregates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in allModules)
        {
            foreach (var decl in m.Declarations)
            {
                switch (decl)
                {
                    case ShapeDecl s: declaredAggregates.Add(s.Name); break;
                    case EntityDecl e: declaredAggregates.Add(e.Name); break;
                    case UnionDecl u: declaredNonAggregates.Add(u.Name); break;
                    case EnumDecl en: declaredNonAggregates.Add(en.Name); break;
                    case ErrorDecl er: declaredNonAggregates.Add(er.Name); break;
                    case TraitDecl t: declaredNonAggregates.Add(t.Name); break;
                    case TypeAliasDecl a: declaredNonAggregates.Add(a.Name); break;
                }
            }
        }
        foreach (var poisoned in ambiguousAggregates)
            equalityModels.Remove(poisoned);
        var variantPositional = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var poisonedPositional = new HashSet<string>(StringComparer.Ordinal);
        var variantNamed = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var poisonedNamedKeys = new HashSet<(string, string)>();
        var ownerPositional = new Dictionary<(string, string), IReadOnlyList<TypeRef>>();
        var ownerNamed = new Dictionary<(string, string), Dictionary<string, TypeRef>>();
        var poisonedOwnerKeys = new HashSet<(string, string)>();
        var ownerVariants = new Dictionary<string, List<EffectiveVariant>>(StringComparer.Ordinal);
        var poisonedOwners = new HashSet<string>(StringComparer.Ordinal);
        var variantFieldType = new Dictionary<(string, string), string>();
        var poisonedVariantKeys = new HashSet<(string, string)>();
        foreach (var domain in VisibleVariantOwners(module, byName))
        {
            var effective = domain.EffectiveVariants
                .Select(v => new EffectiveVariant(
                    v.Name, v.Fields.Select(f => f.Name).ToList(), UnionCases.TypeOf(v)))
                .ToList();
            if (ownerVariants.TryGetValue(domain.Name, out var seenVariants))
            {
                if (!RenderVariants(seenVariants).SequenceEqual(
                        RenderVariants(effective), StringComparer.Ordinal))
                {
                    poisonedOwners.Add(domain.Name);
                }
            }
            else
            {
                ownerVariants[domain.Name] = effective;
            }

            foreach (var variant in domain.EffectiveVariants)
            {
                var okey = (domain.Name, variant.Name);
                if (!poisonedOwnerKeys.Contains(okey))
                {
                    var orderedByOwner = variant.Fields.Select(f => f.Type).ToList();
                    if (ownerPositional.TryGetValue(okey, out var seenOwner)
                        && !seenOwner.Select(RenderTypeRef).SequenceEqual(
                            orderedByOwner.Select(RenderTypeRef), StringComparer.Ordinal))
                    {
                        // Two same-named unions declare this variant differently.
                        ownerPositional.Remove(okey);
                        ownerNamed.Remove(okey);
                        poisonedOwnerKeys.Add(okey);
                    }
                    else
                    {
                        ownerPositional[okey] = orderedByOwner;
                        var byFieldOwner = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
                        foreach (var f in variant.Fields) byFieldOwner[f.Name] = f.Type;
                        ownerNamed[okey] = byFieldOwner;
                    }
                }
                if (!poisonedPositional.Contains(variant.Name))
                {
                    var ordered = variant.Fields.Select(f => f.Type.Name).ToList();
                    if (variantPositional.TryGetValue(variant.Name, out var seen))
                    {
                        if (!seen.SequenceEqual(ordered, StringComparer.Ordinal))
                        {
                            variantPositional.Remove(variant.Name);
                            poisonedPositional.Add(variant.Name);
                        }
                    }
                    else
                    {
                        variantPositional[variant.Name] = ordered;
                    }
                }
                foreach (var f in variant.Fields)
                {
                    var nkey = (variant.Name, f.Name);
                    if (!poisonedNamedKeys.Contains(nkey))
                    {
                        if (!variantNamed.TryGetValue(variant.Name, out var byField))
                            variantNamed[variant.Name] = byField = new Dictionary<string, string>(StringComparer.Ordinal);
                        if (byField.TryGetValue(f.Name, out var seenNamed))
                        {
                            if (!string.Equals(seenNamed, f.Type.Name, StringComparison.Ordinal))
                            {
                                byField.Remove(f.Name);
                                poisonedNamedKeys.Add(nkey);
                            }
                        }
                        else
                        {
                            byField[f.Name] = f.Type.Name;
                        }
                    }

                    var key = (variant.Name, f.Name);
                    if (poisonedVariantKeys.Contains(key))
                        continue;
                    if (variantFieldType.TryGetValue(key, out var seenType))
                    {
                        if (!string.Equals(seenType, f.Type.Name, StringComparison.Ordinal))
                        {
                            fieldTypes.Remove(key);
                            variantFieldType.Remove(key);
                            poisonedVariantKeys.Add(key);
                        }
                    }
                    else if (!fieldTypes.ContainsKey(key))
                    {
                        // Free key (no shape/entity owns it): the variant fills it.
                        fieldTypes[key] = f.Type;
                        variantFieldType[key] = f.Type.Name;
                    }
                    // else: a shape/entity owns the key — it wins, untouched.
                }
            }
        }

        foreach (var poisoned in poisonedOwnerKeys) poisonedOwners.Add(poisoned.Item1);
        var ownerEffectiveVariants = ownerVariants
            .Where(entry => !poisonedOwners.Contains(entry.Key))
            .ToDictionary(
                entry => entry.Key,
                entry => (IReadOnlyList<EffectiveVariant>)entry.Value,
                StringComparer.Ordinal);

        var allAliasesByName = new Dictionary<string, TypeAliasDecl>(StringComparer.Ordinal);
        var ambiguousFieldAliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in visibleModules)
            foreach (var alias in m.Declarations.OfType<TypeAliasDecl>())
            {
                if (!allAliasesByName.ContainsKey(alias.Name)) allAliasesByName[alias.Name] = alias;
                if (fieldAliasBase.TryGetValue(alias.Name, out var seenBase))
                {
                    if (!string.Equals(seenBase, alias.BaseType.Name, StringComparison.Ordinal))
                        ambiguousFieldAliases.Add(alias.Name);
                    continue;
                }
                fieldAliasBase[alias.Name] = alias.BaseType.Name;
            }

        var callSignatures = BuildCallSignatures(module, byName);
        var callReturnTypes = withCallReturnTypes ? BuildCallReturnTypes(module, byName, allModules) : default;
        var noReturnTypes = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        var emitting = withCallReturnTypes
            ? BuildEmittingCalls(module, byName, allModules)
            : (Spellings: new HashSet<string>(StringComparer.Ordinal), Functions: new HashSet<(string, string)>());

        return new ModuleAnalysis(
            module, byName, typeScopes, typeParameters,
            functions, aliases, fieldTypes, exampleTypes, fieldAliasBase, allAliasesByName, ambiguousFieldAliases,
            variantPositional, variantNamed, ownerPositional, ownerNamed, ownerEffectiveVariants,
            equalityModels, ambiguousAggregates, declaredAggregates, declaredNonAggregates,
            callReturnTypes.Kept ?? noReturnTypes,
            callSignatures.Slots,
            callSignatures.Capabilities,
            ModuleVisibility.VisibleCalleeCapabilities(module, allModules, byName),
            VariantDomains.ReboundBuiltInNames(module, byName),
            VariantDomains.DeclarationClaimedBuiltInNames(module, byName),
            BuildAliasCalls(module, byName))
        {
            _callSpellings = callSignatures.Spellings,
            _hiddenCallSpellings = callSignatures.HiddenSpellings,
            _declaredCallParameters = callSignatures.DeclaredSlots,
            _declaredCallReturnTypes = callReturnTypes.Declared ?? noReturnTypes,
            BuiltOver = allModules.ToArray(),
            TransitionFold = fold,
            WithCallReturnTypes = withCallReturnTypes,
            _receiverCallees = ReceiverResolution.VisibleReceiverCallees(module, allModules, byName),
            _emittingCallSpellings = emitting.Spellings,
            _emittingFunctions = emitting.Functions,
        };
    }

    public IReadOnlyList<ParamDecl?>? CallParameterSlots(
        AstNode target, ISet<string>? binders = null) => target switch
    {
        IdentifierExpr id =>
            AliasCall(target, binders) is { } alias
                ? [AliasParameter(alias, target.Location)]
                : _callParameterSlots.TryGetValue(id.Name, out var bare) ? bare : null,
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 =>
            AliasCall(target, binders) is { } alias
                ? [AliasParameter(alias, target.Location)]
                : _callParameterSlots.TryGetValue(string.Join(".", q.Parts), out var qualified)
                    ? qualified : null,
        _ => null,
    };

    // Temporary (#1651): ParamDecl still holds a type node. A reader that binds the slot takes
    // CallParameterTypes, which gives the alias's parameter bound.
    private static ParamDecl AliasParameter(BoundAliasCall alias, SourceLocation location) =>
        new("value", alias.ParameterType.Name.SpelledAt(alias.ParameterType.Location), [], location);

    /// <summary>The type of each parameter a call of <paramref name="target"/> fills, as
    /// <see cref="CallParameterSlots"/> lists them: an alias call's parameter bound, or each written slot.</summary>
    public IReadOnlyList<Binding.ScopeType?>? CallParameterTypes(AstNode target, ISet<string>? binders = null) =>
        AliasCall(target, binders) is { } alias
            ? [Binding.ScopeType.Of(alias.ParameterType)]
            : CallParameterSlots(target, binders)?.Select(slot => slot is null ? null : Binding.ScopeType.Of(slot.Type)).ToList();

    internal bool HasCallParameterSlots(IReadOnlyList<string> parts) => parts.Count switch
    {
        1 => AliasCall(parts, NoLocation) is not null || _callParameterSlots.ContainsKey(parts[0]),
        >= 2 => AliasCall(parts, NoLocation) is not null || _callParameterSlots.ContainsKey(string.Join(".", parts)),
        _ => false,
    };

    internal BoundAliasCall? AliasCall(AstNode target, ISet<string>? binders = null) => target switch
    {
        IdentifierExpr id => AliasCall([id.Name], target.Location, binders),
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 => AliasCall(q.Parts, target.Location, binders),
        _ => null,
    };

    internal BoundAliasCall? AliasCall(IReadOnlyList<string> parts, SourceLocation location, ISet<string>? binders = null)
    {
        if (parts.Count == 0) return null;
        var key = parts.Count == 1 ? parts[0] : string.Join(".", parts);
        var head = parts[0];
        var localAliasOwns = parts.Count == 1
            ? AliasesByName.ContainsKey(parts[0])
            : parts.Take(parts.Count - 1).SequenceEqual(_module.Name.Split('.'), StringComparer.Ordinal)
              && AliasesByName.ContainsKey(parts[^1]);
        var localFunctionOwns = parts.Count == 1
            ? FunctionsByName.ContainsKey(parts[0])
            : parts.Take(parts.Count - 1).SequenceEqual(_module.Name.Split('.'), StringComparer.Ordinal)
              && FunctionsByName.ContainsKey(parts[^1]);
        if (binders?.Contains(head) == true
            || localFunctionOwns
            || _callSpellings.Contains(key) && !localAliasOwns
            || !_aliasCalls.TryGetValue(key, out var found))
            return null;

        var aliasType = BindType(TypeName.Simple(found.Alias.Name), location, found.Owner);
        var parameter = BindType(found.Alias.BaseType, found.Owner);
        if (aliasType is null || parameter is null) return null;
        BoundType result = aliasType;
        return new BoundAliasCall(
            Relocate(aliasType, location),
            Relocate(parameter, location),
            Relocate(result, location));
    }

    private static Dictionary<string, (TypeAliasDecl Alias, ModuleDecl Owner)> BuildAliasCalls(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        var calls = new Dictionary<string, (TypeAliasDecl, ModuleDecl)>(StringComparer.Ordinal);
        var poisoned = new HashSet<string>(StringComparer.Ordinal);
        var local = new HashSet<string>(StringComparer.Ordinal);

        void Offer(string key, TypeAliasDecl alias, ModuleDecl owner, bool isLocal)
        {
            if (poisoned.Contains(key)) return;
            if (!calls.TryGetValue(key, out var prior))
            {
                calls[key] = (alias, owner);
                if (isLocal) local.Add(key);
                return;
            }
            if (local.Contains(key)) return;
            if (!ReferenceEquals(prior.Item2, owner))
            {
                calls.Remove(key);
                poisoned.Add(key);
            }
        }

        foreach (var alias in module.Declarations.OfType<TypeAliasDecl>())
        {
            Offer(alias.Name, alias, module, true);
            Offer(module.Name + "." + alias.Name, alias, module, true);
        }
        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var owner)
                || ReferenceEquals(owner, module))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var alias in owner.Declarations.OfType<TypeAliasDecl>())
            {
                if (selected is not null && !selected.Contains(alias.Name)) continue;
                Offer(alias.Name, alias, owner, false);
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    Offer(qualifier + "." + alias.Name, alias, owner, false);
            }
        }
        return calls;
    }

    private IReadOnlyCollection<string> _callSpellings = Array.Empty<string>();

    private IReadOnlyCollection<string> _hiddenCallSpellings = Array.Empty<string>();

    private IReadOnlyCollection<string> _receiverCallees = Array.Empty<string>();

    private IReadOnlyCollection<string> _emittingCallSpellings = Array.Empty<string>();

    private HashSet<(string Module, string Name)> _emittingFunctions = new();

    public bool CallEmits(AstNode target) => target switch
    {
        IdentifierExpr id => _emittingCallSpellings.Contains(id.Name),
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 =>
            _emittingCallSpellings.Contains(string.Join(".", q.Parts)),
        _ => false,
    };

    internal bool FunctionEmits(string module, string name) => _emittingFunctions.Contains((module, name));

    internal bool TakesAReceiver(string name) => _receiverCallees.Contains(name);

    internal bool NamesAFunction(QualifiedIdentifierExpr target) =>
        target is not null && _callSpellings.Contains(string.Join(".", target.Parts));

    internal bool NamesOnlyAPrivateFunction(QualifiedIdentifierExpr target) =>
        target is not null && _hiddenCallSpellings.Contains(string.Join(".", target.Parts));

    internal IReadOnlyList<ParamDecl?>? ReceiverCallParameterSlots(MemberAccessExpr member) =>
        member is null || IntrinsicMemberCalls.IsReserved(member.MemberName)
            ? null
            : _callParameterSlots.TryGetValue(member.MemberName, out var slots) ? slots : null;

    public CalleeCapabilities? CallCallee(AstNode target) => target switch
    {
        IdentifierExpr id when _callCapabilities.TryGetValue(id.Name, out var bare) =>
            new CalleeCapabilities(id.Name, bare),
        QualifiedIdentifierExpr q when q.Parts.Count >= 2
            && _callCapabilities.TryGetValue(string.Join(".", q.Parts), out var qualified) =>
            new CalleeCapabilities(q.Parts[q.Parts.Count - 1], qualified),
        MemberAccessExpr member
            when !IntrinsicMemberCalls.IsReserved(member.MemberName)
                 && _emittedCalleeCapabilities.TryGetValue(member.MemberName, out var ufcs) =>
            new CalleeCapabilities(member.MemberName, ufcs),
        _ => null,
    };

    /// <summary>The function <paramref name="call"/> applies and the capabilities it requires. A receiver call such as
    /// <c>N.Read()</c> applies the function the typing resolves, whatever function its dotted spelling would name.</summary>
    internal CalleeCapabilities? CalleeOf(CallExpr call) =>
        ReceiverCallOf(call) is { } receiverCall
            ? FunctionOf(receiverCall.Function) is { } function
                ? new CalleeCapabilities(function.Name,
                    function.Kind == FunctionKind.Contextual ? function.Capabilities : Array.Empty<string>())
                : null
            : CallCallee(call.Target);

    /// <summary>The declared function a receiver call such as <c>n.Risky()</c> applies. Null while the typing pass
    /// runs, and for any other call.</summary>
    internal ReceiverCall? ReceiverCallOf(CallExpr call) =>
        call.Target is MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: >= 2 }
        && !IsTyping
        && Facts.ReceiverFunctionOf(call) is { } function
            ? new ReceiverCall(function)
            : null;

    /// <summary>The declaration of <paramref name="function"/> in the module that declares it.</summary>
    internal FunctionDecl? FunctionOf(Symbol.Declaration function) =>
        ModuleNamed(function.Module)?.Declarations.OfType<FunctionDecl>()
            .FirstOrDefault(declared => string.Equals(declared.Name, function.Name, StringComparison.Ordinal));

    private static (Dictionary<string, IReadOnlyList<ParamDecl?>> Slots,
                    Dictionary<string, IReadOnlyList<ParamDecl?>> DeclaredSlots,
                    Dictionary<string, IReadOnlyList<string>> Capabilities,
                    HashSet<string> Spellings,
                    HashSet<string> HiddenSpellings)
        BuildCallSignatures(ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        var spellings = new HashSet<string>(StringComparer.Ordinal);
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        var slots = new Dictionary<string, IReadOnlyList<ParamDecl?>>(StringComparer.Ordinal);
        var poisoned = new HashSet<string>(StringComparer.Ordinal);
        // Every slot as declared, drifted names kept (#1208).
        var declaredSlots = new Dictionary<string, IReadOnlyList<ParamDecl?>>(StringComparer.Ordinal);
        var declaredPoisoned = new HashSet<string>(StringComparer.Ordinal);
        var capabilities = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var poisonedCapabilities = new HashSet<string>(StringComparer.Ordinal);

        IReadOnlyList<ParamDecl?> PreservedSlots(FunctionDecl fn, ModuleDecl declaringModule)
        {
            if (ReferenceEquals(declaringModule, module)) return fn.Params;
            var kept = new List<ParamDecl?>(fn.Params.Count);
            foreach (var p in fn.Params)
            {
                var agrees = VariantDomains.SameTypeOwner(declaringModule, module, p.Type.Name, byName);
                kept.Add(agrees ? p : null);
            }
            return kept;
        }

        void Offer(string key, FunctionDecl fn, ModuleDecl declaringModule)
        {
            spellings.Add(key);
            var offered = PreservedSlots(fn, declaringModule);
            var offeredCapabilities = fn.Kind == FunctionKind.Contextual
                ? fn.Capabilities
                : Array.Empty<string>();

            if (capabilities.TryGetValue(key, out var seenCapabilities))
            {
                if (!seenCapabilities.SequenceEqual(offeredCapabilities, StringComparer.Ordinal))
                    poisonedCapabilities.Add(key);
            }
            else
            {
                capabilities[key] = offeredCapabilities;
            }

            if (declaredSlots.TryGetValue(key, out var seenDeclared))
            {
                if (!SameSignature(seenDeclared, fn.Params))
                    declaredPoisoned.Add(key);
            }
            else
            {
                declaredSlots[key] = fn.Params;
            }

            if (slots.TryGetValue(key, out var seen))
            {
                if (!SameSignature(seen, offered))
                    poisoned.Add(key);
                return;
            }
            slots[key] = offered;
        }

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            Offer(fn.Name, fn, module);
            Offer(module.Name + "." + fn.Name, fn, module);
        }

        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source)
                || ReferenceEquals(source, module))
            {
                continue;
            }
            foreach (var fn in source.Declarations.OfType<FunctionDecl>())
            {
                if (ImportBindings.Hides(import, fn))
                {
                    hidden.Add(fn.Name);
                    foreach (var qualifier in ImportBindings.QualifiersOf(import))
                        hidden.Add(qualifier + "." + fn.Name);
                }
                if (!ImportBindings.Brings(import, fn))
                    continue;
                Offer(fn.Name, fn, source);
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    Offer(qualifier + "." + fn.Name, fn, source);
            }
        }
        hidden.ExceptWith(spellings);

        foreach (var key in poisoned)
            slots.Remove(key);
        foreach (var key in declaredPoisoned)
            declaredSlots.Remove(key);
        foreach (var key in poisoned)
            capabilities.Remove(key);
        foreach (var key in poisonedCapabilities)
            capabilities.Remove(key);
        return (slots, declaredSlots, capabilities, spellings, hidden);
    }

    private static bool SameSignature(IReadOnlyList<ParamDecl?> a, IReadOnlyList<ParamDecl?> b)
    {
        if (a.Count != b.Count)
            return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i] is not { } left || b[i] is not { } right)
            {
                if (a[i] is not null || b[i] is not null)
                    return false;
                continue;
            }
            if (!SameDeclaredType(left.Type, right.Type))
                return false;
        }
        return true;
    }

    private static (HashSet<string> Spellings, HashSet<(string Module, string Name)> Functions) BuildEmittingCalls(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName, IReadOnlyList<ModuleDecl> allModules)
    {
        var emitting = new HashSet<string>(StringComparer.Ordinal);
        var functions = new HashSet<(string Module, string Name)>();

        var ownEmits = IntentInferrer.InferEmits(module, allModules, byName);
        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            if (ownEmits.ContainsKey(fn.Name))
            {
                emitting.Add(fn.Name);
                functions.Add((module.Name, fn.Name));
            }
        }

        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source)
                || ReferenceEquals(source, module))
            {
                continue;
            }
            var sourceEmits = IntentInferrer.InferEmits(source, allModules, byName);
            foreach (var fn in source.Declarations.OfType<FunctionDecl>())
            {
                if (!ImportBindings.Brings(import, fn))
                    continue;
                if (!sourceEmits.ContainsKey(fn.Name))
                    continue;
                emitting.Add(fn.Name);
                functions.Add((source.Name, fn.Name));
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    emitting.Add(qualifier + "." + fn.Name);
            }
        }

        return (emitting, functions);
    }

    private static (Dictionary<string, TypeRef> Kept, Dictionary<string, TypeRef> Declared) BuildCallReturnTypes(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName, IReadOnlyList<ModuleDecl> allModules)
    {
        var returns = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        var poisoned = new HashSet<string>(StringComparer.Ordinal);
        var drifted = new HashSet<string>(StringComparer.Ordinal);

        bool IdentityPreserved(TypeRef type, ModuleDecl declaringModule)
        {
            if (!ReferenceEquals(declaringModule, module))
            {
                if (!VariantDomains.SameTypeOwner(declaringModule, module, type.Name, byName))
                    return false;
            }
            return type.TypeArgs.All(argument => IdentityPreserved(argument, declaringModule));
        }

        void Offer(string key, FunctionDecl fn, ModuleDecl declaringModule)
        {
            if (!IdentityPreserved(fn.ReturnType, declaringModule))
                drifted.Add(key);
            if (ExternContracts.ReturnsResult(fn))
            {
                poisoned.Add(key);
                return;
            }
            if (returns.TryGetValue(key, out var seen))
            {
                if (!SameDeclaredType(seen, fn.ReturnType))
                    poisoned.Add(key);
                return;
            }
            returns[key] = fn.ReturnType;
        }

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
            Offer(fn.Name, fn, module);

        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source)
                || ReferenceEquals(source, module))
            {
                continue;
            }
            foreach (var fn in source.Declarations.OfType<FunctionDecl>())
            {
                if (!ImportBindings.Brings(import, fn))
                    continue;
                Offer(fn.Name, fn, source);
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    Offer(qualifier + "." + fn.Name, fn, source);
            }
        }

        foreach (var key in poisoned)
            returns.Remove(key);
        var kept = new Dictionary<string, TypeRef>(returns, StringComparer.Ordinal);
        foreach (var key in drifted)
            kept.Remove(key);
        return (kept, returns);
    }

    private static string RenderTypeRef(TypeRef type) =>
        type.TypeArgs.Count == 0
            ? type.Name
            : type.Name + "<" + string.Join(",", type.TypeArgs.Select(RenderTypeRef)) + ">";

    private static bool SameDeclaredType(TypeRef a, TypeRef b) =>
        string.Equals(RenderTypeRef(a), RenderTypeRef(b), StringComparison.Ordinal);

    private Dictionary<string, IReadOnlyList<ParamDecl?>> _declaredCallParameters =
        new Dictionary<string, IReadOnlyList<ParamDecl?>>(StringComparer.Ordinal);

    private Dictionary<string, TypeRef> _declaredCallReturnTypes =
        new Dictionary<string, TypeRef>(StringComparer.Ordinal);

    internal IReadOnlyList<ParamDecl?>? DeclaredCallParameters(string key) =>
        _declaredCallParameters.TryGetValue(key, out var parameters) ? parameters : null;

    internal IReadOnlyList<ParamDecl?>? DeclaredCallParameters(IReadOnlyList<string> parts) => parts.Count switch
    {
        1 => DeclaredCallParameters(parts[0]),
        >= 2 => DeclaredCallParameters(string.Join(".", parts)),
        _ => null,
    };

    internal IReadOnlyList<ParamDecl?>? DeclaredCallParameters(AstNode target) => target switch
    {
        IdentifierExpr id => DeclaredCallParameters(id.Name),
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 => DeclaredCallParameters(q.Parts),
        _ => null,
    };

    internal IReadOnlyList<ParamDecl?>? DeclaredReceiverCallParameters(MemberAccessExpr member) =>
        member is null || IntrinsicMemberCalls.IsReserved(member.MemberName)
            ? null
            : _declaredCallParameters.TryGetValue(member.MemberName, out var parameters) ? parameters : null;

    internal BoundType? DeclaredCallReturnType(AstNode target)
    {
        var written = target switch
        {
            IdentifierExpr id => _declaredCallReturnTypes.TryGetValue(id.Name, out var bare) ? bare : null,
            QualifiedIdentifierExpr q when q.Parts.Count >= 2 =>
                _declaredCallReturnTypes.TryGetValue(string.Join(".", q.Parts), out var qualified) ? qualified : null,
            _ => null,
        };
        return written is not null ? BindType(written) : null;
    }

    internal TypeRef? CallReturnTypeRef(string key) =>
        _callReturnTypes.TryGetValue(key, out var result) ? result : null;

    internal TypeRef? CallReturnTypeRef(IReadOnlyList<string> parts) => parts.Count switch
    {
        1 => CallReturnTypeRef(parts[0]),
        >= 2 => CallReturnTypeRef(string.Join(".", parts)),
        _ => null,
    };

    public TypeRef? CallReturnTypeRef(AstNode target) => target switch
    {
        IdentifierExpr id => CallReturnTypeRef(id.Name),
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 => CallReturnTypeRef(q.Parts),
        _ => null,
    };

    public BoundType? UfcsCallResultType(
        MemberAccessExpr target,
        int explicitArgumentCount,
        BoundType receiver,
        SourceLocation location) =>
        UfcsCallResultType(target.MemberName, explicitArgumentCount, receiver, location);

    internal BoundType? UfcsCallResultType(
        string memberName,
        int explicitArgumentCount,
        BoundType receiver,
        SourceLocation location)
    {
        if (IntrinsicMemberCalls.IsReserved(memberName)
            || !_callParameterSlots.TryGetValue(memberName, out var slots)
            || slots.Count != explicitArgumentCount + 1
            || (slots[0] ?? DeclaredReceiverSlot(memberName, slots.Count)) is not { } receiverSlot
            || BindType(receiverSlot.Type) is not { } declaredReceiver
            || !SameType(receiver, declaredReceiver)
            || !_callReturnTypes.TryGetValue(memberName, out var result)
            || BindType(result) is not { } boundResult)
        {
            return null;
        }

        return Relocate(boundResult, location);
    }

    /// <summary>The receiver parameter of the one function <paramref name="name"/> names, as declared: a type the
    /// caller spells another way still binds in the declaring module.</summary>
    private ParamDecl? DeclaredReceiverSlot(string name, int arity) =>
        _declaredCallParameters.TryGetValue(name, out var declared) && declared.Count == arity ? declared[0] : null;

    public string? CallReturnTypeName(AstNode target) =>
        CallReturnTypeRef(target) is { TypeArgs.Count: 0 } type ? type.Name : null;

    /// <summary>The number of alias layers between <paramref name="type"/> and the <c>String</c> it rests on; null when
    /// it rests on no <c>String</c>.</summary>
    internal int? StringAliasHops(Hir.BoundTypeRef type) => StringAliasHops(type.Written);

    /// <summary>The type <paramref name="type"/> names: the type the binder gave it, else the type its written node names
    /// where it is written.</summary>
    internal BoundType? TypeNamedBy(Hir.BoundTypeRef type) => type.Type ?? BindType(type.Written);

    /// <summary>The type of each parameter of <paramref name="function"/>, in order, bound where it is written.</summary>
    internal IReadOnlyList<BoundType?> ParameterTypesOf(DeclaredFunction function) =>
        [.. function.Declaration.Params.Select(parameter => BindType(parameter.Type))];

    /// <summary>The fields of the case <paramref name="caseName"/> of the union or error <paramref name="declaration"/>, in
    /// declaration order, each with the type its written type binds to; null when it has no such case.</summary>
    internal IReadOnlyList<(string Name, BoundType? Type)>? CaseFieldsOf(BoundTypeDeclaration declaration, string caseName) =>
        (declaration.Declaration switch
        {
            UnionDecl union => union.Variants,
            ErrorDecl error => error.Variants,
            _ => null,
        })?.FirstOrDefault(variant => string.Equals(variant.Name, caseName, StringComparison.Ordinal)) is { } found
            ? [.. found.Fields.Select(field => (field.Name, BindType(field.Type)))]
            : null;

    /// <summary>The type each type case of the union <paramref name="declaration"/> binds to, in declaration order; empty
    /// for any other declaration.</summary>
    internal IReadOnlyList<BoundType?> TypeCaseTypesOf(BoundTypeDeclaration declaration) =>
        declaration.Declaration is UnionDecl union ? [.. union.TypeCases.Select(BindType)] : [];

    /// <summary>The fields of the trait <paramref name="trait"/> names where it is written, by name, each with its
    /// written type and the type that binds to in the module that declares the trait; null when it names no
    /// trait.</summary>
    internal IReadOnlyDictionary<string, Hir.BoundTypeRef>? TraitFieldTypes(Hir.BoundTypeRef trait) =>
        TraitFieldTypes(TypeNamedBy(trait));

    /// <summary>The fields of the trait the bare name <paramref name="name"/> names where this module reads it at
    /// <paramref name="at"/>, as <see cref="TraitFieldTypes(Hir.BoundTypeRef)"/> gives them.</summary>
    internal IReadOnlyDictionary<string, Hir.BoundTypeRef>? TraitFieldTypes(string name, SourceLocation at) =>
        TraitFieldTypes(BindTypeNamed(name, at));

    private Dictionary<string, Hir.BoundTypeRef>? TraitFieldTypes(BoundType? trait) =>
        trait is not null && DeclarationOf(trait) is { Declaration: TraitDecl declared, Module: var module }
            ? declared.Fields.ToDictionary(
                field => field.Name, field => new Hir.BoundTypeRef(field.Type, BindTypeIn(field.Type, module.Name)))
            : null;

    internal int? StringAliasHops(TypeRef type) =>
        BindType(type) is { } bound
        && ResolveBaseType(bound) is { Base.Identity: BoundTypeIdentity.BuiltIn { Name: "String" } } resolved
            ? resolved.AliasHops
            : null;

    internal BoundTypeIdentity.Declared? VisibleTypeIdentity(TypeRef type) =>
        VisibleTypeHead(type)?.Identity as BoundTypeIdentity.Declared;

    internal BoundTypeIdentity.Declared? VisibleTypeIdentity(Hir.BoundTypeRef type) => VisibleTypeIdentity(type.Written);

    internal BoundType? VisibleTypeHead(Hir.BoundTypeRef type) => VisibleTypeHead(type.Written);

    /// <summary>The declared type the bare name <paramref name="name"/> names where it is written at
    /// <paramref name="at"/>, or anywhere in the module when null.</summary>
    internal BoundType? VisibleTypeHead(string name, SourceLocation? at = null) =>
        VisibleTypeHead(name, at ?? NoLocation, _module);

    internal BoundType? VisibleTypeHead(TypeRef type)
    {
        if (_typeParameters.ContainsKey(type)) return null;
        var resolved = type.Name.IndexOf('.') >= 0
            ? ImportQualifiedType(type.Name, type.Location)
            : type.TypeArgs.Count == 0
                ? BindType(type, ScopeOf(type))
                : BindType(TypeName.Simple(type.Name), type.Location, ScopeOf(type));
        return resolved is { Identity: BoundTypeIdentity.Declared } bound
            && BoundTypeOrigins.IsVisible(bound) ? bound : null;
    }

    private BoundType? VisibleTypeHead(string name, SourceLocation location, ModuleDecl scope)
    {
        var resolved = name.IndexOf('.') >= 0
            ? ImportQualifiedType(name, location)
            : BindType(TypeName.Simple(name), location, scope);
        return resolved is { Identity: BoundTypeIdentity.Declared } bound
            && BoundTypeOrigins.IsVisible(bound) ? bound : null;
    }

    public BoundType? BindType(TypeRef type) =>
        _boundTypes.TryGetValue(type, out var bound)
            ? bound
            : BindType(type, ScopeOf(type));

    internal BoundType? BindType(TypeName name, SourceLocation? location = null) =>
        BindType(name, location ?? NoLocation, _module);

    internal BoundType? BindType(string name, IReadOnlyList<TypeRef> typeArgs, SourceLocation location) =>
        BindType(name, typeArgs, location, _module);

    internal BoundType? BindType(ExampleType type) =>
        type.Written is { } written ? BindType(written) : BindType(type.Name, type.Location, _module);

    private BoundType? BindType(ExampleType type, ModuleDecl scope) =>
        type.Written is { } written ? BindType(written, scope) : BindType(type.Name, type.Location, scope);

    public BoundType? ConstructType(TypeRef written)
    {
        var parts = written.Name.Split('.');
        if (parts.Length == 1)
            return BindType(written);
        if (LocalConstructVariant(parts) is not null)
            return null;
        return ImportQualifiedType(written);
    }

    internal BoundType? ConstructType(TypeName name, SourceLocation? location = null)
    {
        var parts = name.Head.Split('.');
        if (parts.Length == 1)
            return BindType(name, location);
        if (LocalConstructVariant(parts) is not null)
            return null;
        return ImportQualifiedType(name, location);
    }

    internal BoundType? ConstructType(string name, SourceLocation? location = null) =>
        ConstructType(TypeName.Simple(name), location);

    internal BoundType? ImportQualifiedType(TypeRef written)
    {
        var parts = written.Name.Split('.');
        var member = parts[^1];
        var prefix = string.Join(".", parts.Take(parts.Length - 1));
        _importBindings ??= ImportBindings.For(_module, _moduleLookup);
        if (_importBindings.Bind(prefix, member) is not { } declaringName
            || !_moduleLookup.TryGetValue(declaringName, out var declaring))
        {
            return null;
        }
        return BindType(member, written.TypeArgs, written.Location, declaring, _module);
    }

    internal BoundType? ImportQualifiedType(TypeName name, SourceLocation? location = null)
    {
        var parts = name.Head.Split('.');
        var member = parts[^1];
        var prefix = string.Join(".", parts.Take(parts.Length - 1));
        _importBindings ??= ImportBindings.For(_module, _moduleLookup);
        if (_importBindings.Bind(prefix, member) is not { } declaringName
            || !_moduleLookup.TryGetValue(declaringName, out var declaring))
        {
            return null;
        }
        return BindType(name with { Head = member }, location ?? NoLocation, declaring, _module);
    }

    internal BoundType? ImportQualifiedType(string name, SourceLocation? location = null) =>
        ImportQualifiedType(TypeName.Simple(name), location);

    /// <summary>The fields a construct spelled <paramref name="written"/> assigns, as declared. A reader that binds
    /// a field's type takes <see cref="ConstructFieldSlots"/>, which gives the type the construct's type arguments
    /// instantiate.</summary>
    public IReadOnlyList<FieldDecl>? ConstructFields(TypeRef written) =>
        ConstructFieldSlots(written)?.Select(slot => slot.Field).ToList();

    /// <summary>The names of the fields a construct of <paramref name="type"/> assigns, as
    /// <see cref="ConstructFields"/> lists them for its spelling.</summary>
    public IEnumerable<string>? ConstructFieldNames(BoundType type)
    {
        if (LocalConstructVariant(type.Name.Head.Split('.')) is { } variant)
            return variant.Fields.Select(field => field.Name);
        return DeclarationOf(type)?.Declaration switch
        {
            ShapeDecl shape => shape.Fields.Select(field => field.Name),
            EntityDecl entity => entity.Fields.Select(field => field.Name),
            _ => null,
        };
    }

    /// <summary>The fields a construct spelled <paramref name="written"/> assigns, each with the type its slot
    /// has: the field's written type, or the member type the construct's type arguments instantiate.</summary>
    public IReadOnlyList<(FieldDecl Field, Binding.ScopeType Type)>? ConstructFieldSlots(TypeRef written)
    {
        var parts = written.Name.Split('.');
        if (LocalConstructVariant(parts) is { } variant)
            return [.. variant.Fields.Select(field => (field, Binding.ScopeType.Of(field.Type)))];
        if (ConstructType(written) is not { } bound)
            return null;
        var fields = DeclarationOf(bound)?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            _ => null,
        };
        // The written node stands for the field while it binds to the instance itself.
        return fields?.Select(field => (field, MemberTypeOf(bound, field.Name) is { } member
                && !(BindType(field.Type) is { } declared && SameType(member, declared))
            ? Binding.ScopeType.Of(member)
            : Binding.ScopeType.Of(field.Type))).ToList();
    }

    private UnionVariant? LocalConstructVariant(string[] parts)
    {
        if (parts.Length != 2)
            return null;
        return VariantDomains.BuildIndex([_module], _module)
            .DomainOf(parts[0])?
            .Variant(parts[1]);
    }

    private readonly ConcurrentDictionary<AstNode, BoundType> _foldSlots = new(RejectionSites.ReferenceComparer<AstNode>.Instance);

    internal void PublishFoldSlot(CallExpr fold, BoundType slot) => _foldSlots[fold] = slot;

    internal BoundType? FoldSlotOf(AstNode fold) => _foldSlots.TryGetValue(fold, out var slot) ? slot : null;

    private readonly ConcurrentDictionary<AstNode, byte> _foldStepItems = new(RejectionSites.ReferenceComparer<AstNode>.Instance);

    internal void PublishFoldStepItem(AstNode item) => _foldStepItems[item] = 0;

    internal bool IsFoldStepItem(AstNode item) => _foldStepItems.ContainsKey(item);

    internal (string Module, string Name, IReadOnlyList<string> Parameters)? GenericUnionOf(BoundType union) =>
        ResolveBaseType(union)?.Base is { } resolved
        && DeclarationOf(resolved) is { Declaration: UnionDecl { TypeParams.Count: > 0 } declaration, Module: var module }
            ? (module.Name, declaration.Name, declaration.TypeParams)
            : null;

    internal BoundType Instantiated(BoundType type, BoundType instance)
    {
        if (GenericUnionOf(instance) is not { } generic
            || ResolveBaseType(instance)?.Base is not { } resolved
            || resolved.TypeArguments.Count != generic.Parameters.Count)
            return type;
        var (module, name, parameters) = generic;
        var substitutions = parameters
            .Select((parameter, index) => (parameter, argument: resolved.TypeArguments[index]))
            .ToDictionary(pair => pair.parameter, pair => pair.argument, StringComparer.Ordinal);
        return SubstituteTypeParameters(type, module, name, substitutions);
    }

    internal static void BindTypeParameters(
        BoundType pattern, BoundType actual, string module, string declaration, Dictionary<string, List<BoundType>> bindings,
        Func<BoundType, BoundType, bool>? repeated = null, Action<IReadOnlyList<BoundType>, BoundType>? again = null)
    {
        if (pattern.Identity is BoundTypeIdentity.TypeParameter parameter
            && string.Equals(parameter.ModuleName, module, StringComparison.Ordinal)
            && string.Equals(parameter.DeclarationName, declaration, StringComparison.Ordinal))
        {
            if (!bindings.TryGetValue(parameter.Name, out var evidence))
                bindings[parameter.Name] = evidence = [];
            if (evidence.Any(earlier => SameType(earlier, actual)))
            {
                again?.Invoke(evidence, actual);
                return;
            }
            foreach (var earlier in evidence)
                if (repeated?.Invoke(earlier, actual) == true)
                    break;
            evidence.Add(actual);
            return;
        }
        if (pattern.TypeArguments.Count == 0
            || pattern.TypeArguments.Count != actual.TypeArguments.Count
            || pattern.Identity != actual.Identity)
            return;
        for (var i = 0; i < pattern.TypeArguments.Count; i++)
            BindTypeParameters(pattern.TypeArguments[i], actual.TypeArguments[i], module, declaration, bindings, repeated, again);
    }

    public BoundTypeDeclaration? DeclarationOf(BoundType type)
    {
        if (type.Identity is not BoundTypeIdentity.Declared declared
            || !_moduleLookup.TryGetValue(declared.ModuleName, out var module))
        {
            return null;
        }

        var declaration = module.Declarations.FirstOrDefault(candidate =>
            string.Equals(DeclaredTypeName(candidate), declared.Name, StringComparison.Ordinal));
        return declaration switch
        {
            TypeAliasDecl => new BoundTypeDeclaration(module, declaration, 0),
            ShapeDecl shape => new BoundTypeDeclaration(module, declaration, shape.TypeParams.Count),
            EntityDecl entity => new BoundTypeDeclaration(module, declaration, entity.TypeParams.Count),
            UnionDecl union => new BoundTypeDeclaration(module, declaration, union.TypeParams.Count),
            EnumDecl => new BoundTypeDeclaration(module, declaration, 0),
            TraitDecl => new BoundTypeDeclaration(module, declaration, 0),
            ErrorDecl => new BoundTypeDeclaration(module, declaration, 0),
            _ => null,
        };
    }

    internal List<string> ShapesDeclaring(IReadOnlyCollection<string> fields)
    {
        var found = new List<string>();
        void Add(ModuleDecl owner, string? qualifier, IReadOnlyList<string> listed)
        {
            foreach (var declaration in owner.Declarations)
            {
                var (name, declared) = declaration switch
                {
                    ShapeDecl shape => (shape.Name, shape.Fields),
                    EntityDecl entity => (entity.Name, entity.Fields),
                    _ => (null, null),
                };
                if (name is null || declared is null
                    || listed.Count > 0 && !listed.Contains(name)
                    || !fields.All(field => declared.Any(candidate => candidate.Name == field)))
                {
                    continue;
                }
                var spelled = qualifier is null ? name : $"{qualifier}.{name}";
                if (!found.Contains(spelled)) found.Add(spelled);
            }
        }
        Add(_module, null, []);
        foreach (var import in _module.Imports)
            if (_moduleLookup.TryGetValue(import.ModulePath, out var imported) && !ReferenceEquals(imported, _module))
                Add(imported, import.Alias, import.TypeList);
        return found;
    }

    public BoundTypeDeclaration? ResolvedDeclarationOf(BoundType type) =>
        ResolveBaseType(type) is { Base: var baseType }
            ? DeclarationOf(baseType)
            : null;

    /// <summary>The names of the fields of the shape, entity or trait that <see cref="ResolvedDeclarationOf"/> gives,
    /// in written order; empty for any other type.</summary>
    public IReadOnlyList<string> FieldNamesOf(BoundType type) => ResolvedDeclarationOf(type)?.Declaration switch
    {
        ShapeDecl shape => [.. shape.Fields.Select(field => field.Name)],
        EntityDecl entity => [.. entity.Fields.Select(field => field.Name)],
        TraitDecl trait => [.. trait.Fields.Select(field => field.Name)],
        _ => [],
    };

    /// <summary>The type that the first parameter of the pure function <paramref name="function"/> binds to here;
    /// null for a function of another kind or with no parameter.</summary>
    public BoundType? PureReceiverTypeOf(SymbolEntry function) =>
        function.Declaration is FunctionDecl { Kind: FunctionKind.Pure, Params.Count: > 0 } pure
            ? BindType(pure.Params[0].Type)
            : null;

    public IReadOnlyList<BoundTypeDeclaration> AliasDeclarationsOf(TypeRef type) =>
        BindType(type) is { } bound ? AliasDeclarationsOf(bound) : Array.Empty<BoundTypeDeclaration>();

    public IReadOnlyList<BoundTypeDeclaration> AliasDeclarationsOf(BoundType type)
    {
        var resolved = ResolveBaseType(type);
        if (resolved is null) return Array.Empty<BoundTypeDeclaration>();

        var aliases = new List<BoundTypeDeclaration>();
        foreach (var hop in resolved.AliasPath)
        {
            if (DeclarationOf(hop) is { Declaration: TypeAliasDecl } declaration)
                aliases.Add(declaration);
        }
        return aliases;
    }

    public IReadOnlyList<CheckClause> AliasChecksOf(BoundType type)
    {
        if (ResolveBaseType(type) is not { } resolved)
            return Array.Empty<CheckClause>();
        var checks = new List<CheckClause>();
        foreach (var hop in resolved.AliasPath)
            if (DeclarationOf(hop)?.Declaration is TypeAliasDecl alias)
                checks.AddRange(alias.Checks);
        return checks;
    }

    public IReadOnlyList<CheckClause> AliasChecksOf(TypeRef type)
    {
        try
        {
            return BindType(type) is { } bound ? AliasChecksOf(bound) : Array.Empty<CheckClause>();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Array.Empty<CheckClause>();
        }
    }

    private Dictionary<AstNode, ModuleDecl>? _foreignCheckNodes;

    internal ModuleDecl? ForeignCheckOwner(AstNode node)
    {
        var map = Volatile.Read(ref _foreignCheckNodes);
        if (map is null)
        {
            var nodes = new Dictionary<AstNode, ModuleDecl>(NodeIdentity.Instance);
            void Collect(AstNode at, ModuleDecl owner)
            {
                if (nodes.ContainsKey(at))
                    return;
                nodes[at] = owner;
                foreach (var child in AstWalk.Children(at))
                    Collect(child, owner);
            }
            foreach (var module in BuiltOver.Concat(VisibleModules))
            {
                if (string.Equals(module.Name, _module.Name, StringComparison.Ordinal))
                    continue;
                foreach (var declaration in module.Declarations)
                {
                    var checks = declaration switch
                    {
                        TypeAliasDecl alias => alias.Checks,
                        ShapeDecl shape => shape.Checks,
                        EntityDecl entity => entity.Checks,
                        _ => [],
                    };
                    foreach (var check in checks)
                        Collect(check.Condition, module);
                }
            }
            map = Interlocked.CompareExchange(ref _foreignCheckNodes, nodes, null) ?? nodes;
        }
        return map.TryGetValue(node, out var found) ? found : null;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<ModuleDecl, ModuleAnalysis> _foreignAnalyses =
        new(NodeIdentity.Instance);

    internal ModuleAnalysis AnalysisOwning(AstNode node) =>
        ForeignCheckOwner(node) is { } owner
            ? InModule(owner)
            : this;

    internal ModuleAnalysis InModule(ModuleDecl module) =>
        ReferenceEquals(module, Module)
            ? this
            : _foreignAnalyses.GetOrAdd(module, owner => Build(owner, BuiltOver));

    internal bool NamesAliasIn(AstNode target, BoundType alias, ModuleDecl scope)
    {
        var spelled = target switch
        {
            IdentifierExpr id => id.Name,
            QualifiedIdentifierExpr dotted => string.Join(".", dotted.Parts),
            _ => null,
        };
        return spelled is not null
            && BindType(TypeName.Simple(spelled), target.Location, scope) is { } there
            && SameIdentity(there, alias);
    }

    private sealed class NodeIdentity : IEqualityComparer<AstNode>
    {
        public static readonly NodeIdentity Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    internal static bool ReadsBeyond(AstNode condition, IReadOnlyCollection<string> names)
    {
        var stack = new Stack<AstNode>();
        stack.Push(condition);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            switch (node)
            {
                case CallExpr:
                case QualifiedIdentifierExpr:
                    return true;
                case IdentifierExpr id when !names.Contains(id.Name, StringComparer.Ordinal):
                    return true;
            }
            foreach (var child in AstWalk.Children(node)) stack.Push(child);
        }
        return false;
    }

    public VariantDomain? VariantDomainOf(
        BoundType type, VariantDomains.InjectionScope injectionScope)
    {
        var resolved = ResolveBaseType(type)?.Base;
        if (resolved is null) return null;
        if (resolved.Identity is BoundTypeIdentity.BuiltIn builtIn)
        {
            if (string.Equals(builtIn.Name, "ExternFault", StringComparison.Ordinal))
                return VariantDomains.ExternFaultDomain(injectionScope);
            return VariantDomains.BuiltInUnionDomains.FirstOrDefault(domain =>
                       string.Equals(domain.Name, builtIn.Name, StringComparison.Ordinal))
                   ?? VariantDomains.BuiltInErrorDomains.FirstOrDefault(domain =>
                       string.Equals(domain.Name, builtIn.Name, StringComparison.Ordinal));
        }

        var declaration = DeclarationOf(resolved);
        return declaration is null
            ? null
            : VariantDomains.DomainOf(
                declaration.Module.Name, declaration.Declaration, injectionScope);
    }

    internal VariantDomain? ErrorDomainOf(RejectionHandling handling) =>
        RejectionSites.ErrorDomainOf(handling, _moduleLookup);

    internal VariantDomains.InjectionScope VariantInjectionScope()
    {
        if (Volatile.Read(ref _variantInjectionScope) is { } cached) return cached;
        var built = VariantDomains.InjectionScope.Build([.. _moduleLookup.Values]);
        return Interlocked.CompareExchange(ref _variantInjectionScope, built, null) ?? built;
    }

    private VariantDomains.InjectionScope? _variantInjectionScope;

    internal BoundType? CaseTypeOf(BoundType union, string caseName, VariantDomains.InjectionScope scope)
    {
        if (ResolveBaseType(union)?.Base is not { Identity: BoundTypeIdentity.Declared declared } resolved
            || DeclarationOf(resolved)?.Declaration is not (UnionDecl or ErrorDecl)
            || VariantDomainOf(resolved, scope) is not { } domain
            || !domain.Declares(caseName))
            return null;
        if (domain.TypeCaseOf(caseName) is { } caseType)
            return DeclaringModuleOf(resolved) is { } owner && BindType(caseType, owner) is { } bound
                ? BoundTypeOrigins.Through(Instantiated(bound, resolved), resolved)
                : null;
        return BoundTypeOrigins.Derived(resolved.Respelled(
            $"{resolved.Name.Head}.{caseName}",
            new BoundTypeIdentity.Case(declared.ModuleName, declared.Name, caseName)), resolved);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Part of the analysis surface its readers call; it no longer reads the analysis's state (#1651).")]
    internal BoundType? UnionOfCase(BoundType type) =>
        type.Identity is BoundTypeIdentity.Case @case
            ? BoundTypeOrigins.Derived(type.Respelled(
                @case.UnionName,
                new BoundTypeIdentity.Declared(@case.ModuleName, @case.UnionName)), type)
            : null;

    public bool DeclaresMember(BoundType type, string memberName) =>
        (UnionOfCase(type) is not null || ResolveBaseType(type) is { } resolved && DeclarationOf(resolved.Base) is not null)
        && MemberTypeOf(type, memberName) is not null;

    public BoundType? MemberTypeOf(BoundType type, string memberName)
    {
        // A case narrowed by a pattern reads its payload (#1241, D16).
        if (UnionOfCase(type) is { } union)
        {
            var payload = VariantDomainOf(union, VariantInjectionScope())
                ?.PayloadOf(((BoundTypeIdentity.Case)type.Identity).CaseName)
                ?.FirstOrDefault(field => string.Equals(field.Name, memberName, StringComparison.Ordinal));
            return payload is not null
                   && DeclaringModuleOf(union) is { } owner
                   && BindType(payload.Type, owner) is { } payloadType
                ? BoundTypeOrigins.Through(Instantiated(payloadType, union), union)
                : null;
        }
        var resolved = ResolveBaseType(type);
        if (resolved is null) return null;
        if (MapEntry.FieldOf(resolved.Base, memberName) is { } entryField) return entryField;
        var declaration = DeclarationOf(resolved.Base);
        if (declaration is null
            && resolved.Base.Identity is BoundTypeIdentity.BuiltIn timeType
            && TemporalMembers.Of(timeType.Name, memberName) is { Arity: 0 } component)
            return BuiltInType(component.Result, resolved.Base.Location);
        if (declaration is null) return null;
        var (fields, typeParameters) = declaration.Declaration switch
        {
            ShapeDecl shape => (shape.Fields, shape.TypeParams),
            EntityDecl entity => (entity.Fields, entity.TypeParams),
            TraitDecl trait => (trait.Fields, (IReadOnlyList<string>)Array.Empty<string>()),
            _ => (null, null),
        };
        var fieldType = fields?.FirstOrDefault(field =>
            string.Equals(field.Name, memberName, StringComparison.Ordinal))?.Type;
        if (fieldType is null || typeParameters is null) return null;
        var bound = BindType(fieldType, declaration.Module);
        if (bound is null) return null;
        if (typeParameters.Count == 0) return BoundTypeOrigins.Through(bound, resolved.Base);
        if (typeParameters.Count != resolved.Base.TypeArguments.Count) return null;
        var substitutions = typeParameters
            .Select((name, index) => (name, type: resolved.Base.TypeArguments[index]))
            .ToDictionary(pair => pair.name, pair => pair.type, StringComparer.Ordinal);
        return BoundTypeOrigins.Through(SubstituteTypeParameters(bound, declaration.Module.Name,
            declaration.Declaration switch
            {
                ShapeDecl shape => shape.Name,
                EntityDecl entity => entity.Name,
                _ => string.Empty,
            }, substitutions), resolved.Base);
    }

    public ModuleDecl? DeclaringModuleOf(BoundType type) => type.Identity switch
    {
        BoundTypeIdentity.Declared declared when _moduleLookup.TryGetValue(
            declared.ModuleName, out var module) => module,
        BoundTypeIdentity.TypeParameter parameter when _moduleLookup.TryGetValue(
            parameter.ModuleName, out var module) => module,
        _ => null,
    };

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Part of the analysis surface its readers call; it no longer reads the analysis's state (#1651).")]
    public BoundType BuiltInType(string name, SourceLocation location) =>
        BoundType.Made(name, new BoundTypeIdentity.BuiltIn(name), [], location);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Part of the analysis surface its readers call; it no longer reads the analysis's state (#1651).")]
    public BoundType BuiltInType(
        string name, IReadOnlyList<BoundType> arguments, SourceLocation location) =>
        BoundType.Made(name, new BoundTypeIdentity.BuiltIn(name), arguments, location);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Part of the analysis surface its readers call; it no longer reads the analysis's state (#1651).")]
    public BoundType Relocate(BoundType type, SourceLocation location) =>
        BoundTypeOrigins.Derived(
            BoundType.Made(type.Name.Head, type.Identity, type.TypeArguments, location), type);

    public ResolvedBoundType? ResolveBaseType(BoundType type) =>
        WalkAliases(type) is { Base: { } baseType } walk
            ? new ResolvedBoundType(type, baseType, walk.Path)
            : null;

    public bool IsRecord(BoundType? type) =>
        type is { Identity: BoundTypeIdentity.Declared }
        && ResolveBaseType(type) is { AliasHops: 0 } resolved
        && DeclarationOf(resolved.Base)?.Declaration is ShapeDecl or EntityDecl;

    public BoundType? BindPatternQualifier(AstNode pattern) =>
        Binding.WrittenOwners.PatternUnionOwner(pattern, this) is not { } owner
            ? null
            : BindQualifier(Binding.WrittenOwners.PatternOwnerPrefix(pattern, this), owner, pattern.Location);

    internal BoundType? BindPatternQualifier(string typeName, SourceLocation location)
    {
        var parts = typeName.Split('.');
        if (parts.Length < 2) return null;
        var index = parts[parts.Length - 2] == "Variants" && ReadsTheHolder(parts)
            ? (parts.Length >= 3 ? parts.Length - 3 : -1)
            : parts.Length - 2;
        if (index < 0) return null;
        var prefix = index <= 0 ? null : string.Join(".", parts.Take(index));
        return BindQualifier(prefix, parts[index], location);
    }

    private BoundType? BindQualifier(string? prefix, string owner, SourceLocation? location = null)
    {
        var scope = _module;
        if (prefix is not null)
        {
            _importBindings ??= ImportBindings.For(_module, _moduleLookup);
            if (_importBindings.Bind(prefix, owner) is not { } declaring
                || !_moduleLookup.TryGetValue(declaring, out scope))
            {
                return null;
            }
        }
        return BindType(TypeName.Simple(owner), location ?? NoLocation, scope, _module);
    }

    public bool NamesCaseAsWritten(IReadOnlyList<string> parts) =>
        parts.Count >= 2
        && string.Equals(parts[^2], "Variants", StringComparison.Ordinal)
        && BindQualifier(parts.Count > 2 ? string.Join(".", parts.Take(parts.Count - 2)) : null, parts[^2])
            is { } owner
        && VariantDomainOf(owner, VariantInjectionScope())?.Declares(parts[^1]) == true;

    public bool ReadsTheHolder(IReadOnlyList<string> parts) =>
        parts.Count >= 2
        && string.Equals(parts[^2], "Variants", StringComparison.Ordinal)
        && !NamesCaseAsWritten(parts)
        && !(BindQualifier(parts.Count > 2 ? string.Join(".", parts.Take(parts.Count - 2)) : null, parts[^2])
                 is { } written
             && VariantDomainOf(written, VariantInjectionScope()) is not null
             && (parts.Count < 3
                 || BindQualifier(parts.Count > 3 ? string.Join(".", parts.Take(parts.Count - 3)) : null, parts[^3])
                     is null))
        && (parts.Count < 3
            || HolderOwner(parts, parts.Count - 2, subject: null) is not { IsEnum: true } owner
            || !owner.Declares(parts[^1]));

    internal string? ModuleAliasRemedy(AstNode spelled, string unionName, string variant)
    {
        if (Binding.WrittenOwners.PatternOwnerPrefix(spelled, this) is not { } prefix
            || !string.Equals(prefix, unionName, StringComparison.Ordinal)
            || Binding.WrittenOwners.PatternUnionOwner(spelled, this) is not { } owner)
            return null;
        _importBindings ??= ImportBindings.For(_module, _moduleLookup);
        return _importBindings.ModuleOf(prefix) is { } module
            ? $"'{prefix}.{owner}' names '{module}.{owner}' through the module alias '{prefix}'; "
              + $"write '{unionName}.{variant}' or '{variant}'"
            : null;
    }

    internal EnumHolder? EnumReadThroughAHolder(IReadOnlyList<string> parts, BoundType? subject = null)
    {
        for (var index = 1; index + 1 < parts.Count; index++)
        {
            if (!string.Equals(parts[index], "Variants", StringComparison.Ordinal)
                || NamesCaseAsWritten([.. parts.Take(index + 2)]))
                continue;
            if (HolderOwner(parts, index, subject) is { IsEnum: true } domain && domain.Declares(parts[index + 1]))
                return new EnumHolder(domain, index, domain.Declares("Variants"));
        }
        return null;
    }

    internal bool NamesAnExample(IReadOnlyList<string> parts, int index) =>
        ExampleRootReadings([.. parts.Take(index + 1)], unselected: true).Count > 0;

    internal bool DeclaresInlineRejection(BoundType type, string name) => InlineRejectionOwner(type, name) is not null;

    internal BoundTypeIdentity.Declared? InlineRejectionOwner(BoundType type, string name) =>
        (ResolveBaseType(type) is { } resolved ? resolved.AliasPath.Append(resolved.Base) : [type])
        .Select(step => step.Identity)
        .OfType<BoundTypeIdentity.Declared>()
        .FirstOrDefault(declared => declared.ModuleName is { } module
                                    && DomainsOfModule(module)?.AliasRejectionsOf(declared.Name) is { } rejections
                                    && string.Equals(rejections.DeclaringModule, module, StringComparison.Ordinal)
                                    && rejections.Declares(name));

    internal BoundType? InlineRejectionMemberTypeOf(BoundType owner, string rejection, string member)
    {
        if (!string.Equals(member, "Message", StringComparison.Ordinal)
            || InlineRejectionOwner(owner, rejection) is not { ModuleName: { } module } declaring
            || !_moduleLookup.TryGetValue(module, out var declaringModule))
            return null;
        var checks = declaringModule.Declarations.FirstOrDefault(d => d switch
        {
            TypeAliasDecl alias => alias.Name == declaring.Name,
            ShapeDecl shape => shape.Name == declaring.Name,
            EntityDecl entity => entity.Name == declaring.Name,
            _ => false,
        }) switch
        {
            TypeAliasDecl alias => alias.Checks,
            ShapeDecl shape => shape.Checks,
            EntityDecl entity => entity.Checks,
            _ => [],
        };
        return checks.FirstOrDefault(check => RejectionForms.Resolve(check.RejectsExpr) is { Owner: null } form
                                              && string.Equals(form.Variant, rejection, StringComparison.Ordinal)) is { } named
               && AliasRejectionKinds.MessageOf(named) is not null
            ? BuiltInType("String", new SourceLocation(0, 0))
            : null;
    }

    internal BoundType? InlineRejectionValueMemberTypeOf(IReadOnlyList<string> parts)
    {
        if (parts.Count < 3)
            return null;
        var ownerName = string.Join(".", parts.Take(parts.Count - 2));
        if ((ConstructType(ownerName) ?? ImportQualifiedType(ownerName)) is not { } owner
            || !DeclaresInlineRejection(owner, parts[^2])
            || NamesAnExample(parts, parts.Count - 2))
            return null;
        return InlineRejectionMemberTypeOf(owner, parts[^2], parts[^1]);
    }

    internal CaseMemberRead? CaseMemberReadOf(IReadOnlyList<string> parts)
    {
        for (var index = parts.Count - 1; index >= 1; index--)
        {
            var prefix = index > 1 ? string.Join(".", parts.Take(index - 1)) : null;
            if (BindQualifier(prefix, parts[index - 1]) is { } owner
                && (VariantDomainOf(owner, VariantInjectionScope())?.Declares(parts[index]) == true
                    || DeclaresInlineRejection(owner, parts[index]) && !NamesAnExample(parts, index)))
            {
                return index + 1 == parts.Count
                    ? null
                    : CaseMembersOf(parts, index, owner, rejection: VariantDomainOf(owner, VariantInjectionScope())?.Declares(parts[index]) != true);
            }
            if (index >= 2 && string.Equals(parts[index - 1], "Variants", StringComparison.Ordinal))
            {
                var holderPrefix = index > 2 ? string.Join(".", parts.Take(index - 2)) : null;
                if (BindQualifier(holderPrefix, parts[index - 2]) is { } holderOwner
                    && VariantDomainOf(holderOwner, VariantInjectionScope()) is { IsEnum: false } holderDomain
                    && holderDomain.Declares(parts[index]))
                {
                    return index + 1 == parts.Count
                        ? null
                        : CaseMembersOf(parts, index, holderOwner, rejection: false);
                }
            }
        }
        return null;
    }

    internal CaseMemberRead CaseMembersOf(IReadOnlyList<string> parts, int caseIndex, BoundType owner, bool rejection = false)
    {
        BoundType? read = ResolveBaseType(owner)?.Base ?? owner;
        for (var member = caseIndex + 1; member < parts.Count; member++)
        {
            var intrinsic = IntrinsicMemberCalls.IsReserved(parts[member]);
            // An inline rejection's value is its own record, not its owner's.
            var receiver = read;
            read = (rejection && member == caseIndex + 1
                    ? InlineRejectionMemberTypeOf(owner, parts[caseIndex], parts[member])
                    : MemberTypeOf(receiver, parts[member]))
                ?? (intrinsic && !(rejection && member == caseIndex + 1) ? IntrinsicOn(receiver, parts[member]) : null)
                ?? (intrinsic && rejection && member == caseIndex + 1
                    ? HirReader.After.SynthesizePath(
                        [.. parts.Take(member + 1)], NoLocation, EmptyScope, EmptyTypes, null, this)
                    : null);
            if (read is null)
                return intrinsic ? new CaseMemberRead(null, member) : new CaseMemberRead(member, null);
        }
        return new CaseMemberRead(null, null);
    }

    internal (int Holder, string Owner, string Kind)? RejectionReadThroughAHolder(IReadOnlyList<string> parts)
    {
        for (var index = 1; index + 1 < parts.Count; index++)
        {
            if (!string.Equals(parts[index], "Variants", StringComparison.Ordinal)
                || NamesCaseAsWritten([.. parts.Take(index + 2)]))
                continue;
            var prefix = index > 1 ? string.Join(".", parts.Take(index - 1)) : null;
            if (BindQualifier(prefix, parts[index - 1]) is not { } owner
                || VariantDomainOf(owner, VariantInjectionScope())?.Declares(parts[index + 1]) == true
                || InlineRejectionOwner(owner, parts[index + 1]) is null
                || owner.Identity is not BoundTypeIdentity.Declared declared)
                continue;
            var kind = DeclarationOf(owner)?.Declaration switch
            {
                ShapeDecl => "shape",
                EntityDecl => "entity",
                _ => "alias",
            };
            return (index, $"{declared.ModuleName}.{declared.Name}", kind);
        }
        return null;
    }

    private BoundType? IntrinsicOn(BoundType receiver, string member) =>
        HirReader.After.SynthesizeMember(receiver, member, NoLocation, EmptyScope, EmptyTypes, null, this);

    private VariantDomain? HolderOwner(IReadOnlyList<string> parts, int holder, BoundType? subject)
    {
        var owner = parts[holder - 1];
        var prefix = holder > 1 ? string.Join(".", parts.Take(holder - 1)) : null;
        if (BindQualifier(prefix, owner) is { } bound)
            return VariantDomainOf(bound, VariantInjectionScope());
        return prefix is null && subject is not null
               && VariantDomainOf(subject, VariantInjectionScope()) is { } domain
               && (string.Equals(domain.Name, owner, StringComparison.Ordinal)
                   || string.Equals(subject.Name.Head, owner, StringComparison.Ordinal))
            ? domain
            : null;
    }

    public bool PatternQualifierNames(AstNode pattern, string unionName, string? declaringModule)
    {
        if (BindPatternQualifier(pattern) is not { } qualifier)
        {
            return Binding.WrittenOwners.PatternOwnerPrefix(pattern, this) is null
                   && string.Equals(
                       Binding.WrittenOwners.PatternUnionOwner(pattern, this), unionName, StringComparison.Ordinal);
        }
        var resolved = ResolveBaseType(qualifier);
        var aliasChain = resolved is not null ? resolved.AliasPath : [qualifier];
        foreach (var step in aliasChain)
            if (step.Identity is BoundTypeIdentity.Declared own
                && string.Equals(own.Name, unionName, StringComparison.Ordinal)
                && (declaringModule is null || string.Equals(own.ModuleName, declaringModule, StringComparison.Ordinal))
                && DeclarationOf(step) is { Declaration: TypeAliasDecl })
                return true;
        if (resolved?.Base.Identity is not { } identity)
            return false;
        var (module, name) = identity switch
        {
            BoundTypeIdentity.Declared declared => (declared.ModuleName, declared.Name),
            BoundTypeIdentity.BuiltIn builtIn => (VariantDomains.BuiltInModule, builtIn.Name),
            _ => (null, null),
        };
        return name is not null
               && string.Equals(name, unionName, StringComparison.Ordinal)
               && (declaringModule is null
                   || string.Equals(module, declaringModule, StringComparison.Ordinal));
    }

    public bool HandlingQualifierNames(AstNode pattern, string unionName, string? declaringModule)
    {
        if (PatternQualifierNames(pattern, unionName, declaringModule))
            return true;
        if (declaringModule is null
            || Binding.WrittenOwners.PatternOwnerPrefix(pattern, this) is not { } prefix
            || !string.Equals(
                Binding.WrittenOwners.PatternUnionOwner(pattern, this), unionName, StringComparison.Ordinal))
            return false;
        if (string.Equals(prefix, _module.Name, StringComparison.Ordinal))
            return string.Equals(declaringModule, _module.Name, StringComparison.Ordinal);
        string? reached = null;
        foreach (var import in _module.Imports)
        {
            if (!ImportBindings.QualifiersOf(import).Contains(prefix, StringComparer.Ordinal))
                continue;
            if (reached is not null && !string.Equals(reached, import.ModulePath, StringComparison.Ordinal))
                return false;
            reached = import.ModulePath;
        }
        return string.Equals(reached, declaringModule, StringComparison.Ordinal);
    }

    public IReadOnlyList<BoundType>? AliasCycleThrough(TypeAliasDecl alias)
    {
        if (!AliasesByName.TryGetValue(alias.Name, out var bound) || !ReferenceEquals(bound, alias))
            return null;
        var head = BindType(TypeName.Simple(alias.Name), alias.Location, _module);
        if (head is null) return null;
        var walk = WalkAliases(head);
        return walk.Cycle && walk.Path[walk.Path.Count - 1].Identity == head.Identity
            ? walk.Path
            : null;
    }

    private (List<BoundType> Path, BoundType? Base, bool Cycle) WalkAliases(BoundType type)
    {
        var path = new List<BoundType> { type };
        var seen = new HashSet<(string Module, string Name)>();
        var current = type;
        while (true)
        {
            if (current.Identity is BoundTypeIdentity.BuiltIn or BoundTypeIdentity.Case)
                return (path, current, false);
            if (current.Identity is not BoundTypeIdentity.Declared declared
                || !_moduleLookup.TryGetValue(declared.ModuleName, out var owner))
            {
                return (path, null, false);
            }
            if (!seen.Add((declared.ModuleName, declared.Name))) return (path, null, true);
            var alias = owner.Declarations.OfType<TypeAliasDecl>()
                .FirstOrDefault(candidate => string.Equals(
                    candidate.Name, declared.Name, StringComparison.Ordinal));
            if (alias is null)
                return (path, current, false);
            var next = BindType(alias.BaseType, owner);
            if (next is null) return (path, null, false);
            current = BoundTypeOrigins.Through(next, current);
            path.Add(current);
        }
    }

    public bool ValueFitsSlot(BoundType value, BoundType slot) =>
        ConversionLattice.Between(value, slot, this) is not null;

    public static bool SameType(BoundType left, BoundType right) => SameIdentity(left, right);

    public bool HasDeclaredEquality(BoundType type)
    {
        var current = type;
        var seen = new HashSet<(string Module, string Name)>();
        while (true)
        {
            if (current.Identity is BoundTypeIdentity.BuiltIn) return true;
            if (current.Identity is not BoundTypeIdentity.Declared declared
                || !_moduleLookup.TryGetValue(declared.ModuleName, out var owner)
                || !seen.Add((declared.ModuleName, declared.Name)))
            {
                return false;
            }
            var declaration = owner.Declarations.FirstOrDefault(candidate =>
                string.Equals(DeclaredTypeName(candidate), declared.Name, StringComparison.Ordinal));
            if (declaration is TypeAliasDecl alias)
            {
                var next = BindType(alias.BaseType, owner);
                if (next is null) return false;
                current = next;
                continue;
            }
            return declaration is not TraitDecl;
        }
    }

    public AggregateEquality? AggregateEqualityFor(string typeName) =>
        _equalityModels.TryGetValue(typeName, out var model) ? model : null;

    public bool IsAmbiguousAggregate(string typeName) => _ambiguousAggregates.Contains(typeName);

    public bool RebindsBuiltInName(string typeName) => _reboundBuiltInNames.Contains(typeName);

    public bool DeclarationClaimsBuiltInName(string name) =>
        _declarationClaimedBuiltInNames.Contains(name);

    public bool IsDeclaredNonAggregate(string typeName) => _declaredNonAggregates.Contains(typeName);

    public bool IsDeclaredAggregateSomewhere(string typeName) => _declaredAggregates.Contains(typeName);

    public string? MemberBaseTypeName(string typeName, string memberName)
    {
        string? FieldBaseName(TypeRef field) => IsTypeParameter(field)
            ? field.Name : TypeNameHere(field, throughAliases: true);

        var key = FieldOwnerKey(typeName);
        if (key is null) return null;
        if (FieldTypesByIdentity().TryGetValue((key, memberName), out var byIdentity))
            return FieldBaseName(byIdentity);
        if (!_fieldTypes.TryGetValue((typeName, memberName), out var fieldType))
            return null;
        var bound = BindType(fieldType);
        if (HasContestedFieldType(fieldType, bound))
            return null;
        if (bound is not null)
            return FieldBaseName(fieldType);
        if (VariantDomains.ResolveTypeOwnership(ScopeOf(fieldType), fieldType.Name, _moduleLookup).IsContested)
            return null;
        var current = fieldType.Name;
        for (int i = 0; i < 32 && _fieldAliasBase.TryGetValue(current, out var next); i++)
            current = next;
        return current;
    }

    private Dictionary<(string Type, string Field), TypeRef> FieldTypesByIdentity()
    {
        if (Volatile.Read(ref _fieldTypesByIdentity) is { } built)
            return built;
        var index = new Dictionary<(string Type, string Field), TypeRef>();
        foreach (var module in VisibleModules.Concat(BuiltOver))
        {
            foreach (var declaration in module.Declarations)
            {
                var (name, fields) = declaration switch
                {
                    ShapeDecl shape => (shape.Name, shape.Fields),
                    EntityDecl entity => (entity.Name, entity.Fields),
                    _ => ((string?)null, (IReadOnlyList<FieldDecl>?)null),
                };
                if (name is null || fields is null)
                    continue;
                foreach (var member in fields)
                    if (!index.ContainsKey((QualifiedTypeName(module.Name, name), member.Name)))
                        index[(QualifiedTypeName(module.Name, name), member.Name)] = member.Type;
            }
        }
        return Interlocked.CompareExchange(ref _fieldTypesByIdentity, index, null) ?? index;
    }

    private string? FieldOwnerKey(string name)
    {
        if (VariantDomains.ResolveTypeOwnership(_module, name, _moduleLookup).IsContested) return name;
        if (BindTypeName(name)?.Identity is BoundTypeIdentity.Declared declared)
            return QualifiedTypeName(declared.ModuleName, declared.Name);
        return name;
    }

    private Dictionary<(string Type, string Field), TypeRef>? _fieldTypesByIdentity;
    private readonly ConcurrentDictionary<(TypeRef Type, bool ThroughAliases), string?> _typeNamesHere = new();

    private static string QualifiedTypeName(string module, string name) => $"{module}.{name}";

    private string? TypeNameHere(TypeRef type, bool throughAliases)
    {
        if (_typeNamesHere.TryGetValue((type, throughAliases), out var known))
            return known;
        string? name = null;
        try
        {
            var bound = BindType(type);
            var target = bound is null ? null : throughAliases ? ResolveBaseType(bound)?.Base : bound;
            name = target?.Identity switch
            {
                BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
                BoundTypeIdentity.Declared declared => DeclaredNameHere(declared),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            name = null;
        }
        _typeNamesHere[(type, throughAliases)] = name;
        return name;
    }

    private string DeclaredNameHere(BoundTypeIdentity.Declared declared)
    {
        BoundType? here;
        try
        {
            here = BindTypeNamed(declared.Name);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            here = null;
        }
        return here?.Identity == declared
            ? declared.Name
            : QualifiedTypeName(declared.ModuleName, declared.Name);
    }

    public string? MemberDeclaredTypeName(string typeName, string memberName) =>
        MemberDeclaredTypeRef(typeName, memberName) is { } fieldType
            ? TypeNameHere(fieldType, throughAliases: false) ?? fieldType.Name
            : null;

    public bool IsTypeParameter(TypeRef type) => _typeParameters.ContainsKey(type);

    public TypeRef? MemberDeclaredTypeRef(string typeName, string memberName)
    {
        var key = FieldOwnerKey(typeName);
        if (key is null) return null;
        if (FieldTypesByIdentity().TryGetValue((key, memberName), out var byIdentity))
            return byIdentity;
        if (!_fieldTypes.TryGetValue((typeName, memberName), out var fieldType))
            return null;
        var bound = BindType(fieldType);
        return !HasContestedFieldType(fieldType, bound)
            && (bound is not null
                || !VariantDomains.ResolveTypeOwnership(ScopeOf(fieldType), fieldType.Name, _moduleLookup).IsContested)
            ? fieldType : null;
    }

    private bool HasContestedFieldType(TypeRef type, BoundType? bound) =>
        bound?.Identity is not BoundTypeIdentity.TypeParameter
        && (VariantDomains.ResolveTypeOwnership(ScopeOf(type), type.Name, _moduleLookup).IsContested
            || (bound is not null && DeclarationOf(bound)?.Declaration is TypeAliasDecl
                && FieldAliasBasesDisagree(_module, type.Name, accessibleOnly: true)));

    private bool FieldAliasBasesDisagree(ModuleDecl scope, string name, bool accessibleOnly) =>
        VariantDomains.ResolveTypeOwnership(scope, name, _moduleLookup).IsContested
        && scope.Imports.Where(i => i.TypeList.Count == 0 || i.TypeList.Contains(name))
            .Where(i => _moduleLookup.ContainsKey(i.ModulePath))
            .SelectMany(i => _moduleLookup[i.ModulePath].Declarations.OfType<TypeAliasDecl>())
            .Where(a => a.Name == name && (!accessibleOnly || VisibilityRules.IsImportable(a)))
            .Select(a => a.BaseType.Name).Distinct(StringComparer.Ordinal).Skip(1).Any();

    public (ExampleType Type, int Length)? ExampleRoot(IReadOnlyList<string> parts) =>
        ExampleRootReadings(parts) is [var only] ? (only.Type, only.Length) : null;

    public BoundType? ExamplePathType(IReadOnlyList<string> parts, bool unselected = false)
    {
        if (ExampleRootReadings(parts, unselected) is not [var root] || ExampleRootType(root) is not { } current)
            return null;
        for (var i = root.Length; i < parts.Count && current is not null; i++)
            current = MemberTypeOf(current, parts[i]);
        return current;
    }

    public IReadOnlyList<ExampleRootReading> ExampleRootReadings(IReadOnlyList<string> parts, bool unselected = false)
    {
        var readings = new List<ExampleRootReading>();
        if (parts.Count >= 2 && ExampleTypeOf(parts[0], parts[1]) is { } bare)
            readings.Add(new(bare, 2, null, null));
        for (var length = 1; length + 2 <= parts.Count; length++)
        {
            var prefix = string.Join(".", parts.Take(length));
            _importBindings ??= ImportBindings.For(_module, _moduleLookup);
            if (_importBindings.Bind(prefix, parts[length]) is { } declaring
                && (ExampleTypeOf(parts[length], parts[length + 1])
                    ?? (unselected ? DeclaredExampleType(declaring, parts[length], parts[length + 1]) : null)) is { } qualified)
            {
                readings.Add(new(qualified, length + 2, prefix, declaring));
            }
        }
        return readings;
    }

    public BoundType? ExampleRootType(ExampleRootReading reading) =>
        reading.DeclaringModule is { } declaring && _moduleLookup.TryGetValue(declaring, out var scope)
            ? BindType(reading.Type, scope)
            : BindType(reading.Type);

    public bool HasTwoExampleRoots(IReadOnlyList<string> parts) =>
        ExampleRootReadings(parts).Count >= 2;

    public bool AliasAloneSupplies(string spelling, string declaringModule) =>
        _module.Imports.Any(import => import.Alias == spelling && import.ModulePath == declaringModule)
        && !_module.Imports.Any(import => import.ModulePath == declaringModule
            && (import.ModulePath == spelling
                || import.ModulePath.EndsWith("." + spelling, StringComparison.Ordinal)));

    public BoundType? ReachedExampleType(string typeName, string exampleName)
    {
        var declaring = _moduleLookup.Keys
            .Where(name => DeclaredExampleType(name, typeName, exampleName) is not null)
            .ToList();
        return declaring is [var only] && _moduleLookup.TryGetValue(only, out var scope)
            ? BindType(DeclaredExampleType(only, typeName, exampleName)!.Value, scope)
            : null;
    }

    private ExampleType? DeclaredExampleType(string moduleName, string typeName, string exampleName)
    {
        if (!_moduleLookup.TryGetValue(moduleName, out var declaring)) return null;
        foreach (var declaration in declaring.Declarations)
        {
            var examples = declaration switch
            {
                ShapeDecl shape when shape.Name == typeName => shape.Examples,
                EntityDecl entity when entity.Name == typeName => entity.Examples,
                _ => null,
            };
            if (examples?.FirstOrDefault(e => e.Name == exampleName) is { } example)
                return example.Type is { } explicitType
                    ? ExampleType.Of(explicitType)
                    : ExampleType.Simple(typeName, declaration.Location);
        }
        return null;
    }

    private ExampleType? ExampleTypeOf(string typeName, string exampleName) =>
        _exampleTypes.TryGetValue($"{typeName}.{exampleName}", out var type)
            && !_ambiguousAggregates.Contains(typeName)
                ? type : null;

    public IReadOnlyList<CheckClause> MemberAliasChecks(string typeName, string memberName) =>
        MemberDeclaredTypeRef(typeName, memberName) is { } declared
            ? AliasChecksOf(declared)
            : Array.Empty<CheckClause>();

    internal CheckedType? MemberRecordOf(string typeName, string memberName) =>
        MemberDeclaredTypeRef(typeName, memberName) is { } declared ? RecordOf(declared) : null;

    internal CheckedType? RecordOf(BoundType type) =>
        ResolvedDeclarationOf(type) is { } declared ? CheckedType.OfRecord(declared.Declaration) : null;

    internal CheckedType? RecordOf(TypeRef type)
    {
        try
        {
            return BindType(type) is { } bound ? RecordOf(bound) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public string? MemberReadRefusal(string typeName, string memberName)
    {
        if (MemberDeclaredTypeRef(typeName, memberName) is not { } written
            || BindType(written) is not { } bound
            || ResolveBaseType(bound)?.Base is not { } baseType)
            return null;
        if (ShadowedDeclarationRefusal(baseType, $"`{typeName}.{memberName}`") is { } shadowed)
            return shadowed;
        var boundName = baseType.Identity switch
        {
            BoundTypeIdentity.Declared d => d.Name,
            BoundTypeIdentity.BuiltIn b => b.Name,
            _ => null,
        };
        if (boundName is not null
            && MemberBaseTypeName(typeName, memberName) is { } walked
            && !string.Equals(walked, written.Name, StringComparison.Ordinal)
            && !string.Equals(walked, boundName, StringComparison.Ordinal)
            && !NameReadsAs(walked, baseType))
            return $"`{typeName}.{memberName}` is a `{boundName}` where it is declared, "
                + $"and its type's name reads `{walked}` here";
        return null;
    }

    private bool NameReadsAs(string name, BoundType type) =>
        type.Identity is BoundTypeIdentity.Declared declared
        && string.Equals(name, DeclaredNameHere(declared), StringComparison.Ordinal);

    public string? InputReadRefusal(BoundType type) =>
        ResolveBaseType(type)?.Base is { } baseType
            ? ShadowedDeclarationRefusal(baseType, $"`{type.Name.Head}`")
            : null;

    private string? ShadowedDeclarationRefusal(BoundType baseType, string subject) =>
        baseType.Identity is BoundTypeIdentity.Declared declared
        && VariantDomains.TypeDeclaringModule(_module, declared.Name, _moduleLookup) is { } here
        && !string.Equals(here.Name, declared.ModuleName, StringComparison.Ordinal)
        && !FieldsReadAlike(DeclarationOf(baseType)?.Declaration, NamedRecord(here, declared.Name))
            ? $"{subject} is `{declared.ModuleName}`'s `{declared.Name}`, "
              + $"and `{declared.Name}` here names `{here.Name}`'s"
            : null;

    private static AstNode? NamedRecord(ModuleDecl module, string name) =>
        module.Declarations.FirstOrDefault(d =>
            d is ShapeDecl shape && string.Equals(shape.Name, name, StringComparison.Ordinal)
            || d is EntityDecl entity && string.Equals(entity.Name, name, StringComparison.Ordinal));

    private bool FieldsReadAlike(AstNode? bound, AstNode? named)
    {
        static (IReadOnlyList<FieldDecl>? Fields, int Arity) Shape(AstNode? d) => d switch
        {
            ShapeDecl shape => (shape.Fields, shape.TypeParams.Count),
            EntityDecl entity => (entity.Fields, entity.TypeParams.Count),
            _ => (null, 0),
        };
        if (bound is null || named is null || bound.GetType() != named.GetType()) return false;
        if (bound is EntityDecl boundEntity && named is EntityDecl namedEntity
            && !EntityIdentityAnalyzer.IdentityFieldsOf(boundEntity)
                .SequenceEqual(EntityIdentityAnalyzer.IdentityFieldsOf(namedEntity), StringComparer.Ordinal))
            return false;
        var (boundFields, boundArity) = Shape(bound);
        var (namedFields, namedArity) = Shape(named);
        if (boundFields is null || namedFields is null || boundArity != 0 || namedArity != 0
            || boundFields.Count != namedFields.Count)
            return false;
        for (var i = 0; i < boundFields.Count; i++)
        {
            if (!string.Equals(boundFields[i].Name, namedFields[i].Name, StringComparison.Ordinal)
                || BindType(boundFields[i].Type) is not { } a
                || BindType(namedFields[i].Type) is not { } b
                || ResolveBaseType(a)?.Base is not { TypeArguments.Count: 0 } aBase
                || ResolveBaseType(b)?.Base is not { TypeArguments.Count: 0 } bBase
                || !Equals(aBase.Identity, bBase.Identity)
                || !AliasDeclarationsOf(a).Select(hop => hop.Declaration)
                    .SequenceEqual(AliasDeclarationsOf(b).Select(hop => hop.Declaration), DeclarationReference.Instance))
                return false;
        }
        return true;
    }

    private sealed class DeclarationReference : IEqualityComparer<AstNode>
    {
        public static readonly DeclarationReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    public string? VariantPayloadTypeName(string variantName, int index) =>
        _variantPositionalFieldTypes.TryGetValue(variantName, out var types)
            && index >= 0 && index < types.Count
            ? types[index]
            : null;

    public string? VariantNamedFieldTypeName(string variantName, string fieldName) =>
        _variantNamedFieldTypes.TryGetValue(variantName, out var byField)
            && byField.TryGetValue(fieldName, out var type)
            ? type
            : null;

    public string? VariantPayloadTypeName(string unionName, string variantName, int index) =>
        VariantPayloadTypeRef(unionName, variantName, index)?.Name;

    public TypeRef? VariantPayloadTypeRef(string unionName, string variantName, int index)
    {
        if (DeclaredOwnerPayload(unionName, variantName) is { } fields)
            return index >= 0 && index < fields.Count ? fields[index].Type : null;
        return _ownerPositionalFieldTypes.TryGetValue((LastSegment(unionName), variantName), out var types)
               && index >= 0 && index < types.Count
            ? types[index]
            : null;
    }

    public string? VariantNamedFieldTypeName(string unionName, string variantName, string fieldName) =>
        VariantNamedFieldTypeRef(unionName, variantName, fieldName)?.Name;

    public TypeRef? VariantNamedFieldTypeRef(string unionName, string variantName, string fieldName) =>
        DeclaredOwnerPayload(unionName, variantName) is { } payload
            ? payload.FirstOrDefault(field => string.Equals(field.Name, fieldName, StringComparison.Ordinal))?.Type
            : _ownerNamedFieldTypes.TryGetValue((LastSegment(unionName), variantName), out var byField)
              && byField.TryGetValue(fieldName, out var type)
                ? type
                : null;

    private static string LastSegment(string spelling) => spelling[(spelling.LastIndexOf('.') + 1)..];

    private IReadOnlyList<FieldDecl>? DeclaredOwnerPayload(string ownerSpelling, string variantName)
    {
        var owner = ownerSpelling.IndexOf('.') >= 0
            ? ConstructType(ownerSpelling)
            : BindTypeNamed(ownerSpelling) is { } bound && ResolveBaseType(bound) is { AliasHops: > 0 }
                ? bound
                : null;
        return owner is null ? null : VariantDomainOf(owner, VariantInjectionScope())?.PayloadOf(variantName);
    }

    internal IReadOnlyList<EffectiveVariant>? EffectiveVariantsOf(string unionName) =>
        _ownerEffectiveVariants.TryGetValue(unionName, out var variants) ? variants : null;

    internal bool IsVisibleEnum(string name) =>
        VisibleUnions(_module, _moduleLookup)
            .OfType<EnumDecl>()
            .Any(e => string.Equals(e.Name, name, StringComparison.Ordinal));

    internal string? DeclaringModuleOfTypeName(string name) =>
        VariantDomains.TypeDeclaringModule(_module, name, _moduleLookup)?.Name;

    internal bool AliasChainReadsAsDeclared(string aliasName)
    {
        var chain = VariantDomains.AliasBaseChain(aliasName, _module, _moduleLookup);
        if (chain.Count == 0) return false;
        var hop = aliasName;
        foreach (var (next, scope) in chain)
        {
            var declared = scope.Declarations.OfType<TypeAliasDecl>()
                .FirstOrDefault(alias => string.Equals(alias.Name, hop, StringComparison.Ordinal));
            var here = VariantDomains.ResolveTypeOwnership(_module, hop, _moduleLookup);
            var read = here.IsContested
                ? AliasesByName.TryGetValue(hop, out var local) ? local
                    : _allAliasesByName.TryGetValue(hop, out var imported) ? imported : null
                : LookupAlias(hop);
            if (declared is null
                || ((here.IsAccessible || here.IsContested) && !Equals(declared, read))) return false;
            hop = next.Name;
        }
        return LookupAlias(hop) is null
            && VariantDomains.SameTypeOwner(chain[^1].Scope, _module, hop, _moduleLookup);
    }

    private static IEnumerable<string> RenderVariants(IEnumerable<EffectiveVariant> variants) =>
        variants.Select(v => v.Name + "(" + string.Join(",", v.PayloadFields) + ")"
                             + (v.Holds is null ? "" : ":" + v.Holds.Format()));

    public bool VisibleUnionDeclaresVariant(string unionName, string variantName) =>
        _ownerPositionalFieldTypes.ContainsKey((unionName, variantName));

    public string BaseTypeName(TypeRef type, int maxDepth = 32) => BaseTypeName(type.Name, ScopeOf(type), maxDepth);

    private string BaseTypeName(string head, ModuleDecl scope, int maxDepth = 32)
    {
        var current = head;
        for (var i = 0; i < maxDepth; i++)
        {
            var declaring = VariantDomains.TypeDeclaringModule(scope, current, _moduleLookup);
            var alias = declaring?.Declarations.OfType<TypeAliasDecl>()
                .FirstOrDefault(candidate => string.Equals(candidate.Name, current, StringComparison.Ordinal));
            if (alias is null) return current;
            current = alias.BaseType.Name;
            scope = declaring!;
        }
        return current;
    }

    public string BaseTypeName(string typeName, int maxDepth = 32) =>
        BaseTypeName(typeName, _module, maxDepth);

    /// <summary>The spelling of the head <paramref name="type"/> rests on once every alias layer is left, read by
    /// spelling as <see cref="BaseTypeName(TypeRef, int)"/> reads it.</summary>
    /// <remarks>Known bug, kept on purpose so behavior does not change (#1651): this re-resolves the head's spelling by
    /// name, in the module the type was written in or, for a type the compiler made, in this module, instead of
    /// following the type's own alias chain. A made type whose spelling names another type here, such as an imported
    /// alias's base shadowed by a local alias, reads that other type. To be fixed separately.</remarks>
    public string BaseTypeName(BoundType type) =>
        BaseTypeName(type.Name.Head, BoundTypeWrittenScopes.Of(type) ?? _module);

    public string BaseTypeName(Binding.ScopeType type) => type switch
    {
        Binding.ScopeType.Written { Type: var written } => BaseTypeName(written),
        Binding.ScopeType.Bound { Type: var bound } => BaseTypeName(bound),
        _ => throw new InvalidOperationException(),
    };

    private ModuleDecl ScopeOf(TypeRef type) =>
        _typeScopes.TryGetValue(type, out var scope) ? scope : _module;

    private (BoundTypeIdentity Identity, VariantDomains.TypeOwnership Ownership)? ResolveTypeHead(
        string head, ModuleDecl scope, ModuleDecl? qualifiedFrom)
    {
        var ownership = VariantDomains.ResolveTypeOwnership(scope, head, _moduleLookup, qualifiedFrom);
        var declaring = ownership.Declaring;
        var declaration = declaring?.Declarations.FirstOrDefault(candidate =>
            string.Equals(DeclaredTypeName(candidate), head, StringComparison.Ordinal));
        if (declaring is not null && declaration is not null)
            return (new BoundTypeIdentity.Declared(declaring.Name, head), ownership);
        if (SymbolTable.IsBuiltInTypeName(head, includeErrorTypes: true))
            return (new BoundTypeIdentity.BuiltIn(head), ownership);
        return null;
    }

    private IReadOnlyList<BoundType>? BindTypeArguments(IReadOnlyList<TypeRef> typeArgs)
    {
        if (typeArgs.Count == 0) return Array.Empty<BoundType>();
        var arguments = new List<BoundType>(typeArgs.Count);
        foreach (var argument in typeArgs)
        {
            var bound = BindType(argument, ScopeOf(argument));
            if (bound is null) return null;
            arguments.Add(bound);
        }
        return arguments;
    }

    private BoundType? BindType(TypeRef type, ModuleDecl scope, ModuleDecl? qualifiedFrom = null)
    {
        if (_boundTypes.TryGetValue(type, out var existing)) return existing;
        if (_typeParameters.TryGetValue(type, out var typeParameter))
            return Remember(type, BoundType.Of(type, typeParameter, Array.Empty<BoundType>()));

        if (ResolveTypeHead(type.Name, scope, qualifiedFrom) is not { } head)
            return null;
        var arguments = BindTypeArguments(type.TypeArgs);
        if (arguments is null) return null;
        return Remember(type, BoundTypeOrigins.Record(BoundType.Of(type, head.Identity, arguments), head.Ownership));
    }

    private BoundType? BindType(
        string name, IReadOnlyList<TypeRef> typeArgs, SourceLocation location, ModuleDecl scope, ModuleDecl? qualifiedFrom = null)
    {
        if (ResolveTypeHead(name, scope, qualifiedFrom) is not { } head)
            return null;
        var arguments = BindTypeArguments(typeArgs);
        if (arguments is null) return null;
        var spelled = new TypeName(name, typeArgs.Count == 0 ? [] : [.. typeArgs.Select(TypeName.Of)]);
        return BoundTypeOrigins.Record(BoundType.Named(spelled, head.Identity, arguments, location), head.Ownership);
    }

    private BoundType? BindType(TypeName name, SourceLocation location, ModuleDecl scope, ModuleDecl? qualifiedFrom = null)
    {
        if (ResolveTypeHead(name.Head, scope, qualifiedFrom) is not { } head)
            return null;
        IReadOnlyList<BoundType> arguments;
        if (name.Arguments.Count == 0)
        {
            arguments = Array.Empty<BoundType>();
        }
        else
        {
            var list = new List<BoundType>(name.Arguments.Count);
            foreach (var argument in name.Arguments)
            {
                var bound = BindType(argument, location, _module);
                if (bound is null) return null;
                list.Add(bound);
            }
            arguments = list;
        }
        return BoundTypeOrigins.Record(BoundType.Named(name, head.Identity, arguments, location), head.Ownership);
    }

    /// <summary>Keeps <paramref name="bound"/> as the type the written node <paramref name="written"/> binds to,
    /// so binding the node again gives the same type. The written scope is recorded before the type is
    /// published, so a reader on another thread that finds the type also finds its scope.</summary>
    private BoundType Remember(TypeRef written, BoundType bound)
    {
        if (_typeScopes.TryGetValue(written, out var scope))
            BoundTypeWrittenScopes.Record(bound, scope);
        _boundTypes[written] = bound;
        return bound;
    }

    private BoundType SubstituteTypeParameters(
        BoundType type,
        string moduleName,
        string declarationName,
        IReadOnlyDictionary<string, BoundType> substitutions)
    {
        if (type.Identity is BoundTypeIdentity.TypeParameter parameter
            && string.Equals(parameter.ModuleName, moduleName, StringComparison.Ordinal)
            && string.Equals(parameter.DeclarationName, declarationName, StringComparison.Ordinal)
            && substitutions.TryGetValue(parameter.Name, out var replacement))
        {
            return Relocate(replacement, type.Location);
        }
        if (type.TypeArguments.Count == 0) return type;
        var arguments = type.TypeArguments
            .Select(argument => SubstituteTypeParameters(
                argument, moduleName, declarationName, substitutions))
            .ToList();
        return BoundTypeOrigins.Derived(
            BoundType.Made(type.Name.Head, type.Identity, arguments, type.Location), type);
    }

    private static bool SameIdentity(BoundType left, BoundType right)
    {
        if (!Equals(left.Identity, right.Identity)
            || left.TypeArguments.Count != right.TypeArguments.Count)
        {
            return false;
        }
        for (var i = 0; i < left.TypeArguments.Count; i++)
            if (!SameIdentity(left.TypeArguments[i], right.TypeArguments[i]))
                return false;
        return true;
    }

    private static Dictionary<TypeRef, ModuleDecl> BuildTypeScopes(
        IReadOnlyList<ModuleDecl> modules,
        TransitionFold fold,
        out Dictionary<TypeRef, BoundTypeIdentity.TypeParameter> typeParameters)
    {
        var scopes = new Dictionary<TypeRef, ModuleDecl>(TypeRefReferenceComparer.Instance);
        var parameterIdentities =
            new Dictionary<TypeRef, BoundTypeIdentity.TypeParameter>(TypeRefReferenceComparer.Instance);
        void Add(
            TypeRef type,
            ModuleDecl scope,
            string declarationName,
            IReadOnlyCollection<string>? parameters = null)
        {
            scopes[type] = scope;
            if (parameters?.Contains(type.Name) == true)
            {
                parameterIdentities[type] = new BoundTypeIdentity.TypeParameter(
                    scope.Name, declarationName, type.Name);
            }
            foreach (var argument in type.TypeArgs)
                Add(argument, scope, declarationName, parameters);
        }
        void AddFields(
            IEnumerable<FieldDecl> fields,
            ModuleDecl scope,
            string declarationName,
            IReadOnlyCollection<string>? parameters = null)
        {
            foreach (var field in fields)
                Add(field.Type, scope, declarationName, parameters);
        }
        void AddEntryParameters(
            AstNode host,
            TransitionsBlock? transitions,
            ModuleDecl scope,
            string declarationName,
            IReadOnlyCollection<string> parameters)
        {
            if (transitions is null)
                return;
            if (fold.Of(host) is { Refused: false } decoration)
            {
                foreach (var lent in decoration.Transitions)
                    foreach (var parameter in lent.Parameters)
                        Add(parameter.Type, scope, declarationName, parameters.Count > 0 ? parameters : null);
            }
            if (parameters.Count == 0)
                return;
            foreach (var entry in transitions.Entries)
                foreach (var parameter in entry.Params)
                    Add(parameter.Type, scope, declarationName, parameters);
        }
        void AddExampleTypes(IEnumerable<ExampleBlock> examples, ModuleDecl scope, string declarationName)
        {
            foreach (var example in examples)
                if (example.Type is { } type)
                    Add(type, scope, declarationName);
        }
        foreach (var scope in modules)
            foreach (var declaration in scope.Declarations)
                switch (declaration)
                {
                    case TypeAliasDecl alias:
                        Add(alias.BaseType, scope, alias.Name);
                        break;
                    case FunctionDecl function:
                        Add(function.ReturnType, scope, function.Name);
                        foreach (var parameter in function.Params)
                            Add(parameter.Type, scope, function.Name);
                        break;
                    case ShapeDecl shape:
                        AddFields(shape.Fields, scope, shape.Name, shape.TypeParams);
                        AddEntryParameters(shape, shape.Transitions, scope, shape.Name, shape.TypeParams);
                        AddExampleTypes(shape.Examples, scope, shape.Name);
                        foreach (var trait in shape.TraitImpls)
                            Add(trait, scope, shape.Name, shape.TypeParams);
                        break;
                    case EntityDecl entity:
                        AddFields(entity.Fields, scope, entity.Name, entity.TypeParams);
                        AddEntryParameters(entity, entity.Transitions, scope, entity.Name, entity.TypeParams);
                        AddExampleTypes(entity.Examples, scope, entity.Name);
                        foreach (var trait in entity.TraitImpls)
                            Add(trait, scope, entity.Name, entity.TypeParams);
                        break;
                    case UnionDecl union:
                        AddEntryParameters(union, union.Transitions, scope, union.Name, union.TypeParams);
                        foreach (var typeCase in union.TypeCases)
                            Add(typeCase, scope, union.Name, union.TypeParams);
                        break;
                    case TraitDecl trait:
                        AddFields(trait.Fields, scope, trait.Name);
                        break;
                }
        var byName = modules.ToDictionary(module => module.Name, StringComparer.Ordinal);
        foreach (var domain in VariantDomains.BuildIndex(modules, owner: null).Domains)
            if (domain.DeclaringModule is { } owner && byName.TryGetValue(owner, out var scope))
            {
                foreach (var variant in domain.EffectiveVariants)
                    AddFields(variant.Fields, scope, domain.Name, domain.TypeParameters);
            }
        typeParameters = parameterIdentities;
        return scopes;
    }

    private sealed class TypeRefReferenceComparer : IEqualityComparer<TypeRef>
    {
        public static readonly TypeRefReferenceComparer Instance = new();
        public bool Equals(TypeRef? x, TypeRef? y) => ReferenceEquals(x, y);
        public int GetHashCode(TypeRef obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static string? DeclaredTypeName(AstNode declaration) => declaration switch
    {
        TypeAliasDecl alias => alias.Name,
        ShapeDecl shape => shape.Name,
        EntityDecl entity => entity.Name,
        UnionDecl union => union.Name,
        EnumDecl en => en.Name,
        ErrorDecl error => error.Name,
        TraitDecl trait => trait.Name,
        _ => null,
    };

    public bool IsAliasName(string typeName) =>
        BindTypeName(typeName) is { } bound
            ? DeclarationOf(bound)?.Declaration is TypeAliasDecl
            : !_ambiguousFieldAliases.Contains(typeName) && LookupAlias(typeName) is not null;

    public bool AliasChainContains(string typeName, string candidate, int maxDepth = 32)
    {
        if (BindTypeName(typeName) is { } bound && BindTypeName(candidate) is { } target)
            return AliasChainContains(bound, target, maxDepth);
        var current = typeName;
        for (int i = 0; i < maxDepth; i++)
        {
            if (_ambiguousFieldAliases.Contains(current)) return false;
            var alias = LookupAlias(current);
            if (alias is null) return false;
            current = alias.BaseType.Name;
            if (string.Equals(current, candidate, StringComparison.Ordinal))
                return !_ambiguousFieldAliases.Contains(current);
        }
        return false;
    }

    internal bool AliasChainContains(BoundType type, BoundType candidate, int maxDepth = 32)
    {
        var current = type;
        for (int i = 0; i < maxDepth; i++)
        {
            if (DeclarationOf(current)?.Declaration is not TypeAliasDecl alias)
                return false;
            BoundType? next;
            try
            {
                next = BindType(alias.BaseType);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return false;
            }
            if (next is null)
                return false;
            if (SameType(next, candidate))
                return true;
            current = next;
        }
        return false;
    }

    private readonly ConcurrentDictionary<string, BoundType?> _typesByName = new(StringComparer.Ordinal);

    internal BoundType? BindTypeName(string name)
    {
        if (_typesByName.TryGetValue(name, out var known))
            return known;
        BoundType? bound = null;
        try
        {
            bound = BindTypeNamed(name);
            var dot = name.LastIndexOf('.');
            if (bound is null && dot > 0 && _moduleLookup.ContainsKey(name.Substring(0, dot)))
                bound = BindTypeNamedIn(name.Substring(dot + 1), name.Substring(0, dot));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            bound = null;
        }
        _typesByName[name] = bound;
        return bound;
    }

    private TypeAliasDecl? LookupAlias(string name) =>
        VariantDomains.TypeDeclaringModule(_module, name, _moduleLookup)?.Declarations
            .OfType<TypeAliasDecl>().FirstOrDefault(alias => alias.Name == name);

    public IReadOnlyList<CheckClause> CollectInheritedChecks(string typeName, int maxDepth = 32)
    {
        TypeAliasDecl? alias;
        if (BindTypeName(typeName) is { } bound)
            alias = DeclarationOf(bound)?.Declaration as TypeAliasDecl;
        else
            alias = _ambiguousFieldAliases.Contains(typeName) ? null : LookupAlias(typeName);
        if (alias is null)
            return Array.Empty<CheckClause>();
        var result = new List<CheckClause>(alias.Checks);
        if (maxDepth > 1)
            result.AddRange(AliasChecksOf(alias.BaseType));
        return result;
    }
}

internal readonly record struct ReceiverCall(Binding.Symbol.Declaration Function);

internal readonly record struct EnumHolder(VariantDomain Enum, int Holder, bool MemberNamedVariants);

internal readonly record struct CaseMemberRead(int? Lacks, int? Untyped);
