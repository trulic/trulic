using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal enum CodeRootKind
{
    FunctionBody,
    CheckCondition,
    RejectionPayload,
    TransitionTarget,
    TransitionWithUpdate,
    TransitionEvent,
    TransitionGuard,
    TransitionInit,
}

internal readonly record struct CodeRoot(
    SyntaxView Node,
    IReadOnlyDictionary<string, string> Scope,
    string ContextName,
    string TargetFqn,
    bool SyntacticExhaustiveness,
    IReadOnlyList<PathGuard> InitialGuards,
    CodeRootKind Kind,
    IReadOnlyDictionary<string, WrittenType>? Types = null,
    string? CheckLabel = null,
    bool Copy = false,
    string? EntryScope = null)
{
    public HashSet<string>? HostFields { get; init; }

    public (TransitionSyntax Decoration, int At)? SecondaryOverload { get; init; }
}

internal static class CodeRootEnumerator
{
    private const int PerModule = 8;

    private sealed class RootCacheEntry(ParsedModule[] modules, bool boundaryParser, CodeRoot[] roots)
    {
        public ParsedModule[] Modules { get; } = modules;
        public bool BoundaryParser { get; } = boundaryParser;
        public CodeRoot[] Roots { get; } = roots;
    }

    private sealed class StandaloneRoots
    {
        public CodeRoot[]? WithoutBoundaryParser;
        public CodeRoot[]? WithBoundaryParser;
    }

    private static readonly ConditionalWeakTable<ParsedModule, StandaloneRoots> StandaloneCache = new();
    private static readonly ConditionalWeakTable<ParsedModule, List<RootCacheEntry>> EnumerateCache = new();

    public static IEnumerable<CodeRoot> Enumerate(
        ParsedModule module, IReadOnlyList<ParsedModule>? modules = null, bool boundaryParser = false, TransitionFold? fold = null)
    {
        var syntax = VariantDomains.TryModuleSyntax(module);
        var skipCache = ReferenceEquals(fold, TransitionFold.WithoutFold);

        // Modules without transitions depend only on their own parse, not on the surrounding program list.
        if (!skipCache && (syntax is null || !syntax.DeclaresTransitions))
        {
            var standalone = StandaloneCache.GetOrCreateValue(module);
            var cached = boundaryParser
                ? System.Threading.Volatile.Read(ref standalone.WithBoundaryParser)
                : System.Threading.Volatile.Read(ref standalone.WithoutBoundaryParser);
            if (cached is not null)
                return cached;

            var built = BuildRoots(module, syntax, modules, boundaryParser, TransitionFold.Empty);
            if (boundaryParser)
                return System.Threading.Interlocked.CompareExchange(ref standalone.WithBoundaryParser, built, null) ?? built;
            return System.Threading.Interlocked.CompareExchange(ref standalone.WithoutBoundaryParser, built, null) ?? built;
        }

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
        var roots = BuildRoots(module, syntax, modules, boundaryParser, resolvedFold);
        if (entries is not null)
        {
            var key = modules is null || modules.Count == 0 ? Array.Empty<ParsedModule>() : modules.ToArray();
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

    private static CodeRoot[] BuildRoots(
        ParsedModule module, ModuleSyntax? syntax, IReadOnlyList<ParsedModule>? modules, bool boundaryParser, TransitionFold resolvedFold)
    {
        if (syntax is null)
            return Array.Empty<CodeRoot>();
        var list = new List<CodeRoot>();
        foreach (var decl in syntax.Declarations)
            list.AddRange(Enumerate(module, decl, modules, boundaryParser, resolvedFold));
        return list.ToArray();
    }

    private static bool SameModules(ParsedModule[] cached, IReadOnlyList<ParsedModule>? modules)
    {
        var count = modules?.Count ?? 0;
        if (cached.Length != count) return false;
        for (var i = 0; i < count; i++)
            if (!ReferenceEquals(cached[i], modules![i]))
                return false;
        return true;
    }

    public static IEnumerable<CodeRoot> Enumerate(
        ParsedModule module, DeclarationSyntax decl, IReadOnlyList<ParsedModule>? modules = null, bool boundaryParser = false, TransitionFold? fold = null)
    {
        switch (decl)
        {
            case FunctionDeclarationSyntax fn:
            {
                var fnName = fn.Name ?? "";
                var scope = ParamScope(fn.Params);
                var types = ParamTypes(fn.Params);
                AddCapabilities(fn.Capabilities, scope, types);
                var target = $"{module.Name}.{fnName}";
                if (fn.Body is not null)
                    yield return new CodeRoot(fn.Body, scope, fnName, target, SyntacticExhaustiveness: true,
                        InitialGuards: AllChecksPassed(fn.Checks), CodeRootKind.FunctionBody, types);
                foreach (var root in CheckRoots(fn.Checks, scope, fnName, target, syntactic: true, sequenced: true, types))
                    yield return root;
                break;
            }
            case RecordDeclarationSyntax record:
            {
                var recordName = record.Name ?? "";
                var decoration = record.Transitions is null ? null
                    : (fold ?? TransitionDecoration.Fold(modules is { Count: > 0 } ? modules : [module])).Of(record);
                foreach (var root in ShapeRoots(module, recordName, record.Fields, record.Checks, record.Transitions, modules, decoration))
                    yield return root;
                break;
            }
            case UnionDeclarationSyntax { Transitions: { } unionTransitions } union:
                // A union block's arrows bind no fields: the state is the value.
                foreach (var root in TransitionRoots(module, union.Name ?? "", [], unionTransitions, modules))
                    yield return root;
                break;
            case TypeAliasDeclarationSyntax alias:
            {
                var aliasName = alias.Name ?? "";
                var scope = new Dictionary<string, string>(StringComparer.Ordinal);
                var types = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
                if (alias.BaseType is { } baseType)
                {
                    scope["value"] = baseType.Name ?? "";
                    types["value"] = WrittenType.Of(baseType);
                }
                foreach (var root in CheckRoots(alias.Checks, scope, aliasName, $"{module.Name}.{aliasName}",
                    syntactic: false, sequenced: !boundaryParser, types))
                    yield return root;
                break;
            }
        }
    }

    private static IEnumerable<CodeRoot> ShapeRoots(
        ParsedModule module, string name, IReadOnlyList<FieldDeclarationSyntax> fields,
        IReadOnlyList<CheckClauseSyntax> checks, TransitionsBlockSyntax? transitions, IReadOnlyList<ParsedModule>? modules,
        TransitionFold.Decoration? decoration = null)
    {
        var target = $"{module.Name}.{name}";
        var fieldScope = FieldScope(fields);
        var fieldTypes = FieldTypes(fields);
        foreach (var root in CheckRoots(checks, fieldScope, name, target, syntactic: true, sequenced: false, fieldTypes,
                     hostFields: new HashSet<string>(fields.Select(f => f.Name).OfType<string>(), StringComparer.Ordinal)))
            yield return root;

        if (transitions is not null && decoration is not { Refused: true })
            foreach (var root in TransitionRoots(module, name, fields, transitions, modules, decoration))
                yield return root;
    }

    public static IEnumerable<CodeRoot> TransitionRoots(
        ParsedModule module, string name, IReadOnlyList<FieldDeclarationSyntax> fields, TransitionsBlockSyntax transitions,
        IReadOnlyList<ParsedModule>? modules = null, TransitionFold.Decoration? decoration = null)
    {
        if (decoration is { Refused: true })
            yield break;

        var target = $"{module.Name}.{name}";
        var fieldScope = FieldScope(fields);
        var fieldTypes = FieldTypes(fields);

        // The record seed (#744) is built before any state exists.
        if (transitions.InitRecord is { } record)
            foreach (var assignment in record)
                if (assignment.Value is { } seedValue)
                    yield return new CodeRoot(seedValue, new Dictionary<string, string>(StringComparer.Ordinal),
                        name, target, SyntacticExhaustiveness: false, InitialGuards: new List<PathGuard>(),
                        CodeRootKind.TransitionInit);

        if (decoration is not null)
        {
            var writtenScopes = new Dictionary<string, Dictionary<string, WrittenType>>(StringComparer.Ordinal);
            var seenDecorations = new HashSet<TransitionSyntax>();
            foreach (var lent in decoration.Transitions)
            {
                if (lent.Decoration?.Clauses is not { } clauses)
                    continue;
                var scope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
                var types = new Dictionary<string, WrittenType>(fieldTypes, StringComparer.Ordinal);
                foreach (var p in lent.Parameters)
                {
                    scope[p.Name] = p.Type.Head;
                    types[p.Name] = p.Type;
                }
                AddCapabilities(decoration.CapabilitiesInForce, scope, types);
                HashSet<string>? hostFields = null;
                if (fieldScope.Count > 0)
                {
                    hostFields = new HashSet<string>(fieldScope.Keys, StringComparer.Ordinal);
                    foreach (var p in lent.Parameters) hostFields.Remove(p.Name);
                    foreach (var capability in decoration.CapabilitiesInForce) hostFields.Remove(capability);
                }

                var declaredName = lent.Declared.Name ?? "";
                var isFirst = seenDecorations.Add(lent.Decoration);
                string? entryScope = null;
                (TransitionSyntax Decoration, int At)? secondaryOverload = null;
                if (isFirst)
                {
                    writtenScopes[declaredName] = types;
                }
                else
                {
                    var sameScope = writtenScopes.TryGetValue(declaredName, out var written)
                        && written.All(pair => types.TryGetValue(pair.Key, out var type)
                            && type.Format() == pair.Value.Format());
                    if (sameScope)
                        continue;
                    entryScope = $"{name}.{decoration.NameOf(lent)}";
                    secondaryOverload = (lent.Decoration, lent.At);
                }

                var arrowPassed = new List<PathGuard>();
                foreach (var check in clauses.Checks)
                {
                    if (check.Condition is { } cond)
                    {
                        yield return new CodeRoot(cond, scope, name, target, SyntacticExhaustiveness: false,
                            InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.CheckCondition, types,
                            check.Label, Copy: false, EntryScope: entryScope)
                        {
                            HostFields = hostFields,
                            SecondaryOverload = secondaryOverload,
                        };
                        if (check.RejectsExpr is { } rejExpr)
                        {
                            var rej = new List<PathGuard>(arrowPassed) { new PathGuard(cond, Negated: true) };
                            yield return new CodeRoot(rejExpr, scope, name, target, SyntacticExhaustiveness: false,
                                InitialGuards: rej, CodeRootKind.RejectionPayload, types, Copy: false, EntryScope: entryScope)
                            {
                                HostFields = hostFields,
                                SecondaryOverload = secondaryOverload,
                            };
                        }
                        arrowPassed.Add(new PathGuard(cond, Negated: false));
                    }
                    else if (check.RejectsExpr is { } rejExpr)
                    {
                        yield return new CodeRoot(rejExpr, scope, name, target, SyntacticExhaustiveness: false,
                            InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.RejectionPayload, types, Copy: false, EntryScope: entryScope)
                        {
                            HostFields = hostFields,
                            SecondaryOverload = secondaryOverload,
                        };
                    }
                }
                foreach (var update in clauses.WithUpdates)
                    if (update.Value is { } updateValue)
                        yield return new CodeRoot(updateValue, scope, name, target, SyntacticExhaustiveness: false,
                            InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.TransitionWithUpdate, types,
                            Copy: false, EntryScope: entryScope)
                        {
                            HostFields = hostFields,
                            SecondaryOverload = secondaryOverload,
                        };
                foreach (var value in clauses.Events)
                    yield return new CodeRoot(value, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.TransitionEvent, types,
                        Copy: false, EntryScope: entryScope)
                    {
                        HostFields = hostFields,
                        SecondaryOverload = secondaryOverload,
                    };
            }
        }

        var stateUnion = transitions.TargetField is { } governed
            ? fields.FirstOrDefault(field => field.Name == governed)?.Type is { } governedType
                ? WrittenType.Of(governedType)
                : null
            : transitions.WholeRecord ? null : WrittenType.Simple(name, transitions.Location);
        var unionNamed = TransitionFacts.UnionsIn(module, modules ?? []);
        var fieldsOf = TransitionFacts.RecordFieldsIn(module, modules ?? []);
        var instantiatedFieldsOf = TransitionFacts.RecordFieldsByTypeIn(module, modules ?? []);
        var paths = new BinderPathContext(unionNamed, fieldsOf, stateUnion);

        if (decoration is null)
        {
            foreach (var entry in transitions.Entries)
            {
                var entryScope0 = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
                var entryTypes0 = new Dictionary<string, WrittenType>(fieldTypes, StringComparer.Ordinal);
                foreach (var p in entry.Params)
                {
                    if (p.Name is not { } pName || p.Type is not { } pType) continue;
                    entryScope0[pName] = pType.Name ?? "";
                    entryTypes0[pName] = WrittenType.Of(pType);
                }
                AddCapabilities(transitions.Capabilities, entryScope0, entryTypes0);
                HashSet<string>? entryFields = null;
                if (fieldScope.Count > 0)
                {
                    entryFields = new HashSet<string>(fieldScope.Keys, StringComparer.Ordinal);
                    foreach (var p in entry.Params)
                        if (p.Name is { } pName) entryFields.Remove(pName);
                    foreach (var capability in transitions.Capabilities) entryFields.Remove(capability);
                }
                foreach (var arrow in entry.Arrows)
                {
                    var (scope, types, hostFields) = ExtendWithArrowBinders(
                        entryScope0, entryTypes0, entryFields,
                        TransitionPatterns.ArrowScope(null, null, arrow.Sources, stateUnion, unionNamed, fieldsOf, instantiatedFieldsOf));
                    var excluded = EarlierGuardsFailed(entry, arrow, paths);
                    foreach (var root in EmitArrowRoots(arrow, scope, types, hostFields, excluded, name, target))
                        yield return root;
                }
                if (entry.OtherwiseRejects is { } otherwise)
                    yield return new CodeRoot(otherwise, entryScope0, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: FallthroughGuards(entry, paths), CodeRootKind.RejectionPayload, entryTypes0) { HostFields = entryFields };
            }
        }

        foreach (var group in transitions.Handles)
        {
            foreach (var fact in group.Facts)
            {
                var entryScope0 = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
                var entryTypes0 = new Dictionary<string, WrittenType>(fieldTypes, StringComparer.Ordinal);
                if (fact.Binding is { } binding && group.Union is { Name: { } groupUnionName } groupUnion)
                {
                    var (heldName, held) = TransitionPatterns.HeldBy(
                        groupUnionName, unionNamed(groupUnionName), fact.Name ?? "", WrittenType.Of(groupUnion));
                    entryScope0[binding] = heldName;
                    entryTypes0.Remove(binding);
                    if (held is not null) entryTypes0[binding] = held;
                }
                HashSet<string>? entryFields = null;
                if (fieldScope.Count > 0)
                {
                    entryFields = new HashSet<string>(fieldScope.Keys, StringComparer.Ordinal);
                    if (fact.Binding is { } bindingName)
                        entryFields.Remove(bindingName);
                }
                foreach (var arrow in fact.Arrows)
                {
                    var (scope, types, hostFields) = ExtendWithArrowBinders(
                        entryScope0, entryTypes0, entryFields,
                        TransitionPatterns.ArrowScope(fact.HeadPattern, group, arrow.Sources, stateUnion, unionNamed, fieldsOf, instantiatedFieldsOf));
                    var excluded = EarlierFactGuardsFailed(group, fact, arrow, paths);
                    foreach (var root in EmitArrowRoots(arrow, scope, types, hostFields, excluded, name, target))
                        yield return root;
                }
            }
        }
    }

    private static (Dictionary<string, string> Scope, Dictionary<string, WrittenType> Types, HashSet<string>? HostFields)
        ExtendWithArrowBinders(
            Dictionary<string, string> entryScope0,
            Dictionary<string, WrittenType> entryTypes0,
            HashSet<string>? entryFields,
            List<(string Name, string? TypeName, WrittenType? Type)> bound)
    {
        if (bound.Count == 0)
            return (entryScope0, entryTypes0, entryFields);
        var scope = new Dictionary<string, string>(entryScope0, StringComparer.Ordinal);
        var types = new Dictionary<string, WrittenType>(entryTypes0, StringComparer.Ordinal);
        var hostFields = entryFields is null ? null : new HashSet<string>(entryFields, StringComparer.Ordinal);
        foreach (var (binder, typeName, type) in bound)
        {
            types.Remove(binder);
            if (typeName is null) scope.Remove(binder);
            else scope[binder] = typeName;
            if (type is not null) types[binder] = type;
            hostFields?.Remove(binder);
        }
        return (scope, types, hostFields);
    }

    private static IEnumerable<CodeRoot> EmitArrowRoots(
        TransitionArrowSyntax arrow,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        HashSet<string>? hostFields,
        List<PathGuard> excluded,
        string name,
        string target)
    {
        var arrowPassed = new List<PathGuard>(excluded);
        if (arrow.Guard is { } guard)
        {
            yield return new CodeRoot(guard, scope, name, target, SyntacticExhaustiveness: false,
                InitialGuards: new List<PathGuard>(excluded), CodeRootKind.TransitionGuard, types) { HostFields = hostFields };
            arrowPassed.Add(new PathGuard(guard, Negated: false));
        }
        foreach (var check in arrow.Checks)
        {
            if (check.Condition is { } cond)
            {
                yield return new CodeRoot(cond, scope, name, target, SyntacticExhaustiveness: false,
                    InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.CheckCondition, types,
                    check.Label) { HostFields = hostFields };
                if (check.RejectsExpr is { } rejExpr)
                {
                    var rej = new List<PathGuard>(arrowPassed) { new PathGuard(cond, Negated: true) };
                    yield return new CodeRoot(rejExpr, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: rej, CodeRootKind.RejectionPayload, types) { HostFields = hostFields };
                }
                arrowPassed.Add(new PathGuard(cond, Negated: false));
            }
            else if (check.RejectsExpr is { } rejExpr)
            {
                yield return new CodeRoot(rejExpr, scope, name, target, SyntacticExhaustiveness: false,
                    InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.RejectionPayload, types) { HostFields = hostFields };
            }
        }
        if (arrow.TargetVariant is { } targetVariant)
            yield return new CodeRoot(targetVariant, scope, name, target, SyntacticExhaustiveness: false,
                InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.TransitionTarget, types) { HostFields = hostFields };
        foreach (var update in arrow.WithUpdates)
            if (update.Value is { } updateValue)
                yield return new CodeRoot(updateValue, scope, name, target, SyntacticExhaustiveness: false,
                    InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.TransitionWithUpdate, types) { HostFields = hostFields };
        foreach (var value in arrow.Events)
            yield return new CodeRoot(value, scope, name, target, SyntacticExhaustiveness: false,
                InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.TransitionEvent, types) { HostFields = hostFields };
    }

    private static List<PathGuard> EarlierGuardsFailed(
        TransitionSyntax entry, TransitionArrowSyntax arrow, BinderPathContext paths)
    {
        List<SyntaxView>? shared = null;
        foreach (var source in TransitionChains.SourcesOf(arrow))
        {
            if (TransitionChains.ArmShadowed(entry, arrow, source))
                continue;
            var here = paths.At(null, null, arrow, source);
            var above = TransitionChains.Chain(entry, source)
                .TakeWhile(earlier => !earlier.Equals(arrow))
                .Where(earlier => earlier.Guard is not null)
                .Select(earlier => ChainGuardTranslation.Translate(
                    earlier.Guard!, paths.At(null, null, earlier, source), here))
                .OfType<SyntaxView>()
                .ToList();
            shared = shared is null ? above : SharedGuards(shared, above);
        }
        return (shared ?? []).Select(g => new PathGuard(g, Negated: true)).ToList();
    }

    private static List<PathGuard> EarlierFactGuardsFailed(
        FactGroupSyntax group, FactSyntax fact, TransitionArrowSyntax arrow, BinderPathContext paths)
    {
        var factName = fact.Name ?? "";
        var arrowSources = arrow.SourceVariants;
        IReadOnlyList<string?> sources = arrow.FromAny ? [null] : [.. arrowSources];
        List<SyntaxView>? shared = null;
        foreach (var source in sources)
        {
            var here = paths.At(fact, group, arrow, source);
            var read = new List<SyntaxView>();
            foreach (var (earlierFact, earlier) in TransitionFacts.ArrowsOf(group, factName))
            {
                if (earlier.Equals(arrow))
                    break;
                var earlierSources = earlier.SourceVariants;
                var leavesEvery = earlier.FromAny
                    || !arrow.FromAny && arrowSources.All(state => earlierSources.Contains(state));
                if (earlier.Guard is { } guard && leavesEvery
                    && ChainGuardTranslation.Translate(guard, paths.At(earlierFact, group, earlier, source), here) is { } translated)
                    read.Add(translated);
            }
            shared = shared is null ? read : SharedGuards(shared, read);
        }
        return (shared ?? []).Select(g => new PathGuard(g, Negated: true)).ToList();
    }

    private sealed record BinderPathContext(
        Func<string, UnionDeclarationSyntax?> UnionNamed,
        Func<string, IReadOnlyList<VariantField>?> FieldsOf,
        WrittenType? StateUnion)
    {
        public Dictionary<string, string?> At(
            FactSyntax? fact, FactGroupSyntax? group, TransitionArrowSyntax arrow, string? source)
        {
            var all = new List<(string Name, string? Path)>();
            if (group is not null && fact is not null)
            {
                if (fact.Binding is { } whole)
                    all.Add((whole, ChainGuardTranslation.FactRoot));
                if (fact.HeadPattern is { } head && group.Union?.Name is { } unionName)
                    all.AddRange(TransitionPatterns.BinderPaths(
                        head, ChainGuardTranslation.FactRoot, UnionNamed(unionName), FieldsOf));
            }
            if (StateUnion is not null)
            {
                var sourceVariants = arrow.SourceVariants;
                for (var i = 0; i < sourceVariants.Count; i++)
                    if ((source is null || sourceVariants[i] == source)
                        && TransitionPatterns.SourceAt(arrow, i) is { } pattern)
                        all.AddRange(TransitionPatterns.BinderPaths(
                            pattern, $"{ChainGuardTranslation.StateRoot}:{sourceVariants[i]}",
                            UnionNamed(StateUnion.Head), FieldsOf));
            }
            var merged = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (name, path) in all)
                merged[name] = merged.TryGetValue(name, out var known) && known != path ? null : path;
            return merged;
        }
    }

    private static List<SyntaxView> SharedGuards(List<SyntaxView> shared, List<SyntaxView> chain)
    {
        var written = new HashSet<string>(chain.Select(GuardKey), StringComparer.Ordinal);
        return shared.Where(guard => written.Contains(GuardKey(guard))).ToList();
    }

    private static string GuardKey(SyntaxView guard)
    {
        if (!HasBranchingExpr(guard))
            return SyntaxSpelling.Spell(guard);
        var sb = new StringBuilder();
        AppendGuardKey(guard, sb);
        return sb.ToString();
    }

    private static bool HasBranchingExpr(SyntaxView view)
    {
        if (view is TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax or BlockSyntax)
            return true;
        foreach (var child in SyntaxWalk.Children(view))
            if (HasBranchingExpr(child))
                return true;
        return false;
    }

    private static void AppendGuardKey(SyntaxView view, StringBuilder sb)
    {
        while (view is ParenthesizedExpressionSyntax { Expression: { } innerExpr })
            view = innerExpr;
        while (view is ParenthesizedPatternSyntax { Pattern: { } innerPat })
            view = innerPat;

        if (!HasBranchingExpr(view))
        {
            sb.Append(SyntaxSpelling.Spell(view));
            return;
        }

        sb.Append('(').Append(view.Kind);
        switch (view)
        {
            case BinaryExpressionSyntax bin:
                sb.Append(' ').Append(bin.Operator);
                break;
            case UnaryExpressionSyntax una:
                sb.Append(' ').Append(una.Operator);
                break;
            case MemberAccessExpressionSyntax mem:
                sb.Append(' ').Append(mem.MemberName);
                break;
            case LambdaExpressionSyntax lam:
                sb.Append(' ').Append(string.Join(",", lam.Parameters));
                break;
            case LetStatementSyntax let:
                sb.Append(' ').Append(let.Name);
                break;
        }
        foreach (var child in SyntaxWalk.Children(view))
        {
            sb.Append(' ');
            AppendGuardKey(child, sb);
        }
        sb.Append(')');
    }

    private static List<PathGuard> FallthroughGuards(TransitionSyntax entry, BinderPathContext paths)
    {
        List<SyntaxView>? shared = null;
        var none = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var source in TransitionChains.OpenSources(entry))
        {
            var chain = TransitionChains.Chain(entry, source)
                .Where(arrow => arrow.Guard is not null)
                .Select(arrow => ChainGuardTranslation.Translate(arrow.Guard!, paths.At(null, null, arrow, source), none))
                .OfType<SyntaxView>()
                .ToList();
            shared = shared is null ? chain : SharedGuards(shared, chain);
        }
        return (shared ?? []).Select(g => new PathGuard(g, Negated: true)).ToList();
    }

    private static IEnumerable<CodeRoot> CheckRoots(
        IReadOnlyList<CheckClauseSyntax> checks,
        IReadOnlyDictionary<string, string> scope,
        string contextName,
        string target,
        bool syntactic,
        bool sequenced,
        IReadOnlyDictionary<string, WrittenType>? types = null,
        HashSet<string>? hostFields = null)
    {
        var passed = new List<PathGuard>(); // conditions of the earlier checks (sequenced only)
        foreach (var check in checks)
        {
            if (check.Condition is { } condition)
            {
                var condGuards = sequenced ? new List<PathGuard>(passed) : new List<PathGuard>();
                yield return new CodeRoot(condition, scope, contextName, target, syntactic,
                    InitialGuards: condGuards, CodeRootKind.CheckCondition, types, check.Label);
                if (check.RejectsExpr is { } rejectsExpr)
                {
                    var rej = sequenced ? new List<PathGuard>(passed) : new List<PathGuard>();
                    rej.Add(new PathGuard(condition, Negated: true));
                    yield return new CodeRoot(rejectsExpr, scope, contextName, target, syntactic, InitialGuards: rej,
                        CodeRootKind.RejectionPayload, types) { HostFields = hostFields };
                }
                if (sequenced) passed.Add(new PathGuard(condition, Negated: false));
            }
            else if (check.RejectsExpr is { } rejectsExpr)
            {
                var rej = sequenced ? new List<PathGuard>(passed) : new List<PathGuard>();
                yield return new CodeRoot(rejectsExpr, scope, contextName, target, syntactic, InitialGuards: rej,
                    CodeRootKind.RejectionPayload, types) { HostFields = hostFields };
            }
        }
    }

    private static List<PathGuard> AllChecksPassed(IReadOnlyList<CheckClauseSyntax> checks)
    {
        var guards = new List<PathGuard>(checks.Count);
        foreach (var c in checks)
            if (c.Condition is { } condition)
                guards.Add(new PathGuard(condition, Negated: false));
        return guards;
    }

    private static Dictionary<string, string> ParamScope(IReadOnlyList<ParameterSyntax> parameters)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in parameters)
            if (p.Name is { } pName && p.Type is { } pType)
                scope[pName] = pType.Name ?? "";
        return scope;
    }

    private static void AddCapabilities(
        IReadOnlyList<string> capabilities,
        Dictionary<string, string> scope,
        Dictionary<string, WrittenType> types)
    {
        foreach (var capability in capabilities)
        {
            if (Capabilities.DeclaredTypeName(capability) is not { } typeName) continue;
            scope[capability] = typeName.Head;
            types[capability] = WrittenType.Of(typeName);
        }
    }

    private static Dictionary<string, string> FieldScope(IReadOnlyList<FieldDeclarationSyntax> fields)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in fields)
            if (f.Name is { } fName && f.Type is { } fType)
                scope[fName] = fType.Name ?? "";
        return scope;
    }

    private static Dictionary<string, WrittenType> ParamTypes(IReadOnlyList<ParameterSyntax> parameters)
    {
        var types = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
        foreach (var p in parameters)
            if (p.Name is { } pName && p.Type is { } pType)
                types[pName] = WrittenType.Of(pType);
        return types;
    }

    private static Dictionary<string, WrittenType> FieldTypes(IReadOnlyList<FieldDeclarationSyntax> fields)
    {
        var types = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
        foreach (var f in fields)
            if (f.Name is { } fName && f.Type is { } fType)
                types[fName] = WrittenType.Of(fType);
        return types;
    }
}
