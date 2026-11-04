using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Coverage;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The per-run indexes that decide, for each variant, which baseline verify
/// rows are entitled to judge it (oracle closure, ADR-0019) and which of
/// those actually reach the edited site (coverage pre-filter). Built once
/// per run, eagerly, so every query is a read over immutable state — the
/// variant loop is parallel.
/// <para>
/// All reachability is CONSUMED from the binder's owners, never re-derived:
/// row expressions come from <see cref="ExpressionRootEnumerator.RootsOf"/>,
/// referenced names from <see cref="FreeIdentifiers"/>, and the
/// declaration-reference edges from <see cref="LogicHasher.BuildReferenceGraph"/>
/// — the same name-reference closure the proof cache keys on. The closure is
/// over-approximate by construction (a coincidental simple-name match adds an
/// edge), which errs in the safe direction on both axes: entanglement
/// disqualifies MORE rows (an honest smaller oracle, never a tautological
/// judge) and subject-reach marks MORE rows covering (extra execution cost,
/// never a missed judge).
/// </para>
/// </summary>
internal sealed class MutationOracleIndex
{
    private readonly Dictionary<string, HashSet<string>> _refs;
    private readonly Dictionary<string, HashSet<string>> _subjectClosure = new(StringComparer.Ordinal);
    private readonly Dictionary<RowKey, HashSet<string>?> _rowClosure = new();
    private readonly Dictionary<RowKey, MutationSubjectKind> _rowKinds = new();
    private readonly HashSet<(string Target, MutationSubjectKind Kind)> _failedOwners = new();
    private readonly IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> _branchTables;
    private readonly Dictionary<string, List<ControlPrerequisites.Prerequisite>> _prerequisites;

    private readonly record struct RowKey(string Target, int Line, int Column);

    public MutationOracleIndex(MutationBaseline baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        _branchTables = baseline.BranchTables;
        _prerequisites = ControlPrerequisites.Of(baseline.Modules);
        (_, _refs) = LogicHasher.BuildReferenceGraph(baseline.Modules);

        // Precompute every declaration's closure now: the variant loop is
        // parallel, so all queries must be reads over immutable state.
        foreach (var qualified in _refs.Keys)
            _subjectClosure[qualified] = ComputeDeclarationClosure(qualified);

        var assertions = IndexAssertions(baseline.Modules);
        foreach (var row in baseline.SkippedRows)
        {
            var key = new RowKey(row.TargetFunction, row.Line, row.Column);
            var kind = assertions.TryGetValue(key, out var indexed) ? indexed.SubjectKind : MutationSubjectKind.Unknown;
            _failedOwners.Add((CheckOwners.DeclarationTarget(row.TargetFunction), kind));
        }
        foreach (var row in baseline.OracleRows)
        {
            var key = new RowKey(row.TargetFunction, row.Line, row.Column);
            if (_rowClosure.ContainsKey(key)) continue;
            // A row whose assertion cannot be located cannot have its
            // independence positively determined — record the decline (null)
            // so the runner disqualifies it rather than letting it judge.
            _rowClosure[key] = assertions.TryGetValue(key, out var indexed)
                ? ClosureOf(TokensOf(indexed.Assertion))
                : null;
            if (indexed is not null) _rowKinds[key] = indexed.SubjectKind;
        }
    }

    /// <summary>Whether the variant belongs to an owner whose rows failed.</summary>
    public bool RowsFailed(MutationVariant variant) =>
        _failedOwners.Contains((variant.TargetFqn, variant.SubjectKind))
        || _failedOwners.Contains((variant.TargetFqn, MutationSubjectKind.Unknown));

    /// <summary>
    /// Whether executing the subject of <paramref name="row"/> can reach
    /// <paramref name="variant"/> — the subject has the same declaration
    /// identity, or the target sits in the subject's transitive name-reference closure.
    /// Over-approximate: a false positive only selects an extra row.
    /// </summary>
    public bool SubjectReaches(VerificationResult row, MutationVariant variant)
    {
        if (string.Equals(CheckOwners.DeclarationTarget(row.TargetFunction), variant.TargetFqn, StringComparison.Ordinal))
        {
            if (!_rowKinds.TryGetValue(
                    new RowKey(row.TargetFunction, row.Line, row.Column), out var kind))
                return false;
            if (kind == variant.SubjectKind) return true;
            return _subjectClosure.TryGetValue(CheckOwners.DeclarationTarget(row.TargetFunction), out var exactClosure)
                && exactClosure.Contains(variant.TargetFqn);
        }
        return _subjectClosure.TryGetValue(CheckOwners.DeclarationTarget(row.TargetFunction), out var closure)
            && closure.Contains(variant.TargetFqn);
    }

    /// <summary>
    /// Whether the row is DISQUALIFIED from a variant's oracle: the mutated
    /// declaration is in the row's expression closure (input construction or
    /// expected side) while the row's subject is not the mutated declaration
    /// itself — or the row's expressions could not be located at all (a
    /// decline must return nothing, so an unlocatable row never judges).
    /// </summary>
    public bool RowEntangled(VerificationResult row, MutationVariant variant)
    {
        var key = new RowKey(row.TargetFunction, row.Line, row.Column);
        if (string.Equals(CheckOwners.DeclarationTarget(row.TargetFunction), variant.TargetFqn, StringComparison.Ordinal)
            && _rowKinds.TryGetValue(key, out var kind)
            && kind == variant.SubjectKind)
            return false;
        var closure = _rowClosure.TryGetValue(key, out var c)
            ? c
            : null;
        return closure is null || closure.Contains(variant.TargetFqn);
    }

    internal static string OutcomeTarget(MutationVariant variant) => variant.SubjectKind is
        MutationSubjectKind.TypeAlias or MutationSubjectKind.Shape or MutationSubjectKind.Entity
        ? "check:" + variant.TargetFqn : variant.TargetFqn;

    /// <summary>
    /// The (branchId, outcomeId) steps every execution reaching the
    /// variant's edited site must have recorded: for each instrumented
    /// decision of the mutated declaration whose outcome span contains the
    /// site, the containing outcome. A guard names none: its leaf runs
    /// whichever side it takes, so a site in it needs neither side, and an
    /// arm's or row's span is its body, so a site in its pattern or guard
    /// needs no arm (review r4438976701). Sites outside every recorded outcome
    /// span (straight-line positions, check clauses, spans the parser left
    /// open) contribute nothing — the documented over-approximation: such a
    /// site is treated as reached by every row that reaches the declaration,
    /// so it can select extra execution but cannot skip a judge. Code
    /// that no span holds but that runs only after an outcome (the statements
    /// after an <c>if</c> whose then block leaves the function, a guard leaf
    /// after the operand that lets evaluation go on) needs that outcome too
    /// (<see cref="ControlPrerequisites"/>, Copilot r4441051816, review N17).
    /// </summary>
    public IReadOnlyList<(int BranchId, int OutcomeId)> RequiredSteps(MutationVariant variant)
    {
        if (variant.SubjectKind is not (MutationSubjectKind.Function or MutationSubjectKind.TypeAlias
                or MutationSubjectKind.Shape or MutationSubjectKind.Entity)
            || !variant.Module.Declarations.Any(declaration =>
                MutationVariantGenerator.SubjectKindOf(declaration) == variant.SubjectKind
                && $"{variant.Module.Name}.{LogicHasher.DeclName(declaration)}" == variant.TargetFqn)
            || !_branchTables.TryGetValue(OutcomeTarget(variant), out var sites))
            return Array.Empty<(int, int)>();

        var required = new List<(int, int)>();
        foreach (var site in sites)
        {
            if (site.Kind is BranchSiteKind.Guard or BranchSiteKind.Condition or BranchSiteKind.Check) continue;
            foreach (var outcome in site.Outcomes)
            {
                if (outcome.End is not { } end) continue;
                if (Compare(outcome.Location, variant.Location) <= 0 && Compare(variant.Location, end) < 0)
                {
                    required.Add((site.BranchId, outcome.OutcomeId));
                    break;
                }
            }
        }
        foreach (var prerequisite in _prerequisites.GetValueOrDefault(OutcomeTarget(variant)) ?? [])
        {
            if (Compare(prerequisite.From, variant.Location) > 0 || Compare(variant.Location, prerequisite.To) >= 0)
                continue;
            var site = sites.FirstOrDefault(s => s.Kind == prerequisite.Kind
                && s.Location.Line == prerequisite.Site.Line && s.Location.Column == prerequisite.Site.Column);
            if (site is null) continue;
            foreach (var outcome in prerequisite.Outcomes)
                if (!required.Contains((site.BranchId, outcome)))
                    required.Add((site.BranchId, outcome));
        }
        return required;
    }

    /// <summary>The outcomes <see cref="RequiredSteps"/> names, by the key
    /// coverage names them by.</summary>
    public IReadOnlyList<OutcomeKey> RequiredOutcomes(MutationVariant variant)
    {
        if (!_branchTables.TryGetValue(OutcomeTarget(variant), out var sites)) return [];
        var byId = sites.ToDictionary(site => site.BranchId);
        return [.. RequiredSteps(variant)
            .Where(step => byId.ContainsKey(step.BranchId))
            .Select(step => OutcomeKey.At(byId[step.BranchId].Location, byId[step.BranchId].Kind, step.OutcomeId))];
    }

    /// <summary>
    /// Whether the baseline row's recorded execution reaches the variant's
    /// site: every required step is on its branch path (branch ids are unique
    /// across the whole compiled project, so a callee's steps in a caller's
    /// row cannot alias). With no required steps the site is anywhere in the
    /// declaration, and reach degrades to <see cref="SubjectReaches"/> —
    /// over-approximate, never under. Baseline determinism makes the
    /// pre-filter sound: a variant differs from the original only AT the
    /// site, so a row whose baseline execution never reaches the site runs
    /// identically against the variant.
    /// </summary>
    public bool RowCoversSite(
        VerificationResult row,
        IReadOnlyList<(int BranchId, int OutcomeId)> requiredSteps,
        MutationVariant variant)
    {
        if (requiredSteps.Count == 0)
            return SubjectReaches(row, variant);

        if (row.BranchPath is not { Count: > 0 } path) return false;
        foreach (var (branchId, outcomeId) in requiredSteps)
        {
            var found = false;
            foreach (var step in path)
            {
                if (step.BranchId == branchId && step.OutcomeId == outcomeId)
                {
                    found = true;
                    break;
                }
            }
            if (!found) return false;
        }
        return true;
    }

    private static int Compare(SourceLocation a, SourceLocation b)
    {
        var byLine = a.Line.CompareTo(b.Line);
        return byLine != 0 ? byLine : a.Column.CompareTo(b.Column);
    }

    private HashSet<string> ComputeDeclarationClosure(string qualified)
    {
        var closure = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(qualified);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!_refs.TryGetValue(current, out var edges)) continue;
            foreach (var edge in edges)
                if (closure.Add(edge))
                    pending.Push(edge);
        }
        return closure;
    }

    private HashSet<string> ClosureOf(HashSet<string> tokens)
    {
        // Seed with every declaration whose simple name a token references,
        // then close over the reference edges. Simple-name matching is the
        // same over-approximation the reference graph itself uses.
        var closure = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        foreach (var qualified in _refs.Keys)
        {
            if (tokens.Contains(SimpleName(qualified)) && closure.Add(qualified))
                pending.Push(qualified);
        }
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!_refs.TryGetValue(current, out var edges)) continue;
            foreach (var edge in edges)
                if (closure.Add(edge))
                    pending.Push(edge);
        }
        return closure;
    }

    private static string SimpleName(string qualified)
    {
        var idx = qualified.LastIndexOf('.');
        return idx >= 0 ? qualified.Substring(idx + 1) : qualified;
    }

    /// <summary>
    /// The name tokens of a row's input construction and expected side. The
    /// roots come from the binder's owner
    /// (<see cref="ExpressionRootEnumerator.RootsOf"/>); the tokens from the
    /// same reflective walk the reference graph's edges use
    /// (<see cref="LogicHasher.CollectNameTokens"/>), so a construction type
    /// name (<c>Wallet { … }</c>) or a member-path segment counts exactly as
    /// it does in the graph — <see cref="FreeIdentifiers"/>'s head-only walk
    /// would miss the construction form and let a mirroring row judge.
    /// </summary>
    private static HashSet<string> TokensOf(VerifyAssertion assertion)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in ExpressionRootEnumerator.RootsOf(assertion))
            LogicHasher.CollectNameTokens(root.Node, tokens);
        return tokens;
    }

    /// <summary>
    /// Locate every verify assertion by the (target FQN, line, column) key
    /// the manifest stamps on its entry — the same positions
    /// <c>ManifestEmitter</c> emits rows for: function blocks, shape/entity
    /// transition blocks and union transition blocks.
    /// </summary>
    private sealed record IndexedAssertion(VerifyAssertion Assertion, MutationSubjectKind SubjectKind);

    private static Dictionary<RowKey, IndexedAssertion> IndexAssertions(IReadOnlyList<ModuleDecl> modules)
    {
        var index = new Dictionary<RowKey, IndexedAssertion>();
        foreach (var module in modules)
        {
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case FunctionDecl fn:
                        Add(index, $"{module.Name}.{fn.Name}", fn.VerifyBlocks, MutationSubjectKind.Function);
                        break;
                    case TypeAliasDecl alias:
                        Add(index, CheckOwners.CheckTarget(module.Name, alias.Name), alias.VerifyBlocks, MutationSubjectKind.TypeAlias);
                        break;
                    case ShapeDecl shape when shape.Transitions is not null:
                        Add(index, $"{module.Name}.{shape.Name}", shape.Transitions.VerifyBlocks, MutationSubjectKind.Shape);
                        break;
                    case EntityDecl entity when entity.Transitions is not null:
                        Add(index, $"{module.Name}.{entity.Name}", entity.Transitions.VerifyBlocks, MutationSubjectKind.Entity);
                        break;
                    case UnionDecl union when union.Transitions is not null:
                        Add(index, $"{module.Name}.{union.Name}", union.Transitions.VerifyBlocks, MutationSubjectKind.Union);
                        break;
                }
            }
        }
        return index;
    }

    private static void Add(
        Dictionary<RowKey, IndexedAssertion> index, string target, IReadOnlyList<VerifyBlock> blocks,
        MutationSubjectKind subjectKind)
    {
        foreach (var block in blocks)
            foreach (var assertion in block.Assertions)
                index[new RowKey(target, assertion.Location.Line, assertion.Location.Column)] =
                    new IndexedAssertion(assertion, subjectKind);
    }
}
