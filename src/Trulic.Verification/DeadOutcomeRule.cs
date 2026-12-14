using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Coverage;
using Trulic.Verification.Smt;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

public static class DeadOutcomeRule
{
    private static readonly IReadOnlySet<OutcomeKey> EmptyOutcomes = new HashSet<OutcomeKey>(0);
    public sealed record Finding(int ModuleIndex, CheckOwner Owner, OutcomeKey Key, CompilerDiagnostic Diagnostic)
    {
        public SourceLocation? End { get; init; }

        internal bool IsTransitionOwner { get; init; }
    }

    public sealed record Output(
        IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>> Dead,
        IReadOnlyList<Finding> Findings)
    {
        public IReadOnlyList<(int ModuleIndex, CheckOwner Owner, string Message)> OperationalLosses { get; init; } = [];
    }

    internal static IReadOnlyList<VerificationResult> ResourceResults(
        Output output, IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> paths) =>
        output.OperationalLosses.Select(loss => new VerificationResult(
            "vc.outcomes." + loss.Owner.Name, paths[loss.ModuleIndex],
            loss.Owner.Location.Line, loss.Owner.Location.Column, VerificationState.Unverified,
            loss.Message, TargetFunction: loss.Owner.Target,
            Claim: ModuleVcClaim.OutcomeReachability,
            Reason: VerificationFailureReason.OperationalResourceFailure)).ToArray();

    public static Output Run(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>>? reachable = null,
        int maxParallelSmt = 1,
        IReadOnlySet<string>? targets = null,
        IReadOnlySet<string>? limitToModules = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modules);
        using var executionCancellation = SolverBounds.UseExecutionCancellation(cancellationToken);
        var externTaint = ExternTaintAnalyzer.Analyze(modules);
        var moduleLookup = ModuleVisibility.BuildModuleLookup(modules);
        var transitionTargetsByModule = TransitionOwners.TargetsByModule(modules)
            .ToLookup(entry => entry.ModuleIndex);
        var work = new List<(int Module, CheckOwner Written, BoundCheckOwner? Bound, BoundFunctionDecl Function, BoundModule Hir, TransitionOutcomeFunctions.Projection? Transition)>();
        for (var i = 0; i < modules.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = modules[i].Name;
            if (limitToModules is not null && !limitToModules.Contains(name))
                continue;
            bool Asked(CheckOwner owner) => targets is null || targets.Contains(owner.Target);
            bool AskedTransition(string target, string host) => targets is null || targets.Contains(target) || targets.Contains(host);
            if (!CheckOwners.Of(modules[i]).Any(owner => owner.Evaluates && Asked(owner))
                && !transitionTargetsByModule[i].Any(entry => AskedTransition(entry.Target, entry.Host)))
                continue;
            var hir = ProofClaimKeys.Bind(modules, i);
            var projections = TransitionOutcomeFunctions.Build(hir, moduleLookup)
                .GroupBy(p => p.Owner.Target, StringComparer.Ordinal)
                .Where(g => g.Count() == 1)
                .Select(g => g.Single())
                .ToList();
            foreach (var owner in CheckOwners.Of(modules[i])
                .GroupBy(owner => owner.Target, StringComparer.Ordinal)
                .Where(g => g.Count() == 1 && g.Single() is { Evaluates: true } o && Asked(o))
                .Select(g => g.Single()))
            {
                var bound = BoundCheckOwner.Of(hir, owner);
                work.Add((i, owner, bound, bound.AsBoundFunction(), hir, null));
            }
            foreach (var projection in projections)
                if (AskedTransition(projection.Owner.Target, projection.Owner.Host))
                    work.Add((i, TransitionOwnerOf(name, projection), null, projection.Function, hir, projection));
        }

        var answers = new IReadOnlyList<OutcomeReachability.DeadOutcome>[work.Count];
        var losses = new string?[work.Count];
        SmtWorkScheduler.For(work.Count, maxParallelSmt, w =>
        {
            var (module, written, _, fn, hir, transition) = work[w];
            var target = written.Target;
            var known = reachable?.GetValueOrDefault(target) ?? new HashSet<OutcomeKey>();
            IReadOnlyList<OutcomeReachability.DeadOutcome> answer;
            try
            {
                answer = transition is null
                    ? OutcomeReachability.DeadIn(fn, hir, externTaint, known)
                    : OutcomeReachability.DeadIn(fn, hir, externTaint, EmptyOutcomes,
                        key => transition.Map(key) is not { } mapped || known.Contains(mapped),
                        extraFunctions: transition.Dependencies);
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
            var (module, written, bound, fn, hir, transition) = work[w];
            var keys = answers[w].Select(d => d.Key).ToHashSet();
            dead[written.Target] = keys;
            var sites = bound is not null ? BoundDecisionSites.Of(bound) : BoundDecisionSites.Of(fn);
            var body = bound is not null ? bound.Body : fn.Body;
            foreach (var outcome in answers[w])
            {
                if (outcome.Parent is { } parent && keys.Contains(parent)) continue;
                if ((transition is null ? Describe(written, body, sites, sites, keys, outcome, hir)
                    : DescribeTransition(transition, written, body, sites, sites, keys, outcome, hir)) is (var diagnostic, var end))
                    findings.Add(new Finding(module, written, outcome.Key, diagnostic) { End = end, IsTransitionOwner = transition is not null });
            }
        }
        return new Output(dead, findings)
        {
            OperationalLosses = Enumerable.Range(0, work.Count).Where(index => losses[index] is not null)
                .Select(index => (work[index].Item1, work[index].Item2, losses[index]!)).ToArray(),
        };
    }

    private static CheckOwner TransitionOwnerOf(string module, TransitionOutcomeFunctions.Projection projection) =>
        CheckOwner.OfFunction(
            module,
            new FunctionDecl(
                FunctionKind.Pure,
                projection.Function.Name,
                [],
                TypeRef.Simple("Boolean"),
                null,
                [],
                [],
                [],
                null,
                null,
                [],
                projection.Function.Location));

    private static (CompilerDiagnostic Diagnostic, SourceLocation? End)? DescribeTransition(
        TransitionOutcomeFunctions.Projection projection, CheckOwner written, BoundBlock? body, BoundDecisionSites sites, BoundDecisionSites emitted, HashSet<OutcomeKey> dead,
        OutcomeReachability.DeadOutcome outcome, BoundModule hir)
    {
        var key = outcome.Key;
        if (projection.Conditions.TryGetValue((new SourceLocation(key.Line, key.Column), key.Kind), out var condition))
        {
            if (key.Kind == BranchSiteKind.Guard && projection.Owner.Arrows.Any(arrow => arrow.Guard?.Location == condition.Location
                && dead.Contains(OutcomeKey.At(projection.Owner.SiteOf(arrow).Location, BranchSiteKind.Arrow, 0)))) return null;
            var leaves = GuardLeaves.Of(condition);
            if (key.OutcomeId / 2 >= leaves.Count) return null;
            var leaf = leaves[key.OutcomeId / 2];
            var side = key.OutcomeId % 2 == 0 ? "false" : "true";
            return (Report(projection.Function.Name, leaf.Location,
                $"{projection.Function.Name}: {key.Kind.ToString().ToLowerInvariant()} leaf (line {leaf.Location.Line}) is never {side}: {Reason(outcome, $"that makes it {side}")}. Remove it."), leaf.End);
        }
        if (key.Kind is BranchSiteKind.Arrow or BranchSiteKind.Otherwise)
        {
            var at = new SourceLocation(key.Line, key.Column);
            return (Report(projection.Function.Name, at,
                $"{projection.Function.Name}: {key.Kind.ToString().ToLowerInvariant()} (line {at.Line}) is unreachable: {Reason(outcome, "for it")}. Remove it."), null);
        }
        return Describe(written, body, sites, emitted, dead, outcome, hir);
    }

    private static IReadOnlyList<(BoundMatchArm Arm, int Index)> LiveArms(BoundMatch match, BoundModule hir) =>
        hir.Owning(match).LiveArms(match);

    /// <summary>The logic and evidence locations of what the engine encodes for <paramref name="owner"/>
    /// (<see cref="BoundCheckOwner.AsBoundFunction"/>): a function as written, or a checked type's checks, inputs and
    /// verify blocks. A doc comment or a <c>transitions</c> block of a checked type does not change it.</summary>
    public static ulong Fingerprint(CheckOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var unbound = new UnboundHir(null);
        if (owner.Function is { } function)
        {
            var bound = UnboundFunction(unbound, function);
            return LogicHasher.Combine(LogicHasher.HirStructureHash(bound), EvidenceLocationFingerprint.Of(bound));
        }
        var hash = LogicHasher.XxHash64(System.Text.Encoding.UTF8.GetBytes(owner.Name));
        hash = LogicHasher.Combine(hash, (ulong)owner.Visibility);
        hash = LogicHasher.Combine(hash, (ulong)owner.Location.Line);
        hash = LogicHasher.Combine(hash, (ulong)owner.Location.Column);
        foreach (var input in owner.Inputs)
        {
            var type = unbound.TypeRef(input.Type);
            hash = LogicHasher.Combine(hash, LogicHasher.XxHash64(System.Text.Encoding.UTF8.GetBytes(input.Name)));
            hash = LogicHasher.Combine(hash, LogicHasher.HirStructureHash(type));
            hash = LogicHasher.Combine(hash, EvidenceLocationFingerprint.Of(type));
            hash = LogicHasher.Combine(hash, (ulong)input.Location.Line);
            hash = LogicHasher.Combine(hash, (ulong)input.Location.Column);
        }
        foreach (var check in owner.Checks)
        {
            var boundCheck = unbound.Check(check);
            hash = LogicHasher.Combine(hash, LogicHasher.HirStructureHash(boundCheck));
            hash = LogicHasher.Combine(hash, EvidenceLocationFingerprint.Of(boundCheck));
        }
        foreach (var verify in owner.VerifyBlocks)
        {
            var boundVerify = UnboundVerify(unbound, verify);
            hash = LogicHasher.Combine(hash, LogicHasher.HirStructureHash(boundVerify));
            hash = LogicHasher.Combine(hash, EvidenceLocationFingerprint.Of(boundVerify));
        }
        return hash;
    }

    internal static ulong Fingerprint(BoundFunctionDecl function)
    {
        if (!function.Synthesized)
            return LogicHasher.Combine(LogicHasher.HirStructureHash(function), EvidenceLocationFingerprint.Of(function));
        var hash = LogicHasher.XxHash64(System.Text.Encoding.UTF8.GetBytes(function.Name));
        hash = LogicHasher.Combine(hash, (ulong)function.Visibility);
        hash = LogicHasher.Combine(hash, (ulong)function.Location.Line);
        hash = LogicHasher.Combine(hash, (ulong)function.Location.Column);
        foreach (var parameter in function.Parameters)
        {
            hash = LogicHasher.Combine(hash, LogicHasher.XxHash64(System.Text.Encoding.UTF8.GetBytes(parameter.Name)));
            hash = LogicHasher.Combine(hash, LogicHasher.HirStructureHash(parameter.Type));
            hash = LogicHasher.Combine(hash, EvidenceLocationFingerprint.Of(parameter.Type));
            hash = LogicHasher.Combine(hash, (ulong)parameter.Location.Line);
            hash = LogicHasher.Combine(hash, (ulong)parameter.Location.Column);
        }
        foreach (var check in function.Checks)
        {
            hash = LogicHasher.Combine(hash, LogicHasher.HirStructureHash(check));
            hash = LogicHasher.Combine(hash, EvidenceLocationFingerprint.Of(check));
        }
        foreach (var verify in function.Verify)
        {
            hash = LogicHasher.Combine(hash, LogicHasher.HirStructureHash(verify));
            hash = LogicHasher.Combine(hash, EvidenceLocationFingerprint.Of(verify));
        }
        return hash;
    }

    private static ImmutableArray<BoundTag> UnboundTags(UnboundHir unbound, IReadOnlyList<TagApplication> tags) =>
        tags.Count == 0
            ? ImmutableArray<BoundTag>.Empty
            : [.. tags.Select(tag => new BoundTag(tag, tag.Name,
                [.. tag.Args.Select(arg => (BoundFieldInit)HirBinder.Unwrap(unbound.Expression(arg)))]))];

    private static ImmutableArray<BoundVerifyRow> WithRowTags(
        UnboundHir unbound, ImmutableArray<BoundVerifyRow> rows, IReadOnlyList<VerifyAssertion> assertions) =>
        [.. rows.Select((row, index) =>
        {
            var tagged = assertions[index].Expected.TaggedWith;
            return tagged is null
                ? row
                : row with { Expectation = row.Expectation with { TaggedWith = UnboundTags(unbound, tagged) } };
        })];

    private static BoundVerify UnboundVerify(UnboundHir unbound, VerifyBlock block)
    {
        var bound = unbound.Verify(block);
        return block.Assertions.Any(row => row.Expected.TaggedWith is not null)
            ? bound with { Rows = WithRowTags(unbound, bound.Rows, block.Assertions) }
            : bound;
    }

    private static BoundForall UnboundForall(UnboundHir unbound, ForallBlock block)
    {
        var bound = unbound.Forall(block);
        return block.Assertions.Any(row => row.Expected.TaggedWith is not null)
            ? bound with { Rows = WithRowTags(unbound, bound.Rows, block.Assertions) }
            : bound;
    }

    private static BoundFunctionDecl UnboundFunction(UnboundHir unbound, FunctionDecl function)
    {
        var bound = unbound.Function(function);
        var hasParamTags = function.Params.Any(p => p.Tags.Count > 0);
        var hasReturnTags = function.ReturnTags.Count > 0;
        var hasTaggedVerify = function.VerifyBlocks.Any(b => b.Assertions.Any(r => r.Expected.TaggedWith is not null));
        var hasTaggedForall = function.ForallBlocks.Any(b => b.Assertions.Any(r => r.Expected.TaggedWith is not null));
        if (!hasParamTags && !hasReturnTags && !hasTaggedVerify && !hasTaggedForall)
            return bound;
        return bound with
        {
            Parameters = hasParamTags
                ? [.. bound.Parameters.Select((p, i) =>
                    function.Params[i].Tags.Count == 0 ? p : p with { Tags = UnboundTags(unbound, function.Params[i].Tags) })]
                : bound.Parameters,
            ReturnTags = hasReturnTags ? UnboundTags(unbound, function.ReturnTags) : bound.ReturnTags,
            Verify = hasTaggedVerify ? [.. function.VerifyBlocks.Select(b => UnboundVerify(unbound, b))] : bound.Verify,
            Forall = hasTaggedForall ? [.. function.ForallBlocks.Select(b => UnboundForall(unbound, b))] : bound.Forall,
        };
    }

    private static bool Exits(BoundExpr block, BoundDecisionSites emitted, BoundModule hir) =>
        BodyFlow.FallOff(block, hir: null, match => emitted.Matches.TryGetValue(match.Location, out var normalized)
            ? [.. LiveArms(normalized, hir).Where(live => live.Index < match.Arms.Length)
                .Select(live => (match.Arms[live.Index], live.Index))]
            : null) is null;

    private static (CompilerDiagnostic Diagnostic, SourceLocation? End)? Describe(
        CheckOwner fn,
        BoundBlock? body,
        BoundDecisionSites sites,
        BoundDecisionSites emitted,
        HashSet<OutcomeKey> dead,
        OutcomeReachability.DeadOutcome outcome,
        BoundModule hir)
    {
        var key = outcome.Key;
        var site = new SourceLocation(key.Line, key.Column);
        switch (key.Kind)
        {
            case BranchSiteKind.If when sites.Ifs.TryGetValue(site, out var ifNode):
            {
                if (ifNode is BoundIf { Else: null } statement && key.OutcomeId == 0)
                {
                    var (owner, following) = sites.After(statement, block => Exits(block, emitted, hir));
                    var canDrop = DeadOutcomeRemoval.CannotFail(statement.Condition);
                    if (following is null)
                    {
                        var action = canDrop ? "Make this `if` unconditional."
                            : "Preserve evaluation of the condition when making this branch unconditional.";
                        return (Report(fn.Name, statement.Condition.Location,
                            (canDrop ? $"{fn.Name}: condition of the `if` on line {statement.Location.Line} is always true here: "
                                : $"{fn.Name}: false outcome of the `if` on line {statement.Location.Line} is unreachable: ")
                            + $"{Reason(outcome, "that makes it false")}. {action}") with { Help = action }, canDrop ? statement.Condition.End : null);
                    }
                    var guidance = canDrop ? "Make the last `if` unconditional, then remove the dead code."
                        : "Preserve evaluation of the condition when restructuring this unreachable continuation.";
                    var diagnostic = Report(fn.Name, following.Location,
                        $"{fn.Name}: code after the `if` on line {owner.Location.Line} (line {following.Location.Line}) "
                        + $"is unreachable: {Reason(outcome, "for it")}. {guidance}");
                    return (diagnostic with { Help = diagnostic.Help + " " + guidance },
                        EndOfBlockHolding(body, owner) ?? following.End);
                }
                var (what, at, end) = (ifNode, key.OutcomeId) switch
                {
                    (BoundIf s, 1) => ("then branch", s.Then.Location, s.Then.End),
                    (BoundIf { Else: { } e }, _) => ("else branch", e.Location, e.End),
                    (BoundConditional e, 1) => ("then branch", e.Then.Location, e.Then.End),
                    (BoundConditional e, _) => ("else branch", e.Else.Location, e.Else.End),
                    _ => ("branch", site, (SourceLocation?)null),
                };
                return (Report(fn.Name, at, $"{fn.Name}: {what} (line {at.Line}) is unreachable: {Reason(outcome, "for it")}. Remove it."), end);
            }
            case BranchSiteKind.Match when sites.Matches.TryGetValue(site, out var match):
            {
                if (key.OutcomeId >= match.Arms.Length
                    || !emitted.Matches.TryGetValue(site, out var normalizedMatch)
                    || !LiveArms(normalizedMatch, hir).Any(a => a.Index == key.OutcomeId))
                    return null;
                var arm = match.Arms[key.OutcomeId];
                return (Report(fn.Name, arm.Location,
                    $"{fn.Name}: match arm {key.OutcomeId + 1} (line {arm.Location.Line}) is unreachable: {Reason(outcome, "for it")}. Remove it."),
                    arm.End);
            }
            case BranchSiteKind.Check when sites.Checks.TryGetValue(site, out var check):
            {
                var leaves = GuardLeaves.Of(check);
                if (key.OutcomeId / 2 >= leaves.Count) return null;
                var leaf = leaves[key.OutcomeId / 2];
                var side = key.OutcomeId % 2 == 0 ? "false" : "true";
                return (Report(fn.Name, leaf.Location,
                    $"{fn.Name}: check leaf (line {leaf.Location.Line}) is never {side}: {Reason(outcome, $"that makes it {side}")}. Remove it."), leaf.End);
            }
            case BranchSiteKind.Condition when sites.Conditions.TryGetValue(site, out var condition):
            {
                var leaves = GuardLeaves.Of(condition);
                if (key.OutcomeId / 2 >= leaves.Count) return null;
                var leaf = leaves[key.OutcomeId / 2];
                var side = key.OutcomeId % 2 == 0 ? "false" : "true";
                return (Report(fn.Name, leaf.Location,
                    $"{fn.Name}: condition leaf (line {leaf.Location.Line}) is never {side}: {Reason(outcome, $"that makes it {side}")}. Remove it."), leaf.End);
            }
            case BranchSiteKind.Guard when sites.Guards.TryGetValue(site, out var guarded):
            {
                if (dead.Contains(OutcomeKey.At(guarded.Match.Location, BranchSiteKind.Match, guarded.Arm)))
                    return null;
                var leaves = GuardLeaves.Of(guarded.Match.Arms[guarded.Arm].Guard!);
                if (key.OutcomeId / 2 >= leaves.Count) return null;
                var leaf = leaves[key.OutcomeId / 2];
                var (verdict, side) = key.OutcomeId % 2 == 0 ? ("always true", "false") : ("never true", "true");
                return (Report(fn.Name, leaf.Location,
                    $"{fn.Name}: guard condition (line {leaf.Location.Line}) is {verdict}: {Reason(outcome, $"that makes it {side}")}. Remove it."),
                    leaf.End);
            }
            default:
                return null;
        }
    }

    private static SourceLocation? EndOfBlockHolding(BoundNode? node, BoundIf ifs)
    {
        if (node is null) return null;
        if (node is BoundBlock { Form: BoundBlockForm.Block, End: { Column: > 1 } closing } block
            && block.Statements.Any(s => ReferenceEquals(s, ifs)))
            return new SourceLocation(closing.Line, closing.Column - 1);
        foreach (var child in HirWalk.Children(node))
            if (EndOfBlockHolding(child, ifs) is { } end)
                return end;
        return null;
    }

    private static CompilerDiagnostic Report(string name, SourceLocation at, string message) =>
        new(DiagnosticCodes.UnreachableOutcome, message, DiagnosticSeverity.Error, at)
        {
            Help = $"Z3 proves that no input of `{name}` reaches this code; a verify row cannot take it.",
        };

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
