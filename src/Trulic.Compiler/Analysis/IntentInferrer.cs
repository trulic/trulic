using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class IntentInferrer
{
    public static HashSet<string> InferEventUnionNames(IReadOnlyList<ModuleDecl> modules) =>
        InferEventUnionNames(modules, module => ModuleAnalysis.Build(module, modules), out _);

    internal static HashSet<string> InferEventUnionNames(
        IReadOnlyList<ModuleDecl> modules, Func<ModuleDecl, ModuleAnalysis> analysisOf, out bool complete)
    {
        complete = true;
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (TryModuleSyntax(module) is { } syntax)
            {
                var syntaxEmits = EmitStatementsOf(syntax);
                if (syntaxEmits.Count == 0) continue;
                var analysis = analysisOf(module);
                if (TryMappedEmitEvents(module, syntaxEmits) is { } mappedEvents)
                {
                    foreach (var eventNode in mappedEvents)
                    {
                        if (EmittedUnion(eventNode, analysis) is { } union)
                            result.Add(QualifiedName(union));
                        else
                            complete = false;
                    }
                    continue;
                }
                foreach (var emit in EmitStatementsOf(module))
                {
                    if (EmittedUnion(emit.Event, analysis) is { } union)
                        result.Add(QualifiedName(union));
                    else
                        complete = false;
                }
                continue;
            }
            var emits = EmitStatementsOf(module).ToList();
            if (emits.Count == 0) continue;
            var moduleAnalysis = analysisOf(module);
            foreach (var emit in emits)
            {
                if (EmittedUnion(emit.Event, moduleAnalysis) is { } union)
                    result.Add(QualifiedName(union));
                else
                    complete = false;
            }
        }
        return result;
    }

    internal static string QualifiedName(VariantDomain union) => $"{union.DeclaringModule}.{union.Name}";

    internal static VariantDomain? EmittedUnion(AstNode value, ModuleAnalysis analysis) =>
        analysis.Facts.TypeOf(value) is { } type
        && analysis.ResolveBaseType(type)?.Base is { } union
        && analysis.VariantDomainOf(union, analysis.VariantInjectionScope())
            is { IsError: false, IsAliasRejection: false, DeclaringModule: not null } domain
        && analysis.ResolvedDeclarationOf(union)?.Declaration is UnionDecl
            ? domain
            : null;

    internal static IEnumerable<EmitStatement> EmitStatementsOf(ModuleDecl module)
    {
        var found = new List<EmitStatement>();
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
            if (function.Body is not null)
                CollectEmits(function.Body, found);
        return found;
    }

    private static List<EmitStatementSyntax> EmitStatementsOf(ModuleSyntax module)
    {
        var found = new List<EmitStatementSyntax>();
        foreach (var function in module.Declarations.OfType<FunctionDeclarationSyntax>())
            if (function.Body is not null)
                CollectEmits(function.Body, found);
        return found;
    }

    private static List<AstNode>? TryMappedEmitEvents(ModuleDecl module, List<EmitStatementSyntax> emits)
    {
        if (module.SyntaxTree?.AstMap is not { } map)
            return null;
        var events = new List<AstNode>(emits.Count);
        for (var i = 0; i < emits.Count; i++)
        {
            if (emits[i].Event is not { } eventView || map.AstOf(eventView.Node) is not { } eventAst)
                return null;
            events.Add(eventAst);
        }
        return events;
    }

    private static bool HoldsACall(SyntaxView view) =>
        view is CallExpressionSyntax || SyntaxWalk.EvaluatedChildren(view).Any(HoldsACall);

    private static bool HoldsACall(AstNode node) =>
        node is CallExpr || AstWalk.EvaluatedChildren(node).Any(HoldsACall);

    private static void CollectEmits(SyntaxView view, List<EmitStatementSyntax> found)
    {
        if (view is EmitStatementSyntax emit)
            found.Add(emit);
        foreach (var child in SyntaxWalk.EvaluatedChildren(view))
            CollectEmits(child, found);
    }

    private static void CollectEmits(AstNode node, List<EmitStatement> found)
    {
        if (node is EmitStatement emit)
            found.Add(emit);
        foreach (var child in AstWalk.EvaluatedChildren(node))
            CollectEmits(child, found);
    }

    private sealed class InferState
    {
        public Dictionary<ModuleDecl, IReadOnlyDictionary<string, string>?> Answered { get; } = new(ByReference.Instance);
        public HashSet<ModuleDecl> Partial { get; } = new(ByReference.Instance);
        public int Cycles { get; set; }
    }

    public static IReadOnlyDictionary<string, string> InferEmits(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null) =>
        InferEmits(module, allModules, moduleLookup, new InferState());

    private static IReadOnlyDictionary<string, string> InferEmits(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        InferState state)
    {
        if (state.Answered.TryGetValue(module, out var known))
        {
            if (known is null || state.Partial.Contains(module))
                state.Cycles++;
            return known ?? new Dictionary<string, string>();
        }
        var inputs = InputsOf(module, allModules, moduleLookup);
        if (inputs is not null && Answers.GetValue(module, static _ => new KeptAnswers()).Find(inputs) is { } kept)
        {
            state.Answered[module] = kept;
            return kept;
        }
        state.Answered[module] = null;
        var cyclesBefore = state.Cycles;
        var answer = InferEmitsCore(module, allModules, moduleLookup, state);
        state.Answered[module] = answer;
        // An answer that read a module still being answered is partial.
        if (state.Cycles != cyclesBefore)
            state.Partial.Add(module);
        else if (inputs is not null)
            Answers.GetValue(module, static _ => new KeptAnswers()).Keep(inputs, answer);
        return answer;
    }

    private static readonly ConditionalWeakTable<ModuleDecl, KeptAnswers> Answers = new();

    private static KeyValuePair<string, ModuleDecl>[]? InputsOf(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        if (moduleLookup is null)
            return allModules is null ? [new KeyValuePair<string, ModuleDecl>(module.Name, module)] : null;
        var scope = Scopes.GetValue(moduleLookup, static lookup => new LookupScope(lookup));
        var read = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var entry in scope.ClosureOf(module))
            read[entry.Key] = entry.Value;
        if (moduleLookup.TryGetValue(module.Name, out var named) && !ReferenceEquals(named, module))
            read[LookupEntry + module.Name] = named;
        foreach (var entry in scope.Externs)
            if (!read.ContainsKey(entry.Key))
                read[entry.Key] = entry.Value;
        return [.. read.OrderBy(entry => entry.Key, StringComparer.Ordinal)];
    }

    private const string LookupEntry = "\0lookup:";

    private static readonly ConditionalWeakTable<IReadOnlyDictionary<string, ModuleDecl>, LookupScope> Scopes = new();

    private sealed class LookupScope
    {
        private readonly IReadOnlyDictionary<string, ModuleDecl> _lookup;
        private readonly Dictionary<ModuleDecl, KeyValuePair<string, ModuleDecl>[]> _closures = new(ByReference.Instance);

        public LookupScope(IReadOnlyDictionary<string, ModuleDecl> lookup)
        {
            _lookup = lookup;
            Externs = [.. lookup.Where(entry => HasExternFunction(entry.Value))];
        }

        public KeyValuePair<string, ModuleDecl>[] Externs { get; }

        public KeyValuePair<string, ModuleDecl>[] ClosureOf(ModuleDecl module)
        {
            lock (_closures)
            {
                if (_closures.TryGetValue(module, out var known))
                    return known;
                var read = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal) { [module.Name] = module };
                var pending = new Queue<ModuleDecl>();
                pending.Enqueue(module);
                while (pending.Count > 0)
                    foreach (var modulePath in ImportPathsOf(pending.Dequeue()))
                    {
                        if (read.ContainsKey(modulePath)
                            || !_lookup.TryGetValue(modulePath, out var imported))
                            continue;
                        if (_closures.TryGetValue(imported, out var built))
                        {
                            foreach (var entry in built)
                                if (!read.ContainsKey(entry.Key))
                                    read[entry.Key] = entry.Value;
                            read[modulePath] = imported;
                            continue;
                        }
                        read[modulePath] = imported;
                        pending.Enqueue(imported);
                    }
                return _closures[module] = [.. read];
            }
        }

        private static bool HasExternFunction(ModuleDecl module)
        {
            if (TryModuleSyntax(module) is { } syntax)
            {
                var declarations = syntax.Declarations;
                for (var i = 0; i < declarations.Count; i++)
                    if (declarations[i] is FunctionDeclarationSyntax { FunctionKind: FunctionKind.Extern })
                        return true;
                return false;
            }
            return module.Declarations.Any(declaration => declaration is FunctionDecl { Kind: FunctionKind.Extern });
        }

        private static IEnumerable<string> ImportPathsOf(ModuleDecl module)
        {
            if (TryModuleSyntax(module) is { } syntax)
            {
                foreach (var import in syntax.Imports)
                    if (import.ModulePath is { } path)
                        yield return path;
                yield break;
            }
            foreach (var import in module.Imports)
                yield return import.ModulePath;
        }
    }

    private sealed class KeptAnswers
    {
        private const int Kept = 8;

        private readonly List<((string Name, WeakReference<ModuleDecl> Module)[] Inputs, IReadOnlyDictionary<string, string> Answer)> _entries = [];

        public IReadOnlyDictionary<string, string>? Find(KeyValuePair<string, ModuleDecl>[] inputs)
        {
            lock (_entries)
            {
                _entries.RemoveAll(entry => entry.Inputs.Any(input => !input.Module.TryGetTarget(out _)));
                var at = _entries.FindIndex(entry => Same(entry.Inputs, inputs));
                if (at < 0) return null;
                var hit = _entries[at];
                _entries.RemoveAt(at);
                _entries.Insert(0, hit);
                return hit.Answer;
            }
        }

        public void Keep(KeyValuePair<string, ModuleDecl>[] inputs, IReadOnlyDictionary<string, string> answer)
        {
            lock (_entries)
            {
                if (_entries.Exists(entry => Same(entry.Inputs, inputs))) return;
                _entries.Insert(0, ([.. inputs.Select(input => (input.Key, new WeakReference<ModuleDecl>(input.Value)))], answer));
                if (_entries.Count > Kept) _entries.RemoveAt(_entries.Count - 1);
            }
        }

        private static bool Same((string Name, WeakReference<ModuleDecl> Module)[] kept, KeyValuePair<string, ModuleDecl>[] inputs)
        {
            if (kept.Length != inputs.Length) return false;
            for (var i = 0; i < kept.Length; i++)
                if (!string.Equals(kept[i].Name, inputs[i].Key, StringComparison.Ordinal)
                    || !kept[i].Module.TryGetTarget(out var module)
                    || !ReferenceEquals(module, inputs[i].Value))
                    return false;
            return true;
        }
    }

    private sealed class ByReference : IEqualityComparer<ModuleDecl>
    {
        public static readonly ByReference Instance = new();

        public bool Equals(ModuleDecl? x, ModuleDecl? y) => ReferenceEquals(x, y);

        public int GetHashCode(ModuleDecl obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static Dictionary<string, string> InferEmitsCore(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        InferState state)
    {
        if (TrySyntaxScope(module, allModules, moduleLookup) is { } scope)
            return InferEmitsCoreSyntax(module, scope.Module, scope.VisibleFunctions, allModules, moduleLookup, state);
        return InferEmitsCoreAst(module, allModules, moduleLookup, state);
    }

    private static (ModuleSyntax Module, List<(FunctionDeclarationSyntax Function, ModuleDecl Owner)> VisibleFunctions)? TrySyntaxScope(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        if (TryModuleSyntax(module) is not { } syntaxModule)
            return null;

        var visible = new List<(FunctionDeclarationSyntax Function, ModuleDecl Owner)>();
        foreach (var decl in syntaxModule.Declarations)
            if (decl is FunctionDeclarationSyntax { Name: not null } ownFunc)
                visible.Add((ownFunc, module));

        var lookup = moduleLookup ?? (allModules is not null ? ModuleVisibility.BuildModuleLookup(allModules) : null);
        if (lookup is null)
            return (syntaxModule, visible);

        foreach (var import in syntaxModule.Imports)
        {
            if (import.ModulePath is not { } path
                || !lookup.TryGetValue(path, out var imported)
                || ReferenceEquals(imported, module))
                continue;
            if (TryModuleSyntax(imported) is not { } importedSyntax)
                return null;
            var filter = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var decl in importedSyntax.Declarations)
                if (decl is FunctionDeclarationSyntax { Name: { } name } fn
                    && (filter is null || filter.Contains(name))
                    && fn.Visibility.IsImportable())
                    visible.Add((fn, imported));
        }

        return (syntaxModule, visible);
    }

    private static Dictionary<string, string> InferEmitsCoreSyntax(
        ModuleDecl module,
        ModuleSyntax syntaxModule,
        List<(FunctionDeclarationSyntax Function, ModuleDecl Owner)> visibleFunctions,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        InferState state)
    {
        var functions = syntaxModule.Declarations
            .OfType<FunctionDeclarationSyntax>()
            .Where(f => f.Name is not null)
            .ToList();

        var directCandidates = new List<(FunctionDeclarationSyntax Function, List<string> Types)>();
        foreach (var (func, _) in visibleFunctions)
        {
            if (func.Body is null) continue;
            var emits = new List<EmitStatementSyntax>();
            CollectEmits(func.Body, emits);
            if (emits.Count > 0)
                directCandidates.Add((func, emits
                    .Select(emit => emit.Event is not null ? ExtractEmitTypeName(emit.Event) : null)
                    .OfType<string>()
                    .ToList()));
        }

        var importedEmitters = new List<(FunctionDeclarationSyntax Function, string Type)>();
        foreach (var (func, owner) in visibleFunctions)
        {
            if (ReferenceEquals(owner, module) || func.Body is null
                || directCandidates.Any(candidate => ReferenceEquals(candidate.Function, func))
                || !IntentCallRoots(func).Any(HoldsACall))
                continue;
            if (InferEmits(owner, allModules, moduleLookup, state).TryGetValue(func.Name!, out var type))
                importedEmitters.Add((func, type));
        }

        // Without a visible emitter, propagation cannot add an emitting function.
        if (directCandidates.Count == 0 && importedEmitters.Count == 0)
            return new Dictionary<string, string>();

        var domains = VariantDomains.BuildIndex(module, allModules, moduleLookup);

        var analysis = ModuleAnalysis.BuildWithoutCallReturnTypes(
            module, allModules ?? new[] { module });

        var moduleQualifiers = new HashSet<string>(StringComparer.Ordinal) { module.Name };
        foreach (var import in syntaxModule.Imports)
            if (import.ModulePath is { } path)
                moduleQualifiers.UnionWith(ExternContracts.QualifiersOf(import, path));

        // Phase 1: Direct inference — find all emit statements in each function body
        var directEmits = new Dictionary<string, string>();
        foreach (var (func, emitTypes) in directCandidates)
        {
            var validType = emitTypes.FirstOrDefault(t => domains.DomainOf(t) is { IsError: false })
                            ?? emitTypes.FirstOrDefault()
                            ?? string.Empty;
            directEmits[func.Name!] = validType;
        }
        foreach (var (func, type) in importedEmitters)
            if (!directEmits.ContainsKey(func.Name!))
                directEmits[func.Name!] = type;

        var result = new Dictionary<string, string>();
        foreach (var kvp in directEmits)
            if (functions.Any(f => string.Equals(f.Name, kvp.Key, StringComparison.Ordinal)))
                result[kvp.Key] = kvp.Value;

        var bindersByFunction = new HashSet<string>?[functions.Count];

        bool changed = true;
        while (changed)
        {
            changed = false;
            for (var i = 0; i < functions.Count; i++)
            {
                var func = functions[i];
                var funcName = func.Name!;
                if (func.Body is null || result.ContainsKey(funcName)) continue;

                var boundNames = bindersByFunction[i] ??= FunctionBinders(func, module, analysis);

                foreach (var calleeName in IntentCallRoots(func).SelectMany(root =>
                    FindCallTargets(root, domains, ReferenceEquals(root, func.Body) ? boundNames
                        : new HashSet<string>(func.Params.Select(p => p.Name).OfType<string>(), StringComparer.Ordinal), moduleQualifiers)))
                {
                    if (directEmits.TryGetValue(calleeName, out var emitType)
                        || result.TryGetValue(calleeName, out emitType))
                    {
                        result[funcName] = emitType;
                        changed = true;
                        break;
                    }
                }
            }
        }

        return result;
    }

    private static Dictionary<string, string> InferEmitsCoreAst(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        InferState state)
    {
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();

        var visibleFunctions = ModuleVisibility.VisibleDeclarations(module, allModules, moduleLookup)
            .Where(v => v.Decl is FunctionDecl)
            .Select(v => ((FunctionDecl)v.Decl, v.Owner))
            .ToList();
        var allFunctions = visibleFunctions.Select(v => v.Item1).ToList();

        var directCandidates = new List<(FunctionDecl Function, List<string> Types)>();
        foreach (var func in allFunctions)
        {
            if (func.Body is null) continue;
            var emits = new List<EmitStatement>();
            CollectEmits(func.Body, emits);
            if (emits.Count > 0)
                directCandidates.Add((func, emits
                    .Select(emit => ExtractEmitTypeName(emit.Event))
                    .OfType<string>()
                    .ToList()));
        }

        var importedEmitters = new List<(FunctionDecl Function, string Type)>();
        foreach (var (func, owner) in visibleFunctions)
        {
            if (ReferenceEquals(owner, module) || func.Body is null
                || directCandidates.Any(candidate => ReferenceEquals(candidate.Function, func))
                || !IntentCallRoots(func).Any(HoldsACall))
                continue;
            if (InferEmits(owner, allModules, moduleLookup, state).TryGetValue(func.Name, out var type))
                importedEmitters.Add((func, type));
        }

        // Without a visible emitter, propagation cannot add an emitting function.
        if (directCandidates.Count == 0 && importedEmitters.Count == 0)
            return new Dictionary<string, string>();

        var domains = VariantDomains.BuildIndex(module, allModules, moduleLookup);

        var analysis = ModuleAnalysis.BuildWithoutCallReturnTypes(
            module, allModules ?? new[] { module });

        var moduleQualifiers = ImportBindings.ModuleQualifiers(module);

        // Phase 1: Direct inference — find all emit statements in each function body
        var directEmits = new Dictionary<string, string>();
        foreach (var (func, emitTypes) in directCandidates)
        {
            var validType = emitTypes.FirstOrDefault(t => domains.DomainOf(t) is { IsError: false })
                            ?? emitTypes.FirstOrDefault()
                            ?? string.Empty;
            directEmits[func.Name] = validType;
        }
        foreach (var (func, type) in importedEmitters)
            if (!directEmits.ContainsKey(func.Name))
                directEmits[func.Name] = type;

        var result = new Dictionary<string, string>();
        foreach (var kvp in directEmits)
            if (functions.Any(f => f.Name == kvp.Key))
                result[kvp.Key] = kvp.Value;

        var bindersByFunction = new HashSet<string>?[functions.Count];

        bool changed = true;
        while (changed)
        {
            changed = false;
            for (var i = 0; i < functions.Count; i++)
            {
                var func = functions[i];
                if (func.Body is null || result.ContainsKey(func.Name)) continue;

                var boundNames = bindersByFunction[i] ??= FunctionBinders(func, analysis);

                foreach (var calleeName in IntentCallRoots(func).SelectMany(root =>
                    FindCallTargets(root, domains, ReferenceEquals(root, func.Body) ? boundNames
                        : new HashSet<string>(func.Params.Select(p => p.Name), StringComparer.Ordinal), moduleQualifiers)))
                {
                    if (directEmits.TryGetValue(calleeName, out var emitType)
                        || result.TryGetValue(calleeName, out emitType))
                    {
                        result[func.Name] = emitType;
                        changed = true;
                        break;
                    }
                }
            }
        }

        return result;
    }

    // Clause-free checks throw without effect lowering; body calls still propagate.
    private static IEnumerable<SyntaxView> IntentCallRoots(FunctionDeclarationSyntax function)
    {
        if (ExternContracts.GetEffectiveRejectsName(function) is not null)
        {
            foreach (var check in function.Checks)
                if (check.RejectsExpr is not null)
                    yield return check.RejectsExpr;
        }
        if (function.Body is not null)
            yield return function.Body;
    }

    // Clause-free checks throw without effect lowering; body calls still propagate.
    private static IEnumerable<AstNode> IntentCallRoots(FunctionDecl function) =>
        ExternContracts.GetEffectiveRejects(function) is not null
            ? RejectionSites.CallRootsOf(function)
            : function.Body is null ? [] : [function.Body];

    private static string? ExtractEmitTypeName(SyntaxView eventExpr) => eventExpr switch
    {
        CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts.Count: >= 2 } target } =>
            target.Parts[target.Parts.Count - 2],
        ConstructExpressionSyntax { Bare: false, Type.Name: { } typeName } when typeName.IndexOf('.') >= 0 =>
            SecondLastSegment(typeName),
        QualifiedNameExpressionSyntax { Parts.Count: >= 2 } value =>
            value.Parts[value.Parts.Count - 2],
        _ => null,
    };

    private static string? ExtractEmitTypeName(AstNode eventExpr) => eventExpr switch
    {
        CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 2 } target } =>
            target.Parts[target.Parts.Count - 2],
        ConstructExpr construct when construct.Type.Name.IndexOf('.') >= 0 =>
            SecondLastSegment(construct.Type.Name),
        QualifiedIdentifierExpr { Parts.Count: >= 2 } value =>
            value.Parts[value.Parts.Count - 2],
        _ => null,
    };

    private static string SecondLastSegment(string name)
    {
        var lastDot = name.LastIndexOf('.');
        var prevDot = lastDot > 0 ? name.LastIndexOf('.', lastDot - 1) : -1;
        return name.Substring(prevDot + 1, lastDot - prevDot - 1);
    }

    private static HashSet<string> FunctionBinders(FunctionDeclarationSyntax func, ModuleDecl module, ModuleAnalysis analysis)
    {
        var bound = new HashSet<string>(StringComparer.Ordinal);
        if (func.Body is not null)
        {
            var bodyAst = module.SyntaxTree?.AstMap?.AstOf(func.Body.Node)
                ?? module.Declarations.OfType<FunctionDecl>()
                    .FirstOrDefault(f => string.Equals(f.Name, func.Name, StringComparison.Ordinal))?.Body;
            if (bodyAst is not null)
            {
                bound.UnionWith(HirReader.After.BindersUnder(
                    bodyAst,
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    analysis));
            }
        }

        foreach (var parameter in func.Params)
            if (parameter.Name is { } name)
                bound.Add(name);
        return bound;
    }

    private static HashSet<string> FunctionBinders(FunctionDecl func, ModuleAnalysis analysis)
    {
        var bound = new HashSet<string>(StringComparer.Ordinal);
        if (func.Body is not null)
        {
            bound.UnionWith(HirReader.After.BindersUnder(
                func.Body,
                new Dictionary<string, string>(StringComparer.Ordinal),
                analysis));
        }

        foreach (var parameter in func.Params)
            bound.Add(parameter.Name);
        return bound;
    }

    private static bool ConstructsAVariant(
        QualifiedNameExpressionSyntax path,
        VariantDomainIndex domains,
        HashSet<string> boundNames,
        HashSet<string> moduleQualifiers)
    {
        if (path.Parts.Count < 2) return false;
        if (boundNames.Contains(path.Parts[0])) return false;

        var ownerIndex = path.Parts.Count - 2;

        if (ownerIndex > 0)
        {
            var prefix = string.Join(".", path.Parts.Take(ownerIndex));
            if (!moduleQualifiers.Contains(prefix)) return false;
        }

        var domain = domains.DomainOf(path.Parts[ownerIndex]);
        return domain is not null && domain.Declares(path.Parts[path.Parts.Count - 1]);
    }

    private static bool ConstructsAVariant(
        QualifiedIdentifierExpr path,
        VariantDomainIndex domains,
        ISet<string> boundNames,
        ISet<string> moduleQualifiers)
    {
        if (path.Parts.Count < 2) return false;
        if (boundNames.Contains(path.Parts[0])) return false;

        var ownerIndex = path.Parts.Count - 2;

        if (ownerIndex > 0)
        {
            var prefix = string.Join(".", path.Parts.Take(ownerIndex));
            if (!moduleQualifiers.Contains(prefix)) return false;
        }

        var domain = domains.DomainOf(path.Parts[ownerIndex]);
        return domain is not null && domain.Declares(path.Parts[path.Parts.Count - 1]);
    }

    private static IEnumerable<string> FindCallTargets(
        SyntaxView view,
        VariantDomainIndex domains,
        HashSet<string> boundNames,
        HashSet<string> moduleQualifiers)
    {
        if (view is CallExpressionSyntax call)
        {
            switch (call.Target)
            {
                case NameExpressionSyntax { Name: { } name }:
                    yield return name;
                    break;
                case MemberAccessExpressionSyntax { MemberName: { } memberName }:
                    yield return memberName;
                    break;
                case QualifiedNameExpressionSyntax { Parts.Count: >= 1 } qualified
                    when !ConstructsAVariant(qualified, domains, boundNames, moduleQualifiers):
                    yield return qualified.Parts[qualified.Parts.Count - 1];
                    break;
            }
        }

        foreach (var child in SyntaxWalk.EvaluatedChildren(view))
            foreach (var target in FindCallTargets(child, domains, boundNames, moduleQualifiers))
                yield return target;
    }

    private static IEnumerable<string> FindCallTargets(
        AstNode node,
        VariantDomainIndex domains,
        ISet<string> boundNames,
        ISet<string> moduleQualifiers)
    {
        if (node is CallExpr call)
        {
            switch (call.Target)
            {
                case IdentifierExpr id:
                    yield return id.Name;
                    break;
                case MemberAccessExpr member:
                    yield return member.MemberName;
                    break;
                case QualifiedIdentifierExpr { Parts.Count: >= 1 } qualified
                    when !ConstructsAVariant(qualified, domains, boundNames, moduleQualifiers):
                    yield return qualified.Parts[qualified.Parts.Count - 1];
                    break;
            }
        }

        foreach (var child in AstWalk.EvaluatedChildren(node))
            foreach (var target in FindCallTargets(child, domains, boundNames, moduleQualifiers))
                yield return target;
    }

    private static ModuleSyntax? TryModuleSyntax(ModuleDecl module) =>
        module.SyntaxTree is { } tree
        && (tree.Module is null
            || (ReferenceEquals(module.Declarations, tree.Module.Declarations)
                && ReferenceEquals(module.Imports, tree.Module.Imports)))
            ? ModuleSyntax.Of(tree)
            : null;
}
