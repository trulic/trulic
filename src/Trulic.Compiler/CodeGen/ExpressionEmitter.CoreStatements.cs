using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes the statements of a body, and every <c>match</c> and <c>table</c>, from the core IR alone: each
/// statement's form, the call a statement propagates the rejection of, the calls its prelude writes into temporaries,
/// and each decision's live branches, tests, guards and values.</summary>
internal sealed partial class ExpressionEmitSession
{
    /// <summary>What the returns of one body build: the success and error types of its result, the functions whose
    /// rejections propagate through it, and the temporaries it has numbered.</summary>
    internal sealed class StatementFrame(
        string? returnType, string? errorType, IReadOnlyDictionary<string, string>? rejectingFunctions, int firstTemp = 0)
    {
        public string? ReturnType { get; } = returnType;

        public string? ErrorType { get; } = errorType;

        public IReadOnlyDictionary<string, string>? RejectingFunctions { get; } = rejectingFunctions;

        /// <summary>The number the next temporary of the body takes.</summary>
        public int Temps { get; set; } = firstTemp;
    }

    /// <summary>Whether the body being written gathers the events its calls emit.</summary>
    private bool _intentsBagInScope;

    internal void SetIntentsBagInScope(bool inScope) => _intentsBagInScope = inScope;

    /// <summary>A value a decision binds once before its tests: its C# type, name and value, and a statement that
    /// follows the binding.</summary>
    private readonly record struct OrderedSubject(string Type, string Name, string Value, string? AfterBind = null);

    private static void WriteSubjects(IndentedCodeWriter writer, IReadOnlyList<OrderedSubject> subjects)
    {
        foreach (var subject in subjects)
        {
            writer.WriteRenderedLine($"{subject.Type} {subject.Name} = {subject.Value};");
            if (subject.AfterBind is not null)
                writer.WriteRenderedLine(subject.AfterBind);
        }
    }

    /// <summary><paramref name="core"/> without the conversion or the landing of the slot it fills.</summary>
    private static CoreExpr Unwrapped(CoreExpr core) => core switch
    {
        CoreConversion conversion => Unwrapped(conversion.Operand),
        CoreLanding landing => Unwrapped(landing.Operand),
        _ => core,
    };

    /// <summary>Writes <paramref name="block"/> in <paramref name="body"/>.</summary>
    internal void WriteCoreBlock(CoreEmitContext body, CoreBlock block, StatementFrame frame)
    {
        using var scope = InBody(body);
        foreach (var statement in block.Statements)
            WriteCoreStatement(body, statement, frame);
        if (block.Result is { } result)
            WriteCoreResult(body, result, frame);
    }

    /// <summary>The node under the conversions and the landing of the slot it fills.</summary>
    private static CoreExpr Stripped(CoreExpr core) => Unwrapped(core);

    /// <summary>Whether <paramref name="value"/> is a call that rejects through the body's own error type.</summary>
    private bool CoreRejectsThroughCaller(CoreExpr value, StatementFrame frame)
    {
        if (frame.ErrorType is null)
            return false;
        var currentErrorName = _rejectsSourceName ?? frame.ErrorType;
        switch (value)
        {
            case CoreIntrinsicCall { Rejection: { Failure: CoreCheckFailure.RejectsToCaller, Error: var union } }:
                return _callerChannels is { } channels
                    ? TemporalRejection.IsCarriedBy(union, channels)
                    : string.Equals(union, currentErrorName, StringComparison.Ordinal);
            case CoreCall { Target: { } target, Callee: { Rejects.Length: > 0 } }:
                return CarriesTheCallersChannel(target.Name, currentErrorName, frame.RejectingFunctions);
            default:
                return false;
        }
    }

    /// <summary>Whether the function <paramref name="calleeName"/> rejects through the channels of the body being
    /// written: every channel it rejects through is one the body's error type carries.</summary>
    private bool CarriesTheCallersChannel(string calleeName, string currentErrorType, IReadOnlyDictionary<string, string>? rejectingFunctions)
    {
        if (_visibleRejects is null)
            return rejectingFunctions?.TryGetValue(calleeName, out var projectWide) == true && projectWide == currentErrorType;
        if (!_visibleRejects.TryGetValue(calleeName, out var callee))
            return false;
        if (CalleeChannelsIncluded(calleeName) is { } included)
            return included;
        if (callee.TypeName != currentErrorType)
            return false;
        if (VariantDomains.IsBuiltInErrorName(currentErrorType)
            || string.Equals(currentErrorType, "ExternFault", StringComparison.Ordinal))
            return true;
        var callerOwner = _emittingDomains?.DomainOf(currentErrorType)?.DeclaringModule;
        return callee.DeclaringModule is not null && callerOwner is not null
            && string.Equals(callee.DeclaringModule, callerOwner, StringComparison.Ordinal);
    }

    private static bool CoreRejectsOnAnyChannel(CoreExpr value) => value switch
    {
        CoreIntrinsicCall { Rejection: { Failure: not CoreCheckFailure.None } } => true,
        CoreCall { Callee.Rejects.Length: > 0 } => true,
        _ => false,
    };

    private static bool CoreEmitsEvents(CoreExpr value) => value is CoreCall { Callee.Emits: true };

    /// <summary>Whether the statement that holds <paramref name="value"/> returns or holds the result of the call
    /// itself, its rejection propagating through the body's result.</summary>
    private bool CorePropagates(CoreExpr value, StatementFrame frame) =>
        value is CoreCall or CoreIntrinsicCall
        && CoreRejectsThroughCaller(value, frame)
        && !NeedsChannelConversion
        && !(CoreEmitsEvents(value) && _intentsBagInScope);

    /// <summary>Writes each call under <paramref name="root"/> that rejects through the body's error type, or emits,
    /// into a temporary of its own, and returns the values it hoisted; each reads its temporary until released.</summary>
    private List<CoreExpr> WriteCoreHoistPrelude(IndentedCodeWriter writer, CoreExpr root, StatementFrame frame, CoreExpr? exempt)
    {
        var registered = new List<CoreExpr>();
        try
        {
            CoreHoist(writer, root, root, frame, exempt, registered, subjectPosition: false);
        }
        catch
        {
            ReleaseCoreHoisted(registered);
            throw;
        }
        return registered;
    }

    private void CoreHoist(
        IndentedCodeWriter writer, CoreExpr root, CoreExpr node, StatementFrame frame, CoreExpr? exempt,
        List<CoreExpr> registered, bool subjectPosition)
    {
        foreach (var child in UnconditionalChildren(node))
            CoreHoist(writer, root, child, frame, exempt, registered,
                subjectPosition: node is CoreDecision { Handling: not null });

        if (node is CoreDecision { Handling.SubjectEmits: true } handled && _intentsBagInScope && !ReferenceEquals(node, root))
        {
            var temp = $"@__trulic_r{frame.Temps++}";
            var text = DecisionValue(handled);
            writer.WriteRenderedLine($"{CoreTypeName(handled.Type)} {temp} = {text};");
            Hold(handled, temp, registered);
            return;
        }
        if (node is not (CoreCall or CoreIntrinsicCall) || ReferenceEquals(node, exempt))
            return;
        if (subjectPosition && CoreRejectsOnAnyChannel(node))
            return;
        var rejects = CoreRejectsThroughCaller(node, frame);
        var emits = CoreEmitsEvents(node) && _intentsBagInScope;
        if (!rejects && !emits)
            return;
        var hoisted = $"@__trulic_r{frame.Temps++}";
        var written = Value(node);
        var type = CoreTypeName(node.Type);
        if (emits) type = $"{EmittedTypeNames.DomainOutcome}<{type}>";
        if (rejects) type = $"{EmittedTypeNames.Result}<{type}, {frame.ErrorType}>";
        if (rejects && NeedsChannelConversion) type = "var";
        writer.WriteRenderedLine($"{type} {hoisted} = {written};");
        var value = hoisted;
        if (rejects)
        {
            writer.WriteRenderedLine($"if ({hoisted}.IsError) return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{frame.ReturnType}, {frame.ErrorType}>({PropagatedError(hoisted + ".Error", frame.ErrorType)})")};");
            value += ".Value";
        }
        if (emits)
        {
            writer.WriteLine($"__intents.AddRange({value}.Intents);");
            value += ".Result";
        }
        Hold(node, value, registered);
    }

    private void Hold(CoreExpr node, string text, List<CoreExpr> registered)
    {
        _coreHoisted ??= new Dictionary<CoreExpr, string>(CoreReferenceComparer.Instance);
        _coreHoisted[node] = text;
        registered.Add(node);
    }

    private void ReleaseCoreHoisted(List<CoreExpr> registered)
    {
        if (_coreHoisted is null)
            return;
        foreach (var node in registered)
            _coreHoisted.Remove(node);
    }

    private sealed class CoreReferenceComparer : IEqualityComparer<CoreExpr>
    {
        public static readonly CoreReferenceComparer Instance = new();

        public bool Equals(CoreExpr? x, CoreExpr? y) => ReferenceEquals(x, y);

        public int GetHashCode(CoreExpr obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>The values a node evaluates whenever it runs: not a branch of a conditional or a decision, the right
    /// side of <c>&amp;&amp;</c> or <c>||</c>, or the body of a lambda.</summary>
    private static IEnumerable<CoreExpr> UnconditionalChildren(CoreExpr node) => node switch
    {
        CoreConditional conditional => [conditional.Condition],
        CoreDecision decision => decision.Scrutinees.Select(scrutinee => scrutinee.Value),
        CoreBinary { Operator: CoreBinaryOperator.And or CoreBinaryOperator.Or } chain => [chain.Left],
        CoreLambda => [],
        CoreBlock => [],
        _ => CoreWalk.Children(node).SelectMany(child => child switch
        {
            CoreExpr value => [value],
            CoreFieldValue field => [field.Value],
            CoreMapEntry entry => [entry.Key, entry.Value],
            _ => Enumerable.Empty<CoreExpr>(),
        }),
    };

    private string CoreTypeName(BoundType? type) => type is null ? UntypedFragment : Common.ResolveType(type);

    private void WriteCoreLine(IndentedCodeWriter writer, CoreNode node)
    {
        writer.WriteRendered(StatementLineStore(node.Origin.Location, writer.CurrentIndent));
        writer.WriteRendered(LineDirective(node.Origin.Location, writer.CurrentIndent));
    }

    /// <summary>The value a block ends with: a statement <c>match</c>, or the body's return.</summary>
    private void WriteCoreResult(CoreEmitContext body, CoreExpr result, StatementFrame frame)
    {
        var writer = body.Writer;
        WriteCoreLine(writer, result);
        var stripped = Stripped(result);
        var direct = ReferenceEquals(stripped, result) && CorePropagates(result, frame);
        var hoisted = WriteCoreHoistPrelude(writer, result, frame, exempt: direct ? result : null);
        try
        {
            if (stripped is CoreDecision { Kind: CoreDecisionKind.Match } statementMatch && IsStatementShaped(statementMatch))
                WriteCoreMatchStatement(body, statementMatch, frame);
            else if (stripped is CoreDecision { Kind: CoreDecisionKind.Match } valueMatch && ReferenceEquals(stripped, result))
                WriteCoreDecisionReturn(writer, valueMatch, frame);
            else if (direct)
                writer.WriteRenderedLine($"return {ReturnOperand(Value(result))};");
            else
                writer.WriteRenderedLine($"return {ReturnOperand(CoreResultOk(result, frame))};");
        }
        finally
        {
            ReleaseCoreHoisted(hoisted);
        }
    }

    /// <summary>Whether a <c>match</c> runs statements: a live arm runs a block of statements.</summary>
    private static bool IsStatementShaped(CoreDecision decision) =>
        decision.Branches.Any(branch => Stripped(branch.Body) switch
        {
            CoreBlock { Result: null } => true,
            CoreBlock { Statements.Length: > 0 } => true,
            CoreBlock { Result: { } inner } => Stripped(inner) is CoreDecision { Kind: CoreDecisionKind.Match } nested && IsStatementShaped(nested),
            _ => false,
        });

    private string CoreResultOk(CoreExpr value, StatementFrame frame) => CoreResultOk(Value(value), frame);

    private static string CoreResultOk(string written, StatementFrame frame) =>
        frame.ReturnType is not null && frame.ErrorType is not null
            ? $"{EmittedTypeNames.Result}.Ok<{frame.ReturnType}, {frame.ErrorType}>({written})"
            : written;

    private void WriteCoreStatement(CoreEmitContext body, CoreStmt statement, StatementFrame frame)
    {
        var writer = body.Writer;
        WriteCoreLine(writer, statement);
        var (root, exempt) = statement switch
        {
            CoreLet let => (let.Value, (CoreExpr?)null),
            CoreReturn ret => (ret.Value, ReferenceEquals(Stripped(ret.Value), ret.Value) && CorePropagates(ret.Value, frame) ? ret.Value : null),
            CoreReject reject => (reject.Error, null),
            CoreEmit emit => (emit.Event, null),
            CoreIf @if => (@if.Condition, null),
            CoreExprStatement { Expression: var expression } when Stripped(expression) is CoreDecision => (expression, null),
            CoreExprStatement { Expression: var expression } => (expression, null),
            _ => throw new InvalidOperationException($"a {statement.GetType().Name} is no statement a body writes"),
        };
        var hoisted = WriteCoreHoistPrelude(writer, root, frame, exempt);
        try
        {
            switch (statement)
            {
                case CoreLet let:
                    WriteCoreLet(body, let, frame);
                    break;
                case CoreReturn ret:
                    WriteCoreReturn(writer, ret.Value, frame, direct: exempt is not null);
                    break;
                case CoreReject reject:
                    WriteCoreReject(writer, reject.Error, frame);
                    break;
                case CoreEmit emit:
                    writer.WriteRenderedLine($"__intents.Add({UnwrapAlias(Value(emit.Event), AliasHopsOf(emit.Event.Type))});");
                    break;
                case CoreIf @if:
                    WriteCoreIf(body, @if, frame);
                    break;
                case CoreExprStatement { Expression: var expression } when Stripped(expression) is CoreDecision { Kind: CoreDecisionKind.Match } match:
                    WriteCoreMatchStatement(body, match, frame);
                    break;
                case CoreExprStatement { Expression: var expression }:
                    if (!IsHoisted(Stripped(expression)))
                        writer.WriteRenderedLine($"{Value(expression)};");
                    break;
            }
        }
        finally
        {
            ReleaseCoreHoisted(hoisted);
        }
    }

    private void WriteCoreLet(CoreEmitContext body, CoreLet let, StatementFrame frame)
    {
        var writer = body.Writer;
        var name = body.NameOf(let.Local);
        var type = CoreTypeName(let.Local.Type ?? let.Value.Type);
        var stripped = Stripped(let.Value);
        if (stripped is CoreDecision decision && ReferenceEquals(stripped, let.Value)
            && !(decision.Kind == CoreDecisionKind.Table && DirectBoolean(decision)))
        {
            var staged = $"@__trulic_m{frame.Temps++}";
            writer.WriteLine($"{type} {staged} = default!;");
            WriteCoreDecisionAssignment(writer, decision, staged, body => BranchAt(body, let.Local.Type ?? decision.Type));
            writer.WriteLine($"{type} {name} = {staged};");
        }
        else
        {
            writer.WriteRenderedLine($"{type} {name} = {Value(let.Value)};");
        }
        writer.WriteRendered(EmitBindingRecord(name, type, let.Local.SourceName, pii: false, writer.CurrentIndent));
    }

    private void WriteCoreReturn(IndentedCodeWriter writer, CoreExpr value, StatementFrame frame, bool direct)
    {
        var stripped = Stripped(value);
        if (direct)
            writer.WriteRenderedLine($"return {ReturnOperand(Value(value))};");
        else if (stripped is CoreDecision decision && ReferenceEquals(stripped, value) && !DirectBoolean(decision))
            WriteCoreDecisionReturn(writer, decision, frame);
        else
            writer.WriteRenderedLine($"return {ReturnOperand(CoreResultOk(value, frame))};");
    }

    private void WriteCoreReject(IndentedCodeWriter writer, CoreExpr error, StatementFrame frame)
    {
        var written = UnwrapAlias(Value(error), AliasHopsOf(error.Type) > 0 && !IsAliasRejection(error) ? AliasHopsOf(error.Type) : 0);
        if (frame.ReturnType is not null && frame.ErrorType is not null)
            writer.WriteRenderedLine($"return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{frame.ReturnType}, {frame.ErrorType}>({PropagatedError(written, frame.ErrorType)})")};");
        else
            writer.WriteRenderedLine($"{Unexpected(written)};");
    }

    /// <summary>Whether <paramref name="error"/> is a kind of an alias's checks, which a rejection names whole.</summary>
    private bool IsAliasRejection(CoreExpr error) =>
        error is CoreCaseConstruct { Owner: { } owner } && _typeAnalysis?.ResolveBaseType(owner) is { AliasHops: > 0 };

    /// <summary>Writes the rejection of a failed <c>check</c>: the <c>reject</c> of <paramref name="rejects"/>.</summary>
    internal void WriteCoreCheckRejection(IndentedCodeWriter writer, CoreExpr rejects, StatementFrame frame)
    {
        var hoisted = WriteCoreHoistPrelude(writer, rejects, frame, exempt: null);
        try
        {
            WriteCoreReject(writer, rejects, frame);
        }
        finally
        {
            ReleaseCoreHoisted(hoisted);
        }
    }

    /// <summary>The <c>throw</c> of a failed <c>check</c> in a function that declares no rejection.</summary>
    internal string CoreUnclosedCheckRejection(CoreExpr rejects)
    {
        const string throwingCheck = EmittedTypeNames.VerificationContext + ".ThrowingCheck";
        var value = Value(rejects);
        if (rejects.Type is not { } source || IsAliasRejection(rejects) || AliasHopsOf(source) == 0)
            return $"throw {throwingCheck}(__checkSubject, {value})";
        var type = Common.ResolveType(source);
        return $"throw {throwingCheck}<{type}>(__checkSubject, {value}, ({type} __errorAlias) => {UnwrapAlias("__errorAlias", AliasHopsOf(source))})";
    }

    private void WriteCoreIf(CoreEmitContext body, CoreIf @if, StatementFrame frame)
    {
        var writer = body.Writer;
        var branchId = _emitBranchTracking ? NextBranchId() : 0;
        if (_emitBranchTracking)
        {
            Branches.Record(new EmittedBranchSite(branchId, BranchSiteKind.If, @if.Origin.Location,
            [
                new BranchOutcome(1, @if.Then.Origin.Location, @if.Then.Origin.End),
                new BranchOutcome(0, @if.Else?.Origin.Location ?? @if.Origin.Location, @if.Else?.Origin.End),
            ]));
        }
        writer.WriteRenderedLine($"if ({CoreCondition(@if.Condition)})");
        using (writer.Block())
        {
            writer.WriteRendered(RecordBranchCall(branchId, 1, writer.CurrentIndent));
            WriteCoreBlock(body, @if.Then, frame);
        }
        if (@if.Else is { } otherwise)
        {
            writer.WriteLine("else");
            using (writer.Block())
            {
                writer.WriteRendered(RecordBranchCall(branchId, 0, writer.CurrentIndent));
                WriteCoreBlock(body, otherwise, frame);
            }
        }
        else if (_emitBranchTracking)
        {
            writer.WriteLine("else");
            using (writer.Block())
                writer.WriteRendered(RecordBranchCall(branchId, 0, writer.CurrentIndent));
        }
    }

    /// <summary>A condition, its <c>&amp;&amp;</c> and <c>||</c> leaves recorded when branch tracking is on.</summary>
    internal string CoreCondition(CoreExpr condition) =>
        condition is CoreBinary { Operator: CoreBinaryOperator.And or CoreBinaryOperator.Or }
            ? CoreGuard(condition, BranchSiteKind.Condition)
            : Value(condition);

    /// <summary>A guard or a check's condition, each of its leaves recorded when branch tracking is on.</summary>
    internal string CoreGuard(CoreExpr guard, BranchSiteKind kind = BranchSiteKind.Guard)
    {
        if (!_emitBranchTracking)
            return Value(guard);
        var branchId = NextBranchId();
        var leaves = new List<CoreExpr>();
        void Collect(CoreExpr node)
        {
            if (node is CoreBinary { Operator: CoreBinaryOperator.And or CoreBinaryOperator.Or } chain)
            {
                Collect(chain.Left);
                Collect(chain.Right);
                return;
            }
            leaves.Add(node);
        }
        Collect(guard);
        Branches.Record(new EmittedBranchSite(branchId, kind, guard.Origin.Location,
        [
            .. leaves.SelectMany((leaf, i) => new[]
            {
                new BranchOutcome(2 * i, leaf.Origin.Location, leaf.Origin.End),
                new BranchOutcome((2 * i) + 1, leaf.Origin.Location, leaf.Origin.End),
            }),
        ]));
        var leafIndex = 0;
        string Spine(CoreExpr node)
        {
            if (node is CoreBinary { Operator: CoreBinaryOperator.And or CoreBinaryOperator.Or } chain)
            {
                var left = Spine(chain.Left);
                var right = Spine(chain.Right);
                return $"({left} {(chain.Operator == CoreBinaryOperator.And ? "&&" : "||")} {right})";
            }
            var falseOutcome = 2 * leafIndex;
            leafIndex++;
            return $"{EmittedTypeNames.VerificationContext}.RecordGuard({branchId}, {falseOutcome}, {falseOutcome + 1}, {Value(node)})";
        }
        return Spine(guard);
    }

    /// <summary>The live branches of a decision, in order.</summary>
    private static IReadOnlyList<CoreBranch> LiveBranches(CoreDecision decision) =>
        [.. decision.Branches.Where(branch => !branch.Shadowed)];

    private void RecordCoreDecisionSite(int branchId, CoreDecision decision, IReadOnlyList<CoreBranch> live) =>
        Branches.Record(new EmittedBranchSite(branchId,
            decision.Kind == CoreDecisionKind.Match ? BranchSiteKind.Match : BranchSiteKind.Table, decision.Origin.Location,
            [.. live.Select(branch => new BranchOutcome(branch.SourceIndex, branch.Body.Origin.Location, branch.Body.Origin.End))]));

    /// <summary>A decision over one Boolean scrutinee whose two live branches test <c>true</c> and <c>false</c>.</summary>
    private static bool DirectBoolean(CoreDecision decision)
    {
        var live = LiveBranches(decision);
        if (decision.Handling is not null || decision.Scrutinees.Length != 1 || decision.Branches.Length != 2 || live.Count != 2
            || decision.Scrutinees[0].Local.Type?.Identity is not BoundTypeIdentity.BuiltIn { Name: "Boolean" })
            return false;
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var branch in live)
        {
            if (branch is not { Test: CoreEqualsTest { Expected: CoreLiteral { Kind: Ast.LiteralKind.Boolean, Value: var value } }, Bindings.IsEmpty: true, Guard: null })
                return false;
            values.Add(value.ToLowerInvariant());
        }
        return values.SetEquals(["true", "false"]);
    }

    private sealed record CoreStaged(int BranchId, IReadOnlyList<OrderedSubject> Subjects, IReadOnlyList<CoreBranch> Live, DecisionScope Scope);

    /// <summary>Binds the scrutinees of <paramref name="decision"/> to C# names, and the scope its tests read them in.</summary>
    private CoreStaged StageCoreDecision(CoreDecision decision)
    {
        var branchId = _emitBranchTracking ? NextBranchId() : 0;
        var live = LiveBranches(decision);
        if (_emitBranchTracking) RecordCoreDecisionSite(branchId, decision, live);
        var subjects = new List<OrderedSubject>();
        var held = new List<Held>();
        foreach (var scrutinee in decision.Scrutinees)
        {
            var name = NextMatchTemp(decision.Kind == CoreDecisionKind.Match ? "subject" : "column");
            var heldType = decision.Handling is null ? scrutinee.Local.Type : null;
            var value = Value(scrutinee.Value);
            // A scalar of an alias every branch tests below the alias is held as the scalar.
            if (heldType is not null && _typeAnalysis?.ResolveBaseType(heldType) is { AliasHops: > 0, Base: { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 } scalar } resolved
                && ReadsOnlyBelowAliases(decision, scrutinee.Local))
            {
                for (var hop = 0; hop < resolved.AliasHops; hop++)
                    value = Unwrapped(value);
                heldType = scalar;
            }
            var type = decision.Handling is { } handling ? HandledSubjectType(handling)
                : heldType is { } own ? Spelled(own)
                : UntypedFragment;
            if (decision.Handling is null && scrutinee.Local.Type?.Identity is BoundTypeIdentity.BuiltIn { Name: "Integer" })
                value = $"((long)({value}))";
            subjects.Add(new OrderedSubject(type, name, value,
                HandlingIntentMergeStatement(decision.Handling is { SubjectEmits: true }, name)));
            held.Add(new Held(name, heldType));
        }
        return new CoreStaged(branchId, subjects, live, new DecisionScope(decision, held));
    }

    /// <summary>Whether every test and binding of <paramref name="decision"/> reads <paramref name="scrutinee"/> through a
    /// conversion to its base.</summary>
    private static bool ReadsOnlyBelowAliases(CoreDecision decision, CoreLocal scrutinee)
    {
        var below = 0;
        var reads = 0;
        foreach (var branch in decision.Branches)
        {
            IEnumerable<CoreNode> roots = [branch.Test, .. branch.Bindings];
            foreach (var node in roots.SelectMany(CoreWalk.DescendantsAndSelf))
            {
                // A comparison reads the scalar an alias holds.
                var under = node switch
                {
                    CoreConversion { Conversion: Hir.BoundConversionKind.ToBase, Operand: CoreLocalRef { Local: var converted } } => converted,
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

    /// <summary>The C# type of the result a <c>match</c> over a rejecting call holds.</summary>
    private string HandledSubjectType(CoreHandling handling)
    {
        if (handling.Success is not { } success || handling.Errors is not { } errors)
            return "var";
        var ok = Spelled(success);
        if (handling.SubjectEmits)
            ok = $"{EmittedTypeNames.DomainOutcome}<{ok}>";
        var error = handling.Owners.Length == 0 && AliasHopsOf(errors) > 0 ? Spelled(errors) + ".Rejection" : Spelled(errors);
        return $"{EmittedTypeNames.Result}<{ok}, {error}>";
    }

    /// <summary>The C# condition under which <paramref name="branch"/> takes a value: its test, each value it binds,
    /// then its guard.</summary>
    private string CoreBranchCondition(CoreBranch branch, DecisionScope scope)
    {
        var tests = new BranchTests(this, scope, NarrowedReads(branch));
        var parts = new List<string>();
        tests.Add(branch.Test, parts);
        foreach (var binding in branch.Bindings)
        {
            if (binding.Local.SourceName == "_")
                continue;
            parts.Add($"{tests.Read(binding.Value).Code} is var {NameOfLocal(binding.Local)}");
        }
        if (branch.Guard is { } guard)
            parts.Add($"({CoreGuard(guard)})");
        return parts.Count == 0 ? "true" : string.Join(" && ", parts);
    }

    private void WriteCoreMatchStatement(CoreEmitContext body, CoreDecision decision, StatementFrame frame)
    {
        var writer = body.Writer;
        var staged = StageCoreDecision(decision);
        WriteSubjects(writer, staged.Subjects);
        var matched = NextMatchTemp("matched");
        writer.WriteLine($"bool {matched} = false;");
        foreach (var branch in staged.Live)
        {
            var test = CoreBranchCondition(branch, staged.Scope);
            using (writer.Block())
            {
                writer.WriteRenderedLine($"if (!{matched} && ({test}))");
                using (writer.Block())
                {
                    writer.WriteLine($"{matched} = true;");
                    writer.WriteRendered(RecordBranchCall(staged.BranchId, branch.SourceIndex, writer.CurrentIndent));
                    WriteCoreArmBody(body, branch.Body, frame);
                }
            }
        }
        if (CoreAlwaysExits(decision))
        {
            writer.WriteLine($"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
            return;
        }
        writer.WriteLine($"if (!{matched})");
        using (writer.Indent())
            writer.WriteLine($"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
    }

    /// <summary>Whether every live arm of a statement <c>match</c> leaves the body.</summary>
    private static bool CoreAlwaysExits(CoreDecision decision) =>
        LiveBranches(decision).All(branch => Exits(branch.Body));

    private static bool Exits(CoreExpr body) => Stripped(body) switch
    {
        // An arm written as a value runs it as a statement, unless the value is a statement match that leaves.
        CoreBlock { Statements.Length: 0, Result: { } value } wrapper when value.Origin.Location == wrapper.Origin.Location =>
            Stripped(value) is CoreDecision { Kind: CoreDecisionKind.Match } nested && IsStatementShaped(nested) && CoreAlwaysExits(nested),
        CoreBlock { Result: { } result } => !(Stripped(result) is CoreDecision { Kind: CoreDecisionKind.Match } nested
            && IsStatementShaped(nested) && !CoreAlwaysExits(nested)),
        CoreBlock { Statements: [.., var last] } => last switch
        {
            CoreReturn or CoreReject => true,
            CoreIf { Else: { } otherwise } @if => Exits(@if.Then) && Exits(otherwise),
            CoreExprStatement { Expression: var expression } when Stripped(expression) is CoreDecision { Kind: CoreDecisionKind.Match } nested =>
                IsStatementShaped(nested) && CoreAlwaysExits(nested),
            _ => false,
        },
        _ => false,
    };

    /// <summary>Writes the body of a statement <c>match</c> arm: a block it writes as a block, and a value as a statement.
    /// An arm written as a value lowers to a block of that value alone, which starts where the value does.</summary>
    private void WriteCoreArmBody(CoreEmitContext body, CoreExpr core, StatementFrame frame)
    {
        var lowered = Stripped(core);
        if (lowered is CoreBlock { Statements.Length: 0, Result: { } value } wrapper && value.Origin.Location == wrapper.Origin.Location)
            lowered = value;
        if (lowered is CoreBlock block)
        {
            WriteCoreBlock(body, block, frame);
            return;
        }
        WriteCoreStatement(body, new CoreExprStatement(lowered.Origin, lowered), frame);
    }

    /// <summary>Writes a decision whose value the body returns: each live branch tests the scrutinees in a block of
    /// its own and returns its value.</summary>
    private void WriteCoreDecisionReturn(IndentedCodeWriter writer, CoreDecision decision, StatementFrame frame)
    {
        var staged = StageCoreDecision(decision);
        WriteSubjects(writer, staged.Subjects);
        foreach (var branch in staged.Live)
        {
            var test = CoreBranchCondition(branch, staged.Scope);
            var result = RecordedOutcomeTaken(staged.BranchId, branch.SourceIndex, CoreResultOk(BranchAt(branch.Body, decision.Type), frame));
            using (writer.Block())
            {
                writer.WriteRenderedLine($"if ({test})");
                using (writer.Indent())
                    writer.WriteRenderedLine($"return {ReturnOperand(result)};");
            }
        }
        writer.WriteLine($"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
    }

    /// <summary>Writes a decision whose value <paramref name="target"/> holds.</summary>
    private void WriteCoreDecisionAssignment(IndentedCodeWriter writer, CoreDecision decision, string target, Func<CoreExpr, string> arm)
    {
        var staged = StageCoreDecision(decision);
        var matched = NextMatchTemp("matched");
        WriteSubjects(writer, staged.Subjects);
        writer.WriteLine($"bool {matched} = false;");
        foreach (var branch in staged.Live)
        {
            var test = CoreBranchCondition(branch, staged.Scope);
            var result = RecordedOutcomeTaken(staged.BranchId, branch.SourceIndex, arm(branch.Body));
            using (writer.Block())
            {
                writer.WriteRenderedLine($"if (!{matched} && ({test}))");
                using (writer.Block())
                {
                    writer.WriteLine($"{matched} = true;");
                    writer.WriteRenderedLine($"{target} = {result};");
                }
            }
        }
        writer.WriteLine($"if (!{matched})");
        using (writer.Indent())
            writer.WriteLine($"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
    }

    private string RecordedOutcomeTaken(int branchId, int outcome, string written) =>
        _emitBranchTracking
            ? $"({EmittedTypeNames.VerificationContext}.RecordBranchTaken({branchId}, {outcome}) ? {written} : default!)"
            : written;

    /// <summary>A decision in a value position: a direct decision switches on its scrutinee; any other binds its
    /// scrutinees in a lambda whose first live branch whose test holds returns its value.</summary>
    private string DecisionValue(CoreDecision decision)
    {
        if (DirectBoolean(decision))
        {
            var branchId = _emitBranchTracking ? NextBranchId() : 0;
            var live = LiveBranches(decision);
            if (_emitBranchTracking) RecordCoreDecisionSite(branchId, decision, live);
            var arms = live.Select(branch =>
                $"{DirectPattern(branch)} => {RecordedOutcomeTaken(branchId, branch.SourceIndex, BranchAt(branch.Body, decision.Type))}");
            return $"({Value(decision.Scrutinees[0].Value)} switch {{ {string.Join(", ", arms)} }})";
        }
        var staged = StageCoreDecision(decision);
        var resultType = decision.Type is { } type ? Common.ResolveType(MatchLocalResultType(type)) : UntypedFragment;
        var sb = new StringBuilder();
        sb.Append($"((global::System.Func<{resultType}>)(() =>\n");
        sb.AppendLine("        {");
        foreach (var subject in staged.Subjects)
        {
            sb.AppendLine($"            {subject.Type} {subject.Name} = {subject.Value};");
            if (subject.AfterBind is not null)
                sb.AppendLine($"            {subject.AfterBind}");
        }
        foreach (var branch in staged.Live)
        {
            var test = CoreBranchCondition(branch, staged.Scope);
            var body = RecordedOutcomeTaken(staged.BranchId, branch.SourceIndex, BranchAt(branch.Body, decision.Type));
            sb.AppendLine("            {");
            sb.AppendLine($"                if ({test})");
            sb.AppendLine("                {");
            sb.AppendLine($"                    return {body};");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
        }
        sb.AppendLine($"            throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
        sb.Append("        }))()");
        return sb.ToString();
    }
}
