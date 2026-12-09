using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.Analysis;

internal sealed class UfcsRewriter
{
    private UfcsRewriter() { }

    private static readonly TypeRef UnknownLambdaParameterType = TypeRef.Simple("UnknownLambdaParam");

    private static readonly TypeRef UnresolvedArmBindingType = TypeRef.Simple("UnresolvedArmBinding");

    private IReadOnlyDictionary<string, string>? _importedFunctionClasses;
    private IReadOnlyDictionary<(string Alias, string Function), string>? _aliasQualifiedFunctionClasses;
    private IReadOnlyDictionary<string, string>? _declaringNamespaces;
    private string? _localFunctionClass;
    private HashSet<string>? _localFunctionNames;
    private bool _qualifyLocalCalls;
    private Dictionary<string, HashSet<string>>? _unionVariants;
    private VariantDomainIndex? _variantDomains;
    private ImportBindings? _importBindings;
    private HashSet<string>? _visibleModuleQualifiers;
    private bool _codeGenPath;
    private bool _codeGenPathSensitive;
    private bool _csharpEmissionPath;
    private bool _hoistedRoot;
    private ModuleAnalysis? _moduleAnalysis;
    private IReadOnlyDictionary<string, ModuleDecl>? _handlingScope;
    private IReadOnlyDictionary<SourceLocation, BareVariantValue>? _bareVariantValues;
    private IReadOnlyDictionary<SourceLocation, string>? _bareConstructions;
    private IReadOnlyDictionary<SourceLocation, GuardedPaths.Expansion>? _guardedPaths;
    private Dictionary<string, AliasEntry>? _aliasBaseByName;
    private Dictionary<TypeRef, AliasEntry>? _aliasByTypeRef;
    private HashSet<TypeRef>? _notAliasByTypeRef;
    private Dictionary<TypeRef, IReadOnlyList<FieldDecl>>? _fieldsByTypeRef;
    private Dictionary<TypeRef, VariantSubjectDomain>? _caseBinderDomains;
    private Dictionary<string, TypeRef>? _exampleTypes;
    private IReadOnlyDictionary<(string Module, string Function), bool>? _calleeEmits;
    private Dictionary<FunctionDecl, string>? _calleeOwners;
    private Dictionary<string, VariantDomainIndex>? _domainsByModule;
    private IReadOnlyDictionary<string, ModuleDecl>? _moduleLookup;
    private string? _rewrittenModuleName;
    private IReadOnlyDictionary<string, TypeRef>? _patternValueNames;
    private HashSet<string>? _transitionFieldRefs;
    private FunctionDecl? _subjectFunction;

    public static IReadOnlyDictionary<string, ModuleDecl> BuildModuleLookup(IReadOnlyList<ModuleDecl> modules)
    {
        var lookup = new Dictionary<string, ModuleDecl>(modules.Count, StringComparer.Ordinal);
        foreach (var m in modules)
        {
            if (!lookup.ContainsKey(m.Name))
                lookup[m.Name] = m;
        }
        return lookup;
    }

    internal static (IReadOnlyList<ModuleDecl> Scope, IReadOnlyDictionary<string, ModuleDecl> Lookup)
        BuildSubstitutedScope(IReadOnlyList<ModuleDecl> modules, int index, ModuleDecl replacement)
    {
        var scope = new List<ModuleDecl>(modules.Count);
        var lookup = new Dictionary<string, ModuleDecl>(modules.Count, StringComparer.Ordinal);
        for (var i = 0; i < modules.Count; i++)
        {
            var m = i == index ? replacement : modules[i];
            scope.Add(m);
            if (!lookup.ContainsKey(m.Name))
                lookup[m.Name] = m;
        }
        return (scope, lookup);
    }

    public static IReadOnlyDictionary<(string Module, string Function), bool> BuildCalleeEmits(
        IReadOnlyList<ModuleDecl> modules)
    {
        var emits = new Dictionary<(string Module, string Function), bool>();
        var lookup = BuildModuleLookup(modules);
        foreach (var scoped in modules)
        {
            var emitting = IntentInferrer.InferEmits(scoped, modules, lookup);
            foreach (var declared in scoped.Declarations.OfType<FunctionDecl>())
            {
                var key = (scoped.Name, declared.Name);
                if (!emits.ContainsKey(key))
                    emits[key] = emitting.ContainsKey(declared.Name);
            }
        }
        return emits;
    }

    public static ModuleDecl RewriteModule(
        ModuleDecl module,
        SymbolTable? symbols = null,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null,
        IReadOnlyDictionary<string, string>? importedFunctionClasses = null,
        IReadOnlyDictionary<(string Alias, string Function), string>? aliasQualifiedFunctionClasses = null,
        IReadOnlyDictionary<string, string>? declaringNamespaces = null,
        bool csharpEmission = false,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits = null,
        IReadOnlyDictionary<SourceLocation, BareVariantValue>? bareVariantValues = null,
        IReadOnlyDictionary<SourceLocation, string>? bareConstructions = null,
        IReadOnlyDictionary<SourceLocation, GuardedPaths.Expansion>? guardedPaths = null) =>
        RewriteModuleWithAnalysis(
            module, symbols, allModules, moduleLookup, importedFunctionClasses, aliasQualifiedFunctionClasses,
            declaringNamespaces, csharpEmission, calleeEmits, bareVariantValues, bareConstructions, guardedPaths,
            precomputedAnalysis: null);

    internal static ModuleDecl RewriteModuleWithAnalysis(
        ModuleDecl module,
        SymbolTable? symbols = null,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null,
        IReadOnlyDictionary<string, string>? importedFunctionClasses = null,
        IReadOnlyDictionary<(string Alias, string Function), string>? aliasQualifiedFunctionClasses = null,
        IReadOnlyDictionary<string, string>? declaringNamespaces = null,
        bool csharpEmission = false,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits = null,
        IReadOnlyDictionary<SourceLocation, BareVariantValue>? bareVariantValues = null,
        IReadOnlyDictionary<SourceLocation, string>? bareConstructions = null,
        IReadOnlyDictionary<SourceLocation, GuardedPaths.Expansion>? guardedPaths = null,
        ModuleAnalysis? precomputedAnalysis = null,
        int onlyDeclarationIndex = -1) =>
        RewriteModuleWithAnalysis(
            module, symbols, allModules, moduleLookup, importedFunctionClasses, aliasQualifiedFunctionClasses,
            declaringNamespaces, csharpEmission, calleeEmits, bareVariantValues, bareConstructions, guardedPaths,
            precomputedAnalysis, onlyDeclarationIndex, out _);

    internal static ModuleDecl RewriteModuleWithAnalysis(
        ModuleDecl module,
        SymbolTable? symbols,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<string, string>? importedFunctionClasses,
        IReadOnlyDictionary<(string Alias, string Function), string>? aliasQualifiedFunctionClasses,
        IReadOnlyDictionary<string, string>? declaringNamespaces,
        bool csharpEmission,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        IReadOnlyDictionary<SourceLocation, BareVariantValue>? bareVariantValues,
        IReadOnlyDictionary<SourceLocation, string>? bareConstructions,
        IReadOnlyDictionary<SourceLocation, GuardedPaths.Expansion>? guardedPaths,
        ModuleAnalysis? precomputedAnalysis,
        int onlyDeclarationIndex,
        out bool codeGenPathSensitive)
    {
        var canCacheDefault = symbols is null
            && !csharpEmission
            && importedFunctionClasses is null
            && aliasQualifiedFunctionClasses is null
            && declaringNamespaces is null
            && bareVariantValues is null
            && bareConstructions is null
            && guardedPaths is null
            && precomputedAnalysis is null
            && onlyDeclarationIndex < 0
            && (allModules is not null || moduleLookup is null);
        if (canCacheDefault)
        {
            codeGenPathSensitive = false;
            return PreRewriteCache.GetOrAddDefaultRewrite(module, allModules, moduleLookup, () =>
            {
                var pre = PreRewriteCache.Resolve(module, allModules, moduleLookup, calleeEmits);
                return new UfcsRewriter().ExecuteRewrite(
                    module, symbols: null, allModules, moduleLookup,
                    importedFunctionClasses: null, aliasQualifiedFunctionClasses: null,
                    declaringNamespaces: null, csharpEmission: false, calleeEmits,
                    pre.BareVariants, pre.BareConstructions, pre.GuardedPaths, precomputedAnalysis: null,
                    onlyDeclarationIndex: -1, out _);
            });
        }

        PreRewriteResolutions? pre = symbols is null
            && (bareVariantValues is null || bareConstructions is null || guardedPaths is null)
            ? PreRewriteCache.Resolve(module, allModules, moduleLookup, calleeEmits)
            : null;
        var bareVariants = bareVariantValues ?? pre?.BareVariants;
        var bareConstructs = bareConstructions ?? pre?.BareConstructions;
        var guarded = guardedPaths ?? pre?.GuardedPaths;
        return new UfcsRewriter().ExecuteRewrite(
            module, symbols, allModules, moduleLookup,
            importedFunctionClasses, aliasQualifiedFunctionClasses,
            declaringNamespaces, csharpEmission, calleeEmits,
            bareVariants, bareConstructs, guarded, precomputedAnalysis, onlyDeclarationIndex,
            out codeGenPathSensitive);
    }

    internal static ModuleDecl RewriteModuleWithAnalysis(
        ModuleDecl module,
        SymbolTable? symbols,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        ModuleAnalysis? precomputedAnalysis,
        int onlyDeclarationIndex,
        out bool codeGenPathSensitive) =>
        RewriteModuleWithAnalysis(
            module, symbols, allModules, moduleLookup,
            importedFunctionClasses: null, aliasQualifiedFunctionClasses: null,
            declaringNamespaces: null, csharpEmission: false, calleeEmits,
            bareVariantValues: null, bareConstructions: null, guardedPaths: null,
            precomputedAnalysis, onlyDeclarationIndex, out codeGenPathSensitive);

    internal static ModuleDecl RewriteModuleWithAnalysis(
        ModuleDecl module,
        SymbolTable? symbols,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        IReadOnlyDictionary<SourceLocation, BareVariantValue>? bareVariantValues,
        IReadOnlyDictionary<SourceLocation, string>? bareConstructions,
        IReadOnlyDictionary<SourceLocation, GuardedPaths.Expansion>? guardedPaths,
        ModuleAnalysis? precomputedAnalysis,
        int onlyDeclarationIndex,
        out bool codeGenPathSensitive) =>
        RewriteModuleWithAnalysis(
            module, symbols, allModules, moduleLookup,
            importedFunctionClasses: null, aliasQualifiedFunctionClasses: null,
            declaringNamespaces: null, csharpEmission: false, calleeEmits,
            bareVariantValues, bareConstructions, guardedPaths,
            precomputedAnalysis, onlyDeclarationIndex, out codeGenPathSensitive);

    private ModuleDecl ExecuteRewrite(
        ModuleDecl module,
        SymbolTable? symbols,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<string, string>? importedFunctionClasses,
        IReadOnlyDictionary<(string Alias, string Function), string>? aliasQualifiedFunctionClasses,
        IReadOnlyDictionary<string, string>? declaringNamespaces,
        bool csharpEmission,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        IReadOnlyDictionary<SourceLocation, BareVariantValue>? bareVariants,
        IReadOnlyDictionary<SourceLocation, string>? bareConstructs,
        IReadOnlyDictionary<SourceLocation, GuardedPaths.Expansion>? guarded,
        ModuleAnalysis? precomputedAnalysis,
        int onlyDeclarationIndex,
        out bool codeGenPathSensitive)
    {
        _bareVariantValues = bareVariants;
        _bareConstructions = bareConstructs;
        _guardedPaths = guarded;
        _importedFunctionClasses = importedFunctionClasses;
        _aliasQualifiedFunctionClasses = aliasQualifiedFunctionClasses;
        _declaringNamespaces = declaringNamespaces;
        _csharpEmissionPath = csharpEmission;
        var rewritten = RewriteModuleCore(module, symbols, allModules, moduleLookup, calleeEmits, precomputedAnalysis, onlyDeclarationIndex);
        codeGenPathSensitive = _codeGenPathSensitive;
        return rewritten;
    }

    private ModuleDecl RewriteModuleCore(
        ModuleDecl module,
        SymbolTable? symbols,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        ModuleAnalysis? precomputedAnalysis = null,
        int onlyDeclarationIndex = -1)
    {
        if (precomputedAnalysis is not null)
        {
            _moduleAnalysis = precomputedAnalysis;
        }
        else
        {
            var analysisModules = allModules?.ToList()
                ?? moduleLookup?.Values.ToList()
                ?? [module];
            if (!analysisModules.Any(candidate => ReferenceEquals(candidate, module)))
                analysisModules.Insert(0, module);
            _moduleAnalysis = ModuleAnalysis.Build(module, analysisModules);
        }

        var functionsByName = module.Declarations
            .OfType<FunctionDecl>()
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var functionOwners = new Dictionary<FunctionDecl, string>(FunctionDeclIdentity.Instance);
        foreach (var own in module.Declarations.OfType<FunctionDecl>())
            functionOwners[own] = module.Name;

        if (symbols is not null)
        {
            foreach (var entry in symbols.AllFunctions)
            {
                if (entry.Declaration is not FunctionDecl importedFunc)
                    continue;
                if (!functionOwners.ContainsKey(importedFunc))
                    functionOwners[importedFunc] = entry.ModuleName;
                if (!functionsByName.ContainsKey(entry.Name))
                    functionsByName[entry.Name] = importedFunc;
            }
        }
        else if (moduleLookup is not null || allModules is not null)
        {
            foreach (var (decl, owner) in VisibleDeclarations(module, allModules, moduleLookup))
            {
                if (ReferenceEquals(owner, module))
                    continue;
                if (decl is not FunctionDecl func)
                    continue;
                if (!functionOwners.ContainsKey(func))
                    functionOwners[func] = owner.Name;
                if (!functionsByName.ContainsKey(func.Name))
                    functionsByName[func.Name] = func;
            }
        }

        _calleeOwners = functionOwners;

        var typeFieldsByName = new Dictionary<string, IReadOnlyList<FieldDecl>>(StringComparer.Ordinal);
        foreach (var (decl, _) in VisibleDeclarations(module, allModules, moduleLookup))
        {
            var (fieldOwner, fields) = decl switch
            {
                ShapeDecl sd => (sd.Name, (IReadOnlyList<FieldDecl>?)sd.Fields),
                EntityDecl ed => (ed.Name, ed.Fields),
                TraitDecl td => (td.Name, td.Fields),
                _ => (null, null),
            };
            if (fieldOwner is not null && fields is not null && !typeFieldsByName.ContainsKey(fieldOwner))
                typeFieldsByName[fieldOwner] = fields;
        }

        var variantDomains = precomputedAnalysis?.RejectionDomains
            ?? VariantDomains.BuildIndex(module, allModules, moduleLookup);
        _variantDomains = variantDomains;

        _visibleModuleQualifiers = ModuleQualifiers(module);

        var scopeLookup = moduleLookup
            ?? (allModules is not null ? BuildModuleLookup(allModules) : null);

        _importBindings = precomputedAnalysis?.ImportBindings ?? ImportBindings.For(module, scopeLookup);

        _calleeEmits = calleeEmits
            ?? BuildCalleeEmits(allModules ?? moduleLookup?.Values.ToList() ?? (IReadOnlyList<ModuleDecl>)[module]);

        if (_csharpEmissionPath)
        {
            var localNames = new HashSet<string>(
                module.Declarations.OfType<FunctionDecl>().Select(f => f.Name), StringComparer.Ordinal);
            if (localNames.Count > 0)
            {
                _localFunctionNames = localNames;
                _localFunctionClass = EmittedTypeNames.FunctionsClass(module.Name);
            }
        }

        _codeGenPath = symbols is null;
        var everyModule = scopeLookup ?? BuildModuleLookup([module]);
        _handlingScope = everyModule;

        _aliasBaseByName = BuildVisibleAliasIndex(module, allModules, moduleLookup);
        _codeGenPathSensitive = module.Imports.Count > 0 || _aliasBaseByName.Count > 0;

        if (symbols is null)
        {
            _moduleLookup = everyModule;
            _domainsByModule = new Dictionary<string, VariantDomainIndex>(StringComparer.Ordinal);
            _rewrittenModuleName = module.Name;

            var unionVariants = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var domain in variantDomains.Domains)
            {
                if (!unionVariants.ContainsKey(domain.Name) && variantDomains.DomainOf(domain.Name) is { } owner)
                    unionVariants[domain.Name] = new HashSet<string>(
                        owner.EffectiveVariants.Select(v => v.Name), StringComparer.Ordinal);
            }
            _unionVariants = unionVariants;
        }

        var declarations = new List<AstNode>(module.Declarations.Count);
        for (var d = 0; d < module.Declarations.Count; d++)
        {
            declarations.Add(onlyDeclarationIndex >= 0 && d != onlyDeclarationIndex
                ? module.Declarations[d]
                : RewriteDeclaration(module.Declarations[d], functionsByName, typeFieldsByName));
        }

        return module with { Declarations = declarations };
    }

    private AstNode RewriteDeclaration(
        AstNode decl,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        _qualifyLocalCalls = decl is not FunctionDecl;
        try
        {
            return decl switch
            {
                FunctionDecl func => RewriteFunctionDecl(func, functionsByName, typeFieldsByName),
                ShapeDecl shape => RewriteShapeDecl(shape, functionsByName, typeFieldsByName),
                EntityDecl entity => RewriteEntityDecl(entity, functionsByName, typeFieldsByName),
                UnionDecl { Transitions: { } unionTransitions } union => union with
                {
                    Transitions = RewriteTransitionsBlock(
                        unionTransitions, union.Name, NewScope(), functionsByName, typeFieldsByName),
                },
                TypeAliasDecl alias => RewriteTypeAliasDecl(alias, functionsByName, typeFieldsByName),
                _ => decl,
            };
        }
        finally
        {
            _qualifyLocalCalls = false;
        }
    }

    private static Dictionary<string, TypeRef> NewScope() =>
        new(StringComparer.Ordinal);

    private static Dictionary<string, TypeRef> CopyScope(IReadOnlyDictionary<string, TypeRef> scope)
    {
        var copy = new Dictionary<string, TypeRef>(scope.Count, StringComparer.Ordinal);
        foreach (var kv in scope)
            copy[kv.Key] = kv.Value;
        return copy;
    }

    private static Dictionary<string, TypeRef> ScopeFromParams(IEnumerable<ParamDecl> parameters)
    {
        var scope = NewScope();
        foreach (var param in parameters)
            scope[param.Name] = param.Type;
        return scope;
    }

    private FunctionDecl RewriteFunctionDecl(
        FunctionDecl func,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var paramScope = ScopeFromParams(func.Params);

        var body = func.Body is null
            ? null
            : RewriteHoistedRoot(func.Body, new Dictionary<string, TypeRef>(paramScope, StringComparer.Ordinal), functionsByName, typeFieldsByName);

        var checks = func.Checks
            .Select(c => RewriteCheckClause(c, paramScope, functionsByName, typeFieldsByName))
            .ToList();

        var verifySubjectScope = BuildSubjectScope(ExternContracts.GetSuccessType(func), typeFieldsByName);
        List<VerifyBlock> verifyBlocks;
        List<ForallBlock> forallBlocks;
        var outerSubject = _subjectFunction;
        _subjectFunction = func;
        try
        {
            verifyBlocks = func.VerifyBlocks
                .Select(vb => RewriteVerifyBlock(vb, verifySubjectScope, functionsByName, typeFieldsByName))
                .ToList();

            forallBlocks = func.ForallBlocks
                .Select(fb => RewriteForallBlock(fb, func, functionsByName, typeFieldsByName))
                .ToList();
        }
        finally
        {
            _subjectFunction = outerSubject;
        }

        return func with
        {
            Body = body,
            Checks = checks,
            VerifyBlocks = verifyBlocks,
            ForallBlocks = forallBlocks,
        };
    }

    private ForallBlock RewriteForallBlock(
        ForallBlock block,
        FunctionDecl enclosingFunction,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var scope = BuildBindingScope(block.Bindings, enclosingFunction);
        var where = block.Where is null
            ? null
            : RewriteExpr(block.Where, scope, functionsByName, typeFieldsByName);
        var assertions = block.Assertions
            .Select(a => RewriteVerifyAssertion(a, scope, functionsByName, typeFieldsByName))
            .ToList();
        return block with { Where = where, Assertions = assertions };
    }

    private static Dictionary<string, TypeRef> BuildBindingScope(
        IReadOnlyList<ForallBinding> bindings, FunctionDecl enclosingFunction)
    {
        var scope = NewScope();
        foreach (var binding in bindings)
        {
            var type = ForallBindingTypes.BeforeTyping(binding, enclosingFunction);
            if (type is not null) scope[binding.Name] = type;
        }
        return scope;
    }

    private VerifyBlock RewriteVerifyBlock(
        VerifyBlock block,
        IReadOnlyDictionary<string, TypeRef> subjectScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var assertions = block.Assertions
            .Select(a => RewriteVerifyAssertion(a, CopyScope(subjectScope), functionsByName, typeFieldsByName))
            .ToList();
        return block with { Assertions = assertions };
    }

    private Dictionary<string, TypeRef> BuildSubjectScope(
        TypeRef? subjectType,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var scope = NewScope();
        if (subjectType is not null && typeFieldsByName.TryGetValue(subjectType.Name, out var fields))
            foreach (var f in fields)
                scope[f.Name] = f.Type;
        if (_moduleAnalysis is { } analysis)
            foreach (var member in Binding.SubjectMemberBindings.FieldTypes(subjectType, analysis))
                if (!scope.ContainsKey(member.Key))
                    scope[member.Key] = member.Value;
        return scope;
    }

    private VerifyAssertion RewriteVerifyAssertion(
        VerifyAssertion assertion,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var inputs = assertion.Inputs
            .Select(i => RewriteExpr(i, scope, functionsByName, typeFieldsByName)
                with { WrittenLocation = i.WrittenLocation })
            .ToList();
        var expected = RewriteVerifyExpectation(assertion.Expected, scope, functionsByName, typeFieldsByName);
        return assertion with { Inputs = inputs, Expected = expected };
    }

    private VerifyAssertion RewriteTransitionRow(
        VerifyAssertion assertion,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        if (assertion.TransitionHead() is not { } head)
            return RewriteVerifyAssertion(assertion, scope, functionsByName, typeFieldsByName);
        var rest = RewriteVerifyAssertion(
            assertion with { Inputs = [.. assertion.Inputs.Skip(1)] }, scope, functionsByName, typeFieldsByName);
        var arguments = head.Arguments
            .Select(a => RewriteExpr(a, scope, functionsByName, typeFieldsByName))
            .ToList();
        return rest with { Inputs = [head with { Arguments = arguments }, .. rest.Inputs] };
    }

    private AstNode RewriteRejection(
        AstNode value,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        switch (value)
        {
            case IdentifierExpr or QualifiedIdentifierExpr:
                return value;

            case CallExpr { Target: IdentifierExpr or QualifiedIdentifierExpr } call:
                return call with
                {
                    Arguments = call.Arguments
                        .Select(a => RewriteExpr(a, scope, functionsByName, typeFieldsByName))
                        .ToList(),
                };

            case ConstructExpr construct:
                return construct with
                {
                    Assignments = construct.Assignments
                        .Select(a => (FieldAssignment)RewriteExpr(
                            a, scope, functionsByName, typeFieldsByName))
                        .ToList(),
                };

            default:
                return RewriteExpr(value, scope, functionsByName, typeFieldsByName);
        }
    }

    private VerifyExpectation RewriteVerifyExpectation(
        VerifyExpectation expected,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        return expected with
        {
            EqualityValue = expected.EqualityValue is null
                ? null
                : RewriteExpr(expected.EqualityValue, scope, functionsByName, typeFieldsByName),
            PatternItems = expected.PatternItems?
                .Select(item => item.Field is not null
                    ? item with { Field = (FieldAssignment)RewriteExpr(item.Field, scope, functionsByName, typeFieldsByName) }
                    : item with { Predicate = RewriteExpr(item.Predicate!, scope, functionsByName, typeFieldsByName) })
                .ToList(),
            RejectsValue = expected.RejectsValue is null
                ? null
                : RewriteRejection(
                    expected.RejectsValue, scope, functionsByName, typeFieldsByName),
            EmitsValues = expected.EmitsValues?
                .Select(e => RewriteExpr(e, scope, functionsByName, typeFieldsByName))
                .ToList(),
        };
    }

    private ShapeDecl RewriteShapeDecl(
        ShapeDecl shape,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var fieldScope = NewScope();
        foreach (var field in shape.Fields)
            fieldScope[field.Name] = field.Type;

        var checks = shape.Checks
            .Select(c => RewriteCheckClause(c, fieldScope, functionsByName, typeFieldsByName))
            .ToList();

        var examples = shape.Examples
            .Select(e => RewriteExampleBlock(e, functionsByName, typeFieldsByName))
            .ToList();

        var transitions = shape.Transitions is null
            ? null
            : RewriteTransitionsBlock(
                shape.Transitions, shape.Name, fieldScope, functionsByName, typeFieldsByName);

        return shape with
        {
            Checks = checks,
            Examples = examples,
            Transitions = transitions,
        };
    }

    private EntityDecl RewriteEntityDecl(
        EntityDecl entity,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var fieldScope = NewScope();
        foreach (var field in entity.Fields)
            fieldScope[field.Name] = field.Type;

        var checks = entity.Checks
            .Select(c => RewriteCheckClause(c, fieldScope, functionsByName, typeFieldsByName))
            .ToList();

        var examples = entity.Examples
            .Select(e => RewriteExampleBlock(e, functionsByName, typeFieldsByName))
            .ToList();

        var transitions = entity.Transitions is null
            ? null
            : RewriteTransitionsBlock(
                entity.Transitions, entity.Name, fieldScope, functionsByName, typeFieldsByName);

        return entity with
        {
            Checks = checks,
            Examples = examples,
            Transitions = transitions,
        };
    }

    private CheckClause RewriteCheckClause(
        CheckClause check,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var localScope = CopyScope(scope);
        return check with
        {
            Condition = RewriteExpr(check.Condition, localScope, functionsByName, typeFieldsByName),
            RejectsExpr = RewriteExpr(check.RejectsExpr, localScope, functionsByName, typeFieldsByName),
        };
    }

    private ExampleBlock RewriteExampleBlock(
        ExampleBlock example,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var emptyScope = NewScope();
        var assignments = example.Assignments
            .Select(a => (FieldAssignment)RewriteExpr(a, emptyScope, functionsByName, typeFieldsByName))
            .ToList();
        return example with { Assignments = assignments };
    }

    private TransitionsBlock RewriteTransitionsBlock(
        TransitionsBlock transitions,
        string hostTypeName,
        IReadOnlyDictionary<string, TypeRef> shapeFieldScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var stateType = transitions.TargetField is { } governed
            ? shapeFieldScope.Where(field => field.Key == governed).Select(field => field.Value).FirstOrDefault()
            : transitions.WholeRecord ? null : TypeRef.Simple(hostTypeName, transitions.Location);
        var entries = transitions.Entries
            .Select(e => RewriteTransitionEntry(
                e, hostTypeName, shapeFieldScope, functionsByName, typeFieldsByName, stateType: stateType))
            .ToList();
        var verifyBlocks = transitions.VerifyBlocks
            .Select(vb => vb with
            {
                Assertions = vb.Assertions
                    .Select(a => RewriteTransitionRow(a, CopyScope(shapeFieldScope), functionsByName, typeFieldsByName))
                    .ToList(),
            })
            .ToList();
        var host = TypeRef.Simple(hostTypeName, transitions.Location);
        var forallBlocks = transitions.ForallBlocks
            .Select(block =>
            {
                var scope = CopyScope(shapeFieldScope);
                foreach (var binding in TransitionClaims.Scope(block, transitions, host).Types)
                    scope[binding.Key] = binding.Value;
                var where = block.Where is null
                    ? null
                    : RewriteExpr(block.Where, CopyScope(scope), functionsByName, typeFieldsByName);
                var assertions = block.Assertions
                    .Select(a => RewriteTransitionRow(a, CopyScope(scope), functionsByName, typeFieldsByName))
                    .ToList();
                return block with { Where = where, Assertions = assertions };
            })
            .ToList();
        var handles = transitions.Handles
            .Select(group => group with
            {
                Facts = group.Facts
                    .Select(fact => RewriteFact(fact, group, hostTypeName, shapeFieldScope, functionsByName, typeFieldsByName, stateType))
                    .ToList(),
            })
            .ToList();
        var initRecord = transitions.InitRecord?
            .Select(a => (FieldAssignment)RewriteExpr(a, NewScope(), functionsByName, typeFieldsByName))
            .ToList();
        return transitions with
        {
            Entries = entries,
            VerifyBlocks = verifyBlocks,
            ForallBlocks = forallBlocks,
            Handles = handles,
            InitRecord = initRecord,
        };
    }

    private TransitionEntry RewriteFact(
        TransitionEntry fact,
        HandlesGroup group,
        string hostTypeName,
        IReadOnlyDictionary<string, TypeRef> shapeFieldScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName,
        TypeRef? stateType)
    {
        if (fact.Binding is not { } binding)
            return RewriteTransitionEntry(fact, hostTypeName, shapeFieldScope, functionsByName, typeFieldsByName,
                stateType: stateType, group: group);
        var bindingTypeName = $"{group.Union.Name}.Variants.{fact.Name}";
        var scope = CopyScope(shapeFieldScope);
        scope.Remove(binding);
        var bindingScope = new Dictionary<string, TypeRef>(scope, StringComparer.Ordinal)
        {
            [binding] = TypeRef.Simple(bindingTypeName),
        };
        var factTypeFields = typeFieldsByName;
        if (LookupVariantFields(group.Union.Name, fact.Name) is { } payload)
        {
            var overlay = new Dictionary<string, IReadOnlyList<FieldDecl>>(typeFieldsByName.Count + 1, StringComparer.Ordinal);
            foreach (var kv in typeFieldsByName)
                overlay[kv.Key] = kv.Value;
            overlay[bindingTypeName] = payload;
            factTypeFields = overlay;
        }
        var rewritten = RewriteTransitionEntry(fact, hostTypeName, scope, functionsByName, factTypeFields, bindingScope,
            stateType, group);
        return rewritten;
    }

    private TransitionEntry RewriteTransitionEntry(
        TransitionEntry entry,
        string hostTypeName,
        IReadOnlyDictionary<string, TypeRef> shapeFieldScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName,
        IReadOnlyDictionary<string, TypeRef>? locals = null,
        TypeRef? stateType = null,
        HandlesGroup? group = null)
    {
        var scope = CopyScope(locals ?? shapeFieldScope);
        foreach (var param in entry.Params)
            scope[param.Name] = param.Type;

        var prevFieldRefs = _transitionFieldRefs;
        if (_codeGenPath)
        {
            var paramNames = new HashSet<string>(entry.Params.Select(p => p.Name), StringComparer.Ordinal);
            _transitionFieldRefs = new HashSet<string>(
                shapeFieldScope.Keys.Where(k => !paramNames.Contains(k)), StringComparer.Ordinal);

            if (!scope.ContainsKey("self"))
                scope["self"] = TypeRef.Simple(hostTypeName, entry.Location);
        }

        var head = entry.HeadPattern;
        var headScope = scope;
        if (group is not null && head is not null && head is not BindingPattern && TransitionPatterns.Binds(head))
        {
            var domain = TransitionDomain(group.Union, out var bound);
            headScope = ArmScope(scope, head, domain, group.Union);
            head = QualifyPayloadPattern(QualifyVariantPattern(head, domain), domain, bound);
        }
        var headShadowed = ShadowTransitionFields(entry.HeadPattern is BindingPattern || entry.HeadPattern is null ? [] : [entry.HeadPattern]);

        var arrows = entry.Arrows
            .Select(a => RewriteTransitionArrow(a, headScope, functionsByName, typeFieldsByName, stateType))
            .ToList();
        RestoreShadowedTransitionFields(headShadowed);

        var otherwise = entry.OtherwiseRejects is { } o
            ? RewriteExpr(o, CopyScope(scope), functionsByName, typeFieldsByName)
            : null;

        _transitionFieldRefs = prevFieldRefs;
        return entry with { Arrows = arrows, OtherwiseRejects = otherwise, HeadPattern = head };
    }

    private bool RootsOnTransitionField(
        IReadOnlyList<string> parts, Dictionary<string, TypeRef> scope) =>
        _transitionFieldRefs is not null
        && _transitionFieldRefs.Contains(parts[0])
        && !(_moduleAnalysis is not null
            && Binding.ValueHeadedQualifiedNames.KeepsTheStaticReading(
                parts, scope.TryGetValue(parts[0], out var type) ? type : null, _moduleAnalysis));

    private TransitionArrow RewriteTransitionArrow(
        TransitionArrow arrow,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName,
        TypeRef? stateType = null)
    {
        var sourcePatterns = arrow.SourcePatterns;
        List<string>? shadowed = null;
        if (sourcePatterns is not null && stateType is not null && !arrow.Inherited)
        {
            var domain = TransitionDomain(stateType, out var bound);
            if (sourcePatterns.FirstOrDefault(TransitionPatterns.Binds) is { } binding)
                scope = ArmScope(CopyScope(scope), binding, domain, stateType);
            sourcePatterns = sourcePatterns
                .Select(source => source is IdentifierExpr
                    ? source
                    : QualifyPayloadPattern(QualifyVariantPattern(source, domain), domain, bound))
                .ToList();
            shadowed = ShadowTransitionFields(arrow.SourcePatterns!.Where(TransitionPatterns.Binds));
        }
        try
        {
            return RewriteArrowClauses(arrow, scope, functionsByName, typeFieldsByName, stateType) with { SourcePatterns = sourcePatterns };
        }
        finally
        {
            RestoreShadowedTransitionFields(shadowed);
        }
    }

    private VariantSubjectDomain? TransitionDomain(TypeRef union, out BoundType? bound)
    {
        bound = _moduleAnalysis?.BindType(union);
        var resolved = bound is null ? null : _moduleAnalysis!.ResolveBaseType(bound);
        return resolved is not null
            ? ResolveVariantDomain(resolved)
            : ResolveVariantDomain(union, SubjectAlias.None);
    }

    private TransitionArrow RewriteArrowClauses(
        TransitionArrow arrow,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName,
        TypeRef? stateType = null)
    {
        var guard = arrow.Guard is { } g
            ? RewriteExpr(g, CopyScope(scope), functionsByName, typeFieldsByName)
            : null;

        var checks = arrow.Checks
            .Select(c => RewriteCheckClause(c, scope, functionsByName, typeFieldsByName))
            .ToList();

        var withUpdates = arrow.WithUpdates
            .Select(w => (FieldAssignment)RewriteExpr(w, CopyScope(scope), functionsByName, typeFieldsByName))
            .ToList();

        var states = stateType is null ? null : TransitionDomain(stateType, out _)?.Variants;
        bool Builds(CallExpr call) =>
            states is not null
            && TransitionTargets.ConstructsState(call, states.Contains, _visibleModuleQualifiers ?? []);
        var target = arrow.Inherited ? arrow.TargetVariant : arrow.TargetVariant switch
        {
            CallExpr { Target: IdentifierExpr head } value
                when functionsByName.ContainsKey(head.Name) && !Builds(value) =>
                RewriteExpr(value, CopyScope(scope), functionsByName, typeFieldsByName),
            CallExpr { Target: QualifiedIdentifierExpr } value
                when states is not null && !Builds(value) =>
                RewriteExpr(value, CopyScope(scope), functionsByName, typeFieldsByName),
            CallExpr { Target: not (IdentifierExpr or QualifiedIdentifierExpr) } value =>
                RewriteExpr(value, CopyScope(scope), functionsByName, typeFieldsByName),
            CallExpr call => call with
            {
                Arguments = call.Arguments
                    .Select(a => RewriteExpr(a, CopyScope(scope), functionsByName, typeFieldsByName))
                    .ToList(),
            },
            ConstructExpr construct => construct with
            {
                Assignments = construct.Assignments
                    .Select(a => (FieldAssignment)RewriteExpr(a, CopyScope(scope), functionsByName, typeFieldsByName))
                    .ToList(),
            },
            IdentifierExpr or QualifiedIdentifierExpr or null => arrow.TargetVariant,
            var value => RewriteExpr(value, CopyScope(scope), functionsByName, typeFieldsByName),
        };

        return arrow with { TargetVariant = target, Guard = guard, Checks = checks, WithUpdates = withUpdates };
    }

    private Block RewriteHoistedRoot(
        Block block,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var outer = _hoistedRoot;
        _hoistedRoot = true;
        try
        {
            return RewriteBlock(block, scope, functionsByName, typeFieldsByName);
        }
        finally
        {
            _hoistedRoot = outer;
        }
    }

    private IReadOnlyList<FieldDecl>? LookupVariantFields(string unionName, string variantName)
        => _variantDomains?.DomainOf(unionName)?.PayloadOf(variantName);

    private TypeAliasDecl RewriteTypeAliasDecl(
        TypeAliasDecl alias,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var scope = NewScope();
        scope["value"] = alias.BaseType;
        var checks = alias.Checks
            .Select(c => RewriteCheckClause(c, scope, functionsByName, typeFieldsByName))
            .ToList();
        var verifyBlocks = alias.VerifyBlocks
            .Select(v => RewriteVerifyBlock(v, NewScope(), functionsByName, typeFieldsByName))
            .ToList();
        return alias with { Checks = checks, VerifyBlocks = verifyBlocks };
    }

    private Block RewriteBlock(
        Block block,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var statements = new List<AstNode>(block.Statements.Count);
        foreach (var statement in block.Statements)
            statements.Add(RewriteStatement(statement, scope, functionsByName, typeFieldsByName));

        var trailingExpr = block.TrailingExpr is null
            ? null
            : RewriteExpr(block.TrailingExpr, scope, functionsByName, typeFieldsByName);

        return block with { Statements = statements, TrailingExpr = trailingExpr };
    }

    private AstNode RewriteStatement(
        AstNode statement,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        switch (statement)
        {
            case LetStatement let:
            {
                var value = RewriteExpr(let.Value, scope, functionsByName, typeFieldsByName);
                var rewritten = let with { Value = value };
                var inferredType = let.TypeAnnotation
                    ?? TryResolveExprType(value, scope, functionsByName, typeFieldsByName)
                    ?? ModuleQualifiedVariantType(value, scope);
                if (inferredType is not null)
                    scope[let.Name] = inferredType;
                return rewritten;
            }
            case ReturnStatement ret:
                return ret with { Value = RewriteExpr(ret.Value, scope, functionsByName, typeFieldsByName) };
            case RejectStatement reject:
                return reject with { Error = RewriteExpr(reject.Error, scope, functionsByName, typeFieldsByName) };
            case EmitStatement emit:
                return emit with { Event = RewriteExpr(emit.Event, scope, functionsByName, typeFieldsByName) };
            case ExprStatement expr:
                return expr with { Expression = RewriteExpr(expr.Expression, scope, functionsByName, typeFieldsByName) };
            case IfStatement ifs:
                return ifs with
                {
                    Condition = RewriteExpr(ifs.Condition, scope, functionsByName, typeFieldsByName),
                    ThenBlock = RewriteBlock(ifs.ThenBlock, CopyScope(scope), functionsByName, typeFieldsByName),
                    ElseBlock = ifs.ElseBlock is null
                        ? null
                        : RewriteBlock(ifs.ElseBlock, CopyScope(scope), functionsByName, typeFieldsByName),
                };
            default:
                return statement;
        }
    }

    private AstNode RewriteExpr(
        AstNode expr,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        switch (expr)
        {
            case QualifiedIdentifierExpr guardedPath
                when _guardedPaths is { Count: > 0 } guarded
                     && guarded.TryGetValue(guardedPath.Location, out var expansion)
                     && expansion.Apply(guardedPath) is { } expanded:
                return RewriteExpr(expanded, scope, functionsByName, typeFieldsByName);
            case IdentifierExpr fieldId
                when _transitionFieldRefs is not null && _transitionFieldRefs.Contains(fieldId.Name):
                return new MemberAccessExpr(
                    new IdentifierExpr("self", fieldId.Location), fieldId.Name, fieldId.Location) { End = fieldId.End };

            case QualifiedIdentifierExpr fieldPath
                when fieldPath.Parts.Count >= 2 && RootsOnTransitionField(fieldPath.Parts, scope):
            {
                AstNode path = new MemberAccessExpr(
                    new IdentifierExpr("self", fieldPath.Location),
                    fieldPath.Parts[0],
                    fieldPath.Location);
                for (var i = 1; i < fieldPath.Parts.Count; i++)
                    path = new MemberAccessExpr(path, fieldPath.Parts[i], fieldPath.Location);
                return path;
            }

            case IdentifierExpr bareVariant when BareVariantUnion(bareVariant) is { } bareUnion:
                return new QualifiedIdentifierExpr(
                    [EmittedUnionName(bareUnion.Name, bareUnion.DeclaringModule), bareVariant.Name],
                    bareVariant.Location) { End = bareVariant.End, QualifiesABareName = true };

            case QualifiedIdentifierExpr colorColor
                when ColorColorVariantOwner(colorColor.Parts, scope) is { } owner:
                return new QualifiedIdentifierExpr(
                    [owner, .. colorColor.Parts.Skip(1)], colorColor.Location) { End = colorColor.End };

            case QualifiedIdentifierExpr aliasVariant
                when AliasVariantValue(aliasVariant.Parts, scope) is { } domain:
                return new QualifiedIdentifierExpr(
                    [EmittedUnionName(domain.UnionName, domain.DeclaringModule), aliasVariant.Parts[1]],
                    aliasVariant.Location) { End = aliasVariant.End };

            case CallExpr call:
            {
                var target = call.Target is QualifiedIdentifierExpr aliasCall
                             && AliasVariantValue(aliasCall.Parts, scope) is { } aliasDomain
                    ? new QualifiedIdentifierExpr(
                        [EmittedUnionName(aliasDomain.UnionName, aliasDomain.DeclaringModule), aliasCall.Parts[1]],
                        aliasCall.Location) { End = aliasCall.End }
                    : RewriteExpr(call.Target, scope, functionsByName, typeFieldsByName);
                var callback = CallbackParameterTypes(call, scope, functionsByName, typeFieldsByName);
                var arguments = call.Arguments
                    .Select((arg, index) => arg is LambdaExpr lambdaArg && index == callback.Index
                        ? RewriteCallbackLambda(
                            lambdaArg, callback.Parameters, scope, functionsByName, typeFieldsByName)
                        : RewriteExpr(arg, scope, functionsByName, typeFieldsByName))
                    .ToList();

                if (target is MemberAccessExpr memberAccess &&
                    TryRewriteUfcsCall(call, memberAccess, arguments, scope, functionsByName, typeFieldsByName, out var rewrittenCall))
                {
                    return rewrittenCall is CallExpr ufcsCall ? QualifyCrossModuleCall(ufcsCall, scope) : rewrittenCall;
                }

                if (target is QualifiedIdentifierExpr { Parts.Count: >= 2 } qualifiedTarget
                    && (_moduleAnalysis is null
                        || ColorColorCalls.TwoReadings(
                            qualifiedTarget,
                            scope.TryGetValue(qualifiedTarget.Parts[0], out var headType) ? headType : null,
                            _moduleAnalysis) == ColorColorCalls.StaticMember.None))
                {
                    var prefix = qualifiedTarget.Parts.Take(qualifiedTarget.Parts.Count - 1).ToList();
                    var qualifiedPrefix = new QualifiedIdentifierExpr(prefix, qualifiedTarget.Location);
                    AstNode receiver = !scope.ContainsKey(prefix[0])
                                       && (_moduleAnalysis?.ExampleRoot(prefix) is not null
                                           || ResolveOwnedType(qualifiedPrefix, scope).Type is not null)
                        ? qualifiedPrefix
                        : new IdentifierExpr(qualifiedTarget.Parts[0], qualifiedTarget.Location);
                    if (receiver is IdentifierExpr)
                    {
                        for (var i = 1; i < qualifiedTarget.Parts.Count - 1; i++)
                            receiver = new MemberAccessExpr(receiver, qualifiedTarget.Parts[i], qualifiedTarget.Location);
                    }

                    if (TryRewriteUfcsCall(
                            call,
                            new MemberAccessExpr(receiver, qualifiedTarget.Parts[^1], qualifiedTarget.Location),
                            arguments, scope, functionsByName, typeFieldsByName, out var qualifiedUfcs))
                    {
                        if (qualifiedUfcs is not CallExpr qufcsCall)
                            return qualifiedUfcs;
                        var loweredArguments = new List<AstNode>(qufcsCall.Arguments);
                        loweredArguments[0] = RewriteExpr(receiver, scope, functionsByName, typeFieldsByName);
                        return QualifyCrossModuleCall(qufcsCall with { Arguments = loweredArguments }, scope);
                    }
                }

                return QualifyCrossModuleCall(call with { Target = target, Arguments = arguments }, scope);
            }
            case MemberAccessExpr member:
                return member with { Object = RewriteExpr(member.Object, scope, functionsByName, typeFieldsByName) };
            case IndexExpr index:
                return index with
                {
                    Collection = RewriteExpr(index.Collection, scope, functionsByName, typeFieldsByName),
                    Index = RewriteExpr(index.Index, scope, functionsByName, typeFieldsByName),
                };
            case BinaryExpr binary:
            {
                var left = RewriteExpr(binary.Left, scope, functionsByName, typeFieldsByName);
                var right = RewriteExpr(binary.Right, scope, functionsByName, typeFieldsByName);
                (left, right) = UnwrapAliasComparisonOperands(
                    binary, left, right, scope, functionsByName, typeFieldsByName);
                return binary with { Left = left, Right = right };
            }
            case UnaryExpr unary:
                return unary with { Operand = RewriteExpr(unary.Operand, scope, functionsByName, typeFieldsByName) };
            case WithExpr withExpr:
                return withExpr with
                {
                    Base = RewriteExpr(withExpr.Base, scope, functionsByName, typeFieldsByName),
                    Assignments = withExpr.Assignments
                        .Select(a => RewriteExpr(a, scope, functionsByName, typeFieldsByName))
                        .ToList(),
                };
            case FieldAssignment field:
                return field with { Value = RewriteExpr(field.Value, scope, functionsByName, typeFieldsByName) };
            case IndexedFieldAssignment indexed:
                return indexed with
                {
                    Segments = indexed.Segments
                        .Select(segment => segment.Index is null
                            ? segment
                            : segment with { Index = RewriteExpr(segment.Index, scope, functionsByName, typeFieldsByName) })
                        .ToList(),
                    Value = RewriteExpr(indexed.Value, scope, functionsByName, typeFieldsByName),
                };
            case SomeExpr some:
                return some with { Value = RewriteExpr(some.Value, scope, functionsByName, typeFieldsByName) };
            case IfExpr ifExpr:
                return ifExpr with
                {
                    Condition = RewriteExpr(ifExpr.Condition, scope, functionsByName, typeFieldsByName),
                    ThenBranch = RewriteExpr(ifExpr.ThenBranch, scope, functionsByName, typeFieldsByName),
                    ElseBranch = RewriteExpr(ifExpr.ElseBranch, scope, functionsByName, typeFieldsByName),
                };
            case MatchExpr match:
            {
                var subject = RewriteExpr(match.Subject, scope, functionsByName, typeFieldsByName);
                var modeledSubject = ResolveOwnedResult(subject, scope);
                var ownedSubject = modeledSubject;
                if (!modeledSubject.IsAuthoritative)
                    ownedSubject = ResolveOwnedType(subject, scope);
                var subjectBoundType = ownedSubject.Type;
                var subjectType = ownedSubject.IsAuthoritative
                    ? subjectBoundType?.Type
                    : TryResolveExprType(subject, scope, functionsByName, typeFieldsByName);
                var subjectResolution = subjectBoundType is null
                    ? null
                    : _moduleAnalysis?.ResolveBaseType(subjectBoundType);
                var legacySubject = !modeledSubject.IsAuthoritative
                                    && subjectResolution is null;
                if (legacySubject && subjectType is null)
                {
                    subjectType = TryResolveExprType(
                        subject, scope, functionsByName, typeFieldsByName);
                }
                var subjectAlias = legacySubject
                    ? SubjectAliasEntry(subjectType)
                    : SubjectAlias.None;
                var domain = subjectResolution is not null
                    ? ResolveVariantDomain(subjectResolution)
                    : legacySubject
                        ? ResolveVariantDomain(subjectType, subjectAlias)
                        : null;
                if (domain is null && _caseBinderDomains is not null
                    && subject is IdentifierExpr named && scope.TryGetValue(named.Name, out var binderType)
                    && _caseBinderDomains.TryGetValue(binderType, out var binderDomain))
                    domain = binderDomain;
                if (_codeGenPath)
                    domain ??= CalleeResultDomain(subject, scope, functionsByName);
                else if (!_codeGenPathSensitive && domain is null && CalleeResultDomain(subject, scope, functionsByName) is not null)
                    _codeGenPathSensitive = true;
                var handling = HandlingFormOfSubject(subject, scope, functionsByName, out var handledErrors);
                BoundType? successBound = null;
                VariantSubjectDomain? successDomain = null;
                if (handling is not null)
                {
                    successBound = subjectBoundType is
                    {
                        Identity: BoundTypeIdentity.BuiltIn { Name: "Result" },
                        TypeArguments: [var successArgument, _],
                    }
                        ? successArgument
                        : subjectBoundType ?? _moduleAnalysis?.BindType(handling.Success);
                    if (successBound is
                        {
                            Identity: BoundTypeIdentity.BuiltIn { Name: "DomainOutcome" },
                            TypeArguments: [var outcomeValue],
                        })
                        successBound = outcomeValue;
                    successDomain = (successBound is null
                            ? null
                            : ResolveVariantDomain(_moduleAnalysis?.ResolveBaseType(successBound)))
                        ?? domain;
                    domain = handledErrors;
                    var successAliasHops = (successBound is null ? null : _moduleAnalysis?.ResolveBaseType(successBound))?.AliasHops
                        ?? SubjectAliasEntry(handling.Success).Entry?.Depth ?? 0;
                    if (successAliasHops > 0)
                        handling = handling with { SuccessAliasHops = successAliasHops };
                }
                var outerPatternValueNames = _patternValueNames;
                var arms = match.Arms
                    .Select(arm =>
                    {
                        var shadowed = ShadowTransitionFields(
                            [arm.Pattern], RejectionSites.ValueBinding(handling, arm.Pattern)?.Name);
                        var subjectBound = subjectBoundType
                            ?? (subjectType is { } typed ? _moduleAnalysis?.BindType(typed) : null);
                        var pattern = arm.Pattern;
                        var armDomain = domain;
                        var armSubjectType = subjectType;
                        if (handling is not null && RejectionSites.IsValueArm(handling, pattern, _moduleAnalysis))
                        {
                            armDomain = successDomain;
                            armSubjectType = handling.Success;
                            subjectBound = successBound;
                        }
                        var armScope = ArmScope(scope, pattern, armDomain, armSubjectType);
                        if (RejectionSites.ValueBinding(handling, pattern) is { } valueBinding)
                        {
                            armScope = CopyScope(scope);
                            armScope[valueBinding.Name] = handling!.Success;
                        }
                        try
                        {
                            _patternValueNames = scope;
                            var qualifiedPattern = QualifyPayloadPattern(
                                QualifyVariantPattern(pattern, armDomain), armDomain, subjectBound);
                            _patternValueNames = outerPatternValueNames;
                            return arm with
                            {
                                Pattern = qualifiedPattern,
                                Guard = arm.Guard is null ? null : RewriteExpr(arm.Guard, armScope, functionsByName, typeFieldsByName),
                                Body = RewriteExpr(arm.Body, armScope, functionsByName, typeFieldsByName),
                            };
                        }
                        finally
                        {
                            _patternValueNames = outerPatternValueNames;
                            RestoreShadowedTransitionFields(shadowed);
                        }
                    })
                    .ToList();
                var bindsAlias = _codeGenPath && handling is null
                    && subjectResolution is { AliasHops: > 0 } aliased
                    && arms.Any(arm => HoldsTheWholeValue(arm.Pattern, aliased));
                if (bindsAlias)
                    arms = arms
                        .Select(arm => arm.Pattern is BindingPattern { Case: ConstructExpr caseCtor } binding
                                       && _moduleAnalysis?.IsRecord(subjectResolution!.Base) == true
                                       && _moduleAnalysis.Typed.ScalarPatternOf(caseCtor) is null
                            ? arm with { Pattern = binding with { Case = ThroughAliasValue(caseCtor, subjectResolution!) } }
                            : HoldsTheWholeValue(arm.Pattern, subjectResolution)
                              || Binding.ExpressionTypes.IsWildcard(arm.Pattern)
                                ? arm
                                : arm with { Pattern = ThroughAliasValue(arm.Pattern, subjectResolution!) })
                        .ToList();
                var declaredSubject = subjectBoundType
                    ?? (subjectType is { } typedSubject ? _moduleAnalysis?.BindType(typedSubject) : null);
                var emittedSubjectResolution = subjectResolution
                    ?? (declaredSubject is null ? null : _moduleAnalysis?.ResolveBaseType(declaredSubject));
                var emittedSubjectType = bindsAlias
                    ? declaredSubject
                    : emittedSubjectResolution?.Base ?? declaredSubject;
                var aggregateAliasHops = _codeGenPath && handling is null && !bindsAlias
                    && emittedSubjectResolution is { AliasHops: > 0, Base: var aggregate }
                    && _moduleAnalysis?.IsRecord(aggregate) == true
                    && arms.Any(arm => ExpressionTypes.CaseOf(arm.Pattern) is ConstructExpr)
                        ? emittedSubjectResolution.AliasHops : 0;
                if (subject is CallExpr && emittedSubjectType is
                    {
                        Identity: BoundTypeIdentity.BuiltIn { Name: "Result" },
                        TypeArguments: [var success, _],
                    })
                {
                    emittedSubjectType = success;
                }
                return match with
                {
                    SubjectIsBoolean = subjectResolution is not null
                        ? subjectResolution?.Base is
                            {
                                Identity: BoundTypeIdentity.BuiltIn { Name: "Boolean" },
                                TypeArguments.Count: 0,
                            }
                        : legacySubject && subjectType is not null
                          && ResolvesToBoolean(subjectType, subjectAlias.Entry),
                    SubjectIsScalar = handling is null && subjectResolution?.Base is { } subjectBase
                        && _moduleAnalysis is { } scalarAnalysis
                        && ScalarMemberPatterns.ScalarOf(subjectBase, scalarAnalysis) is not null,
                    CoverageDomain = handling is null
                        && subjectResolution?.Base is { } coverageBase
                        && _moduleAnalysis is { } coverageAnalysis
                            ? TransitionAnalyzer.CoverageDomainOf(coverageBase, coverageAnalysis)
                            : null,
                    EmissionSubjectType = handling is null ? emittedSubjectType : null,
                    EmissionSubjectAliasHops = aggregateAliasHops,
                    Handling = handling,
                    Subject = handling is not null || bindsAlias || aggregateAliasHops > 0
                        ? subject : MaybeUnwrapMatchSubject(
                            match, subject, subjectType, subjectAlias.Entry,
                            subjectResolution?.AliasHops, domain, arms,
                            optionAliasHops: subjectResolution is
                            {
                                AliasHops: > 0 and var optionHops,
                                Base.Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                            }
                                ? optionHops
                                : subjectAlias.Entry is { UltimateBase.Name: "Option" } optionEntry
                                    ? optionEntry.Depth
                                    : 0),
                    Arms = arms,
                };
            }
            case TableExpr table:
            {
                var columnTypes = table.InputVars
                    .Select(v => TryResolveExprType(v, scope, functionsByName, typeFieldsByName))
                    .ToList();
                var columns = table.InputVars
                    .Select((v, i) => ColumnDomain(v, columnTypes[i], scope))
                    .ToList();
                var columnBounds = columnTypes
                    .Select(t => t is null ? null : _moduleAnalysis?.BindType(t))
                    .ToList();
                var boundAliases = table.InputVars
                    .Select((_, i) => _codeGenPath
                        && i < columnBounds.Count && columnBounds[i] is { } bound
                        && _moduleAnalysis?.ResolveBaseType(bound) is { AliasHops: > 0 } aliased
                        && table.Rows.Any(row => i < row.Patterns.Count
                                                 && HoldsTheWholeValue(row.Patterns[i], aliased))
                            ? aliased
                            : null)
                    .ToList();
                var inputs = table.InputVars
                    .Select((v, i) => boundAliases[i] is null ? RewriteTableInputVar(v, scope) : (Var: v, Hops: 0))
                    .ToList();
                return table with
                {
                    InputVars = inputs.Select(input => input.Var).ToList(),
                    EmissionColumnTypes = inputs
                        .Select((input, i) => (object?)(input.Hops > 0 && columnBounds[i] is { } bound
                            && _moduleAnalysis?.ResolveBaseType(bound) is { } resolved
                                ? resolved.AliasPath[Math.Min(input.Hops, resolved.AliasHops)]
                                : null))
                        .ToList(),
                    ColumnCoverageDomains = columnBounds
                        .Select(bound => (object?)(bound is not null && _moduleAnalysis is { } coverageAnalysis
                            ? TransitionAnalyzer.CoverageDomainOf(bound, coverageAnalysis)
                            : null))
                        .ToList(),
                    Rows = table.Rows
                        .Select(row =>
                        {
                            var shadowed = ShadowTransitionFields(row.Patterns);
                            var rowPatterns = row.Patterns;
                            var rowScope = scope;
                            for (var i = 0; i < rowPatterns.Count; i++)
                                rowScope = ArmScope(
                                    rowScope, rowPatterns[i], i < columns.Count ? columns[i] : null);
                            try
                            {
                                return row with
                                {
                                    Patterns = rowPatterns
                                        .Select((p, i) =>
                                        {
                                            var outer = _patternValueNames;
                                            _patternValueNames = scope;
                                            AstNode qualified;
                                            try
                                            {
                                                qualified = i < columns.Count
                                                    ? QualifyPayloadPattern(
                                                        QualifyVariantPattern(p, columns[i]), columns[i], columnBounds[i])
                                                    : p;
                                            }
                                            finally
                                            {
                                                _patternValueNames = outer;
                                            }
                                            var rewritten = ReferenceEquals(qualified, p)
                                                ? RewriteExpr(p, rowScope, functionsByName, typeFieldsByName)
                                                : qualified;
                                            return i < boundAliases.Count && boundAliases[i] is { } alias
                                                ? rewritten is BindingPattern { Case: ConstructExpr caseCtor } binding
                                                  && _moduleAnalysis?.IsRecord(alias.Base) == true
                                                  && _moduleAnalysis.Typed.ScalarPatternOf(caseCtor) is null
                                                    ? binding with { Case = ThroughAliasValue(caseCtor, alias) }
                                                    : !HoldsTheWholeValue(p, alias)
                                                      && !Binding.ExpressionTypes.IsWildcard(p)
                                                        ? ThroughAliasValue(rewritten, alias)
                                                        : rewritten
                                                : rewritten;
                                        })
                                        .ToList(),
                                    Result = RewriteExpr(row.Result, rowScope, functionsByName, typeFieldsByName),
                                };
                            }
                            finally
                            {
                                RestoreShadowedTransitionFields(shadowed);
                            }
                        })
                        .ToList(),
                };
            }
            case ListExpr list:
                return list with { Elements = list.Elements.Select(e => RewriteExpr(e, scope, functionsByName, typeFieldsByName)).ToList() };
            case ConstructExpr { Bare: true, Type.Name.Length: 0 } bare
                when _bareConstructions is not null && _bareConstructions.TryGetValue(bare.Location, out var named):
                return RewriteExpr(
                    bare with { Type = bare.Type with { Name = named } }, scope, functionsByName, typeFieldsByName);
            case ConstructExpr construct
                when HiddenVariantConstruction(construct) is { } positional:
                return RewriteExpr(positional, scope, functionsByName, typeFieldsByName);
            case ConstructExpr construct:
                var typeParts = construct.Type.Name.Split('.');
                var aliasVariantDomain = AliasVariantValue(typeParts, scope);
                var bareConstructUnion = BareVariantUnion(construct) is { } constructUnion
                    && !(_codeGenPath && constructUnion.TypeParameters.Count > 0
                         && HiddenHere(constructUnion.Name, constructUnion.DeclaringModule))
                    ? constructUnion
                    : null;
                return construct with
                {
                    Type = bareConstructUnion is not null && IsBareRejectionHead(construct)
                        ? construct.Type with
                        {
                            Name = $"{EmittedUnionName(bareConstructUnion.Name, bareConstructUnion.DeclaringModule)}.{construct.Type.Name}",
                        }
                        : bareConstructUnion is not null
                        ? construct.Type with
                        {
                            Name = $"{EmittedUnionName(bareConstructUnion.Name, bareConstructUnion.DeclaringModule)}"
                                + $".Variants.{construct.Type.Name}",
                        }
                        : aliasVariantDomain is null
                        ? construct.Type
                        : construct.Type with
                        {
                            Name = $"{EmittedUnionName(aliasVariantDomain.UnionName, aliasVariantDomain.DeclaringModule)}"
                                + $".Variants.{typeParts[1]}",
                        },
                    HolderWrittenByTheRewrite = !(bareConstructUnion is not null && IsBareRejectionHead(construct))
                        && (bareConstructUnion is not null || aliasVariantDomain is not null)
                        || construct.HolderWrittenByTheRewrite,
                    Assignments = construct.Assignments
                        .Select(a => (FieldAssignment)RewriteExpr(a, scope, functionsByName, typeFieldsByName))
                        .ToList(),
                };
            case LambdaExpr lambda:
                return RewriteLambda(
                    lambda, UnknownLambdaParameterType, scope, functionsByName, typeFieldsByName);
            case Block armBlock:
                return RewriteBlock(armBlock, CopyScope(scope), functionsByName, typeFieldsByName);
            case LetStatement or ReturnStatement or RejectStatement
                or EmitStatement or ExprStatement or IfStatement:
                return RewriteStatement(expr, CopyScope(scope), functionsByName, typeFieldsByName);
            case RoundedExpr rounded:
                return rounded with
                {
                    Operand = RewriteExpr(rounded.Operand, scope, functionsByName, typeFieldsByName),
                };
            default:
                return expr;
        }
    }

    private AstNode RewriteLambda(
        LambdaExpr lambda,
        TypeRef parameterType,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var nestedScope = CopyScope(scope);
        nestedScope[lambda.Parameter] = parameterType;
        var wasField = _transitionFieldRefs?.Remove(lambda.Parameter) ?? false;
        try
        {
            return lambda with { Body = RewriteExpr(lambda.Body, nestedScope, functionsByName, typeFieldsByName) };
        }
        finally
        {
            if (wasField) _transitionFieldRefs!.Add(lambda.Parameter);
        }
    }

    private AstNode RewriteCallbackLambda(
        LambdaExpr lambda,
        IReadOnlyList<TypeRef> parameters,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var head = parameters.Count > 0 ? parameters[0] : UnknownLambdaParameterType;
        if (parameters.Count <= 1 || lambda.Body is not LambdaExpr inner)
            return RewriteLambda(lambda, head, scope, functionsByName, typeFieldsByName);

        var outerScope = CopyScope(scope);
        outerScope[lambda.Parameter] = head;
        var wasField = _transitionFieldRefs?.Remove(lambda.Parameter) ?? false;
        try
        {
            return lambda with
            {
                Body = RewriteCallbackLambda(
                    inner, parameters.Skip(1).ToList(), outerScope, functionsByName, typeFieldsByName),
            };
        }
        finally
        {
            if (wasField) _transitionFieldRefs!.Add(lambda.Parameter);
        }
    }

    private (int Index, IReadOnlyList<TypeRef> Parameters) CallbackParameterTypes(
        CallExpr call,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var none = (-1, (IReadOnlyList<TypeRef>)Array.Empty<TypeRef>());

        if (_moduleAnalysis is null
            || ExpressionTypes.ResolveMemberPath(
                    call.Target,
                    scope.ToDictionary(pair => pair.Key, pair => ExpressionTypes.ScopeName(pair.Value, _moduleAnalysis!), StringComparer.Ordinal),
                    scope,
                    _moduleAnalysis) is not { } member)
            return none;
        if (IntrinsicCallSignatures.CollectionOperation(member.MemberName) is not { } contract)
            return none;
        if (!IntrinsicCallSignatures.Accepts(contract, call.Arguments.Count)) return none;
        if (contract.CallbackKind == CollectionCallbackKind.None) return none;

        if (_moduleAnalysis is null
            || ResolveOwnedType(member.Object, scope).Type is not { } receiver
            || IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, _moduleAnalysis)
                is not { Element: { } boundElement })
            return none;
        var element = boundElement.Type;

        return contract.CallbackKind switch
        {
            CollectionCallbackKind.Element => (contract.CallbackArgumentIndex, new[] { element }),
            CollectionCallbackKind.Fold when contract.SeedArgumentIndex >= 0
                    && contract.SeedArgumentIndex < call.Arguments.Count =>
                (contract.CallbackArgumentIndex, new[]
                {
                    TryResolveExprType(
                        call.Arguments[contract.SeedArgumentIndex], scope, functionsByName, typeFieldsByName)
                        ?? UnknownLambdaParameterType,
                    element,
                }),
            // `reduce` folds elements, so both stages are one.
            CollectionCallbackKind.Reduce => (contract.CallbackArgumentIndex, new[] { element, element }),
            _ => none,
        };
    }

    private bool TryRewriteUfcsCall(
        CallExpr written,
        MemberAccessExpr memberAccess,
        List<AstNode> arguments,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName,
        out AstNode rewritten)
    {
        rewritten = memberAccess;

        if (IntrinsicMemberCalls.IsReserved(memberAccess.MemberName))
            return false;

        if (!functionsByName.TryGetValue(memberAccess.MemberName, out var function))
            return false;

        var ownedReceiver = ResolveOwnedType(memberAccess.Object, scope);
        if (ownedReceiver.IsAuthoritative)
        {
            if (!LowersUfcsCallee(function))
                return false;

            var ownedSlot = _moduleAnalysis?.BindType(function.Params[0].Type);
            if (ownedReceiver.Type is null
                || ownedSlot is null
                || !ModuleAnalysis.SameType(ownedReceiver.Type, ownedSlot))
            {
                return false;
            }
        }
        else
        {
            var receiverType = TryResolveExprType(
                memberAccess.Object, scope, functionsByName, typeFieldsByName);
            if (receiverType is null || !LowersUfcsCall(function, receiverType))
                return false;
        }

        var rewrittenArguments = new List<AstNode>(arguments.Count + 1) { memberAccess.Object };
        rewrittenArguments.AddRange(arguments);
        rewritten = new CallExpr(new IdentifierExpr(function.Name, memberAccess.Location), rewrittenArguments, written.Location)
        {
            End = written.End,
        };
        return true;
    }

    private readonly record struct OwnedTypeResolution(bool IsAuthoritative, BoundType? Type);

    private OwnedTypeResolution ResolveOwnedResult(
        AstNode expr,
        IReadOnlyDictionary<string, TypeRef> scope)
    {
        if (_moduleAnalysis is null) return default;
        var namedScope = scope.ToDictionary(
            pair => pair.Key, pair => ExpressionTypes.ScopeName(pair.Value, _moduleAnalysis), StringComparer.Ordinal);
        if (!ExpressionTypes.OwnsBoundResult(expr, namedScope, _moduleAnalysis)) return default;
        return ResolveOwnedType(expr, scope) with { IsAuthoritative = true };
    }

    private CallExpr? HiddenVariantConstruction(ConstructExpr construct)
    {
        var parts = construct.Type.Name.Split('.');
        if (!_codeGenPath
            || parts.Length < 3
            || construct.Type.TypeArgs.Count > 0
            || _importBindings is null
            || _moduleLookup is null)
            return null;
        var owner = parts[^2];
        var prefix = string.Join(".", parts.Take(parts.Length - 2));
        if (_importBindings.Bind(prefix, owner) is not { } declaring
            || _variantDomains?.DomainOf(owner) is { DeclaringModule: var visible }
               && string.Equals(visible, declaring, StringComparison.Ordinal)
            || !_moduleLookup.TryGetValue(declaring, out var declaringModule)
            || LookupDomain(declaringModule, owner)?.Owner is not { } domain
            || domain.TypeParameters.Count > 0
            || domain.PayloadOf(parts[^1]) is not { } fields
            || construct.Assignments.Count != fields.Count
            || construct.Assignments.Any(a => a.Path.Count != 1 || a.IsMapEntry))
            return null;
        var byName = construct.Assignments.ToDictionary(a => a.Path[0], a => a.Value, StringComparer.Ordinal);
        if (fields.Any(f => !byName.ContainsKey(f.Name)))
            return null;
        return new CallExpr(
            new QualifiedIdentifierExpr(parts, construct.Location),
            fields.Select(f => byName[f.Name]).ToList(),
            construct.Location);
    }

    private TypeRef? ModuleQualifiedVariantType(AstNode value, IReadOnlyDictionary<string, TypeRef> scope) =>
        value is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 3 } }
            or QualifiedIdentifierExpr { Parts.Count: >= 3 }
            ? ResolveOwnedType(value, scope).Type?.Type
            : null;

    private OwnedTypeResolution ResolveOwnedType(
        AstNode expr,
        IReadOnlyDictionary<string, TypeRef> scope)
    {
        if (_moduleAnalysis is null) return default;
        var namedScope = scope.ToDictionary(
            pair => pair.Key, pair => ExpressionTypes.ScopeName(pair.Value, _moduleAnalysis), StringComparer.Ordinal);
        var boundTypes = new Dictionary<string, BoundType>(StringComparer.Ordinal);
        foreach (var pair in scope)
            if (_moduleAnalysis.BindType(pair.Value) is { } bound)
                boundTypes[pair.Key] = bound;
        var resolvedType = ExpressionTypes.Read(
            expr, namedScope, scope, boundTypes, _moduleAnalysis);
        return new OwnedTypeResolution(resolvedType is not null, resolvedType);
    }

    private TypeRef? TryResolveExprType(
        AstNode expr,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var ownedResult = ResolveOwnedResult(expr, scope);
        if (ownedResult.IsAuthoritative)
            return ownedResult.Type?.Type;

        switch (expr)
        {
            case IdentifierExpr id:
                return scope.TryGetValue(id.Name, out var type) ? type : null;
            case ConstructExpr construct:
                return construct.Type;
            case MemberAccessExpr member:
                return FieldTypeOf(
                    TryResolveExprType(member.Object, scope, functionsByName, typeFieldsByName),
                    member.MemberName,
                    typeFieldsByName);
            case QualifiedIdentifierExpr qualifiedPath:
                return TryResolveQualifiedPath(qualifiedPath, scope, typeFieldsByName)
                    ?? VariantValueUnionType(qualifiedPath.Parts, scope, functionsByName, typeFieldsByName);
            case IndexExpr index:
                return CollectionElementType(
                    TryResolveExprType(index.Collection, scope, functionsByName, typeFieldsByName));
            case CallExpr { Target: MemberAccessExpr projection } projectionCall
                when TemporalMembers.Of(
                         TryResolveExprType(
                             projection.Object, scope, functionsByName, typeFieldsByName)?.Name,
                         projection.MemberName) is { } component
                     && component.Arity == projectionCall.Arguments.Count:
                return new TypeRef(component.Result, [], projectionCall.Location);
            case CallExpr call when call.Target is IdentifierExpr id && functionsByName.TryGetValue(id.Name, out var function):
                return CallResultType(function);
            case CallExpr ufcsShaped
                when ufcsShaped.Target is MemberAccessExpr ufcsTarget
                    && functionsByName.TryGetValue(ufcsTarget.MemberName, out var ufcsFunction)
                    && ufcsFunction.Params.Count > 0
                    && TryResolveExprType(ufcsTarget.Object, scope, functionsByName, typeFieldsByName)
                        is { } ufcsReceiver
                    && TypeMatches(ufcsReceiver, ufcsFunction.Params[0].Type):
                return CallResultType(ufcsFunction);
            case CallExpr call when call.Target is QualifiedIdentifierExpr qid:
            {
                var qualifiedName = string.Join(".", qid.Parts);
                if (functionsByName.TryGetValue(qualifiedName, out var qFunction))
                    return CallResultType(qFunction);
                if (VariantValueUnionType(qid.Parts, scope, functionsByName, typeFieldsByName) is { } constructedUnion)
                    return constructedUnion;
                if (ConstructsAVariantPath(qid, scope))
                    return null;

                if (functionsByName.TryGetValue(qid.Parts[^1], out var lastPartFunction))
                    return CallResultType(lastPartFunction);
                return null;
            }
            case ExprStatement wrapped:
                return TryResolveExprType(wrapped.Expression, scope, functionsByName, typeFieldsByName);
            case LiteralExpr { Kind: LiteralKind.Boolean } literal:
                return BooleanType(literal.Location);
            default:
                return null;
        }
    }

    private bool ConstructsAVariantPath(
        QualifiedIdentifierExpr path, IReadOnlyDictionary<string, TypeRef> scope)
    {
        if (path.Parts.Count < 2 || _variantDomains is null) return false;
        if (scope.ContainsKey(path.Parts[0])) return false;

        var ownerIndex = path.Parts.Count - 2;
        if (ownerIndex > 0)
        {
            var prefix = string.Join(".", path.Parts.Take(ownerIndex));
            if (_visibleModuleQualifiers is null
                || !_visibleModuleQualifiers.Contains(prefix)) return false;
        }

        var domain = _variantDomains.DomainOf(path.Parts[ownerIndex]);
        return domain is not null && domain.Declares(path.Parts[^1]);
    }

    private TypeRef? CallResultType(FunctionDecl callee)
    {
        var location = callee.ReturnType.Location;
        var success = ExternContracts.GetSuccessType(callee);
        var rejects = ExternContracts.GetEffectiveRejects(callee);

        TypeRef? inner = null;
        if (_calleeEmits is not null
            && _calleeOwners is not null
            && _calleeOwners.TryGetValue(callee, out var owner)
            && _calleeEmits.TryGetValue((owner, callee.Name), out var emits))
            inner = emits && !(_hoistedRoot && rejects is null)
                ? new TypeRef("DomainOutcome", [success], location)
                : success;

        if (rejects is null)
            return inner;

        return new TypeRef("Result", [inner ?? success, rejects], location);
    }

    private RejectionHandling? HandlingFormOfSubject(
        AstNode subject,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        out VariantSubjectDomain? errors)
    {
        errors = null;
        var subjectApplication = SubjectApplicationLowerer.AppliedFunction(subject, _subjectFunction);
        if (subjectApplication is null && subject is not CallExpr)
            return null;
        if ((subjectApplication ?? CalledFunction((CallExpr)subject, scope, functionsByName)) is { } callee)
        {
            if (ExternContracts.GetEffectiveRejects(callee) is not { } rejects
                || _calleeOwners is null || !_calleeOwners.TryGetValue(callee, out var owner)
                || _calleeEmits is null || !_calleeEmits.TryGetValue((owner, callee.Name), out var emits)
                || _handlingScope is null || !_handlingScope.TryGetValue(owner, out var ownerModule))
                return null;
            var ownerDomains = _moduleAnalysis?.DomainsOfModule(ownerModule.Name)
                ?? VariantDomains.BuildIndex(ownerModule, null, _handlingScope);
            var form = RejectionSites.HandlingFormOf(callee, emits, ownerDomains, out var declared);
            if (form is not null && EmittedNamespaceOf(form.ErrorsModule) is { } errorsNs)
                form = form with { ErrorsNamespace = errorsNs };
            errors = SubjectDomainOf(declared) is { } calleeErrors ? calleeErrors with { Handling = true } : null;
            return form;
        }
        if (_moduleAnalysis is null || subject is not CallExpr call)
            return null;
        if (AliasCallHandling(call, out var aliasErrors) is { } aliasForm)
        {
            errors = aliasErrors;
            return aliasForm;
        }
        var namedScope = scope.ToDictionary(
            pair => pair.Key, pair => ExpressionTypes.ScopeName(pair.Value, _moduleAnalysis), StringComparer.Ordinal);
        if (TemporalRejectionSites.RejectingMember(call, namedScope, _moduleAnalysis) is not { } member
            || RejectionSites.HandlingFormOf(member, call.Location) is not { } conversion)
            return null;
        errors = SubjectDomainOf(VariantDomains.BuiltInErrorDomains.FirstOrDefault(d =>
            string.Equals(d.Name, conversion.Errors.Name, StringComparison.Ordinal)));
        return conversion;
    }

    private VariantSubjectDomain? CalleeResultDomain(
        AstNode subject,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName)
    {
        if (subject is not CallExpr call
            || CalledFunction(call, scope, functionsByName) is not { } callee
            || callee.ReturnType is not { TypeArgs.Count: 0 } returned
            || _calleeOwners is null || !_calleeOwners.TryGetValue(callee, out var owner)
            || string.Equals(owner, _rewrittenModuleName, StringComparison.Ordinal)
            || _moduleLookup is null || !_moduleLookup.TryGetValue(owner, out var ownerModule))
            return null;
        return LookupDomain(ownerModule, returned.Name);
    }

    private RejectionHandling? AliasCallHandling(CallExpr call, out VariantSubjectDomain? errors)
    {
        errors = null;
        if (_moduleAnalysis is null
            || !LandingSites.IsHandledAliasCall(call, _moduleAnalysis)
            || _moduleAnalysis.AliasCall(call.Target) is not { } plan
            || _moduleAnalysis.DeclarationOf(plan.AliasType) is not { Declaration: TypeAliasDecl alias } declaration
            || AliasRejectionKinds.HandledOwners(alias, declaration.Module, _moduleAnalysis) is not { } domains)
            return null;

        var parts = domains.Select(domain => new RejectionHandling(
            plan.AliasType.Type,
            TypeRef.Simple(domain.Name, call.Location),
            domain.DeclaringModule,
            domain.EffectiveVariants.Select(v => v.Name).ToList())
        {
            ErrorsNamespace = EmittedNamespaceOf(domain.DeclaringModule),
        }).ToList();
        var subjects = domains.Select(domain => SubjectDomainOf(domain)! with { Handling = true }).ToList();
        if (parts.Count == 1)
        {
            errors = subjects[0];
            return parts[0];
        }

        var merged = new VariantDomain(
            alias.Name, IsError: true, RejectionSites.DistinctByName(domains.SelectMany(d => d.EffectiveVariants)))
        {
            DeclaringModule = declaration.Module.Name,
        };
        errors = SubjectDomainOf(merged)! with { Handling = true, Parts = subjects };
        return new RejectionHandling(
            plan.AliasType.Type,
            TypeRef.Simple(alias.Name + ".CreateRejection", call.Location),
            declaration.Module.Name,
            merged.EffectiveVariants.Select(v => v.Name).ToList())
        {
            ErrorsNamespace = EmittedNamespaceOf(declaration.Module.Name),
            Owners = parts,
        };
    }

    private string? EmittedNamespaceOf(string? moduleName) =>
        moduleName is not null && _declaringNamespaces is not null
        && _declaringNamespaces.TryGetValue(moduleName, out var ns)
            ? ns
            : null;

    private static VariantSubjectDomain? SubjectDomainOf(VariantDomain? domain) =>
        domain is null
            ? null
            : new VariantSubjectDomain(
                domain.Name,
                new HashSet<string>(domain.EffectiveVariants.Select(v => v.Name), StringComparer.Ordinal),
                0,
                domain.DeclaringModule,
                domain);

    private FunctionDecl? CalledFunction(
        CallExpr call,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName)
    {
        switch (call.Target)
        {
            case IdentifierExpr id:
                return functionsByName.TryGetValue(id.Name, out var function) ? function : null;
            case QualifiedIdentifierExpr qid:
                if (functionsByName.TryGetValue(string.Join(".", qid.Parts), out var qualified))
                    return qualified;
                if (ConstructsAVariantPath(qid, scope))
                    return null;
                return functionsByName.TryGetValue(qid.Parts[^1], out var lastPart) ? lastPart : null;
            default:
                return null;
        }
    }

    private IReadOnlyList<FieldDecl> InstantiatedFields(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<string> typeParams,
        TypeRef instantiation,
        HashSet<TypeRef> synthesized)
    {
        if (typeParams.Count == 0 || instantiation.TypeArgs.Count != typeParams.Count)
            return fields;
        var arguments = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        for (var i = 0; i < typeParams.Count; i++)
            arguments[typeParams[i]] = instantiation.TypeArgs[i];
        TypeRef Substitute(TypeRef type)
        {
            if (type.TypeArgs.Count == 0)
                return arguments.TryGetValue(type.Name, out var argument) ? argument : type;
            var substituted = type.TypeArgs.Select(Substitute).ToList();
            if (!substituted.Where((argument, i) => !ReferenceEquals(argument, type.TypeArgs[i])).Any())
                return type;
            var built = type with { TypeArgs = substituted };
            synthesized.Add(built);
            return built;
        }
        return fields
            .Select(field => Substitute(field.Type) is var type && !ReferenceEquals(type, field.Type)
                ? field with { Type = type }
                : field)
            .ToList();
    }

    private TypeRef? FieldTypeOf(
        TypeRef? objectType,
        string memberName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        if (objectType is null)
            return null;

        if (_moduleAnalysis?.BindType(objectType) is { } boundObject
            && _moduleAnalysis.ResolveBaseType(boundObject)?.Base is { } objectBase
            && MapEntry.FieldOf(objectBase, memberName) is { } entryField)
            return entryField.Type;

        if (_fieldsByTypeRef is not null
            && _fieldsByTypeRef.TryGetValue(objectType, out var ownFields))
        {
            return ownFields.FirstOrDefault(f => f.Name == memberName)?.Type;
        }

        if (typeFieldsByName.TryGetValue(objectType.Name, out var fields))
            return fields.FirstOrDefault(f => f.Name == memberName)?.Type;

        var component = TemporalMembers.Of(objectType.Name, memberName);
        return component is null
            ? null
            : new TypeRef(component.Value.Result, [], objectType.Location);
    }

    private TypeRef? TryResolveQualifiedPath(
        QualifiedIdentifierExpr path,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        if (path.Parts.Count < 2)
            return null;

        TypeRef? current;
        int next;
        if (scope.TryGetValue(path.Parts[0], out var bound))
        {
            current = bound;
            next = 1;
        }
        else if (_moduleAnalysis?.ExampleRoot(path.Parts) is { } exampleRoot)
        {
            current = exampleRoot.Type;
            next = exampleRoot.Length;
        }
        else if (_moduleAnalysis is null
            && _exampleTypes is not null
            && _exampleTypes.TryGetValue($"{path.Parts[0]}.{path.Parts[1]}", out var exampleType))
        {
            current = exampleType;
            next = 2;
        }
        else
        {
            return null;
        }

        for (var i = next; i < path.Parts.Count; i++)
        {
            current = FieldTypeOf(current, path.Parts[i], typeFieldsByName);
            if (current is null)
                return null;
        }
        return current;
    }

    private static TypeRef? CollectionElementType(TypeRef? collectionType) => collectionType switch
    {
        { Name: "List", TypeArgs.Count: 1 } list => list.TypeArgs[0],
        _ => null,
    };

    private TypeRef? BinderType(AstNode pattern, TypeRef? type, string name)
    {
        switch (pattern)
        {
            case IdentifierExpr id:
                return string.Equals(id.Name, name, StringComparison.Ordinal) ? type : null;

            case SomeExpr some when type is { Name: "Option", TypeArgs.Count: 1 }:
                return BinderType(some.Value, type.TypeArgs[0], name);

            case CallExpr call when VariantFieldsFor(pattern, type) is { } positional:
                for (var i = 0; i < call.Arguments.Count && i < positional.Count; i++)
                    if (BinderType(call.Arguments[i], positional[i].Type, name) is { } found)
                        return found;
                return null;

            case ConstructExpr ctor when VariantFieldsFor(pattern, type) is { } named:
                foreach (var assignment in ctor.Assignments)
                {
                    if (assignment is not FieldAssignment { Path.Count: 1 } fa)
                        continue;
                    var field = named.FirstOrDefault(
                        f => string.Equals(f.Name, fa.Path[0], StringComparison.Ordinal));
                    if (field is not null && BinderType(fa.Value, field.Type, name) is { } found)
                        return found;
                }
                return null;

            default:
                return null;
        }
    }

    private IReadOnlyList<FieldDecl>? VariantFieldsFor(AstNode pattern, TypeRef? type)
    {
        var variant = MatchArmSubsumption.VariantName(pattern);
        var owner = ExpressionTypes.PatternUnionOwner(pattern, _moduleAnalysis) ?? type?.Name;
        return owner is null || variant is null ? null : LookupVariantFields(owner, variant);
    }

    private TypeRef? VariantValueUnionType(
        IReadOnlyList<string> parts,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        if (parts.Count != 2) return null;
        var union = parts[0];
        if (scope.ContainsKey(union)) return null;
        var domain = _variantDomains?.DomainOf(union);
        if (domain is null || !domain.Declares(parts[1])) return null;
        if (_importBindings?.Bind(union, parts[1]) is not null) return null;
        if (typeFieldsByName.ContainsKey(union)
            || functionsByName.ContainsKey(union)
            || (_aliasBaseByName is not null && _aliasBaseByName.ContainsKey(union)))
        {
            return null;
        }
        return TypeRef.Simple(union);
    }

    private string? ColorColorVariantOwner(
        IReadOnlyList<string> parts, Dictionary<string, TypeRef> scope)
    {
        if (!_csharpEmissionPath
            || _moduleAnalysis is null
            || parts.Count < 2
            || !scope.TryGetValue(parts[0], out var headType)
            // A value of the union's own type: C# reads the name as the type too.
            || headType.Name == parts[0]
            || !Binding.ValueHeadedQualifiedNames.IsColorColorVariant(parts, headType, _moduleAnalysis)
            || _variantDomains?.DomainOf(parts[0]) is not { DeclaringModule: { } declaringModule }
            || _declaringNamespaces is null
            || !_declaringNamespaces.TryGetValue(declaringModule, out var declaringNamespace))
        {
            return null;
        }
        return $"global::{declaringNamespace}.{parts[0]}";
    }

    private VariantSubjectDomain? AliasVariantValue(
        IReadOnlyList<string> parts,
        Dictionary<string, TypeRef> scope)
    {
        if (parts.Count != 2 || scope.ContainsKey(parts[0])
            || _aliasBaseByName is null
            || !_aliasBaseByName.TryGetValue(parts[0], out var alias))
        {
            return null;
        }
        var domain = TerminalDomain(alias);
        return domain is not null && domain.Variants.Contains(parts[1]) ? domain : null;
    }

    private AstNode QualifyVariantPattern(AstNode pattern, VariantSubjectDomain? domain)
    {
        if (domain is null)
            return pattern;
        if (domain.Parts is { } owners)
        {
            AstNode? only = null;
            foreach (var part in owners)
            {
                var qualified = QualifyVariantPattern(pattern, part);
                if (ReferenceEquals(qualified, pattern))
                    continue;
                if (only is not null)
                    return pattern;
                only = qualified;
            }
            return only ?? pattern;
        }
        // A case that binds qualifies its case; the name stays (#1241, D16).
        if (pattern is BindingPattern binding)
        {
            var matched = QualifyVariantPattern(binding.Case, domain);
            return ReferenceEquals(matched, binding.Case) ? binding : binding with { Case = matched };
        }
        var unionName = domain.UnionName;
        var variants = domain.Variants;
        var declaringModule = domain.DeclaringModule;
        var emittedUnion = EmittedUnionName(unionName, declaringModule);
        var isEnum = domain.Owner?.IsEnum == true;
        if (pattern is IdentifierExpr id && id.Name != "_" && variants.Contains(id.Name))
            return isEnum
                ? new QualifiedIdentifierExpr([emittedUnion, id.Name], id.Location)
                : new QualifiedIdentifierExpr([emittedUnion, "Variants", id.Name], id.Location) { ReRootedOnTheSubjectUnion = true };
        if (pattern is QualifiedIdentifierExpr { Parts.Count: >= 2 } qid
            && (qid.Parts[^2] != "Variants"
                || !isEnum && !(qid.ReRootedOnTheSubjectUnion || qid.Parts.Count == 3 && qid.Parts[0] == emittedUnion)
                || isEnum && _moduleAnalysis?.NamesCaseAsWritten(qid.Parts) == true)
            && variants.Contains(qid.Parts[^1])
            && QualifierNamesOwner(qid, domain))
            return isEnum
                ? new QualifiedIdentifierExpr([emittedUnion, qid.Parts[^1]], qid.Location)
                : new QualifiedIdentifierExpr([emittedUnion, "Variants", qid.Parts[^1]], qid.Location) { ReRootedOnTheSubjectUnion = true };
        if (pattern is ConstructExpr ctor)
        {
            var parts = ctor.Type.Name.Split('.');
            var variant = parts[^1];
            var alreadyQualified = ctor.Type.Name.StartsWith($"{emittedUnion}.Variants.", StringComparison.Ordinal);
            var ownerMatches = alreadyQualified || parts.Length < 2
                || QualifierNamesOwner(ctor, domain);
            if (ownerMatches && variants.Contains(variant))
            {
                var payload = domain.Owner?.PayloadOf(variant);
                return ctor with
                {
                    Type = alreadyQualified
                        ? ctor.Type
                        : ctor.Type with { Name = $"{emittedUnion}.Variants.{variant}" },
                    HolderWrittenByTheRewrite = !alreadyQualified || ctor.HolderWrittenByTheRewrite,
                    Assignments = ctor.Assignments
                        .Select(a => a.Path.Count == 1
                            ? a with
                            {
                                Value = QualifySubPattern(
                                    a.Value,
                                    payload?.FirstOrDefault(f => string.Equals(
                                        f.Name, a.Path[0], StringComparison.Ordinal))?.Type),
                            }
                            : a)
                        .ToList(),
                };
            }
        }
        if (pattern is CallExpr call)
        {
            var qualifiedTarget = QualifyVariantPattern(call.Target, domain);
            if (!ReferenceEquals(qualifiedTarget, call.Target) || NamesVariantOf(call, domain))
            {
                var payload = MatchArmSubsumption.VariantName(call) is { } variant
                    ? domain.Owner?.PayloadOf(variant)
                    : null;
                return call with
                {
                    Target = qualifiedTarget,
                    Arguments = call.Arguments
                        .Select((argument, i) => QualifySubPattern(
                            argument, payload is not null && i < payload.Count ? payload[i].Type : null))
                        .ToList(),
                };
            }
        }
        return pattern;
    }

    private AstNode QualifyPayloadPattern(
        AstNode pattern, VariantSubjectDomain? domain, BoundType? subject)
    {
        if (pattern is BindingPattern binding)
        {
            var matched = QualifyPayloadPattern(binding.Case, domain, subject);
            return ReferenceEquals(matched, binding.Case) ? binding : binding with { Case = matched };
        }
        if (subject is null || _moduleAnalysis?.ResolveBaseType(subject)?.Base is not { } resolved)
            return pattern;
        if (pattern is SomeExpr
            && resolved is
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                TypeArguments.Count: 1,
            })
        {
            return QualifySubPattern(pattern, resolved);
        }
        return domain is null && pattern is ConstructExpr ctor
            ? QualifyAggregatePattern(ctor, resolved)
            : pattern;
    }

    private ConstructExpr QualifyAggregatePattern(ConstructExpr ctor, BoundType aggregate)
    {
        if (_moduleAnalysis is not { } analysis)
            return ctor;
        var scalarMeaning = analysis.Typed.ScalarPatternOf(ctor);
        var scalar = scalarMeaning?.Scalar.Type.Name;
        if (ctor is { Bare: true, Type.Name.Length: 0 } && scalar is not null)
            ctor = ctor with { Type = ctor.Type with { Name = scalar } };
        var headless = ctor is { Bare: true, Type.Name.Length: 0 };
        var written = headless ? null : analysis.ConstructType(ctor.Type);
        var namesAggregate = headless || (written is not null
            ? analysis.ResolveBaseType(written)?.Base is { } writtenBase
              && ModuleAnalysis.SameType(writtenBase, aggregate)
            : string.Equals(
                analysis.BaseTypeName(ctor.Type), aggregate.Type.Name, StringComparison.Ordinal));
        var aggregateDeclared = aggregate.Identity as BoundTypeIdentity.Declared;
        var aggregateDeclaration = aggregateDeclared is not null
            && analysis.DeclarationOf(aggregate)?.Declaration is ShapeDecl or EntityDecl;
        if (_csharpEmissionPath && aggregateDeclaration && namesAggregate
            && aggregateDeclared is { } declared
            && (headless || !string.Equals(ctor.Type.Name, declared.Name, StringComparison.Ordinal)))
        {
            ctor = ctor with
            {
                Type = ctor.Type with
                {
                    Name = EmittedUnionName(declared.Name, declared.ModuleName),
                    TypeArgs = aggregate.Type.TypeArgs,
                },
            };
        }
        if (scalar is null && (!aggregateDeclaration || !namesAggregate))
            return ctor;
        BoundType? FieldType(string name) =>
            scalar is null ? analysis.MemberTypeOf(aggregate, name)
            : ScalarMemberPatterns.Reads(scalar, name)
                ? ScalarMemberPatterns.MemberTypeOf(
                    scalarMeaning!.Scalar, name, ctor.Location, analysis)
                : null;
        return ctor with
        {
            Assignments = ctor.Assignments
                .Select(a => a.Path.Count == 1
                             && (a.Value is ConstructExpr or CallExpr or SomeExpr or NoneExpr or QualifiedIdentifierExpr
                                     or BindingPattern
                                 || IsCaseName(a.Value)
                                 || PatternNeedsPrimitiveSubject(a.Value))
                             && FieldType(a.Path[0]) is { } fieldType
                    ? a with { Value = QualifySubPattern(a.Value, fieldType) }
                    : a)
                .ToList(),
        };
    }

    private static bool IsCaseName(AstNode node) =>
        node is IdentifierExpr { Name: not "_" } id && !Binding.ExpressionTypes.IsValueName(id.Name);

    private AstNode QualifySubPattern(AstNode subPattern, TypeRef? fieldType)
    {
        if (fieldType is null || _moduleAnalysis is null)
            return subPattern;
        return (subPattern is ConstructExpr or CallExpr or SomeExpr or NoneExpr or QualifiedIdentifierExpr
                   or BindingPattern || IsCaseName(subPattern))
               && (_moduleAnalysis.Typed.PatternSlotOf(subPattern) ?? _moduleAnalysis.BindType(fieldType)) is { } bound
            ? QualifySubPattern(subPattern, bound)
            : subPattern;
    }

    private AstNode QualifySubPattern(AstNode subPattern, BoundType fieldType)
    {
        if (_moduleAnalysis?.ResolveBaseType(fieldType) is not { } resolved)
            return subPattern;
        if (subPattern is BindingPattern binding)
        {
            var matched = QualifySubPattern(binding.Case, fieldType);
            return ReferenceEquals(matched, binding.Case) ? binding : binding with { Case = matched };
        }
        if (subPattern is ConstructExpr scalarPattern
            && _moduleAnalysis.Typed.ScalarPatternOf(scalarPattern) is not null)
            return QualifyAggregatePattern(scalarPattern, fieldType);
        var qualified = subPattern switch
        {
            SomeExpr some when resolved.Base is
                {
                    Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                    TypeArguments.Count: 1,
                }
                && (some.Value is ConstructExpr or CallExpr or SomeExpr or NoneExpr or QualifiedIdentifierExpr
                        or BindingPattern
                    || IsCaseName(some.Value)
                    || PatternNeedsPrimitiveSubject(some.Value)) =>
                some with { Value = QualifySubPattern(some.Value, resolved.Base.TypeArguments[0]) },
            ConstructExpr ctor when _moduleAnalysis.DeclarationOf(resolved.Base)?.Declaration
                    is ShapeDecl or EntityDecl =>
                QualifyAggregatePattern(ctor, resolved.Base),
            ConstructExpr or CallExpr or QualifiedIdentifierExpr =>
                QualifyVariantPattern(subPattern, ResolveVariantDomain(resolved)),
            IdentifierExpr when IsCaseName(subPattern) =>
                QualifyVariantPattern(subPattern, ResolveVariantDomain(resolved)),
            _ => subPattern,
        };
        return _csharpEmissionPath ? ThroughAliasValue(qualified, resolved, subPattern) : qualified;
    }

    private bool HiddenOnEmission(string unionName, string? declaringModule) =>
        _codeGenPath && HiddenHere(unionName, declaringModule);

    private bool HiddenHere(string unionName, string? declaringModule) =>
        declaringModule is not null
        && !string.Equals(declaringModule, _rewrittenModuleName, StringComparison.Ordinal)
        && !string.Equals(
            _variantDomains?.DomainOf(unionName)?.DeclaringModule, declaringModule, StringComparison.Ordinal);

    private string EmittedUnionName(
        string unionName, string? declaringModule)
    {
        var shadowed = _patternValueNames?.ContainsKey(unionName) == true;
        if (!_csharpEmissionPath && !HiddenOnEmission(unionName, declaringModule)
            || declaringModule is null
            || string.Equals(declaringModule, _rewrittenModuleName, StringComparison.Ordinal) && !shadowed
            || _declaringNamespaces is null
            || !_declaringNamespaces.TryGetValue(declaringModule, out var declaringNamespace))
        {
            return unionName;
        }
        return $"global::{declaringNamespace}.{unionName}";
    }

    private VariantSubjectDomain? ResolveVariantDomain(TypeRef? type, SubjectAlias viaAlias)
    {
        if (type is null || _unionVariants is null)
            return null;

        if (viaAlias.OutranksVisibleNames)
            return TerminalDomain(viaAlias.Entry);

        if (_unionVariants.TryGetValue(type.Name, out var direct))
        {
            var owner = _variantDomains?.DomainOf(type.Name);
            return new VariantSubjectDomain(
                type.Name, direct, 0, owner?.DeclaringModule, owner);
        }

        return TerminalDomain(viaAlias.Entry);
    }

    private VariantSubjectDomain? ColumnDomain(
        AstNode input, TypeRef? type, IReadOnlyDictionary<string, TypeRef> scope)
    {
        var byName = ResolveVariantDomain(type, SubjectAliasEntry(type));
        return ResolveOwnedType(input, scope).Type is { } owned
               && _moduleAnalysis?.ResolveBaseType(owned) is { Base.Identity: BoundTypeIdentity.Declared declared } resolved
               && !string.Equals(byName?.DeclaringModule, declared.ModuleName, StringComparison.Ordinal)
               && ResolveVariantDomain(resolved) is { } byDeclaration
            ? byDeclaration
            : byName;
    }

    private VariantSubjectDomain? ResolveVariantDomain(ResolvedBoundType? resolved)
    {
        if (resolved is null || _unionVariants is null)
            return null;

        if (resolved.Base.Identity is BoundTypeIdentity.Declared declared
            && _moduleLookup is not null
            && _moduleLookup.TryGetValue(declared.ModuleName, out var owner))
        {
            return LookupDomain(owner, declared.Name) is { } domain
                ? domain with { AliasHops = resolved.AliasHops }
                : null;
        }

        if (resolved.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
            && _unionVariants.TryGetValue(builtIn.Name, out var variants))
        {
            var domainOwner = _variantDomains?.DomainOf(builtIn.Name);
            return new VariantSubjectDomain(
                builtIn.Name, variants, resolved.AliasHops,
                domainOwner?.DeclaringModule, domainOwner);
        }

        return null;
    }

    private VariantSubjectDomain? TerminalDomain(AliasEntry? entry)
    {
        if (entry is null || string.IsNullOrEmpty(entry.UltimateBase.Name))
            return null;

        var terminal = LookupDomain(entry.UltimateOwner, entry.UltimateBase.Name);
        return terminal is null ? null : terminal with { AliasHops = entry.Depth };
    }

    private VariantSubjectDomain? LookupDomain(ModuleDecl scopeModule, string name)
    {
        var index = string.Equals(scopeModule.Name, _rewrittenModuleName, StringComparison.Ordinal)
            ? _variantDomains
            : DomainsVisibleIn(scopeModule.Name);
        var found = index?.DomainOf(name);
        return found is null
            ? null
            : new VariantSubjectDomain(
                found.Name,
                new HashSet<string>(found.EffectiveVariants.Select(v => v.Name), StringComparer.Ordinal),
                0,
                found.DeclaringModule,
                found);
    }

    private VariantDomainIndex? DomainsVisibleIn(string moduleName)
    {
        if (_moduleAnalysis?.DomainsOfModule(moduleName) is { } shared)
            return shared;
        if (_domainsByModule is null || _moduleLookup is null)
            return null;
        if (_domainsByModule.TryGetValue(moduleName, out var cached))
            return cached;
        if (!_moduleLookup.TryGetValue(moduleName, out var declaring))
            return null;
        var built = VariantDomains.BuildIndex(declaring, null, _moduleLookup);
        _domainsByModule[moduleName] = built;
        return built;
    }

    private sealed record VariantSubjectDomain(
        string UnionName, HashSet<string> Variants, int AliasHops, string? DeclaringModule,
        VariantDomain? Owner = null, bool Handling = false, IReadOnlyList<VariantSubjectDomain>? Parts = null);

    private Dictionary<string, TypeRef> ArmScope(
        Dictionary<string, TypeRef> scope, AstNode pattern, VariantSubjectDomain? domain,
        TypeRef? subjectType = null)
    {
        if (pattern is BindingPattern binding)
        {
            var inner = ArmScope(scope, binding.Case, domain, subjectType);
            var bindingScope = ReferenceEquals(inner, scope) ? CopyScope(scope) : inner;
            bindingScope[binding.Name.Name] = CaseBinderType(binding.Case, domain, subjectType) ?? UnresolvedArmBindingType;
            return bindingScope;
        }
        var bindsAnything = false;
        foreach (var _ in Binding.ExpressionTypes.ArmBoundNames(pattern))
        {
            bindsAnything = true;
            break;
        }
        if (!bindsAnything)
            return scope;

        var armScope = CopyScope(scope);
        var variantName = MatchArmSubsumption.VariantName(pattern);
        var payload = variantName is null ? null : domain?.Owner?.PayloadOf(variantName);

        void Bind(string name, TypeRef? type)
        {
            if (name == "_") return;
            armScope[name] = type ?? UnresolvedArmBindingType;
        }

        void BindNested(AstNode subPattern, TypeRef? fieldType)
        {
            foreach (var nested in Binding.ExpressionTypes.ArmBoundNames(subPattern))
                Bind(nested, BinderType(subPattern, fieldType, nested));
        }

        switch (pattern)
        {
            case CallExpr call:
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var fieldType = payload is not null && i < payload.Count ? payload[i].Type : null;
                    if (call.Arguments[i] is IdentifierExpr id)
                        Bind(id.Name, fieldType);
                    else
                        BindNested(call.Arguments[i], fieldType);
                }
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                {
                    if (assignment is FieldAssignment { Path.Count: 1 } fa && fa.Value is IdentifierExpr id)
                        Bind(id.Name, payload?.FirstOrDefault(f => f.Name == fa.Path[0])?.Type);
                    else if (assignment is FieldAssignment nested)
                        BindNested(nested.Value, nested.Path.Count == 1
                            ? payload?.FirstOrDefault(f => f.Name == nested.Path[0])?.Type
                            : null);
                }
                break;
            case SomeExpr some:
                if (some.Value is IdentifierExpr bound) Bind(bound.Name, BinderType(some, subjectType, bound.Name));
                else BindNested(some.Value, subjectType is { Name: "Option", TypeArgs.Count: 1 } option
                    ? option.TypeArgs[0]
                    : null);
                break;
        }
        return armScope;
    }

    private TypeRef? CaseBinderType(AstNode matched, VariantSubjectDomain? domain, TypeRef? subjectType)
    {
        if (matched is IdentifierExpr { Name: "_" } or SomeExpr or NoneExpr or ConstructExpr { Bare: true })
            return subjectType;
        if (MatchArmSubsumption.VariantName(matched) is not { } variant
            || domain?.Owner is not { } owner
            || !owner.Declares(variant))
            return null;
        if (domain.Owner.IsEnum)
            return subjectType;
        var caseType = new TypeRef($"{domain.UnionName}.{variant}", [], matched.Location);
        if (_fieldsByTypeRef is not null && owner.PayloadOf(variant) is { } payload)
            _fieldsByTypeRef[caseType] = payload;
        (_caseBinderDomains ??= new Dictionary<TypeRef, VariantSubjectDomain>(TypeRefIdentity.Instance))[caseType] = domain;
        return caseType;
    }

    private AstNode MaybeUnwrapMatchSubject(
        MatchExpr match,
        AstNode loweredSubject,
        TypeRef? subjectType,
        AliasEntry? subjectAlias,
        int? ownedAliasHops,
        VariantSubjectDomain? domain,
        IReadOnlyList<MatchArm> qualifiedArms,
        int optionAliasHops)
    {
        if (!_codeGenPath)
            return loweredSubject;

        if (optionAliasHops > 0 && qualifiedArms.Any(a => a.Pattern is SomeExpr or NoneExpr))
            return UnwrapAlias(loweredSubject, optionAliasHops, match.Subject.Location);

        if (domain is { AliasHops: > 0 } aliased
            && qualifiedArms.Any(a => NamesVariantOf(a.Pattern, aliased)))
        {
            return UnwrapAlias(loweredSubject, aliased.AliasHops, match.Subject.Location);
        }

        var primitiveAliasHops = ownedAliasHops ?? subjectAlias?.Depth ?? 0;
        if (subjectType is not null && primitiveAliasHops > 0
            && match.Arms.Any(a => PatternNeedsPrimitiveSubject(a.Pattern)))
        {
            return UnwrapAlias(loweredSubject, primitiveAliasHops, match.Subject.Location);
        }

        return loweredSubject;
    }

    private bool HoldsTheWholeValue(AstNode pattern, ResolvedBoundType? subject = null) =>
        Binding.ExpressionTypes.TopBinder(pattern) is not null
        || pattern is BindingPattern { Case: ConstructExpr }
           && (subject is null || _moduleAnalysis?.IsRecord(subject.Base) == true)
        || pattern is BindingPattern { Case: var @case }
           && _moduleAnalysis?.Typed.ScalarPatternOf(@case) is not null;

    private AstNode ThroughAliasValue(AstNode pattern, ResolvedBoundType subject, AstNode? source = null)
    {
        source ??= pattern;
        if (_moduleAnalysis is { } analysis
            && analysis.Typed.ScalarPatternOf(source) is not null)
            return pattern;
        var overOption = subject.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" };
        var wrapped = pattern;
        for (var i = subject.AliasPath.Count - 2; i >= 0; i--)
        {
            var alias = subject.AliasPath[i];
            var type = _csharpEmissionPath && alias.Identity is BoundTypeIdentity.Declared declared
                ? alias.Type with { Name = EmittedUnionName(declared.Name, declared.ModuleName) }
                : alias.Type;
            wrapped = new ConstructExpr(
                type,
                [new FieldAssignment(["Value"], wrapped, source.Location)],
                source.Location) { End = source.End, OptionAliasWrap = overOption };
        }
        return wrapped;
    }

    private static bool NamesVariantOf(AstNode pattern, VariantSubjectDomain domain) =>
        domain.Owner?.IsEnum == true
            ? pattern is QualifiedIdentifierExpr { Parts.Count: 2 } member
              && NamesOwner(member.Parts[0], domain.UnionName)
              && domain.Variants.Contains(member.Parts[1])
            : NamesVariantOf(pattern, domain.UnionName);

    private static bool NamesOwner(string emitted, string unionName) =>
        emitted == unionName || emitted.EndsWith($".{unionName}", StringComparison.Ordinal);

    private static bool NamesVariantOf(AstNode pattern, string unionName) => pattern switch
    {
        QualifiedIdentifierExpr { Parts.Count: 3 } qid =>
            (qid.Parts[0] == unionName
             || qid.Parts[0].EndsWith($".{unionName}", StringComparison.Ordinal))
            && qid.Parts[1] == "Variants",
        ConstructExpr ctor =>
            ctor.Type.Name.StartsWith($"{unionName}.Variants.", StringComparison.Ordinal)
            // Only the rewrite writes a dotted owner, and it spells it globally.
            || ctor.Type.Name.StartsWith("global::", StringComparison.Ordinal)
               && ctor.Type.Name.IndexOf($".{unionName}.Variants.", StringComparison.Ordinal) >= 0,
        CallExpr call => NamesVariantOf(call.Target, unionName),
        _ => false,
    };

    private AliasEntry? AliasChainOf(TypeRef? type) => SubjectAliasEntry(type).Entry;

    private static AstNode UnwrapAlias(AstNode subject, int depth, SourceLocation location)
    {
        for (var i = 0; i < depth; i++)
            subject = new MemberAccessExpr(subject, "Value", location);
        return subject;
    }

    private static bool IsComparisonOperator(string op) =>
        op is "==" or "!=" or "<" or "<=" or ">" or ">=";

    private sealed record AliasEntry(
        TypeRef Base, TypeRef UltimateBase, int Depth, ModuleDecl Owner, ModuleDecl UltimateOwner);

    private Dictionary<string, AliasEntry> BuildVisibleAliasIndex(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        var lookup = moduleLookup
            ?? (allModules is not null ? BuildModuleLookup(allModules) : null);

        var scopes = new Dictionary<string, AliasScope>(StringComparer.Ordinal);
        AliasScope ScopeOf(ModuleDecl m)
        {
            if (scopes.TryGetValue(m.Name, out var cached))
                return cached;
            var built = BuildAliasScope(m, lookup);
            scopes[m.Name] = built;
            return built;
        }

        var consumerScope = ScopeOf(module);
        var index = new Dictionary<string, AliasEntry>(StringComparer.Ordinal);

        var byTypeRef = new Dictionary<TypeRef, AliasEntry>(TypeRefIdentity.Instance);
        var notAlias = new HashSet<TypeRef>(TypeRefIdentity.Instance);
        var fieldsByTypeRef = new Dictionary<TypeRef, IReadOnlyList<FieldDecl>>(TypeRefIdentity.Instance);

        var aggregates = new Dictionary<string, Dictionary<string, (IReadOnlyList<FieldDecl> Fields, IReadOnlyList<string> TypeParams, ModuleDecl Owner)>>(StringComparer.Ordinal);
        Dictionary<string, (IReadOnlyList<FieldDecl> Fields, IReadOnlyList<string> TypeParams, ModuleDecl Owner)> AggregatesOf(ModuleDecl m)
        {
            if (aggregates.TryGetValue(m.Name, out var cached))
                return cached;
            var built = new Dictionary<string, (IReadOnlyList<FieldDecl>, IReadOnlyList<string>, ModuleDecl)>(StringComparer.Ordinal);
            foreach (var (d, o) in VisibleDeclarations(m, allModules, moduleLookup))
            {
                var (name, fields, typeParams) = d switch
                {
                    ShapeDecl sd => (sd.Name, (IReadOnlyList<FieldDecl>?)sd.Fields, sd.TypeParams),
                    EntityDecl ed => (ed.Name, ed.Fields, ed.TypeParams),
                    TraitDecl td => (td.Name, td.Fields, (IReadOnlyList<string>)Array.Empty<string>()),
                    _ => (null, null, null),
                };
                if (name is not null && fields is not null && typeParams is not null && !built.ContainsKey(name))
                    built[name] = (fields, typeParams, o);
            }
            aggregates[m.Name] = built;
            return built;
        }

        var pending = new Queue<(TypeRef Type, ModuleDecl Owner)>();
        var synthesized = new HashSet<TypeRef>(TypeRefIdentity.Instance);
        void SeedType(TypeRef? type, ModuleDecl owner)
        {
            if (type is null || string.IsNullOrEmpty(type.Name))
                return;
            if (!byTypeRef.ContainsKey(type) && !notAlias.Contains(type))
            {
                if (ResolveChain(owner, type.Name, ScopeOf, lookup) is { } resolved)
                    byTypeRef[type] = resolved;
                else
                    notAlias.Add(type);
            }
            if (!fieldsByTypeRef.ContainsKey(type))
                pending.Enqueue((type, owner));
            foreach (var argument in type.TypeArgs)
                SeedType(argument, owner);
        }

        var exampleTypes = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        void SeedExamples(string name, IReadOnlyList<ExampleBlock> examples, ModuleDecl owner, SourceLocation location)
        {
            if (examples.Count == 0)
                return;
            var self = TypeRef.Simple(name, location);
            SeedType(self, owner);
            foreach (var example in examples)
            {
                var key = $"{name}.{example.Name}";
                if (example.Type is { } spelled)
                    SeedType(spelled, owner);
                if (!exampleTypes.ContainsKey(key))
                    exampleTypes[key] = example.Type ?? self;
            }
        }

        if (_variantDomains is not null)
        {
            foreach (var domain in _variantDomains.Domains)
            {
                var declaring = domain.DeclaringModule is not null && lookup is not null
                    && lookup.TryGetValue(domain.DeclaringModule, out var domainOwner)
                        ? domainOwner
                        : module;
                foreach (var variant in domain.EffectiveVariants)
                    foreach (var payload in variant.Fields)
                        SeedType(payload.Type, declaring);
            }
        }

        foreach (var (decl, owner) in VisibleDeclarations(module, allModules, moduleLookup))
        {
            switch (decl)
            {
                case ShapeDecl sd:
                    foreach (var f in sd.Fields) SeedType(f.Type, owner);
                    SeedExamples(sd.Name, sd.Examples, owner, sd.Location);
                    break;
                case EntityDecl ed:
                    foreach (var f in ed.Fields) SeedType(f.Type, owner);
                    SeedExamples(ed.Name, ed.Examples, owner, ed.Location);
                    break;
                case TraitDecl td:
                    foreach (var f in td.Fields) SeedType(f.Type, owner);
                    break;
                case FunctionDecl fd:
                    SeedType(fd.ReturnType, owner);
                    foreach (var parameter in fd.Params)
                        SeedType(parameter.Type, owner);
                    break;
            }
        }

        while (pending.Count > 0)
        {
            var (type, owner) = pending.Dequeue();
            if (fieldsByTypeRef.ContainsKey(type))
                continue;
            if (!AggregatesOf(owner).TryGetValue(type.Name, out var hit))
                continue;
            var fields = synthesized.Contains(type)
                ? hit.Fields
                : InstantiatedFields(hit.Fields, hit.TypeParams, type, synthesized);
            fieldsByTypeRef[type] = fields;
            foreach (var f in fields)
                SeedType(f.Type, hit.Owner);
        }

        _aliasByTypeRef = byTypeRef;
        _notAliasByTypeRef = notAlias;
        _fieldsByTypeRef = fieldsByTypeRef;
        _exampleTypes = exampleTypes;
        foreach (var pair in consumerScope.Visible)
        {
            if (ResolveChain(module, pair.Key, ScopeOf, lookup) is { } resolved)
                index[pair.Key] = resolved;
        }

        return index;
    }

    private static AliasEntry? ResolveChain(
        ModuleDecl startModule,
        string name,
        Func<ModuleDecl, AliasScope> scopeOf,
        IReadOnlyDictionary<string, ModuleDecl>? lookup)
    {
        var startScope = scopeOf(startModule);
        if (!startScope.Visible.TryGetValue(name, out var first))
            return null;

        var poisoned = false;
        var ultimate = first.Base;
        var ultimateOwner = first.Owner;

        (object? Domain, TypeRef? AliasBase, string? DeclaringModule) Step(AliasScope scope, string current)
        {
            if (scope.Poisoned.Contains(current))
            {
                poisoned = true;
                return (null, null, null);
            }
            if (!scope.Visible.TryGetValue(current, out var link))
                return (null, null, null);
            ultimate = link.Base;
            ultimateOwner = link.Owner;
            return (null, link.Base, link.Owner.Name);
        }

        VariantDomains.ResolveThroughAliases<object>(
            name,
            startModule.Name,
            stepAtHome: current => Step(startScope, current),
            stepInDeclaringModule: (current, scopeModule) =>
                lookup is not null && lookup.TryGetValue(scopeModule, out var owner)
                    ? Step(scopeOf(owner), current)
                    : (null, null, null),
            out var depth);

        return poisoned || depth == 0
            ? null
            : new AliasEntry(first.Base, ultimate, depth, first.Owner, ultimateOwner);
    }

    private sealed class TypeRefIdentity : IEqualityComparer<TypeRef>
    {
        public static readonly TypeRefIdentity Instance = new();
        public bool Equals(TypeRef? x, TypeRef? y) => ReferenceEquals(x, y);
        public int GetHashCode(TypeRef obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private sealed class FunctionDeclIdentity : IEqualityComparer<FunctionDecl>
    {
        public static readonly FunctionDeclIdentity Instance = new();
        public bool Equals(FunctionDecl? x, FunctionDecl? y) => ReferenceEquals(x, y);
        public int GetHashCode(FunctionDecl obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private sealed record AliasScope(
        Dictionary<string, AliasLink> Visible,
        HashSet<string> Poisoned);

    private sealed record AliasLink(TypeRef Base, ModuleDecl Owner);

    private static AliasScope BuildAliasScope(
        ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl>? lookup)
    {
        var visible = new Dictionary<string, AliasLink>(StringComparer.Ordinal);
        var poisoned = new HashSet<string>(StringComparer.Ordinal);

        void Add(TypeAliasDecl alias, ModuleDecl owner)
        {
            if (string.IsNullOrEmpty(alias.Name))
                return;
            if (poisoned.Contains(alias.Name))
                return;
            if (!visible.TryGetValue(alias.Name, out var existing))
            {
                visible[alias.Name] = new AliasLink(alias.BaseType, owner);
                return;
            }
            if (!TypeRef.StructurallyEquals(existing.Base, alias.BaseType))
            {
                poisoned.Add(alias.Name);
                visible.Remove(alias.Name);
            }
        }

        foreach (var (decl, owner) in VisibleDeclarations(module, allModules: null, lookup))
            if (decl is TypeAliasDecl a)
                Add(a, owner);

        return new AliasScope(visible, poisoned);
    }

    internal static HashSet<string> ModuleQualifiers(ModuleDecl module)
    {
        var qualifiers = new HashSet<string>(StringComparer.Ordinal) { module.Name };
        foreach (var import in module.Imports)
            qualifiers.UnionWith(ImportBindings.QualifiersOf(import));
        return qualifiers;
    }

    internal static IEnumerable<(AstNode Decl, ModuleDecl Owner)> VisibleDeclarations(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        foreach (var decl in module.Declarations)
            yield return (decl, module);

        var lookup = moduleLookup
            ?? (allModules is not null ? BuildModuleLookup(allModules) : null);
        if (lookup is null)
            yield break;

        foreach (var import in module.Imports)
        {
            if (!lookup.TryGetValue(import.ModulePath, out var imported)
                || ReferenceEquals(imported, module))
                continue;
            var filter = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var decl in imported.Declarations)
                if ((filter is null || filter.Contains(DeclaredName(decl) ?? string.Empty))
                    && VisibilityRules.IsImportable(decl))
                    yield return (decl, imported);
        }
    }

    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> VisibleCalleeCapabilities(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        var capabilities = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (decl, _) in VisibleDeclarations(module, allModules, moduleLookup))
        {
            if (decl is FunctionDecl { Kind: FunctionKind.Contextual } contextual
                && contextual.Capabilities.Count > 0
                && !capabilities.ContainsKey(contextual.Name))
            {
                capabilities[contextual.Name] = contextual.Capabilities;
            }
        }
        return capabilities;
    }

    internal static IReadOnlyCollection<string> VisibleReceiverCallees(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var callees = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (decl, _) in VisibleDeclarations(module, allModules, moduleLookup))
            if (decl is FunctionDecl function && seen.Add(function.Name) && LowersUfcsCallee(function))
                callees.Add(function.Name);
        return callees;
    }

    private static string? DeclaredName(AstNode decl) => decl switch
    {
        ShapeDecl s => s.Name,
        EntityDecl e => e.Name,
        TraitDecl t => t.Name,
        TypeAliasDecl a => a.Name,
        FunctionDecl f => f.Name,
        _ => null,
    };

    private static TypeRef BooleanType(SourceLocation location) =>
        TypeRef.Simple("Boolean", location);

    private SubjectAlias SubjectAliasEntry(TypeRef? subjectType)
    {
        if (subjectType is not null && _aliasByTypeRef is not null
            && _aliasByTypeRef.TryGetValue(subjectType, out var byIdentity))
        {
            return SubjectAlias.ByIdentity(byIdentity);
        }
        if (subjectType is not null && _notAliasByTypeRef?.Contains(subjectType) == true)
            return SubjectAlias.None;

        return subjectType is not null && _aliasBaseByName is not null
            && _aliasBaseByName.TryGetValue(subjectType.Name, out var entry)
            ? SubjectAlias.ByName(entry)
            : SubjectAlias.None;
    }

    private readonly record struct SubjectAlias(AliasEntry? Entry, bool OutranksVisibleNames)
    {
        public static SubjectAlias None => default;

        public static SubjectAlias ByIdentity(AliasEntry entry) => new(entry, true);

        public static SubjectAlias ByName(AliasEntry entry) => new(entry, false);
    }

    private static bool ResolvesToBoolean(TypeRef type, AliasEntry? viaEntry)
    {
        if (type.TypeArgs.Count > 0)
            return false;
        if (string.Equals(type.Name, "Boolean", StringComparison.Ordinal))
            return true;
        return viaEntry is not null
            && viaEntry.UltimateBase.TypeArgs.Count == 0
            && string.Equals(viaEntry.UltimateBase.Name, "Boolean", StringComparison.Ordinal);
    }

    private static bool SameChain(AliasEntry a, AliasEntry b) =>
        a.Depth == b.Depth
        && string.Equals(a.UltimateBase.Name, b.UltimateBase.Name, StringComparison.Ordinal)
        && string.Equals(a.UltimateOwner.Name, b.UltimateOwner.Name, StringComparison.Ordinal);

    private (AstNode Left, AstNode Right) UnwrapAliasComparisonOperands(
        BinaryExpr binary,
        AstNode left,
        AstNode right,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        if (!_csharpEmissionPath || _aliasBaseByName is null || !IsComparisonOperator(binary.Operator))
            return (left, right);

        var leftType = TryResolveExprType(left, scope, functionsByName, typeFieldsByName);
        var rightType = TryResolveExprType(right, scope, functionsByName, typeFieldsByName);
        var leftChain = AliasChainOf(leftType);
        var rightChain = AliasChainOf(rightType);

        if (leftChain is not null && rightChain is not null
            && string.Equals(leftType!.Name, rightType!.Name, StringComparison.Ordinal)
            && SameChain(leftChain, rightChain))
            return (left, right);

        if (leftChain is not null)
            left = UnwrapAlias(left, leftChain.Depth, left.Location);
        if (rightChain is not null)
            right = UnwrapAlias(right, rightChain.Depth, right.Location);
        return (left, right);
    }

    private static bool PatternNeedsPrimitiveSubject(AstNode pattern) =>
        ComparisonPatterns.IsLeadingOperatorPattern(pattern)
        || pattern is LiteralExpr;

    private (AstNode Var, int Hops) RewriteTableInputVar(
        AstNode inputVar, Dictionary<string, TypeRef> scope)
    {
        if (!_codeGenPath || _aliasBaseByName is null)
            return (inputVar, 0);
        if (inputVar is IdentifierExpr id
            && scope.TryGetValue(id.Name, out var type))
        {
            if (AliasChainOf(type) is { } chain)
                return (UnwrapAlias(id, chain.Depth, id.Location), chain.Depth);
            if (ResolveOwnedType(id, scope).Type is { } bound
                && _moduleAnalysis?.ResolveBaseType(bound) is { AliasHops: > 0 and var hops })
                return (UnwrapAlias(id, hops, id.Location), hops);
        }
        return (inputVar, 0);
    }

    private bool QualifierNamesOwner(AstNode pattern, VariantSubjectDomain domain) =>
        _moduleAnalysis is not null
        && (_csharpEmissionPath || HiddenOnEmission(domain.UnionName, domain.DeclaringModule)
            ? _moduleAnalysis.HandlingQualifierNames(pattern, domain.UnionName, domain.DeclaringModule)
            : _moduleAnalysis.PatternQualifierNames(pattern, domain.UnionName, domain.DeclaringModule)
              && _moduleAnalysis.PatternQualifierNames(
                  new QualifiedIdentifierExpr([domain.UnionName, "_"], pattern.Location),
                  domain.UnionName,
                  domain.DeclaringModule));

    private static void CollectPatternBindings(AstNode pattern, List<string> into)
    {
        switch (pattern)
        {
            case CallExpr call:
                foreach (var argument in call.Arguments)
                {
                    if (argument is IdentifierExpr { Name: not "_" } positional)
                        into.Add(positional.Name);
                    else
                        CollectPatternBindings(argument, into);
                }
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                {
                    if (assignment.Value is IdentifierExpr { Name: not "_" } named)
                        into.Add(named.Name);
                    else
                        CollectPatternBindings(assignment.Value, into);
                }
                break;
        }
    }

    private List<string>? ShadowTransitionFields(IEnumerable<AstNode> patterns, string? valueBinding = null)
    {
        if (_transitionFieldRefs is null)
            return null;

        var bindings = new List<string>();
        foreach (var pattern in patterns)
            CollectPatternBindings(pattern, bindings);
        if (valueBinding is not null)
            bindings.Add(valueBinding);

        List<string>? removed = null;
        foreach (var name in bindings)
            if (_transitionFieldRefs.Remove(name))
                (removed ??= []).Add(name);
        return removed;
    }

    private void RestoreShadowedTransitionFields(List<string>? removed)
    {
        if (removed is null)
            return;
        foreach (var name in removed)
            _transitionFieldRefs!.Add(name);
    }

    private static bool TypeMatches(TypeRef left, TypeRef right) =>
        TypeRef.StructurallyEquals(left, right);

    private static bool LowersUfcsCallee(FunctionDecl function) =>
        function.Params.Count > 0
        && function.Kind != FunctionKind.Extern
        && (function.Kind == FunctionKind.Pure
            || !FunctionSurface.EmitsAsExtensionMethod(function));

    internal static bool LowersUfcsCall(FunctionDecl function, TypeRef receiverType) =>
        LowersUfcsCallee(function)
        && TypeMatches(receiverType, function.Params[0].Type);

    [System.Flags]
    internal enum ReceiverMember
    {
        None = 0,
        Field = 1,
        Function = 2,
    }

    internal static bool ResolvesOnReceiver(
        FunctionDecl function, TypeRef receiverType, IReadOnlyList<TypeRef> receiverTraits,
        Naming.EmitContext emitContext)
    {
        if (LowersUfcsCall(function, receiverType))
            return true;
        if (function.Kind == FunctionKind.Extern || function.Params.Count == 0)
            return false;
        if (!FunctionSurface.EmitsAsExtensionMethod(function, emitContext))
            return false;
        if (TypeMatches(receiverType, function.Params[0].Type))
            return true;
        foreach (var trait in receiverTraits)
            if (TypeMatches(trait, function.Params[0].Type))
                return true;
        return false;
    }

    internal static Dictionary<string, ReceiverMember> MembersResolvingOn(
        TypeRef receiverType,
        IReadOnlyList<TypeRef> receiverTraits,
        IReadOnlyList<FieldDecl> receiverFields,
        IEnumerable<FunctionDecl> visibleFunctions,
        Naming.EmitContext emitContext)
    {
        var members = new Dictionary<string, ReceiverMember>(StringComparer.Ordinal);
        foreach (var field in receiverFields)
            members[field.Name] = Add(members, field.Name, ReceiverMember.Field);
        foreach (var function in visibleFunctions)
            if (ResolvesOnReceiver(function, receiverType, receiverTraits, emitContext))
                members[function.Name] = Add(members, function.Name, ReceiverMember.Function);
        return members;

        static ReceiverMember Add(
            Dictionary<string, ReceiverMember> map, string name, ReceiverMember kind) =>
            map.TryGetValue(name, out var existing) ? existing | kind : kind;
    }

    private CallExpr QualifyCrossModuleCall(
        CallExpr call, Dictionary<string, TypeRef> scope)
    {
        switch (call.Target)
        {
            case IdentifierExpr id
                when _importedFunctionClasses is not null
                    && _importedFunctionClasses.TryGetValue(id.Name, out var functionsClass):
                return call with
                {
                    Target = new QualifiedIdentifierExpr([functionsClass, id.Name], id.Location),
                };

            case IdentifierExpr localId
                when _qualifyLocalCalls
                    && _localFunctionClass is not null
                    && _localFunctionNames is not null
                    && _localFunctionNames.Contains(localId.Name):
                return call with
                {
                    Target = new QualifiedIdentifierExpr(
                        [_localFunctionClass, localId.Name], localId.Location),
                };

            case QualifiedIdentifierExpr qid
                when qid.Parts.Count >= 2
                    && !scope.ContainsKey(qid.Parts[0])
                    && _aliasQualifiedFunctionClasses is not null
                    && _aliasQualifiedFunctionClasses.TryGetValue(
                        (string.Join(".", qid.Parts.Take(qid.Parts.Count - 1)), qid.Parts[^1]),
                        out var aliasedClass):
                return call with
                {
                    Target = new QualifiedIdentifierExpr([aliasedClass, qid.Parts[^1]], qid.Location),
                };

            default:
                return call;
        }
    }

    private bool IsBareRejectionHead(AstNode node) =>
        _bareVariantValues is { Count: > 0 } resolved
        && resolved.TryGetValue(TypeChecker.BareVariantNameLocation(node), out var value)
        && value.RejectionHead;

    private VariantDomain? BareVariantUnion(AstNode node) =>
        _bareVariantValues is { Count: > 0 } resolved
        && TypeChecker.BareVariantSpelling(node) is { } name
        && resolved.TryGetValue(TypeChecker.BareVariantNameLocation(node), out var value)
        && string.Equals(value.Variant, name, StringComparison.Ordinal)
        && (_codeGenPath || !HiddenHere(value.Union.Name, value.Union.DeclaringModule))
            ? value.Union
            : null;
}
