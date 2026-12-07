using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Coverage;
using Trulic.Verification.Smt;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

/// <summary>
/// The dead-outcome rule (#1276, <see cref="DiagnosticCodes.UnreachableOutcome"/>):
/// a decision outcome Z3 proves no legal input reaches is dead code, and the
/// compiler reports it with a remove-it message instead of asking for a row
/// no input can make. Shared by <c>trulic compile</c>, which skips the
/// outcomes its rows took, and <c>trulic compile fix</c>, which removes the
/// outcomes it can (DeadOutcomeRemoval).
/// <para>One diagnostic per dead outcome whose enclosing outcome is live: the
/// code inside a dead branch is dead because the branch is. A guard leaf
/// whose arm is dead is the arm's finding. A match arm the pattern shadowing
/// rules already drop from the emitted switch is theirs.</para>
/// </summary>
public static class DeadOutcomeRule
{
    private static readonly IReadOnlySet<OutcomeKey> EmptyOutcomes = new HashSet<OutcomeKey>(0);
    /// <summary>One reported dead outcome.</summary>
    /// <param name="ModuleIndex">Index of the module in the run's module list.</param>
    /// <param name="Function">The function, as written (pre-normalization), so its locations are the source's.</param>
    /// <param name="Key">The dead outcome.</param>
    /// <param name="Diagnostic">The TRULIC3022 diagnostic.</param>
    public sealed record Finding(int ModuleIndex, FunctionDecl Function, OutcomeKey Key, CompilerDiagnostic Diagnostic)
    {
        /// <summary>
        /// Where the dead code ends (end-exclusive, as
        /// <see cref="AstNode.End"/>), from the diagnostic's location: the
        /// branch body, the match arm, the guard condition, or for the code
        /// after an <c>if</c> the rest of the block that holds it; a terminal
        /// chain can instead name its redundant condition. The editor
        /// greys that span. Null when no safe dead span exists.
        /// </summary>
        public SourceLocation? End { get; init; }

        internal bool IsTransitionOwner { get; init; }
    }

    /// <summary>
    /// <see cref="Dead"/>: every outcome Z3 proved dead, by target
    /// (<c>Module.Function</c>), nested ones included, for the coverage
    /// report. <see cref="Findings"/>: the outcomes reported.
    /// </summary>
    public sealed record Output(
        IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>> Dead,
        IReadOnlyList<Finding> Findings)
    {
        /// <summary>Aborted outcome queries, with no credited dead outcomes.</summary>
        public IReadOnlyList<(int ModuleIndex, FunctionDecl Function, string Message)> OperationalLosses { get; init; } = [];
    }

    internal static IReadOnlyList<VerificationResult> ResourceResults(
        Output output, IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> paths) =>
        output.OperationalLosses.Select(loss => new VerificationResult(
            "vc.outcomes." + loss.Function.Name, paths[loss.ModuleIndex],
            loss.Function.Location.Line, loss.Function.Location.Column, VerificationState.Unverified,
            loss.Message, TargetFunction: CheckOwners.Target(modules[loss.ModuleIndex], loss.Function),
            Claim: ModuleVcClaim.OutcomeReachability,
            Reason: VerificationFailureReason.OperationalResourceFailure)).ToArray();

    /// <summary>
    /// Asks every executable outcome owner in <paramref name="modules"/>, or only the
    /// <paramref name="targets"/> (<c>Module.Function</c>) when given: the
    /// editor asks the owners an edit changed, with the rest of the system
    /// as context. Outcomes in <paramref name="reachable"/> (by target) are
    /// known to be taken and are not asked.
    /// </summary>
    public static Output Run(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>>? reachable = null,
        int maxParallelSmt = 1,
        IReadOnlySet<string>? targets = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modules);
        modules = TransitionDecoration.Expand(modules);
        // A solver reads its cancellation from this scope, so without it a
        // cancelled run waited out the query in flight (Copilot r4439292429).
        using var executionCancellation = SolverBounds.UseExecutionCancellation(cancellationToken);
        var externTaint = ExternTaintAnalyzer.Analyze(modules);
        var calleeEmits = UfcsRewriter.BuildCalleeEmits(modules);
        var moduleLookup = UfcsRewriter.BuildModuleLookup(modules);
        var work = new List<(int Module, FunctionDecl Written, FunctionDecl Normalized, ModuleDecl NormalizedModule, ModuleAnalysis Analysis, TransitionOutcomeFunctions.Projection? Transition)>();
        for (var i = 0; i < modules.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = modules[i].Name;
            bool Asked(FunctionDecl function) => targets is null || targets.Contains(CheckOwners.Target(modules[i], function));
            bool AskedOwner(TransitionOwners.Owner owner) => targets is null || targets.Contains(owner.Target) || targets.Contains(owner.Host);
            if (!CheckOwners.Functions(modules[i]).Any(f => f.Body is not null && Asked(f))
                && !TransitionOwners.Of(modules[i]).Any(AskedOwner))
                continue;
            var normalized = ProofClaimKeys.Normalize(modules, i, calleeEmits);
            var normalizedAnalysis = ModuleAnalysis.Build(normalized, modules);
            var projections = TransitionOutcomeFunctions.Build(normalized, normalizedAnalysis, moduleLookup).ToList();
            ModuleAnalysis analysis;
            if (projections.Count > 0)
            {
                normalized = normalized with { Declarations = [.. normalized.Declarations, .. projections.SelectMany(p => p.Dependencies.Append(p.Function))] };
                var (scope, lookup) = UfcsRewriter.BuildSubstitutedScope(modules, i, normalized);
                normalized = UfcsRewriter.RewriteModule(normalized, allModules: scope, moduleLookup: lookup, calleeEmits: calleeEmits);
                analysis = ModuleAnalysis.Build(normalized, modules);
            }
            else
            {
                analysis = normalizedAnalysis;
            }
            // A finding names its function by name, so a name the module
            // declares twice (a module mid-edit) names neither, and both are
            // left out.
            var written = CheckOwners.Functions(modules[i])
                .GroupBy(f => CheckOwners.Target(modules[i], f), StringComparer.Ordinal)
                .Where(g => g.Count() == 1 && g.Single() is { Body: not null } f && Asked(f))
                .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
            foreach (var fn in CheckOwners.Functions(normalized))
                if (fn.Body is not null && written.TryGetValue(CheckOwners.Target(normalized, fn), out var original))
                    work.Add((i, original, fn, normalized, analysis, null));
            if (projections.Count > 0)
            {
                var transitionSources = TransitionOutcomeFunctions.Build(modules[i], ModuleAnalysis.Build(modules[i], modules), moduleLookup)
                    .GroupBy(p => p.Owner.Target, StringComparer.Ordinal).Where(g => g.Count() == 1)
                    .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
                foreach (var projection in projections)
                    if (AskedOwner(projection.Owner) && transitionSources.TryGetValue(projection.Owner.Target, out var original))
                        work.Add((i, original.Function, normalized.Declarations.OfType<FunctionDecl>().Single(f => f.Name == projection.Function.Name), normalized, analysis, original));
            }
        }

        var answers = new IReadOnlyList<OutcomeReachability.DeadOutcome>[work.Count];
        var losses = new string?[work.Count];
        SmtWorkScheduler.For(work.Count, maxParallelSmt, w =>
        {
            var (module, _, fn, normalized, analysis, transition) = work[w];
            var target = CheckOwners.Target(modules[module], fn);
            var known = reachable?.GetValueOrDefault(target) ?? new HashSet<OutcomeKey>();
            IReadOnlyList<OutcomeReachability.DeadOutcome> answer;
            try
            {
                answer = transition is null
                    ? OutcomeReachability.DeadIn(fn, normalized, analysis, externTaint, known)
                    : OutcomeReachability.DeadIn(fn, normalized, analysis, externTaint, EmptyOutcomes,
                        key => transition.Map(key) is not { } mapped || known.Contains(mapped));
            }
            catch (EncoderResourceException exception)
            {
                answers[w] = [];
                losses[w] = exception.Message;
                return;
            }
            answers[w] = transition is null ? answer : answer
                .Where(d => transition.Map(d.Key) is { } key && !known.Contains(key))
                .Select(d => d with { Key = transition.Map(d.Key)!.Value,
                    Parent = d.Parent is { } parent ? transition.Map(parent) : null }).ToList();
        }, cancellationToken);

        var dead = new Dictionary<string, IReadOnlySet<OutcomeKey>>(StringComparer.Ordinal);
        var findings = new List<Finding>();
        for (var w = 0; w < work.Count; w++)
        {
            if (answers[w].Count == 0) continue;
            var (module, written, normalized, _, analysis, transition) = work[w];
            var keys = answers[w].Select(d => d.Key).ToHashSet();
            dead[CheckOwners.Target(modules[module], written)] = keys;
            var sites = DecisionSites.Of(written);
            // The arms the emitter keeps are a property of the normalized
            // match, which carries the rewrite's coverage annotations; the
            // written one, at the same location, does not.
            var emitted = DecisionSites.Of(normalized);
            foreach (var outcome in answers[w])
            {
                if (outcome.Parent is { } parent && keys.Contains(parent)) continue;
                if ((transition is null ? Describe(written, sites, emitted, keys, outcome, analysis)
                    : DescribeTransition(transition, sites, emitted, keys, outcome, analysis)) is (var diagnostic, var end))
                    findings.Add(new Finding(module, written, outcome.Key, diagnostic) { End = end, IsTransitionOwner = transition is not null });
            }
        }
        return new Output(dead, findings)
        {
            OperationalLosses = Enumerable.Range(0, work.Count).Where(index => losses[index] is not null)
                .Select(index => (work[index].Item1, work[index].Item2, losses[index]!)).ToArray(),
        };
    }

    private static (CompilerDiagnostic Diagnostic, SourceLocation? End)? DescribeTransition(
        TransitionOutcomeFunctions.Projection projection, DecisionSites sites, DecisionSites emitted, HashSet<OutcomeKey> dead,
        OutcomeReachability.DeadOutcome outcome, ModuleAnalysis analysis)
    {
        var key = outcome.Key;
        if (projection.Conditions.TryGetValue((new SourceLocation(key.Line, key.Column), key.Kind), out var condition))
        {
            if (key.Kind == BranchSiteKind.Guard && projection.Owner.Arrows.Any(arrow => arrow.Guard?.Location == condition.Location
                && dead.Contains(OutcomeKey.At(arrow.Location, BranchSiteKind.Arrow, 0)))) return null;
            var leaves = ExpressionEmitter.GuardLeaves(condition);
            if (key.OutcomeId / 2 >= leaves.Count) return null;
            var leaf = leaves[key.OutcomeId / 2];
            var side = key.OutcomeId % 2 == 0 ? "false" : "true";
            return (Report(projection.Function, leaf.Location,
                $"{projection.Function.Name}: {key.Kind.ToString().ToLowerInvariant()} leaf (line {leaf.Location.Line}) is never {side}: {Reason(outcome, $"that makes it {side}")}. Remove it."), leaf.End);
        }
        if (key.Kind is BranchSiteKind.Arrow or BranchSiteKind.Otherwise)
        {
            var at = new SourceLocation(key.Line, key.Column);
            return (Report(projection.Function, at,
                $"{projection.Function.Name}: {key.Kind.ToString().ToLowerInvariant()} (line {at.Line}) is unreachable: {Reason(outcome, "for it")}. Remove it."), null);
        }
        return Describe(projection.Function, sites, emitted, dead, outcome, analysis);
    }

    /// <summary>
    /// What a finding was computed from, in one number: the function's
    /// structure and every location in it. The editor's quick fix checks it
    /// against the document before it edits, so it never removes code from
    /// a function that changed after Z3 answered.
    /// </summary>
    public static ulong Fingerprint(FunctionDecl function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return LogicHasher.Combine(LogicHasher.NodeHash(function), EvidenceLocationFingerprint.Of(function));
    }

    /// <summary>
    /// Whether the written <paramref name="block"/> exits as the emitter
    /// lowers it: each match keeps the arms its normalized counterpart, at the
    /// same location, keeps (<see cref="ExpressionEmitter.FallOff"/>).
    /// A match with no counterpart reads the arms its text keeps.
    /// </summary>
    private static bool Exits(Block block, DecisionSites emitted, ModuleAnalysis analysis) =>
        ExpressionEmitter.FallOff(block, analysis: null, match => emitted.Matches.TryGetValue(match.Location, out var normalized)
            ? [.. MatchArmSubsumption.LiveArms(normalized, analysis).Where(live => live.Index < match.Arms.Count)
                .Select(live => (match.Arms[live.Index], live.Index))]
            : null) is null;

    private static (CompilerDiagnostic Diagnostic, SourceLocation? End)? Describe(
        FunctionDecl fn,
        DecisionSites sites,
        DecisionSites emitted,
        HashSet<OutcomeKey> dead,
        OutcomeReachability.DeadOutcome outcome,
        ModuleAnalysis analysis)
    {
        var key = outcome.Key;
        var site = new SourceLocation(key.Line, key.Column);
        switch (key.Kind)
        {
            case BranchSiteKind.If when sites.Ifs.TryGetValue(site, out var ifNode):
            {
                if (ifNode is IfStatement { ElseBlock: null } statement && key.OutcomeId == 0)
                {
                    var (owner, following) = sites.After(statement, block => Exits(block, emitted, analysis));
                    var canDrop = DeadOutcomeRemoval.CannotFail(statement.Condition);
                    if (following is null)
                    {
                        var action = canDrop ? "Make this `if` unconditional."
                            : "Preserve evaluation of the condition when making this branch unconditional.";
                        return (Report(fn, statement.Condition.Location,
                            (canDrop ? $"{fn.Name}: condition of the `if` on line {statement.Location.Line} is always true here: "
                                : $"{fn.Name}: false outcome of the `if` on line {statement.Location.Line} is unreachable: ")
                            + $"{Reason(outcome, "that makes it false")}. {action}") with { Help = action }, canDrop ? statement.Condition.End : null);
                    }
                    var guidance = canDrop ? "Make the last `if` unconditional, then remove the dead code."
                        : "Preserve evaluation of the condition when restructuring this unreachable continuation.";
                    var diagnostic = Report(fn, following.Location,
                        $"{fn.Name}: code after the `if` on line {owner.Location.Line} (line {following.Location.Line}) "
                        + $"is unreachable: {Reason(outcome, "for it")}. {guidance}");
                    return (diagnostic with { Help = diagnostic.Help + " " + guidance },
                        EndOfBlockHolding(fn.Body, owner) ?? following.End);
                }
                var (what, at, end) = (ifNode, key.OutcomeId) switch
                {
                    (IfStatement s, 1) => ("then branch", s.ThenBlock.Location, s.ThenBlock.End),
                    (IfStatement { ElseBlock: { } e }, _) => ("else branch", e.Location, e.End),
                    (IfExpr e, 1) => ("then branch", e.ThenBranch.Location, e.ThenBranch.End),
                    (IfExpr e, _) => ("else branch", e.ElseBranch.Location, e.ElseBranch.End),
                    _ => ("branch", site, (SourceLocation?)null),
                };
                return (Report(fn, at, $"{fn.Name}: {what} (line {at.Line}) is unreachable: {Reason(outcome, "for it")}. Remove it."), end);
            }
            case BranchSiteKind.Match when sites.Matches.TryGetValue(site, out var match):
            {
                // An arm the emitter drops is the pattern rules' (TRULIC2049,
                // TRULIC2086), not this rule's.
                if (key.OutcomeId >= match.Arms.Count
                    || !emitted.Matches.TryGetValue(site, out var normalizedMatch)
                    || !MatchArmSubsumption.LiveArms(normalizedMatch, analysis).Any(a => a.Index == key.OutcomeId))
                    return null;
                var arm = match.Arms[key.OutcomeId];
                return (Report(fn, arm.Location,
                    $"{fn.Name}: match arm {key.OutcomeId + 1} (line {arm.Location.Line}) is unreachable: {Reason(outcome, "for it")}. Remove it."),
                    arm.End);
            }
            case BranchSiteKind.Check when sites.Checks.TryGetValue(site, out var check):
            {
                var leaves = ExpressionEmitter.GuardLeaves(check);
                if (key.OutcomeId / 2 >= leaves.Count) return null;
                var leaf = leaves[key.OutcomeId / 2];
                var side = key.OutcomeId % 2 == 0 ? "false" : "true";
                return (Report(fn, leaf.Location,
                    $"{fn.Name}: check leaf (line {leaf.Location.Line}) is never {side}: {Reason(outcome, $"that makes it {side}")}. Remove it."), leaf.End);
            }
            case BranchSiteKind.Condition when sites.Conditions.TryGetValue(site, out var condition):
            {
                var leaves = ExpressionEmitter.GuardLeaves(condition);
                if (key.OutcomeId / 2 >= leaves.Count) return null;
                var leaf = leaves[key.OutcomeId / 2];
                var side = key.OutcomeId % 2 == 0 ? "false" : "true";
                return (Report(fn, leaf.Location,
                    $"{fn.Name}: condition leaf (line {leaf.Location.Line}) is never {side}: {Reason(outcome, $"that makes it {side}")}. Remove it."), leaf.End);
            }
            case BranchSiteKind.Guard when sites.Guards.TryGetValue(site, out var guarded):
            {
                if (dead.Contains(OutcomeKey.At(guarded.Match.Location, BranchSiteKind.Match, guarded.Arm)))
                    return null;
                var leaves = ExpressionEmitter.GuardLeaves(guarded.Match.Arms[guarded.Arm].Guard!);
                if (key.OutcomeId / 2 >= leaves.Count) return null;
                var leaf = leaves[key.OutcomeId / 2];
                var (verdict, side) = key.OutcomeId % 2 == 0 ? ("always true", "false") : ("never true", "true");
                return (Report(fn, leaf.Location,
                    $"{fn.Name}: guard condition (line {leaf.Location.Line}) is {verdict}: {Reason(outcome, $"that makes it {side}")}. Remove it."),
                    leaf.End);
            }
            default:
                return null;
        }
    }

    /// <summary>Where the block whose statements hold <paramref name="ifs"/>
    /// closes: at its <c>}</c>, so the span holds the last statement's
    /// <c>;</c>, which a statement's own end leaves out. Everything after a
    /// dead fall-through of the <c>if</c> up to there is the dead code.</summary>
    private static SourceLocation? EndOfBlockHolding(AstNode? node, IfStatement ifs)
    {
        if (node is null) return null;
        if (node is Block { End: { Column: > 1 } closing } block && block.Statements.Any(s => ReferenceEquals(s, ifs)))
            return new SourceLocation(closing.Line, closing.Column - 1);
        foreach (var child in AstWalk.Children(node))
            if (EndOfBlockHolding(child, ifs) is { } end)
                return end;
        return null;
    }

    private static CompilerDiagnostic Report(FunctionDecl fn, SourceLocation at, string message) =>
        new(DiagnosticCodes.UnreachableOutcome, message, DiagnosticSeverity.Error, at)
        {
            Help = $"Z3 proves that no input of `{fn.Name}` reaches this code; a verify row cannot take it.",
        };

    /// <summary>What Z3 used, from the unsat core: the conditions on the
    /// path, the function's checks, the checks of the callees it called
    /// before the outcome, the earlier rejections that did not fire, and the
    /// aliases of its parameters.</summary>
    private static string Reason(OutcomeReachability.DeadOutcome outcome, string what)
    {
        var parts = new List<string>();
        if (outcome.ConditionLines.Count > 0) parts.Add(Lines("condition", "conditions", outcome.ConditionLines));
        if (outcome.CheckLines.Count > 0) parts.Add(Lines("check", "checks", outcome.CheckLines));
        foreach (var callee in outcome.CalleeChecks.GroupBy(c => c.Callee, StringComparer.Ordinal))
            parts.Add(Lines($"check of `{callee.Key}`", $"checks of `{callee.Key}`", [.. callee.Select(c => c.Line)]));
        foreach (var at in outcome.Rejections.GroupBy(r => r.Callee, StringComparer.Ordinal))
            parts.Add(at.Key is null
                ? Lines("rejection", "rejections", [.. at.Select(r => r.Line)])
                : Lines($"rejection in `{at.Key}`", $"rejections in `{at.Key}`", [.. at.Select(r => r.Line)]));
        if (outcome.AliasTypes.Count > 0)
            parts.Add($"the checks of {Join(outcome.AliasTypes.Select(t => $"`{t}`").ToList())}");
        if (parts.Count == 0) return $"no input is left {what}";
        var singular = parts.Count == 1 && outcome.AliasTypes.Count == 0
            && outcome.ConditionLines.Count + outcome.CheckLines.Count
                + outcome.CalleeChecks.Count + outcome.Rejections.Count == 1;
        return $"{Join(parts)} {(singular ? "leaves" : "leave")} no input {what}";
    }

    private static string Lines(string one, string many, IReadOnlyList<int> lines) => lines.Count == 1
        ? $"the {one} on line {lines[0]}"
        : $"the {many} on lines {Join(lines.Select(l => l.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList())}";

    private static string Join(List<string> items) => items.Count switch
    {
        1 => items[0],
        _ => $"{string.Join(", ", items.Take(items.Count - 1))} and {items[^1]}",
    };
}
