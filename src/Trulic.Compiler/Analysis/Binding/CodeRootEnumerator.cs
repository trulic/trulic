using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis.Binding;

internal enum CodeRootKind
{
    FunctionBody,
    CheckCondition,
    RejectionPayload,
    TransitionTarget,
    TransitionWithUpdate,
    TransitionGuard,
    TransitionInit,
}

internal readonly record struct CodeRoot(
    AstNode Node,
    IReadOnlyDictionary<string, string> Scope,
    string ContextName,
    string TargetFqn,
    bool SyntacticExhaustiveness,
    IReadOnlyList<PathGuard> InitialGuards,
    CodeRootKind Kind,
    IReadOnlyDictionary<string, TypeRef>? Types = null,
    string? CheckLabel = null,
    bool Copy = false,
    string? EntryScope = null)
{
    public HashSet<string>? HostFields { get; init; }

    public bool SecondaryOverload { get; init; }
}

internal static class CodeRootEnumerator
{
    private const int PerModule = 8;

    private sealed class RootCacheEntry(ModuleDecl[] modules, bool boundaryParser, CodeRoot[] roots)
    {
        public ModuleDecl[] Modules { get; } = modules;
        public bool BoundaryParser { get; } = boundaryParser;
        public CodeRoot[] Roots { get; } = roots;
    }

    private static readonly ConditionalWeakTable<ModuleDecl, List<RootCacheEntry>> EnumerateCache = new();

    public static IEnumerable<CodeRoot> Enumerate(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? modules = null, bool boundaryParser = false, TransitionFold? fold = null)
    {
        var skipCache = ReferenceEquals(fold, TransitionFold.WithoutFold);
        var entries = skipCache ? null : EnumerateCache.GetOrCreateValue(module);
        if (entries is not null)
        {
            lock (entries)
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    if (entry.BoundaryParser == boundaryParser && SameModules(entry.Modules, modules))
                    {
                        if (i > 0)
                        {
                            entries.RemoveAt(i);
                            entries.Insert(0, entry);
                        }
                        return entry.Roots;
                    }
                }
            }
        }

        var resolvedFold = fold ?? TransitionDecoration.Fold(modules is { Count: > 0 } ? modules : [module]);
        var list = new List<CodeRoot>();
        foreach (var decl in module.Declarations)
            list.AddRange(Enumerate(module, decl, modules, boundaryParser, resolvedFold));
        var roots = list.ToArray();
        if (entries is not null)
        {
            var key = modules is null || modules.Count == 0 ? Array.Empty<ModuleDecl>() : modules.ToArray();
            lock (entries)
            {
                for (var i = 0; i < entries.Count; i++)
                    if (entries[i].BoundaryParser == boundaryParser && SameModules(entries[i].Modules, modules))
                        return entries[i].Roots;
                entries.Insert(0, new RootCacheEntry(key, boundaryParser, roots));
                if (entries.Count > PerModule)
                    entries.RemoveRange(PerModule, entries.Count - PerModule);
            }
        }
        return roots;
    }

    private static bool SameModules(ModuleDecl[] cached, IReadOnlyList<ModuleDecl>? modules)
    {
        var count = modules?.Count ?? 0;
        if (cached.Length != count) return false;
        for (var i = 0; i < count; i++)
            if (!ReferenceEquals(cached[i], modules![i]))
                return false;
        return true;
    }

    public static IEnumerable<CodeRoot> Enumerate(
        ModuleDecl module, AstNode decl, IReadOnlyList<ModuleDecl>? modules = null, bool boundaryParser = false, TransitionFold? fold = null)
    {
        switch (decl)
        {
            case FunctionDecl fn:
            {
                var scope = ParamScope(fn.Params);
                var types = ParamTypes(fn.Params);
                AddCapabilities(fn.Capabilities, scope, types);
                var target = $"{module.Name}.{fn.Name}";
                if (fn.Body is not null)
                    yield return new CodeRoot(fn.Body, scope, fn.Name, target, SyntacticExhaustiveness: true,
                        InitialGuards: AllChecksPassed(fn.Checks), CodeRootKind.FunctionBody, types);
                foreach (var root in CheckRoots(fn.Checks, scope, fn.Name, target, syntactic: true, sequenced: true, types))
                    yield return root;
                break;
            }
            case ShapeDecl shape:
            {
                var decoration = shape.Transitions is null ? null
                    : (fold ?? TransitionDecoration.Fold(modules is { Count: > 0 } ? modules : [module])).Of(shape);
                foreach (var root in ShapeRoots(module, shape.Name, shape.Fields, shape.Checks, shape.Transitions, modules, decoration))
                    yield return root;
                break;
            }
            case EntityDecl entity:
            {
                var decoration = entity.Transitions is null ? null
                    : (fold ?? TransitionDecoration.Fold(modules is { Count: > 0 } ? modules : [module])).Of(entity);
                foreach (var root in ShapeRoots(module, entity.Name, entity.Fields, entity.Checks, entity.Transitions, modules, decoration))
                    yield return root;
                break;
            }
            case UnionDecl { Transitions: { } unionTransitions } union:
                // A union block's arrows bind no fields: the state is the value.
                foreach (var root in TransitionRoots(module, union.Name, [], unionTransitions, modules))
                    yield return root;
                break;
            case TypeAliasDecl alias:
            {
                var scope = new Dictionary<string, string>(System.StringComparer.Ordinal)
                {
                    ["value"] = alias.BaseType.Name,
                };
                var types = new Dictionary<string, TypeRef>(System.StringComparer.Ordinal)
                {
                    ["value"] = alias.BaseType,
                };
                foreach (var root in CheckRoots(alias.Checks, scope, alias.Name, $"{module.Name}.{alias.Name}",
                    syntactic: false, sequenced: !boundaryParser, types))
                    yield return root;
                break;
            }
        }
    }

    private static IEnumerable<CodeRoot> ShapeRoots(
        ModuleDecl module, string name, IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks, TransitionsBlock? transitions, IReadOnlyList<ModuleDecl>? modules,
        TransitionFold.Decoration? decoration = null)
    {
        var target = $"{module.Name}.{name}";
        var fieldScope = FieldScope(fields);
        var fieldTypes = FieldTypes(fields);
        foreach (var root in CheckRoots(checks, fieldScope, name, target, syntactic: true, sequenced: false, fieldTypes,
                     hostFields: new HashSet<string>(fields.Select(f => f.Name), StringComparer.Ordinal)))
            yield return root;

        if (transitions is not null && decoration is not { Refused: true })
            foreach (var root in TransitionRoots(module, name, fields, transitions, modules, decoration))
                yield return root;
    }

    public static IEnumerable<CodeRoot> TransitionRoots(
        ModuleDecl module, string name, IReadOnlyList<FieldDecl> fields, TransitionsBlock transitions,
        IReadOnlyList<ModuleDecl>? modules = null, TransitionFold.Decoration? decoration = null)
    {
        if (decoration is { Refused: true })
            yield break;

        var target = $"{module.Name}.{name}";
        var fieldScope = FieldScope(fields);
        var fieldTypes = FieldTypes(fields);

        // The record seed (#744) is built before any state exists.
        if (transitions.InitRecord is { } record)
            foreach (var assignment in record)
                yield return new CodeRoot(assignment.Value, new Dictionary<string, string>(System.StringComparer.Ordinal),
                    name, target, SyntacticExhaustiveness: false, InitialGuards: new List<PathGuard>(),
                    CodeRootKind.TransitionInit);

        var writtenScopes = new Dictionary<string, Dictionary<string, TypeRef>>(System.StringComparer.Ordinal);
        if (decoration is not null)
        {
            var seenDecorations = new HashSet<TransitionEntry>(ReferenceComparer.Instance);
            foreach (var lent in decoration.Transitions)
            {
                if (lent.Decoration?.Clauses is not { } clauses)
                    continue;
                var scope = new Dictionary<string, string>(fieldScope, System.StringComparer.Ordinal);
                var types = new Dictionary<string, TypeRef>(fieldTypes, System.StringComparer.Ordinal);
                foreach (var p in lent.Parameters)
                {
                    scope[p.Name] = p.Type.Name;
                    types[p.Name] = p.Type;
                }
                AddCapabilities(decoration.CapabilitiesInForce, scope, types);
                HashSet<string>? hostFields = null;
                if (fieldScope.Count > 0)
                {
                    hostFields = new HashSet<string>(fieldScope.Keys, System.StringComparer.Ordinal);
                    foreach (var p in lent.Parameters) hostFields.Remove(p.Name);
                    foreach (var capability in decoration.CapabilitiesInForce) hostFields.Remove(capability);
                }

                var isFirst = seenDecorations.Add(lent.Decoration);
                string? entryScope = null;
                var secondaryOverload = false;
                if (isFirst)
                {
                    writtenScopes[lent.Declared.Name] = types;
                }
                else
                {
                    var sameScope = writtenScopes.TryGetValue(lent.Declared.Name, out var written)
                        && written.All(pair => types.TryGetValue(pair.Key, out var type)
                            && type.Format() == pair.Value.Format());
                    if (sameScope)
                        continue;
                    entryScope = $"{name}.{decoration.NameOf(lent)}";
                    secondaryOverload = true;
                }

                var arrowPassed = new List<PathGuard>();
                foreach (var check in clauses.Checks)
                {
                    yield return new CodeRoot(check.Condition, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.CheckCondition, types,
                        check.Label, Copy: false, EntryScope: entryScope)
                    {
                        HostFields = hostFields,
                        SecondaryOverload = secondaryOverload,
                    };
                    var rej = new List<PathGuard>(arrowPassed) { new PathGuard(check.Condition, Negated: true) };
                    yield return new CodeRoot(check.RejectsExpr, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: rej, CodeRootKind.RejectionPayload, types, Copy: false, EntryScope: entryScope)
                    {
                        HostFields = hostFields,
                        SecondaryOverload = secondaryOverload,
                    };
                    arrowPassed.Add(new PathGuard(check.Condition, Negated: false));
                }
                foreach (var update in clauses.WithUpdates)
                    yield return new CodeRoot(update.Value, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.TransitionWithUpdate, types,
                        Copy: false, EntryScope: entryScope)
                    {
                        HostFields = hostFields,
                        SecondaryOverload = secondaryOverload,
                    };
            }
        }

        var stateUnion = transitions.TargetField is { } governed
            ? fields.FirstOrDefault(field => field.Name == governed)?.Type
            : transitions.WholeRecord ? null : TypeRef.Simple(name, transitions.Location);
        var unionNamed = TransitionFacts.UnionsIn(module, modules ?? []);
        var fieldsOf = TransitionFacts.RecordFieldsIn(module, modules ?? []);
        var instantiatedFieldsOf = TransitionFacts.RecordFieldsByTypeIn(module, modules ?? []);
        var paths = new BinderPathContext(unionNamed, fieldsOf, stateUnion);
        var inputs = (decoration is not null ? Enumerable.Empty<(TransitionEntry Entry, HandlesGroup? Group)>()
                : transitions.Entries.Select(entry => (Entry: entry, Group: (HandlesGroup?)null)))
            .Concat(transitions.Handles.SelectMany(group => group.Facts.Select(fact => (Entry: fact, Group: (HandlesGroup?)group))));
        foreach (var (entry, group) in inputs)
        {
            var scope = new Dictionary<string, string>(fieldScope, System.StringComparer.Ordinal);
            var types = new Dictionary<string, TypeRef>(fieldTypes, System.StringComparer.Ordinal);
            foreach (var p in entry.Params)
            {
                scope[p.Name] = p.Type.Name;
                types[p.Name] = p.Type;
            }
            if (group is null)
                AddCapabilities(transitions.Capabilities, scope, types);
            else if (entry.Binding is { } binding)
            {
                var (heldName, held) = TransitionPatterns.HeldBy(
                    group.Union.Name, unionNamed(group.Union.Name), entry.Name, group.Union);
                scope[binding] = heldName;
                types.Remove(binding);
                if (held is not null) types[binding] = held;
            }
            var entryScope0 = scope;
            var entryTypes0 = types;
            HashSet<string>? entryFields = null;
            if (fieldScope.Count > 0)
            {
                entryFields = new HashSet<string>(fieldScope.Keys, System.StringComparer.Ordinal);
                foreach (var p in entry.Params) entryFields.Remove(p.Name);
                if (group is null)
                    foreach (var capability in transitions.Capabilities) entryFields.Remove(capability);
                else if (entry.Binding is { } bindingName)
                    entryFields.Remove(bindingName);
            }
            var hostFields = entryFields;
            foreach (var arrow in entry.Arrows)
            {
                scope = entryScope0;
                types = entryTypes0;
                hostFields = entryFields;
                if (TransitionPatterns.ArrowScope(entry.HeadPattern, group, arrow.SourcePatterns, stateUnion, unionNamed, fieldsOf, instantiatedFieldsOf) is { Count: > 0 } bound)
                {
                    scope = new Dictionary<string, string>(entryScope0, System.StringComparer.Ordinal);
                    types = new Dictionary<string, TypeRef>(entryTypes0, System.StringComparer.Ordinal);
                    if (entryFields is not null)
                        hostFields = new HashSet<string>(entryFields, System.StringComparer.Ordinal);
                    foreach (var (binder, typeName, type) in bound)
                    {
                        types.Remove(binder);
                        if (typeName is null) scope.Remove(binder);
                        else scope[binder] = typeName;
                        if (type is not null) types[binder] = type;
                        hostFields?.Remove(binder);
                    }
                }
                if (arrow.Inherited && !arrow.ClauseCopy)
                    writtenScopes[entry.Name] = types;
                var copy = arrow.ClauseCopy
                    && (!ReferenceEquals(arrow, entry.Arrows[0])
                        || (writtenScopes.TryGetValue(entry.Name, out var written)
                            && written.All(name => types.TryGetValue(name.Key, out var type)
                                && type.Format() == name.Value.Format())));
                var entryScope = arrow.ClauseCopy && !copy ? $"{name}.{TransitionChains.OverloadName(transitions, entry)}" : null;
                var excluded = group is null
                    ? EarlierGuardsFailed(entry, arrow, paths)
                    : EarlierFactGuardsFailed(group, entry, arrow, paths);
                var arrowPassed = new List<PathGuard>(excluded);
                if (arrow.Guard is { } guard)
                {
                    yield return new CodeRoot(guard, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(excluded), CodeRootKind.TransitionGuard, types) { HostFields = hostFields };
                    arrowPassed.Add(new PathGuard(guard, Negated: false));
                }
                foreach (var check in arrow.Checks)
                {
                    yield return new CodeRoot(check.Condition, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.CheckCondition, types,
                        check.Label, copy, entryScope) { HostFields = hostFields };
                    var rej = new List<PathGuard>(arrowPassed) { new PathGuard(check.Condition, Negated: true) };
                    yield return new CodeRoot(check.RejectsExpr, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: rej, CodeRootKind.RejectionPayload, types, Copy: copy, EntryScope: entryScope) { HostFields = hostFields };
                    arrowPassed.Add(new PathGuard(check.Condition, Negated: false));
                }
                if (!arrow.Inherited && arrow.TargetVariant is { } targetVariant)
                    yield return new CodeRoot(targetVariant, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.TransitionTarget, types) { HostFields = hostFields };
                foreach (var update in arrow.WithUpdates)
                    yield return new CodeRoot(update.Value, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.TransitionWithUpdate, types, Copy: copy, EntryScope: entryScope) { HostFields = hostFields };
            }
            scope = entryScope0;
            types = entryTypes0;
            if (entry.OtherwiseRejects is { } otherwise)
                yield return new CodeRoot(otherwise, scope, name, target, SyntacticExhaustiveness: false,
                    InitialGuards: FallthroughGuards(entry, paths), CodeRootKind.RejectionPayload, types) { HostFields = entryFields };
        }
    }

    private static List<PathGuard> EarlierGuardsFailed(
        TransitionEntry entry, TransitionArrow arrow, BinderPathContext paths)
    {
        List<AstNode>? shared = null;
        foreach (var source in TransitionChains.SourcesOf(arrow))
        {
            if (TransitionChains.ArmShadowed(entry, arrow, source))
                continue;
            var here = paths.At(entry, null, arrow, source);
            var above = TransitionChains.Chain(entry, source)
                .TakeWhile(earlier => !ReferenceEquals(earlier, arrow))
                .Select(earlier => ChainGuardTranslation.Translate(
                    earlier.Guard!, paths.At(entry, null, earlier, source), here))
                .OfType<AstNode>()
                .ToList();
            shared = shared is null ? above : SharedGuards(shared, above);
        }
        return (shared ?? []).Select(g => new PathGuard(g, Negated: true)).ToList();
    }

    private static List<PathGuard> EarlierFactGuardsFailed(
        HandlesGroup group, TransitionEntry fact, TransitionArrow arrow, BinderPathContext paths)
    {
        IReadOnlyList<string?> sources = arrow.FromAny ? [null] : [.. arrow.SourceVariants];
        List<AstNode>? shared = null;
        foreach (var source in sources)
        {
            var here = paths.At(fact, group, arrow, source);
            var read = new List<AstNode>();
            foreach (var (earlierFact, earlier) in TransitionFacts.ArrowsOf(group, fact.Name))
            {
                if (ReferenceEquals(earlier, arrow))
                    break;
                var leavesEvery = earlier.FromAny
                    || !arrow.FromAny && arrow.SourceVariants.All(state => earlier.SourceVariants.Contains(state));
                if (earlier.Guard is { } guard && leavesEvery
                    && ChainGuardTranslation.Translate(guard, paths.At(earlierFact, group, earlier, source), here) is { } translated)
                    read.Add(translated);
            }
            shared = shared is null ? read : SharedGuards(shared, read);
        }
        return (shared ?? []).Select(g => new PathGuard(g, Negated: true)).ToList();
    }

    private sealed record BinderPathContext(
        System.Func<string, UnionDecl?> UnionNamed,
        System.Func<string, IReadOnlyList<FieldDecl>?> FieldsOf,
        TypeRef? StateUnion)
    {
        public Dictionary<string, string?> At(
            TransitionEntry entry, HandlesGroup? group, TransitionArrow arrow, string? source)
        {
            var all = new List<(string Name, string? Path)>();
            if (group is not null)
            {
                if (entry.Binding is { } whole)
                    all.Add((whole, ChainGuardTranslation.FactRoot));
                if (entry.HeadPattern is { } head)
                    all.AddRange(TransitionPatterns.BinderPaths(
                        head, ChainGuardTranslation.FactRoot, UnionNamed(group.Union.Name), FieldsOf));
            }
            if (StateUnion is not null)
                for (var i = 0; i < arrow.SourceVariants.Count; i++)
                    if ((source is null || arrow.SourceVariants[i] == source)
                        && TransitionPatterns.SourceAt(arrow, i) is { } pattern)
                        all.AddRange(TransitionPatterns.BinderPaths(
                            pattern, $"{ChainGuardTranslation.StateRoot}:{arrow.SourceVariants[i]}",
                            UnionNamed(StateUnion.Name), FieldsOf));
            var merged = new Dictionary<string, string?>(System.StringComparer.Ordinal);
            foreach (var (name, path) in all)
                merged[name] = merged.TryGetValue(name, out var known) && known != path ? null : path;
            return merged;
        }
    }

    private static List<AstNode> SharedGuards(List<AstNode> shared, List<AstNode> chain)
    {
        var unbound = new UnboundHir(null);
        var written = new HashSet<string>(
            chain.Select(guard => LogicHasher.HirFormOf(unbound.Expression(guard))),
            System.StringComparer.Ordinal);
        return shared.Where(guard => written.Contains(LogicHasher.HirFormOf(unbound.Expression(guard)))).ToList();
    }

    private static List<PathGuard> FallthroughGuards(TransitionEntry entry, BinderPathContext paths)
    {
        List<AstNode>? shared = null;
        var none = new Dictionary<string, string?>(System.StringComparer.Ordinal);
        foreach (var source in TransitionChains.OpenSources(entry))
        {
            var chain = TransitionChains.Chain(entry, source)
                .Select(arrow => ChainGuardTranslation.Translate(arrow.Guard!, paths.At(entry, null, arrow, source), none))
                .OfType<AstNode>()
                .ToList();
            shared = shared is null ? chain : SharedGuards(shared, chain);
        }
        return (shared ?? []).Select(g => new PathGuard(g, Negated: true)).ToList();
    }

    private static IEnumerable<CodeRoot> CheckRoots(
        IReadOnlyList<CheckClause> checks,
        IReadOnlyDictionary<string, string> scope,
        string contextName,
        string target,
        bool syntactic,
        bool sequenced,
        IReadOnlyDictionary<string, TypeRef>? types = null,
        HashSet<string>? hostFields = null)
    {
        var passed = new List<PathGuard>(); // conditions of the earlier checks (sequenced only)
        foreach (var check in checks)
        {
            var condGuards = sequenced ? new List<PathGuard>(passed) : new List<PathGuard>();
            yield return new CodeRoot(check.Condition, scope, contextName, target, syntactic,
                InitialGuards: condGuards, CodeRootKind.CheckCondition, types, check.Label);
            var rej = sequenced ? new List<PathGuard>(passed) : new List<PathGuard>();
            rej.Add(new PathGuard(check.Condition, Negated: true));
            yield return new CodeRoot(check.RejectsExpr, scope, contextName, target, syntactic, InitialGuards: rej,
                CodeRootKind.RejectionPayload, types) { HostFields = hostFields };
            if (sequenced) passed.Add(new PathGuard(check.Condition, Negated: false));
        }
    }

    private static List<PathGuard> AllChecksPassed(IReadOnlyList<CheckClause> checks)
    {
        var guards = new List<PathGuard>(checks.Count);
        foreach (var c in checks)
            guards.Add(new PathGuard(c.Condition, Negated: false));
        return guards;
    }

    private static readonly PathGuard[] EmptyGuards = System.Array.Empty<PathGuard>();

    private static Dictionary<string, string> ParamScope(IReadOnlyList<ParamDecl> parameters)
    {
        var scope = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var p in parameters)
            scope[p.Name] = p.Type.Name;
        return scope;
    }

    private static void AddCapabilities(
        IReadOnlyList<string> capabilities,
        Dictionary<string, string> scope,
        Dictionary<string, TypeRef> types)
    {
        foreach (var capability in capabilities)
        {
            if (Capabilities.DeclaredType(capability) is not { } type) continue;
            scope[capability] = type.Name;
            types[capability] = type;
        }
    }

    private static Dictionary<string, string> FieldScope(IReadOnlyList<FieldDecl> fields)
    {
        var scope = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var f in fields)
            scope[f.Name] = f.Type.Name;
        return scope;
    }

    private static Dictionary<string, TypeRef> ParamTypes(IReadOnlyList<ParamDecl> parameters)
    {
        var types = new Dictionary<string, TypeRef>(System.StringComparer.Ordinal);
        foreach (var p in parameters)
            types[p.Name] = p.Type;
        return types;
    }

    private static Dictionary<string, TypeRef> FieldTypes(IReadOnlyList<FieldDecl> fields)
    {
        var types = new Dictionary<string, TypeRef>(System.StringComparer.Ordinal);
        foreach (var f in fields)
            types[f.Name] = f.Type;
        return types;
    }

    private sealed class ReferenceComparer : IEqualityComparer<TransitionEntry>
    {
        public static readonly ReferenceComparer Instance = new();
        public bool Equals(TransitionEntry? x, TransitionEntry? y) => ReferenceEquals(x, y);
        public int GetHashCode(TransitionEntry obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
