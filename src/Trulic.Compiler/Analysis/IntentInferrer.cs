using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class IntentInferrer
{
    public static HashSet<string> InferEventUnionNames(IReadOnlyList<ParsedModule> modules) =>
        InferEventUnionNames(modules, module => ModuleAnalysis.Build(module, modules), out _);

    private static readonly IReadOnlyDictionary<string, string> EmptyEmits =
        new Dictionary<string, string>(0, StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<ParsedModule, StrongBox<bool>> DirectFunctionEmitCache = new();
    private static readonly ConditionalWeakTable<ParsedModule, StrongBox<bool>> AnyEmitCache = new();

    internal static bool HasAnyEmit(ParsedModule module) =>
        AnyEmitCache.GetValue(module, static m => new StrongBox<bool>(
            m.SyntaxTree is { } tree && ContainsEmitStatement(tree.Root.Green))).Value;

    internal static bool HasDirectFunctionEmits(ParsedModule module) =>
        DirectFunctionEmitCache.GetValue(module, static m => new StrongBox<bool>(ComputeHasDirectFunctionEmits(m))).Value;

    private static bool ComputeHasDirectFunctionEmits(ParsedModule module)
    {
        if (!HasAnyEmit(module) || VariantDomains.TryModuleSyntax(module) is not { } syntax)
            return false;
        var decls = syntax.Declarations;
        for (var i = 0; i < decls.Count; i++)
        {
            if (decls[i] is FunctionDeclarationSyntax { Body: { } body }
                && ContainsEmitStatement(body.Node.Green))
                return true;
        }
        return false;
    }

    private static bool ContainsEmitStatement(GreenNode node)
    {
        if (node.Kind == SyntaxKind.EmitStatement)
            return true;
        var children = node.Children;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is GreenNode child && ContainsEmitStatement(child))
                return true;
        }
        return false;
    }

    internal static HashSet<string> InferEventUnionNames(
        IReadOnlyList<ParsedModule> modules, Func<ParsedModule, ModuleAnalysis> analysisOf, out bool complete,
        Config.TrulicProjectConfig? declaringProjects = null)
    {
        complete = true;
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (!HasAnyEmit(module) || VariantDomains.TryModuleSyntax(module) is not { } syntax)
                continue;
            var syntaxEmits = EmitStatementsOf(syntax);
            if (syntaxEmits.Count == 0) continue;
            var analysis = analysisOf(module);
            foreach (var emit in syntaxEmits)
            {
                if (emit.Event is not null && EmittedUnion(emit.Event, analysis) is { } union)
                {
                    if (declaringProjects?.ProjectOf(module.Name) == declaringProjects?.ProjectOf(union.DeclaringModule!))
                        result.Add(QualifiedName(union));
                }
                else
                    complete = false;
            }
        }
        return result;
    }

    // A project can publish the event contract before a project that references it supplies an emitter.
    internal static HashSet<string> EventContracts(IReadOnlyList<ParsedModule> modules,
        Func<ParsedModule, ModuleAnalysis> analysisOf, Config.TrulicProjectConfig? config)
    {
        var names = InferEventUnionNames(modules, analysisOf, out _, config);
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax) continue;
            ModuleAnalysis? analysis = null;
            var decls = syntax.Declarations;
            for (var d = 0; d < decls.Count; d++)
            {
                if (decls[d] is not EntityDeclarationSyntax { Transitions: { } block }) continue;
                var handles = block.Handles;
                for (var h = 0; h < handles.Count; h++)
                {
                    var group = handles[h];
                    if (group.Key.Count > 0 && group.Union is { } type
                        && (analysis ??= analysisOf(module)).VisibleTypeIdentity(type) is { } union
                        && config?.ProjectOf(module.Name) == config?.ProjectOf(union.ModuleName))
                        names.Add($"{union.ModuleName}.{union.Name}");
                }
            }
        }
        return names;
    }

    internal static string QualifiedName(VariantDomain union) => $"{union.DeclaringModule}.{union.Name}";

    internal static VariantDomain? EmittedUnion(SyntaxView value, ModuleAnalysis analysis) =>
        EmittedUnion(value.Node, analysis);

    internal static VariantDomain? EmittedUnion(SyntaxNode value, ModuleAnalysis analysis) =>
        analysis.Facts.TypeOf(value) is { } type
        && analysis.ResolveBaseType(type)?.Base is { } union
        && analysis.VariantDomainOf(union, analysis.VariantInjectionScope())
            is { IsError: false, IsAliasRejection: false, DeclaringModule: not null } domain
        && analysis.ResolvedDeclarationOf(union)?.Declaration is UnionDeclarationSyntax
            ? domain
            : null;

    internal static IEnumerable<EmitStatementSyntax> EmitStatementsOf(ParsedModule module) =>
        VariantDomains.TryModuleSyntax(module) is { } syntax
            ? EmitStatementsOf(syntax)
            : [];

    private static List<EmitStatementSyntax> EmitStatementsOf(ModuleSyntax module)
    {
        var found = new List<EmitStatementSyntax>();
        foreach (var function in module.Declarations.OfType<FunctionDeclarationSyntax>())
            if (function.Body is not null)
                CollectEmits(function.Body, found);
        foreach (var declaration in module.Declarations)
        {
            var block = declaration switch
            {
                RecordDeclarationSyntax r => r.Transitions,
                UnionDeclarationSyntax u => u.Transitions,
                _ => null,
            };
            if (block is null) continue;
            var arrows = block.Entries.SelectMany(entry => entry.Clauses is { } clauses ? [clauses] : entry.Arrows)
                .Concat(block.Handles.SelectMany(group => group.Facts).SelectMany(fact => fact.Arrows));
            foreach (var arrow in arrows)
                    foreach (var emit in arrow.Node.ChildNodes(SyntaxKind.EmitStatement))
                        found.Add(new EmitStatementSyntax(emit));
        }
        return found;
    }

    private static bool HoldsACall(SyntaxView view) =>
        view is CallExpressionSyntax || SyntaxWalk.EvaluatedChildren(view).Any(HoldsACall);

    private static void CollectEmits(SyntaxView view, List<EmitStatementSyntax> found)
    {
        if (view is EmitStatementSyntax emit)
            found.Add(emit);
        foreach (var child in SyntaxWalk.EvaluatedChildren(view))
            CollectEmits(child, found);
    }

    private sealed class InferState
    {
        public Dictionary<ParsedModule, IReadOnlyDictionary<string, string>?> Answered { get; } = new(ByReference.Instance);
        public HashSet<ParsedModule> Partial { get; } = new(ByReference.Instance);
        public int Cycles { get; set; }
    }

    public static IReadOnlyDictionary<string, string> InferEmits(
        ParsedModule module,
        IReadOnlyList<ParsedModule>? allModules = null,
        IReadOnlyDictionary<string, ParsedModule>? moduleLookup = null)
    {
        if (!AnyDirectFunctionEmits(module, allModules, moduleLookup))
            return EmptyEmits;
        return InferEmits(module, allModules, moduleLookup, new InferState());
    }

    private static bool AnyDirectFunctionEmits(
        ParsedModule module,
        IReadOnlyList<ParsedModule>? allModules,
        IReadOnlyDictionary<string, ParsedModule>? moduleLookup)
    {
        if (HasDirectFunctionEmits(module))
            return true;
        if (moduleLookup is not null)
            return Scopes.GetValue(moduleLookup, static lookup => new LookupScope(lookup)).HasAnyDirectFunctionEmits;
        if (allModules is not null)
        {
            for (var i = 0; i < allModules.Count; i++)
                if (HasDirectFunctionEmits(allModules[i]))
                    return true;
        }
        return false;
    }

    private static IReadOnlyDictionary<string, string> InferEmits(
        ParsedModule module,
        IReadOnlyList<ParsedModule>? allModules,
        IReadOnlyDictionary<string, ParsedModule>? moduleLookup,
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

    private static readonly ConditionalWeakTable<ParsedModule, KeptAnswers> Answers = new();

    private static KeyValuePair<string, ParsedModule>[]? InputsOf(
        ParsedModule module,
        IReadOnlyList<ParsedModule>? allModules,
        IReadOnlyDictionary<string, ParsedModule>? moduleLookup)
    {
        if (moduleLookup is null)
            return allModules is null ? [new KeyValuePair<string, ParsedModule>(module.Name, module)] : null;
        var scope = Scopes.GetValue(moduleLookup, static lookup => new LookupScope(lookup));
        var read = new Dictionary<string, ParsedModule>(StringComparer.Ordinal);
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

    private static readonly ConditionalWeakTable<IReadOnlyDictionary<string, ParsedModule>, LookupScope> Scopes = new();

    private sealed class LookupScope
    {
        private readonly IReadOnlyDictionary<string, ParsedModule> _lookup;
        private readonly Dictionary<ParsedModule, KeyValuePair<string, ParsedModule>[]> _closures = new(ByReference.Instance);

        public LookupScope(IReadOnlyDictionary<string, ParsedModule> lookup)
        {
            _lookup = lookup;
            Externs = [.. lookup.Where(entry => HasExternFunction(entry.Value))];
            var anyEmits = false;
            foreach (var entry in lookup.Values)
            {
                if (HasDirectFunctionEmits(entry))
                {
                    anyEmits = true;
                    break;
                }
            }
            HasAnyDirectFunctionEmits = anyEmits;
        }

        public KeyValuePair<string, ParsedModule>[] Externs { get; }

        public bool HasAnyDirectFunctionEmits { get; }

        public KeyValuePair<string, ParsedModule>[] ClosureOf(ParsedModule module)
        {
            lock (_closures)
            {
                if (_closures.TryGetValue(module, out var known))
                    return known;
                var read = new Dictionary<string, ParsedModule>(StringComparer.Ordinal) { [module.Name] = module };
                var pending = new Queue<ParsedModule>();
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

        private static bool HasExternFunction(ParsedModule module)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
                return false;
            var declarations = syntax.Declarations;
            for (var i = 0; i < declarations.Count; i++)
                if (declarations[i] is FunctionDeclarationSyntax { FunctionKind: FunctionKind.Extern })
                    return true;
            return false;
        }

        private static IEnumerable<string> ImportPathsOf(ParsedModule module)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
                yield break;
            foreach (var import in syntax.Imports)
                if (import.ModulePath is { } path)
                    yield return path;
        }
    }

    private sealed class KeptAnswers
    {
        private const int Kept = 8;

        private readonly List<((string Name, WeakReference<ParsedModule> Module)[] Inputs, IReadOnlyDictionary<string, string> Answer)> _entries = [];

        public IReadOnlyDictionary<string, string>? Find(KeyValuePair<string, ParsedModule>[] inputs)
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

        public void Keep(KeyValuePair<string, ParsedModule>[] inputs, IReadOnlyDictionary<string, string> answer)
        {
            lock (_entries)
            {
                if (_entries.Exists(entry => Same(entry.Inputs, inputs))) return;
                _entries.Insert(0, ([.. inputs.Select(input => (input.Key, new WeakReference<ParsedModule>(input.Value)))], answer));
                if (_entries.Count > Kept) _entries.RemoveAt(_entries.Count - 1);
            }
        }

        private static bool Same((string Name, WeakReference<ParsedModule> Module)[] kept, KeyValuePair<string, ParsedModule>[] inputs)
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

    private sealed class ByReference : IEqualityComparer<ParsedModule>
    {
        public static readonly ByReference Instance = new();

        public bool Equals(ParsedModule? x, ParsedModule? y) => ReferenceEquals(x, y);

        public int GetHashCode(ParsedModule obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static Dictionary<string, string> InferEmitsCore(
        ParsedModule module,
        IReadOnlyList<ParsedModule>? allModules,
        IReadOnlyDictionary<string, ParsedModule>? moduleLookup,
        InferState state)
    {
        if (VariantDomains.TryModuleSyntax(module) is not { } syntaxModule)
            return new Dictionary<string, string>();

        var visibleFunctions = ModuleVisibility.VisibleDeclarations(module, allModules, moduleLookup)
            .Where(v => v.Decl is FunctionDeclarationSyntax { Name: not null })
            .Select(v => ((FunctionDeclarationSyntax)v.Decl, v.Owner))
            .ToList();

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
        Dictionary<ParsedModule, IReadOnlyDictionary<string, string>>? ownerEmitsCache = null;
        foreach (var (func, owner) in visibleFunctions)
        {
            if (ReferenceEquals(owner, module) || func.Body is null
                || directCandidates.Any(candidate => ReferenceEquals(candidate.Function, func))
                || !IntentCallRoots(func).Any(HoldsACall))
                continue;
            ownerEmitsCache ??= new Dictionary<ParsedModule, IReadOnlyDictionary<string, string>>(ByReference.Instance);
            if (!ownerEmitsCache.TryGetValue(owner, out var ownerEmits))
                ownerEmitsCache[owner] = ownerEmits = InferEmits(owner, allModules, moduleLookup, state);
            if (ownerEmits.TryGetValue(func.Name!, out var type))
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

                var boundNames = bindersByFunction[i] ??= FunctionBinders(func, analysis);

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

    private static string SecondLastSegment(string name)
    {
        var lastDot = name.LastIndexOf('.');
        var prevDot = lastDot > 0 ? name.LastIndexOf('.', lastDot - 1) : -1;
        return name.Substring(prevDot + 1, lastDot - prevDot - 1);
    }

    private static HashSet<string> FunctionBinders(FunctionDeclarationSyntax func, ModuleAnalysis analysis)
    {
        var bound = new HashSet<string>(StringComparer.Ordinal);
        if (func.Body is not null)
        {
            bound.UnionWith(HirReader.BindersUnder(func.Body));
        }

        foreach (var parameter in func.Params)
            if (parameter.Name is { } name)
                bound.Add(name);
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
}
