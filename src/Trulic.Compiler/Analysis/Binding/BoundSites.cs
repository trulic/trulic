using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal readonly record struct BoundSite(
    AstNode Node,
    IReadOnlyDictionary<string, string> Scope,
    IReadOnlyDictionary<string, TypeRef> Types,
    IReadOnlyDictionary<string, BoundType> BoundTypes,
    IReadOnlyList<PathGuard> Guards,
    IReadOnlyDictionary<string, AstNode> Lets,
    IReadOnlyDictionary<string, AstNode> BindingInitializers,
    AstNode Root,
    ISet<string> Binders,
    ISet<string> UntypedCallbacks,
    bool UnrecordedCondition = false);

internal static class BoundSites
{
    private static readonly IReadOnlyDictionary<string, AstNode> EmptyLets =
        ImmutableDictionary<string, AstNode>.Empty.WithComparers(StringComparer.Ordinal);
    private static readonly IReadOnlyDictionary<string, AstNode> EmptyBindingInitializers = EmptyLets;
    private static readonly ISet<string> EmptyUntypedCallbacks =
        ImmutableHashSet<string>.Empty.WithComparer(StringComparer.Ordinal);

    public static IReadOnlyList<BoundSite> BranchResults(
        AstNode expression,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis)
    {
        var results = expression switch
        {
            IfExpr conditional => new[] { conditional.ThenBranch, conditional.ElseBranch }.ToList(),
            MatchExpr match => match.Arms.Select(arm => arm.Body).ToList(),
            TableExpr table => table.Rows.Select(row => row.Result).ToList(),
            _ => [],
        };
        if (results.Count == 0) return [];
        return Collect(
            expression,
            scope,
            analysis,
            Array.Empty<PathGuard>(),
            node => results.Any(result =>
                result.GetType() == node.GetType()
                && result.Location == node.Location
                && result.End == node.End),
            null,
            types);
    }

    internal static IDisposable TypedLets(
        ModuleAnalysis analysis,
        IReadOnlyDictionary<(SourceLocation, string), TypeRef?> lets)
    {
        var outer = analysis.TypingLets;
        analysis.TypingLets = lets;
        return new RestoreTypedLets(analysis, outer);
    }

    private static bool TypedLet(LetStatement let, ModuleAnalysis analysis, out TypeRef? type)
    {
        type = null;
        if (analysis.TypingLets is { } typing)
            return typing.TryGetValue((let.Location, let.Name), out type);
        return !analysis.IsTyping && analysis.Typed.TryGetLetScope(let.Location, let.Name, out type);
    }

    internal static IReadOnlyList<BoundSite> CollectFrom(
        BoundSite seed, AstNode node, Dictionary<string, string> scope, Dictionary<string, TypeRef> types,
        ModuleAnalysis analysis, Func<AstNode, bool> select)
    {
        var sites = new List<BoundSite>();
        Visit(node, scope, types, seed.Lets, CopyMap(seed.BindingInitializers), sites, analysis, seed.Guards, select, null,
            new HashSet<string>(seed.Binders, StringComparer.Ordinal),
            new HashSet<string>(seed.UntypedCallbacks, StringComparer.Ordinal), seed.UnrecordedCondition, null);
        for (var i = 0; i < sites.Count; i++)
            sites[i] = sites[i] with { Root = seed.Root };
        return sites;
    }

    private sealed class RestoreTypedLets(
        ModuleAnalysis analysis,
        IReadOnlyDictionary<(SourceLocation, string), TypeRef?>? outer) : IDisposable
    {
        public void Dispose() => analysis.TypingLets = outer;
    }

    private static bool CanCache(ModuleAnalysis analysis) =>
        analysis.TypingLets is null && !analysis.IsTyping && analysis.TypingKnownTypes is null;

    private static IReadOnlyList<BoundSite> FilterSites(BoundSite[] all, Func<AstNode, bool> select)
    {
        List<BoundSite>? matched = null;
        for (var i = 0; i < all.Length; i++)
        {
            if (select(all[i].Node))
            {
                matched ??= new List<BoundSite>();
                matched.Add(all[i]);
            }
        }
        return matched is null ? Array.Empty<BoundSite>() : matched;
    }

    public static IReadOnlyList<BoundSite> Collect(
        CodeRoot root, ModuleAnalysis analysis, Func<AstNode, bool> select)
    {
        if (CanCache(analysis))
        {
            if (analysis.TryGetCachedSites(root, out var cached))
                return FilterSites(cached, select);
            if (!ContainsSelectedNode(root.Node, select))
                return Array.Empty<BoundSite>();
            var all = CollectAllArray(root.Node, root.Scope, analysis, root.InitialGuards, root.Types);
            var stored = analysis.CacheSites(root, all);
            return FilterSites(stored, select);
        }
        return Collect(root.Node, root.Scope, analysis, root.InitialGuards, select, null, root.Types);
    }

    public static IReadOnlyList<BoundSite> Collect(
        ExpressionRoot root, ModuleAnalysis analysis, Func<AstNode, bool> select)
    {
        if (CanCache(analysis))
        {
            if (analysis.TryGetCachedSites(root, out var cached))
                return FilterSites(cached, select);
            if (!ContainsSelectedNode(root.Node, select))
                return Array.Empty<BoundSite>();
            var all = CollectExpressionRootAll(root, analysis);
            var stored = analysis.CacheSites(root, all);
            return FilterSites(stored, select);
        }
        var fields = SubjectMemberBindings.FieldTypes(root.PredicateSubject, analysis);
        if (fields.Count == 0)
            return Collect(root.Node, root.Scope, analysis, Array.Empty<PathGuard>(), select, null, root.Types);
        var scope = CopyMap(root.Scope);
        var types = root.Types is null ? new Dictionary<string, TypeRef>(StringComparer.Ordinal) : CopyMap(root.Types);
        foreach (var field in fields)
        {
            scope[field.Key] = ExpressionTypes.ScopeName(field.Value, analysis);
            types[field.Key] = field.Value;
        }
        return Collect(root.Node, scope, analysis, Array.Empty<PathGuard>(), select, null, types);
    }

    private static BoundSite[] CollectExpressionRootAll(ExpressionRoot root, ModuleAnalysis analysis)
    {
        var fields = SubjectMemberBindings.FieldTypes(root.PredicateSubject, analysis);
        if (fields.Count == 0)
            return CollectAllArray(root.Node, root.Scope, analysis, Array.Empty<PathGuard>(), root.Types);
        var scope = CopyMap(root.Scope);
        var types = root.Types is null ? new Dictionary<string, TypeRef>(StringComparer.Ordinal) : CopyMap(root.Types);
        foreach (var field in fields)
        {
            scope[field.Key] = ExpressionTypes.ScopeName(field.Value, analysis);
            types[field.Key] = field.Value;
        }
        return CollectAllArray(root.Node, scope, analysis, Array.Empty<PathGuard>(), types);
    }

    private static BoundSite[] CollectAllArray(
        AstNode root, IReadOnlyDictionary<string, string> baseScope, ModuleAnalysis analysis,
        IReadOnlyList<PathGuard> initialGuards, IReadOnlyDictionary<string, TypeRef>? baseTypes)
    {
        var list = Collect(root, baseScope, analysis, initialGuards, static _ => true, null, baseTypes);
        if (list.Count == 0) return Array.Empty<BoundSite>();
        if (list is BoundSite[] array) return array;
        var result = new BoundSite[list.Count];
        for (var i = 0; i < list.Count; i++) result[i] = list[i];
        return result;
    }

    public static IReadOnlyList<BoundSite> CollectEvaluated(
        ExpressionRoot root, ModuleAnalysis analysis, Func<AstNode, bool> select)
    {
        var sites = Collect(root, analysis, select);
        if (sites.Count == 0) return sites;

        var evaluated = analysis.GetOrAddEvaluatedNodes(sites[0].Root, static rootNode =>
        {
            var set = new HashSet<AstNode>(ByReference.Instance);
            CollectEvaluatedNodes(rootNode, set);
            return set;
        });
        List<BoundSite>? kept = null;
        for (var i = 0; i < sites.Count; i++)
        {
            if (evaluated.Contains(sites[i].Node))
            {
                kept ??= new List<BoundSite>(sites.Count);
                kept.Add(sites[i]);
            }
        }
        return kept is null ? Array.Empty<BoundSite>() : kept;
    }

    private static void CollectEvaluatedNodes(AstNode node, ISet<AstNode> into)
    {
        into.Add(node);
        foreach (var child in AstWalk.EvaluatedChildren(node))
            CollectEvaluatedNodes(child, into);
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();

        public bool Equals(AstNode x, AstNode y) => ReferenceEquals(x, y);

        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    public static IReadOnlyList<BoundSite> CollectMemberOperations(
        CodeRoot root, ModuleAnalysis analysis, Func<AstNode, bool> select) =>
        WithoutCallTargets(Collect(root, analysis, select));

    public static IReadOnlyList<BoundSite> CollectMemberOperations(
        ExpressionRoot root, ModuleAnalysis analysis, Func<AstNode, bool> select) =>
        WithoutCallTargets(Collect(root, analysis, select));

    private static List<BoundSite> WithoutCallTargets(IReadOnlyList<BoundSite> sites)
    {
        var targets = new HashSet<(SourceLocation, SourceLocation?)>(sites
            .Where(site => site.Node is CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr })
            .Select(site => (((CallExpr)site.Node).Target.Location, ((CallExpr)site.Node).Target.End)));
        return sites
            .Where(site => site.Node is not MemberAccessExpr and not QualifiedIdentifierExpr
                || !targets.Contains((site.Node.Location, site.Node.End)))
            .ToList();
    }

    public static ISet<string> BindersUnder(
        AstNode root, IReadOnlyDictionary<string, string> baseScope, ModuleAnalysis analysis)
    {
        var binders = new HashSet<string>(StringComparer.Ordinal);
        Collect(root, baseScope, analysis, Array.Empty<PathGuard>(), static _ => false, binders);
        return binders;
    }

    public static IReadOnlyList<BoundSite> CollectUnder(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        Func<AstNode, bool> select)
    {
        var sites = Collect(node, scope, analysis, Array.Empty<PathGuard>(), select, null, types);
        if (boundTypes is null || boundTypes.Count == 0) return sites;
        var kept = new List<BoundSite>(sites.Count);
        foreach (var site in sites)
        {
            var bound = new Dictionary<string, BoundType>(StringComparer.Ordinal);
            foreach (var pair in site.BoundTypes) bound[pair.Key] = pair.Value;
            foreach (var pair in boundTypes)
            {
                if (site.Types.TryGetValue(pair.Key, out var here)
                    && types.TryGetValue(pair.Key, out var entry)
                    && ReferenceEquals(here, entry))
                {
                    bound[pair.Key] = pair.Value;
                }
            }
            var names = site.Scope is TypedScope typed ? typed.Names : site.Scope;
            kept.Add(site with
            {
                Scope = new TypedScope(names, site.Types, bound, site.Binders),
                BoundTypes = bound,
            });
        }
        return kept;
    }

    public static IReadOnlyDictionary<AstNode, BoundSite> SitesUnder(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var sites = new Dictionary<AstNode, BoundSite>(ByReference.Instance);
        foreach (var site in CollectUnder(node, scope, types, boundTypes, analysis, static _ => true))
        {
            if (!sites.ContainsKey(site.Node))
                sites[site.Node] = site;
        }
        return sites;
    }

    public static IReadOnlyList<BoundSite> Collect(
        AstNode root, IReadOnlyDictionary<string, string> baseScope, ModuleAnalysis analysis,
        IReadOnlyList<PathGuard> initialGuards, Func<AstNode, bool> select,
        ISet<string>? binders = null, IReadOnlyDictionary<string, TypeRef>? baseTypes = null)
    {
        if (!baseScope.ContainsKey("self"))
        {
            if (FreeIdentifiers.ReferencesName(root, "self"))
                root = SelfFieldNormalizer.Normalize(root);
            List<PathGuard>? normalized = null;
            for (var i = 0; i < initialGuards.Count; i++)
            {
                var g = initialGuards[i];
                var node = FreeIdentifiers.ReferencesName(g.Node, "self")
                    ? SelfFieldNormalizer.Normalize(g.Node)
                    : g.Node;
                var companion = g.CompanionGuard is { } cg && FreeIdentifiers.ReferencesName(cg, "self")
                    ? SelfFieldNormalizer.Normalize(cg)
                    : g.CompanionGuard;
                if (!ReferenceEquals(node, g.Node) || !ReferenceEquals(companion, g.CompanionGuard))
                {
                    if (normalized is null)
                    {
                        normalized = new List<PathGuard>(initialGuards.Count);
                        for (var j = 0; j < i; j++) normalized.Add(initialGuards[j]);
                    }
                    normalized.Add(g with { Node = node, CompanionGuard = companion });
                }
                else
                {
                    normalized?.Add(g);
                }
            }
            if (normalized is not null) initialGuards = normalized;
        }

        if (binders is null && !ContainsSelectedNode(root, select))
            return Array.Empty<BoundSite>();

        var sites = new List<BoundSite>();
        var scope = CopyMap(baseScope);
        var types = baseTypes is null
            ? new Dictionary<string, TypeRef>(StringComparer.Ordinal)
            : CopyMap(baseTypes);
        var lets = new Dictionary<string, AstNode>(StringComparer.Ordinal);
        var bindingInitializers = new Dictionary<string, AstNode>(StringComparer.Ordinal);
        var inScope = new HashSet<string>(baseScope.Keys, StringComparer.Ordinal);
        // Empty at the root: nothing outside a lambda is a callback parameter.
        var untypedCallbacks = new HashSet<string>(StringComparer.Ordinal);
        Visit(root, scope, types, lets, bindingInitializers, sites,
            analysis, initialGuards, select, binders, inScope, untypedCallbacks, unrecorded: false, snapshot: null);
        for (var i = 0; i < sites.Count; i++)
            sites[i] = sites[i] with { Root = root };
        return sites;
    }

    private static bool ContainsSelectedNode(AstNode node, Func<AstNode, bool> select)
    {
        if (select(node)) return true;
        foreach (var child in AstWalk.Children(node))
            if (ContainsSelectedNode(child, select)) return true;
        return false;
    }

    // netstandard2.0 — Dictionary has no (IReadOnlyDictionary, comparer) ctor.
    private static Dictionary<string, TValue> CopyMap<TValue>(IReadOnlyDictionary<string, TValue> source)
    {
        var copy = new Dictionary<string, TValue>(source.Count, StringComparer.Ordinal);
        foreach (var kv in source) copy[kv.Key] = kv.Value;
        return copy;
    }

    private sealed class ScopeSnapshot(
        TypedScope scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType> boundTypes,
        IReadOnlyDictionary<string, AstNode> lets,
        IReadOnlyDictionary<string, AstNode> bindingInitializers,
        ISet<string> binders,
        ISet<string> untypedCallbacks)
    {
        public TypedScope Scope { get; } = scope;
        public IReadOnlyDictionary<string, TypeRef> Types { get; } = types;
        public IReadOnlyDictionary<string, BoundType> BoundTypes { get; } = boundTypes;
        public IReadOnlyDictionary<string, AstNode> Lets { get; } = lets;
        public IReadOnlyDictionary<string, AstNode> BindingInitializers { get; } = bindingInitializers;
        public ISet<string> Binders { get; } = binders;
        public ISet<string> UntypedCallbacks { get; } = untypedCallbacks;
    }

    private static ScopeSnapshot BuildSnapshot(
        Dictionary<string, string> scope,
        Dictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, AstNode> lets,
        Dictionary<string, AstNode> bindingInitializers,
        ISet<string> inScope,
        ISet<string> untypedCallbacks,
        ModuleAnalysis analysis)
    {
        var boundTypes = new Dictionary<string, BoundType>(types.Count, StringComparer.Ordinal);
        foreach (var pair in types)
            if (analysis.BindType(pair.Value) is { } bound)
                boundTypes[pair.Key] = bound;
        var siteTypes = new Dictionary<string, TypeRef>(types, StringComparer.Ordinal);
        var siteBinders = new HashSet<string>(inScope, StringComparer.Ordinal);
        IReadOnlyDictionary<string, AstNode> siteLets = EmptyLets;
        if (lets.Count != 0)
        {
            var letCopy = new Dictionary<string, AstNode>(lets.Count, StringComparer.Ordinal);
            foreach (var pair in lets)
                if (types.ContainsKey(pair.Key))
                    letCopy.Add(pair.Key, pair.Value);
            siteLets = letCopy;
        }
        return new ScopeSnapshot(
            new TypedScope(
                new Dictionary<string, string>(scope, StringComparer.Ordinal),
                siteTypes, boundTypes, siteBinders),
            siteTypes,
            boundTypes,
            siteLets,
            bindingInitializers.Count == 0
                ? EmptyBindingInitializers : CopyMap(bindingInitializers),
            siteBinders,
            untypedCallbacks.Count == 0
                ? EmptyUntypedCallbacks : new HashSet<string>(untypedCallbacks, StringComparer.Ordinal));
    }

    private static void Visit(
        AstNode? node, Dictionary<string, string> scope, Dictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, AstNode> lets,
        Dictionary<string, AstNode> bindingInitializers,
        List<BoundSite> sites,
        ModuleAnalysis analysis, IReadOnlyList<PathGuard> guards, Func<AstNode, bool> select,
        ISet<string>? binders, ISet<string> inScope, ISet<string> untypedCallbacks, bool unrecorded,
        ScopeSnapshot? snapshot)
    {
        if (node is null) return;
        if (select(node))
        {
            snapshot ??= BuildSnapshot(scope, types, lets, bindingInitializers, inScope, untypedCallbacks, analysis);
            sites.Add(new BoundSite(
                node,
                snapshot.Scope,
                snapshot.Types,
                snapshot.BoundTypes,
                guards,
                snapshot.Lets,
                snapshot.BindingInitializers,
                node,
                snapshot.Binders,
                snapshot.UntypedCallbacks,
                unrecorded));
        }
        switch (node)
        {
            case TableExpr t:
            {
                foreach (var iv in t.InputVars) Visit(iv, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                var colVars = new string?[t.InputVars.Count];
                for (var j = 0; j < t.InputVars.Count; j++)
                    colVars[j] = ExpressionTypes.PeelValueAccess(t.InputVars[j], scope, analysis) is IdentifierExpr cid
                        ? cid.Name
                        : null;
                var priorRows = new List<(List<(string Var, AstNode Pattern)> Pairs, bool Complete)>();
                foreach (var row in t.Rows)
                {
                    if (binders is not null)
                        foreach (var p in row.Patterns)
                            foreach (var bound in ExpressionTypes.ArmBoundNames(p))
                                binders.Add(bound);
                    foreach (var p in row.Patterns) Visit(p, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                    var rowGuards = new List<PathGuard>(guards.Count + priorRows.Count + row.Patterns.Count);
                    rowGuards.AddRange(guards);
                    var rowUnrecorded = unrecorded;
                    foreach (var (pairs, complete) in priorRows)
                        if (complete)
                            rowGuards.Add(new PathGuard(row, Negated: true, RowPatterns: pairs));
                        else
                            rowUnrecorded = true;
                    var mine = new List<(string Var, AstNode Pattern)>();
                    var mineComplete = row.Patterns.Count == colVars.Length;
                    var walk = Math.Min(row.Patterns.Count, colVars.Length);
                    for (var j = 0; j < walk; j++)
                    {
                        if (ExpressionTypes.IsWildcard(row.Patterns[j])) continue; // matches all — no constraint
                        if (colVars[j] is { } cv)
                        {
                            rowGuards.Add(new PathGuard(row.Patterns[j], Negated: false, SubjectVar: cv));
                            mine.Add((cv, row.Patterns[j]));
                        }
                        else
                        {
                            mineComplete = false;
                        }
                    }
                    if (!mineComplete)
                        rowUnrecorded = true;
                    IReadOnlyList<PathGuard> narrowed = rowGuards.Count == guards.Count ? guards : rowGuards;
                    var rowBound = RowBoundNames(row);
                    var rowScope = scope;
                    var rowTypes = types;
                    var rowLets = lets;
                    var rowInitializers = bindingInitializers;
                    var rowInScope = inScope;
                    var rowSnapshot = snapshot;
                    if (rowBound.Count > 0)
                    {
                        var typed = new Dictionary<string, string>(scope, StringComparer.Ordinal);
                        var typedRefs = types;
                        var columns = Math.Min(row.Patterns.Count, t.InputVars.Count);
                        for (var j = 0; j < columns; j++)
                        {
                            var columnOwner = ExpressionTypes.TypeNameOf(
                                t.InputVars[j], scope, analysis);
                            var columnUnion = ExpressionTypes.SubjectUnionTheNameMisses(
                                t.InputVars[j], columnOwner, scope, types, analysis, binders);
                            var columnType = colVars[j] is { } columnVar && types.TryGetValue(columnVar, out var declaredColumn)
                                ? declaredColumn
                                : null;
                            typed = ExpressionTypes.ExtendWithArmBindings(
                                row.Patterns[j], typed, analysis, columnOwner, columnType, columnUnion);
                            typedRefs = ExtendTypes(
                                typedRefs, row.Patterns[j], columnType, columnOwner, analysis, columnUnion);
                        }
                        for (var j = columns; j < row.Patterns.Count; j++)
                        {
                            typedRefs = ExtendTypes(typedRefs, row.Patterns[j], null, null, analysis);
                            foreach (var bound in ExpressionTypes.ArmBoundNames(row.Patterns[j]))
                                typed.Remove(bound);
                        }
                        rowScope = typed;
                        rowTypes = typedRefs;
                        foreach (var bound in rowBound) rowLets = DropLet(rowLets, bound);
                        foreach (var bound in rowBound) rowInitializers = DropInitializer(rowInitializers, bound);
                        rowInScope = Extend(inScope, rowBound);
                        rowSnapshot = null;
                    }
                    Visit(row.Result, rowScope, rowTypes, rowLets, rowInitializers, sites, analysis, narrowed, select, binders,
                        rowInScope, untypedCallbacks, rowUnrecorded, rowSnapshot);
                    priorRows.Add((mine, mineComplete));
                }
                break;
            }
            case Block b:
            {
                var hasLets = false;
                for (var i = 0; i < b.Statements.Count; i++)
                {
                    if (b.Statements[i] is LetStatement)
                    {
                        hasLets = true;
                        break;
                    }
                }
                if (!hasLets)
                {
                    var blockGuards = guards;
                    foreach (var s in b.Statements)
                    {
                        Visit(s, scope, types, lets, bindingInitializers, sites, analysis, blockGuards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                        if (s is IfStatement exiting)
                        {
                            var thenExits = AlwaysExits(exiting.ThenBlock);
                            var elseExits = exiting.ElseBlock is { } elseBlock && AlwaysExits(elseBlock);
                            if (thenExits && !elseExits)
                                blockGuards = Append(blockGuards, new PathGuard(exiting.Condition, Negated: true));
                            else if (elseExits && !thenExits)
                                blockGuards = Append(blockGuards, new PathGuard(exiting.Condition, Negated: false));
                        }
                    }
                    Visit(b.TrailingExpr, scope, types, lets, bindingInitializers, sites, analysis, blockGuards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                    break;
                }
                var local = new Dictionary<string, string>(scope, StringComparer.Ordinal);
                var localTypes = new Dictionary<string, TypeRef>(types, StringComparer.Ordinal);
                var localLets = CopyMap(lets);
                var localInitializers = CopyMap(bindingInitializers);
                var localInScope = new HashSet<string>(inScope, StringComparer.Ordinal);
                var blockGuardsWithLets = guards;
                var blockUnrecorded = unrecorded;
                var localSnapshot = snapshot;
                foreach (var s in b.Statements)
                {
                    if (s is LetStatement let)
                    {
                        binders?.Add(let.Name);
                        Visit(let.Value, local, localTypes, localLets, localInitializers, sites, analysis, blockGuardsWithLets, select, binders, localInScope, untypedCallbacks, blockUnrecorded, localSnapshot);
                        localInScope.Add(let.Name);
                        var inferredTypeRef = TypedLet(let, analysis, out var typedLet)
                            ? typedLet
                            : ExpressionTypes.InferLetTypeRef(let, local, localTypes, analysis);
                        var inferred = inferredTypeRef is null
                            ? null
                            : ExpressionTypes.ScopeName(inferredTypeRef, analysis);
                        if (inferred is not null)
                        {
                            local[let.Name] = inferred;
                        }
                        else
                        {
                            local.Remove(let.Name);
                        }
                        if (inferredTypeRef is not null)
                            localTypes[let.Name] = inferredTypeRef;
                        else
                            localTypes.Remove(let.Name);
                        DropLetInPlace(localLets, let.Name);
                        localInitializers.Remove(let.Name);
                        if (!FreeIdentifiers.ReferencesName(let.Value, let.Name))
                        {
                            localLets[let.Name] = let.Value;
                            localInitializers[let.Name] = CaptureInitializer(
                                let.Value, localInitializers, local, analysis);
                        }
                        localSnapshot = null;
                        var kept = DropShadowed(blockGuardsWithLets, let.Name);
                        if (kept.Count != blockGuardsWithLets.Count)
                            blockUnrecorded = true;
                        blockGuardsWithLets = kept;
                    }
                    else
                    {
                        Visit(s, local, localTypes, localLets, localInitializers, sites, analysis, blockGuardsWithLets, select, binders, localInScope, untypedCallbacks, blockUnrecorded, localSnapshot);
                        if (s is IfStatement exiting)
                        {
                            var thenExits = AlwaysExits(exiting.ThenBlock);
                            var elseExits = exiting.ElseBlock is { } elseBlock && AlwaysExits(elseBlock);
                            if (thenExits && !elseExits)
                                blockGuardsWithLets = Append(blockGuardsWithLets, new PathGuard(exiting.Condition, Negated: true));
                            else if (elseExits && !thenExits)
                                blockGuardsWithLets = Append(blockGuardsWithLets, new PathGuard(exiting.Condition, Negated: false));
                        }
                    }
                }
                Visit(b.TrailingExpr, local, localTypes, localLets, localInitializers, sites, analysis, blockGuardsWithLets, select, binders, localInScope, untypedCallbacks, blockUnrecorded, localSnapshot);
                break;
            }
            case ReturnStatement r: Visit(r.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case LetStatement let2:
                // A let reached outside a block statement list (defensive).
                binders?.Add(let2.Name);
                Visit(let2.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case ExprStatement es: Visit(es.Expression, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case RejectStatement rej: Visit(rej.Error, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case EmitStatement em: Visit(em.Event, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case IfStatement ifs:
                Visit(ifs.Condition, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(ifs.ThenBlock, scope, types, lets, bindingInitializers, sites, analysis, Append(guards, new PathGuard(ifs.Condition, false)), select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                if (ifs.ElseBlock is not null)
                    Visit(ifs.ElseBlock, scope, types, lets, bindingInitializers, sites, analysis, Append(guards, new PathGuard(ifs.Condition, true)), select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case IfExpr ife:
                Visit(ife.Condition, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(ife.ThenBranch, scope, types, lets, bindingInitializers, sites, analysis, Append(guards, new PathGuard(ife.Condition, false)), select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(ife.ElseBranch, scope, types, lets, bindingInitializers, sites, analysis, Append(guards, new PathGuard(ife.Condition, true)), select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case MatchExpr m:
            {
                Visit(m.Subject, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                var subjectVar = ExpressionTypes.PeelValueAccess(m.Subject, scope, analysis) is IdentifierExpr sid
                    ? sid.Name
                    : null;
                var subjectResolved = false;
                string? subjectOwner = null;
                BoundType? subjectUnion = null;
                TypeRef? subjectType = null;
                var prior = new List<(AstNode Pattern, AstNode? Guard)>();
                foreach (var arm in m.Arms)
                {
                    HashSet<string>? armBound = null;
                    foreach (var bound in ExpressionTypes.ArmBoundNames(m, arm))
                    {
                        armBound ??= new HashSet<string>(StringComparer.Ordinal);
                        armBound.Add(bound);
                    }
                    var armScope = scope;
                    var armTypes = types;
                    var narrowed = guards;
                    var armLets = lets;
                    var armInitializers = bindingInitializers;
                    var armInScope = inScope;
                    var armSnapshot = snapshot;
                    var subjectShadowed = false;
                    if (armBound is { Count: > 0 })
                    {
                        if (!subjectResolved)
                        {
                            subjectResolved = true;
                            subjectOwner = RejectionSites.HandlingOf(m) is null
                                ? ExpressionTypes.TypeNameOf(m.Subject, scope, analysis)
                                : null;
                            subjectUnion = RejectionSites.HandlingOf(m) is null
                                ? ExpressionTypes.SubjectUnionTheNameMisses(m.Subject, subjectOwner, scope, types, analysis, binders)
                                : null;
                            subjectType = subjectVar is not null
                                ? types.TryGetValue(subjectVar, out var declaredSubject) ? declaredSubject : null
                                : ExpressionTypes.Read(m.Subject, scope, types, null, analysis, binders)?.Type;
                        }
                        armScope = ExpressionTypes.ExtendWithArmBindings(
                            m, arm, scope, analysis, subjectOwner, subjectType, subjectUnion);
                        armTypes = ExtendTypes(
                            types, armBound,
                            ExpressionTypes.ArmBindingTypeRefs(m, arm, subjectType, subjectOwner, analysis, subjectUnion));
                        if (binders is not null)
                            foreach (var bound in armBound) binders.Add(bound);
                        foreach (var bound in armBound)
                        {
                            narrowed = DropShadowed(narrowed, bound);
                            armLets = DropLet(armLets, bound);
                            armInitializers = DropInitializer(armInitializers, bound);
                        }
                        subjectShadowed = subjectVar is not null && armBound.Contains(subjectVar);
                        armInScope = Extend(inScope, armBound);
                        armSnapshot = null;
                    }
                    var armUnrecorded = unrecorded || subjectVar is null || subjectShadowed
                        || narrowed.Count != guards.Count;
                    if (subjectVar is not null && !subjectShadowed)
                    {
                        var armGuards = new List<PathGuard>(narrowed.Count + prior.Count + 1);
                        armGuards.AddRange(narrowed);
                        foreach (var (pp, pg) in prior)
                            armGuards.Add(new PathGuard(pp, Negated: true, subjectVar, CompanionGuard: pg));
                        armGuards.Add(new PathGuard(arm.Pattern, Negated: false, subjectVar));
                        narrowed = armGuards;
                    }
                    if (arm.Guard is not null) Visit(arm.Guard, armScope, armTypes, armLets, armInitializers, sites, analysis, narrowed, select, binders, armInScope, untypedCallbacks, armUnrecorded, armSnapshot);
                    var bodyGuards = arm.Guard is not null
                        ? Append(narrowed, new PathGuard(arm.Guard, Negated: false))
                        : narrowed;
                    Visit(arm.Body, armScope, armTypes, armLets, armInitializers, sites, analysis, bodyGuards, select, binders, armInScope, untypedCallbacks, armUnrecorded, armSnapshot);
                    if (subjectVar is not null)
                        prior.Add((arm.Pattern, arm.Guard));
                }
                break;
            }
            case BinaryExpr be:
                Visit(be.Left, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(be.Right, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks,
                    unrecorded || be.Operator is "&&" or "||", snapshot);
                break;
            case UnaryExpr u: Visit(u.Operand, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case CallExpr c:
            {
                Visit(c.Target, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                for (var argumentIndex = 0; argumentIndex < c.Arguments.Count; argumentIndex++)
                {
                    var argument = c.Arguments[argumentIndex];
                    if (argument is LambdaExpr lambda)
                        VisitLambda(lambda,
                            ExpressionTypes.CollectionLambdaParameterTypes(
                                c, argumentIndex, scope, types, analysis),
                            scope, types, lets, bindingInitializers, sites, analysis,
                            guards, select, binders, inScope, untypedCallbacks, unrecorded);
                    else
                        Visit(argument, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                }
                break;
            }
            case MemberAccessExpr ma: Visit(ma.Object, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case IndexExpr ix:
                Visit(ix.Collection, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(ix.Index, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case WithExpr we:
                Visit(we.Base, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                foreach (var asn in we.Assignments) Visit(asn, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case FieldAssignment fa:
                if (fa.Key is not null) Visit(fa.Key, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(fa.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case IndexedFieldAssignment ifa:
                foreach (var seg in ifa.Segments)
                    if (seg.Index is not null) Visit(seg.Index, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(ifa.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case ConstructExpr ce:
                foreach (var asn in ce.Assignments) Visit(asn, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case BindingPattern bp:
                Visit(bp.Case, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case SomeExpr se: Visit(se.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case ListExpr le:
                foreach (var e in le.Elements) Visit(e, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case LambdaExpr la:
            {
                VisitLambda(la, Array.Empty<TypeRef?>(), scope, types, lets, bindingInitializers, sites, analysis,
                    guards, select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            }
            case RoundedExpr rounded:
                Visit(rounded.Operand, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                if (rounded.Increment is not null)
                    Visit(rounded.Increment, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
        }
    }

    internal static bool AlwaysExits(Block block)
    {
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case ReturnStatement or RejectStatement:
                    return true;
                case IfStatement { ElseBlock: { } elseBlock } nested
                    when AlwaysExits(nested.ThenBlock) && AlwaysExits(elseBlock):
                    return true;
            }
        }
        return false;
    }

    private static void VisitLambda(
        LambdaExpr lambda,
        IReadOnlyList<TypeRef?> parameterTypes,
        Dictionary<string, string> scope,
        Dictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, AstNode> lets,
        Dictionary<string, AstNode> bindingInitializers,
        List<BoundSite> sites,
        ModuleAnalysis analysis,
        IReadOnlyList<PathGuard> guards,
        Func<AstNode, bool> select,
        ISet<string>? binders,
        ISet<string> inScope,
        ISet<string> untypedCallbacks,
        bool unrecorded)
    {
        var parameterType = parameterTypes.Count > 0 ? parameterTypes[0] : null;
        var inner = new Dictionary<string, string>(scope, StringComparer.Ordinal);
        var innerTypes = new Dictionary<string, TypeRef>(types, StringComparer.Ordinal);
        binders?.Add(lambda.Parameter);
        if (parameterType is null)
        {
            inner.Remove(lambda.Parameter);
            innerTypes.Remove(lambda.Parameter);
        }
        else
        {
            inner[lambda.Parameter] = ExpressionTypes.ScopeName(parameterType, analysis);
            innerTypes[lambda.Parameter] = parameterType;
        }
        var innerLets = DropLet(lets, lambda.Parameter);
        var innerInitializers = DropInitializer(bindingInitializers, lambda.Parameter);
        var innerGuards = DropShadowed(guards, lambda.Parameter);
        var innerUnrecorded = unrecorded || innerGuards.Count != guards.Count;
        var innerScope = Extend(inScope, new[] { lambda.Parameter });
        var innerUntyped = parameterType is null
            ? Extend(untypedCallbacks, new[] { lambda.Parameter })
            : Without(untypedCallbacks, lambda.Parameter);
        if (lambda.Body is LambdaExpr nested && parameterTypes.Count > 1)
        {
            VisitLambda(nested, parameterTypes.Skip(1).ToList(), inner, innerTypes,
                innerLets, innerInitializers, sites, analysis, innerGuards, select, binders, innerScope, innerUntyped, innerUnrecorded);
        }
        else
        {
            Visit(lambda.Body, inner, innerTypes, innerLets, innerInitializers, sites, analysis,
                innerGuards, select, binders, innerScope, innerUntyped, innerUnrecorded, null);
        }
    }

    private static Dictionary<string, TypeRef> ExtendTypes(
        Dictionary<string, TypeRef> types, AstNode pattern, TypeRef? subjectType,
        string? subjectOwner, ModuleAnalysis analysis, BoundType? subjectUnion = null) =>
        ExtendTypes(
            types, ExpressionTypes.ArmBoundNames(pattern),
            ExpressionTypes.ArmBindingTypeRefs(pattern, subjectType, subjectOwner, analysis, subjectUnion));

    private static Dictionary<string, TypeRef> ExtendTypes(
        Dictionary<string, TypeRef> types, IEnumerable<string> boundNames,
        IEnumerable<(string Name, TypeRef Type)> boundTypes)
    {
        Dictionary<string, TypeRef>? extended = null;
        foreach (var bound in boundNames)
        {
            extended ??= new Dictionary<string, TypeRef>(types, StringComparer.Ordinal);
            extended.Remove(bound);
        }
        foreach (var (name, type) in boundTypes)
        {
            extended ??= new Dictionary<string, TypeRef>(types, StringComparer.Ordinal);
            extended[name] = type;
        }
        return extended ?? types;
    }

    private static ISet<string> Extend(ISet<string> inScope, IReadOnlyCollection<string> added)
    {
        if (added.Count == 0) return inScope;
        var next = new HashSet<string>(inScope, StringComparer.Ordinal);
        foreach (var name in added) next.Add(name);
        return next;
    }

    private static ISet<string> Without(ISet<string> names, string removed)
    {
        if (!names.Contains(removed)) return names;
        var next = new HashSet<string>(names, StringComparer.Ordinal);
        next.Remove(removed);
        return next;
    }

    private static List<string> RowBoundNames(TableRow row)
    {
        var names = new List<string>();
        foreach (var pattern in row.Patterns)
            foreach (var bound in ExpressionTypes.ArmBoundNames(pattern))
                names.Add(bound);
        return names;
    }

    private static List<PathGuard> Append(IReadOnlyList<PathGuard> guards, PathGuard g)
    {
        var next = new List<PathGuard>(guards.Count + 1);
        next.AddRange(guards);
        next.Add(g);
        return next;
    }

    private static IReadOnlyDictionary<string, AstNode> DropLet(
        IReadOnlyDictionary<string, AstNode> lets, string name)
    {
        if (lets.Count == 0) return lets;
        foreach (var kv in lets)
        {
            if (kv.Key == name || FreeIdentifiers.ReferencesName(kv.Value, name))
                return NewLetMapExcluding(lets, name);
        }
        return lets;
    }

    private static Dictionary<string, AstNode> DropInitializer(
        Dictionary<string, AstNode> initializers, string name)
    {
        if (!initializers.ContainsKey(name)) return initializers;
        var next = CopyMap(initializers);
        next.Remove(name);
        return next;
    }

    private static AstNode CaptureInitializer(
        AstNode initializer,
        Dictionary<string, AstNode> initializers,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        var current = ExpressionTypes.PeelValueAccess(initializer, scope, analysis);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (current is IdentifierExpr id
               && seen.Add(id.Name)
               && initializers.TryGetValue(id.Name, out var captured))
        {
            current = captured;
        }
        return current;
    }

    private static Dictionary<string, AstNode> NewLetMapExcluding(
        IReadOnlyDictionary<string, AstNode> lets, string name)
    {
        var next = new Dictionary<string, AstNode>(StringComparer.Ordinal);
        foreach (var kv in lets)
            if (kv.Key != name && !FreeIdentifiers.ReferencesName(kv.Value, name))
                next[kv.Key] = kv.Value;
        return next;
    }

    // In-place variant for the block loop's own mutable let map.
    private static void DropLetInPlace(Dictionary<string, AstNode> lets, string name)
    {
        if (lets.Count == 0) return;
        List<string>? toRemove = null;
        foreach (var kv in lets)
            if (kv.Key == name || FreeIdentifiers.ReferencesName(kv.Value, name))
                (toRemove ??= new List<string>()).Add(kv.Key);
        if (toRemove is null) return;
        foreach (var k in toRemove) lets.Remove(k);
    }

    private static IReadOnlyList<PathGuard> DropShadowed(IReadOnlyList<PathGuard> guards, string boundName)
    {
        if (guards.Count == 0) return guards;
        List<PathGuard>? kept = null;
        for (var i = 0; i < guards.Count; i++)
        {
            var refs = guards[i].RowPatterns is { } rp
                ? RowPatternsReferenceName(rp, boundName)
                : guards[i].SubjectVar is { } v
                    ? v == boundName
                      || (guards[i].CompanionGuard is { } cg && FreeIdentifiers.ReferencesName(cg, boundName))
                    : FreeIdentifiers.ReferencesName(guards[i].Node, boundName);
            if (refs)
            {
                kept ??= Prefix(guards, i);
            }
            else
            {
                kept?.Add(guards[i]);
            }
        }
        return kept ?? guards;
    }

    private static List<PathGuard> Prefix(IReadOnlyList<PathGuard> guards, int count)
    {
        var list = new List<PathGuard>(guards.Count);
        for (var i = 0; i < count; i++) list.Add(guards[i]);
        return list;
    }

    private static bool RowPatternsReferenceName(
        IReadOnlyList<(string Var, AstNode Pattern)> rowPairs, string name)
    {
        foreach (var (var, _) in rowPairs)
            if (var == name) return true;
        return false;
    }
}
