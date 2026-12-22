using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

internal sealed partial class HirReader
{
    private static readonly IReadOnlyDictionary<string, SyntaxView> EmptyLets =
        ImmutableDictionary<string, SyntaxView>.Empty.WithComparers(StringComparer.Ordinal);
    private static readonly IReadOnlyDictionary<string, SyntaxView> EmptyBindingInitializers = EmptyLets;
    private static readonly ISet<string> EmptyUntypedCallbacks =
        ImmutableHashSet<string>.Empty.WithComparer(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<SyntaxNode, HashSet<SyntaxView>> EvaluatedCache = new();

    public IReadOnlyList<BoundSite> BranchResults(
        SyntaxView expression,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var results = expression switch
        {
            TernaryExpressionSyntax conditional =>
                new[] { conditional.ThenBranch, conditional.ElseBranch }.OfType<SyntaxView>().ToList(),
            MatchExpressionSyntax match =>
                match.Arms.Select(arm => arm.Body).OfType<SyntaxView>().ToList(),
            TableExpressionSyntax table =>
                table.Rows.Select(row => row.Result).OfType<SyntaxView>().ToList(),
            BlockSyntax block =>
                SyntaxBlockReturn.ReturnedExpressions(block).Select(returned => returned.Expr).ToList(),
            _ => [],
        };
        if (results.Count == 0) return [];
        return Collect(
            expression,
            scope,
            analysis,
            Array.Empty<PathGuard>(),
            node => results.Any(result =>
                result.Equals(node)
                || (result.Kind == node.Kind
                    && result.Location == node.Location
                    && result.End == node.End)),
            new ScopeTypes(types, boundTypes));
    }

    private bool TypedLet(LetStatementSyntax let, ModuleAnalysis analysis, out ScopeType? type)
    {
        type = null;
        if (let.Name is not { } name) return false;
        if (LetsTo(analysis) is { } typing)
            return typing.TryGetValue((let.Location, name), out type);
        return !TypingOf(analysis) && analysis.Facts.TryGetLetScope(let.Location, name, out type);
    }

    internal IReadOnlyList<BoundSite> CollectFrom(
        BoundSite seed, SyntaxView node, Dictionary<string, string> scope, ScopeTypes types,
        ModuleAnalysis analysis, Func<SyntaxView, bool> select)
    {
        var sites = new List<BoundSite>();
        Visit(node, scope, types, seed.Lets, CopyMap(seed.BindingInitializers), sites, analysis, seed.Guards, select, null,
            new HashSet<string>(seed.Binders, StringComparer.Ordinal),
            new HashSet<string>(seed.UntypedCallbacks, StringComparer.Ordinal), seed.UnrecordedCondition, null);
        for (var i = 0; i < sites.Count; i++)
            sites[i] = sites[i] with { Root = seed.Root };
        return sites;
    }

    private bool CanCache(ModuleAnalysis analysis) =>
        LetsTo(analysis) is null && !TypingOf(analysis) && KnownTo(analysis) is null;

    private static IReadOnlyList<BoundSite> FilterSites(BoundSite[] all, Func<SyntaxView, bool> select)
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

    public IReadOnlyList<BoundSite> Collect(
        CodeRoot root, ModuleAnalysis analysis, Func<SyntaxView, bool> select)
    {
        if (CanCache(analysis))
        {
            if (analysis.TryGetCachedSites(root, out var cached))
                return FilterSites(cached, select);
            if (!ContainsSelectedNode(root.Node, select))
                return Array.Empty<BoundSite>();
            var all = CollectAllArray(root.Node, root.Scope, analysis, root.InitialGuards, new ScopeTypes(root.Types));
            var stored = analysis.CacheSites(root, all);
            return FilterSites(stored, select);
        }
        return Collect(root.Node, root.Scope, analysis, root.InitialGuards, select, new ScopeTypes(root.Types));
    }

    public IReadOnlyList<BoundSite> Collect(
        ExpressionRoot root, ModuleAnalysis analysis, Func<SyntaxView, bool> select)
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
        var (scope, types) = WithSubjectMembers(root, analysis);
        return Collect(root.Node, scope, analysis, Array.Empty<PathGuard>(), select, types);
    }

    private BoundSite[] CollectExpressionRootAll(ExpressionRoot root, ModuleAnalysis analysis)
    {
        var (scope, types) = WithSubjectMembers(root, analysis);
        return CollectAllArray(root.Node, scope, analysis, Array.Empty<PathGuard>(), types);
    }

    /// <summary>The scope of <paramref name="root"/>, with each member of its predicate subject in it.</summary>
    private static (IReadOnlyDictionary<string, string> Scope, ScopeTypes Types) WithSubjectMembers(
        ExpressionRoot root, ModuleAnalysis analysis)
    {
        var types = new ScopeTypes(root.Types);
        var fields = SubjectMemberBindings.FieldTypes(root.PredicateSubject, analysis);
        if (fields.Count == 0) return (root.Scope, types);
        var scope = CopyMap(root.Scope);
        foreach (var field in fields)
        {
            scope[field.Key] = ScopeName(field.Value, analysis);
            types.Set(field.Key, field.Value);
        }
        return (scope, types);
    }

    private BoundSite[] CollectAllArray(
        SyntaxView root, IReadOnlyDictionary<string, string> baseScope, ModuleAnalysis analysis,
        IReadOnlyList<PathGuard> initialGuards, ScopeTypes baseTypes)
    {
        var list = Collect(root, baseScope, analysis, initialGuards, static _ => true, baseTypes);
        if (list.Count == 0) return Array.Empty<BoundSite>();
        if (list is BoundSite[] array) return array;
        var result = new BoundSite[list.Count];
        for (var i = 0; i < list.Count; i++) result[i] = list[i];
        return result;
    }

    public IReadOnlyList<BoundSite> CollectEvaluated(
        ExpressionRoot root, ModuleAnalysis analysis, Func<SyntaxView, bool> select)
    {
        var sites = Collect(root, analysis, select);
        if (sites.Count == 0) return sites;

        var evaluated = EvaluatedCache.GetValue(sites[0].Root.Node, static rootNode =>
        {
            var set = new HashSet<SyntaxView>(ByViewReference.Instance);
            if (SyntaxView.Of(rootNode) is { } rootView)
                CollectEvaluatedNodes(rootView, set);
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

    private static void CollectEvaluatedNodes(SyntaxView node, ISet<SyntaxView> into)
    {
        into.Add(node);
        foreach (var child in SyntaxWalk.EvaluatedChildren(node))
            CollectEvaluatedNodes(child, into);
    }

    private sealed class ByViewReference : IEqualityComparer<SyntaxView>
    {
        public static readonly ByViewReference Instance = new();

        public bool Equals(SyntaxView? x, SyntaxView? y) => ReferenceEquals(x?.Node, y?.Node);

        public int GetHashCode(SyntaxView obj) => RuntimeHelpers.GetHashCode(obj.Node);
    }

    public IReadOnlyList<BoundSite> CollectMemberOperations(
        CodeRoot root, ModuleAnalysis analysis, Func<SyntaxView, bool> select) =>
        WithoutCallTargets(Collect(root, analysis, select));

    public IReadOnlyList<BoundSite> CollectMemberOperations(
        ExpressionRoot root, ModuleAnalysis analysis, Func<SyntaxView, bool> select) =>
        WithoutCallTargets(Collect(root, analysis, select));

    /// <summary>Whether the site reads a field of the host whole through <c>self</c>, or calls a function by a name
    /// written after <c>self</c>, where no <c>self</c> is in scope: a read of a field by its name, not an operation on
    /// a member.</summary>
    private static bool ReadsASelfFieldByName(BoundSite site) =>
        (site.Node is CallExpressionSyntax { Target: { } target } ? target : site.Node) is var read
        && SelfFieldPath(read, site.Scope) is [_];

    private static List<BoundSite> WithoutCallTargets(IReadOnlyList<BoundSite> sites)
    {
        if (sites.Any(ReadsASelfFieldByName)) sites = sites.Where(site => !ReadsASelfFieldByName(site)).ToList();
        var targets = new HashSet<(SourceLocation, SourceLocation?)>(sites
            .Where(site => site.Node is CallExpressionSyntax { Target: MemberAccessExpressionSyntax or QualifiedNameExpressionSyntax })
            .Select(site => (((CallExpressionSyntax)site.Node).Target!.Location, (SourceLocation?)((CallExpressionSyntax)site.Node).Target!.End)));
        return sites
            .Where(site => site.Node is not MemberAccessExpressionSyntax and not QualifiedNameExpressionSyntax
                || !targets.Contains((site.Node.Location, site.Node.End)))
            .ToList();
    }

    /// <summary>The names that a <c>let</c>, a lambda, a match arm, or a table row binds under <paramref name="root"/>.</summary>
    public static HashSet<string> BindersUnder(SyntaxView root)
    {
        var binders = new HashSet<string>(StringComparer.Ordinal);
        AddBinders(root, binders);
        return binders;
    }

    public static HashSet<string> BindersUnder(SyntaxNode root) =>
        SyntaxView.Of(root) is { } view
            ? BindersUnder(view)
            : new HashSet<string>(StringComparer.Ordinal);

    private static void AddBinders(SyntaxView node, HashSet<string> binders)
    {
        switch (node)
        {
            case LetStatementSyntax { Name: { } name }:
                binders.Add(name);
                break;
            case LambdaExpressionSyntax lambda:
                binders.UnionWith(lambda.Parameters);
                break;
            case MatchExpressionSyntax match:
                foreach (var arm in match.Arms)
                    binders.UnionWith(ArmBoundNames(match, arm));
                break;
            case TableExpressionSyntax table:
                foreach (var row in table.Rows)
                    binders.UnionWith(RowBoundNames(row));
                break;
        }
        foreach (var child in SyntaxWalk.Children(node))
            AddBinders(child, binders);
    }

    public IReadOnlyList<BoundSite> CollectUnder(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        Func<SyntaxView, bool> select) =>
        Collect(node, scope, analysis, Array.Empty<PathGuard>(), select, new ScopeTypes(types, boundTypes));

    public IReadOnlyList<BoundSite> CollectUnder(
        SyntaxNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        Func<SyntaxView, bool> select) =>
        SyntaxView.Of(node) is { } view
            ? CollectUnder(view, scope, types, boundTypes, analysis, select)
            : Array.Empty<BoundSite>();

    public IReadOnlyDictionary<SyntaxView, BoundSite> SitesUnder(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var sites = new Dictionary<SyntaxView, BoundSite>(ByViewReference.Instance);
        foreach (var site in CollectUnder(node, scope, types, boundTypes, analysis, static _ => true))
        {
            if (!sites.ContainsKey(site.Node))
                sites[site.Node] = site;
        }
        return sites;
    }

    public IReadOnlyList<BoundSite> Collect(
        SyntaxView root, IReadOnlyDictionary<string, string> baseScope, ModuleAnalysis analysis,
        IReadOnlyList<PathGuard> initialGuards, Func<SyntaxView, bool> select,
        ISet<string>? binders = null, IReadOnlyDictionary<string, WrittenType>? baseTypes = null) =>
        Collect(root, baseScope, analysis, initialGuards, select, new ScopeTypes(baseTypes), binders);

    private IReadOnlyList<BoundSite> Collect(
        SyntaxView root, IReadOnlyDictionary<string, string> baseScope, ModuleAnalysis analysis,
        IReadOnlyList<PathGuard> initialGuards, Func<SyntaxView, bool> select, ScopeTypes baseTypes,
        ISet<string>? binders = null)
    {
        if (binders is null && !ContainsSelectedNode(root, select))
            return Array.Empty<BoundSite>();

        var sites = new List<BoundSite>();
        var scope = CopyMap(baseScope);
        var types = new ScopeTypes(baseTypes);
        var lets = new Dictionary<string, SyntaxView>(StringComparer.Ordinal);
        var bindingInitializers = new Dictionary<string, SyntaxView>(StringComparer.Ordinal);
        var inScope = new HashSet<string>(baseScope.Keys, StringComparer.Ordinal);
        // Empty at the root: nothing outside a lambda is a callback parameter.
        var untypedCallbacks = new HashSet<string>(StringComparer.Ordinal);
        Visit(root, scope, types, lets, bindingInitializers, sites,
            analysis, initialGuards, select, binders, inScope, untypedCallbacks, unrecorded: false, snapshot: null);
        for (var i = 0; i < sites.Count; i++)
            sites[i] = sites[i] with { Root = root };
        return sites;
    }

    private static bool ContainsSelectedNode(SyntaxView node, Func<SyntaxView, bool> select)
    {
        if (select(node)) return true;
        foreach (var child in SyntaxWalk.Children(node))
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
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType> boundTypes,
        IReadOnlyDictionary<string, SyntaxView> lets,
        IReadOnlyDictionary<string, SyntaxView> bindingInitializers,
        ISet<string> binders,
        ISet<string> untypedCallbacks)
    {
        public TypedScope Scope { get; } = scope;
        public IReadOnlyDictionary<string, WrittenType> Types { get; } = types;
        public IReadOnlyDictionary<string, BoundType> BoundTypes { get; } = boundTypes;
        public IReadOnlyDictionary<string, SyntaxView> Lets { get; } = lets;
        public IReadOnlyDictionary<string, SyntaxView> BindingInitializers { get; } = bindingInitializers;
        public ISet<string> Binders { get; } = binders;
        public ISet<string> UntypedCallbacks { get; } = untypedCallbacks;
    }

    private static ScopeSnapshot BuildSnapshot(
        Dictionary<string, string> scope,
        ScopeTypes types,
        IReadOnlyDictionary<string, SyntaxView> lets,
        Dictionary<string, SyntaxView> bindingInitializers,
        ISet<string> inScope,
        ISet<string> untypedCallbacks,
        ModuleAnalysis analysis)
    {
        var boundTypes = types.BindAll(analysis);
        var siteTypes = new Dictionary<string, WrittenType>(types.Written, StringComparer.Ordinal);
        var siteBinders = new HashSet<string>(inScope, StringComparer.Ordinal);
        IReadOnlyDictionary<string, SyntaxView> siteLets = EmptyLets;
        if (lets.Count != 0)
        {
            var letCopy = new Dictionary<string, SyntaxView>(lets.Count, StringComparer.Ordinal);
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

    private void Visit(
        SyntaxView? node, Dictionary<string, string> scope, ScopeTypes types,
        IReadOnlyDictionary<string, SyntaxView> lets,
        Dictionary<string, SyntaxView> bindingInitializers,
        List<BoundSite> sites,
        ModuleAnalysis analysis, IReadOnlyList<PathGuard> guards, Func<SyntaxView, bool> select,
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
            case ParenthesizedExpressionSyntax paren:
                Visit(paren.Expression, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case ParenthesizedPatternSyntax parenPat:
                Visit(parenPat.Pattern, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case TableExpressionSyntax t:
            {
                foreach (var iv in t.InputVars) Visit(iv, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                var colVars = new string?[t.InputVars.Count];
                for (var j = 0; j < t.InputVars.Count; j++)
                    colVars[j] = PeelValueAccess(t.InputVars[j], scope, analysis) is NameExpressionSyntax { Name: { } cname }
                        ? cname
                        : null;
                var priorRows = new List<(List<(string Var, SyntaxView Pattern)> Pairs, bool Complete)>();
                foreach (var row in t.Rows)
                {
                    if (binders is not null)
                        foreach (var p in row.Patterns)
                            foreach (var bound in ArmBoundNames(p))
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
                    var mine = new List<(string Var, SyntaxView Pattern)>();
                    var mineComplete = row.Patterns.Count == colVars.Length;
                    var walk = Math.Min(row.Patterns.Count, colVars.Length);
                    for (var j = 0; j < walk; j++)
                    {
                        if (IsWildcard(row.Patterns[j])) continue; // matches all — no constraint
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
                            var columnOwner = TypeNameOf(
                                t.InputVars[j], scope, analysis);
                            var columnUnion = SubjectUnionTheNameMisses(
                                t.InputVars[j], columnOwner, scope, types.Written, types.Bound, analysis, binders);
                            var columnType = colVars[j] is { } columnVar ? types[columnVar] : null;
                            typed = ExtendWithArmBindings(
                                row.Patterns[j], typed, analysis, columnOwner, columnType, columnUnion);
                            typedRefs = ExtendTypes(
                                typedRefs, row.Patterns[j], columnType, columnOwner, analysis, columnUnion);
                        }
                        for (var j = columns; j < row.Patterns.Count; j++)
                        {
                            typedRefs = ExtendTypes(typedRefs, row.Patterns[j], null, null, analysis);
                            foreach (var bound in ArmBoundNames(row.Patterns[j]))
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
            case BlockSyntax b:
            {
                var hasLets = false;
                for (var i = 0; i < b.Statements.Count; i++)
                {
                    if (b.Statements[i] is LetStatementSyntax)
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
                        if (s is IfStatementSyntax exiting && exiting.Condition is { } exitingCond)
                        {
                            var thenExits = exiting.ThenBlock is { } tb && AlwaysExits(tb);
                            var elseExits = (exiting.ElseBlock is { } eb && AlwaysExits(eb))
                                || (exiting.ElseIf is { } eif && AlwaysExits(eif));
                            if (thenExits && !elseExits)
                                blockGuards = Append(blockGuards, new PathGuard(exitingCond, Negated: true));
                            else if (elseExits && !thenExits)
                                blockGuards = Append(blockGuards, new PathGuard(exitingCond, Negated: false));
                        }
                    }
                    break;
                }
                var local = new Dictionary<string, string>(scope, StringComparer.Ordinal);
                var localTypes = new ScopeTypes(types);
                var localLets = CopyMap(lets);
                var localInitializers = CopyMap(bindingInitializers);
                var localInScope = new HashSet<string>(inScope, StringComparer.Ordinal);
                var blockGuardsWithLets = guards;
                var blockUnrecorded = unrecorded;
                var localSnapshot = snapshot;
                foreach (var s in b.Statements)
                {
                    if (s is LetStatementSyntax let)
                    {
                        if (let.Name is { } letName)
                            binders?.Add(letName);
                        Visit(let.Value, local, localTypes, localLets, localInitializers, sites, analysis, blockGuardsWithLets, select, binders, localInScope, untypedCallbacks, blockUnrecorded, localSnapshot);
                        if (let.Name is { } name)
                        {
                            localInScope.Add(name);
                            var inferredType = TypedLet(let, analysis, out var typedLet)
                                ? typedLet
                                : InferLetScopeType(let, local, localTypes.Written, localTypes.Bound, analysis);
                            var inferred = inferredType is null
                                ? null
                                : ScopeName(inferredType, analysis);
                            if (inferred is not null)
                            {
                                local[name] = inferred;
                            }
                            else
                            {
                                local.Remove(name);
                            }
                            localTypes.Set(name, inferredType);
                            DropLetInPlace(localLets, name);
                            localInitializers.Remove(name);
                            if (let.Value is { } letValue && !FreeIdentifiers.ReferencesName(letValue, name))
                            {
                                localLets[name] = letValue;
                                localInitializers[name] = CaptureInitializer(
                                    letValue, localInitializers, local, analysis);
                            }
                            localSnapshot = null;
                            var kept = DropShadowed(blockGuardsWithLets, name);
                            if (kept.Count != blockGuardsWithLets.Count)
                                blockUnrecorded = true;
                            blockGuardsWithLets = kept;
                        }
                    }
                    else
                    {
                        Visit(s, local, localTypes, localLets, localInitializers, sites, analysis, blockGuardsWithLets, select, binders, localInScope, untypedCallbacks, blockUnrecorded, localSnapshot);
                        if (s is IfStatementSyntax exiting && exiting.Condition is { } exitingCond)
                        {
                            var thenExits = exiting.ThenBlock is { } tb && AlwaysExits(tb);
                            var elseExits = (exiting.ElseBlock is { } eb && AlwaysExits(eb))
                                || (exiting.ElseIf is { } eif && AlwaysExits(eif));
                            if (thenExits && !elseExits)
                                blockGuardsWithLets = Append(blockGuardsWithLets, new PathGuard(exitingCond, Negated: true));
                            else if (elseExits && !thenExits)
                                blockGuardsWithLets = Append(blockGuardsWithLets, new PathGuard(exitingCond, Negated: false));
                        }
                    }
                }
                break;
            }
            case ReturnStatementSyntax r: Visit(r.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case LetStatementSyntax let2:
                // A let reached outside a block statement list (defensive).
                if (let2.Name is { } let2Name)
                    binders?.Add(let2Name);
                Visit(let2.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case ExpressionStatementSyntax es: Visit(es.Expression, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case RejectStatementSyntax rej: Visit(rej.Error, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case EmitStatementSyntax em: Visit(em.Event, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case IfStatementSyntax ifs:
                Visit(ifs.Condition, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(ifs.ThenBlock, scope, types, lets, bindingInitializers, sites, analysis,
                    ifs.Condition is { } ifCond ? Append(guards, new PathGuard(ifCond, false)) : guards,
                    select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                if (((SyntaxView?)ifs.ElseBlock ?? ifs.ElseIf) is { } elseTarget)
                    Visit(elseTarget, scope, types, lets, bindingInitializers, sites, analysis,
                        ifs.Condition is { } elseCond ? Append(guards, new PathGuard(elseCond, true)) : guards,
                        select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case TernaryExpressionSyntax ife:
                Visit(ife.Condition, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(ife.ThenBranch, scope, types, lets, bindingInitializers, sites, analysis,
                    ife.Condition is { } thenCond ? Append(guards, new PathGuard(thenCond, false)) : guards,
                    select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(ife.ElseBranch, scope, types, lets, bindingInitializers, sites, analysis,
                    ife.Condition is { } ifeElseCond ? Append(guards, new PathGuard(ifeElseCond, true)) : guards,
                    select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case MatchExpressionSyntax m:
            {
                Visit(m.Subject, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                var subjectVar = m.Subject is not null && PeelValueAccess(m.Subject, scope, analysis) is NameExpressionSyntax { Name: { } sname }
                    ? sname
                    : null;
                var subjectResolved = false;
                string? subjectOwner = null;
                BoundType? subjectUnion = null;
                ScopeType? subjectType = null;
                RejectionHandling? handling = null;
                var prior = new List<(SyntaxView Pattern, SyntaxView? Guard)>();
                foreach (var arm in m.Arms)
                {
                    HashSet<string>? armBound = null;
                    foreach (var bound in ArmBoundNames(m, arm))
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
                            handling = HandlingOf(m, analysis);
                            subjectOwner = handling is null && m.Subject is not null
                                ? TypeNameOf(m.Subject, scope, analysis)
                                : null;
                            subjectUnion = handling is null && m.Subject is not null
                                ? SubjectUnionTheNameMisses(m.Subject, subjectOwner, scope, types.Written, types.Bound, analysis, binders)
                                : null;
                            subjectType = subjectVar is not null
                                ? types[subjectVar]
                                : m.Subject is not null && Read(m.Subject, scope, types.Written, types.Bound, analysis, binders) is { } read
                                    ? ScopeType.Of(read)
                                    : null;
                        }
                        armScope = ExtendWithArmBindings(
                            handling, arm, scope, analysis, subjectOwner, subjectType, subjectUnion);
                        armTypes = ExtendTypes(
                            types, armBound,
                            ArmBindingTypes(handling, arm, subjectType, subjectOwner, analysis, subjectUnion));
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
                    if (subjectVar is not null && !subjectShadowed && arm.Pattern is not null)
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
                    if (subjectVar is not null && arm.Pattern is not null)
                        prior.Add((arm.Pattern, arm.Guard));
                }
                break;
            }
            case BinaryExpressionSyntax be:
                Visit(be.Left, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                var rightGuards = be.Operator is "&&" or "||" && be.Left is { } left
                    ? Append(guards, new PathGuard(left, Negated: be.Operator == "||"))
                    : guards;
                Visit(be.Right, scope, types, lets, bindingInitializers, sites, analysis, rightGuards,
                    select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case BinaryPatternSyntax bp:
                Visit(bp.Left, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(bp.Right, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks,
                    unrecorded || bp.Operator is "&&" or "||", snapshot);
                break;
            case UnaryExpressionSyntax u: Visit(u.Operand, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case UnaryPatternSyntax up: Visit(up.Operand, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case CallExpressionSyntax c:
            {
                Visit(c.Target, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                for (var argumentIndex = 0; argumentIndex < c.Arguments.Count; argumentIndex++)
                {
                    var argument = c.Arguments[argumentIndex];
                    if (argument is LambdaExpressionSyntax lambda)
                        VisitLambda(lambda,
                            CollectionLambdaParameterBoundTypes(
                                c, argumentIndex, scope, types.Written, types.Bound, analysis),
                            scope, types, lets, bindingInitializers, sites, analysis,
                            guards, select, binders, inScope, untypedCallbacks, unrecorded);
                    else
                        Visit(argument, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                }
                break;
            }
            case CasePayloadPatternSyntax cp:
                Visit(cp.Target, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                foreach (var arg in cp.Arguments) Visit(arg, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case MemberAccessExpressionSyntax ma: Visit(ma.Object, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case MemberAccessPatternSyntax mp: Visit(mp.Object, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case IndexExpressionSyntax ix:
                Visit(ix.Collection, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(ix.Index, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case WithExpressionSyntax we:
                Visit(we.Base, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                foreach (var asn in we.Assignments) Visit(asn, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case FieldAssignmentSyntax fa:
                if (fa.Key is not null) Visit(fa.Key, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(fa.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case IndexedFieldAssignmentSyntax ifa:
                foreach (var seg in ifa.Segments)
                    if (seg.Index is not null) Visit(seg.Index, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                Visit(ifa.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case ConstructExpressionSyntax ce:
                foreach (var asn in ce.Assignments) Visit(asn, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case RecordPatternSyntax rp:
                foreach (var field in rp.Fields) Visit(field, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case BoundCasePatternSyntax bcp:
                Visit(bcp.Case, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                if (bcp.Arguments is { } bArgs)
                    foreach (var arg in bArgs) Visit(arg, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                if (bcp.Fields is { } bFields)
                    foreach (var field in bFields) Visit(field, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case SomeExpressionSyntax se: Visit(se.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case SomePatternSyntax sp: Visit(sp.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case ComparisonPatternSyntax cmp: Visit(cmp.Right, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot); break;
            case ListExpressionSyntax le:
                foreach (var e in le.Elements) Visit(e, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case ListPatternSyntax lp:
                foreach (var e in lp.Elements) Visit(e, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case VerifyFactSequenceSyntax seq:
                foreach (var e in seq.Elements) Visit(e, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case LambdaExpressionSyntax la:
                VisitLambda(la, Array.Empty<BoundType?>(), scope, types, lets, bindingInitializers, sites, analysis,
                    guards, select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            case RoundedExpressionSyntax rounded:
                Visit(rounded.Operand, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                if (rounded.Increment is not null)
                    Visit(rounded.Increment, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case FieldExpectationSyntax fe:
                if (fe.Value is not null) Visit(fe.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                if (fe.Predicate is not null) Visit(fe.Predicate, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case FieldComparisonExpectationSyntax fce:
                Visit(fce.Right, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
            case NestedFieldExpectationSyntax nfe:
                foreach (var item in nfe.Items) Visit(item, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded, snapshot);
                break;
        }
    }

    internal static bool AlwaysExits(BlockSyntax block) => block.Statements.Any(AlwaysExits);

    /// <summary>Whether <paramref name="statement"/>, a statement or a block, leaves the function on every path. A
    /// statement <c>match</c> is exhaustive, so it leaves when each of its arms leaves.</summary>
    private static bool AlwaysExits(SyntaxView statement) => statement switch
    {
        ReturnStatementSyntax or RejectStatementSyntax => true,
        BlockSyntax block => AlwaysExits(block),
        IfStatementSyntax nested => AlwaysExits(nested),
        ExpressionStatementSyntax { Expression: MatchExpressionSyntax match } =>
            match.Arms.Count > 0 && match.Arms.All(arm => arm.Body is { } body && AlwaysExits(body)),
        _ => false,
    };

    internal static bool AlwaysExits(IfStatementSyntax statement) =>
        statement.ThenBlock is { } thenBlock && AlwaysExits(thenBlock)
        && ((statement.ElseBlock is { } elseBlock && AlwaysExits(elseBlock))
            || (statement.ElseIf is { } elseIf && AlwaysExits(elseIf)));

    private void VisitLambda(
        LambdaExpressionSyntax lambda,
        IReadOnlyList<BoundType?> parameterTypes,
        Dictionary<string, string> scope,
        ScopeTypes types,
        IReadOnlyDictionary<string, SyntaxView> lets,
        Dictionary<string, SyntaxView> bindingInitializers,
        List<BoundSite> sites,
        ModuleAnalysis analysis,
        IReadOnlyList<PathGuard> guards,
        Func<SyntaxView, bool> select,
        ISet<string>? binders,
        ISet<string> inScope,
        ISet<string> untypedCallbacks,
        bool unrecorded)
    {
        var parameters = lambda.Parameters;
        if (parameters.Count == 0)
        {
            Visit(lambda.Body, scope, types, lets, bindingInitializers, sites, analysis,
                guards, select, binders, inScope, untypedCallbacks, unrecorded, null);
            return;
        }
        var inner = new Dictionary<string, string>(scope, StringComparer.Ordinal);
        var innerTypes = new ScopeTypes(types);
        var innerLets = lets;
        var innerInitializers = bindingInitializers;
        var innerGuards = guards;
        var innerUntyped = untypedCallbacks;
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            // A callback with a wrong parameter count leaves the extra parameters untyped.
            var parameterType = parameterTypes.Count == parameters.Count ? parameterTypes[i] : null;
            binders?.Add(parameter);
            if (parameterType is null)
            {
                inner.Remove(parameter);
                innerTypes.Remove(parameter);
            }
            else
            {
                inner[parameter] = ScopeName(parameterType);
                innerTypes.Set(parameter, ScopeType.Of(parameterType));
            }
            innerLets = DropLet(innerLets, parameter);
            innerInitializers = DropInitializer(innerInitializers, parameter);
            innerGuards = DropShadowed(innerGuards, parameter);
            innerUntyped = parameterType is null
                ? Extend(innerUntyped, new[] { parameter })
                : Without(innerUntyped, parameter);
        }
        var innerUnrecorded = unrecorded || innerGuards.Count != guards.Count;
        var innerScope = Extend(inScope, parameters);
        Visit(lambda.Body, inner, innerTypes, innerLets, innerInitializers, sites, analysis,
            innerGuards, select, binders, innerScope, innerUntyped, innerUnrecorded, null);
    }

    private static ScopeTypes ExtendTypes(
        ScopeTypes types, SyntaxView pattern, ScopeType? subjectType,
        string? subjectOwner, ModuleAnalysis analysis, BoundType? subjectUnion = null) =>
        ExtendTypes(
            types, ArmBoundNames(pattern),
            ArmBindingTypes(pattern, subjectType, subjectOwner, analysis, subjectUnion));

    private static ScopeTypes ExtendTypes(
        ScopeTypes types, IEnumerable<string> boundNames,
        IEnumerable<(string Name, ScopeType Type)> boundTypes)
    {
        ScopeTypes? extended = null;
        foreach (var bound in boundNames)
        {
            extended ??= new ScopeTypes(types);
            extended.Remove(bound);
        }
        foreach (var (name, type) in boundTypes)
        {
            extended ??= new ScopeTypes(types);
            extended.Set(name, type);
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

    private static List<string> RowBoundNames(TableRowSyntax row)
    {
        var names = new List<string>();
        foreach (var pattern in row.Patterns)
            foreach (var bound in ArmBoundNames(pattern))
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

    private static IReadOnlyDictionary<string, SyntaxView> DropLet(
        IReadOnlyDictionary<string, SyntaxView> lets, string name)
    {
        if (lets.Count == 0) return lets;
        foreach (var kv in lets)
        {
            if (kv.Key == name || FreeIdentifiers.ReferencesName(kv.Value, name))
                return NewLetMapExcluding(lets, name);
        }
        return lets;
    }

    private static Dictionary<string, SyntaxView> DropInitializer(
        Dictionary<string, SyntaxView> initializers, string name)
    {
        if (!initializers.ContainsKey(name)) return initializers;
        var next = CopyMap(initializers);
        next.Remove(name);
        return next;
    }

    private SyntaxView CaptureInitializer(
        SyntaxView initializer,
        Dictionary<string, SyntaxView> initializers,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        var current = PeelValueAccess(initializer, scope, analysis);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (current is NameExpressionSyntax { Name: { } idName }
               && seen.Add(idName)
               && initializers.TryGetValue(idName, out var captured))
        {
            current = captured;
        }
        return current;
    }

    private static Dictionary<string, SyntaxView> NewLetMapExcluding(
        IReadOnlyDictionary<string, SyntaxView> lets, string name)
    {
        var next = new Dictionary<string, SyntaxView>(StringComparer.Ordinal);
        foreach (var kv in lets)
            if (kv.Key != name && !FreeIdentifiers.ReferencesName(kv.Value, name))
                next[kv.Key] = kv.Value;
        return next;
    }

    // In-place variant for the block loop's own mutable let map.
    private static void DropLetInPlace(Dictionary<string, SyntaxView> lets, string name)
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
        IReadOnlyList<(string Var, SyntaxView Pattern)> rowPairs, string name)
    {
        foreach (var (var, _) in rowPairs)
            if (var == name) return true;
        return false;
    }
}
