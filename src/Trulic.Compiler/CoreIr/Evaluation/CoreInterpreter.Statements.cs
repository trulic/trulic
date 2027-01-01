using Trulic.Runtime.Internal;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>The statements of a body, and every <c>match</c> and <c>table</c>: each statement's prelude of hoisted
/// calls, its form, and each decision's live branches, tests, guards and values, in the order the emitted C# runs
/// them.</summary>
internal sealed partial class CoreInterpreter
{
    /// <summary>A body leaving with a value: its return, already the result the body's frame returns.</summary>
    internal readonly struct Completion(object? value)
    {
        public object? Value { get; } = value;
    }

    // ── Results a body returns ──────────────────────────────────────────────────────────────────────────────────

    internal static object? ResultOk(object? value, Frame frame) =>
        frame.HasErrorType ? Result.Ok<object?, object?>(value) : value;

    internal static object? ResultError(object? error, Frame frame) =>
        Result.Error<object?, object?>(PropagatedError(error, frame));

    /// <summary>A rejection at the error type of the body's function: a union of channels wraps it.</summary>
    internal static object? PropagatedError(object? error, Frame frame) =>
        frame.Function is { RejectsUnion: true } function ? IntoRejectionUnion(error, function) : error;

    internal static object IntoRejectionUnion(object? kind, CoreProgramFunction function)
    {
        switch (kind)
        {
            case EvaluatedRejectionUnion own when own.Union == function.UnionFullName:
                return own;
            case IRejectionUnion other:
                return IntoRejectionUnion(other.Kind, function);
        }
        var group = GroupOf(kind, function)
            ?? throw new ArgumentException($"The rejection is not one {function.Core.Name}Rejection carries.", nameof(kind));
        return new EvaluatedRejectionUnion(function.UnionFullName, group, $"{function.UnionFullName}+Variants+{group}", kind!);
    }

    private static readonly HashSet<string> RecordMemberNames = new(
        ["Value", "Kind", .. Naming.ReservedMemberNames.PositionalRecordMembers, .. Naming.ReservedMemberNames.HiddenObjectMembers],
        StringComparer.Ordinal);

    /// <summary>The record of the union that holds <paramref name="kind"/>: the group of the owner it belongs to.</summary>
    private static string? GroupOf(object? kind, CoreProgramFunction function)
    {
        var qualified = kind switch
        {
            EvaluatedCase @case => @case.Owner,
            EvaluatedInlineRejection inline => inline.Owner,
            _ => BuiltInCaseOf(kind)?.Union,
        };
        if (qualified is null || function.Channels?.Groups.FirstOrDefault(group => OwnedBy(group, qualified)) is not { } held)
            return null;
        var owner = held.Name;
        var taken = new HashSet<string>(function.UnionGroups, StringComparer.Ordinal);
        if (!RecordMemberNames.Contains(owner))
            return owner;
        var record = owner + "_";
        while (taken.Contains(record))
            record += "_";
        return record;
    }

    /// <summary>Whether a case or inline rejection of the owner <paramref name="qualified"/> (<c>Module.Name</c>) is a
    /// kind of <paramref name="group"/>, as the C# type test of the emitted case answers: by module and name.</summary>
    internal static bool OwnedBy(VariantDomain group, string qualified) =>
        string.Equals(group.Name, SimpleName(qualified), StringComparison.Ordinal)
        && (group.DeclaringModule is null or VariantDomains.BuiltInModule
            || string.Equals(qualified, $"{group.DeclaringModule}.{group.Name}", StringComparison.Ordinal));

    internal static string SimpleName(string qualified) =>
        qualified.LastIndexOf('.') is >= 0 and var dot ? qualified.Substring(dot + 1) : qualified;

    // ── Blocks and statements ───────────────────────────────────────────────────────────────────────────────────

    internal Completion? ExecBlock(CoreBlock block, Frame frame)
    {
        foreach (var statement in block.Statements)
        {
            if (ExecStatement(statement, frame) is { } done)
                return done;
        }
        return block.Result is { } result ? ExecResult(result, frame) : null;
    }

    private static void StoreLine(CoreNode node, Frame frame)
    {
        if (frame.RecordsLines && node.Origin.Location.Line > 0)
            frame.Line = node.Origin.Location.Line;
    }

    private Completion ExecResult(CoreExpr result, Frame frame)
    {
        StoreLine(result, frame);
        var stripped = Stripped(result);
        var direct = ReferenceEquals(stripped, result) && Propagates(result, frame);
        List<CoreExpr>? hoisted = null;
        try
        {
            if (HoistPrelude(result, frame, direct ? result : null, ref hoisted) is { } left)
                return left;
            if (stripped is CoreDecision { Kind: CoreDecisionKind.Match } statementMatch && IsStatementShaped(statementMatch))
                return MatchStatement(statementMatch, frame)
                    ?? throw Refuse(result, "a statement match at a body's end that falls through");
            if (stripped is CoreDecision { Kind: CoreDecisionKind.Match } valueMatch && ReferenceEquals(stripped, result))
                return DecisionReturn(valueMatch, frame);
            if (direct)
                return new Completion(Eval(result, frame));
            return new Completion(ResultOk(Eval(result, frame), frame));
        }
        finally
        {
            if (hoisted is not null)
                Release(hoisted, frame);
        }
    }

    private static bool IsStatementShaped(CoreDecision decision) =>
        decision.Branches.Any(branch => Stripped(branch.Body) switch
        {
            CoreBlock { Result: null } => true,
            CoreBlock { Statements.Length: > 0 } => true,
            CoreBlock { Result: { } inner } => Stripped(inner) is CoreDecision { Kind: CoreDecisionKind.Match } nested && IsStatementShaped(nested),
            _ => false,
        });

    private Completion? ExecStatement(CoreStmt statement, Frame frame)
    {
        StoreLine(statement, frame);
        var (root, exempt) = statement switch
        {
            CoreLet let => (let.Value, (CoreExpr?)null),
            CoreReturn ret => (ret.Value, ReferenceEquals(Stripped(ret.Value), ret.Value) && Propagates(ret.Value, frame) ? ret.Value : null),
            CoreReject reject => (reject.Error, null),
            CoreEmit emit => (emit.Event, null),
            CoreIf @if => (@if.Condition, null),
            CoreExprStatement { Expression: var expression } => (expression, null),
            _ => throw Refuse(statement, $"a {statement.GetType().Name} statement"),
        };
        List<CoreExpr>? hoisted = null;
        try
        {
            if (HoistPrelude(root, frame, exempt, ref hoisted) is { } left)
                return left;
            switch (statement)
            {
                case CoreLet let:
                    return ExecLet(let, frame);
                case CoreReturn ret:
                    return ExecReturn(ret.Value, frame, direct: exempt is not null);
                case CoreReject reject:
                    return ExecReject(reject.Error, frame);
                case CoreEmit emit:
                {
                    var value = UnwrapAlias(Eval(emit.Event, frame), AliasHopsOf(emit.Event.Type, frame.Analysis));
                    var intents = frame.Intents ?? throw Refuse(emit, "an `emit` in a body that gathers no events");
                    intents.Add(value as IDomainIntent ?? throw Refuse(emit, $"an emitted value that is no event"));
                    return null;
                }
                case CoreIf @if:
                    return ExecIf(@if, frame);
                case CoreExprStatement { Expression: var expression } when Stripped(expression) is CoreDecision { Kind: CoreDecisionKind.Match } match:
                    return MatchStatement(match, frame);
                case CoreExprStatement { Expression: var expression }:
                    if (frame.Hoisted?.ContainsKey(Stripped(expression)) != true)
                        Eval(expression, frame);
                    return null;
                default:
                    return null;
            }
        }
        finally
        {
            if (hoisted is not null)
                Release(hoisted, frame);
        }
    }

    /// <summary>Binds <paramref name="let"/>'s value, or gives the rejection of the decision branch it takes.</summary>
    private Completion? ExecLet(CoreLet let, Frame frame)
    {
        var stripped = Stripped(let.Value);
        object? value;
        if (stripped is CoreDecision decision && ReferenceEquals(stripped, let.Value)
            && !(decision.Kind == CoreDecisionKind.Table && DirectBoolean(decision)))
        {
            var join = let.Local.Type ?? decision.Type;
            var staged = Stage(decision, frame);
            var taken = Taken(staged, frame);
            RecordBranch(staged.Site, taken.SourceIndex);
            if (taken.Rejection() is { } reject)
                return ExecStatement(reject, frame);
            value = BranchAt(taken.Body, join, frame);
        }
        else
        {
            value = Eval(let.Value, frame);
        }
        value = Settle(value, let.Local.Type ?? let.Value.Type, frame.Analysis);
        frame.Bind(let.Local, value);
        RecordBinding(let.Local, value, frame, [], false);
        return null;
    }

    internal static void RecordBinding(CoreLocal local, object? value, Frame frame, string[] tags, bool redacts)
    {
        if (frame.Bindings is not { } ids || !ids.TryGetValue(local, out var id) || !VerificationContext.IsActive)
            return;
        VerificationContext.RecordBinding(id, local.SourceName, value, tags, redacts);
    }

    /// <summary><paramref name="value"/> at the host type of a typed slot, where C# converts a number implicitly.</summary>
    internal object? Settle(object? value, BoundType? type, ModuleAnalysis analysis)
    {
        if (value is null || type is null)
            return value;
        return (value, BuiltInNameOf(type, analysis), AliasHopsOf(type, analysis)) switch
        {
            (long whole, "Decimal", 0) => (decimal)whole,
            (long whole, "Rational", 0) => (Rational)whole,
            (decimal exact, "Rational", 0) => (Rational)exact,
            _ => value,
        };
    }

    private Completion ExecReturn(CoreExpr value, Frame frame, bool direct)
    {
        var stripped = Stripped(value);
        if (direct)
            return new Completion(Eval(value, frame));
        if (stripped is CoreDecision decision && ReferenceEquals(stripped, value) && !DirectBoolean(decision))
            return DecisionReturn(decision, frame);
        return new Completion(ResultOk(Eval(value, frame), frame));
    }

    private Completion ExecReject(CoreExpr error, Frame frame)
    {
        var hops = AliasHopsOf(error.Type, frame.Analysis);
        var written = UnwrapAlias(Eval(error, frame), hops > 0 && !IsAliasRejection(error, frame.Analysis) ? hops : 0);
        if (frame.HasErrorType)
            return new Completion(ResultError(written, frame));
        throw new InvalidOperationException("Unexpected rejection: " + written);
    }

    private bool IsAliasRejection(CoreExpr error, ModuleAnalysis analysis) =>
        error is CoreCaseConstruct { Owner: { } owner } && Resolve(owner, analysis) is { AliasHops: > 0 };

    private Completion? ExecIf(CoreIf @if, Frame frame)
    {
        var site = _sites.Of(@if);
        if (Condition(@if.Condition, frame))
        {
            RecordBranch(site, 1);
            return ExecBlock(@if.Then, frame);
        }
        RecordBranch(site, 0);
        return @if.Else is { } otherwise ? ExecBlock(otherwise, frame) : null;
    }

    // ── Hoisting ────────────────────────────────────────────────────────────────────────────────────────────────

    private static bool RejectsThroughCaller(CoreExpr value, Frame frame)
    {
        if (!frame.HasErrorType)
            return false;
        return value switch
        {
            CoreIntrinsicCall { Rejection.Failure: CoreCheckFailure.RejectsToCaller } => true,
            CoreCall { Target: not null, Callee.Rejects.Length: > 0 } => true,
            _ => false,
        };
    }

    private static bool RejectsOnAnyChannel(CoreExpr value) => value switch
    {
        CoreIntrinsicCall { Rejection.Failure: not CoreCheckFailure.None } => true,
        CoreCall { Callee.Rejects.Length: > 0 } => true,
        _ => false,
    };

    private static bool EmitsEvents(CoreExpr value) => value is CoreCall { Callee.Emits: true };

    private static bool Propagates(CoreExpr value, Frame frame) =>
        value is CoreCall or CoreIntrinsicCall
        && RejectsThroughCaller(value, frame)
        && frame.Function is not { RejectsUnion: true }
        && !(EmitsEvents(value) && frame.Intents is not null);

    /// <summary>Runs the prelude of the statement whose value is <paramref name="root"/> in the order
    /// <see cref="CoreEvaluationOrder.Prelude"/> gives, and holds each value it reads. Returns the completion of the
    /// first call that rejects.</summary>
    private Completion? HoistPrelude(CoreExpr root, Frame frame, CoreExpr? exempt, ref List<CoreExpr>? registered)
    {
        var key = new PreludeKey(root, exempt, frame.HasErrorType, frame.Intents is not null);
        if (!_preludes.TryGetValue(key, out var steps))
        {
            steps = CoreEvaluationOrder.Prelude(root, (node, subjectPosition) => Holds(root, node, frame, exempt, subjectPosition));
            _preludes[key] = steps;
        }
        if (steps.Count == 0)
            return null;
        registered ??= new List<CoreExpr>(steps.Count);
        for (var i = 0; i < steps.Count; i++)
        {
            if (Hoist(steps[i], frame, registered) is { } left)
                return left;
        }
        return null;
    }

    /// <summary>What a statement's prelude depends on besides the statement: the call it propagates whole, and
    /// whether the body has an error type and gathers events.</summary>
    private readonly record struct PreludeKey(CoreExpr Root, CoreExpr? Exempt, bool HasErrorType, bool Gathers);

    private sealed class PreludeKeyComparer : IEqualityComparer<PreludeKey>
    {
        public static readonly PreludeKeyComparer Instance = new();

        public bool Equals(PreludeKey x, PreludeKey y) =>
            ReferenceEquals(x.Root, y.Root) && ReferenceEquals(x.Exempt, y.Exempt)
            && x.HasErrorType == y.HasErrorType && x.Gathers == y.Gathers;

        public int GetHashCode(PreludeKey key) =>
            (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Root) * 31
             + (key.Exempt is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Exempt))) * 4
            + (key.HasErrorType ? 2 : 0) + (key.Gathers ? 1 : 0);
    }

    private readonly Dictionary<PreludeKey, IReadOnlyList<CoreEvaluationOrder.Step>> _preludes = new(PreludeKeyComparer.Instance);

    /// <summary>Whether the prelude holds <paramref name="node"/> for its effect: a call that rejects through the
    /// body's error type or emits into the body's events, or a <c>match</c> whose handled subject emits.</summary>
    private static bool Holds(CoreExpr root, CoreExpr node, Frame frame, CoreExpr? exempt, bool subjectPosition)
    {
        if (node is CoreDecision { Handled.SubjectEmits: true } && frame.Intents is not null && !ReferenceEquals(node, root))
            return true;
        if (node is not (CoreCall or CoreIntrinsicCall) || ReferenceEquals(node, exempt))
            return false;
        if (subjectPosition && RejectsOnAnyChannel(node))
            return false;
        return RejectsThroughCaller(node, frame) || (EmitsEvents(node) && frame.Intents is not null);
    }

    private Completion? Hoist(CoreEvaluationOrder.Step step, Frame frame, List<CoreExpr> registered)
    {
        var node = step.Node;
        if (step.Spill)
        {
            Hold(node, Eval(node, frame), frame, registered);
            return null;
        }
        if (node is CoreDecision handled)
        {
            Hold(handled, DecisionValue(handled, frame), frame, registered);
            return null;
        }
        var rejects = RejectsThroughCaller(node, frame);
        var emits = EmitsEvents(node) && frame.Intents is not null;
        var value = Eval(node, frame);
        if (rejects)
        {
            var result = ResultOf(value, node);
            if (result.IsError)
                return new Completion(ResultError(result.Error, frame));
            value = result.Value;
        }
        if (emits)
        {
            var outcome = value as DomainOutcome<object?> ?? throw Refuse(node, "an emitting call that gives no outcome");
            frame.Intents!.AddRange(outcome.Intents);
            value = outcome.Result;
        }
        Hold(node, value, frame, registered);
        return null;
    }

    private static void Hold(CoreExpr node, object? value, Frame frame, List<CoreExpr> registered)
    {
        frame.Hoisted ??= new Dictionary<CoreExpr, object?>(ReferenceComparer<CoreExpr>.Instance);
        frame.Hoisted[node] = value;
        registered.Add(node);
    }

    private static void Release(List<CoreExpr> registered, Frame frame)
    {
        if (frame.Hoisted is not { } hoisted)
            return;
        foreach (var node in registered)
            hoisted.Remove(node);
    }

    // ── Branches ────────────────────────────────────────────────────────────────────────────────────────────────

    internal static void RecordBranch(int site, int outcome)
    {
        if (site >= 0)
            VerificationContext.RecordBranch(site, outcome);
    }

    /// <summary>A condition, its <c>&amp;&amp;</c> and <c>||</c> leaves recorded where the body records branches.</summary>
    internal bool Condition(CoreExpr condition, Frame frame) =>
        condition is CoreBinary { Operator: CoreBinaryOperator.And or CoreBinaryOperator.Or }
            ? Guard(condition, frame)
            : AsBool(Eval(condition, frame), condition);

    /// <summary>A guard or a check's condition, each of its leaves recorded where the body records branches.</summary>
    internal bool Guard(CoreExpr guard, Frame frame)
    {
        var site = _sites.GuardOf(guard);
        if (site < 0)
            return AsBool(Eval(guard, frame), guard);
        return Spine(guard, frame, site);
    }

    private bool Spine(CoreExpr node, Frame frame, int site)
    {
        if (node is CoreBinary { Operator: CoreBinaryOperator.And or CoreBinaryOperator.Or } chain)
        {
            return chain.Operator == CoreBinaryOperator.And
                ? Spine(chain.Left, frame, site) && Spine(chain.Right, frame, site)
                : Spine(chain.Left, frame, site) || Spine(chain.Right, frame, site);
        }
        var leaf = _sites.LeafOf(node);
        var value = AsBool(Eval(node, frame), node);
        VerificationContext.RecordGuard(site, 2 * leaf, (2 * leaf) + 1, value);
        return value;
    }

    // ── Decisions ───────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class DecisionMeta
    {
        public required int Site { get; init; }
        public required CoreBranch[] Live { get; init; }
        public required bool IsDirectBoolean { get; init; }
        public required bool[] ReadsOnlyBelow { get; init; }
    }

    private readonly Dictionary<CoreDecision, DecisionMeta> _decisionMeta = new(ReferenceComparer<CoreDecision>.Instance);

    private DecisionMeta MetaOf(CoreDecision decision)
    {
        if (_decisionMeta.TryGetValue(decision, out var known))
            return known;
        var live = decision.Branches.Where(branch => !branch.Shadowed).ToArray();
        var readsOnlyBelow = new bool[decision.Scrutinees.Length];
        for (var i = 0; i < decision.Scrutinees.Length; i++)
            readsOnlyBelow[i] = ReadsOnlyBelowAliases(decision, decision.Scrutinees[i].Local);
        known = new DecisionMeta
        {
            Site = _sites.Of(decision),
            Live = live,
            IsDirectBoolean = ComputeDirectBoolean(decision, live),
            ReadsOnlyBelow = readsOnlyBelow,
        };
        _decisionMeta[decision] = known;
        return known;
    }

    internal static bool DirectBoolean(CoreDecision decision) =>
        ComputeDirectBoolean(decision, [.. decision.Branches.Where(branch => !branch.Shadowed)]);

    private static bool ComputeDirectBoolean(CoreDecision decision, CoreBranch[] live)
    {
        if (decision.Handled is not null || decision.Scrutinees.Length != 1 || decision.Branches.Length != 2 || live.Length != 2
            || decision.Scrutinees[0].Local.Type?.Identity is not BoundTypeIdentity.BuiltIn { Name: "Boolean" })
            return false;
        var hasTrue = false;
        var hasFalse = false;
        foreach (var branch in live)
        {
            if (branch is not { Test: CoreEqualsTest { Expected: CoreLiteral { Kind: LiteralKind.Boolean, Value: var value } }, Bindings.IsEmpty: true, Guard: null }
                || branch.Rejection() is not null)
                return false;
            if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) hasTrue = true;
            else if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) hasFalse = true;
        }
        return hasTrue && hasFalse;
    }

    /// <summary>A scrutinee as a decision holds it: its value and the type its tests read it at.</summary>
    internal readonly record struct Held(object? Value, BoundType? Type);

    private readonly struct Staged
    {
        public int Site { get; }
        public CoreBranch[] Live { get; }
        public bool SubjectEmits { get; }
        private readonly CoreLocal? _singleLocal;
        private readonly Held _singleHeld;
        private readonly Dictionary<CoreLocal, Held>? _many;

        public Staged(int site, CoreBranch[] live, CoreLocal singleLocal, Held singleHeld, bool subjectEmits)
        {
            Site = site;
            Live = live;
            _singleLocal = singleLocal;
            _singleHeld = singleHeld;
            _many = null;
            SubjectEmits = subjectEmits;
        }

        public Staged(int site, CoreBranch[] live, Dictionary<CoreLocal, Held> many, bool subjectEmits)
        {
            Site = site;
            Live = live;
            _singleLocal = null;
            _singleHeld = default;
            _many = many;
            SubjectEmits = subjectEmits;
        }

        public bool TryGetScrutinee(CoreLocal local, out Held held)
        {
            if (_many is not null)
                return _many.TryGetValue(local, out held);
            if (ReferenceEquals(_singleLocal, local))
            {
                held = _singleHeld;
                return true;
            }
            held = default;
            return false;
        }
    }

    private Staged Stage(CoreDecision decision, Frame frame)
    {
        var meta = MetaOf(decision);
        var subjectEmits = decision.Handled is { SubjectEmits: true };
        if (decision.Scrutinees.Length == 1)
        {
            var scrutinee = decision.Scrutinees[0];
            var held = EvalScrutinee(decision, scrutinee, meta.ReadsOnlyBelow[0], frame);
            return new Staged(meta.Site, meta.Live, scrutinee.Local, held, subjectEmits);
        }
        var scrutinees = new Dictionary<CoreLocal, Held>(decision.Scrutinees.Length, ReferenceComparer<CoreLocal>.Instance);
        for (var i = 0; i < decision.Scrutinees.Length; i++)
        {
            var scrutinee = decision.Scrutinees[i];
            scrutinees[scrutinee.Local] = EvalScrutinee(decision, scrutinee, meta.ReadsOnlyBelow[i], frame);
        }
        return new Staged(meta.Site, meta.Live, scrutinees, subjectEmits);
    }

    private Held EvalScrutinee(CoreDecision decision, CoreScrutinee scrutinee, bool readsOnlyBelow, Frame frame)
    {
        var heldType = decision.Handled is null ? scrutinee.Local.Type : null;
        var value = Eval(scrutinee.Value, frame);
        if (heldType is not null && readsOnlyBelow
            && Resolve(heldType, frame.Analysis) is { AliasHops: > 0, Base: { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 } scalar } resolved)
        {
            value = UnwrapAlias(value, resolved.AliasHops);
            heldType = scalar;
        }
        if (decision.Handled is null && scrutinee.Local.Type?.Identity is BoundTypeIdentity.BuiltIn { Name: "Integer" })
            value = AsLong(value, scrutinee);
        frame.Bind(scrutinee.Local, value);
        if (decision.Handled is { SubjectEmits: true } && frame.Intents is not null && value is Result<object?, object?> { IsError: false } subject)
            frame.Intents.AddRange((subject.Value as DomainOutcome<object?> ?? throw Refuse(scrutinee, "an emitting subject that gives no outcome")).Intents);
        return new Held(value, heldType);
    }

    private static bool ReadsOnlyBelowAliases(CoreDecision decision, CoreLocal scrutinee)
    {
        var below = 0;
        var reads = 0;
        foreach (var branch in decision.Branches)
        {
            IEnumerable<CoreNode> roots = [branch.Test, .. branch.Bindings];
            foreach (var node in roots.SelectMany(CoreWalk.DescendantsAndSelf))
            {
                var under = node switch
                {
                    CoreConversion { Conversion: BoundConversionKind.ToBase, Operand: CoreLocalRef { Local: var converted } } => converted,
                    CoreCompareTest { Value: CoreLocalRef { Local: var compared } } => compared,
                    CoreEqualsTest { Value: CoreLocalRef { Local: var equated } } => equated,
                    _ => null,
                };
                if (under == scrutinee)
                    below++;
                if (node is CoreLocalRef { Local: var read } && read == scrutinee)
                    reads++;
            }
        }
        return reads == below && below > 0;
    }

    /// <summary>Whether <paramref name="branch"/> takes its value: its test, each value it binds, then its guard.</summary>
    private bool BranchHolds(CoreBranch branch, Staged staged, Frame frame)
    {
        var tests = new BranchTests(this, staged, frame);
        if (!tests.Holds(branch.Test))
            return false;
        foreach (var binding in branch.Bindings)
        {
            if (binding.Local.SourceName == "_")
                continue;
            frame.Bind(binding.Local, tests.Read(binding.Value).Value);
        }
        return branch.Guard is not { } guard || Guard(guard, frame);
    }

    private static InvalidOperationException NonExhaustive() => new("Non-exhaustive match");

    private Completion? MatchStatement(CoreDecision decision, Frame frame)
    {
        var staged = Stage(decision, frame);
        foreach (var branch in staged.Live)
        {
            if (!BranchHolds(branch, staged, frame))
                continue;
            RecordBranch(staged.Site, branch.SourceIndex);
            return ArmBody(branch.Body, frame);
        }
        throw NonExhaustive();
    }

    private Completion? ArmBody(CoreExpr core, Frame frame)
    {
        var lowered = Stripped(core);
        if (lowered is CoreBlock { Statements.Length: 0, Result: { } value } wrapper && value.Origin.Location == wrapper.Origin.Location)
            lowered = value;
        if (lowered is CoreBlock block)
            return ExecBlock(block, frame);
        return ExecStatement(new CoreExprStatement(lowered.Origin, lowered), frame);
    }

    private Completion DecisionReturn(CoreDecision decision, Frame frame)
    {
        if (decision.IsFold) return new Completion(ResultOk(FoldValue(decision, frame), frame));
        var staged = Stage(decision, frame);
        var taken = Taken(staged, frame);
        RecordBranch(staged.Site, taken.SourceIndex);
        if (taken.Rejection() is { } reject)
            return ExecStatement(reject, frame) ?? throw Refuse(reject, "a `reject` that gives no rejection");
        return new Completion(ResultOk(BranchAt(taken.Body, decision.Type, frame), frame));
    }

    /// <summary>The first live branch whose test and guard hold.</summary>
    private CoreBranch Taken(Staged staged, Frame frame)
    {
        foreach (var branch in staged.Live)
        {
            if (BranchHolds(branch, staged, frame))
                return branch;
        }
        throw NonExhaustive();
    }

    private object? StagedDecision(CoreDecision decision, Frame frame, Func<CoreExpr, Frame, object?> arm)
    {
        var staged = Stage(decision, frame);
        foreach (var branch in staged.Live)
        {
            if (!BranchHolds(branch, staged, frame))
                continue;
            RecordBranch(staged.Site, branch.SourceIndex);
            return arm(branch.Body, frame);
        }
        throw NonExhaustive();
    }

    private object? DecisionValue(CoreDecision decision, Frame frame)
    {
        if (decision.IsFold) return FoldValue(decision, frame);
        var meta = MetaOf(decision);
        if (meta.IsDirectBoolean)
        {
            var subject = AsBool(Eval(decision.Scrutinees[0].Value, frame), decision);
            foreach (var branch in meta.Live)
            {
                var tested = string.Equals(((CoreLiteral)((CoreEqualsTest)branch.Test).Expected).Value, "true", StringComparison.OrdinalIgnoreCase);
                if (tested != subject)
                    continue;
                RecordBranch(meta.Site, branch.SourceIndex);
                return BranchAt(branch.Body, decision.Type, frame);
            }
            throw Refuse(decision, "a Boolean decision no arm of which matches");
        }
        var staged = Stage(decision, frame);
        var taken = Taken(staged, frame);
        RecordBranch(staged.Site, taken.SourceIndex);
        return AtLocalResult(BranchAt(taken.Body, decision.Type, frame), decision.Type, frame);
    }

    /// <summary>A value-position decision runs as a local function typed at its join: an arm that lands a
    /// scalar alias the join does not carry gives up the alias layers there, so a later landing checks
    /// them again, as in the emitted C#.</summary>
    private object? AtLocalResult(object? value, BoundType? join, Frame frame)
    {
        if (value is not EvaluatedAlias || join is null || join.Identity is BoundTypeIdentity.BuiltIn { Name: "Result" }
            || Resolve(join, frame.Analysis) is not { Base: { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 } } resolved)
            return value;
        var layers = 0;
        for (var held = value; held is EvaluatedAlias alias; held = alias.Value)
            layers++;
        return layers > resolved.AliasHops ? UnwrapAlias(value, layers - resolved.AliasHops) : value;
    }

    // ── Tests ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The tests of one branch over the values a decision holds.</summary>
    private readonly struct BranchTests(CoreInterpreter interpreter, Staged staged, Frame frame)
    {
        private ModuleAnalysis Analysis => frame.Analysis;

        public bool Holds(CoreTest test)
        {
            switch (test)
            {
                case CoreTrue:
                    return true;
                case CoreAll all:
                    foreach (var each in all.Tests)
                    {
                        if (!Holds(each))
                            return false;
                    }
                    return true;
                case CoreCaseTest @case:
                {
                    var value = WrapperValue(Into(Read(@case.Value)));
                    return IsCase(value.Value, @case.Owner, @case.Case, value.Type, @case, Analysis);
                }
                case CoreTypeCaseTest typeCase:
                {
                    var value = WrapperValue(Into(Read(typeCase.Value)));
                    return typeCase.CaseType is { } caseType
                        ? HeldIs(value.Value, value.Type, caseType, Analysis, typeCase)
                        : throw Refuse(typeCase, "a type case of no type");
                }
                case CoreEnumTest member:
                {
                    var value = Into(Read(member.Value)).Value;
                    return value is EvaluatedEnum evaluated
                        ? string.Equals(evaluated.Member, member.Member, StringComparison.Ordinal)
                        : throw Refuse(member, $"an enum test of {Kind(value)}");
                }
                case CoreOptionTest option:
                    return AsOption(Into(Read(option.Value)).Value, option).IsSome == option.IsSome;
                case CoreResultTest result:
                    return ResultOf(Read(result.Value).Value, result).IsError == result.IsError;
                case CoreEqualsTest equals:
                    return interpreter.EqualsCondition(Into(Read(equals.Value)), equals.Expected, frame);
                case CoreCompareTest compare:
                    return interpreter.CompareCondition(Into(Read(compare.Value)), compare.Operator, compare.Operand, frame);
                default:
                    throw Refuse(test, $"a {test.GetType().Name} test");
            }
        }

        public Held Read(CoreExpr value)
        {
            switch (value)
            {
                case CoreLocalRef local:
                    return staged.TryGetScrutinee(local.Local, out var held)
                        ? held
                        : throw Refuse(value, $"{local.Local} is no scrutinee of the decision");
                case CorePayload payload:
                {
                    var narrowed = WrapperValue(Into(Read(payload.Value)));
                    var field = payload.Field ?? throw Refuse(payload, "a payload read that names no field");
                    return new Held(ReadMember(narrowed.Value, field, payload), payload.Type);
                }
                case CoreNarrowed narrowed:
                {
                    // A named case stays a value of its union, which an arm may give as it is.
                    var inner = Into(Read(narrowed.Value));
                    if (inner.Value is not EvaluatedTypeUnion { Value: EvaluatedCase })
                        inner = WrapperValue(inner);
                    return new Held(inner.Value, narrowed.Type ?? inner.Type);
                }
                case CoreConversion { Conversion: BoundConversionKind.ToBase } conversion:
                    return UnwrapAliasesTo(Read(conversion.Operand), conversion.Type);
                case CoreOptionValue option:
                    return new Held(AsOption(Into(Read(option.Option)).Value, option).Value, option.Type);
                case CoreResultValue result:
                {
                    var success = ResultOf(Read(result.Result).Value, result).Value;
                    if (staged.SubjectEmits)
                        success = (success as DomainOutcome<object?> ?? throw Refuse(result, "an emitting subject that gives no outcome")).Result;
                    return new Held(success, result.Type);
                }
                case CoreResultError error:
                    return new Held(ResultOf(Read(error.Result).Value, error).Error, Unaliased(error.Type));
                case CoreRejectionKind kind:
                    return new Held(Read(kind.Rejection).Value is IRejectionUnion union ? union.Kind : throw Refuse(kind, "the kind of no union"), Unaliased(kind.Type));
                case CoreMember member:
                    return MemberRead(Read(member.Object), member.Member, member.Type, member);
                case CoreIntrinsicCall { Form: CoreCallForm.Property, Arguments: [var receiver] } read:
                    return MemberRead(Read(receiver), read.Name, read.Type, read);
                default:
                    throw Refuse(value, $"a {value.GetType().Name} read in an arm's test");
            }
        }

        private BoundType? Unaliased(BoundType? type) =>
            type is not null && interpreter.Resolve(type, Analysis) is { AliasHops: > 0 } ? null : type;

        private Held Into(Held value) =>
            value.Type is { } type && interpreter.Resolve(type, Analysis) is { AliasHops: > 0 } resolved
                ? new Held(UnwrapAlias(value.Value, resolved.AliasHops), resolved.Base)
                : value;

        private Held UnwrapAliasesTo(Held value, BoundType? target)
        {
            if (value.Type is null || target is null || interpreter.Resolve(value.Type, Analysis) is not { AliasHops: > 0 } resolved)
                return value with { Type = target ?? value.Type };
            for (var i = 0; i < resolved.AliasPath.Count; i++)
            {
                if (ModuleAnalysis.SameType(resolved.AliasPath[i], target))
                    return i == 0 ? value : new Held(UnwrapAlias(value.Value, i), target);
            }
            return Into(value);
        }

        private Held MemberRead(Held receiver, string member, BoundType? memberType, CoreNode at)
        {
            if (member == "Value" && receiver.Type is { } aliasType
                && interpreter.Resolve(aliasType, Analysis) is { AliasHops: > 0 } alias
                && Analysis.ResolvedDeclarationOf(alias.Base) is not { IsRecord: true })
                return new Held(UnwrapAlias(receiver.Value, 1), memberType);
            var below = Into(receiver);
            if (below.Type is { } scalar && ScalarMemberPatterns.ScalarOf(scalar, Analysis) is not null)
                throw Refuse(at, $"the member {member} of a scalar in an arm's test");
            return new Held(interpreter.ReadMember(below.Value, member, at, below.Type), memberType);
        }

        private Held WrapperValue(Held value) =>
            value is { Type.Identity: BoundTypeIdentity.Case, Value: EvaluatedTypeUnion narrowed } ? new Held(narrowed.Value, narrowed.CaseType ?? value.Type)
            : value.Type is { } type && Analysis.ResolvedDeclarationOf(type) is { Kind: TypeDeclarationKind.Union, TypeCaseCount: > 0 }
                ? value.Value is EvaluatedTypeUnion union ? new Held(union.Value, union.CaseType)
                    : throw Refuse($"a type union held as {Kind(value.Value)}")
                : value;
    }

    /// <summary>Whether <paramref name="value"/> is the case <paramref name="caseName"/> of its union.</summary>
    private static bool IsCase(object? value, BoundType? owner, string caseName, BoundType? tested, CoreNode at, ModuleAnalysis analysis)
    {
        if (value is OpaqueValue)
            throw OpaqueValue.Read();
        var union = tested is not null && owner is not null && tested.Identity == owner.Identity ? tested : owner ?? tested
            ?? throw Refuse(at, $"the case {caseName} is tested with no union");
        var caseType = analysis.CaseTypeOf(union, caseName, analysis.VariantInjectionScope());
        if (caseType is { Identity: not BoundTypeIdentity.Case })
            return HeldIs(value, tested, caseType, analysis, at);
        if (union.Identity is BoundTypeIdentity.BuiltIn { Name: var builtIn })
            return BuiltInCaseOf(value) is { } held ? held == (builtIn, caseName)
                : throw Refuse(at, $"a case of the built-in {union.Name.Head}");
        var unionKey = union.Identity is BoundTypeIdentity.Declared declared ? $"{declared.ModuleName}.{declared.Name}" : null;
        return value switch
        {
            EvaluatedCase @case => string.Equals(@case.CaseName, caseName, StringComparison.Ordinal)
                && (unionKey is null || string.Equals(@case.Owner, unionKey, StringComparison.Ordinal)),
            EvaluatedInlineRejection inline => string.Equals(inline.Variant, caseName, StringComparison.Ordinal)
                && (unionKey is null || string.Equals(inline.Owner, unionKey, StringComparison.Ordinal)),
            _ when analysis.VariantDomainOf(union, analysis.VariantInjectionScope()) is { HasTypeCases: true } => false,
            _ => throw Refuse(at, $"a case test of {Kind(value)}"),
        };
    }

    /// <summary>Whether <paramref name="value"/>, held as <paramref name="held"/>, is a value of
    /// <paramref name="type"/>. Two types of one generic head hold values that <see cref="ValueIs"/> cannot tell
    /// apart, so their arguments decide.</summary>
    internal static bool HeldIs(object? value, BoundType? held, BoundType type, ModuleAnalysis analysis, CoreNode at) =>
        ValueIs(value, type, analysis, at)
        && (type.TypeArguments.Count == 0 || held is null || held.Identity != type.Identity || ModuleAnalysis.SameType(held, type));

    /// <summary>Whether <paramref name="value"/> is a value of <paramref name="type"/>, as a C# type test of the
    /// emitted type answers.</summary>
    internal static bool ValueIs(object? value, BoundType type, ModuleAnalysis analysis, CoreNode at)
    {
        if (value is null)
            return false;
        if (value is OpaqueValue)
            throw OpaqueValue.Read();
        switch (type.Identity)
        {
            case BoundTypeIdentity.BuiltIn { Name: var name } when type.TypeArguments.Count == 0:
                return name switch
                {
                    "Integer" => value is long,
                    "Decimal" => value is decimal,
                    "Rational" => value is Rational,
                    "String" => value is string,
                    "Boolean" => value is bool,
                    "Uuid" => value is Guid,
                    "Bytes" => value is TrulicBytes,
                    "Locale" => value is Locale,
                    _ => IsTimeValueOf(name, value) ?? throw Refuse(at, $"a type test of the built-in {name}"),
                };
            case BoundTypeIdentity.BuiltIn { Name: "List" }:
                return value is TrulicList<object?>;
            case BoundTypeIdentity.BuiltIn { Name: "Option" }:
                return value is Option<object?>;
            case BoundTypeIdentity.BuiltIn { Name: "Map" }:
                return value is TrulicMap<object, object?>;
            case BoundTypeIdentity.BuiltIn { Name: "Set" }:
                return value is TrulicSet<object>;
            case BoundTypeIdentity.BuiltIn { Name: MapEntry.TypeName }:
                return value is KeyValuePair<object, object?>;
            case BoundTypeIdentity.Declared when TraitConformance.TraitOf(type, analysis) is not null:
                return value is EvaluatedRecord held && TraitConformance.Declares(DeclaredTypeOf(held, type.Location), type, analysis);
            case BoundTypeIdentity.Declared declared:
            {
                var key = $"{declared.ModuleName}.{declared.Name}";
                return value switch
                {
                    EvaluatedRecord record => record.Declaration == key,
                    EvaluatedAlias alias => alias.Declaration == key,
                    EvaluatedTypeUnion union => union.Declaration == key,
                    EvaluatedEnum @enum => @enum.Declaration == key,
                    EvaluatedCase @case => @case.Owner == key,
                    _ => false,
                };
            }
            case BoundTypeIdentity.Case @case:
                return value is EvaluatedCase evaluated
                    && evaluated.Owner == $"{@case.ModuleName}.{@case.UnionName}" && evaluated.CaseName == @case.CaseName;
            default:
                throw Refuse(at, $"a type test of {type.Name.Head}");
        }
    }

    private static BoundType DeclaredTypeOf(EvaluatedRecord record, SourceLocation at)
    {
        var dot = record.Declaration.LastIndexOf('.');
        var name = record.Declaration.Substring(dot + 1);
        return BoundType.Made(name, new BoundTypeIdentity.Declared(record.Declaration.Substring(0, dot), name), [], at);
    }

    private readonly record struct PatternConstant(LiteralKind Kind, string Raw, bool Negated);

    private static PatternConstant? PatternLiteral(CoreExpr lowered) => lowered switch
    {
        CoreConversion conversion => PatternLiteral(conversion.Operand),
        CoreLanding landing => PatternLiteral(landing.Operand),
        CoreLiteral literal => new PatternConstant(literal.Kind, literal.Value, Negated: false),
        CoreUnary { Operator: CoreUnaryOperator.Negate, Operand: var operand } when PatternLiteral(operand) is { Negated: false } inner =>
            inner with { Negated = true },
        _ => null,
    };

    /// <summary>The value a constant pattern compares against, as C# types the literal.</summary>
    private static object? ConstantValue(PatternConstant constant, CoreNode at)
    {
        object? value = constant.Kind switch
        {
            LiteralKind.String => constant.Raw,
            LiteralKind.Integer => long.TryParse(constant.Raw, out var whole)
                ? whole > int.MaxValue || whole < int.MinValue ? whole : (object)(int)whole
                : throw Refuse(at, $"the whole number {constant.Raw}"),
            LiteralKind.Decimal => Rational.ParseExact(constant.Raw),
            LiteralKind.Boolean => string.Equals(constant.Raw, "true", StringComparison.OrdinalIgnoreCase),
            _ => throw Refuse(at, $"a {constant.Kind} pattern"),
        };
        if (!constant.Negated)
            return value;
        return value switch
        {
            int small => (object)(-small),
            long whole => checked(-whole),
            Rational rational => -rational,
            _ => throw Refuse(at, "a negated pattern of no number"),
        };
    }

    private static BigInteger? WholeNumber(PatternConstant constant)
    {
        BigInteger value;
        switch (constant.Kind)
        {
            case LiteralKind.Integer when BigInteger.TryParse(
                constant.Raw, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out value):
                break;
            case LiteralKind.HexByte when constant.Raw.TrimStart('+', '-') is { Length: >= 3 } magnitude
                && magnitude.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && BigInteger.TryParse(
                    "0" + magnitude.Substring(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out value):
                if (constant.Raw.StartsWith("-", StringComparison.Ordinal))
                    value = -value;
                break;
            default:
                return null;
        }
        return constant.Negated ? -value : value;
    }

    private string? PatternNumericType(BoundType? target, ModuleAnalysis analysis)
    {
        var name = target is null ? null : Resolve(target, analysis)?.Base.Name.Head ?? target.Name.Head;
        return name is not null && Analysis.Binding.ConversionLattice.IsNumeric(name) ? name : null;
    }

    private static bool Holds(int order, CoreBinaryOperator op) => op switch
    {
        CoreBinaryOperator.Less => order < 0,
        CoreBinaryOperator.LessOrEqual => order <= 0,
        CoreBinaryOperator.Greater => order > 0,
        CoreBinaryOperator.GreaterOrEqual => order >= 0,
        CoreBinaryOperator.Equal => order == 0,
        CoreBinaryOperator.NotEqual => order != 0,
        _ => throw Refuse($"`{op}` is no comparison a pattern makes"),
    };

    private bool? NumericCondition(Held value, CoreBinaryOperator op, PatternConstant constant, ModuleAnalysis analysis, CoreNode at)
    {
        if (PatternNumericType(value.Type, analysis) is not { } numericType
            || constant.Kind is not (LiteralKind.Integer or LiteralKind.Decimal) && constant is not { Kind: LiteralKind.HexByte, Negated: false })
            return null;
        var whole = WholeNumber(constant);
        if (numericType == "Integer" && whole is { } exact && exact >= long.MinValue && exact <= long.MaxValue)
        {
            var literal = (long)exact;
            if (op == CoreBinaryOperator.Equal)
                return value.Value is long held && held == literal;
            return Holds(CompareHost(value.Value is int small ? (long)small : value.Value, literal, at), op);
        }
        var digits = whole?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? constant.Raw;
        var sign = whole is null && constant.Negated ? "-" : "";
        return Holds(ToRational(value.Value, at).CompareTo(Rational.ParseExact(sign + digits)), op);
    }

    private bool EqualsCondition(Held value, CoreExpr expected, Frame frame)
    {
        if (value.Value is OpaqueValue)
            throw OpaqueValue.Read();
        if (PatternLiteral(expected) is { } literal)
        {
            if (NumericCondition(value, CoreBinaryOperator.Equal, literal, frame.Analysis, expected) is { } numeric)
                return numeric;
            var constant = ConstantValue(literal, expected);
            return literal.Negated
                ? Equals(value.Value, constant)
                : ConstantPattern(value.Value, constant);
        }
        if (ComputedCondition(value, CoreBinaryOperator.Equal, expected, frame) is { } computed)
            return computed;
        return EvaluatedObject.ValuesEqual(value.Value, Eval(expected, frame));
    }

    /// <summary>A C# constant pattern: the value converts to the constant's type and equals it.</summary>
    private static bool ConstantPattern(object? value, object? constant) => (value, constant) switch
    {
        (long held, int small) => held == small,
        (long held, long whole) => held == whole,
        (string held, string text) => string.Equals(held, text, StringComparison.Ordinal),
        (bool held, bool truth) => held == truth,
        _ => Equals(value, constant),
    };

    private bool CompareCondition(Held value, CoreBinaryOperator op, CoreExpr operand, Frame frame)
    {
        if (PatternLiteral(operand) is { } literal)
        {
            if (NumericCondition(value, op, literal, frame.Analysis, operand) is { } numeric)
                return numeric;
            var constant = ConstantValue(literal, operand);
            return Holds(CompareHost(value.Value, constant is int small ? (long)small : constant, operand), op);
        }
        if (ComputedCondition(value, op, operand, frame) is { } computed)
            return computed;
        return Holds(CompareHost(value.Value, Eval(operand, frame), operand), op);
    }

    private bool? ComputedCondition(Held value, CoreBinaryOperator op, CoreExpr operand, Frame frame) =>
        PatternNumericType(value.Type, frame.Analysis) is null
            ? null
            : Holds(ToRational(ScalarRead(value.Type, value.Value, frame.Analysis), operand)
                .CompareTo(ToRational(ScalarValue(Stripped(operand), frame), operand)), op);
}
