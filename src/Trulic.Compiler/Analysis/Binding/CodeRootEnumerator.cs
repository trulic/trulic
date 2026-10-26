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
    /// <summary>
    /// A projection's <c>init</c> block.
    /// <para>
    /// THE ONE STATEMENT OF WHAT <c>init</c> BINDS. <c>init</c> is the identity
    /// element of the fold: it PRODUCES the first state, so the implicit
    /// <c>state</c> accumulator does not exist there and the block binds nothing
    /// (#619). A reference to <c>state</c> there is refused with TRULIC2002, and
    /// a name the author writes inside the block — a <c>match</c> arm's payload
    /// binding, a lambda parameter — owns the spelling and keeps working.
    /// <c>probes/619-state-in-init</c> records the CS0103 the bound name emitted,
    /// and <c>probes/619-state-outside-init</c> pins the positions that keep it.
    /// Every other owner of this rule cites this member rather than restating
    /// it; <c>docs/language-reference.md</c> §3.14 is the reader-facing half.
    /// </para>
    /// </summary>
    ProjectionInit,
    /// <summary>A projection <c>when</c> handler's body.</summary>
    ProjectionHandler,
}

/// <summary>
/// A lowered code position that can host executable expressions, paired with
/// the value scope visible there (binding name → declared type), the short
/// context name used in messages, the target FQN, and the ENTRY PRECONDITIONS
/// that gate the root at runtime (carried as initial
/// <see cref="PathGuard"/>s). <see cref="SyntacticExhaustiveness"/> records
/// whether the compiler's syntactic tier (<c>SemanticAnalyzer</c> Phase 6 →
/// <c>TransitionAnalyzer.CheckTableExhaustiveness</c>) already runs boolean
/// exhaustiveness on this root; it does for function / projection / shape /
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
    string? EntryScope = null);

/// <summary>
/// Enumerates every code root a module's declarations lower — function bodies
/// and <c>check</c> clauses, shape / entity declaration checks and transition
/// arrows (checks, target payloads, <c>with</c>-updates), refined-alias
/// checks, and projection <c>init</c> / handler bodies — with the entry
/// preconditions the EMITTED code enforces at each. Whether earlier checks
/// gate a later one depends on the owner's runtime semantics:
/// <list type="bullet">
///   <item><b>SEQUENCED</b> (function <c>Create</c>/body, type-alias
///   <c>Create</c>, transition arrows) — the emitted validator SHORT-CIRCUITS
///   (<c>if (!check_i) return/throw</c>), so check_i is evaluated only under
///   "checks 1..i-1 passed", its rejects payload under "(1..i-1 passed) ∧
///   ¬check_i", and a function body / arrow target+updates under ALL checks
///   passed (FunctionEmitter / TypeEmitter / transition emit).</item>
///   <item><b>INDEPENDENT</b> (shape / entity <c>Validate</c>) — the emitted
///   validator evaluates EVERY check for ALL inputs and accumulates errors
///   (ShapeEmitter / EntityEmitter), so a later invariant ranges over the FULL
///   declared domain — sequencing it would mask a gap for inputs failing an
///   earlier invariant. Its rejects payload still runs only when THIS check
///   failed (¬check_i).</item>
/// </list>
/// </summary>
internal static class CodeRootEnumerator
{
    public static IEnumerable<CodeRoot> Enumerate(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
            foreach (var root in Enumerate(module, decl))
                yield return root;
    }

    /// <summary>
    /// The roots of ONE declaration. A consumer whose rule is about a kind of
    /// declaration asks with that declaration, so the answer is keyed on the
    /// node rather than on its <see cref="CodeRoot.TargetFqn"/> — a shape, an
    /// entity and a refined alias each share a namespace with nothing, so any
    /// of them may carry a function's name. A projection may not: it takes the
    /// function namespace, and a same-named function is <c>TRULIC2003</c>.
    /// </summary>
    public static IEnumerable<CodeRoot> Enumerate(ModuleDecl module, AstNode decl)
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
                foreach (var root in ShapeRoots(module, shape.Name, shape.Fields, shape.Checks, shape.Transitions))
                    yield return root;
                break;
            case EntityDecl entity:
                foreach (var root in ShapeRoots(module, entity.Name, entity.Fields, entity.Checks, entity.Transitions))
                    yield return root;
                break;
            case UnionDecl { Transitions: { } unionTransitions } union:
                // A union block's arrows bind no fields: the state is the value.
                foreach (var root in TransitionRoots(module, union.Name, [], unionTransitions))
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
                // A refined alias's `Create` short-circuits on the first failing
                // check, so its checks sequence (like a function's).
                foreach (var root in CheckRoots(alias.Checks, scope, alias.Name, $"{module.Name}.{alias.Name}",
                    syntactic: false, sequenced: true, types))
                    yield return root;
                break;
            }
            case ProjectionDecl proj:
            {
                var target = $"{module.Name}.{proj.Name}";
                // The init block binds nothing; `CodeRootKind.ProjectionInit`
                // states why.
                var initScope = new Dictionary<string, string>(System.StringComparer.Ordinal);
                // A projection `init` block and its `when` handlers have no `check`
                // preconditions — a handler runs on its event (the binding is the
                // precondition, carried in scope), init runs unconditionally — so
                // no entry guards to carry.
                yield return new CodeRoot(proj.InitBlock, initScope, proj.Name, target, SyntacticExhaustiveness: true,
                    InitialGuards: EmptyGuards, CodeRootKind.ProjectionInit);
                foreach (var handler in proj.Handlers)
                {
                    // A handler folds the accumulator forward, so `state` binds
                    // here and is typed by the projection.
                    // Type the event binding OWNER-QUALIFIED (`Union.Variants.Variant`)
                    // so `evt.Amount` resolves via the owner-keyed variant index —
                    // otherwise a same-named variant in another visible union
                    // poisons the bare name and the payload un-types.
                    var scope = new Dictionary<string, string>(System.StringComparer.Ordinal)
                    {
                        ["state"] = proj.Name,
                        [handler.BindingName] = $"{proj.EventUnion.Name}.Variants.{handler.EventVariantName}",
                    };
                    yield return new CodeRoot(handler.Body, scope, proj.Name, target, SyntacticExhaustiveness: true,
                        InitialGuards: EmptyGuards, CodeRootKind.ProjectionHandler);
                }
                break;
            }
        }
    }

    private static IEnumerable<CodeRoot> ShapeRoots(
        ModuleDecl module, string name, IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks, TransitionsBlock? transitions)
    {
        var target = $"{module.Name}.{name}";
        var fieldScope = FieldScope(fields);
        var fieldTypes = FieldTypes(fields);
        // A shape/entity's `Validate` evaluates EVERY invariant independently for
        // all inputs (accumulates errors), so its decl checks do NOT sequence —
        // sequencing them would mask a result for inputs failing an earlier
        // invariant.
        foreach (var root in CheckRoots(checks, fieldScope, name, target, syntactic: true, sequenced: false, fieldTypes))
            yield return root;

        if (transitions is not null)
            foreach (var root in TransitionRoots(module, name, fields, transitions))
                yield return root;
    }

    public static IEnumerable<CodeRoot> TransitionRoots(
        ModuleDecl module, string name, IReadOnlyList<FieldDecl> fields, TransitionsBlock transitions)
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
                // Owner-qualified, as a projection handler's binding was, so
                // a same-named variant of another union cannot take it.
                scope[binding] = $"{group.Union.Name}.Variants.{entry.Name}";
                types.Remove(binding);
            }
            foreach (var arrow in entry.Arrows)
            {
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
                    ? EarlierGuardsFailed(entry, arrow)
                    : EarlierFactGuardsFailed(group, entry, arrow);
                var arrowPassed = new List<PathGuard>(excluded);
                if (arrow.Guard is { } guard)
                {
                    yield return new CodeRoot(guard, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(excluded), CodeRootKind.TransitionGuard, types);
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
                        check.Label, copy, entryScope);
                    var rej = new List<PathGuard>(arrowPassed) { new PathGuard(check.Condition, Negated: true) };
                    yield return new CodeRoot(check.RejectsExpr, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: rej, CodeRootKind.RejectionPayload, types, Copy: copy, EntryScope: entryScope);
                    arrowPassed.Add(new PathGuard(check.Condition, Negated: false));
                }
                // The target new-state is a postfix expression (ParseTransitionTarget),
                // so a payload-carrying target (`Active => Closed(table (amount) {…})`)
                // lowers executable code in the payload — root it so it is analyzed,
                // not silently shipped.
                // An inherited arrow's target is the union's root (#744, Q5).
                if (!arrow.Inherited && arrow.TargetVariant is { } targetVariant)
                    yield return new CodeRoot(targetVariant, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.TransitionTarget, types);
                foreach (var update in arrow.WithUpdates)
                    yield return new CodeRoot(update.Value, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(arrowPassed), CodeRootKind.TransitionWithUpdate, types, Copy: copy, EntryScope: entryScope);
            }
            // `otherwise rejects E.Member` (#744) runs when a listed source
            // matched and no arrow of its chain fired.
            if (entry.OtherwiseRejects is { } otherwise)
                yield return new CodeRoot(otherwise, scope, name, target, SyntacticExhaustiveness: false,
                    InitialGuards: FallthroughGuards(entry), CodeRootKind.RejectionPayload, types);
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
    private static List<PathGuard> EarlierGuardsFailed(TransitionEntry entry, TransitionArrow arrow)
    {
        List<AstNode>? shared = null;
        foreach (var source in TransitionChains.SourcesOf(arrow))
        {
            if (TransitionChains.ArmShadowed(entry, arrow, source))
                continue;
            var above = TransitionChains.Chain(entry, source)
                .TakeWhile(earlier => !ReferenceEquals(earlier, arrow))
                .Select(earlier => earlier.Guard!)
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
        HandlesGroup group, TransitionEntry fact, TransitionArrow arrow)
    {
        var guards = new List<PathGuard>();
        foreach (var (_, earlier) in TransitionFacts.ArrowsOf(group, fact.Name))
        {
            if (ReferenceEquals(earlier, arrow))
                break;
            var leavesEvery = earlier.FromAny
                || !arrow.FromAny && arrow.SourceVariants.All(source => earlier.SourceVariants.Contains(source));
            if (earlier.Guard is { } guard && leavesEvery)
                guards.Add(new PathGuard(guard, Negated: true));
        }
        return guards;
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
    private static List<PathGuard> FallthroughGuards(TransitionEntry entry)
    {
        List<AstNode>? shared = null;
        foreach (var source in TransitionChains.OpenSources(entry))
        {
            var chain = TransitionChains.Chain(entry, source).Select(arrow => arrow.Guard!).ToList();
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
        IReadOnlyDictionary<string, TypeRef>? types = null)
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
                CodeRootKind.RejectionPayload, types);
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
