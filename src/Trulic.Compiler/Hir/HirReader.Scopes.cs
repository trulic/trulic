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
            ScopeTypes.Over(types, boundTypes),
            resultsOnly: true);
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
        Visit(node, new Standing(scope, types, seed.Lets, CopyMap(seed.BindingInitializers), sites, analysis, seed.Guards, select,
            Binders: null,
            new HashSet<string>(seed.Binders, StringComparer.Ordinal),
            new HashSet<string>(seed.UntypedCallbacks, StringComparer.Ordinal), seed.UnrecordedCondition));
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
        ISet<string>? binders = null, bool resultsOnly = false)
    {
        if (binders is null && !resultsOnly && !ContainsSelectedNode(root, select))
            return Array.Empty<BoundSite>();

        // The typing pass is a deep walk of its own, so it runs before this one and not at the bottom of it.
        if (!TypingOf(analysis)) _ = analysis.Facts;

        var sites = new List<BoundSite>();
        // A walk of results keeps the caller's scope, which a block copies before it adds to it: what the caller has
        // found in that scope then holds here too.
        var scope = resultsOnly && baseScope is Dictionary<string, string> own ? own : CopyMap(baseScope);
        var types = resultsOnly ? baseTypes : new ScopeTypes(baseTypes);
        var lets = new Dictionary<string, SyntaxView>(StringComparer.Ordinal);
        var bindingInitializers = new Dictionary<string, SyntaxView>(StringComparer.Ordinal);
        var inScope = new HashSet<string>(baseScope.Keys, StringComparer.Ordinal);
        // Empty at the root: nothing outside a lambda is a callback parameter.
        var untypedCallbacks = new HashSet<string>(StringComparer.Ordinal);
        var found = FoundIn(analysis);
        found?.Enter();
        try
        {
            Visit(root, new Standing(scope, types, lets, bindingInitializers, sites,
                analysis, initialGuards, select, binders, inScope, untypedCallbacks, Unrecorded: false)
            { ResultsOnly = resultsOnly });
        }
        finally
        {
            found?.Leave();
        }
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

    private static readonly Dictionary<string, string> EmptyStringMap = new(0, StringComparer.Ordinal);
    private static readonly Dictionary<string, WrittenType> EmptyWrittenMap = new(0, StringComparer.Ordinal);
    private static readonly Dictionary<string, BoundType> EmptyBoundMap = new(0, StringComparer.Ordinal);
    private static readonly HashSet<string> EmptyStringSet = new(StringComparer.Ordinal);
    private static readonly ScopeSnapshot EmptySnapshot = new(
        new TypedScope(EmptyStringMap, EmptyWrittenMap, EmptyBoundMap, EmptyStringSet),
        EmptyWrittenMap,
        EmptyBoundMap,
        EmptyLets,
        EmptyBindingInitializers,
        EmptyStringSet,
        EmptyUntypedCallbacks);

    private static ScopeSnapshot BuildSnapshot(
        Dictionary<string, string> scope,
        ScopeTypes types,
        IReadOnlyDictionary<string, SyntaxView> lets,
        Dictionary<string, SyntaxView> bindingInitializers,
        ISet<string> inScope,
        ISet<string> untypedCallbacks,
        ModuleAnalysis analysis)
    {
        if (scope.Count == 0 && types.Count == 0 && lets.Count == 0
            && bindingInitializers.Count == 0 && inScope.Count == 0 && untypedCallbacks.Count == 0)
            return EmptySnapshot;
        var boundTypes = types.BindAll(analysis);
        var siteTypes = types.Written.Count == 0 ? EmptyWrittenMap : new Dictionary<string, WrittenType>(types.Written, StringComparer.Ordinal);
        var siteBinders = inScope.Count == 0 ? EmptyStringSet : new HashSet<string>(inScope, StringComparer.Ordinal);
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
                scope.Count == 0 ? EmptyStringMap : new Dictionary<string, string>(scope, StringComparer.Ordinal),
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

    /// <summary>What is known where a node stands. A walk hands it down as one argument, because the size of a frame bounds
    /// how deep a program can nest.</summary>
    private sealed record Standing(
        Dictionary<string, string> Scope,
        ScopeTypes Types,
        IReadOnlyDictionary<string, SyntaxView> Lets,
        Dictionary<string, SyntaxView> BindingInitializers,
        List<BoundSite> Sites,
        ModuleAnalysis Analysis,
        IReadOnlyList<PathGuard> Guards,
        Func<SyntaxView, bool> Select,
        ISet<string>? Binders,
        ISet<string> InScope,
        ISet<string> UntypedCallbacks,
        bool Unrecorded)
    {
        /// <summary>The copies that the sites of one scope share. A change of the scope clears it.</summary>
        public ScopeSnapshot? Snapshot { get; set; }

        /// <summary>The walk selects only the results of a branch (<see cref="VisitInput"/>).</summary>
        public bool ResultsOnly { get; init; }
    }

    private static void AddSite(SyntaxView node, Standing at)
    {
        var snapshot = at.Snapshot ??= BuildSnapshot(
            at.Scope, at.Types, at.Lets, at.BindingInitializers, at.InScope, at.UntypedCallbacks, at.Analysis);
        at.Sites.Add(new BoundSite(
            node,
            snapshot.Scope,
            snapshot.Types,
            snapshot.BoundTypes,
            at.Guards,
            snapshot.Lets,
            snapshot.BindingInitializers,
            node,
            snapshot.Binders,
            snapshot.UntypedCallbacks,
            at.Unrecorded));
    }

    private void Visit(SyntaxView? node, Standing at)
    {
        if (node is null) return;
        if (at.Select(node))
        {
            AddSite(node, at);
            if (at.ResultsOnly) return;
        }
        switch (node)
        {
            case ParenthesizedExpressionSyntax paren:
                Visit(paren.Expression, at);
                break;
            case ParenthesizedPatternSyntax parenPat:
                Visit(parenPat.Pattern, at);
                break;
            case TableExpressionSyntax table: VisitTable(table, at); break;
            case BlockSyntax block: VisitBlock(block, at); break;
            case ReturnStatementSyntax r: Visit(r.Value, at); break;
            case LetStatementSyntax let2:
                // A let reached outside a block statement list (defensive).
                if (let2.Name is { } let2Name)
                    at.Binders?.Add(let2Name);
                Visit(let2.Value, at);
                break;
            case ExpressionStatementSyntax es: Visit(es.Expression, at); break;
            case RejectStatementSyntax rej: Visit(rej.Error, at); break;
            case EmitStatementSyntax em: Visit(em.Event, at); break;
            case IfStatementSyntax branch:
                VisitBranches(branch.Condition, branch.ThenBlock, (SyntaxView?)branch.ElseBlock ?? branch.ElseIf, at);
                break;
            case TernaryExpressionSyntax ternary:
                VisitBranches(ternary.Condition, ternary.ThenBranch, ternary.ElseBranch, at);
                break;
            case MatchExpressionSyntax match: VisitMatch(match, at); break;
            case BinaryExpressionSyntax binary:
                Visit(binary.Left, at);
                Visit(binary.Right, binary.Operator is "&&" or "||" && binary.Left is { } left
                    ? at with { Guards = Append(at.Guards, new PathGuard(left, Negated: binary.Operator == "||")) }
                    : at);
                break;
            case BinaryPatternSyntax pattern:
                Visit(pattern.Left, at);
                Visit(pattern.Right, pattern.Operator is "&&" or "||" ? at with { Unrecorded = true } : at);
                break;
            case UnaryExpressionSyntax u: Visit(u.Operand, at); break;
            case UnaryPatternSyntax up: Visit(up.Operand, at); break;
            case CallExpressionSyntax call: VisitCall(call, at); break;
            case CasePayloadPatternSyntax cp:
                Visit(cp.Target, at);
                foreach (var arg in cp.Arguments) Visit(arg, at);
                break;
            case MemberAccessExpressionSyntax ma: Visit(ma.Object, at); break;
            case MemberAccessPatternSyntax mp: Visit(mp.Object, at); break;
            case IndexExpressionSyntax ix:
                Visit(ix.Collection, at);
                Visit(ix.Index, at);
                break;
            case WithExpressionSyntax we:
                Visit(we.Base, at);
                foreach (var asn in we.Assignments) Visit(asn, at);
                break;
            case FieldAssignmentSyntax fa:
                if (fa.Key is not null) Visit(fa.Key, at);
                Visit(fa.Value, at);
                break;
            case IndexedFieldAssignmentSyntax ifa:
                foreach (var seg in ifa.Segments)
                    if (seg.Index is not null) Visit(seg.Index, at);
                Visit(ifa.Value, at);
                break;
            case ConstructExpressionSyntax ce:
                foreach (var asn in ce.Assignments) Visit(asn, at);
                break;
            case RecordPatternSyntax rp:
                foreach (var field in rp.Fields) Visit(field, at);
                break;
            case BoundCasePatternSyntax bcp:
                Visit(bcp.Case, at);
                if (bcp.Arguments is { } bArgs)
                    foreach (var arg in bArgs) Visit(arg, at);
                if (bcp.Fields is { } bFields)
                    foreach (var field in bFields) Visit(field, at);
                break;
            case SomeExpressionSyntax se: Visit(se.Value, at); break;
            case SomePatternSyntax sp: Visit(sp.Value, at); break;
            case ComparisonPatternSyntax cmp: Visit(cmp.Right, at); break;
            case SetExpressionSyntax set:
                foreach (var item in set.Elements) Visit(item, at);
                break;
            case ListExpressionSyntax le:
                foreach (var e in le.Elements) Visit(e, at);
                break;
            case ListPatternSyntax lp:
                foreach (var e in lp.Elements) Visit(e, at);
                break;
            case VerifyFactSequenceSyntax seq:
                foreach (var e in seq.Elements) Visit(e, at);
                break;
            case LambdaExpressionSyntax lambda: VisitLambda(lambda, Array.Empty<BoundType?>(), at); break;
            case RoundedExpressionSyntax rounded:
                Visit(rounded.Operand, at);
                if (rounded.Increment is not null)
                    Visit(rounded.Increment, at);
                break;
            case FieldExpectationSyntax fe:
                if (fe.Value is not null) Visit(fe.Value, at);
                if (fe.Predicate is not null) Visit(fe.Predicate, at);
                break;
            case FieldComparisonExpectationSyntax fce:
                Visit(fce.Right, at);
                break;
        }
    }

    /// <summary>Visits a part that holds no result of the branch around it, such as a subject or a guard. The type of a
    /// branch needs a walk of its results, so a walk of the subject too would repeat each level of a <c>match</c> in its
    /// own subject.</summary>
    private void VisitInput(SyntaxView? node, Standing at)
    {
        if (!at.ResultsOnly) Visit(node, at);
    }

    private void VisitTable(TableExpressionSyntax table, Standing at)
    {
        foreach (var iv in table.InputVars) VisitInput(iv, at);
        var colVars = new string?[table.InputVars.Count];
        for (var j = 0; j < table.InputVars.Count; j++)
            colVars[j] = PeelValueAccess(table.InputVars[j], at.Scope, at.Analysis) is NameExpressionSyntax { Name: { } cname }
                ? cname
                : null;
        var priorRows = new List<(List<(string Var, SyntaxView Pattern)> Pairs, bool Complete)>();
        foreach (var row in table.Rows)
        {
            if (at.Binders is not null)
                foreach (var p in row.Patterns)
                    foreach (var bound in ArmBoundNames(p))
                        at.Binders.Add(bound);
            foreach (var p in row.Patterns) VisitInput(p, at);
            var rowGuards = new List<PathGuard>(at.Guards.Count + priorRows.Count + row.Patterns.Count);
            rowGuards.AddRange(at.Guards);
            var rowUnrecorded = at.Unrecorded;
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
            IReadOnlyList<PathGuard> narrowed = rowGuards.Count == at.Guards.Count ? at.Guards : rowGuards;
            var rowBound = RowBoundNames(row);
            var rowScope = at.Scope;
            var rowTypes = at.Types;
            var rowLets = at.Lets;
            var rowInitializers = at.BindingInitializers;
            var rowInScope = at.InScope;
            var rowSnapshot = at.Snapshot;
            if (rowBound.Count > 0)
            {
                var typed = new Dictionary<string, string>(at.Scope, StringComparer.Ordinal);
                var typedRefs = at.Types;
                var columns = Math.Min(row.Patterns.Count, table.InputVars.Count);
                for (var j = 0; j < columns; j++)
                {
                    var columnOwner = TypeNameOf(
                        table.InputVars[j], at.Scope, at.Analysis);
                    var columnUnion = SubjectUnionTheNameMisses(
                        table.InputVars[j], columnOwner, at.Scope, at.Types.Written, at.Types.Bound, at.Analysis, at.Binders);
                    var columnType = colVars[j] is { } columnVar ? at.Types[columnVar] : null;
                    typed = ExtendWithArmBindings(
                        row.Patterns[j], typed, at.Analysis, columnOwner, columnType, columnUnion);
                    typedRefs = ExtendTypes(
                        typedRefs, row.Patterns[j], columnType, columnOwner, at.Analysis, columnUnion);
                }
                for (var j = columns; j < row.Patterns.Count; j++)
                {
                    typedRefs = ExtendTypes(typedRefs, row.Patterns[j], null, null, at.Analysis);
                    foreach (var bound in ArmBoundNames(row.Patterns[j]))
                        typed.Remove(bound);
                }
                rowScope = typed;
                rowTypes = typedRefs;
                foreach (var bound in rowBound) rowLets = DropLet(rowLets, bound);
                foreach (var bound in rowBound) rowInitializers = DropInitializer(rowInitializers, bound);
                rowInScope = Extend(at.InScope, rowBound);
                rowSnapshot = null;
            }
            Visit(row.Result, at with
            {
                Scope = rowScope,
                Types = rowTypes,
                Lets = rowLets,
                BindingInitializers = rowInitializers,
                Guards = narrowed,
                InScope = rowInScope,
                Unrecorded = rowUnrecorded,
                Snapshot = rowSnapshot,
            });
            priorRows.Add((mine, mineComplete));
        }
    }

    private void VisitBranches(SyntaxView? condition, SyntaxView? then, SyntaxView? otherwise, Standing at)
    {
        VisitInput(condition, at);
        Visit(then, Under(condition, negated: false, at));
        Visit(otherwise, Under(condition, negated: true, at));
    }

    private static Standing Under(SyntaxView? condition, bool negated, Standing at) =>
        condition is null ? at : at with { Guards = Append(at.Guards, new PathGuard(condition, negated)) };

    /// <summary>What holds after <paramref name="statement"/>: an <c>if</c> that leaves on one side guards the rest.</summary>
    private static Standing AfterBranch(SyntaxView statement, Standing at)
    {
        if (statement is not IfStatementSyntax { Condition: { } condition } branch) return at;
        var thenExits = branch.ThenBlock is { } then && AlwaysExits(then);
        var elseExits = (branch.ElseBlock is { } otherwise && AlwaysExits(otherwise))
            || (branch.ElseIf is { } elseIf && AlwaysExits(elseIf));
        return thenExits == elseExits ? at : Under(condition, negated: thenExits, at);
    }

    private void VisitBlock(BlockSyntax block, Standing at)
    {
        if (block.Statements.Any(statement => statement is LetStatementSyntax))
            at = at with
            {
                Scope = new Dictionary<string, string>(at.Scope, StringComparer.Ordinal),
                Types = new ScopeTypes(at.Types),
                Lets = CopyMap(at.Lets),
                BindingInitializers = CopyMap(at.BindingInitializers),
                InScope = new HashSet<string>(at.InScope, StringComparer.Ordinal),
            };
        foreach (var statement in block.Statements)
        {
            if (statement is LetStatementSyntax let)
            {
                if (let.Name is { } name) at.Binders?.Add(name);
                VisitInput(let.Value, at);
                at = AfterLet(let, at);
            }
            else
            {
                Visit(statement, at);
                at = AfterBranch(statement, at);
            }
        }
    }

    /// <summary>Adds the binding to the block's own scope, which <see cref="VisitBlock"/> copied.</summary>
    private Standing AfterLet(LetStatementSyntax let, Standing at)
    {
        if (let.Name is not { } name) return at;
        var lets = (Dictionary<string, SyntaxView>)at.Lets;
        at.InScope.Add(name);
        var type = TypedLet(let, at.Analysis, out var typedLet)
            ? typedLet
            : InferLetScopeType(let, at.Scope, at.Types.Written, at.Types.Bound, at.Analysis);
        if (type is not null && ScopeName(type, at.Analysis) is { } inferred)
            at.Scope[name] = inferred;
        else
            at.Scope.Remove(name);
        at.Types.Set(name, type);
        DropLetInPlace(lets, name);
        at.BindingInitializers.Remove(name);
        if (let.Value is { } value && !FreeIdentifiers.ReferencesName(value, name))
        {
            lets[name] = value;
            at.BindingInitializers[name] = CaptureInitializer(value, at.BindingInitializers, at.Scope, at.Analysis);
        }
        var kept = DropShadowed(at.Guards, name);
        return at with { Guards = kept, Unrecorded = at.Unrecorded || kept.Count != at.Guards.Count, Snapshot = null };
    }

    private void VisitCall(CallExpressionSyntax call, Standing at)
    {
        Visit(call.Target, at);
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            if (call.Arguments[i] is LambdaExpressionSyntax lambda)
                VisitLambda(lambda, CollectionLambdaParameterBoundTypes(
                    call, i, at.Scope, at.Types.Written, at.Types.Bound, at.Analysis), at);
            else
                Visit(call.Arguments[i], at);
        }
    }

    private void VisitMatch(MatchExpressionSyntax match, Standing at)
    {
        VisitInput(match.Subject, at);
        var subjectVar = !match.IsFold && match.Subject is not null && PeelValueAccess(match.Subject, at.Scope, at.Analysis) is NameExpressionSyntax { Name: { } sname }
            ? sname
            : null;
        var subjectResolved = false;
        string? subjectOwner = null;
        BoundType? subjectUnion = null;
        ScopeType? subjectType = null;
        RejectionHandling? handling = null;
        var prior = new List<(SyntaxView Pattern, SyntaxView? Guard)>();
        foreach (var arm in match.Arms)
        {
            HashSet<string>? armBound = null;
            foreach (var bound in ArmBoundNames(match, arm))
            {
                armBound ??= new HashSet<string>(StringComparer.Ordinal);
                armBound.Add(bound);
            }
            var armScope = at.Scope;
            var armTypes = at.Types;
            var narrowed = at.Guards;
            var armLets = at.Lets;
            var armInitializers = at.BindingInitializers;
            var armInScope = at.InScope;
            var armSnapshot = at.Snapshot;
            var subjectShadowed = false;
            if (armBound is { Count: > 0 })
            {
                if (!subjectResolved)
                {
                    subjectResolved = true;
                    handling = HandlingOf(match, at.Analysis);
                    subjectOwner = handling is null && match.Subject is not null
                        ? TypeNameOf(match.Subject, at.Scope, at.Analysis)
                        : null;
                    subjectUnion = handling is null && match.Subject is not null
                        ? SubjectUnionTheNameMisses(match.Subject, subjectOwner, at.Scope, at.Types.Written, at.Types.Bound, at.Analysis, at.Binders)
                        : null;
                    subjectType = subjectVar is not null
                        ? at.Types[subjectVar]
                        : match.Subject is not null && Read(match.Subject, at.Scope, at.Types.Written, at.Types.Bound, at.Analysis, at.Binders) is { } read
                            ? ScopeType.Of(read)
                            : null;
                }
                armScope = ExtendWithArmBindings(
                    handling, arm, at.Scope, at.Analysis, subjectOwner, subjectType, subjectUnion);
                armTypes = ExtendTypes(
                    at.Types, armBound,
                    ArmBindingTypes(handling, arm, subjectType, subjectOwner, at.Analysis, subjectUnion));
                if (match.IsFold && subjectType?.Bind(at.Analysis) is { } tree
                    && StructuralFold.Owner(match)?.ReturnType is { } written && at.Analysis.BindType(written) is { } result)
                    foreach (var name in armBound)
                        if (armTypes[name]?.Bind(at.Analysis) is { } field)
                        {
                            var projected = StructuralFold.Project(field, tree, result, at.Analysis);
                            armTypes.Set(name, projected);
                            armScope[name] = ScopeName(ScopeType.Of(projected), at.Analysis);
                        }
                if (at.Binders is not null)
                    foreach (var bound in armBound) at.Binders.Add(bound);
                foreach (var bound in armBound)
                {
                    narrowed = DropShadowed(narrowed, bound);
                    armLets = DropLet(armLets, bound);
                    armInitializers = DropInitializer(armInitializers, bound);
                }
                subjectShadowed = subjectVar is not null && armBound.Contains(subjectVar);
                armInScope = Extend(at.InScope, armBound);
                armSnapshot = null;
            }
            var armUnrecorded = at.Unrecorded || subjectVar is null || subjectShadowed
                || narrowed.Count != at.Guards.Count;
            if (subjectVar is not null && !subjectShadowed && arm.Pattern is not null)
            {
                var armGuards = new List<PathGuard>(narrowed.Count + prior.Count + 1);
                armGuards.AddRange(narrowed);
                foreach (var (pp, pg) in prior)
                    armGuards.Add(new PathGuard(pp, Negated: true, subjectVar, CompanionGuard: pg));
                armGuards.Add(new PathGuard(arm.Pattern, Negated: false, subjectVar));
                narrowed = armGuards;
            }
            var inArm = at with
            {
                Scope = armScope,
                Types = armTypes,
                Lets = armLets,
                BindingInitializers = armInitializers,
                Guards = narrowed,
                InScope = armInScope,
                Unrecorded = armUnrecorded,
                Snapshot = armSnapshot,
            };
            VisitInput(arm.Guard, inArm);
            Visit(arm.Body, Under(arm.Guard, negated: false, inArm));
            if (subjectVar is not null && arm.Pattern is not null)
                prior.Add((arm.Pattern, arm.Guard));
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

    private void VisitLambda(LambdaExpressionSyntax lambda, IReadOnlyList<BoundType?> parameterTypes, Standing at)
    {
        var parameters = lambda.Parameters;
        if (parameters.Count == 0)
        {
            Visit(lambda.Body, at with { Snapshot = null });
            return;
        }
        var inner = new Dictionary<string, string>(at.Scope, StringComparer.Ordinal);
        var innerTypes = new ScopeTypes(at.Types);
        var innerLets = at.Lets;
        var innerInitializers = at.BindingInitializers;
        var innerGuards = at.Guards;
        var innerUntyped = at.UntypedCallbacks;
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            // A callback with a wrong parameter count leaves the extra parameters untyped.
            var parameterType = parameterTypes.Count == parameters.Count ? parameterTypes[i] : null;
            at.Binders?.Add(parameter);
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
        Visit(lambda.Body, at with
        {
            Scope = inner,
            Types = innerTypes,
            Lets = innerLets,
            BindingInitializers = innerInitializers,
            Guards = innerGuards,
            InScope = Extend(at.InScope, parameters),
            UntypedCallbacks = innerUntyped,
            Unrecorded = at.Unrecorded || innerGuards.Count != at.Guards.Count,
            Snapshot = null,
        });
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
