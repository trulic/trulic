using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>A selected node paired with the value scope visible at its
/// position — the root's binding scope extended with any <c>let</c> locals and
/// match-arm payload bindings in effect — the lexically-enclosing path
/// predicates, and the in-scope <c>let name = initializer</c> bindings (so a
/// consumer can assert solver-side defining equalities). The scope, guards,
/// and lets are snapshotted per site because the walk mutates them.
/// <para>
/// <see cref="Lets"/> contains the equations solver consumers require and drops
/// equations invalidated by a later shadow. <see cref="BindingInitializers"/>
/// keeps the initializer captured by each binding occurrence, while a direct
/// rebinding replaces only that name.
/// </para>
/// <para>
/// <see cref="Root"/> is the tree <see cref="Node"/> was actually found in, and
/// a consumer that needs the enclosing tree MUST use it rather than the
/// <see cref="CodeRoot.Node"/> it passed in. Those are not always the same
/// object: <c>SelfFieldNormalizer.Normalize</c> RECONSTRUCTS the tree for any
/// root mentioning <c>self</c> (transition arrows, shape / entity
/// <c>Validate</c>), so the caller's node is a stale parallel graph. Any
/// reference-identity comparison against it silently never matches: a consumer
/// excluding a site's own subtree from a containment query that way never
/// fires the exclusion and refuses every site in that whole root class,
/// silently and systematically.
/// </para>
/// <para>
/// <see cref="Types"/> is the declared <see cref="TypeRef"/> of each name in
/// <see cref="Scope"/> the root's enumerator carried one for — a parameter or
/// field written with a type — narrowed by the same binders: a <c>let</c>
/// takes its written or inferred type from
/// <see cref="ExpressionTypes.InferLetTypeRef"/>; a collection lambda parameter
/// takes its receiver element type while an unowned lambda parameter is
/// removed, and an arm
/// or row payload takes the type the pattern reaches by walking the subject's
/// declared type (<see cref="ExpressionTypes.ArmBindingTypeRefs"/>). It answers
/// what <see cref="Scope"/> cannot: the argument of a generic the scope records
/// by name alone, <c>Option&lt;T&gt;</c> being the reachable one. A name absent
/// here is "unknown", never "the outer declaration's".
/// </para>
/// <para>
/// <see cref="BoundTypes"/> is the identity-preserving form of
/// <see cref="Types"/>. Each entry records whether the type is built in,
/// declared, or a type parameter, plus the owner of each nested argument.
/// Semantic consumers use this map when a copied or relocated
/// <see cref="TypeRef"/> could otherwise bind in the consumer's scope.
/// </para>
/// <para>
/// <see cref="UntypedCallbacks"/> is the subset of <see cref="Binders"/> bound
/// by a CALLBACK lambda whose parameter type the call could not supply. It is
/// narrower than "bound and untyped" in the way that matters: a <c>let</c> can
/// never enter it, because only <see cref="BoundSites.VisitLambda"/> adds to
/// it. That distinction is the whole reason it exists. A <c>let</c> over an
/// untypeable initializer is a gap something further out may close; a callback
/// parameter with no type is one whose call's receiver nothing types, so
/// nothing inside the lambda can supply it, and a consumer may refuse on that
/// basis (TRULIC2124).
/// </para>
/// <para>
/// <see cref="Binders"/> is the SYNTACTIC name set in scope AT this position.
/// It holds the root's own scope. It also holds each <c>let</c>, lambda
/// parameter, match-arm payload and table row binding that encloses the site.
/// It answers "is this name bound HERE". <see cref="BoundSites.BindersUnder"/> answers "is
/// this name bound ANYWHERE under the root", which is wider. A sibling match
/// arm binds a name the other arm cannot see, so the two answers differ. A
/// consumer whose declining branch makes a positive claim must read this one.
/// </para>
/// <para>
/// <see cref="UnrecordedCondition"/> says the site runs under a condition
/// <see cref="Guards"/> does not record: the right side of <c>&amp;&amp;</c> or
/// <c>||</c>, an arm of a <c>match</c> whose subject is no bare name (or whose
/// arm rebinds it), a <c>table</c> row whose pattern sits on a column that is
/// no bare name or below a row that could not be excluded, or a place where a
/// binder dropped a guard it shadows. Such a site may not run where its
/// recorded guards hold, so a consumer that reads "this ran" from the guards
/// (an earlier landing's checks as a fact, #751) must not use it. A lambda's
/// body is not flagged: whether it runs at all is the call's, which a
/// consumer reads off the tree.
/// </para></summary>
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

/// <summary>
/// The expression-level binder walk: traverses a <see cref="CodeRoot"/>'s body
/// maintaining the binding scope (let-shadowing, lambda parameters, match-arm
/// payload bindings typed via <see cref="ExpressionTypes"/>) and the reachable
/// path (if/else conditions, match-arm patterns + <c>when</c> guards +
/// first-match exclusions, decision-table row narrowing, entry preconditions),
/// and snapshots a <see cref="BoundSite"/> at every node the selector accepts.
/// This is the single owner of scope/path semantics over the AST — consumers
/// (decision-table VCs, match-exhaustiveness VCs) select the node kinds they
/// care about and never re-derive binding or path-narrowing rules. The
/// traversal's node coverage is pinned by the walker convergence gate: a new
/// child-bearing AST node kind fails that test until it has an explicit case
/// here (a missed node would be a SILENT PASS — a selected node inside it
/// would never surface).
/// <para>
/// READ THIS BEFORE CONSUMING <see cref="BoundSite.Guards"/>:
/// <b><see cref="BoundSite.Guards"/> answers "what narrowing did the binder
/// RECORD?", not "what narrowing EXISTS?"</b> The walk attributes narrowing
/// LEXICALLY — an if/else arm, a match arm's pattern and <c>when</c> clause, a
/// table row — and records one flow-sensitive form: after an
/// <c>if</c> statement one of whose sides always exits (a <c>return</c> or a
/// <c>reject</c>, also through a nested <c>if</c> both of whose sides exit),
/// the rest of the block runs only where the other side was taken, so it
/// carries that side's condition (<c>if (n &lt;= 5) { return … }</c> narrows
/// what follows by <c>!(n &lt;= 5)</c>, with or without an <c>else</c>). Any
/// other flow-sensitive narrowing (an exit inside a <c>match</c> statement's
/// arm) stays invisible. Any consumer that reads the ABSENCE of a recorded
/// fact as the ABSENCE of the fact is making that error, and for a
/// verification consumer it produces a false alarm on a correct program. Ask
/// <see cref="FreeIdentifiers.ReferencesNameOutside"/> when the answer depends
/// on a value not having been narrowed.
/// </para>
/// </summary>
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

    [ThreadStatic] private static IReadOnlyDictionary<(SourceLocation, string), TypeRef?>? _typedLets;

    /// <summary>Gives each <c>let</c> in <paramref name="lets"/>, by place and
    /// name, the scope type the typing pass gave it (null: no type) while the
    /// returned scope is open, in place of the one its value's syntax reads
    /// (<see cref="Typer"/>).</summary>
    internal static IDisposable TypedLets(IReadOnlyDictionary<(SourceLocation, string), TypeRef?> lets)
    {
        var outer = _typedLets;
        _typedLets = lets;
        return new RestoreTypedLets(outer);
    }

    /// <summary>The scope type the typing pass gave <paramref name="let"/>:
    /// while it types the root, the one <see cref="TypedLets"/> holds, and
    /// after, the one the typed table records.</summary>
    private static bool TypedLet(LetStatement let, ModuleAnalysis analysis, out TypeRef? type)
    {
        type = null;
        if (_typedLets is { } typing)
            return typing.TryGetValue((let.Location, let.Name), out type);
        return !analysis.IsTyping && analysis.Typed.TryGetLetScope(let.Location, let.Name, out type);
    }

    /// <summary>The sites <paramref name="select"/> picks under
    /// <paramref name="node"/>, entered as the walk enters it at
    /// <paramref name="seed"/>, with <paramref name="scope"/> and
    /// <paramref name="types"/> in place of the seed's (<see cref="Typer"/>
    /// reads a retyped <c>let</c> again in the statements that read it).</summary>
    internal static IReadOnlyList<BoundSite> CollectFrom(
        BoundSite seed, AstNode node, Dictionary<string, string> scope, Dictionary<string, TypeRef> types,
        ModuleAnalysis analysis, Func<AstNode, bool> select)
    {
        var sites = new List<BoundSite>();
        Visit(node, scope, types, seed.Lets, CopyMap(seed.BindingInitializers), sites, analysis, seed.Guards, select, null,
            new HashSet<string>(seed.Binders, StringComparer.Ordinal),
            new HashSet<string>(seed.UntypedCallbacks, StringComparer.Ordinal), seed.UnrecordedCondition);
        for (var i = 0; i < sites.Count; i++)
            sites[i] = sites[i] with { Root = seed.Root };
        return sites;
    }

    private sealed class RestoreTypedLets(IReadOnlyDictionary<(SourceLocation, string), TypeRef?>? outer) : IDisposable
    {
        public void Dispose() => _typedLets = outer;
    }

    /// <summary>Collect the sites selected by <paramref name="select"/> under
    /// <paramref name="root"/>, with the root's scope and entry preconditions in
    /// effect.</summary>
    public static IReadOnlyList<BoundSite> Collect(
        CodeRoot root, ModuleAnalysis analysis, Func<AstNode, bool> select) =>
        Collect(root.Node, root.Scope, analysis, root.InitialGuards, select, null, root.Types);

    /// <summary>Collect the sites selected by <paramref name="select"/> under
    /// an <see cref="ExpressionRoot"/>, with its scope and declared TypeRefs
    /// in effect and no entry preconditions — the form every expression-level
    /// analyzer reads, so a root's TypeRefs reach the walk without each caller
    /// threading them by hand.</summary>
    public static IReadOnlyList<BoundSite> Collect(
        ExpressionRoot root, ModuleAnalysis analysis, Func<AstNode, bool> select)
    {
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

    /// <summary>
    /// Collects selected sites that occur in evaluated positions. Pattern
    /// syntax still participates in binding, so arm and row payload names reach
    /// the sites in their guard and body, but a call-shaped pattern is not
    /// returned as an evaluated call.
    /// </summary>
    public static IReadOnlyList<BoundSite> CollectEvaluated(
        ExpressionRoot root, ModuleAnalysis analysis, Func<AstNode, bool> select)
    {
        var sites = Collect(root, analysis, select);
        if (sites.Count == 0) return sites;

        var evaluated = new HashSet<AstNode>(ByReference.Instance);
        CollectEvaluatedNodes(sites[0].Root, evaluated);
        return sites.Where(site => evaluated.Contains(site.Node)).ToList();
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

    /// <summary>
    /// Every name the walk BINDS under <paramref name="root"/> — <c>let</c>
    /// locals, lambda parameters, match-arm payload bindings, decision-table
    /// row bindings — collected from the SAME switch that threads them into
    /// scope, so a new binder kind is reported here the moment
    /// <see cref="Visit"/> learns it.
    /// <para>
    /// Reports the binder SYNTACTICALLY, which is why this is not
    /// <c>Collect(...).SelectMany(s =&gt; s.Scope.Keys)</c>. A site's
    /// <see cref="BoundSite.Scope"/> is the TYPED scope: a collection lambda
    /// parameter takes its receiver element type, an unowned lambda parameter
    /// is deliberately untyped, and
    /// <see cref="ExpressionTypes.ExtendWithArmBindings"/> REMOVES an arm
    /// binding whose payload type will not resolve — both correct for a
    /// consumer reasoning over declared domains, both a wrong "not bound" for a
    /// consumer asking "is this dotted name's head a value?". That question
    /// only has a safe wrong answer in one direction, so it reads the binder,
    /// not the type.
    /// </para>
    /// </summary>
    public static ISet<string> BindersUnder(
        AstNode root, IReadOnlyDictionary<string, string> baseScope, ModuleAnalysis analysis)
    {
        var binders = new HashSet<string>(StringComparer.Ordinal);
        Collect(root, baseScope, analysis, Array.Empty<PathGuard>(), static _ => false, binders);
        return binders;
    }

    /// <summary>
    /// The sites <paramref name="select"/> picks under <paramref name="node"/>,
    /// entered with a scope a caller typed — a <c>fold</c> callback whose
    /// accumulator is the slot the fold fills, not its seed's own type. A
    /// name no binder under the node rebinds keeps its entry bound type at
    /// every site, so the caller's typing reaches each nested callback.
    /// </summary>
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

    /// <summary>
    /// Every site under <paramref name="node"/> by node identity, entered with
    /// a scope as <see cref="CollectUnder"/> enters it. A reader that types the
    /// parts of a value reads each part at its own site, where a match arm or
    /// a table row has bound its payload names
    /// (<see cref="ExpressionTypes.BuiltInBaseOfParts"/>).
    /// </summary>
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
        // Normalize the rewriter's `self.<field>` vocabulary BEFORE the walk,
        // not only at consumer/discharge time: shadow-dropping compares a
        // guard's referenced names against rebound binder names, and an
        // un-normalized `self.Cap` has head `self`, not `Cap` — so a stale
        // transition-arrow precondition would survive an inner rebind of `Cap`
        // (an uppercase match-arm binder parses) and later be asserted, via
        // its discharge-time normalization and a let-equality, over the NEW
        // binding: a false verdict. Gated on `self` not being a real in-scope
        // binding (same rule as PeelValueAccess), and skipped entirely when no
        // `self` reference exists (Normalize reconstructs the tree).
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
        // The declared TypeRefs the root carries for its scope (none for a
        // caller that only has names, such as BindersUnder).
        var types = baseTypes is null
            ? new Dictionary<string, TypeRef>(StringComparer.Ordinal)
            : CopyMap(baseTypes);
        // In-scope `let` bindings (name → initializer AST): none at a root;
        // established by `let` statements below.
        var lets = new Dictionary<string, AstNode>(StringComparer.Ordinal);
        var bindingInitializers = new Dictionary<string, AstNode>(StringComparer.Ordinal);
        var inScope = new HashSet<string>(baseScope.Keys, StringComparer.Ordinal);
        // Empty at the root: nothing outside a lambda is a callback parameter.
        var untypedCallbacks = new HashSet<string>(StringComparer.Ordinal);
        Visit(root, scope, types, lets, bindingInitializers, sites,
            analysis, initialGuards, select, binders, inScope, untypedCallbacks, unrecorded: false);
        // Publish the tree the sites were found in — post-normalization, which
        // is NOT the node the caller handed us when `self` was rewritten. See
        // the remarks on BoundSite.Root.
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

    private static void Visit(
        AstNode? node, Dictionary<string, string> scope, Dictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, AstNode> lets,
        Dictionary<string, AstNode> bindingInitializers,
        List<BoundSite> sites,
        ModuleAnalysis analysis, IReadOnlyList<PathGuard> guards, Func<AstNode, bool> select,
        ISet<string>? binders, ISet<string> inScope, ISet<string> untypedCallbacks, bool unrecorded)
    {
        if (node is null) return;
        if (select(node))
        {
            var boundTypes = new Dictionary<string, BoundType>(StringComparer.Ordinal);
            foreach (var pair in types)
                if (analysis.BindType(pair.Value) is { } bound)
                    boundTypes[pair.Key] = bound;
            var siteTypes = new Dictionary<string, TypeRef>(types, StringComparer.Ordinal);
            var siteBinders = new HashSet<string>(inScope, StringComparer.Ordinal);
            IReadOnlyDictionary<string, AstNode> siteLets = EmptyLets;
            if (lets.Count != 0)
            {
                var snapshot = new Dictionary<string, AstNode>(StringComparer.Ordinal);
                foreach (var pair in lets)
                    if (types.ContainsKey(pair.Key))
                        snapshot.Add(pair.Key, pair.Value);
                siteLets = snapshot;
            }
            sites.Add(new BoundSite(
                node,
                new TypedScope(
                    new Dictionary<string, string>(scope, StringComparer.Ordinal),
                    siteTypes, boundTypes, siteBinders),
                siteTypes,
                boundTypes,
                guards,
                siteLets,
                bindingInitializers.Count == 0
                    ? EmptyBindingInitializers : CopyMap(bindingInitializers),
                // Placeholder: the walk does not carry the root down. Collect
                // stamps the real (post-normalization) root on every site
                // before returning, so no consumer ever observes this.
                node,
                siteBinders,
                untypedCallbacks.Count == 0
                    ? EmptyUntypedCallbacks : new HashSet<string>(untypedCallbacks, StringComparer.Ordinal),
                unrecorded));
        }
        switch (node)
        {
            case TableExpr t:
            {
                foreach (var iv in t.InputVars) Visit(iv, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                // A node nested in a table row's RESULT runs only when that row
                // matches under first-match — so it's narrowed by the row's own
                // pattern predicate and the negation of earlier rows' patterns,
                // exactly as a match arm is narrowed by its pattern + prior-arm
                // exclusions. Each column that is a bare identifier is a variable
                // a nested site can share; peel the `.Value` unwrap for a
                // constrained-alias column.
                var colVars = new string?[t.InputVars.Count];
                for (var j = 0; j < t.InputVars.Count; j++)
                    colVars[j] = ExpressionTypes.PeelValueAccess(t.InputVars[j], scope, analysis) is IdentifierExpr cid
                        ? cid.Name
                        : null;
                // Each earlier row's pattern predicate over its bare-id columns,
                // plus whether that predicate is COMPLETE (every non-wildcard
                // pattern sits on a bare-id column). Only a complete row can be
                // soundly excluded — a partial ¬(⋀ subset) would over-exclude.
                var priorRows = new List<(List<(string Var, AstNode Pattern)> Pairs, bool Complete)>();
                foreach (var row in t.Rows)
                {
                    // A row's column patterns BIND their payload names for the
                    // row result — read through the same binder reader the arm
                    // case and the emit-time renamer use, reported to the sink
                    // AND typed into the row's scope below.
                    if (binders is not null)
                        foreach (var p in row.Patterns)
                            foreach (var bound in ExpressionTypes.ArmBoundNames(p))
                                binders.Add(bound);
                    foreach (var p in row.Patterns) Visit(p, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                    var rowGuards = new List<PathGuard>(guards.Count + priorRows.Count + row.Patterns.Count);
                    rowGuards.AddRange(guards);
                    // An earlier row that cannot be excluded, or a pattern of
                    // this row that cannot be carried, leaves the row result
                    // under a condition no guard records.
                    var rowUnrecorded = unrecorded;
                    foreach (var (pairs, complete) in priorRows)
                        if (complete)
                            rowGuards.Add(new PathGuard(row, Negated: true, RowPatterns: pairs));
                        else
                            rowUnrecorded = true;
                    var mine = new List<(string Var, AstNode Pattern)>();
                    // A wrong-arity row (over OR under the column count) is
                    // malformed — it can't soundly exclude later rows, and the
                    // walk must stay within the column bounds (an excess-arity
                    // row would index colVars past its end). Bound the walk and
                    // mark incomplete on any arity mismatch.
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
                            // A non-wildcard pattern on a non-bare-id column can't
                            // be carried as a same-variable predicate, so this row
                            // can't be soundly excluded from later rows.
                            mineComplete = false;
                        }
                    }
                    if (!mineComplete)
                        rowUnrecorded = true;
                    IReadOnlyList<PathGuard> narrowed = rowGuards.Count == guards.Count ? guards : rowGuards;
                    var rowBound = RowBoundNames(row);
                    // A row binder rebinds its name for the row RESULT, so the
                    // outer (possibly refined) type must not stand there. It
                    // takes its COLUMN's payload type instead — the match-arm
                    // case's rule, applied per column, since each pattern is
                    // matched against its own input. Removing without typing
                    // would leave a typed consumer with no answer where one
                    // was available, and a slot or operand rule then declines
                    // a refusal it owes.
                    var rowScope = scope;
                    var rowTypes = types;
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
                        // A wrong-arity row has patterns no column types; they
                        // are still bound, so they must not keep an outer type.
                        for (var j = columns; j < row.Patterns.Count; j++)
                        {
                            typedRefs = ExtendTypes(typedRefs, row.Patterns[j], null, null, analysis);
                            foreach (var bound in ExpressionTypes.ArmBoundNames(row.Patterns[j]))
                                typed.Remove(bound);
                        }
                        rowScope = typed;
                        rowTypes = typedRefs;
                    }
                    var rowLets = lets;
                    var rowInitializers = bindingInitializers;
                    foreach (var bound in rowBound) rowLets = DropLet(rowLets, bound);
                    foreach (var bound in rowBound) rowInitializers = DropInitializer(rowInitializers, bound);
                    Visit(row.Result, rowScope, rowTypes, rowLets, rowInitializers, sites, analysis, narrowed, select, binders,
                        Extend(inScope, rowBound), untypedCallbacks, rowUnrecorded);
                    priorRows.Add((mine, mineComplete));
                }
                break;
            }
            case Block b:
            {
                // A block introduces its own let scope; extend a copy so
                // bindings don't leak to sibling blocks. A `let` that RE-BINDS
                // a name an active path guard references also DROPS that guard
                // for the rest of the block — the guard's `x` no longer refers
                // to the same binding as a later same-named use, so carrying it
                // would be a false narrowing.
                var local = new Dictionary<string, string>(scope, StringComparer.Ordinal);
                var localTypes = new Dictionary<string, TypeRef>(types, StringComparer.Ordinal);
                var localLets = CopyMap(lets);
                var localInitializers = CopyMap(bindingInitializers);
                var localInScope = new HashSet<string>(inScope, StringComparer.Ordinal);
                var blockGuards = guards;
                var blockUnrecorded = unrecorded;
                foreach (var s in b.Statements)
                {
                    if (s is LetStatement let)
                    {
                        binders?.Add(let.Name);
                        // The initializer is evaluated BEFORE the shadow, so it
                        // still sees the outer guards.
                        Visit(let.Value, local, localTypes, localLets, localInitializers, sites, analysis, blockGuards, select, binders, localInScope, untypedCallbacks, blockUnrecorded);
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
                            // An untypeable initializer must not leave the name
                            // bound to an outer (shadowed) type — a consumer
                            // would reason over the wrong refined domain. Drop it
                            // so the binding is untyped and refuses honestly.
                            local.Remove(let.Name);
                        }
                        if (inferredTypeRef is not null)
                            localTypes[let.Name] = inferredTypeRef;
                        else
                            localTypes.Remove(let.Name);
                        // Rebinding `let.Name` invalidates every prior let it
                        // shadows (same key) or whose initializer referenced the
                        // OLD `let.Name` — drop those before recording this one,
                        // so a stale defining equation is never re-encoded
                        // against a different later binding.
                        DropLetInPlace(localLets, let.Name);
                        localInitializers.Remove(let.Name);
                        // Record this let's DEFINING EQUATION (`let.Name` equals
                        // its initializer) for consumers that assert solver-side
                        // equalities. Recorded only for a typed binding whose
                        // initializer does NOT reference the name being bound: a
                        // SELF-shadowing `let x = x + 1` refers to the OLD `x`,
                        // gone from scope at the site, so re-encoding it against
                        // the NEW `x` would assert a false `x == x + 1`
                        // contradiction — leave it unrecorded (the sound residual).
                        if (!FreeIdentifiers.ReferencesName(let.Value, let.Name))
                        {
                            localLets[let.Name] = let.Value;
                            localInitializers[let.Name] = CaptureInitializer(
                                let.Value, localInitializers, local, analysis);
                        }
                        var kept = DropShadowed(blockGuards, let.Name);
                        // A dropped guard still stands on the path; it is
                        // only no longer recorded.
                        if (kept.Count != blockGuards.Count)
                            blockUnrecorded = true;
                        blockGuards = kept;
                    }
                    else
                    {
                        Visit(s, local, localTypes, localLets, localInitializers, sites, analysis, blockGuards, select, binders, localInScope, untypedCallbacks, blockUnrecorded);
                        // After an `if` one side of which always exits, the
                        // rest of the block runs only where the other side
                        // was taken (flow-sensitive narrowing, #751). Both
                        // sides exiting leaves the rest unreachable, which
                        // narrows nothing a consumer reads.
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
                }
                Visit(b.TrailingExpr, local, localTypes, localLets, localInitializers, sites, analysis, blockGuards, select, binders, localInScope, untypedCallbacks, blockUnrecorded);
                break;
            }
            case ReturnStatement r: Visit(r.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded); break;
            case LetStatement let2:
                // A let reached outside a block statement list (defensive).
                binders?.Add(let2.Name);
                Visit(let2.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            case ExprStatement es: Visit(es.Expression, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded); break;
            case RejectStatement rej: Visit(rej.Error, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded); break;
            case EmitStatement em: Visit(em.Event, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded); break;
            case IfStatement ifs:
                // The condition is evaluated on the enclosing path (unguarded
                // by this if); each branch carries the condition (negated on
                // else) so a site there is bound to its reachable path.
                Visit(ifs.Condition, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                Visit(ifs.ThenBlock, scope, types, lets, bindingInitializers, sites, analysis, Append(guards, new PathGuard(ifs.Condition, false)), select, binders, inScope, untypedCallbacks, unrecorded);
                if (ifs.ElseBlock is not null)
                    Visit(ifs.ElseBlock, scope, types, lets, bindingInitializers, sites, analysis, Append(guards, new PathGuard(ifs.Condition, true)), select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            case IfExpr ife:
                Visit(ife.Condition, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                Visit(ife.ThenBranch, scope, types, lets, bindingInitializers, sites, analysis, Append(guards, new PathGuard(ife.Condition, false)), select, binders, inScope, untypedCallbacks, unrecorded);
                Visit(ife.ElseBranch, scope, types, lets, bindingInitializers, sites, analysis, Append(guards, new PathGuard(ife.Condition, true)), select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            case MatchExpr m:
            {
                // The subject is evaluated in the outer scope; each arm's
                // guard/body see the arm pattern's payload bindings typed by
                // the matched variant's payload fields. An un-resolvable
                // binding is dropped, never left bound to an outer (shadowed)
                // type. A path guard referencing a name the arm re-binds is
                // dropped too.
                Visit(m.Subject, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                // When the subject is a bare identifier it can be a shared
                // binding, so an arm narrows a site in its body by the arm's
                // PATTERN and the first-match exclusion of earlier arms. A
                // non-identifier subject narrows nothing here. Peel the `.Value`
                // unwrap the rewriter inserts for a constrained-alias subject
                // (predicate-dispatch match).
                var subjectVar = ExpressionTypes.PeelValueAccess(m.Subject, scope, analysis) is IdentifierExpr sid
                    ? sid.Name
                    : null;
                // The subject's declared type is the union a positional arm
                // (`Bumped(amount)`, which the rewriter leaves unqualified) owns
                // its payload from — recovered here so the owner-keyed lookup
                // bypasses the bare-name poison. Null for a non-identifier
                // subject (the honest-refuse residual).
                var subjectOwner = RejectionSites.HandlingOf(m) is null
                    ? ExpressionTypes.TypeNameOf(m.Subject, scope, analysis)
                    : null;
                // The subject's own union where that name misses it, so a bare
                // arm reads its payload, not a local namesake's.
                var subjectUnion = RejectionSites.HandlingOf(m) is null
                    ? ExpressionTypes.SubjectUnionTheNameMisses(m.Subject, subjectOwner, scope, types, analysis, binders)
                    : null;
                // The subject's declared TypeRef, where the subject is a bare
                // identifier the root typed: what a `Some(x)` payload is read
                // from, since the name-keyed scope holds only `Option`.
                // Any other subject, such as the call `xs.min(f)`, is typed
                // by the binder, so `Some(e)` over it types `e` as well.
                var subjectType = subjectVar is not null
                    ? types.TryGetValue(subjectVar, out var declaredSubject) ? declaredSubject : null
                    : ExpressionTypes.Read(m.Subject, scope, types, null, analysis, binders)?.Type;
                var prior = new List<(AstNode Pattern, AstNode? Guard)>();
                foreach (var arm in m.Arms)
                {
                    var armScope = ExpressionTypes.ExtendWithArmBindings(
                        m, arm, scope, analysis, subjectOwner, subjectType, subjectUnion);
                    var armTypes = ExtendTypes(
                        types, ExpressionTypes.ArmBoundNames(m, arm),
                        ExpressionTypes.ArmBindingTypeRefs(m, arm, subjectType, subjectOwner, analysis, subjectUnion));
                    var narrowed = guards;
                    var armBound = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var bound in ExpressionTypes.ArmBoundNames(m, arm)) armBound.Add(bound);
                    // The pattern binds these names whether or not their payload
                    // type resolved into `armScope` above.
                    if (binders is not null)
                        foreach (var bound in armBound) binders.Add(bound);
                    // Each payload binder rebinds its name, so drop every guard
                    // and let keyed OR rooted at it — a nested binding aliased to
                    // an outer value must not carry over across the rebind.
                    var armLets = lets;
                    var armInitializers = bindingInitializers;
                    foreach (var bound in armBound)
                    {
                        narrowed = DropShadowed(narrowed, bound);
                        armLets = DropLet(armLets, bound);
                        armInitializers = DropInitializer(armInitializers, bound);
                    }
                    // If this arm's payload binder REUSES the subject name
                    // (`match x { Bumped(x) => … }`), then inside this arm
                    // `subjectVar` denotes the PAYLOAD binding, not the match
                    // subject — so the subject-pattern exclusions below no longer
                    // refer to the subject and must NOT be carried. Later
                    // NON-shadowing arms still exclude this arm's pattern against
                    // the outer subject (the `prior` list is appended
                    // unconditionally below).
                    var subjectShadowed = subjectVar is not null && armBound.Contains(subjectVar);
                    // The arm's pattern and the earlier arms' exclusions are
                    // recorded only over a bare subject the arm does not
                    // rebind, and a guard the arm's binders shadow is dropped.
                    var armUnrecorded = unrecorded || subjectVar is null || subjectShadowed
                        || narrowed.Count != guards.Count;
                    if (subjectVar is not null && !subjectShadowed)
                    {
                        // First-match: this arm runs only when no earlier arm
                        // matched, and when the subject matches this arm's
                        // pattern. An UNGUARDED prior arm fully excludes its
                        // pattern (`¬pattern`); a GUARDED prior arm excludes only
                        // the slice where BOTH its pattern and its guard held
                        // (`¬(pattern ∧ guard)`) — the weaker, sound exclusion.
                        var armGuards = new List<PathGuard>(narrowed.Count + prior.Count + 1);
                        armGuards.AddRange(narrowed);
                        foreach (var (pp, pg) in prior)
                            armGuards.Add(new PathGuard(pp, Negated: true, subjectVar, CompanionGuard: pg));
                        armGuards.Add(new PathGuard(arm.Pattern, Negated: false, subjectVar));
                        narrowed = armGuards;
                    }
                    // The `when` guard is evaluated under the pattern +
                    // exclusions (never carried over itself); the body
                    // additionally carries the guard.
                    var armInScope = Extend(inScope, armBound);
                    if (arm.Guard is not null) Visit(arm.Guard, armScope, armTypes, armLets, armInitializers, sites, analysis, narrowed, select, binders, armInScope, untypedCallbacks, armUnrecorded);
                    var bodyGuards = arm.Guard is not null
                        ? Append(narrowed, new PathGuard(arm.Guard, Negated: false))
                        : narrowed;
                    Visit(arm.Body, armScope, armTypes, armLets, armInitializers, sites, analysis, bodyGuards, select, binders, armInScope, untypedCallbacks, armUnrecorded);
                    if (subjectVar is not null)
                        prior.Add((arm.Pattern, arm.Guard));
                }
                break;
            }
            case BinaryExpr be:
                Visit(be.Left, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                // The right side of a short-circuit runs only where the left
                // decided it must, a condition no guard records.
                Visit(be.Right, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks,
                    unrecorded || be.Operator is "&&" or "||");
                break;
            case UnaryExpr u: Visit(u.Operand, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded); break;
            case CallExpr c:
            {
                Visit(c.Target, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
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
                        Visit(argument, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                }
                break;
            }
            case MemberAccessExpr ma: Visit(ma.Object, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded); break;
            case IndexExpr ix:
                Visit(ix.Collection, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                Visit(ix.Index, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            case WithExpr we:
                Visit(we.Base, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                foreach (var asn in we.Assignments) Visit(asn, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            case FieldAssignment fa:
                // Parity with `AstWalk.Children`, which
                // `BindingWalkConvergenceTests` pins over every lowered edge.
                // The parser admits four literal kinds as a key (#729), and
                // each one parses to a bare `LiteralExpr`.
                if (fa.Key is not null) Visit(fa.Key, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                Visit(fa.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            case IndexedFieldAssignment ifa:
                foreach (var seg in ifa.Segments)
                    if (seg.Index is not null) Visit(seg.Index, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                Visit(ifa.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            case ConstructExpr ce:
                foreach (var asn in ce.Assignments) Visit(asn, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            case BindingPattern bp:
                // `Case name` in a row pattern (#1241, D16): the case is the
                // pattern; the name is a binder, never a reference.
                Visit(bp.Case, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            case SomeExpr se: Visit(se.Value, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded); break;
            case ListExpr le:
                foreach (var e in le.Elements) Visit(e, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            case LambdaExpr la:
            {
                VisitLambda(la, Array.Empty<TypeRef?>(), scope, types, lets, bindingInitializers, sites, analysis,
                    guards, select, binders, inScope, untypedCallbacks, unrecorded);
                break;
            }
            case RoundedExpr rounded:
                Visit(rounded.Operand, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                // The `by <increment>` grid is lowered by
                // `ExpressionEmitter.EmitRounded`, so it is emitted code
                // and must be walked — even though the parser currently admits
                // only a numeric literal there.
                if (rounded.Increment is not null)
                    Visit(rounded.Increment, scope, types, lets, bindingInitializers, sites, analysis, guards, select, binders, inScope, untypedCallbacks, unrecorded);
                break;
        }
    }

    /// <summary>Whether a statement block always leaves its enclosing body:
    /// a <c>return</c> or <c>reject</c> among its statements, or an <c>if</c>
    /// both of whose sides always leave. A statement after an exit is dead, so
    /// an exit anywhere in the list counts. An exit inside a lambda, a
    /// <c>match</c> arm or another expression is not read.</summary>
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
        // The parameter's type is the CALL's to supply, and this one did not.
        // Recorded here and nowhere else, so the set holds callback parameters
        // and only those. A name that IS typed is removed rather than left
        // behind, because a typed parameter shadowing an untyped outer one is
        // typed at this position.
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
                innerGuards, select, binders, innerScope, innerUntyped, innerUnrecorded);
        }
    }

    // The declared-TypeRef map under a pattern: every name the pattern binds
    // loses the outer declaration's TypeRef (a rebind), and takes the TypeRef
    // the pattern reaches by walking the subject's declared type where there
    // is one. Copy-on-write, so siblings never inherit each other's bindings;
    // returns the original map when the pattern binds nothing.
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

    // Extend the per-site binder set, producing a new set. Each arm, row and
    // lambda body gets its own, so siblings never inherit each other's
    // bindings. Returns the original set when nothing is added.
    private static ISet<string> Extend(ISet<string> inScope, IReadOnlyCollection<string> added)
    {
        if (added.Count == 0) return inScope;
        var next = new HashSet<string>(inScope, StringComparer.Ordinal);
        foreach (var name in added) next.Add(name);
        return next;
    }

    // The mirror of Extend: a name this scope RE-binds with a type leaves the
    // untyped-callback set, so an inner typed parameter is not read as its
    // outer namesake. Returns the original set when the name is not in it.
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

    // Append a guard, producing a new list (each branch/scope gets its own so
    // siblings never inherit each other's predicates).
    private static List<PathGuard> Append(IReadOnlyList<PathGuard> guards, PathGuard g)
    {
        var next = new List<PathGuard>(guards.Count + 1);
        next.AddRange(guards);
        next.Add(g);
        return next;
    }

    // Drop every let binding invalidated by rebinding <paramref name="name"/>:
    // one KEYED by it (that name is being shadowed) or whose INITIALIZER
    // references it (the value the initializer named was just rebound, so the
    // stored defining equation no longer holds for the new binding). Returns
    // the original map when nothing is dropped (no allocation).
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

    // Drop every active guard whose free variables include a name that has
    // just been RE-BOUND (a shadowing let / lambda param / match-arm payload):
    // the guard's name no longer denotes the same binding as a later
    // same-named use, so carrying it would be a false narrowing. Returns the
    // original list when nothing is dropped (no allocation).
    private static IReadOnlyList<PathGuard> DropShadowed(IReadOnlyList<PathGuard> guards, string boundName)
    {
        if (guards.Count == 0) return guards;
        List<PathGuard>? kept = null;
        for (var i = 0; i < guards.Count; i++)
        {
            // A row-patterns exclusion references the name iff one of its
            // columns IS that variable; a boolean guard references it via its
            // free identifiers; a subject-pattern guard references it iff it IS
            // the subject var — or, for a composite exclusion, its companion.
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
