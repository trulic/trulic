using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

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

internal readonly record struct CalleeCapabilities(string Name, IReadOnlyList<string> Capabilities);

internal readonly record struct BoundAliasCall(
    BoundType AliasType,
    BoundType ParameterType,
    BoundType ResultType);

internal sealed record CallParameter(
    string Name,
    WrittenType Type,
    SourceLocation Location,
    ParameterSyntax? Syntax = null)
{
    public static CallParameter Of(ParameterSyntax parameter) =>
        new(
            parameter.Name ?? "",
            parameter.Type is { } type ? WrittenType.Of(type) : WrittenType.Simple("", parameter.Location),
            parameter.Location,
            parameter);
}

internal sealed record EffectiveVariant(string Name, IReadOnlyList<string> PayloadFields, WrittenType? Holds = null)
{
    public bool IsPayloadFree => PayloadFields.Count == 0 && Holds is null;
}

internal readonly record struct ExampleType(TypeReferenceSyntax? Written, TypeName Name, SourceLocation Location)
{
    public static ExampleType Of(TypeReferenceSyntax written) => new(written, TypeName.Of(written), written.Location);

    public static ExampleType Simple(string name, SourceLocation location) => new(null, TypeName.Simple(name), location);
}

internal readonly record struct ExampleRootReading(
    ExampleType Type, int Length, string? Qualifier, string? DeclaringModule);

internal sealed class ModuleAnalysis
{
    private static readonly SourceLocation NoLocation = new(0, 0);
    private static readonly Dictionary<string, string> EmptyScope = new();
    private static readonly Dictionary<string, WrittenType> EmptyTypes = new();

    private static IReadOnlyList<DeclarationSyntax> DeclarationsOf(ParsedModule module) =>
        VariantDomains.TryModuleSyntax(module)?.Declarations ?? [];

    private static IReadOnlyList<ImportSyntax> ImportsOf(ParsedModule module) =>
        VariantDomains.TryModuleSyntax(module)?.Imports ?? [];

    private readonly ParsedModule _module;

    internal ParsedModule Module => _module;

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
    internal RejectionHandling? HandlingOf(MatchExpressionSyntax match) => IsTyping ? null : Facts.HandlingOf(match);

    internal RejectionHandling? HandlingOf(SyntaxNode match) => IsTyping ? null : Facts.HandlingOf(match);

    internal BoundFacts TypedWithout(LetStatementSyntax let)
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

    internal IReadOnlyList<ParsedModule> BuiltOver { get; private init; } = [];

    private HashSet<string>? _redactingTags;

    /// <summary>The tags that redact in the modules of this analysis (<see cref="CodeGen.CSharpEmitter.CollectRedactingTags"/>).</summary>
    internal HashSet<string> RedactingTags => _redactingTags ??= CodeGen.CSharpEmitter.CollectRedactingTags([.. BuiltOver, _module]);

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
    internal (SyntaxNode Head, SyntaxView Name)? HeadReadWhole { get; private set; }

    /// <summary>Sets <see cref="HeadReadWhole"/> before anything reads the typed table.</summary>
    internal ModuleAnalysis ReadingHeadWhole(SyntaxNode head, SyntaxView name)
    {
        if (_typed is not null)
            throw new InvalidOperationException("The reading of a fact's head is set before the typing runs.");
        HeadReadWhole = (head, name);
        return this;
    }

    internal bool WithCallReturnTypes { get; private init; }

    /// <summary>When set by <see cref="WithSingleFunction"/>, typing only needs to type this one function declaration.</summary>
    internal FunctionDeclarationSyntax? SingleFunction { get; private init; }

    internal bool IsTyping => System.Threading.Volatile.Read(ref _typingThread) == Environment.CurrentManagedThreadId;

    private ConcurrentDictionary<ExprRootCacheKey, BoundSite[]>? _exprRootSites;
    private ConcurrentDictionary<CodeRootCacheKey, BoundSite[]>? _codeRootSites;
    private ConcurrentDictionary<SyntaxNode, HashSet<SyntaxNode>>? _evaluatedNodeSets;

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

    internal HashSet<SyntaxNode> GetOrAddEvaluatedNodes(SyntaxNode root, Func<SyntaxNode, HashSet<SyntaxNode>> factory)
    {
        var cache = _evaluatedNodeSets ?? Interlocked.CompareExchange(
            ref _evaluatedNodeSets,
            new ConcurrentDictionary<SyntaxNode, HashSet<SyntaxNode>>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance),
            null) ?? _evaluatedNodeSets!;
        return cache.GetOrAdd(root, factory);
    }

    private readonly struct ExprRootCacheKey(ExpressionRoot root) : IEquatable<ExprRootCacheKey>
    {
        private readonly SyntaxNode _node = root.Node.Node;
        private readonly IReadOnlyDictionary<string, string> _scope = root.Scope;
        private readonly IReadOnlyDictionary<string, WrittenType>? _types = root.Types;
        private readonly WrittenType? _predicateSubject = root.PredicateSubject;

        public bool Equals(ExprRootCacheKey other) =>
            ReferenceEquals(_node, other._node)
            && ReferenceEquals(_scope, other._scope)
            && ReferenceEquals(_types, other._types)
            && Equals(_predicateSubject, other._predicateSubject);

        public override bool Equals(object? obj) => obj is ExprRootCacheKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var h = RuntimeHelpers.GetHashCode(_node);
                h = (h * 397) ^ RuntimeHelpers.GetHashCode(_scope);
                if (_types is not null) h = (h * 397) ^ RuntimeHelpers.GetHashCode(_types);
                if (_predicateSubject is not null) h = (h * 397) ^ _predicateSubject.GetHashCode();
                return h;
            }
        }
    }

    private readonly struct CodeRootCacheKey(CodeRoot root) : IEquatable<CodeRootCacheKey>
    {
        private readonly SyntaxNode _node = root.Node.Node;
        private readonly IReadOnlyDictionary<string, string> _scope = root.Scope;
        private readonly IReadOnlyDictionary<string, WrittenType>? _types = root.Types;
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

    internal IEnumerable<ParsedModule> VisibleModules => _moduleLookup.Values;

    private readonly ConditionalWeakTable<SyntaxNode, ClauseFreeRejectReading> _clauseFreeRejects = new();

    internal ClauseFreeRejectReading ClauseFreeReject(SyntaxNode head) =>
        _clauseFreeRejects.GetValue(head, h => RejectionHeads.ReadClauseFreeReject(h, this));

    internal ClauseFreeRejectReading ClauseFreeReject(SyntaxView head) => ClauseFreeReject(head.Node);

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

    internal IReadOnlyDictionary<string, ParsedModule> ModuleLookup => _moduleLookup;

    internal ParsedModule? ModuleNamed(string name) =>
        _moduleLookup.TryGetValue(name, out var module) ? module : null;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, VariantDomainIndex> _domainsByModule =
        new(StringComparer.Ordinal);

    internal ModuleAnalysis WithSingleFunction(
        ParsedModule module,
        IReadOnlyList<ParsedModule> allModules,
        FunctionDeclarationSyntax? replacedFunction = null,
        bool paramsPermuted = false,
        BoundFacts? prebuiltTyped = null)
    {
        if (paramsPermuted && replacedFunction is { Capabilities.Count: > 0 })
            return Build(module, allModules, WithCallReturnTypes, TransitionFold, computeFold: false);

        var functions = new Dictionary<string, FunctionDeclarationSyntax>(FunctionsByName.Count, StringComparer.Ordinal);
        if (replacedFunction is { Name: { } onlyFnName })
        {
            foreach (var kv in FunctionsByName)
                functions[kv.Key] = kv.Value;
            functions[onlyFnName] = replacedFunction;
        }
        else
        {
            foreach (var decl in DeclarationsOf(module))
            {
                if (decl is FunctionDeclarationSyntax { Name: { } fnName } fn && !functions.ContainsKey(fnName))
                    functions[fnName] = fn;
            }
        }

        var byName = new Dictionary<string, ParsedModule>(_moduleLookup.Count, StringComparer.Ordinal);
        foreach (var kv in _moduleLookup)
            byName[kv.Key] = kv.Value;
        byName[module.Name] = module;

        var callParameterSlots = _callParameterSlots;
        var declaredCallParameters = _declaredCallParameters;
        if (paramsPermuted && replacedFunction is { Name: { } replacedName })
        {
            var newSlots = new Dictionary<string, IReadOnlyList<CallParameter?>>(_callParameterSlots.Count, StringComparer.Ordinal);
            foreach (var kv in _callParameterSlots) newSlots[kv.Key] = kv.Value;
            var newDeclared = new Dictionary<string, IReadOnlyList<CallParameter?>>(_declaredCallParameters.Count, StringComparer.Ordinal);
            foreach (var kv in _declaredCallParameters) newDeclared[kv.Key] = kv.Value;

            var paramArray = new CallParameter?[replacedFunction.Params.Count];
            for (var i = 0; i < paramArray.Length; i++) paramArray[i] = CallParameter.Of(replacedFunction.Params[i]);
            if (newSlots.ContainsKey(replacedName)) newSlots[replacedName] = paramArray;
            if (newDeclared.ContainsKey(replacedName)) newDeclared[replacedName] = paramArray;
            var qual = module.Name + "." + replacedName;
            if (newSlots.ContainsKey(qual)) newSlots[qual] = paramArray;
            if (newDeclared.ContainsKey(qual)) newDeclared[qual] = paramArray;
            callParameterSlots = newSlots;
            declaredCallParameters = newDeclared;
        }

        var sharedRejectionDomains = RejectionDomains;
        var sharedBareFunctions = BareFunctionNames;
        var sharedImportBindings = ImportBindings;
        var sharedInjectionScope = VariantInjectionScope();
        var typeScopes = _typeScopes;
        var typeParameters = _typeParameters;
        if (!ReferenceEquals(module.SyntaxTree, _module.SyntaxTree))
        {
            var localScopes = new Dictionary<SyntaxNode, ParsedModule>(
                replacedFunction is not null ? 8 : 32, RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
            var localParameters = new Dictionary<SyntaxNode, BoundTypeIdentity.TypeParameter>(
                0, RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
            if (replacedFunction is { Name: { } singleFnName } && _typeParameters.Count == 0)
            {
                if (replacedFunction.ReturnType is { } returnType)
                    AddTypeRefScope(returnType, module, singleFnName, null, localScopes, localParameters);
                foreach (var parameter in replacedFunction.Params)
                    if (parameter.Type is { } paramType)
                        AddTypeRefScope(paramType, module, singleFnName, null, localScopes, localParameters);
            }
            else
            {
                AddModuleTypeScopes(module, TransitionFold, localScopes, localParameters);
            }
            if (localScopes.Count > 0)
                typeScopes = new OverlayDictionary<SyntaxNode, ParsedModule>(_typeScopes, localScopes);
            if (localParameters.Count > 0)
                typeParameters = new OverlayDictionary<SyntaxNode, BoundTypeIdentity.TypeParameter>(_typeParameters, localParameters);
        }

        return new ModuleAnalysis(
            module, byName, typeScopes, typeParameters,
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
            BuiltOver = allModules is ParsedModule[] arr ? arr : allModules.ToArray(),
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
            SingleFunction = replacedFunction,
            _declaringModules = _declaringModules,
            _builtInNamesOwnedInCSharp = _builtInNamesOwnedInCSharp,
            _importedTypesByQualifier = _importedTypesByQualifier,
        };
    }

    private IReadOnlyCollection<string>? _builtInNamesOwnedInCSharp;
    private IReadOnlyDictionary<string, IReadOnlyCollection<string>>? _importedTypesByQualifier;

    internal IReadOnlyCollection<string> CachedBuiltInNamesOwnedInCSharp()
    {
        if (Volatile.Read(ref _builtInNamesOwnedInCSharp) is { } cached)
            return cached;
        var built = VariantDomains.BuiltInNamesOwnedInCSharp(_module, _moduleLookup);
        return Interlocked.CompareExchange(ref _builtInNamesOwnedInCSharp, built, null) ?? built;
    }

    internal IReadOnlyDictionary<string, IReadOnlyCollection<string>> CachedImportedTypesByQualifier()
    {
        if (Volatile.Read(ref _importedTypesByQualifier) is { } cached)
            return cached;
        var built = Lowering.ImportQualifiers.BuildImportedTypesByQualifier(_module, _moduleLookup);
        return Interlocked.CompareExchange(ref _importedTypesByQualifier, built, null) ?? built;
    }

    private Dictionary<SyntaxNode, string>? _declaringModules;

    internal Dictionary<SyntaxNode, string> SharedDeclaringModules()
    {
        if (Volatile.Read(ref _declaringModules) is { } cached)
            return cached;
        var map = new Dictionary<SyntaxNode, string>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        foreach (var visible in VisibleModules)
            foreach (var declaration in DeclarationsOf(visible))
                map[declaration.Node] = visible.Name;
        return Interlocked.CompareExchange(ref _declaringModules, map, null) ?? map;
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
        && DeclarationsOf(module).FirstOrDefault(candidate => string.Equals(DeclaredTypeName(candidate), name, StringComparison.Ordinal)) is { } found
        && found is TypeAliasDeclarationSyntax or ShapeDeclarationSyntax or EntityDeclarationSyntax or UnionDeclarationSyntax or EnumDeclarationSyntax or TraitDeclarationSyntax or ErrorDeclarationSyntax
            ? new BoundTypeDeclaration(module, found, found switch
            {
                RecordDeclarationSyntax record => record.TypeParams.Count,
                UnionDeclarationSyntax union => union.TypeParams.Count,
                _ => 0,
            })
            : null;

    /// <summary>The function <paramref name="name"/> of the module <paramref name="moduleName"/>, among the modules this
    /// analysis reads; null when that module declares no function of that name.</summary>
    internal DeclaredFunction? FunctionIn(string moduleName, string name) =>
        (ModuleNamed(moduleName) ?? (moduleName == Module.Name ? Module : null)) is { } module
        && DeclarationsOf(module).OfType<FunctionDeclarationSyntax>().FirstOrDefault(function => function.Name == name) is { } found
            ? new DeclaredFunction(module, found)
            : null;

    /// <summary>The type of the field <paramref name="field"/> of the case <paramref name="caseName"/> of the union or
    /// error <paramref name="owner"/> resolves to, bound where that declaration is written.</summary>
    internal BoundType? CaseFieldType(BoundType owner, string caseName, string field) =>
        (ResolvedDeclarationOf(owner)?.Declaration switch
        {
            UnionDeclarationSyntax union => union.Variants,
            ErrorDeclarationSyntax error => error.Variants,
            _ => null,
        })?.FirstOrDefault(variant => variant.Name == caseName)?.Fields.FirstOrDefault(declared => declared.Name == field)?.Type is { } foundType
            ? BindTypeIn(foundType, (owner.Identity as BoundTypeIdentity.Declared)?.ModuleName)
            : null;

    /// <summary>The base type of the alias <paramref name="declaration"/>, bound where it is written; null for any other
    /// declaration.</summary>
    internal BoundType? AliasBaseOf(BoundTypeDeclaration declaration) =>
        declaration.Declaration is TypeAliasDeclarationSyntax { BaseType: { } baseType }
            ? BindTypeIn(baseType, declaration.Module.Name)
            : null;

    /// <summary>The type of the field <paramref name="field"/> of the shape or entity <paramref name="declaration"/>, bound
    /// where it is written.</summary>
    internal BoundType? FieldTypeIn(BoundTypeDeclaration declaration, string field) =>
        (declaration.Declaration is RecordDeclarationSyntax record ? record.Fields : null)
            ?.FirstOrDefault(declared => declared.Name == field)?.Type is { } foundType
            ? BindTypeIn(foundType, declaration.Module.Name)
            : null;

    /// <summary>The type of the field <paramref name="field"/> of the case <paramref name="caseName"/> of the union or
    /// error <paramref name="declaration"/>, bound where it is written.</summary>
    internal BoundType? CaseFieldTypeIn(BoundTypeDeclaration declaration, string caseName, string field) =>
        (declaration.Declaration switch
        {
            UnionDeclarationSyntax union => union.Variants,
            ErrorDeclarationSyntax error => error.Variants,
            _ => null,
        })?.FirstOrDefault(variant => variant.Name == caseName)?.Fields.FirstOrDefault(declared => declared.Name == field)?.Type is { } foundType
            ? BindTypeIn(foundType, declaration.Module.Name)
            : null;

    /// <summary>The type of the field <paramref name="field"/> of the kind <paramref name="variant"/> of
    /// <paramref name="domain"/>, bound where <paramref name="moduleName"/> reads it.</summary>
    internal BoundType? PayloadFieldTypeIn(VariantDomain domain, string variant, string field, string? moduleName) =>
        domain.PayloadOf(variant)?.FirstOrDefault(declared => declared.Name == field) is { } found
            ? BindTypeIn(found.Type, moduleName)
            : null;

    internal BoundType? BindTypeIn(TypeReferenceSyntax type, string? moduleName) =>
        moduleName is not null && _moduleLookup.TryGetValue(moduleName, out var scope)
            ? BindType(type, scope)
            : BindType(type);

    internal BoundType? BindTypeIn(WrittenType type, string? moduleName) =>
        moduleName is not null && _moduleLookup.TryGetValue(moduleName, out var scope)
            ? BindType(type, scope)
            : BindType(type);

    internal BoundType? BindTypeIn(TypeName name, string? moduleName, SourceLocation? location = null) =>
        moduleName is not null && _moduleLookup.TryGetValue(moduleName, out var scope)
            ? BindType(name, location ?? NoLocation, scope)
            : BindType(name, location ?? NoLocation, _module);

    internal BoundType? BindTypeIn(string name, string? moduleName, SourceLocation? location = null) =>
        BindTypeIn(TypeName.Simple(name), moduleName, location);

    private readonly IReadOnlyDictionary<string, ParsedModule> _moduleLookup;
    private ImportBindings? _importBindings;
    private HashSet<string>? _bareVariantCandidateNames;

    /// <summary>The first type that <paramref name="parts"/> names through an import qualifier whose import list
    /// leaves the type out: the qualifier, the type and the module that declares it. Null when the qualifier reaches
    /// each name it is written with, or when no import qualifier heads the path.</summary>
    internal (string Qualifier, string Type, string Module)? LeftOutQualifier(IReadOnlyList<string> parts)
    {
        for (var length = 1; length < parts.Count; length++)
        {
            var qualifier = string.Join(".", parts.Take(length));
            if (ImportBindings.Bind(qualifier, parts[length]) is not null)
                return null;
            if (ImportBindings.LeftOutBy(qualifier, parts[length]) is { } module)
                return (qualifier, parts[length], module);
        }
        return null;
    }

    /// <summary>The kind that <paramref name="parts"/> names of the error <paramref name="subject"/>, written through
    /// an import of the declaring module whose list leaves the error out. Only an arm of the handling form may name
    /// it so; the caller checks that the pattern is one.</summary>
    internal string? KindOfALeftOutError(
        IReadOnlyList<string> parts, BoundType? subject, VariantDomains.InjectionScope? scope = null) =>
        parts.Count >= 3
        && subject?.Identity is BoundTypeIdentity.Declared { ModuleName: var module, Name: var name }
        && string.Equals(parts[^2], name, StringComparison.Ordinal)
        && string.Equals(ImportBindings.LeftOutBy(string.Join(".", parts.Take(parts.Count - 2)), name), module, StringComparison.Ordinal)
        && DeclarationOf(subject) is { Kind: TypeDeclarationKind.Error }
        && VariantDomainOf(subject, scope ?? VariantInjectionScope())?.Declares(parts[^1]) == true
            ? parts[^1]
            : null;

    /// <summary>The imports whose <c>as</c> alias replaces the head of <paramref name="parts"/>.</summary>
    internal IReadOnlyList<(string Alias, string Module)> AliasesReplacing(IReadOnlyList<string> parts) =>
        parts.Count < 2 ? [] : ImportBindings.ReplacedBy(parts[0]);

    internal ImportBindings ImportBindings =>
        Volatile.Read(ref _importBindings)
        ?? Interlocked.CompareExchange(ref _importBindings, ImportBindings.For(_module, _moduleLookup), null)
        ?? _importBindings!;

    internal HashSet<string> GetOrAddBareVariantCandidateNames(Func<HashSet<string>> build) =>
        Volatile.Read(ref _bareVariantCandidateNames)
        ?? Interlocked.CompareExchange(ref _bareVariantCandidateNames, build(), null)
        ?? _bareVariantCandidateNames!;

    private sealed class OverlayDictionary<TKey, TValue>(
        IReadOnlyDictionary<TKey, TValue> baseline,
        Dictionary<TKey, TValue> overlay) : IReadOnlyDictionary<TKey, TValue>
        where TKey : notnull
    {
        public TValue this[TKey key] => overlay.TryGetValue(key, out var value) ? value : baseline[key];
        public IEnumerable<TKey> Keys => overlay.Keys.Concat(baseline.Keys.Where(k => !overlay.ContainsKey(k)));
        public IEnumerable<TValue> Values => Keys.Select(k => this[k]);
        public int Count => baseline.Count + overlay.Count;
        public bool ContainsKey(TKey key) => overlay.ContainsKey(key) || baseline.ContainsKey(key);
        public bool TryGetValue(TKey key, out TValue value) =>
            overlay.TryGetValue(key, out value!) || baseline.TryGetValue(key, out value!);
        public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator()
        {
            foreach (var kv in overlay) yield return kv;
            foreach (var kv in baseline)
                if (!overlay.ContainsKey(kv.Key)) yield return kv;
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal RejectionScope RejectionScope => new(RejectionDomains, ImportBindings);
    private readonly IReadOnlyDictionary<SyntaxNode, ParsedModule> _typeScopes;
    private readonly IReadOnlyDictionary<SyntaxNode, BoundTypeIdentity.TypeParameter> _typeParameters;
    private readonly ConcurrentDictionary<SyntaxNode, BoundType> _boundTypes =
        new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
    public IReadOnlyDictionary<string, FunctionDeclarationSyntax> FunctionsByName { get; }
    public IReadOnlyDictionary<string, TypeAliasDeclarationSyntax> AliasesByName { get; }

    private readonly IReadOnlyDictionary<(string Type, string Field), WrittenType> _fieldTypes;
    private readonly IReadOnlyDictionary<string, ExampleType> _exampleTypes;

    private readonly IReadOnlyDictionary<string, string> _fieldAliasBase;
    private readonly IReadOnlyDictionary<string, TypeAliasDeclarationSyntax> _allAliasesByName;

    private readonly IReadOnlyCollection<string> _ambiguousFieldAliases;

    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _variantPositionalFieldTypes;

    private readonly IReadOnlyDictionary<string, Dictionary<string, string>> _variantNamedFieldTypes;

    private readonly IReadOnlyDictionary<(string Union, string Variant), IReadOnlyList<WrittenType>> _ownerPositionalFieldTypes;
    private readonly IReadOnlyDictionary<(string Union, string Variant), Dictionary<string, WrittenType>> _ownerNamedFieldTypes;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<EffectiveVariant>> _ownerEffectiveVariants;

    private readonly IReadOnlyDictionary<string, AggregateEquality> _equalityModels;
    private readonly IReadOnlyCollection<string> _ambiguousAggregates;

    private readonly IReadOnlyCollection<string> _declaredAggregates;
    private readonly IReadOnlyCollection<string> _declaredNonAggregates;

    private readonly IReadOnlyDictionary<string, WrittenType> _callReturnTypes;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<CallParameter?>> _callParameterSlots;

    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _callCapabilities;

    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _emittedCalleeCapabilities;

    private readonly IReadOnlyCollection<string> _reboundBuiltInNames;

    private readonly IReadOnlyCollection<string> _declarationClaimedBuiltInNames;
    private readonly IReadOnlyDictionary<string, (TypeAliasDeclarationSyntax Alias, ParsedModule Owner)> _aliasCalls;

    private ModuleAnalysis(
        ParsedModule module,
        IReadOnlyDictionary<string, ParsedModule> moduleLookup,
        IReadOnlyDictionary<SyntaxNode, ParsedModule> typeScopes,
        IReadOnlyDictionary<SyntaxNode, BoundTypeIdentity.TypeParameter> typeParameters,
        IReadOnlyDictionary<string, FunctionDeclarationSyntax> functions,
        IReadOnlyDictionary<string, TypeAliasDeclarationSyntax> aliases,
        IReadOnlyDictionary<(string, string), WrittenType> fieldTypes,
        IReadOnlyDictionary<string, ExampleType> exampleTypes,
        IReadOnlyDictionary<string, string> fieldAliasBase,
        IReadOnlyDictionary<string, TypeAliasDeclarationSyntax> allAliasesByName,
        IReadOnlyCollection<string> ambiguousFieldAliases,
        IReadOnlyDictionary<string, IReadOnlyList<string>> variantPositionalFieldTypes,
        IReadOnlyDictionary<string, Dictionary<string, string>> variantNamedFieldTypes,
        IReadOnlyDictionary<(string, string), IReadOnlyList<WrittenType>> ownerPositionalFieldTypes,
        IReadOnlyDictionary<(string, string), Dictionary<string, WrittenType>> ownerNamedFieldTypes,
        IReadOnlyDictionary<string, IReadOnlyList<EffectiveVariant>> ownerEffectiveVariants,
        IReadOnlyDictionary<string, AggregateEquality> equalityModels,
        IReadOnlyCollection<string> ambiguousAggregates,
        IReadOnlyCollection<string> declaredAggregates,
        IReadOnlyCollection<string> declaredNonAggregates,
        IReadOnlyDictionary<string, WrittenType> callReturnTypes,
        IReadOnlyDictionary<string, IReadOnlyList<CallParameter?>> callParameterSlots,
        IReadOnlyDictionary<string, IReadOnlyList<string>> callCapabilities,
        IReadOnlyDictionary<string, IReadOnlyList<string>> emittedCalleeCapabilities,
        IReadOnlyCollection<string> reboundBuiltInNames,
        IReadOnlyCollection<string> declarationClaimedBuiltInNames,
        IReadOnlyDictionary<string, (TypeAliasDeclarationSyntax Alias, ParsedModule Owner)> aliasCalls,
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

    public static ModuleAnalysis Build(ParsedModule module) => Build(module, new[] { module });

    private static List<ParsedModule> ImportClosure(
        ParsedModule module, Dictionary<string, ParsedModule> byName)
    {
        var visible = new List<ParsedModule>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { module.Name };
        var queue = new Queue<ParsedModule>();
        queue.Enqueue(module);
        while (queue.Count > 0)
        {
            var m = queue.Dequeue();
            visible.Add(m);
            foreach (var import in ImportsOf(m))
                if (import.ModulePath is { } path && seen.Add(path) && byName.TryGetValue(path, out var target))
                    queue.Enqueue(target);
        }
        return visible;
    }

    private static IEnumerable<DeclarationSyntax> VisibleUnions(
        ParsedModule module, IReadOnlyDictionary<string, ParsedModule> byName)
    {
        foreach (var u in DeclarationsOf(module).Where(IsUnionOrEnum))
            yield return u;
        foreach (var import in ImportsOf(module))
        {
            if (import.ModulePath is not { } path || !byName.TryGetValue(path, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null; // bare import → all of the source's own unions
            foreach (var u in DeclarationsOf(source).Where(IsUnionOrEnum).Where(VisibilityRules.IsImportable))
                if (selected is null || (VariantDomains.DeclaredTypeName(u) is { } name && selected.Contains(name)))
                    yield return u;
        }
    }

    private static bool IsUnionOrEnum(DeclarationSyntax declaration) =>
        declaration is UnionDeclarationSyntax or EnumDeclarationSyntax;

    private static IEnumerable<(string DeclaringModule, ErrorDeclarationSyntax Error)> VisibleErrors(
        ParsedModule module, Dictionary<string, ParsedModule> byName)
    {
        foreach (var e in DeclarationsOf(module).OfType<ErrorDeclarationSyntax>())
            yield return (module.Name, e);
        foreach (var import in ImportsOf(module))
        {
            if (import.ModulePath is not { } path || !byName.TryGetValue(path, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null; // bare import → all of the source's own errors
            foreach (var e in DeclarationsOf(source).OfType<ErrorDeclarationSyntax>().Where(VisibilityRules.IsImportable))
                if (selected is null || (e.Name is { } name && selected.Contains(name)))
                    yield return (path, e);
        }
    }

    private static readonly HashSet<string> EmptyStringSet = new(StringComparer.Ordinal);
    private static readonly HashSet<(string Module, string Name)> EmptyModuleFunctionSet = new();

    internal sealed class SharedSetContext
    {
        internal IReadOnlyList<ParsedModule> Snapshot { get; }
        internal ParsedModule[] SnapshotArray { get; }
        internal TransitionFold Fold { get; }
        internal Dictionary<string, ParsedModule> ByName { get; }
        internal bool HasAnyDirectFunctionEmits { get; }

        private readonly Lazy<(HashSet<string> Aggregates, HashSet<string> NonAggregates)> _declaredKinds;
        private readonly Lazy<VariantDomains.InjectionScope> _injectionScope;
        private readonly Lazy<(Dictionary<SyntaxNode, ParsedModule> Scopes, Dictionary<SyntaxNode, BoundTypeIdentity.TypeParameter> TypeParameters)> _allTypeScopes;
        private readonly ConcurrentDictionary<ParsedModule, IReadOnlyDictionary<string, string>> _emitsByModule = new(ByReference.Instance);

        private SharedSetContext(
            IReadOnlyList<ParsedModule> snapshot,
            ParsedModule[] snapshotArray,
            TransitionFold fold,
            Dictionary<string, ParsedModule> byName,
            bool hasAnyDirectFunctionEmits)
        {
            Snapshot = snapshot;
            SnapshotArray = snapshotArray;
            Fold = fold;
            ByName = byName;
            HasAnyDirectFunctionEmits = hasAnyDirectFunctionEmits;
            _declaredKinds = new Lazy<(HashSet<string>, HashSet<string>)>(() => CollectDeclaredKinds(snapshot));
            _injectionScope = new Lazy<VariantDomains.InjectionScope>(() => VariantDomains.InjectionScope.Build([.. byName.Values]));
            _allTypeScopes = new Lazy<(Dictionary<SyntaxNode, ParsedModule>, Dictionary<SyntaxNode, BoundTypeIdentity.TypeParameter>)>(() =>
            {
                var scopes = BuildTypeScopes(snapshot, byName, fold, out var typeParameters);
                return (scopes, typeParameters);
            });
        }

        internal static SharedSetContext Create(IReadOnlyList<ParsedModule> snapshot, TransitionFold fold)
        {
            var array = snapshot is ParsedModule[] arr ? arr : snapshot.ToArray();
            var byName = new Dictionary<string, ParsedModule>(array.Length, StringComparer.Ordinal);
            var anyEmits = false;
            for (var i = 0; i < array.Length; i++)
            {
                var m = array[i];
                if (!byName.ContainsKey(m.Name))
                    byName[m.Name] = m;
                if (!anyEmits && IntentInferrer.HasDirectFunctionEmits(m))
                    anyEmits = true;
            }
            return new SharedSetContext(snapshot, array, fold, byName, anyEmits);
        }

        internal HashSet<string> DeclaredAggregates => _declaredKinds.Value.Aggregates;
        internal HashSet<string> DeclaredNonAggregates => _declaredKinds.Value.NonAggregates;
        internal VariantDomains.InjectionScope InjectionScope => _injectionScope.Value;
        internal (Dictionary<SyntaxNode, ParsedModule> Scopes, Dictionary<SyntaxNode, BoundTypeIdentity.TypeParameter> TypeParameters) AllTypeScopes => _allTypeScopes.Value;

        internal IReadOnlyDictionary<string, string> EmitsFor(ParsedModule module) =>
            !HasAnyDirectFunctionEmits
                ? EmptyEmitsDict
                : _emitsByModule.GetOrAdd(module, m => IntentInferrer.InferEmits(m, Snapshot, ByName));

        private static readonly IReadOnlyDictionary<string, string> EmptyEmitsDict =
            new Dictionary<string, string>(0, StringComparer.Ordinal);

        private sealed class ByReference : IEqualityComparer<ParsedModule>
        {
            public static readonly ByReference Instance = new();
            public bool Equals(ParsedModule? x, ParsedModule? y) => ReferenceEquals(x, y);
            public int GetHashCode(ParsedModule obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }

    private static (HashSet<string> Aggregates, HashSet<string> NonAggregates) CollectDeclaredKinds(
        IReadOnlyList<ParsedModule> allModules)
    {
        var declaredAggregates = new HashSet<string>(StringComparer.Ordinal);
        var declaredNonAggregates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in allModules)
        {
            foreach (var decl in DeclarationsOf(m))
            {
                switch (decl)
                {
                    case ShapeDeclarationSyntax { Name: { } n }: declaredAggregates.Add(n); break;
                    case EntityDeclarationSyntax { Name: { } n }: declaredAggregates.Add(n); break;
                    case UnionDeclarationSyntax { Name: { } n }: declaredNonAggregates.Add(n); break;
                    case EnumDeclarationSyntax { Name: { } n }: declaredNonAggregates.Add(n); break;
                    case ErrorDeclarationSyntax { Name: { } n }: declaredNonAggregates.Add(n); break;
                    case TraitDeclarationSyntax { Name: { } n }: declaredNonAggregates.Add(n); break;
                    case TypeAliasDeclarationSyntax { Name: { } n }: declaredNonAggregates.Add(n); break;
                }
            }
        }
        return (declaredAggregates, declaredNonAggregates);
    }

    internal static ModuleAnalysis BuildShared(ParsedModule module, SharedSetContext shared) =>
        Build(module, shared.Snapshot, withCallReturnTypes: true, transitionFold: shared.Fold, computeFold: false, shared: shared);

    private static IEnumerable<VariantDomain> VisibleVariantOwners(
        ParsedModule module, Dictionary<string, ParsedModule> byName, VariantDomains.InjectionScope scope)
    {
        foreach (var u in VisibleUnions(module, byName))
            if (VariantDomains.DomainOf(module.Name, u, scope) is { } domain)
                yield return domain;
        foreach (var (declaringModule, e) in VisibleErrors(module, byName))
            if (VariantDomains.DomainOf(declaringModule, e, scope) is { } domain)
                yield return domain;
        yield return VariantDomains.ExternFaultDomain(scope);
        foreach (var builtIn in VariantDomains.BuiltInErrorDomains)
            yield return builtIn;
        foreach (var builtIn in VariantDomains.BuiltInUnionDomains)
            yield return builtIn;
    }

    private static IEnumerable<(string Name, IReadOnlyList<FieldDeclarationSyntax> Fields, EntityDeclarationSyntax? Entity,
        IReadOnlyList<ExampleBlockSyntax> Examples, SourceLocation Location)> VisibleAggregates(
        ParsedModule module, Dictionary<string, ParsedModule> byName)
    {
        foreach (var s in DeclarationsOf(module).OfType<ShapeDeclarationSyntax>())
            if (s.Name is { } name)
                yield return (name, s.Fields, null, s.Examples, s.Location);
        foreach (var e in DeclarationsOf(module).OfType<EntityDeclarationSyntax>())
            if (e.Name is { } name)
                yield return (name, e.Fields, e, e.Examples, e.Location);
        foreach (var import in ImportsOf(module))
        {
            if (import.ModulePath is not { } path || !byName.TryGetValue(path, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null; // bare import → all of the source's own aggregates
            foreach (var s in DeclarationsOf(source).OfType<ShapeDeclarationSyntax>())
                if (s.Name is { } name && (selected is null || selected.Contains(name)))
                    yield return (name, s.Fields, null, s.Examples, s.Location);
            foreach (var e in DeclarationsOf(source).OfType<EntityDeclarationSyntax>())
                if (e.Name is { } name && (selected is null || selected.Contains(name)))
                    yield return (name, e.Fields, e, e.Examples, e.Location);
        }
    }

    private static IEnumerable<TraitDeclarationSyntax> VisibleTraits(ParsedModule module, Dictionary<string, ParsedModule> byName)
    {
        foreach (var t in DeclarationsOf(module).OfType<TraitDeclarationSyntax>())
            yield return t;
        foreach (var import in ImportsOf(module))
        {
            if (import.ModulePath is not { } path || !byName.TryGetValue(path, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var t in DeclarationsOf(source).OfType<TraitDeclarationSyntax>())
                if (selected is null || (t.Name is { } name && selected.Contains(name)))
                    yield return t;
        }
    }

    public static ModuleAnalysis Build(ParsedModule module, IReadOnlyList<ParsedModule> allModules) =>
        Build(module, allModules, withCallReturnTypes: true, transitionFold: null, computeFold: true);

    internal static ModuleAnalysis Build(ParsedModule module, IReadOnlyList<ParsedModule> allModules, TransitionFold transitionFold) =>
        Build(module, allModules, withCallReturnTypes: true, transitionFold: transitionFold, computeFold: false);

    internal static ModuleAnalysis BuildWithoutFold(ParsedModule module, IReadOnlyList<ParsedModule> allModules) =>
        Build(module, allModules, withCallReturnTypes: true, transitionFold: TransitionFold.WithoutFold, computeFold: false);

    public static ModuleAnalysis BuildWithoutCallReturnTypes(
        ParsedModule module, IReadOnlyList<ParsedModule> allModules) =>
        Build(module, allModules, withCallReturnTypes: false, transitionFold: null, computeFold: true);

    private static ModuleAnalysis Build(
        ParsedModule module, IReadOnlyList<ParsedModule> allModules, bool withCallReturnTypes,
        TransitionFold? transitionFold, bool computeFold, SharedSetContext? shared = null)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));
        var fold = shared?.Fold ?? transitionFold ?? (computeFold ? TransitionDecoration.Fold(allModules) : TransitionFold.Empty);
        var moduleDecls = DeclarationsOf(module);
        var functions = moduleDecls
            .OfType<FunctionDeclarationSyntax>()
            .Where(f => f.Name is not null)
            .GroupBy(f => f.Name!)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var aliases = moduleDecls
            .OfType<TypeAliasDeclarationSyntax>()
            .Where(a => a.Name is not null)
            .GroupBy(a => a.Name!)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var fieldTypes = new Dictionary<(string, string), WrittenType>();
        var exampleTypes = new Dictionary<string, ExampleType>(StringComparer.Ordinal);
        var fieldAliasBase = new Dictionary<string, string>(StringComparer.Ordinal);

        Dictionary<string, ParsedModule> byName;
        if (shared is not null)
        {
            byName = shared.ByName;
        }
        else
        {
            byName = new Dictionary<string, ParsedModule>(allModules.Count, StringComparer.Ordinal);
            foreach (var m in allModules)
            {
                if (!byName.ContainsKey(m.Name))
                    byName[m.Name] = m;
            }
        }
        var visibleModules = ImportClosure(module, byName);
        Dictionary<SyntaxNode, ParsedModule> typeScopes;
        Dictionary<SyntaxNode, BoundTypeIdentity.TypeParameter> typeParameters;
        if (shared is not null && visibleModules.Count > 1)
        {
            (typeScopes, typeParameters) = shared.AllTypeScopes;
        }
        else
        {
            typeScopes = BuildTypeScopes(visibleModules, byName, fold, out typeParameters);
        }

        var ambiguousFields = new HashSet<(string, string)>();
        foreach (var (name, fields, _, examples, location) in VisibleAggregates(module, byName))
        {
            var exampleType = ExampleType.Simple(name, location);
            foreach (var example in examples)
                if (example.Name is { } exampleName)
                    exampleTypes[$"{name}.{exampleName}"] = example.Type is { } explicitType
                        ? ExampleType.Of(explicitType)
                        : exampleType;
            foreach (var f in fields)
            {
                if (f.Name is not { } fieldName || f.Type is not { } fieldType)
                    continue;
                var written = WrittenType.Of(fieldType);
                var key = (name, fieldName);
                if (fieldTypes.TryGetValue(key, out var prior))
                {
                    if (!SameDeclaredType(prior, written)) ambiguousFields.Add(key);
                    continue;
                }
                fieldTypes[key] = written;
            }
        }
        foreach (var poisoned in ambiguousFields)
            fieldTypes.Remove(poisoned);

        var ambiguousTraitFields = new HashSet<(string, string)>();
        var traitFields = new Dictionary<(string, string), WrittenType>();
        foreach (var trait in VisibleTraits(module, byName))
        {
            if (trait.Name is not { } traitName)
                continue;
            foreach (var f in trait.Fields)
            {
                if (f.Name is not { } fieldName || f.Type is not { } fieldType)
                    continue;
                var written = WrittenType.Of(fieldType);
                var key = (traitName, fieldName);
                if (fieldTypes.ContainsKey(key))
                    continue;
                if (traitFields.TryGetValue(key, out var prior))
                {
                    if (!SameDeclaredType(prior, written)) ambiguousTraitFields.Add(key);
                    continue;
                }
                traitFields[key] = written;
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
                fields.Where(f => f.Name is not null && f.Type is not null)
                    .Select(f => (f.Name!, RenderTypeRef(f.Type!))).ToList(),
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

        HashSet<string> declaredAggregates;
        HashSet<string> declaredNonAggregates;
        if (shared is not null)
        {
            declaredAggregates = shared.DeclaredAggregates;
            declaredNonAggregates = shared.DeclaredNonAggregates;
        }
        else
        {
            (declaredAggregates, declaredNonAggregates) = CollectDeclaredKinds(allModules);
        }
        foreach (var poisoned in ambiguousAggregates)
            equalityModels.Remove(poisoned);
        var variantPositional = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var poisonedPositional = new HashSet<string>(StringComparer.Ordinal);
        var variantNamed = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var poisonedNamedKeys = new HashSet<(string, string)>();
        var ownerPositional = new Dictionary<(string, string), IReadOnlyList<WrittenType>>();
        var ownerNamed = new Dictionary<(string, string), Dictionary<string, WrittenType>>();
        var poisonedOwnerKeys = new HashSet<(string, string)>();
        var ownerVariants = new Dictionary<string, List<EffectiveVariant>>(StringComparer.Ordinal);
        var poisonedOwners = new HashSet<string>(StringComparer.Ordinal);
        var variantFieldType = new Dictionary<(string, string), string>();
        var poisonedVariantKeys = new HashSet<(string, string)>();
        var injectionScope = shared?.InjectionScope ?? VariantDomains.InjectionScope.Build([.. byName.Values]);
        foreach (var domain in VisibleVariantOwners(module, byName, injectionScope))
        {
            var effective = domain.EffectiveVariants
                .Select(v => new EffectiveVariant(
                    v.Name, v.Fields.Select(f => f.Name).ToList(), v.TypeCase))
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
                        var byFieldOwner = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
                        foreach (var f in variant.Fields) byFieldOwner[f.Name] = f.Type;
                        ownerNamed[okey] = byFieldOwner;
                    }
                }
                if (!poisonedPositional.Contains(variant.Name))
                {
                    var ordered = variant.Fields.Select(f => f.Type.Head).ToList();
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
                            if (!string.Equals(seenNamed, f.Type.Head, StringComparison.Ordinal))
                            {
                                byField.Remove(f.Name);
                                poisonedNamedKeys.Add(nkey);
                            }
                        }
                        else
                        {
                            byField[f.Name] = f.Type.Head;
                        }
                    }

                    var key = (variant.Name, f.Name);
                    if (poisonedVariantKeys.Contains(key))
                        continue;
                    if (variantFieldType.TryGetValue(key, out var seenType))
                    {
                        if (!string.Equals(seenType, f.Type.Head, StringComparison.Ordinal))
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
                        variantFieldType[key] = f.Type.Head;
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

        var allAliasesByName = new Dictionary<string, TypeAliasDeclarationSyntax>(StringComparer.Ordinal);
        var ambiguousFieldAliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in visibleModules)
            foreach (var alias in DeclarationsOf(m).OfType<TypeAliasDeclarationSyntax>())
            {
                if (alias.Name is not { } aliasName || alias.BaseType?.Name is not { } baseName)
                    continue;
                if (!allAliasesByName.ContainsKey(aliasName)) allAliasesByName[aliasName] = alias;
                if (fieldAliasBase.TryGetValue(aliasName, out var seenBase))
                {
                    if (!string.Equals(seenBase, baseName, StringComparison.Ordinal))
                        ambiguousFieldAliases.Add(aliasName);
                    continue;
                }
                fieldAliasBase[aliasName] = baseName;
            }

        var callSignatures = BuildCallSignatures(module, byName);
        var callReturnTypes = withCallReturnTypes ? BuildCallReturnTypes(module, byName, allModules) : default;
        var noReturnTypes = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
        var emitting = withCallReturnTypes
            ? BuildEmittingCalls(module, byName, allModules, shared)
            : (Spellings: EmptyStringSet, Functions: EmptyModuleFunctionSet);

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
            BuiltOver = shared?.SnapshotArray ?? allModules.ToArray(),
            TransitionFold = fold,
            WithCallReturnTypes = withCallReturnTypes,
            _variantInjectionScope = injectionScope,
            _receiverCallees = ReceiverResolution.VisibleReceiverCallees(module, allModules, byName),
            _emittingCallSpellings = emitting.Spellings,
            _emittingFunctions = emitting.Functions,
        };
    }

    public IReadOnlyList<CallParameter?>? CallParameterSlots(
        SyntaxView target, ISet<string>? binders = null) => target switch
    {
        NameExpressionSyntax { Name: { } name } =>
            AliasCall(target, binders) is { } alias
                ? [AliasParameter(alias, target.Location)]
                : _callParameterSlots.TryGetValue(name, out var bare) ? bare : null,
        QualifiedNameExpressionSyntax q when q.Parts.Count >= 2 =>
            AliasCall(target, binders) is { } alias
                ? [AliasParameter(alias, target.Location)]
                : _callParameterSlots.TryGetValue(string.Join(".", q.Parts), out var qualified)
                    ? qualified : null,
        _ => null,
    };

    public IReadOnlyList<CallParameter?>? CallParameterSlots(
        SyntaxNode target, ISet<string>? binders = null) =>
        SyntaxView.Of(target) is { } view ? CallParameterSlots(view, binders) : null;

    private static CallParameter AliasParameter(BoundAliasCall alias, SourceLocation location) =>
        new("value", WrittenType.Of(alias.ParameterType.Name, alias.ParameterType.Location), location);

    /// <summary>The type of each parameter a call of <paramref name="target"/> fills, as
    /// <see cref="CallParameterSlots(SyntaxView, ISet{string}?)"/> lists them: an alias call's parameter bound, or each written slot.</summary>
    public IReadOnlyList<Binding.ScopeType?>? CallParameterTypes(SyntaxView target, ISet<string>? binders = null) =>
        AliasCall(target, binders) is { } alias
            ? [Binding.ScopeType.Of(alias.ParameterType)]
            : CallParameterSlots(target, binders)?.Select(slot => slot is null ? null : Binding.ScopeType.Of(slot.Type)).ToList();

    public IReadOnlyList<Binding.ScopeType?>? CallParameterTypes(SyntaxNode target, ISet<string>? binders = null) =>
        SyntaxView.Of(target) is { } view ? CallParameterTypes(view, binders) : null;

    internal bool HasCallParameterSlots(IReadOnlyList<string> parts) => parts.Count switch
    {
        1 => AliasCall(parts, NoLocation) is not null || _callParameterSlots.ContainsKey(parts[0]),
        >= 2 => AliasCall(parts, NoLocation) is not null || _callParameterSlots.ContainsKey(string.Join(".", parts)),
        _ => false,
    };

    internal BoundAliasCall? AliasCall(SyntaxView target, ISet<string>? binders = null) => target switch
    {
        NameExpressionSyntax { Name: { } name } => AliasCall([name], target.Location, binders),
        QualifiedNameExpressionSyntax q when q.Parts.Count >= 2 => AliasCall(q.Parts, target.Location, binders),
        _ => null,
    };

    internal BoundAliasCall? AliasCall(SyntaxNode target, ISet<string>? binders = null) =>
        SyntaxView.Of(target) is { } view ? AliasCall(view, binders) : null;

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
            || !_aliasCalls.TryGetValue(key, out var found)
            || found.Alias.Name is not { } aliasName
            || found.Alias.BaseType is not { } baseType)
            return null;

        var aliasType = BindType(TypeName.Simple(aliasName), location, found.Owner);
        var parameter = BindType(baseType, found.Owner);
        if (aliasType is null || parameter is null || BuildsTheTypeCaseOf(parts, aliasType)) return null;
        BoundType result = aliasType;
        return new BoundAliasCall(
            Relocate(aliasType, location),
            Relocate(parameter, location),
            Relocate(result, location));
    }

    /// <summary>Whether <paramref name="parts"/> spell a union and its type case over <paramref name="alias"/>. With a
    /// module that shares the union's name, <c>Mail.Email</c> names the alias too, and both readings hold one value.</summary>
    private bool BuildsTheTypeCaseOf(IReadOnlyList<string> parts, BoundType alias) =>
        parts.Count > 1
        && ConstructType(string.Join(".", parts.Take(parts.Count - 1))) is { } union
        && CaseTypeOf(union, parts[^1], VariantInjectionScope()) is { } held
        && SameType(held, alias);

    private static Dictionary<string, (TypeAliasDeclarationSyntax Alias, ParsedModule Owner)> BuildAliasCalls(
        ParsedModule module, Dictionary<string, ParsedModule> byName)
    {
        var calls = new Dictionary<string, (TypeAliasDeclarationSyntax, ParsedModule)>(StringComparer.Ordinal);
        var poisoned = new HashSet<string>(StringComparer.Ordinal);
        var local = new HashSet<string>(StringComparer.Ordinal);

        void Offer(string key, TypeAliasDeclarationSyntax alias, ParsedModule owner, bool isLocal)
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

        foreach (var alias in DeclarationsOf(module).OfType<TypeAliasDeclarationSyntax>())
        {
            if (alias.Name is not { } aliasName) continue;
            Offer(aliasName, alias, module, true);
            Offer(module.Name + "." + aliasName, alias, module, true);
        }
        foreach (var import in ImportsOf(module))
        {
            if (import.ModulePath is not { } path
                || !byName.TryGetValue(path, out var owner)
                || ReferenceEquals(owner, module))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var alias in DeclarationsOf(owner).OfType<TypeAliasDeclarationSyntax>())
            {
                if (alias.Name is not { } aliasName) continue;
                if (selected is not null && !selected.Contains(aliasName)) continue;
                Offer(aliasName, alias, owner, false);
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    Offer(qualifier + "." + aliasName, alias, owner, false);
            }
        }
        return calls;
    }

    private IReadOnlyCollection<string> _callSpellings = Array.Empty<string>();

    private IReadOnlyCollection<string> _hiddenCallSpellings = Array.Empty<string>();

    private IReadOnlyCollection<string> _receiverCallees = Array.Empty<string>();

    private IReadOnlyCollection<string> _emittingCallSpellings = Array.Empty<string>();

    private HashSet<(string Module, string Name)> _emittingFunctions = new();

    public bool CallEmits(SyntaxView target) => target switch
    {
        NameExpressionSyntax { Name: { } name } => _emittingCallSpellings.Contains(name),
        QualifiedNameExpressionSyntax q when q.Parts.Count >= 2 =>
            _emittingCallSpellings.Contains(string.Join(".", q.Parts)),
        _ => false,
    };

    public bool CallEmits(SyntaxNode target) =>
        SyntaxView.Of(target) is { } view && CallEmits(view);

    internal bool CallEmits(string key) => _emittingCallSpellings.Contains(key);

    internal bool FunctionEmits(string module, string name) => _emittingFunctions.Contains((module, name));

    internal bool TakesAReceiver(string name) => _receiverCallees.Contains(name);

    internal bool NamesAFunction(IReadOnlyList<string> parts) =>
        parts is { Count: > 0 }
        && _callSpellings.Contains(parts.Count == 1 ? parts[0] : string.Join(".", parts));

    internal bool NamesAFunction(QualifiedNameExpressionSyntax target) =>
        target is not null && NamesAFunction(target.Parts);

    internal bool NamesOnlyAPrivateFunction(IReadOnlyList<string> parts) =>
        parts is { Count: > 0 }
        && _hiddenCallSpellings.Contains(parts.Count == 1 ? parts[0] : string.Join(".", parts));

    internal bool NamesOnlyAPrivateFunction(QualifiedNameExpressionSyntax target) =>
        target is not null && NamesOnlyAPrivateFunction(target.Parts);

    internal IReadOnlyList<CallParameter?>? ReceiverCallParameterSlots(MemberAccessExpressionSyntax member) =>
        member?.MemberName is not { } memberName || IntrinsicMemberCalls.IsReserved(memberName)
            ? null
            : _callParameterSlots.TryGetValue(memberName, out var slots) ? slots : null;

    public CalleeCapabilities? CallCallee(SyntaxView target) => target switch
    {
        NameExpressionSyntax { Name: { } name } when _callCapabilities.TryGetValue(name, out var bare) =>
            new CalleeCapabilities(name, bare),
        QualifiedNameExpressionSyntax q when q.Parts.Count >= 2
            && _callCapabilities.TryGetValue(string.Join(".", q.Parts), out var qualified) =>
            new CalleeCapabilities(q.Parts[q.Parts.Count - 1], qualified),
        MemberAccessExpressionSyntax { MemberName: { } memberName }
            when !IntrinsicMemberCalls.IsReserved(memberName)
                 && _emittedCalleeCapabilities.TryGetValue(memberName, out var ufcs) =>
            new CalleeCapabilities(memberName, ufcs),
        _ => null,
    };

    public CalleeCapabilities? CallCallee(SyntaxNode target) =>
        SyntaxView.Of(target) is { } view ? CallCallee(view) : null;

    /// <summary>The function <paramref name="call"/> applies and the capabilities it requires. A receiver call such as
    /// <c>N.Read()</c> applies the function the typing resolves, whatever function its dotted spelling would name.</summary>
    internal CalleeCapabilities? CalleeOf(CallExpressionSyntax call) =>
        ReceiverCallOf(call) is { } receiverCall
            ? FunctionOf(receiverCall.Function) is { Name: { } name } function
                ? new CalleeCapabilities(name,
                    function.FunctionKind == FunctionKind.Contextual ? function.Capabilities : Array.Empty<string>())
                : null
            : call.Target is { } target ? CallCallee(target) : null;

    /// <summary>The declared function a receiver call such as <c>n.Risky()</c> applies. Null while the typing pass
    /// runs, and for any other call.</summary>
    internal ReceiverCall? ReceiverCallOf(CallExpressionSyntax call) =>
        call.Target is MemberAccessExpressionSyntax or QualifiedNameExpressionSyntax { Parts.Count: >= 2 }
        && !IsTyping
        && Facts.ReceiverFunctionOf(call) is { } function
            ? new ReceiverCall(function)
            : null;

    /// <summary>The declaration of <paramref name="function"/> in the module that declares it.</summary>
    internal FunctionDeclarationSyntax? FunctionOf(Symbol.Declaration function) =>
        ModuleNamed(function.Module) is { } module
            ? DeclarationsOf(module).OfType<FunctionDeclarationSyntax>()
                .FirstOrDefault(declared => string.Equals(declared.Name, function.Name, StringComparison.Ordinal))
            : null;

    private static (Dictionary<string, IReadOnlyList<CallParameter?>> Slots,
                    Dictionary<string, IReadOnlyList<CallParameter?>> DeclaredSlots,
                    Dictionary<string, IReadOnlyList<string>> Capabilities,
                    HashSet<string> Spellings,
                    HashSet<string> HiddenSpellings)
        BuildCallSignatures(ParsedModule module, Dictionary<string, ParsedModule> byName)
    {
        var spellings = new HashSet<string>(StringComparer.Ordinal);
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        var slots = new Dictionary<string, IReadOnlyList<CallParameter?>>(StringComparer.Ordinal);
        var poisoned = new HashSet<string>(StringComparer.Ordinal);
        // Every slot as declared, drifted names kept (#1208).
        var declaredSlots = new Dictionary<string, IReadOnlyList<CallParameter?>>(StringComparer.Ordinal);
        var declaredPoisoned = new HashSet<string>(StringComparer.Ordinal);
        var capabilities = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var poisonedCapabilities = new HashSet<string>(StringComparer.Ordinal);

        static CallParameter?[] DeclaredOf(FunctionDeclarationSyntax fn)
        {
            var list = new CallParameter?[fn.Params.Count];
            for (var i = 0; i < list.Length; i++)
                list[i] = CallParameter.Of(fn.Params[i]);
            return list;
        }

        IReadOnlyList<CallParameter?> PreservedSlots(FunctionDeclarationSyntax fn, ParsedModule declaringModule, IReadOnlyList<CallParameter?> declared)
        {
            if (ReferenceEquals(declaringModule, module)) return declared;
            var kept = new List<CallParameter?>(declared.Count);
            foreach (var p in declared)
            {
                var agrees = p is not null && VariantDomains.SameTypeOwner(declaringModule, module, p.Type.Head, byName);
                kept.Add(agrees ? p : null);
            }
            return kept;
        }

        void OfferPrepared(string key, IReadOnlyList<CallParameter?> declared, IReadOnlyList<CallParameter?> offered, IReadOnlyList<string> offeredCapabilities)
        {
            spellings.Add(key);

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
                if (!SameSignature(seenDeclared, declared))
                    declaredPoisoned.Add(key);
            }
            else
            {
                declaredSlots[key] = declared;
            }

            if (slots.TryGetValue(key, out var seen))
            {
                if (!SameSignature(seen, offered))
                    poisoned.Add(key);
                return;
            }
            slots[key] = offered;
        }

        foreach (var fn in DeclarationsOf(module).OfType<FunctionDeclarationSyntax>())
        {
            if (fn.Name is not { } fnName) continue;
            var declared = DeclaredOf(fn);
            var offeredCapabilities = fn.FunctionKind == FunctionKind.Contextual
                ? fn.Capabilities
                : Array.Empty<string>();
            OfferPrepared(fnName, declared, declared, offeredCapabilities);
            OfferPrepared(module.Name + "." + fnName, declared, declared, offeredCapabilities);
        }

        foreach (var import in ImportsOf(module))
        {
            if (import.ModulePath is not { } path
                || !byName.TryGetValue(path, out var source)
                || ReferenceEquals(source, module))
            {
                continue;
            }
            var qualifiers = ImportBindings.QualifiersOf(import);
            foreach (var fn in DeclarationsOf(source).OfType<FunctionDeclarationSyntax>())
            {
                if (fn.Name is not { } fnName) continue;
                if (ImportBindings.Hides(import, fn))
                {
                    hidden.Add(fnName);
                    foreach (var qualifier in qualifiers)
                        hidden.Add(qualifier + "." + fnName);
                }
                if (!ImportBindings.Brings(import, fn))
                    continue;
                var declared = DeclaredOf(fn);
                var offered = PreservedSlots(fn, source, declared);
                var offeredCapabilities = fn.FunctionKind == FunctionKind.Contextual
                    ? fn.Capabilities
                    : Array.Empty<string>();
                OfferPrepared(fnName, declared, offered, offeredCapabilities);
                foreach (var qualifier in qualifiers)
                    OfferPrepared(qualifier + "." + fnName, declared, offered, offeredCapabilities);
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

    private static bool SameSignature(IReadOnlyList<CallParameter?> a, IReadOnlyList<CallParameter?> b)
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
        ParsedModule module, Dictionary<string, ParsedModule> byName, IReadOnlyList<ParsedModule> allModules,
        SharedSetContext? shared = null)
    {
        if (shared is not null && !shared.HasAnyDirectFunctionEmits)
            return (EmptyStringSet, EmptyModuleFunctionSet);

        IReadOnlyDictionary<string, string> EmitsOf(ParsedModule target) =>
            shared is not null
                ? shared.EmitsFor(target)
                : IntentInferrer.InferEmits(target, allModules, byName);

        var ownEmits = EmitsOf(module);
        HashSet<string>? emitting = null;
        HashSet<(string Module, string Name)>? functions = null;
        if (ownEmits.Count > 0)
        {
            foreach (var fn in DeclarationsOf(module).OfType<FunctionDeclarationSyntax>())
            {
                if (fn.Name is { } fnName && ownEmits.ContainsKey(fnName))
                {
                    emitting ??= new HashSet<string>(StringComparer.Ordinal);
                    functions ??= new HashSet<(string Module, string Name)>();
                    emitting.Add(fnName);
                    functions.Add((module.Name, fnName));
                }
            }
        }

        foreach (var import in ImportsOf(module))
        {
            if (import.ModulePath is not { } path
                || !byName.TryGetValue(path, out var source)
                || ReferenceEquals(source, module))
            {
                continue;
            }
            var sourceEmits = EmitsOf(source);
            if (sourceEmits.Count == 0)
                continue;
            foreach (var fn in DeclarationsOf(source).OfType<FunctionDeclarationSyntax>())
            {
                if (fn.Name is not { } fnName) continue;
                if (!ImportBindings.Brings(import, fn))
                    continue;
                if (!sourceEmits.ContainsKey(fnName))
                    continue;
                emitting ??= new HashSet<string>(StringComparer.Ordinal);
                functions ??= new HashSet<(string Module, string Name)>();
                emitting.Add(fnName);
                functions.Add((source.Name, fnName));
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    emitting.Add(qualifier + "." + fnName);
            }
        }

        return (emitting ?? EmptyStringSet, functions ?? EmptyModuleFunctionSet);
    }

    private static (Dictionary<string, WrittenType> Kept, Dictionary<string, WrittenType> Declared) BuildCallReturnTypes(
        ParsedModule module, Dictionary<string, ParsedModule> byName, IReadOnlyList<ParsedModule> allModules)
    {
        var returns = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
        var poisoned = new HashSet<string>(StringComparer.Ordinal);
        var drifted = new HashSet<string>(StringComparer.Ordinal);

        bool IdentityPreserved(TypeReferenceSyntax type, ParsedModule declaringModule)
        {
            if (!ReferenceEquals(declaringModule, module))
            {
                if (type.Name is not { } name || !VariantDomains.SameTypeOwner(declaringModule, module, name, byName))
                    return false;
            }
            return type.TypeArgs.All(argument => IdentityPreserved(argument, declaringModule));
        }

        void OfferPreparedReturn(string key, WrittenType written, bool preserved, bool returnsResult)
        {
            if (!preserved)
                drifted.Add(key);
            if (returnsResult)
            {
                poisoned.Add(key);
                return;
            }
            if (returns.TryGetValue(key, out var seen))
            {
                if (!SameDeclaredType(seen, written))
                    poisoned.Add(key);
                return;
            }
            returns[key] = written;
        }

        foreach (var fn in DeclarationsOf(module).OfType<FunctionDeclarationSyntax>())
            if (fn.Name is { } fnName && fn.ReturnType is { } returnType)
                OfferPreparedReturn(fnName, WrittenType.Of(returnType), preserved: true, ExternContracts.ReturnsResult(fn));

        foreach (var import in ImportsOf(module))
        {
            if (import.ModulePath is not { } path
                || !byName.TryGetValue(path, out var source)
                || ReferenceEquals(source, module))
            {
                continue;
            }
            var qualifiers = ImportBindings.QualifiersOf(import);
            foreach (var fn in DeclarationsOf(source).OfType<FunctionDeclarationSyntax>())
            {
                if (fn.Name is not { } fnName || fn.ReturnType is not { } returnType) continue;
                if (!ImportBindings.Brings(import, fn))
                    continue;
                var preserved = IdentityPreserved(returnType, source);
                var returnsResult = ExternContracts.ReturnsResult(fn);
                var written = WrittenType.Of(returnType);
                OfferPreparedReturn(fnName, written, preserved, returnsResult);
                foreach (var qualifier in qualifiers)
                    OfferPreparedReturn(qualifier + "." + fnName, written, preserved, returnsResult);
            }
        }

        foreach (var key in poisoned)
            returns.Remove(key);
        var kept = new Dictionary<string, WrittenType>(returns, StringComparer.Ordinal);
        foreach (var key in drifted)
            kept.Remove(key);
        return (kept, returns);
    }

    private static string RenderTypeRef(WrittenType type) =>
        type.Arguments.Count == 0
            ? type.Head
            : type.Head + "<" + string.Join(",", type.Arguments.Select(RenderTypeRef)) + ">";

    private static string RenderTypeRef(TypeReferenceSyntax type) =>
        type.TypeArgs.Count == 0
            ? type.Name ?? ""
            : (type.Name ?? "") + "<" + string.Join(",", type.TypeArgs.Select(RenderTypeRef)) + ">";

    private static bool SameDeclaredType(WrittenType a, WrittenType b) =>
        string.Equals(RenderTypeRef(a), RenderTypeRef(b), StringComparison.Ordinal);

    private Dictionary<string, IReadOnlyList<CallParameter?>> _declaredCallParameters =
        new Dictionary<string, IReadOnlyList<CallParameter?>>(StringComparer.Ordinal);

    private Dictionary<string, WrittenType> _declaredCallReturnTypes =
        new Dictionary<string, WrittenType>(StringComparer.Ordinal);

    internal IReadOnlyList<CallParameter?>? DeclaredCallParameters(string key) =>
        _declaredCallParameters.TryGetValue(key, out var parameters) ? parameters : null;

    internal IReadOnlyList<CallParameter?>? DeclaredCallParameters(IReadOnlyList<string> parts) => parts.Count switch
    {
        1 => DeclaredCallParameters(parts[0]),
        >= 2 => DeclaredCallParameters(string.Join(".", parts)),
        _ => null,
    };

    internal IReadOnlyList<CallParameter?>? DeclaredCallParameters(SyntaxView target) => target switch
    {
        NameExpressionSyntax { Name: { } name } => DeclaredCallParameters(name),
        QualifiedNameExpressionSyntax q when q.Parts.Count >= 2 => DeclaredCallParameters(q.Parts),
        _ => null,
    };

    internal IReadOnlyList<CallParameter?>? DeclaredCallParameters(SyntaxNode target) =>
        SyntaxView.Of(target) is { } view ? DeclaredCallParameters(view) : null;

    internal IReadOnlyList<CallParameter?>? DeclaredReceiverCallParameters(MemberAccessExpressionSyntax member) =>
        member?.MemberName is not { } memberName || IntrinsicMemberCalls.IsReserved(memberName)
            ? null
            : _declaredCallParameters.TryGetValue(memberName, out var parameters) ? parameters : null;

    internal BoundType? DeclaredCallReturnType(SyntaxView target)
    {
        var written = target switch
        {
            NameExpressionSyntax { Name: { } name } =>
                _declaredCallReturnTypes.TryGetValue(name, out var bare) ? bare : null,
            QualifiedNameExpressionSyntax q when q.Parts.Count >= 2 =>
                _declaredCallReturnTypes.TryGetValue(string.Join(".", q.Parts), out var qualified) ? qualified : null,
            _ => null,
        };
        return written is not null ? BindType(written) : null;
    }

    internal BoundType? DeclaredCallReturnType(SyntaxNode target) =>
        SyntaxView.Of(target) is { } view ? DeclaredCallReturnType(view) : null;

    internal WrittenType? CallReturnTypeRef(string key) =>
        _callReturnTypes.TryGetValue(key, out var result) ? result : null;

    internal WrittenType? CallReturnTypeRef(IReadOnlyList<string> parts) => parts.Count switch
    {
        1 => CallReturnTypeRef(parts[0]),
        >= 2 => CallReturnTypeRef(string.Join(".", parts)),
        _ => null,
    };

    public WrittenType? CallReturnTypeRef(SyntaxView target) => target switch
    {
        NameExpressionSyntax { Name: { } name } => CallReturnTypeRef(name),
        QualifiedNameExpressionSyntax q when q.Parts.Count >= 2 => CallReturnTypeRef(q.Parts),
        _ => null,
    };

    public WrittenType? CallReturnTypeRef(SyntaxNode target) =>
        SyntaxView.Of(target) is { } view ? CallReturnTypeRef(view) : null;

    public BoundType? UfcsCallResultType(
        MemberAccessExpressionSyntax target,
        int explicitArgumentCount,
        BoundType receiver,
        SourceLocation location) =>
        target.MemberName is { } memberName
            ? UfcsCallResultType(memberName, explicitArgumentCount, receiver, location)
            : null;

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
    private CallParameter? DeclaredReceiverSlot(string name, int arity) =>
        _declaredCallParameters.TryGetValue(name, out var declared) && declared.Count == arity ? declared[0] : null;

    public string? CallReturnTypeName(SyntaxView target) =>
        CallReturnTypeRef(target) is { Arguments.Count: 0 } type ? type.Head : null;

    public string? CallReturnTypeName(SyntaxNode target) =>
        SyntaxView.Of(target) is { } view ? CallReturnTypeName(view) : null;

    /// <summary>The number of alias layers between <paramref name="type"/> and the <c>String</c> it rests on; null when
    /// it rests on no <c>String</c>.</summary>
    internal int? StringAliasHops(Hir.BoundTypeRef type) =>
        type.WrittenSyntax is { } written ? StringAliasHops(written) : StringAliasHops(type.WrittenType);

    /// <summary>The type <paramref name="type"/> names: the type the binder gave it, else the type its written node names
    /// where it is written.</summary>
    internal BoundType? TypeNamedBy(Hir.BoundTypeRef type) =>
        type.Type ?? (type.WrittenSyntax is { } written ? BindType(written) : BindType(type.WrittenType));

    /// <summary>The type of each parameter of <paramref name="function"/>, in order, bound where it is written.</summary>
    internal IReadOnlyList<BoundType?> ParameterTypesOf(DeclaredFunction function) =>
        [.. function.Declaration.Params.Select(parameter => parameter.Type is { } t ? BindType(t) : null)];

    /// <summary>The fields of the case <paramref name="caseName"/> of the union or error <paramref name="declaration"/>, in
    /// declaration order, each with the type its written type binds to; null when it has no such case.</summary>
    internal IReadOnlyList<(string Name, BoundType? Type)>? CaseFieldsOf(BoundTypeDeclaration declaration, string caseName) =>
        (declaration.Declaration switch
        {
            UnionDeclarationSyntax union => union.Variants,
            ErrorDeclarationSyntax error => error.Variants,
            _ => null,
        })?.FirstOrDefault(variant => string.Equals(variant.Name, caseName, StringComparison.Ordinal)) is { } found
            ? [.. found.Fields.Select(field => (field.Name ?? "", field.Type is { } t ? BindType(t) : null))]
            : null;

    /// <summary>The type each type case of the union <paramref name="declaration"/> binds to, in declaration order; empty
    /// for any other declaration.</summary>
    internal IReadOnlyList<BoundType?> TypeCaseTypesOf(BoundTypeDeclaration declaration) =>
        declaration.Declaration is UnionDeclarationSyntax union ? [.. union.TypeCases.Select(BindType)] : [];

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
        trait is not null && DeclarationOf(trait) is { Declaration: TraitDeclarationSyntax declared, Module: var module }
            ? declared.Fields
                .Where(field => field.Name is not null && field.Type is not null)
                .ToDictionary(
                    field => field.Name!,
                    field => new Hir.BoundTypeRef(field.Type!.Node, BindTypeIn(field.Type!, module.Name)))
            : null;

    internal int? StringAliasHops(TypeReferenceSyntax type) =>
        BindType(type) is { } bound
        && ResolveBaseType(bound) is { Base.Identity: BoundTypeIdentity.BuiltIn { Name: "String" } } resolved
            ? resolved.AliasHops
            : null;

    internal int? StringAliasHops(WrittenType type) =>
        type.Syntax is { } syntax
            ? StringAliasHops(syntax)
            : BindType(type) is { } bound
              && ResolveBaseType(bound) is { Base.Identity: BoundTypeIdentity.BuiltIn { Name: "String" } } resolved
                ? resolved.AliasHops
                : null;

    internal BoundTypeIdentity.Declared? VisibleTypeIdentity(TypeReferenceSyntax type) =>
        VisibleTypeHead(type)?.Identity as BoundTypeIdentity.Declared;

    internal BoundTypeIdentity.Declared? VisibleTypeIdentity(WrittenType type) =>
        VisibleTypeHead(type)?.Identity as BoundTypeIdentity.Declared;

    internal BoundTypeIdentity.Declared? VisibleTypeIdentity(Hir.BoundTypeRef type) =>
        type.WrittenSyntax is { } written ? VisibleTypeIdentity(written) : VisibleTypeIdentity(type.WrittenType);

    internal BoundType? VisibleTypeHead(Hir.BoundTypeRef type) =>
        type.WrittenSyntax is { } written ? VisibleTypeHead(written) : VisibleTypeHead(type.WrittenType);

    /// <summary>The declared type the bare name <paramref name="name"/> names where it is written at
    /// <paramref name="at"/>, or anywhere in the module when null.</summary>
    internal BoundType? VisibleTypeHead(string name, SourceLocation? at = null) =>
        VisibleTypeHead(name, at ?? NoLocation, _module);

    internal BoundType? VisibleTypeHead(TypeReferenceSyntax type)
    {
        if (_typeParameters.ContainsKey(type.Node) || type.Name is not { } name) return null;
        var resolved = name.IndexOf('.') >= 0
            ? ImportQualifiedType(name, type.Location)
            : type.TypeArgs.Count == 0
                ? BindType(type, ScopeOf(type))
                : BindType(TypeName.Simple(name), type.Location, ScopeOf(type));
        return resolved is { Identity: BoundTypeIdentity.Declared } bound
            && BoundTypeOrigins.IsVisible(bound) ? bound : null;
    }

    internal BoundType? VisibleTypeHead(WrittenType type) =>
        type.Syntax is { } syntax
            ? VisibleTypeHead(syntax)
            : VisibleTypeHead(type.Head, type.Location, _module);

    private BoundType? VisibleTypeHead(string name, SourceLocation location, ParsedModule scope)
    {
        var resolved = name.IndexOf('.') >= 0
            ? ImportQualifiedType(name, location)
            : BindType(TypeName.Simple(name), location, scope);
        return resolved is { Identity: BoundTypeIdentity.Declared } bound
            && BoundTypeOrigins.IsVisible(bound) ? bound : null;
    }

    /// <summary>The case <paramref name="written"/> names as the head of an expected event or rejection, such as
    /// <c>Ledger.Posted</c>, or the member alone in an expected rejection, whose payload the braces' <c>is { … }</c>
    /// items read; null for any other name.</summary>
    internal BoundType? PayloadCaseType(TypeReferenceSyntax written)
    {
        if (written.Name is not { } name)
            return null;
        var dot = name.LastIndexOf('.');
        var owner = dot > 0
            ? VisibleTypeHead(name.Substring(0, dot), written.Location, ScopeOf(written))
            : BareRejectionChannel(written) ?? BareEventUnion(written, name);
        return owner is not null
            && CaseTypeOf(owner, name.Substring(dot + 1), VariantInjectionScope()) is { Identity: BoundTypeIdentity.Case } @case
                ? @case
                : null;
    }

    /// <summary>The one union of this module that declares the case an expected event names alone, as a bare case
    /// resolves elsewhere; null when no union or more than one declares it.</summary>
    private BoundType? BareEventUnion(TypeReferenceSyntax written, string name)
    {
        var inEmits = false;
        for (var node = written.Node.Parent?.Parent; node is not null && !inEmits; node = node.Parent)
            inEmits = node.Kind == SyntaxKind.EmitsClause;
        if (!inEmits
            || VariantDomains.BuildIndex([_module], _module).CaseCandidates(name) is not { Domains: [{ IsError: false } union] })
            return null;
        return BindTypeNamedIn(union.Name, union.DeclaringModule);
    }

    /// <summary>The error that the member alone in an expected rejection of a function's row names: the function's
    /// rejection channel resolves it (§6.1.3).</summary>
    private BoundType? BareRejectionChannel(TypeReferenceSyntax written)
    {
        if (written.Node.Parent is not { } construct
            || construct.Parent?.Kind != SyntaxKind.RejectsExpectation
            || RejectionForms.Resolve(construct) is not { Owner: null } rejection)
            return null;
        VerifyRowSyntax? row = null;
        for (var node = construct.Parent; node is not null; node = node.Parent)
        {
            switch (SyntaxView.Of(node))
            {
                case VerifyRowSyntax verifyRow:
                    row ??= verifyRow;
                    break;
                case FunctionDeclarationSyntax function:
                    return RejectionHeads.Judge(rejection, RejectionChannels.Of(function, RejectionDomains), RejectionScope)
                        is { Verdict: HeadVerdict.Resolved, Kind.Group: { IsAliasRejection: false } group }
                        ? BindTypeNamedIn(group.Name, group.DeclaringModule)
                        : null;
                // A row of facts rejects into the channel of the group that folds its facts, apart from the commands.
                case TransitionsBlockSyntax block when row is not null && TransitionFacts.SequenceOf(row) is { } sequence:
                    return TransitionFacts.GroupOf(block, sequence, this, TransitionFacts.UnionsIn(this)) is { } folding
                        ? WrittenErrorDeclaring(rejection.Variant, TransitionRejections.FactPayloads(folding), lent: null)
                        : null;
                case TransitionsBlockSyntax block:
                    return WrittenErrorDeclaring(
                        rejection.Variant, TransitionRejections.RejectionPayloads(block), TransitionRejections.LentError(block, this));
            }
        }
        return null;
    }

    /// <summary>The one error that declares <paramref name="member"/> among those a block's checks name by their
    /// written owner, and the error it lends. A check that rejects with a value names its error only once the block is
    /// typed, so it does not count here.</summary>
    private BoundType? WrittenErrorDeclaring(string member, IEnumerable<SyntaxView> payloads, VariantDomain? lent)
    {
        var errors = new List<VariantDomain>();
        foreach (var error in payloads
                     .Select(payload => RejectionForms.Resolve(payload) is { Owner: not null } form
                         ? RejectionForms.WrittenOwner(form, RejectionScope)
                         : null)
                     .Append(lent))
        {
            if (error is { IsAliasRejection: false } && error.Declares(member) && !errors.Any(known => known.SameAs(error)))
                errors.Add(error);
        }
        return errors is [var only] ? BindTypeNamedIn(only.Name, only.DeclaringModule) : null;
    }

    /// <summary>The type a predicate subject names: a declared type, or the case of an expected payload.</summary>
    internal BoundType? BindPredicateSubject(WrittenType subject) =>
        BindType(subject) ?? (subject.Syntax is { } syntax ? PayloadCaseType(syntax) : null);

    public BoundType? BindType(TypeReferenceSyntax type) =>
        _boundTypes.TryGetValue(type.Node, out var bound)
            ? bound
            : BindType(type, ScopeOf(type));

    public BoundType? BindType(WrittenType type)
    {
        if (type.Syntax is { } syntax)
        {
            var bound = BindType(syntax);
            return bound is not null && type.Location != syntax.Location ? Relocate(bound, type.Location) : bound;
        }
        return BindType(type.Name, type.Location, _module);
    }

    internal BoundType? BindType(TypeName name, SourceLocation? location = null) =>
        BindType(name, location ?? NoLocation, _module);

    internal BoundType? BindType(string name, IReadOnlyList<TypeReferenceSyntax> typeArgs, SourceLocation location) =>
        BindType(name, typeArgs, location, _module);

    internal BoundType? BindType(string name, IReadOnlyList<WrittenType> typeArgs, SourceLocation location) =>
        BindType(name, typeArgs, location, _module);

    internal BoundType? BindType(ExampleType type) =>
        type.Written is { } written ? BindType(written) : BindType(type.Name, type.Location, _module);

    private BoundType? BindType(ExampleType type, ParsedModule scope) =>
        type.Written is { } written ? BindType(written, scope) : BindType(type.Name, type.Location, scope);

    public BoundType? ConstructType(TypeReferenceSyntax written)
    {
        if (written.Name is not { } name) return null;
        var parts = name.Split('.');
        if (parts.Length == 1)
            return BindType(written);
        if (LocalConstructVariant(parts) is not null)
            return null;
        return ImportQualifiedType(written);
    }

    public BoundType? ConstructType(WrittenType written)
    {
        if (written.Syntax is { } syntax)
        {
            var bound = ConstructType(syntax);
            return bound is not null && written.Location != syntax.Location ? Relocate(bound, written.Location) : bound;
        }
        return ConstructType(written.Name, written.Location);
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

    internal BoundType? ImportQualifiedType(TypeReferenceSyntax written)
    {
        if (written.Name is not { } name) return null;
        var parts = name.Split('.');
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

    internal BoundType? ImportQualifiedType(WrittenType written) =>
        written.Syntax is { } syntax
            ? ImportQualifiedType(syntax)
            : ImportQualifiedType(written.Name, written.Location);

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
    /// a field's type takes <see cref="ConstructFieldSlots(TypeReferenceSyntax)"/>, which gives the type the construct's type arguments
    /// instantiate.</summary>
    public IReadOnlyList<VariantField>? ConstructFields(TypeReferenceSyntax written) =>
        ConstructFieldSlots(written)?.Select(slot => slot.Field).ToList();

    public IReadOnlyList<VariantField>? ConstructFields(WrittenType written) =>
        ConstructFieldSlots(written)?.Select(slot => slot.Field).ToList();

    /// <summary>The names of the fields a construct of <paramref name="type"/> assigns, as
    /// <see cref="ConstructFields(TypeReferenceSyntax)"/> lists them for its spelling.</summary>
    public IEnumerable<string>? ConstructFieldNames(BoundType type)
    {
        if (LocalConstructVariant(type.Name.Head.Split('.')) is { } variant)
            return variant.Fields.Select(field => field.Name);
        return DeclarationOf(type)?.Declaration is RecordDeclarationSyntax record
            ? record.Fields.Select(field => field.Name ?? "")
            : null;
    }

    /// <summary>The fields a construct spelled <paramref name="written"/> assigns, each with the type its slot
    /// has: the field's written type, or the member type the construct's type arguments instantiate.</summary>
    public IReadOnlyList<(VariantField Field, Binding.ScopeType Type)>? ConstructFieldSlots(TypeReferenceSyntax written) =>
        ConstructFieldSlots(WrittenType.Of(written));

    public IReadOnlyList<(VariantField Field, Binding.ScopeType Type)>? ConstructFieldSlots(WrittenType written)
    {
        var parts = written.Head.Split('.');
        if (LocalConstructVariant(parts) is { } variant)
            return [.. variant.Fields.Select(field => (field, Binding.ScopeType.Of(field.Type)))];
        if (ConstructType(written) is not { } bound)
            return null;
        if (DeclarationOf(bound)?.Declaration is not RecordDeclarationSyntax record)
            return null;
        // The written node stands for the field while it binds to the instance itself.
        return record.Fields.Select(field =>
        {
            var variantField = VariantField.Of(field);
            var slot = field.Name is { } fieldName && MemberTypeOf(bound, fieldName) is { } member
                && !(field.Type is { } fieldType && BindType(fieldType) is { } declared && SameType(member, declared))
                    ? Binding.ScopeType.Of(member)
                    : Binding.ScopeType.Of(variantField.Type);
            return (variantField, slot);
        }).ToList();
    }

    private VariantCase? LocalConstructVariant(string[] parts)
    {
        if (parts.Length != 2)
            return null;
        return VariantDomains.BuildIndex([_module], _module)
            .DomainOf(parts[0])?
            .Variant(parts[1]);
    }

    private readonly ConcurrentDictionary<SyntaxNode, BoundType> _foldSlots =
        new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);

    internal void PublishFoldSlot(SyntaxNode fold, BoundType slot) => _foldSlots[fold] = slot;

    internal void PublishFoldSlot(SyntaxView fold, BoundType slot) => _foldSlots[fold.Node] = slot;

    internal BoundType? FoldSlotOf(SyntaxNode fold) => _foldSlots.TryGetValue(fold, out var slot) ? slot : null;

    internal BoundType? FoldSlotOf(SyntaxView fold) => FoldSlotOf(fold.Node);

    private readonly ConcurrentDictionary<SyntaxNode, byte> _foldStepItems =
        new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);

    internal void PublishFoldStepItem(SyntaxNode item) => _foldStepItems[item] = 0;

    internal void PublishFoldStepItem(SyntaxView item) => _foldStepItems[item.Node] = 0;

    internal bool IsFoldStepItem(SyntaxNode item) => _foldStepItems.ContainsKey(item);

    internal bool IsFoldStepItem(SyntaxView item) => _foldStepItems.ContainsKey(item.Node);

    internal (string Module, string Name, IReadOnlyList<string> Parameters)? GenericUnionOf(BoundType union) =>
        ResolveBaseType(union)?.Base is { } resolved
        && DeclarationOf(resolved) is { Declaration: UnionDeclarationSyntax { TypeParams.Count: > 0, Name: { } name } declaration, Module: var module }
            ? (module.Name, name, declaration.TypeParams)
            : null;

    internal BoundType Instantiated(BoundType type, BoundType instance)
    {
        if (GenericUnionOf(instance) is not { } generic
            || ResolveBaseType(instance)?.Base is not { } resolved
            || resolved.TypeArguments.Count != generic.Parameters.Count)
            return type;
        var (module, name, parameters) = generic;
        return SubstituteTypeParameters(type, module, name, TypeSubstitutions(parameters, resolved));
    }

    internal static Dictionary<string, BoundType> TypeSubstitutions(IReadOnlyList<string> parameters, BoundType instance)
    {
        // Keep the first binding while analysis reports a duplicate parameter at its declaration.
        var substitutions = new Dictionary<string, BoundType>(parameters.Count, StringComparer.Ordinal);
        for (var i = 0; i < parameters.Count && i < instance.TypeArguments.Count; i++)
            if (!substitutions.ContainsKey(parameters[i]))
                substitutions.Add(parameters[i], instance.TypeArguments[i]);
        return substitutions;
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

        var declaration = DeclarationsOf(module).FirstOrDefault(candidate =>
            string.Equals(DeclaredTypeName(candidate), declared.Name, StringComparison.Ordinal));
        return declaration switch
        {
            TypeAliasDeclarationSyntax => new BoundTypeDeclaration(module, declaration, 0),
            RecordDeclarationSyntax record => new BoundTypeDeclaration(module, declaration, record.TypeParams.Count),
            UnionDeclarationSyntax union => new BoundTypeDeclaration(module, declaration, union.TypeParams.Count),
            EnumDeclarationSyntax => new BoundTypeDeclaration(module, declaration, 0),
            TraitDeclarationSyntax => new BoundTypeDeclaration(module, declaration, 0),
            ErrorDeclarationSyntax => new BoundTypeDeclaration(module, declaration, 0),
            _ => null,
        };
    }

    internal List<string> ShapesDeclaring(IReadOnlyCollection<string> fields)
    {
        var found = new List<string>();
        void Add(ParsedModule owner, string? qualifier, IReadOnlyList<string> listed)
        {
            foreach (var declaration in DeclarationsOf(owner))
            {
                if (declaration is not RecordDeclarationSyntax { Name: { } name } record)
                    continue;
                if (listed.Count > 0 && !listed.Contains(name)
                    || !fields.All(field => record.Fields.Any(candidate => candidate.Name == field)))
                {
                    continue;
                }
                var spelled = qualifier is null ? name : $"{qualifier}.{name}";
                if (!found.Contains(spelled)) found.Add(spelled);
            }
        }
        Add(_module, null, []);
        foreach (var import in ImportsOf(_module))
            if (import.ModulePath is { } path
                && _moduleLookup.TryGetValue(path, out var imported)
                && !ReferenceEquals(imported, _module))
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
        RecordDeclarationSyntax record => [.. record.Fields.Select(field => field.Name ?? "")],
        TraitDeclarationSyntax trait => [.. trait.Fields.Select(field => field.Name ?? "")],
        _ => [],
    };

    public IReadOnlyList<BoundTypeDeclaration> AliasDeclarationsOf(TypeReferenceSyntax type) =>
        BindType(type) is { } bound ? AliasDeclarationsOf(bound) : Array.Empty<BoundTypeDeclaration>();

    public IReadOnlyList<BoundTypeDeclaration> AliasDeclarationsOf(WrittenType type) =>
        BindType(type) is { } bound ? AliasDeclarationsOf(bound) : Array.Empty<BoundTypeDeclaration>();

    public IReadOnlyList<BoundTypeDeclaration> AliasDeclarationsOf(BoundType type)
    {
        var resolved = ResolveBaseType(type);
        if (resolved is null) return Array.Empty<BoundTypeDeclaration>();

        var aliases = new List<BoundTypeDeclaration>();
        foreach (var hop in resolved.AliasPath)
        {
            if (DeclarationOf(hop) is { Declaration: TypeAliasDeclarationSyntax } declaration)
                aliases.Add(declaration);
        }
        return aliases;
    }

    public IReadOnlyList<CheckClauseSyntax> AliasChecksOf(BoundType type)
    {
        if (ResolveBaseType(type) is not { } resolved)
            return Array.Empty<CheckClauseSyntax>();
        var checks = new List<CheckClauseSyntax>();
        foreach (var hop in resolved.AliasPath)
            if (DeclarationOf(hop)?.Declaration is TypeAliasDeclarationSyntax alias)
                checks.AddRange(alias.Checks);
        return checks;
    }

    public IReadOnlyList<CheckClauseSyntax> AliasChecksOf(TypeReferenceSyntax type)
    {
        try
        {
            return BindType(type) is { } bound ? AliasChecksOf(bound) : Array.Empty<CheckClauseSyntax>();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Array.Empty<CheckClauseSyntax>();
        }
    }

    public IReadOnlyList<CheckClauseSyntax> AliasChecksOf(WrittenType type)
    {
        try
        {
            return BindType(type) is { } bound ? AliasChecksOf(bound) : Array.Empty<CheckClauseSyntax>();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Array.Empty<CheckClauseSyntax>();
        }
    }

    private Dictionary<SyntaxNode, ParsedModule>? _foreignCheckNodes;

    internal ParsedModule? ForeignCheckOwner(SyntaxNode node)
    {
        var map = Volatile.Read(ref _foreignCheckNodes);
        if (map is null)
        {
            var nodes = new Dictionary<SyntaxNode, ParsedModule>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
            void Collect(SyntaxNode at, ParsedModule owner)
            {
                if (nodes.ContainsKey(at))
                    return;
                nodes[at] = owner;
                foreach (var child in at.ChildNodes())
                    Collect(child, owner);
            }
            foreach (var module in BuiltOver.Concat(VisibleModules))
            {
                if (string.Equals(module.Name, _module.Name, StringComparison.Ordinal))
                    continue;
                foreach (var declaration in DeclarationsOf(module))
                {
                    var checks = declaration switch
                    {
                        TypeAliasDeclarationSyntax alias => alias.Checks,
                        RecordDeclarationSyntax record => record.Checks,
                        _ => [],
                    };
                    foreach (var check in checks)
                        Collect(check.Node, module);
                }
            }
            map = Interlocked.CompareExchange(ref _foreignCheckNodes, nodes, null) ?? nodes;
        }
        return map.TryGetValue(node, out var found) ? found : null;
    }

    internal ParsedModule? ForeignCheckOwner(SyntaxView node) => ForeignCheckOwner(node.Node);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<ParsedModule, ModuleAnalysis> _foreignAnalyses =
        new(RejectionSites.ReferenceComparer<ParsedModule>.Instance);

    internal ModuleAnalysis AnalysisOwning(SyntaxNode node) =>
        ForeignCheckOwner(node) is { } owner
            ? InModule(owner)
            : this;

    internal ModuleAnalysis AnalysisOwning(SyntaxView node) => AnalysisOwning(node.Node);

    internal ModuleAnalysisSet? OwnerSet { get; set; }

    internal ModuleAnalysis InModule(ParsedModule module) =>
        ReferenceEquals(module, Module)
            ? this
            : HeadReadWhole is null && OwnerSet is { } ownerSet
                ? (ReadsShadowedSubjectsByName
                    ? ownerSet.GetOrAddPropertyClaimAnalysis(module)
                    : ownerSet.TryFor(module) is { } sibling
                        ? sibling
                        : _foreignAnalyses.GetOrAdd(module, owner =>
                            ownerSet.SharedContext is { } shared
                                ? BuildShared(owner, shared)
                                : Build(owner, BuiltOver)))
                : _foreignAnalyses.GetOrAdd(module, owner => Build(owner, BuiltOver));

    internal bool NamesAliasIn(SyntaxNode target, BoundType alias, ParsedModule scope) =>
        SyntaxView.Of(target) is { } view && NamesAliasIn(view, alias, scope);

    internal bool NamesAliasIn(SyntaxView target, BoundType alias, ParsedModule scope)
    {
        var spelled = target switch
        {
            NameExpressionSyntax { Name: { } name } => name,
            QualifiedNameExpressionSyntax dotted => string.Join(".", dotted.Parts),
            _ => null,
        };
        return spelled is not null
            && BindType(TypeName.Simple(spelled), target.Location, scope) is { } there
            && SameIdentity(there, alias);
    }

    internal static bool ReadsBeyond(SyntaxView condition, IReadOnlyCollection<string> names)
    {
        var stack = new Stack<SyntaxView>();
        stack.Push(condition);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            switch (node)
            {
                case CallExpressionSyntax:
                case QualifiedNameExpressionSyntax:
                    return true;
                case NameExpressionSyntax { Name: { } idName } when !names.Contains(idName, StringComparer.Ordinal):
                    return true;
            }
            foreach (var child in SyntaxWalk.Children(node)) stack.Push(child);
        }
        return false;
    }

    internal static bool ReadsBeyond(SyntaxNode condition, IReadOnlyCollection<string> names) =>
        SyntaxView.Of(condition) is { } view && ReadsBeyond(view, names);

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
            || DeclarationOf(resolved)?.Declaration is not (UnionDeclarationSyntax or ErrorDeclarationSyntax)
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

    /// <summary><paramref name="type"/> with the union in the place of each case that a pattern named.</summary>
    internal BoundType AtItsUnion(BoundType type)
    {
        if (UnionOfCase(type) is { } union) return union;
        if (type.TypeArguments.Count == 0) return type;
        var arguments = type.TypeArguments.Select(AtItsUnion).ToList();
        return arguments.Where((argument, i) => !ReferenceEquals(argument, type.TypeArguments[i])).Any()
            ? BoundType.Made(type.Name.Head, type.Identity, arguments, type.Location)
            : type;
    }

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
            RecordDeclarationSyntax record => (record.Fields, record.TypeParams),
            TraitDeclarationSyntax trait => (trait.Fields, (IReadOnlyList<string>)Array.Empty<string>()),
            _ => (null, null),
        };
        var fieldType = fields?.FirstOrDefault(field =>
            string.Equals(field.Name, memberName, StringComparison.Ordinal))?.Type;
        if (fieldType is null || typeParameters is null) return null;
        var bound = BindType(fieldType, declaration.Module);
        if (bound is null) return null;
        if (typeParameters.Count == 0) return BoundTypeOrigins.Through(bound, resolved.Base);
        if (typeParameters.Count != resolved.Base.TypeArguments.Count) return null;
        return BoundTypeOrigins.Through(SubstituteTypeParameters(bound, declaration.Module.Name,
            declaration.Declaration is RecordDeclarationSyntax r ? r.Name ?? string.Empty : string.Empty,
            TypeSubstitutions(typeParameters, resolved.Base)), resolved.Base);
    }

    public ParsedModule? DeclaringModuleOf(BoundType type) => type.Identity switch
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
        && DeclarationOf(resolved.Base)?.Declaration is RecordDeclarationSyntax;

    public BoundType? BindPatternQualifier(SyntaxView pattern) =>
        Binding.WrittenOwners.PatternUnionOwner(pattern, this) is not { } owner
            ? null
            : BindQualifier(Binding.WrittenOwners.PatternOwnerPrefix(pattern, this), owner, pattern.Location);

    public BoundType? BindPatternQualifier(SyntaxNode pattern) =>
        SyntaxView.Of(pattern) is { } view ? BindPatternQualifier(view) : null;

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

    /// <summary>The index of the <c>Variants</c> segment through which <paramref name="parts"/> reads a case of a
    /// union or an error, or a rejection that an alias's or a record's checks declare, as the generated C# nests
    /// them; null when no segment reads one so.</summary>
    internal int? UnionHolderIndex(IReadOnlyList<string> parts)
    {
        for (var index = 1; index + 1 < parts.Count; index++)
        {
            if (!string.Equals(parts[index], "Variants", StringComparison.Ordinal)
                || NamesCaseAsWritten([.. parts.Take(index + 2)]))
                continue;
            var prefix = index > 1 ? string.Join(".", parts.Take(index - 1)) : null;
            if (BindQualifier(prefix, parts[index - 1]) is { } owner
                && (VariantDomainOf(owner, VariantInjectionScope()) is { IsEnum: false } domain
                        ? domain.Declares(parts[index + 1])
                        : DeclaresInlineRejection(owner, parts[index + 1])))
                return index;
        }
        return null;
    }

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

    internal string? ModuleAliasRemedy(SyntaxView spelled, string unionName, string variant)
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

    internal string? ModuleAliasRemedy(SyntaxNode spelled, string unionName, string variant) =>
        SyntaxView.Of(spelled) is { } view ? ModuleAliasRemedy(view, unionName, variant) : null;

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
        var checks = DeclarationsOf(declaringModule).FirstOrDefault(d => d switch
        {
            TypeAliasDeclarationSyntax alias => alias.Name == declaring.Name,
            RecordDeclarationSyntax record => record.Name == declaring.Name,
            _ => false,
        }) switch
        {
            TypeAliasDeclarationSyntax alias => alias.Checks,
            RecordDeclarationSyntax record => record.Checks,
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
                ShapeDeclarationSyntax => "shape",
                EntityDeclarationSyntax => "entity",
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

    public bool PatternQualifierNames(SyntaxView pattern, string unionName, string? declaringModule)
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
                && DeclarationOf(step) is { Declaration: TypeAliasDeclarationSyntax })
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

    public bool PatternQualifierNames(SyntaxNode pattern, string unionName, string? declaringModule) =>
        SyntaxView.Of(pattern) is { } view && PatternQualifierNames(view, unionName, declaringModule);

    public bool HandlingQualifierNames(SyntaxView pattern, string unionName, string? declaringModule)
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
        foreach (var import in ImportsOf(_module))
        {
            if (!ImportBindings.QualifiersOf(import).Contains(prefix, StringComparer.Ordinal))
                continue;
            if (reached is not null && !string.Equals(reached, import.ModulePath, StringComparison.Ordinal))
                return false;
            reached = import.ModulePath;
        }
        return string.Equals(reached, declaringModule, StringComparison.Ordinal);
    }

    public bool HandlingQualifierNames(SyntaxNode pattern, string unionName, string? declaringModule) =>
        SyntaxView.Of(pattern) is { } view && HandlingQualifierNames(view, unionName, declaringModule);

    public IReadOnlyList<BoundType>? AliasCycleThrough(TypeAliasDeclarationSyntax alias)
    {
        if (alias.Name is not { } aliasName
            || !AliasesByName.TryGetValue(aliasName, out var bound)
            || !bound.Equals(alias))
            return null;
        var head = BindType(TypeName.Simple(aliasName), alias.Location, _module);
        if (head is null) return null;
        var walk = WalkAliases(head);
        return walk is { Cycle: true, Path: { } path } && path[path.Count - 1].Identity == head.Identity
            ? path
            : null;
    }

    /// <summary>The path is null for a type that names no alias.</summary>
    private (List<BoundType>? Path, BoundType? Base, bool Cycle) WalkAliases(BoundType type)
    {
        List<BoundType>? path = null;
        HashSet<(string Module, string Name)>? seen = null;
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
            if (seen?.Add((declared.ModuleName, declared.Name)) == false) return (path, null, true);
            if (DeclaredIn<TypeAliasDeclarationSyntax>(owner, declared.Name) is not { } alias)
                return (path, current, false);
            if (alias.BaseType is not { } baseType) return (path, null, false);
            seen ??= [(declared.ModuleName, declared.Name)];
            var next = BindType(baseType, owner);
            if (next is null) return (path, null, false);
            current = BoundTypeOrigins.Through(next, current);
            path ??= [type];
            path.Add(current);
        }
    }

    private static T? DeclaredIn<T>(ParsedModule module, string name) where T : DeclarationSyntax
    {
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax) return null;
        var named = syntax.TypesNamed(name);
        for (var i = 0; i < named.Count; i++)
            if (named[i] is T match)
                return match;
        return null;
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
            var declaration = DeclarationsOf(owner).FirstOrDefault(candidate =>
                string.Equals(DeclaredTypeName(candidate), declared.Name, StringComparison.Ordinal));
            if (declaration is TypeAliasDeclarationSyntax alias)
            {
                if (alias.BaseType is not { } baseType) return false;
                var next = BindType(baseType, owner);
                if (next is null) return false;
                current = next;
                continue;
            }
            return declaration is not TraitDeclarationSyntax;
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

    /// <summary>The name <c>&lt;T&gt;</c> of a type parameter. A declaration can have the parameter's own name, so a
    /// lookup of that name can find a type that the parameter does not mean.</summary>
    internal static string ParameterTypeName(string parameter) => $"<{parameter}>";

    /// <summary>The name of the type that a member rests on. <see cref="ParameterTypeName"/> names a type parameter.</summary>
    public string? MemberBaseTypeName(string typeName, string memberName)
    {
        string? FieldBaseName(WrittenType field) => IsTypeParameter(field)
            ? ParameterTypeName(field.Head) : TypeNameHere(field, throughAliases: true);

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
        if (VariantDomains.ResolveTypeOwnership(ScopeOf(fieldType), fieldType.Head, _moduleLookup).IsContested)
            return null;
        var current = fieldType.Head;
        for (int i = 0; i < 32 && _fieldAliasBase.TryGetValue(current, out var next); i++)
            current = next;
        return current;
    }

    private Dictionary<(string Type, string Field), WrittenType> FieldTypesByIdentity()
    {
        if (Volatile.Read(ref _fieldTypesByIdentity) is { } built)
            return built;
        var index = new Dictionary<(string Type, string Field), WrittenType>();
        foreach (var module in VisibleModules.Concat(BuiltOver))
        {
            foreach (var declaration in DeclarationsOf(module))
            {
                if (declaration is not RecordDeclarationSyntax { Name: { } name } record)
                    continue;
                foreach (var member in record.Fields)
                    if (member.Name is { } memberName
                        && member.Type is { } memberType
                        && !index.ContainsKey((QualifiedTypeName(module.Name, name), memberName)))
                        index[(QualifiedTypeName(module.Name, name), memberName)] = WrittenType.Of(memberType);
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

    private Dictionary<(string Type, string Field), WrittenType>? _fieldTypesByIdentity;
    private readonly ConcurrentDictionary<(WrittenType Type, bool ThroughAliases), string?> _typeNamesHere = new();

    private static string QualifiedTypeName(string module, string name) => $"{module}.{name}";

    private string? TypeNameHere(WrittenType type, bool throughAliases)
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
            ? TypeNameHere(fieldType, throughAliases: false) ?? fieldType.Head
            : null;

    public bool IsTypeParameter(TypeReferenceSyntax type) => _typeParameters.ContainsKey(type.Node);

    public bool IsTypeParameter(WrittenType type) => type.Syntax is { } syntax && _typeParameters.ContainsKey(syntax.Node);

    public WrittenType? MemberDeclaredTypeRef(string typeName, string memberName)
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
                || !VariantDomains.ResolveTypeOwnership(ScopeOf(fieldType), fieldType.Head, _moduleLookup).IsContested)
            ? fieldType : null;
    }

    private bool HasContestedFieldType(WrittenType type, BoundType? bound) =>
        bound?.Identity is not BoundTypeIdentity.TypeParameter
        && (VariantDomains.ResolveTypeOwnership(ScopeOf(type), type.Head, _moduleLookup).IsContested
            || (bound is not null && DeclarationOf(bound)?.Declaration is TypeAliasDeclarationSyntax
                && FieldAliasBasesDisagree(_module, type.Head, accessibleOnly: true)));

    private bool FieldAliasBasesDisagree(ParsedModule scope, string name, bool accessibleOnly) =>
        VariantDomains.ResolveTypeOwnership(scope, name, _moduleLookup).IsContested
        && ImportsOf(scope).Where(i => i.TypeList.Count == 0 || i.TypeList.Contains(name))
            .Where(i => i.ModulePath is { } p && _moduleLookup.ContainsKey(p))
            .SelectMany(i => DeclarationsOf(_moduleLookup[i.ModulePath!]).OfType<TypeAliasDeclarationSyntax>())
            .Where(a => a.Name == name && (!accessibleOnly || VisibilityRules.IsImportable(a)))
            .Select(a => a.BaseType?.Name).OfType<string>().Distinct(StringComparer.Ordinal).Skip(1).Any();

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
        ImportsOf(_module).Any(import => import.Alias == spelling && import.ModulePath == declaringModule)
        && !ImportsOf(_module).Any(import => import.ModulePath == declaringModule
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
        foreach (var declaration in DeclarationsOf(declaring))
        {
            if (declaration is RecordDeclarationSyntax record && record.Name == typeName
                && record.Examples.FirstOrDefault(e => e.Name == exampleName) is { } example)
            {
                return example.Type is { } explicitType
                    ? ExampleType.Of(explicitType)
                    : ExampleType.Simple(typeName, declaration.Location);
            }
        }
        return null;
    }

    private ExampleType? ExampleTypeOf(string typeName, string exampleName) =>
        _exampleTypes.TryGetValue($"{typeName}.{exampleName}", out var type)
            && !_ambiguousAggregates.Contains(typeName)
                ? type : null;

    public IReadOnlyList<CheckClauseSyntax> MemberAliasChecks(string typeName, string memberName) =>
        MemberDeclaredTypeRef(typeName, memberName) is { } declared
            ? AliasChecksOf(declared)
            : Array.Empty<CheckClauseSyntax>();

    internal CheckedType? MemberRecordOf(string typeName, string memberName) =>
        MemberDeclaredTypeRef(typeName, memberName) is { } declared ? RecordOf(declared) : null;

    internal CheckedType? RecordOf(BoundType type) =>
        ResolvedDeclarationOf(type) is { } declared ? CheckedType.OfRecord(declared.Declaration) : null;

    internal CheckedType? RecordOf(TypeReferenceSyntax type)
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

    internal CheckedType? RecordOf(WrittenType type)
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
            && !string.Equals(walked, written.Head, StringComparison.Ordinal)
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

    private static DeclarationSyntax? NamedRecord(ParsedModule module, string name) =>
        DeclarationsOf(module).FirstOrDefault(d =>
            d is RecordDeclarationSyntax record && string.Equals(record.Name, name, StringComparison.Ordinal));

    private bool FieldsReadAlike(DeclarationSyntax? bound, DeclarationSyntax? named)
    {
        if (bound is null || named is null || bound.GetType() != named.GetType()) return false;
        if (bound is EntityDeclarationSyntax boundEntity && named is EntityDeclarationSyntax namedEntity
            && !EntityIdentityAnalyzer.IdentityFieldsOf(boundEntity)
                .SequenceEqual(EntityIdentityAnalyzer.IdentityFieldsOf(namedEntity), StringComparer.Ordinal))
            return false;
        if (bound is not RecordDeclarationSyntax boundRecord || named is not RecordDeclarationSyntax namedRecord
            || boundRecord.TypeParams.Count != 0 || namedRecord.TypeParams.Count != 0
            || boundRecord.Fields.Count != namedRecord.Fields.Count)
            return false;
        for (var i = 0; i < boundRecord.Fields.Count; i++)
        {
            if (!string.Equals(boundRecord.Fields[i].Name, namedRecord.Fields[i].Name, StringComparison.Ordinal)
                || boundRecord.Fields[i].Type is not { } boundFieldType
                || namedRecord.Fields[i].Type is not { } namedFieldType
                || BindType(boundFieldType) is not { } a
                || BindType(namedFieldType) is not { } b
                || ResolveBaseType(a)?.Base is not { TypeArguments.Count: 0 } aBase
                || ResolveBaseType(b)?.Base is not { TypeArguments.Count: 0 } bBase
                || !Equals(aBase.Identity, bBase.Identity)
                || !AliasDeclarationsOf(a).Select(hop => hop.Declaration)
                    .SequenceEqual(AliasDeclarationsOf(b).Select(hop => hop.Declaration)))
                return false;
        }
        return true;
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
        VariantPayloadTypeRef(unionName, variantName, index)?.Head;

    public WrittenType? VariantPayloadTypeRef(string unionName, string variantName, int index)
    {
        if (DeclaredOwnerPayload(unionName, variantName) is { } fields)
            return index >= 0 && index < fields.Count ? fields[index].Type : null;
        return _ownerPositionalFieldTypes.TryGetValue((LastSegment(unionName), variantName), out var types)
               && index >= 0 && index < types.Count
            ? types[index]
            : null;
    }

    public string? VariantNamedFieldTypeName(string unionName, string variantName, string fieldName) =>
        VariantNamedFieldTypeRef(unionName, variantName, fieldName)?.Head;

    /// <summary>The name of the type that a payload field of a case rests on, as <see cref="MemberBaseTypeName"/>
    /// gives it for a record.</summary>
    public string? VariantFieldBaseTypeName(string unionName, string variantName, string fieldName) =>
        VariantNamedFieldTypeRef(unionName, variantName, fieldName) is { } field ? BaseTypeName(field) : null;

    public WrittenType? VariantNamedFieldTypeRef(string unionName, string variantName, string fieldName) =>
        DeclaredOwnerPayload(unionName, variantName) is { } payload
            ? payload.FirstOrDefault(field => string.Equals(field.Name, fieldName, StringComparison.Ordinal))?.Type
            : _ownerNamedFieldTypes.TryGetValue((LastSegment(unionName), variantName), out var byField)
              && byField.TryGetValue(fieldName, out var type)
                ? type
                : null;

    private static string LastSegment(string spelling) => spelling[(spelling.LastIndexOf('.') + 1)..];

    private IReadOnlyList<VariantField>? DeclaredOwnerPayload(string ownerSpelling, string variantName)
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
            .OfType<EnumDeclarationSyntax>()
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
            var declared = DeclarationsOf(scope).OfType<TypeAliasDeclarationSyntax>()
                .FirstOrDefault(alias => string.Equals(alias.Name, hop, StringComparison.Ordinal));
            var here = VariantDomains.ResolveTypeOwnership(_module, hop, _moduleLookup);
            var read = here.IsContested
                ? AliasesByName.TryGetValue(hop, out var local) ? local
                    : _allAliasesByName.TryGetValue(hop, out var imported) ? imported : null
                : LookupAlias(hop);
            if (declared is null
                || ((here.IsAccessible || here.IsContested) && !Equals(declared, read))) return false;
            hop = next.Head;
        }
        return LookupAlias(hop) is null
            && VariantDomains.SameTypeOwner(chain[^1].Scope, _module, hop, _moduleLookup);
    }

    private static IEnumerable<string> RenderVariants(IEnumerable<EffectiveVariant> variants) =>
        variants.Select(v => v.Name + "(" + string.Join(",", v.PayloadFields) + ")"
                             + (v.Holds is null ? "" : ":" + v.Holds.Format()));

    public bool VisibleUnionDeclaresVariant(string unionName, string variantName) =>
        _ownerPositionalFieldTypes.ContainsKey((unionName, variantName));

    /// <summary>The name that <paramref name="type"/> rests on once every alias layer is left.
    /// <see cref="ParameterTypeName"/> names a type parameter.</summary>
    public string BaseTypeName(TypeReferenceSyntax type, int maxDepth = 32) =>
        IsTypeParameter(type) ? ParameterTypeName(type.Name ?? "") : BaseTypeName(type.Name ?? "", ScopeOf(type), maxDepth);

    public string BaseTypeName(WrittenType type, int maxDepth = 32) =>
        type.Syntax is { } syntax ? BaseTypeName(syntax, maxDepth) : BaseTypeName(type.Head, _module, maxDepth);

    private string BaseTypeName(string head, ParsedModule scope, int maxDepth = 32)
    {
        var current = head;
        for (var i = 0; i < maxDepth; i++)
        {
            var declaring = VariantDomains.TypeDeclaringModule(scope, current, _moduleLookup);
            var alias = declaring is null
                ? null
                : DeclarationsOf(declaring).OfType<TypeAliasDeclarationSyntax>()
                    .FirstOrDefault(candidate => string.Equals(candidate.Name, current, StringComparison.Ordinal));
            if (alias?.BaseType?.Name is not { } next) return current;
            current = next;
            scope = declaring!;
        }
        return current;
    }

    public string BaseTypeName(string typeName, int maxDepth = 32) =>
        BaseTypeName(typeName, _module, maxDepth);

    /// <summary>The spelling of the head <paramref name="type"/> rests on once every alias layer is left. A declared
    /// alias's chain starts at its declaration, so a same-named type of another module never takes a layer's place.</summary>
    public string BaseTypeName(BoundType type) => type.Identity switch
    {
        BoundTypeIdentity.TypeParameter parameter => ParameterTypeName(parameter.Name),
        BoundTypeIdentity.Declared { ModuleName: var declaring, Name: var name }
            when ModuleNamed(declaring) is { } scope
                && DeclarationsOf(scope).OfType<TypeAliasDeclarationSyntax>().Any(alias => alias.Name == name) =>
            BaseTypeName(name, scope),
        _ => BaseTypeName(type.Name.Head, BoundTypeWrittenScopes.Of(type) ?? _module),
    };

    public string BaseTypeName(Binding.ScopeType type) => type switch
    {
        Binding.ScopeType.Written { Type: var written } => BaseTypeName(written),
        Binding.ScopeType.Bound { Type: var bound } => BaseTypeName(bound),
        _ => throw new InvalidOperationException(),
    };

    private ParsedModule ScopeOf(TypeReferenceSyntax type) =>
        _typeScopes.TryGetValue(type.Node, out var scope) ? scope : _module;

    private ParsedModule ScopeOf(WrittenType type) =>
        type.Syntax is { } syntax ? ScopeOf(syntax) : _module;

    private (BoundTypeIdentity Identity, VariantDomains.TypeOwnership Ownership)? ResolveTypeHead(
        string head, ParsedModule scope, ParsedModule? qualifiedFrom)
    {
        var ownership = VariantDomains.ResolveTypeOwnership(scope, head, _moduleLookup, qualifiedFrom);
        var declaring = ownership.Declaring;
        var declaration = declaring is null
            ? null
            : DeclarationsOf(declaring).FirstOrDefault(candidate =>
                string.Equals(DeclaredTypeName(candidate), head, StringComparison.Ordinal));
        if (declaring is not null && declaration is not null)
            return (new BoundTypeIdentity.Declared(declaring.Name, head), ownership);
        if (SymbolTable.IsBuiltInTypeName(head, includeErrorTypes: true))
            return (new BoundTypeIdentity.BuiltIn(head), ownership);
        return null;
    }

    private IReadOnlyList<BoundType>? BindTypeArguments(IReadOnlyList<TypeReferenceSyntax> typeArgs)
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

    private IReadOnlyList<BoundType>? BindTypeArguments(IReadOnlyList<WrittenType> typeArgs)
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

    private BoundType? BindType(TypeReferenceSyntax type, ParsedModule scope, ParsedModule? qualifiedFrom = null)
    {
        if (_boundTypes.TryGetValue(type.Node, out var existing)) return existing;
        if (_typeParameters.TryGetValue(type.Node, out var typeParameter))
            return Remember(type, BoundType.Of(type, typeParameter, Array.Empty<BoundType>()));

        if (type.Name is not { } name || ResolveTypeHead(name, scope, qualifiedFrom) is not { } head
            || !LeavesArgumentsOut(type) && !TakesArguments(head.Identity, type.TypeArgs.Count))
            return null;
        var arguments = BindTypeArguments(type.TypeArgs);
        if (arguments is null) return null;
        return Remember(type, BoundTypeOrigins.Record(BoundType.Of(type, head.Identity, arguments), head.Ownership));
    }

    /// <summary>Whether a type of <paramref name="identity"/> takes <paramref name="count"/> arguments. A written type
    /// with another count is TRULIC2019 and names no type, so a reader of a bound type finds each argument it has.</summary>
    private bool TakesArguments(BoundTypeIdentity identity, int count) => identity switch
    {
        BoundTypeIdentity.BuiltIn builtIn => SymbolTable.BuiltInGenericArityOf(builtIn.Name) == count,
        BoundTypeIdentity.Declared declared =>
            TypeDeclarationIn(declared.ModuleName, declared.Name) is not { } declaration || declaration.Arity == count,
        _ => true,
    };

    /// <summary>Whether <paramref name="type"/> is the head of a construction or a record pattern without arguments, which
    /// takes them from its fields or its subject.</summary>
    private static bool LeavesArgumentsOut(TypeReferenceSyntax type) =>
        type.TypeArgs.Count == 0
        && type.Node.Parent?.Kind is SyntaxKind.ConstructExpression or SyntaxKind.RecordPattern;

    private BoundType? BindType(WrittenType type, ParsedModule scope, ParsedModule? qualifiedFrom = null)
    {
        if (type.Syntax is { } syntax)
        {
            var bound = BindType(syntax, scope, qualifiedFrom);
            return bound is not null && type.Location != syntax.Location ? Relocate(bound, type.Location) : bound;
        }
        return BindType(type.Name, type.Location, scope, qualifiedFrom);
    }

    private BoundType? BindType(
        string name, IReadOnlyList<TypeReferenceSyntax> typeArgs, SourceLocation location, ParsedModule scope, ParsedModule? qualifiedFrom = null)
    {
        if (ResolveTypeHead(name, scope, qualifiedFrom) is not { } head)
            return null;
        var arguments = BindTypeArguments(typeArgs);
        if (arguments is null) return null;
        var spelled = new TypeName(name, typeArgs.Count == 0 ? [] : [.. typeArgs.Select(TypeName.Of)]);
        return BoundTypeOrigins.Record(BoundType.Named(spelled, head.Identity, arguments, location), head.Ownership);
    }

    private BoundType? BindType(
        string name, IReadOnlyList<WrittenType> typeArgs, SourceLocation location, ParsedModule scope, ParsedModule? qualifiedFrom = null)
    {
        if (ResolveTypeHead(name, scope, qualifiedFrom) is not { } head)
            return null;
        var arguments = BindTypeArguments(typeArgs);
        if (arguments is null) return null;
        var spelled = new TypeName(name, typeArgs.Count == 0 ? [] : [.. typeArgs.Select(arg => arg.Name)]);
        return BoundTypeOrigins.Record(BoundType.Named(spelled, head.Identity, arguments, location), head.Ownership);
    }

    private BoundType? BindType(TypeName name, SourceLocation location, ParsedModule scope, ParsedModule? qualifiedFrom = null)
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
    private BoundType Remember(TypeReferenceSyntax written, BoundType bound)
    {
        if (_typeScopes.TryGetValue(written.Node, out var scope))
            BoundTypeWrittenScopes.Record(bound, scope);
        _boundTypes[written.Node] = bound;
        return bound;
    }

    internal BoundType SubstituteTypeParameters(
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

    private static void AddTypeRefScope(
        TypeReferenceSyntax type,
        ParsedModule scope,
        string declarationName,
        IReadOnlyCollection<string>? parameters,
        Dictionary<SyntaxNode, ParsedModule> scopes,
        Dictionary<SyntaxNode, BoundTypeIdentity.TypeParameter> parameterIdentities)
    {
        scopes[type.Node] = scope;
        if (type.Name is { } typeName && parameters?.Contains(typeName) == true)
        {
            parameterIdentities[type.Node] = new BoundTypeIdentity.TypeParameter(
                scope.Name, declarationName, typeName);
        }
        foreach (var argument in type.TypeArgs)
            AddTypeRefScope(argument, scope, declarationName, parameters, scopes, parameterIdentities);
    }

    private static void AddModuleTypeScopes(
        ParsedModule scope,
        TransitionFold fold,
        Dictionary<SyntaxNode, ParsedModule> scopes,
        Dictionary<SyntaxNode, BoundTypeIdentity.TypeParameter> parameterIdentities)
    {
        void AddFields(
            IEnumerable<FieldDeclarationSyntax> fields,
            string declarationName,
            IReadOnlyCollection<string>? parameters = null)
        {
            foreach (var field in fields)
                if (field.Type is { } fieldType)
                    AddTypeRefScope(fieldType, scope, declarationName, parameters, scopes, parameterIdentities);
        }
        void AddEntryParameters(
            DeclarationSyntax host,
            TransitionsBlockSyntax? transitions,
            string declarationName,
            IReadOnlyCollection<string> parameters)
        {
            if (transitions is null)
                return;
            if (fold.Of(host) is { Refused: false } decoration)
            {
                foreach (var lent in decoration.Transitions)
                    foreach (var parameter in lent.Parameters)
                        if (parameter.Type.Syntax is { } paramType)
                            AddTypeRefScope(
                                paramType, scope, declarationName,
                                parameters.Count > 0 ? parameters : null, scopes, parameterIdentities);
            }
            if (parameters.Count == 0)
                return;
            foreach (var entry in transitions.Entries)
                foreach (var parameter in entry.Params)
                    if (parameter.Type is { } paramType)
                        AddTypeRefScope(paramType, scope, declarationName, parameters, scopes, parameterIdentities);
        }
        // An expression of a generic declaration can write its type parameters, as `Page<T> { … }` does. A row cannot,
        // since it runs one instance.
        void AddWrittenParameters(DeclarationSyntax host, string declarationName, IReadOnlyCollection<string> parameters)
        {
            if (parameters.Count == 0)
                return;
            foreach (var root in host.Node.ChildNodes().SelectMany(child => child.Kind switch
                     {
                         SyntaxKind.CheckClause => [child],
                         SyntaxKind.TransitionsBlock => child.ChildNodes().Where(part =>
                             part.Kind is not (SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock)),
                         _ => Enumerable.Empty<SyntaxNode>(),
                     }))
                foreach (var node in root.DescendantNodes())
                    if (SyntaxView.Of(node) is TypeReferenceSyntax { Name: { } name } && parameters.Contains(name))
                        parameterIdentities[node] = new BoundTypeIdentity.TypeParameter(scope.Name, declarationName, name);
        }
        void AddExampleTypes(IEnumerable<ExampleBlockSyntax> examples, string declarationName)
        {
            foreach (var example in examples)
                if (example.Type is { } type)
                    AddTypeRefScope(type, scope, declarationName, null, scopes, parameterIdentities);
        }
        foreach (var declaration in DeclarationsOf(scope))
            switch (declaration)
            {
                case TypeAliasDeclarationSyntax { Name: { } aliasName, BaseType: { } baseType }:
                    AddTypeRefScope(baseType, scope, aliasName, null, scopes, parameterIdentities);
                    break;
                case FunctionDeclarationSyntax { Name: { } fnName } function:
                    if (function.ReturnType is { } returnType)
                        AddTypeRefScope(returnType, scope, fnName, null, scopes, parameterIdentities);
                    foreach (var parameter in function.Params)
                        if (parameter.Type is { } paramType)
                            AddTypeRefScope(paramType, scope, fnName, null, scopes, parameterIdentities);
                    break;
                case RecordDeclarationSyntax { Name: { } recordName } record:
                    AddFields(record.Fields, recordName, record.TypeParams);
                    AddEntryParameters(record, record.Transitions, recordName, record.TypeParams);
                    AddWrittenParameters(record, recordName, record.TypeParams);
                    AddExampleTypes(record.Examples, recordName);
                    foreach (var trait in record.TraitImpls)
                        AddTypeRefScope(trait, scope, recordName, record.TypeParams, scopes, parameterIdentities);
                    break;
                case UnionDeclarationSyntax { Name: { } unionName } union:
                    AddEntryParameters(union, union.Transitions, unionName, union.TypeParams);
                    AddWrittenParameters(union, unionName, union.TypeParams);
                    foreach (var variant in union.Variants)
                        AddFields(variant.Fields, unionName, union.TypeParams);
                    foreach (var typeCase in union.TypeCases)
                        AddTypeRefScope(typeCase, scope, unionName, union.TypeParams, scopes, parameterIdentities);
                    break;
                case ErrorDeclarationSyntax { Name: { } errorName } error:
                    foreach (var variant in error.Variants)
                        AddFields(variant.Fields, errorName);
                    break;
                case TraitDeclarationSyntax { Name: { } traitName } trait:
                    AddFields(trait.Fields, traitName);
                    break;
            }
    }

    private static Dictionary<SyntaxNode, ParsedModule> BuildTypeScopes(
        IReadOnlyList<ParsedModule> modules,
        Dictionary<string, ParsedModule> byName,
        TransitionFold fold,
        out Dictionary<SyntaxNode, BoundTypeIdentity.TypeParameter> typeParameters)
    {
        var scopes = new Dictionary<SyntaxNode, ParsedModule>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        var parameterIdentities =
            new Dictionary<SyntaxNode, BoundTypeIdentity.TypeParameter>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        foreach (var scope in modules)
            AddModuleTypeScopes(scope, fold, scopes, parameterIdentities);
        foreach (var domain in VariantDomains.BuildIndex(modules, owner: null).Domains)
            if (domain.DeclaringModule is { } owner && byName.TryGetValue(owner, out var scope))
            {
                foreach (var variant in domain.EffectiveVariants)
                    foreach (var field in variant.Fields)
                        if (field.Type.Syntax is { } fieldType)
                            AddTypeRefScope(fieldType, scope, domain.Name, domain.TypeParameters, scopes, parameterIdentities);
            }
        typeParameters = parameterIdentities;
        return scopes;
    }

    private static string? DeclaredTypeName(DeclarationSyntax declaration) => declaration switch
    {
        TypeAliasDeclarationSyntax alias => alias.Name,
        RecordDeclarationSyntax record => record.Name,
        UnionDeclarationSyntax union => union.Name,
        EnumDeclarationSyntax en => en.Name,
        ErrorDeclarationSyntax error => error.Name,
        TraitDeclarationSyntax trait => trait.Name,
        _ => null,
    };

    public bool IsAliasName(string typeName) =>
        BindTypeName(typeName) is { } bound
            ? DeclarationOf(bound)?.Declaration is TypeAliasDeclarationSyntax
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
            if (alias?.BaseType?.Name is not { } next) return false;
            current = next;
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
            if (DeclarationOf(current)?.Declaration is not TypeAliasDeclarationSyntax { BaseType: { } baseType })
                return false;
            BoundType? next;
            try
            {
                next = BindType(baseType);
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

    private TypeAliasDeclarationSyntax? LookupAlias(string name) =>
        VariantDomains.TypeDeclaringModule(_module, name, _moduleLookup) is { } declaring
            ? DeclarationsOf(declaring).OfType<TypeAliasDeclarationSyntax>().FirstOrDefault(alias => alias.Name == name)
            : null;

    public IReadOnlyList<CheckClauseSyntax> CollectInheritedChecks(string typeName, int maxDepth = 32)
    {
        TypeAliasDeclarationSyntax? alias;
        if (BindTypeName(typeName) is { } bound)
            alias = DeclarationOf(bound)?.Declaration as TypeAliasDeclarationSyntax;
        else
            alias = _ambiguousFieldAliases.Contains(typeName) ? null : LookupAlias(typeName);
        if (alias is null)
            return Array.Empty<CheckClauseSyntax>();
        var result = new List<CheckClauseSyntax>(alias.Checks);
        if (maxDepth > 1 && alias.BaseType is { } baseType)
            result.AddRange(AliasChecksOf(baseType));
        return result;
    }
}

internal readonly record struct ReceiverCall(Binding.Symbol.Declaration Function);

internal readonly record struct EnumHolder(VariantDomain Enum, int Holder, bool MemberNamedVariants);

internal readonly record struct CaseMemberRead(int? Lacks, int? Untyped);
