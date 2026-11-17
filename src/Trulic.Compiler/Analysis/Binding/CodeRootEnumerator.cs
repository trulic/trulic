using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The lowered POSITION a <see cref="CodeRoot"/> occupies in its declaration.
/// Most consumers are position-agnostic (a VC is a VC wherever its root sits);
/// the kind exists for the ones whose semantics are position-dependent — the
/// mutation generator substitutes rejection kinds only at a
/// <see cref="RejectionPayload"/> root — so they read the position from the
/// owner instead of re-deriving it from declaration shape.
/// </summary>
internal enum CodeRootKind
{
    /// <summary>A function's body block.</summary>
    FunctionBody,
    /// <summary>A <c>check</c> clause's condition, on any check surface.</summary>
    CheckCondition,
    /// <summary>A <c>check</c> clause's <c>rejects</c> error expression.</summary>
    RejectionPayload,
    /// <summary>A transition arrow's target new-state expression.</summary>
    TransitionTarget,
    /// <summary>A transition arrow's <c>with</c>-update value.</summary>
    TransitionWithUpdate,
    /// <summary>A transition arrow's <c>when</c> guard (#744): a Boolean
    /// condition that decides whether the arrow is taken.</summary>
    TransitionGuard,
    /// <summary>A field value of a block's <c>init { … }</c> record (#744):
    /// the first value, built from nothing, so no field of the record and no
    /// state is in scope.</summary>
    TransitionInit,
}

/// <summary>
/// A lowered code position that can host executable expressions, paired with
/// the value scope visible there (binding name → declared type), the short
/// context name used in messages, the target FQN, and the ENTRY PRECONDITIONS
/// that gate the root at runtime (carried as initial
/// <see cref="PathGuard"/>s). <see cref="SyntacticExhaustiveness"/> records
/// whether the compiler's syntactic tier (<c>SemanticAnalyzer</c> Phase 6 →
/// <c>TransitionAnalyzer.CheckTableExhaustiveness</c>) already runs boolean
/// exhaustiveness on this root; it does for function / shape /
/// entity roots, but NOT for alias-check or transition roots.
/// <see cref="Kind"/> records the root's POSITION in its declaration.
/// <see cref="CheckLabel"/> carries the author label when that position is a
/// <see cref="CodeRootKind.CheckCondition"/>. <see cref="Copy"/> marks a
/// decorating block's clause on an arrow after the first it stands on
/// (<see cref="TransitionArrow.ClauseCopy"/>, #744 Q5) where it reads the same
/// scope and entry preconditions as the clause as written: it owes nothing
/// the written one does not, so an obligation is generated for it once. A
/// copy that reads a name of the clause at another type is its own
/// obligation, and <see cref="EntryScope"/> names it apart: the host, then
/// its overload's <see cref="TransitionChains.OverloadName"/>, the key the
/// chain VCs and the coverage matrix file an overload under. Null elsewhere,
/// where an obligation is named by <see cref="ContextName"/>.
/// </summary>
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
    /// <summary>The names at this root that read a field of the record a
    /// transition runs on (#744): the host's fields that no parameter,
    /// capability, binding or binder of the arrow shadows. Null where the
    /// root is no transition's, or its host has no fields.</summary>
    public HashSet<string>? HostFields { get; init; }
}

/// <summary>
/// Enumerates every code root a module's declarations lower — function bodies
/// and <c>check</c> clauses, shape / entity declaration checks and transition
/// arrows and facts (guards, checks, target payloads, <c>with</c>-updates,
/// the record seed), and refined-alias checks — with the entry
/// preconditions the EMITTED code enforces at each. Whether earlier checks
/// gate a later one depends on the owner's runtime semantics:
/// <list type="bullet">
///   <item><b>SEQUENCED</b> (function <c>Create</c>/body, type-alias
///   <c>Create</c>, transition arrows) — the emitted validator SHORT-CIRCUITS
///   (<c>if (!check_i) return/throw</c>), so check_i is evaluated only under
///   "checks 1..i-1 passed", its rejects payload under "(1..i-1 passed) ∧
///   ¬check_i", and a function body / arrow target+updates under ALL checks
///   passed (FunctionEmitter / TypeEmitter / transition emit).</item>
///   <item><b>INDEPENDENT</b> (shape / entity parsers and the alias parser
///   route) — availability and draft gates decide which checks run. An
///   earlier failure does not constrain a later check's entry domain.</item>
/// </list>
/// </summary>
internal static class CodeRootEnumerator
{
    /// <summary>
    /// Every root of <paramref name="module"/>. <paramref name="modules"/> is
    /// the module set its analysis was built over
    /// (<see cref="ModuleAnalysis.BuiltOver"/>): a transition pattern may
    /// match a union, or a type case's record, that the module imports, and
    /// its binders are typed by those declarations (#744; Codex 4405054657).
    /// Without it only the module's own declarations answer.
    /// <paramref name="boundaryParser"/> selects the accumulating parser's
    /// entry guards; the default selects conversion and body entry guards.
    /// </summary>
    public static IEnumerable<CodeRoot> Enumerate(ModuleDecl module, IReadOnlyList<ModuleDecl>? modules = null, bool boundaryParser = false)
    {
        foreach (var decl in module.Declarations)
            foreach (var root in Enumerate(module, decl, modules, boundaryParser))
                yield return root;
    }

    /// <summary>
    /// The roots of ONE declaration. A consumer whose rule is about a kind of
    /// declaration asks with that declaration, so the answer is keyed on the
    /// node rather than on its <see cref="CodeRoot.TargetFqn"/> — a shape, an
    /// entity and a refined alias each share a namespace with nothing, so any
    /// of them may carry a function's name.
    /// </summary>
    public static IEnumerable<CodeRoot> Enumerate(ModuleDecl module, AstNode decl, IReadOnlyList<ModuleDecl>? modules = null, bool boundaryParser = false)
    {
        switch (decl)
        {
            case FunctionDecl fn:
            {
                var scope = ParamScope(fn.Params);
                var types = ParamTypes(fn.Params);
                AddCapabilities(fn.Capabilities, scope, types);
                var target = $"{module.Name}.{fn.Name}";
                // A function's `check` preconditions gate its body: the body runs
                // only when every check passed, so expression semantics under the
                // checks aren't a false result over the excluded domain.
                if (fn.Body is not null)
                    yield return new CodeRoot(fn.Body, scope, fn.Name, target, SyntacticExhaustiveness: true,
                        InitialGuards: AllChecksPassed(fn.Checks), CodeRootKind.FunctionBody, types);
                // A function's emitted validator short-circuits on the first
                // failing check, so its checks sequence.
                foreach (var root in CheckRoots(fn.Checks, scope, fn.Name, target, syntactic: true, sequenced: true, types))
                    yield return root;
                break;
            }
            case ShapeDecl shape:
                foreach (var root in ShapeRoots(module, shape.Name, shape.Fields, shape.Checks, shape.Transitions, modules))
                    yield return root;
                break;
            case EntityDecl entity:
                foreach (var root in ShapeRoots(module, entity.Name, entity.Fields, entity.Checks, entity.Transitions, modules))
                    yield return root;
                break;
            case UnionDecl { Transitions: { } unionTransitions } union:
                // A union block's arrows bind no fields: the state is the value.
                foreach (var root in TransitionRoots(module, union.Name, [], unionTransitions, modules))
                    yield return root;
                break;
            case TypeAliasDecl alias:
            {
                // A refined alias's check ranges over `value`, typed by the base.
                // The syntactic tier does NOT run table exhaustiveness on alias
                // checks, so the verification tier owns boolean coverage there.
                var scope = new Dictionary<string, string>(System.StringComparer.Ordinal)
                {
                    ["value"] = alias.BaseType.Name,
                };
                var types = new Dictionary<string, TypeRef>(System.StringComparer.Ordinal)
                {
                    ["value"] = alias.BaseType,
                };
                // Creation short-circuits; the accumulating boundary parser
                // evaluates later clauses even after a failure.
                foreach (var root in CheckRoots(alias.Checks, scope, alias.Name, $"{module.Name}.{alias.Name}",
                    syntactic: false, sequenced: !boundaryParser, types))
                    yield return root;
                break;
            }
        }
    }

    private static IEnumerable<CodeRoot> ShapeRoots(
        ModuleDecl module, string name, IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks, TransitionsBlock? transitions, IReadOnlyList<ModuleDecl>? modules)
    {
        var target = $"{module.Name}.{name}";
        var fieldScope = FieldScope(fields);
        var fieldTypes = FieldTypes(fields);
        // A shape/entity's parser evaluates EVERY available check independently for
        // all inputs (accumulates errors), so its decl checks do NOT sequence —
        // sequencing them would mask a result for inputs failing an earlier
        // invariant.
        // A check's rejection names its record's fields as the fields they
        // are, so a head the binder reads as one is a value (D38).
        foreach (var root in CheckRoots(checks, fieldScope, name, target, syntactic: true, sequenced: false, fieldTypes,
                     hostFields: new HashSet<string>(fields.Select(f => f.Name), StringComparer.Ordinal)))
            yield return root;

        if (transitions is not null)
            foreach (var root in TransitionRoots(module, name, fields, transitions, modules))
                yield return root;
    }

    public static IEnumerable<CodeRoot> TransitionRoots(
        ModuleDecl module, string name, IReadOnlyList<FieldDecl> fields, TransitionsBlock transitions,
        IReadOnlyList<ModuleDecl>? modules = null)
    {
        var target = $"{module.Name}.{name}";
        var fieldScope = FieldScope(fields);
        var fieldTypes = FieldTypes(fields);

        // The record seed (#744) is built before any state exists.
        if (transitions.InitRecord is { } record)
            foreach (var assignment in record)
                yield return new CodeRoot(assignment.Value, new Dictionary<string, string>(System.StringComparer.Ordinal),
                    name, target, SyntacticExhaustiveness: false, InitialGuards: new List<PathGuard>(),
                    CodeRootKind.TransitionInit);

        // Transition arrows lower expression roots (guard/rejection checks and
        // `with`-update values) that the syntactic tier never runs table
        // exhaustiveness on. The scope adds the transition entry's params to the
        // fields; a fact's scope adds its binding, typed by its variant, and
        // no capability (#744).
        // The scope each decorating clause is written in, by transition name
        // (#744, Q5). The clause reads names of that scope only, so a copy on
        // another overload that gives each of them the same type reads it the
        // same; one that types any of them otherwise is its own obligation.
        var writtenScopes = new Dictionary<string, Dictionary<string, TypeRef>>(System.StringComparer.Ordinal);
        // The block's state union, which an arrow's source patterns match
        // (#744, #1241 D16): the union a union's block governs, or the
        // governed field's.
        var stateUnion = transitions.TargetField is { } governed
            ? fields.FirstOrDefault(field => field.Name == governed)?.Type
            : transitions.WholeRecord ? null : TypeRef.Simple(name, transitions.Location);
        // The union a pattern matches, read through the variant-domain owner
        // (#613), and a type case's record: the module's own, or one it
        // imports from the module set its analysis was built over (Codex
        // 4405054657), so an imported case's payload binder is typed by its
        // field.
        var unionNamed = TransitionFacts.UnionsIn(module, modules ?? []);
        var fieldsOf = TransitionFacts.RecordFieldsIn(module, modules ?? []);
        var paths = new BinderPathContext(unionNamed, fieldsOf, stateUnion);
        var inputs = transitions.Entries.Select(entry => (Entry: entry, Group: (HandlesGroup?)null))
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
                // The value its case holds (TransitionPatterns.HeldBy; Codex
                // 4405584912): a type case's value by its type, so the
                // type's checks hold of it; an inline case owner-qualified,
                // so a same-named variant of another union cannot take it.
                var (heldName, held) = TransitionPatterns.HeldBy(
                    group.Union.Name, unionNamed(group.Union.Name), entry.Name, group.Union);
                scope[binding] = heldName;
                types.Remove(binding);
                if (held is not null) types[binding] = held;
            }
            var entryScope0 = scope;
            var entryTypes0 = types;
            // The host's fields an entry's names leave readable (#744): a
            // parameter, a capability or a fact's binding of a field's name
            // is that name, not the field.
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
                // The names the fact's head and the arrow's source bind (#744,
                // #1241 D16) are in scope on this arrow alone.
                scope = entryScope0;
                types = entryTypes0;
                hostFields = entryFields;
                if (TransitionPatterns.ArrowScope(entry.HeadPattern, group, arrow.SourcePatterns, stateUnion, unionNamed, fieldsOf) is { Count: > 0 } bound)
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
                // The arrows of one overload share its scope, so a copy past
                // its first arrow reads the clause as that arrow does.
                var copy = arrow.ClauseCopy
                    && (!ReferenceEquals(arrow, entry.Arrows[0])
                        || (writtenScopes.TryGetValue(entry.Name, out var written)
                            && written.All(name => types.TryGetValue(name.Key, out var type)
                                && type.Format() == name.Value.Format())));
                var entryScope = arrow.ClauseCopy && !copy ? $"{name}.{TransitionChains.OverloadName(transitions, entry)}" : null;
                // A chain is read top down (#744): an arrow runs only where no
                // earlier arrow of its source's chain fired, so all of it reads
                // under the earlier guards' negations. Its `when` guard runs
                // first; everything else on the arrow runs only once it held.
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
                // The arrow's own `check`s sequence like a function's: check_i is
                // evaluated under earlier checks passed; its rejects payload under
                // (earlier passed ∧ ¬check_i); and the TARGET payload + with-updates
                // run only when EVERY arrow check passed (the transition succeeds).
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
                // The target new-state is a postfix expression (ParseTransitionTarget),
                // so a payload-carrying target (`Active => Closed(table (amount) {…})`)
                // lowers executable code in the payload — root it so it is analyzed,
                // not silently shipped.
                // An inherited arrow's target is the union's root (#744, Q5).
                if (!arrow.Inherited && arrow.TargetVariant is { } targetVariant)
                    yield return new CodeRoot(targetVariant, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.TransitionTarget, types) { HostFields = hostFields };
                foreach (var update in arrow.WithUpdates)
                    yield return new CodeRoot(update.Value, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.TransitionWithUpdate, types, Copy: copy, EntryScope: entryScope) { HostFields = hostFields };
            }
            scope = entryScope0;
            types = entryTypes0;
            // `otherwise rejects E.Member` (#744) runs when a listed source
            // matched and no arrow of its chain fired.
            if (entry.OtherwiseRejects is { } otherwise)
                yield return new CodeRoot(otherwise, scope, name, target, SyntacticExhaustiveness: false,
                    InitialGuards: FallthroughGuards(entry, paths), CodeRootKind.RejectionPayload, types) { HostFields = entryFields };
        }
    }

    /// <summary>
    /// The guards that failed wherever <paramref name="arrow"/> runs: for each
    /// source whose chain reaches it, the guards of the arrows above it in
    /// that chain, kept only where every such source's chain has them. The
    /// condition is the disjunction over the sources, and a path guard is a
    /// conjunction, so the shared ones are what it can state; for an arrow of
    /// one source they are exact. A source an earlier unguarded arrow takes
    /// never reaches it and adds nothing.
    /// </summary>
    private static List<PathGuard> EarlierGuardsFailed(
        TransitionEntry entry, TransitionArrow arrow, BinderPathContext paths)
    {
        List<AstNode>? shared = null;
        foreach (var source in TransitionChains.SourcesOf(arrow))
        {
            if (TransitionChains.ArmShadowed(entry, arrow, source))
                continue;
            // Each arrow's source pattern names the state's payload its own
            // way, so an earlier guard is read through this arrow's names.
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

    /// <summary>
    /// The guards that failed wherever a fact's <paramref name="arrow"/> runs
    /// (#744, PR 4). A variant's arrows are read top down across every member
    /// that names it, so an earlier arrow of any of those members counts when
    /// it leaves every state this arrow leaves: a <c>_</c> arrow, or one that
    /// lists each of this arrow's states. An earlier arrow from fewer states
    /// guards nothing here, since this arrow also runs from the others.
    /// </summary>
    private static List<PathGuard> EarlierFactGuardsFailed(
        HandlesGroup group, TransitionEntry fact, TransitionArrow arrow, BinderPathContext paths)
    {
        // Each member's names are its own (Codex 4397704914 on d6450973): an
        // earlier member's guard is read through this arrow's names, by the
        // path into the fact or the state each names, and is left out where a
        // name it reads has no counterpart here. A source list binds a name
        // from each state it leaves (recheck R6 of 93137292), so the guard is
        // read state by state and kept where every state keeps it, as a
        // command's chain is (EarlierGuardsFailed).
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

    /// <summary>
    /// What a guard of one arrow says, read on another (#744; Codex
    /// 4397704914 on d6450973). Each binds its own names, so the earlier
    /// guard's names are mapped to the paths they read and back to the names
    /// this arrow gives those paths.
    /// </summary>
    private sealed record BinderPathContext(
        System.Func<string, UnionDecl?> UnionNamed,
        System.Func<string, IReadOnlyList<FieldDecl>?> FieldsOf,
        TypeRef? StateUnion)
    {
        /// <summary>The path each name a pattern binds on
        /// <paramref name="arrow"/> reads: the fact's head into the fact, and
        /// its source for <paramref name="source"/> (each source when null)
        /// into the state. A name given two paths has none.</summary>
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

    /// <summary>
    /// The guards of <paramref name="shared"/> that <paramref name="chain"/>
    /// also writes, compared by what they say (LogicHasher.NormalForm), not by
    /// node: two chains that each write `when go` exclude the same condition.
    /// Every guard of one transition is read in that transition's scope (its
    /// parameters over the host's fields), so the same normal form names the
    /// same values.
    /// </summary>
    private static List<AstNode> SharedGuards(List<AstNode> shared, List<AstNode> chain)
    {
        var written = new HashSet<string>(chain.Select(LogicHasher.NormalForm), System.StringComparer.Ordinal);
        return shared.Where(guard => written.Contains(LogicHasher.NormalForm(guard))).ToList();
    }

    /// <summary>The guards that failed wherever the transition falls through
    /// to its <c>otherwise</c>: every guard of an open source's chain, kept
    /// only where every open source's chain has it.</summary>
    private static List<PathGuard> FallthroughGuards(TransitionEntry entry, BinderPathContext paths)
    {
        List<AstNode>? shared = null;
        var none = new Dictionary<string, string?>(System.StringComparer.Ordinal);
        foreach (var source in TransitionChains.OpenSources(entry))
        {
            // `otherwise` sees no arrow's names, so a guard that reads one
            // says nothing there.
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

    // The "every check passed" precondition of a function body: the conjunction
    // of all the function's check conditions, as initial path guards.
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

    /// <summary>
    /// The same names with their declared <see cref="TypeRef"/>s, which the
    /// scope's NAME cannot carry: an `Option&lt;Uuid&gt;` is `Option` there,
    /// and a `Some(x)` payload is typed from the argument alone.
    /// </summary>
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
}
