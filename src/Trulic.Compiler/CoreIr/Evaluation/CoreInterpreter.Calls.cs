using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>Calls of declared functions, the checks of aliases and records, landings, and values of declared types,
/// as the emitted C# runs them: a call records its entry and exit, a check its clause, and a failed check throws the
/// exception, or lands the rejection, the emitted code does.</summary>
internal sealed partial class CoreInterpreter
{
    // ── Function calls ──────────────────────────────────────────────────────────────────────────────────────────

    private object? CallValue(CoreCall call, Frame frame)
    {
        if (call.Target is not { } target)
            throw Refuse(call, $"the call of {call.Name} names no function");
        if (frame.InRow || (frame.UnwrapsCalls && call.Callee is { Capabilities.Length: > 0 }))
            return RowCallValue(call, target, frame);
        var function = _program.Function(target.Module, target.Name)
            ?? throw Refuse(call, $"the function {target.Module}.{target.Name} has no core IR");
        var arguments = new object?[call.Arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            var slot = call.SlotAt(i);
            arguments[slot] = Eval(call.Arguments[slot], frame);
        }
        Dictionary<string, object?>? capabilities = null;
        if (call.Callee is { Capabilities.Length: > 0 } callee)
        {
            // The emitted call passes the caller's own capabilities after the arguments.
            capabilities = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var written in callee.Capabilities)
            {
                var capability = Capabilities.Resolve(written) ?? written;
                capabilities[capability] = frame.Capabilities is { } held && held.TryGetValue(capability, out var value)
                    ? value
                    : throw Refuse(call, $"a call that passes the capability {capability} its caller does not hold");
            }
        }
        var returned = InvokeBody(function, arguments, capabilities);
        return frame.UnwrapsCalls ? SuccessOf(function, returned, call) : returned;
    }

    /// <summary>A call through the function's public entry: an entry-checked function walks its parameters first.</summary>
    internal object? InvokeEntry(
        CoreProgramFunction function, object?[] arguments, Frame? caller, IReadOnlyDictionary<string, object?>? capabilities = null)
    {
        return function.EntryChecked ? InvokeCheckedEntry(function, arguments, capabilities) : InvokeBody(function, arguments, capabilities);
    }

    /// <summary>The binding id of each parameter and <c>let</c> of a function whose rows record bindings.</summary>
    private Dictionary<CoreProgramFunction, IReadOnlyDictionary<CoreLocal, int>?>? _bindingIds;

    private IReadOnlyDictionary<CoreLocal, int>? BindingIdsOf(CoreProgramFunction function)
    {
        if (_bindingIds is not null && _bindingIds.TryGetValue(function, out var known))
            return known;
        var ids = function.Core is { Verify.Length: > 0, Body: not null } ? CoreWalk.BindingIdsOf(function.Core) : null;
        (_bindingIds ??= new Dictionary<CoreProgramFunction, IReadOnlyDictionary<CoreLocal, int>?>(ReferenceComparer<CoreProgramFunction>.Instance))[function] = ids;
        return ids;
    }

    /// <summary>Runs a function's body, as its emitted <c>__Body</c> (or its method, when no entry walk precedes it)
    /// runs: it records its call, runs its checks, then its statements, and records how it left.</summary>
    internal object? InvokeBody(
        CoreProgramFunction function, object?[] arguments, IReadOnlyDictionary<string, object?>? capabilities = null)
    {
        var core = function.Core;
        if (core.Body is not { } body || core.Kind == FunctionKind.Extern)
            throw Refuse($"the function {function.Target} runs host code");
        var takes = core.Kind == FunctionKind.Contextual ? core.Capabilities : [];
        Dictionary<string, object?>? held = null;
        var capabilityValues = Array.Empty<object?>();
        if (takes.Length > 0)
        {
            held = NormalizedCapabilities(capabilities ?? new Dictionary<string, object?>());
            capabilityValues = new object?[takes.Length];
            for (var i = 0; i < takes.Length; i++)
            {
                capabilityValues[i] = held.TryGetValue(Capabilities.Resolve(takes[i]) ?? takes[i], out var given)
                    ? given
                    : throw Refuse($"the function {function.Target} is called without its capability {takes[i]}");
            }
        }
        if (arguments.Length != core.Parameters.Length)
            throw Refuse($"the function {function.Target} is called with {arguments.Length} arguments");
        var activeCtx = VerificationContext.Current;
        if (takes.Length == 0
            && !TakesOpaque
            && (activeCtx is null || !activeCtx.CapturesBindings)
            && function.GetOrTryCompile(_sites) is { } compiled
            && _budget.HasRoom(compiled.MaxSteps))
        {
            return compiled.Invoke(arguments, _budget, activeCtx);
        }
        _budget.Enter();
        var frame = RentFrame(function.Module, function.FrameSize);
        try
        {
            frame.Function = function;
            frame.HasErrorType = function.Rejects;
            frame.Intents = function.Emits ? new List<IDomainIntent>() : null;
            frame.BranchTarget = function.Target;
            frame.Capabilities = held;
            if (activeCtx is { CapturesBindings: true })
                frame.Bindings = BindingIdsOf(function);
            for (var i = 0; i < arguments.Length; i++)
            {
                arguments[i] = Settle(arguments[i], core.Parameters[i].Type, frame.Analysis);
                frame.Bind(core.Parameters[i], arguments[i]);
            }
            frame.Call = activeCtx is null ? -1
                : takes.Length > 0 ? VerificationContext.EnterCall(function.Target, core.Checks.Length, arguments, [.. takes], capabilityValues)
                : VerificationContext.EnterCall(function.Target, core.Checks.Length, arguments);
            try
            {
                return RunFunction(function, body, frame);
            }
            catch (Exception thrown) when (thrown is not CoreEvaluationRefusal)
            {
                VerificationContext.Threw(frame.Call, frame.Stage, frame.Line, thrown);
                throw;
            }
        }
        finally
        {
            ReturnFrame(frame);
            _budget.Exit();
        }
    }

    private static object? Leave(object? value, Frame frame)
    {
        if (frame.Call < 0)
            return value;
        return value is Result<object?, object?> result
            ? VerificationContext.Exited(frame.Call, frame.Stage, frame.Line, result)
            : VerificationContext.Exited(frame.Call, frame.Stage, frame.Line, value);
    }

    private object? RunFunction(CoreProgramFunction function, CoreBody body, Frame frame)
    {
        var core = function.Core;
        if (frame.Bindings is not null)
        {
            for (var i = 0; i < core.Parameters.Length; i++)
            {
                var parameter = function.Declared.Parameters.Length > i ? function.Declared.Parameters[i] : null;
                var tags = parameter?.Tags ?? [];
                RecordBinding(core.Parameters[i], frame.Locals[core.Parameters[i].Id], frame,
                    [.. tags.Select(tag => tag.Name)], tags.Any(tag => function.Module.Analysis.RedactingTags.Contains(tag.Site)));
            }
        }

        // The checks: each clause's condition, then its rejection.
        if (core.Checks.Length > 0)
        {
            Completion? checksLeft;
            if (core.ChecksNeedLandingCatch && function.Rejects)
            {
                try { checksLeft = RunFunctionChecks(function, core, frame); }
                catch (LandingRejectionException landing) { checksLeft = new Completion(ResultError(landing.Kind, frame)); }
            }
            else
            {
                checksLeft = RunFunctionChecks(function, core, frame);
            }
            if (checksLeft is { } rejected)
                return Leave(WrapOutcome(rejected.Value, function, intents: null), frame);
        }

        frame.RecordsLines = true;
        Completion? bodyDone;
        if (body.NeedsLandingCatch && function.Rejects)
        {
            try { bodyDone = ExecBlock(body.Block, frame); }
            catch (LandingRejectionException landing) { bodyDone = new Completion(ResultError(landing.Kind, frame)); }
        }
        else
        {
            bodyDone = ExecBlock(body.Block, frame);
        }
        if (bodyDone is not { } done)
            throw Refuse(body, $"the body of {function.Target} ends with no value");
        return function.Emits
            ? Leave(WrapOutcome(done.Value, function, frame.Intents!), frame)
            : Leave(done.Value, frame);
    }

    private Completion? RunFunctionChecks(CoreProgramFunction function, CoreFunction core, Frame frame)
    {
        for (var clause = 0; clause < core.Checks.Length; clause++)
        {
            var check = core.Checks[clause];
            if (clause > 0)
                frame.Stage = clause;
            if (Guard(check.Condition, frame))
                continue;
            if (_observer is not null)
            {
                frame.Escaped = true;
                _observer.FunctionCheckFailed(function, clause, () => Eval(check.Rejects, frame));
            }
            if (!function.Rejects)
                throw new InvalidOperationException($"function '{function.Target}' has a check but no rejection channel");
            List<CoreExpr>? hoisted = null;
            try
            {
                if (HoistPrelude(check.Rejects, frame, exempt: null, ref hoisted) is { } early)
                    return early;
                return ExecReject(check.Rejects, frame);
            }
            finally
            {
                if (hoisted is not null)
                    Release(hoisted, frame);
            }
        }
        frame.Stage = core.Checks.Length;
        return null;
    }

    /// <summary>The value an emitting function returns: its result and the events gathered, inside the result of a
    /// rejecting function. A rejection the checks return passes through as it is.</summary>
    private static object? WrapOutcome(object? value, CoreProgramFunction function, List<IDomainIntent>? intents)
    {
        if (!function.Emits || intents is null)
            return value;
        if (!function.Rejects)
            return new DomainOutcome<object?>(value, intents);
        var result = ResultOf(value, function.Core);
        return result.IsOk
            ? Result.Ok<object?, object?>(new DomainOutcome<object?>(result.Value, intents))
            : Result.Error<object?, object?>(result.Error);
    }

    /// <summary>Runs <paramref name="run"/>, a landing's rejection returning the function's error when
    /// <paramref name="catches"/>.</summary>
    private static Completion? WithLandingCatch(bool catches, Frame frame, bool emitsOk, Func<Completion?> run)
    {
        if (!catches)
            return run();
        try
        {
            return run();
        }
        catch (LandingRejectionException landing)
        {
            return new Completion(ResultError(landing.Kind, frame));
        }
    }

    // ── Checks of aliases and records ───────────────────────────────────────────────────────────────────────────

    /// <summary>Runs clause <paramref name="index"/> of a check owner: its call record, then its condition.</summary>
    private bool RunCheck(string ownerTarget, int index, CoreCheck check, Frame frame)
    {
        _budget.Enter();
        var call = VerificationContext.IsActive ? VerificationContext.EnterCheckCall(ownerTarget, index) : -1;
        var origin = check.Condition.Origin;
        try
        {
            var holds = Guard(check.Condition, frame);
            return VerificationContext.Exited(call, 0, origin.End?.Line ?? origin.Location.Line, holds);
        }
        catch (Exception thrown) when (thrown is not CoreEvaluationRefusal)
        {
            VerificationContext.Threw(call, 0, origin.Location.Line, thrown);
            throw;
        }
        finally
        {
            _budget.Exit();
        }
    }

    internal sealed class AliasInfo
    {
        public required CoreProgramModule Module { get; init; }

        public required CoreTypeAlias Core { get; init; }

        public required BoundTypeAliasDecl Declared { get; init; }

        public required CheckedType Checked { get; init; }

        public required string Key { get; init; }

        public required string FullName { get; init; }

        public required string CheckTarget { get; init; }

        public required bool StringAlias { get; init; }

        /// <summary>Whether its text hides the value, as the text of its emitted type does.</summary>
        public required bool Redacted { get; init; }

        public required IReadOnlyList<CheckFailureDescriptor> Failures { get; init; }

        public required IReadOnlyList<string> InlineVariants { get; init; }

        public required int FrameSize { get; init; }

        public CoreCompiledFunction.AliasCheckEntry?[]? CompiledChecks { get; set; }
        public int[]? CheckCallCounts { get; set; }
    }

    private readonly Dictionary<string, AliasInfo> _aliases = new(StringComparer.Ordinal);

    internal AliasInfo AliasOf(BoundType alias, CoreNode at)
    {
        if (alias.Identity is not BoundTypeIdentity.Declared declared || alias.TypeArguments.Count > 0)
            throw Refuse(at, $"the alias {alias.Name.Head} is no declared alias");
        var key = $"{declared.ModuleName}.{declared.Name}";
        if (_aliases.TryGetValue(key, out var known))
            return known;
        var (module, decl) = _program.Declaration(declared.ModuleName, declared.Name) ?? throw Refuse(at, $"the alias {key} has no core IR");
        if (decl is not CoreTypeAlias core)
            throw Refuse(at, $"{key} is no alias");
        var typed = module.Core.Source.Declaration<BoundTypeAliasDecl>(core.Name)
            ?? throw Refuse(at, $"the alias {key} has no typed declaration");
        if (core.Checks.Length != typed.Checks.Length)
            throw Refuse(at, $"the alias {key} lowers {core.Checks.Length} of {typed.Checks.Length} checks");
        var scope = RejectionScope.For(module.Syntax, _program.Syntax.Where(other => !ReferenceEquals(other, module.Syntax)).ToList());
        var failures = typed.Checks
            .Select((check, i) => check.AliasFailure(core.Checks[i], typed.Name, check.IdentityIn(module.Name, typed.Name, scope)))
            .ToList();
        var stringBase = typed.Base.Type is { } baseType
            && Resolve(baseType, module.Analysis)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "String" } };
        var info = new AliasInfo
        {
            Module = module,
            Core = core,
            Declared = typed,
            Checked = typed.Checked,
            Key = key,
            FullName = Qualified(module, core.Name),
            CheckTarget = CheckOwners.CheckTarget(module.Name, core.Name),
            StringAlias = stringBase,
            Redacted = !stringBase && typed.Base.Type is { } held && AliasDefaultClassifier.CarriesRedactedValue(
                held, module.Analysis, module.Analysis.RedactingTags, declaring => _program.Module(declaring.Name)?.Core.Source),
            Failures = failures,
            InlineVariants = BoundChecks.InlineVariants(typed.Checks),
            FrameSize = CoreProgram.FrameSizeOf(core.Locals.Append(core.Value)),
        };
        _aliases[key] = info;
        return info;
    }

    internal static string Qualified(CoreProgramModule module, string name) =>
        string.IsNullOrEmpty(module.Namespace) ? name : $"{module.Namespace}.{name}";

    /// <summary><c>(Alias)(value)</c>: the alias's checks run over the value, the first that fails throws.</summary>
    internal object? CastToAlias(BoundType aliasType, object? value, Frame frame, CoreNode at)
    {
        var alias = AliasOf(aliasType, at);
        if (value is EvaluatedAlias same && same.Declaration == alias.Key)
            return value;
        var baseType = alias.Core.Base ?? throw Refuse(at, $"the alias {alias.Key} has no base type");
        object? inner;
        if (Resolve(baseType, alias.Module.Analysis) is { AliasHops: > 0 })
            inner = CastToAlias(baseType, value, frame, at);
        else
            inner = Settle(value is EvaluatedAlias other ? UnwrapAlias(other, AliasHopsOf(TypeOfAlias(other), alias.Module.Analysis)) : value,
                baseType, alias.Module.Analysis);
        for (var i = 0; i < alias.Core.Checks.Length; i++)
        {
            if (AliasCheckHolds(alias, i, inner))
                continue;
            var failure = AliasFailure(alias, i, inner, at, frame);
            _observer?.ValueCheckFailed(new CoreValueCheckFailure(
                alias.Checked, alias.Declared.Checks[i], inner, at, frame.Function, failure));
            throw failure;
        }
        return NewAlias(alias, inner);
    }

    private BoundType? TypeOfAlias(EvaluatedAlias alias)
    {
        var dot = alias.Declaration.LastIndexOf('.');
        var module = _program.Module(alias.Declaration.Substring(0, dot));
        return module?.Analysis.BindTypeNamedIn(alias.Declaration.Substring(dot + 1), module.Name);
    }

    private static EvaluatedAlias NewAlias(AliasInfo alias, object? value) =>
        alias.StringAlias
            ? new EvaluatedStringAlias(alias.Key, alias.Core.Name, alias.FullName, value)
            : alias.Redacted
            ? new EvaluatedRedactedAlias(alias.Key, alias.Core.Name, alias.FullName, value)
            : new EvaluatedAlias(alias.Key, alias.Core.Name, alias.FullName, value);

    internal bool TryCastToAlias(BoundType aliasType, object? value, CoreNode at, out object? landed)
    {
        var alias = AliasOf(aliasType, at);
        if (value is EvaluatedAlias same && same.Declaration == alias.Key)
        {
            landed = value;
            return true;
        }
        var baseType = alias.Core.Base ?? throw Refuse(at, $"the alias {alias.Key} has no base type");
        object? inner;
        if (Resolve(baseType, alias.Module.Analysis) is { AliasHops: > 0 })
        {
            if (!TryCastToAlias(baseType, value, at, out inner))
            {
                landed = null;
                return false;
            }
        }
        else
        {
            inner = Settle(value is EvaluatedAlias other ? UnwrapAlias(other, AliasHopsOf(TypeOfAlias(other), alias.Module.Analysis)) : value,
                baseType, alias.Module.Analysis);
        }
        for (var i = 0; i < alias.Core.Checks.Length; i++)
        {
            if (!AliasCheckHolds(alias, i, inner))
            {
                landed = null;
                return false;
            }
        }
        landed = NewAlias(alias, inner);
        return true;
    }

    private bool AliasCheckHolds(AliasInfo alias, int index, object? value)
    {
        var counts = alias.CheckCallCounts;
        if (counts is null)
        {
            counts = new int[alias.Core.Checks.Length];
            alias.CheckCallCounts = counts;
            alias.CompiledChecks = new CoreCompiledFunction.AliasCheckEntry?[alias.Core.Checks.Length];
        }
        var count = counts[index];
        if (count >= 0)
        {
            count++;
            if (count >= 64)
            {
                counts[index] = -1;
                alias.CompiledChecks![index] = CoreCompiledFunction.TryCompileAliasCheck(
                    alias.Module, alias.Core, index, alias.CheckTarget, _sites);
            }
            else
            {
                counts[index] = count;
            }
        }
        if (!TakesOpaque && alias.CompiledChecks![index] is { } compiled && _budget.HasRoom(compiled.MaxSteps))
        {
            return compiled.Invoke(value, _budget, VerificationContext.Current);
        }
        var frame = RentFrame(alias.Module, alias.FrameSize);
        frame.BranchTarget = alias.CheckTarget;
        frame.Bind(alias.Core.Value, value);
        try
        {
            return RunCheck(alias.CheckTarget, index, alias.Core.Checks[index], frame);
        }
        finally
        {
            ReturnFrame(frame);
        }
    }

    private AliasValidationException AliasFailure(AliasInfo alias, int index, object? value, CoreNode at, Frame? frame = null)
    {
        var failure = alias.Failures[index];
        var said = failure.Message is null ? string.Empty : ": " + failure.Message;
        var rejection = AliasRejection(alias, index, value);
        var thrown = new AliasValidationException(
            new ValidationError("value", failure.Code, failure.Message),
            failure.RejectionKind, failure.Label, nameof(value),
            alias.Redacted
                ? $"Not a valid {alias.Core.Name}{said}"
                : $"Value '{TrulicRender.Describe(value)}' is not a valid {alias.Core.Name}{said}",
            rejection)
        {
            EvaluatedOwner = alias.Core.Name,
        };
        RecordFailedCheck(thrown, alias.Key, alias.Declared.Checks[index], frame, at);
        return thrown;
    }

    private static void RecordFailedCheck(Exception error, string owner, BoundCheck check, Frame? frame, CoreNode? at) =>
        error.Data[typeof(CoreInterpreter)] = $"{frame?.Module.Name}:{at?.Origin}:{owner}:{check.Location}";

    /// <summary>The rejection a failed alias check names: the alias's own inline kind, or the value the check
    /// rejects with.</summary>
    private object? AliasRejection(AliasInfo alias, int index, object? value)
    {
        var check = alias.Declared.Checks[index];
        if (check.RejectionForm is null)
            return null;
        if (check.InlineVariant is { } inline)
            return InlineRejection(alias, inline);
        var frame = new Frame(alias.Module, CoreProgram.FrameSizeOf(alias.Core.Locals.Append(alias.Core.Value)));
        frame.Bind(alias.Core.Value, value);
        return Eval(alias.Core.Checks[index].Rejects, frame);
    }

    private static EvaluatedInlineRejection InlineRejection(AliasInfo alias, string variant) =>
        new(alias.Key, variant, alias.InlineVariants.ToList().IndexOf(variant), $"{alias.FullName}+Variants+{variant}", message: null);

    /// <summary>A kind a record's check declares inline, as its emitted nested <c>Rejection</c> type holds it.</summary>
    private static EvaluatedInlineRejection InlineRejection(RecordInfo record, string variant) =>
        new(record.Key, variant, record.InlineVariants.ToList().IndexOf(variant), $"{record.FullName}+Variants+{variant}", message: null);

    /// <summary>The record <paramref name="owner"/> names when it declares <paramref name="variant"/> inline.</summary>
    private RecordInfo? RecordDeclaringInline(BoundType owner, string variant, Frame frame, CoreNode at) =>
        (BaseOf(owner, frame.Analysis) ?? owner) is { Identity: BoundTypeIdentity.Declared declared, TypeArguments.Count: 0 }
        && _program.Declaration(declared.ModuleName, declared.Name) is { Decl: CoreRecordDecl }
        && RecordOf(owner, frame.Analysis, at) is { } record
        && record.InlineVariants.Contains(variant)
            ? record
            : null;

    /// <summary>The kinds the body's function takes through its channels where a landing is made.</summary>
    private static IReadOnlyList<RejectionKind> AcceptedAt(Frame frame, CheckedType? type, CoreProgramModule module)
    {
        if (frame.LambdaDepth > 0 || type is null || frame.Function?.Channels is not { Kinds.Count: > 0 } channels)
            return [];
        return RejectionChannels.AcceptedAt(channels, type, module.Syntax, frame.Analysis);
    }

    private static bool Accepts(IReadOnlyList<RejectionKind> accepted, object? kind) =>
        kind switch
        {
            EvaluatedCase @case => accepted.Any(each => each.Variant.Name == @case.CaseName && OwnedBy(each.Group, @case.Owner)),
            EvaluatedInlineRejection inline => accepted.Any(each => each.Variant.Name == inline.Variant && OwnedBy(each.Group, inline.Owner)),
            _ => false,
        };

    /// <summary>A value entering an alias where a failed check rejects through the caller when its channels take the
    /// alias's kinds, and throws otherwise.</summary>
    internal object? LandAt(BoundType aliasType, object? value, Frame frame, CoreNode at)
    {
        var alias = AliasOf(aliasType, at);
        var accepted = AcceptedAt(frame, alias.Checked, alias.Module);
        if (accepted.Count == 0)
            return CastToAlias(aliasType, value, frame, at);
        // The emitted landing takes the value down to the alias's root base and casts it up again, so a value that
        // already holds an alias of the chain passes that alias's checks once more.
        if (value is EvaluatedAlias held)
            value = UnwrapAlias(held, AliasHopsOf(TypeOfAlias(held), alias.Module.Analysis));
        try
        {
            return CastToAlias(aliasType, value, frame, at);
        }
        catch (AliasValidationException failed) when (failed.Rejection is { } kind && Accepts(accepted, kind))
        {
            _observer?.ValueCheckCarried(failed);
            throw new LandingRejectionException(kind, failed);
        }
    }

    private object? AliasCreateValue(CoreAliasCreate create, Frame frame)
    {
        var aliasType = frame.Analysis.BindTypeNamedIn(create.Alias.Alias, create.Alias.Module) ?? create.Type
            ?? throw Refuse(create, $"the alias {create.Alias.Alias} has no type");
        var argument = Eval(create.Argument, frame);
        if (create.Failure != CoreCheckFailure.Handled)
            return LandAt(aliasType, argument, frame, create);
        var alias = AliasOf(aliasType, create);
        if (alias.Core.Checks.Length == 0)
            return NewAlias(alias, Settle(argument, alias.Core.Base, alias.Module.Analysis));
        var value = Settle(argument, alias.Core.Base, alias.Module.Analysis);
        for (var i = 0; i < alias.Core.Checks.Length; i++)
        {
            if (!AliasCheckHolds(alias, i, value))
                return Result.Error<object?, object?>(AliasRejection(alias, i, value) ?? throw Refuse(create, "an alias check that names no rejection"));
        }
        return Result.Ok<object?, object?>(NewAlias(alias, value));
    }

    // ── Records ─────────────────────────────────────────────────────────────────────────────────────────────────

    internal sealed class RecordInfo
    {
        public required CoreProgramModule Module { get; init; }

        public required CoreRecordDecl Core { get; init; }

        public required BoundRecordDecl Declared { get; init; }

        public required CheckedType? Checked { get; init; }

        public required string Key { get; init; }

        public required string FullName { get; init; }

        public required string CheckTarget { get; init; }

        public required IReadOnlyList<string> FieldNames { get; init; }

        public required Dictionary<string, int> FieldIndices { get; init; }

        public required int FrameSize { get; init; }

        public Dictionary<(BoundTypeIdentity.Declared Trait, string Field), ImmutableArray<string>>? TraitFields { get; init; }

        /// <summary>The kinds the record's checks declare inline, in the order they first appear.</summary>
        public IReadOnlyList<string> InlineVariants { get; init; } = [];

        public required IReadOnlyList<CheckFailureDescriptor> Failures { get; init; }

        /// <summary>An entity's identity fields as indices, when it declares or infers any (<c>EntityIdentityAnalyzer</c>).</summary>
        public IReadOnlyList<int>? Identity { get; init; }

        /// <summary>The fields that the text of a value leaves out, or null for none.</summary>
        public required IReadOnlyList<bool>? Hidden { get; init; }

        public EvaluatedRecord New(object?[] values) => new(Key, Core.Name, FullName, FieldNames, values, Identity, Hidden);
    }

    private readonly Dictionary<string, RecordInfo> _records = new(StringComparer.Ordinal);

    internal RecordInfo RecordOf(BoundType type, ModuleAnalysis analysis, CoreNode at)
    {
        var resolved = BaseOf(type, analysis) ?? type;
        if (resolved.Identity is not BoundTypeIdentity.Declared declared)
            throw Refuse(at, $"the record {type.Name.Head} is no declared record");
        var key = $"{declared.ModuleName}.{declared.Name}";
        if (_records.TryGetValue(key, out var known))
            return known.Core.TypeParameters.Length == resolved.TypeArguments.Count
                ? known
                : throw Refuse(at, $"{key} is no record of {resolved.TypeArguments.Count} type parameter(s)");
        var (module, decl) = _program.Declaration(declared.ModuleName, declared.Name) ?? throw Refuse(at, $"the record {key} has no core IR");
        if (decl is not CoreRecordDecl core || core.TypeParameters.Length != resolved.TypeArguments.Count)
            throw Refuse(at, $"{key} is no record of {resolved.TypeArguments.Count} type parameter(s)");
        var typed = module.Core.Source.Declaration<BoundRecordDecl>(core.Name)
            ?? throw Refuse(at, $"the record {key} has no typed declaration");
        var checks = typed.Checks;
        if (checks.Length != core.Checks.Length)
            throw Refuse(at, $"the record {key} lowers {core.Checks.Length} of {checks.Length} checks");
        var scope = RejectionScope.For(module.Syntax, _program.Syntax);
        var fieldNames = core.Fields.Select(field => field.Name).ToList();
        var fieldIndices = new Dictionary<string, int>(fieldNames.Count, StringComparer.Ordinal);
        for (var i = 0; i < fieldNames.Count; i++)
            fieldIndices[fieldNames[i]] = i;
        var info = new RecordInfo
        {
            Module = module,
            Core = core,
            Declared = typed,
            Checked = typed.Checked,
            Key = key,
            FullName = Qualified(module, core.Name),
            CheckTarget = CheckOwners.CheckTarget(module.Name, core.Name),
            FieldNames = fieldNames,
            FieldIndices = fieldIndices,
            Hidden = HiddenOf(module, typed.Fields, typed.Tags),
            FrameSize = CoreProgram.FrameSizeOf(core.Locals),
            TraitFields = typed.Implementations.IsEmpty ? null : [],
            Identity = typed is BoundEntityDecl { Identity: { Length: > 0 } identity }
                ? identity.Select(name => core.Fields.ToList().FindIndex(field => field.Name == name)).ToList()
                : null,
            InlineVariants = BoundChecks.InlineVariants(checks),
            Failures = checks
                .Select((check, i) => check.RecordFailure(core.Checks[i], check.IdentityIn(module.Name, core.Name, scope)))
                .ToList(),
        };
        foreach (var implementation in typed.Implementations)
        {
            var trait = typed.Traits.FirstOrDefault(t => t.Head == implementation.Trait);
            if (trait is null || module.Analysis.TypeNamedBy(trait)?.Identity is not BoundTypeIdentity.Declared traitIdentity)
                throw Refuse(at, $"the trait {implementation.Trait} of {key} has no declared type");
            foreach (var mapping in implementation.Mappings)
                info.TraitFields![(traitIdentity, mapping.TraitField)] = mapping.Source;
        }
        _records[key] = info;
        return info;
    }

    /// <summary>The type of field <paramref name="index"/> of the record <paramref name="type"/>, which
    /// <paramref name="info"/> describes: the declared type, or for a generic record the type its type arguments give,
    /// read where <paramref name="type"/> is.</summary>
    internal (BoundType? Type, ModuleAnalysis Analysis) FieldTypeOf(RecordInfo info, BoundType type, int index, ModuleAnalysis analysis) =>
        info.Core.TypeParameters.Length > 0 && BaseOf(type, analysis) is { } generic
            && analysis.MemberTypeOf(generic, info.FieldNames[index]) is { } given
            ? (given, analysis)
            : (info.Core.Fields[index].Type, info.Module.Analysis);

    private object? RecordValue(CoreRecord record, Frame frame)
    {
        if (record.Type is not { } type)
            throw Refuse(record, "a record of no type");
        var info = RecordOf(type, frame.Analysis, record);
        var values = new object?[info.FieldNames.Count];
        var given = new bool[values.Length];
        foreach (var field in record.Fields)
        {
            var index = field.Field is not null && info.FieldIndices.TryGetValue(field.Field, out var foundIdx) ? foundIdx : -1;
            if (index < 0)
                throw Refuse(field, $"the record {info.Key} has no field {field.Field}");
            values[index] = Eval(field.Value, frame);
            given[index] = true;
        }
        for (var i = 0; i < values.Length; i++)
        {
            if (!given[i])
            {
                values[i] = info.Core.Fields[i].Default is { } fallback
                    ? Eval(fallback, new Frame(info.Module, CoreProgram.FrameSizeOf(info.Core.Locals)))
                    : throw Refuse(record, $"the record {info.Key} is built without {info.FieldNames[i]}");
            }
            var (fieldType, fieldAnalysis) = FieldTypeOf(info, type, i, frame.Analysis);
            values[i] = Settle(values[i], fieldType, fieldAnalysis);
        }
        object? built;
        var accepted = record.Recheck.Failure == CoreCheckFailure.RejectsToCaller
            ? AcceptedAt(frame, info.Checked, info.Module)
            : [];
        if (accepted.Count > 0)
        {
            try
            {
                built = Construct(info, values, frame, record);
            }
            catch (RecordValidationException failed) when (failed.Rejection is { } kind && Accepts(accepted, kind))
            {
                _observer?.ValueCheckCarried(failed);
                throw new LandingRejectionException(kind, failed);
            }
        }
        else
        {
            built = Construct(info, values, frame, record);
        }
        return Resolve(type, frame.Analysis) is { AliasHops: > 0 } aliased ? LandUpThePath(built, aliased, frame, record) : built;
    }

    /// <summary>A record built through its validating constructor: the first check its fields fail throws.</summary>
    private EvaluatedRecord Construct(RecordInfo info, object?[] values, Frame? frame = null, CoreNode? at = null)
    {
        Guard(info, values, frame, at);
        return info.New(values);
    }

    private void Guard(RecordInfo info, object?[] values, Frame? frame = null, CoreNode? at = null)
    {
        for (var i = 0; i < info.Core.Checks.Length; i++)
        {
            if (RecordCheckHolds(info, i, values))
                continue;
            var failure = info.Failures[i];
            var said = failure.Message is null ? string.Empty : ": " + failure.Message;
            var thrown = new RecordValidationException(
                new ValidationError(info.Core.Name, failure.Code, failure.Message),
                failure.RejectionKind, failure.Label, null,
                $"Not a valid {info.Core.Name}{said}",
                RecordRejection(info, i, values));
            RecordFailedCheck(thrown, info.Key, info.Declared.Checks[i], frame, at);
            _observer?.ValueCheckFailed(new CoreValueCheckFailure(
                info.Checked ?? throw Refuse($"the record {info.Key} has no checked type"), info.Declared.Checks[i],
                new EvaluatedRecord(info.Key, info.Core.Name, info.FullName, info.FieldNames, values, hidden: info.Hidden), at, frame?.Function, thrown));
            throw thrown;
        }
    }

    private bool TryGuard(RecordInfo info, object?[] values)
    {
        for (var i = 0; i < info.Core.Checks.Length; i++)
        {
            if (!RecordCheckHolds(info, i, values))
                return false;
        }
        return true;
    }

    private bool RecordCheckHolds(RecordInfo info, int index, object?[] values)
    {
        var frame = RentFrame(info.Module, info.FrameSize);
        frame.BranchTarget = info.CheckTarget;
        frame.SelfField = name => info.FieldIndices.TryGetValue(name, out var i)
            ? values[i]
            : throw Refuse($"the record {info.Key} has no field {name}");
        try
        {
            return RunCheck(info.CheckTarget, index, info.Core.Checks[index], frame);
        }
        finally
        {
            ReturnFrame(frame);
        }
    }

    private static Frame RecordCheckFrame(RecordInfo info, object?[] values) =>
        new(info.Module, info.FrameSize)
        {
            BranchTarget = info.CheckTarget,
            SelfField = name => info.FieldIndices.TryGetValue(name, out var i)
                ? values[i]
                : throw Refuse($"the record {info.Key} has no field {name}"),
        };

    private object? RecordRejection(RecordInfo info, int index, object?[] values)
    {
        var check = info.Declared.Checks[index];
        if (check.RejectionForm is null)
            return null;
        if (check.InlineVariant is { } inline)
            return InlineRejection(info, inline);
        return Eval(info.Core.Checks[index].Rejects, RecordCheckFrame(info, values));
    }

    /// <summary><paramref name="update"/>, with the values it rebuilds out of written order run first
    /// (<see cref="CoreEvaluationOrder.RunsFirst"/>).</summary>
    private object? UpdateInWrittenOrder(
        CoreRecordUpdate update, Frame frame, bool linesAtLeaves = false, bool recheckAll = false)
    {
        var registered = new List<CoreExpr>();
        try
        {
            foreach (var value in CoreEvaluationOrder.RunsFirst(update, node => frame.Hoisted?.ContainsKey(node) == true))
            {
                if (linesAtLeaves)
                    frame.Line = value.Origin.Location.Line;
                Hold(value, Eval(value, frame), frame, registered);
            }
            return UpdateValue(update, frame, linesAtLeaves, recheckAll);
        }
        finally
        {
            Release(registered, frame);
        }
    }

    /// <summary>An update of a record. A transition's next state records the line of each value it sets
    /// (<paramref name="linesAtLeaves"/>) and runs the record's checks again on any re-check
    /// (<paramref name="recheckAll"/>), as the emitted <c>__Rechecked()</c> does.</summary>
    private object? UpdateValue(CoreRecordUpdate update, Frame frame, bool linesAtLeaves = false, bool recheckAll = false)
    {
        var copied = Eval(update.Receiver, frame);
        if ((copied is EvaluatedTypeUnion held ? held.Value : copied) is EvaluatedCase @case && _unions.TryGetValue(@case.Owner, out var union))
            return UpdatedCase(update, @case, union, frame);
        var receiver = copied as EvaluatedRecord ?? throw Refuse(update, "an update of a value that is no record");
        var updated = update.Type ?? update.Receiver.Type ?? throw Refuse(update, "an update of no type");
        var info = RecordOf(updated, frame.Analysis, update);
        var values = (object?[])receiver.Values.Clone();
        foreach (var field in update.Updates)
        {
            var index = field.Field is not null && info.FieldIndices.TryGetValue(field.Field, out var foundIdx) ? foundIdx : -1;
            if (index < 0)
                throw Refuse(field, $"the record {info.Key} has no field {field.Field}");
            object? value;
            if (SetsAsIs(field.Value, field))
            {
                if (linesAtLeaves)
                    frame.Line = field.Value.Origin.Location.Line;
                value = Eval(field.Value, frame);
            }
            else
            {
                value = Rebuilt(field.Value, frame, linesAtLeaves);
            }
            var (fieldType, fieldAnalysis) = FieldTypeOf(info, updated, index, frame.Analysis);
            values[index] = Settle(value, fieldType, fieldAnalysis);
        }
        var built = receiver.With(values);
        switch (update.Recheck.Failure)
        {
            case CoreCheckFailure.None:
                return built;
            case not CoreCheckFailure.None when recheckAll:
                Guard(info, values, frame, update);
                return built;
            case CoreCheckFailure.RejectsToCaller when AcceptedAt(frame, info.Checked, info.Module) is { Count: > 0 } accepted:
                try
                {
                    Guard(info, values, frame, update);
                }
                catch (RecordValidationException failed) when (failed.Rejection is { } kind && Accepts(accepted, kind))
                {
                    _observer?.ValueCheckCarried(failed);
                    throw new LandingRejectionException(kind, failed);
                }
                return built;
            default:
                Guard(info, values, frame, update);
                return built;
        }
    }

    private object UpdatedCase(CoreRecordUpdate update, EvaluatedCase copied, UnionInfo union, Frame frame)
    {
        var updated = update.Type ?? update.Receiver.Type ?? throw Refuse(update, "an update of no type");
        var values = (object?[])copied.Values.Clone();
        foreach (var field in update.Updates)
        {
            var index = copied.FieldNames.ToList().IndexOf(field.Field ?? "");
            if (index < 0)
                throw Refuse(field, $"the case {copied.CaseName} has no field {field.Field}");
            var value = SetsAsIs(field.Value, field) ? Eval(field.Value, frame) : Rebuilt(field.Value, frame);
            var (fieldType, fieldAnalysis) = PayloadTypeOf(union, updated, copied.Rank, index, frame.Analysis);
            values[index] = Settle(value, fieldType, fieldAnalysis);
        }
        return NewCase(union, copied.Rank, values);
    }

    private static bool SetsAsIs(CoreExpr value, CoreNode container) => value.Origin != container.Origin || !Rebuilds(value);

    private static bool Rebuilds(CoreExpr value) => value switch
    {
        CoreRecordUpdate or CoreListUpdate or CoreMapUpdate => true,
        CoreBlock { Result: { } result } block => block.Statements.All(statement => statement is CoreLet) && Rebuilds(result),
        CoreLanding landing => Rebuilds(landing.Operand),
        CoreConversion { Conversion: BoundConversionKind.ToAlias } conversion => Rebuilds(conversion.Operand),
        _ => false,
    };

    /// <summary>A field an update rebuilds in place: its lets bound, its landings cast, its nested update run.</summary>
    private object? Rebuilt(CoreExpr core, Frame frame, bool linesAtLeaves = false)
    {
        switch (core)
        {
            case CoreBlock { Result: { } result } block:
                foreach (var statement in block.Statements)
                {
                    var let = (CoreLet)statement;
                    frame.Bind(let.Local, Eval(let.Value, frame));
                }
                return Rebuilt(result, frame, linesAtLeaves);
            case CoreLanding landing:
                return Rebuilt(landing.Operand, frame, linesAtLeaves);
            case CoreRecordUpdate nested when linesAtLeaves:
                return UpdateValue(nested, frame, linesAtLeaves, recheckAll: false);
            case CoreListUpdate or CoreMapUpdate when linesAtLeaves:
                throw Refuse(core, "a transition that updates an item of a collection");
            case CoreConversion { Conversion: BoundConversionKind.ToAlias } conversion:
            {
                var inner = Rebuilt(conversion.Operand, frame, linesAtLeaves);
                if (conversion.Type is not { } alias || Resolve(alias, frame.Analysis) is not { } resolution)
                    return inner;
                for (var i = resolution.AliasPath.Count - 2; i >= 0; i--)
                    inner = CastToAlias(resolution.AliasPath[i], inner, frame, conversion);
                return inner;
            }
            default:
                return Eval(core, frame);
        }
    }

    // ── Cases of unions and errors ──────────────────────────────────────────────────────────────────────────────

    internal sealed class UnionInfo
    {
        public required CoreProgramModule Module { get; init; }

        public required string Key { get; init; }

        public required string Name { get; init; }

        public required string FullName { get; init; }

        public required IReadOnlyList<CoreVariant> Variants { get; init; }

        /// <summary>For each case, the fields that the text of a value leaves out, or null for none.</summary>
        public required IReadOnlyList<IReadOnlyList<bool>?> Hidden { get; init; }

        public required IReadOnlyList<BoundType?> TypeCases { get; init; }

        public required bool Event { get; init; }
    }

    private static List<bool>? HiddenOf(CoreProgramModule module, IEnumerable<BoundField> fields, IEnumerable<BoundTag> owner)
    {
        bool Redacts(IEnumerable<BoundTag> tags) => tags.Any(tag => module.Analysis.RedactingTags.Contains(tag.Site));
        var whole = Redacts(owner);
        var hidden = fields.Select(field => whole || Redacts(field.Tags)).ToList();
        return hidden.Contains(true) ? hidden : null;
    }

    private static IReadOnlyList<bool>?[] HiddenOf(
        CoreProgramModule module, IEnumerable<CoreVariant> variants, IEnumerable<BoundVariant>? written) =>
        [.. variants.Select(variant => written?.FirstOrDefault(each => each.Name == variant.Name) is { } declared
            ? HiddenOf(module, declared.Fields, [])
            : null)];

    private readonly Dictionary<string, UnionInfo> _unions = new(StringComparer.Ordinal);

    internal UnionInfo? UnionOf(BoundType owner, ModuleAnalysis analysis)
    {
        var resolved = BaseOf(owner, analysis) ?? owner;
        if (resolved.Identity is not BoundTypeIdentity.Declared declared)
            return null;
        var key = $"{declared.ModuleName}.{declared.Name}";
        if (_unions.TryGetValue(key, out var known))
            return known;
        if (_program.Declaration(declared.ModuleName, declared.Name) is not { } found)
            return null;
        var info = found.Decl switch
        {
            CoreUnion union => new UnionInfo
            {
                Module = found.Module,
                Key = key,
                Name = union.Name,
                FullName = Qualified(found.Module, union.Name),
                Variants = union.Variants,
                Hidden = HiddenOf(found.Module, union.Variants, found.Module.Core.Source.Declaration<BoundUnionDecl>(union.Name)?.Variants),
                TypeCases = union.TypeCases,
                Event = _program.EventUnions.Contains(union.Name) || _program.EventUnions.Contains(key),
            },
            CoreError error => new UnionInfo
            {
                Module = found.Module,
                Key = key,
                Name = error.Name,
                FullName = Qualified(found.Module, error.Name),
                Variants = error.Variants,
                Hidden = HiddenOf(found.Module, error.Variants, found.Module.Core.Source.Declaration<BoundErrorDecl>(error.Name)?.Variants),
                TypeCases = [],
                Event = false,
            },
            _ => null,
        };
        if (info is not null)
            _unions[key] = info;
        return info;
    }

    private object? CaseValue(CoreCaseConstruct construct, Frame frame)
    {
        var owner = construct.Owner ?? construct.Type ?? throw Refuse(construct, $"the case {construct.Case} has no owner");
        if (TypeCaseHolding(owner, construct.Case, frame.Analysis) is { } holding)
        {
            if (construct.Payload.Length != 1)
                throw Refuse(construct, "a type case built from other than one value");
            return IntoTypeUnion(Eval(construct.Payload[0].Value, frame), holding, construct.Case, frame, construct);
        }
        if (Resolve(owner, frame.Analysis) is { AliasHops: > 0, Base.Identity: BoundTypeIdentity.BuiltIn } && construct.Payload.Length == 0)
            return InlineRejection(AliasOf(owner, construct), construct.Case);
        if (construct.Payload.Length == 0 && BuiltInCase(owner, construct.Case, frame) is { } builtIn)
            return builtIn;
        if (construct.Payload.Length == 0 && RecordDeclaringInline(owner, construct.Case, frame, construct) is { } record)
            return InlineRejection(record, construct.Case);
        var union = UnionOf(owner, frame.Analysis) ?? throw Refuse(construct, $"the case {construct.Case} of a built-in owner");
        var index = union.Variants.ToList().FindIndex(variant => variant.Name == construct.Case);
        if (index < 0)
            throw Refuse(construct, $"{union.Key} has no case {construct.Case}");
        var variant = union.Variants[index];
        var values = new object?[variant.Fields.Length];
        if (construct.Payload.All(field => field.Field is null))
        {
            if (construct.Payload.Length != values.Length)
                throw Refuse(construct, $"the case {construct.Case} is built from {construct.Payload.Length} values");
            for (var i = 0; i < values.Length; i++)
                values[i] = Eval(construct.Payload[i].Value, frame);
        }
        else
        {
            var slots = new int[construct.Payload.Length];
            for (var i = 0; i < values.Length; i++)
            {
                var name = variant.Fields[i].Name;
                var written = construct.Payload.IndexOf(construct.Payload.FirstOrDefault(each => each.Field == name)
                    ?? throw Refuse(construct, $"the case {construct.Case} is built without {name}"));
                slots[written] = i;
            }
            // The payload runs in the order the source writes it (ADR-0072).
            for (var i = 0; i < construct.Payload.Length; i++)
                values[slots[i]] = Eval(construct.Payload[i].Value, frame);
        }
        for (var i = 0; i < values.Length; i++)
        {
            var (fieldType, fieldAnalysis) = PayloadTypeOf(union, construct.Type ?? owner, index, i, frame.Analysis);
            values[i] = Settle(values[i], fieldType, fieldAnalysis);
        }
        return NewCase(union, index, values);
    }

    /// <summary>The type of field <paramref name="index"/> of a case of <paramref name="union"/>, as
    /// <see cref="FieldTypeOf"/> gives it for a record: a generic union's type arguments are those of
    /// <paramref name="type"/>, the union or its narrowed case.</summary>
    private static (BoundType? Type, ModuleAnalysis Analysis) PayloadTypeOf(
        UnionInfo union, BoundType type, int @case, int index, ModuleAnalysis analysis)
    {
        var declared = union.Variants[@case].Fields[index].Type;
        var instance = analysis.UnionOfCase(type) ?? type;
        return declared is not null && analysis.GenericUnionOf(instance) is not null
            ? (analysis.Instantiated(declared, instance), analysis)
            : (declared, union.Module.Analysis);
    }

    private static object NewCase(UnionInfo union, int index, object?[] values)
    {
        var variant = union.Variants[index];
        var fields = variant.Fields.Select(field => field.Name).ToList();
        var fullName = $"{union.FullName}+Variants+{variant.Name}";
        EvaluatedCase @case = union.Event
            ? new EvaluatedEventCase(union.Key, variant.Name, index, fullName, fields, values, union.Hidden[index])
            : new EvaluatedCase(union.Key, variant.Name, index, fullName, fields, values, union.Hidden[index]);
        if (union.TypeCases.Count == 0)
            return @case;
        return new EvaluatedTypeUnion(union.Key, union.Name, union.FullName, union.TypeCases.Count + index, variant.Name, @case);
    }

    /// <summary><c>new Union(value)</c>: a value of a type case wrapped in its union.</summary>
    internal object IntoTypeUnion(object? value, BoundType unionType, string caseName, Frame frame, CoreNode at)
    {
        var union = UnionOf(unionType, frame.Analysis) ?? throw Refuse(at, "a type case of no declared union");
        if (value is EvaluatedTypeUnion already && already.Declaration == union.Key)
            return already;
        // Two cases can hold one kind of container, so the case the conversion names comes before the first that fits.
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < union.TypeCases.Count; i++)
            {
                if (union.TypeCases[i] is { } listed && frame.Analysis.Instantiated(listed, unionType) is var caseType
                    && UnionCases.NameOf(listed.Name) is var tag
                    && (pass == 1 || string.Equals(tag, caseName, StringComparison.Ordinal))
                    && ValueIs(value, caseType, union.Module.Analysis, at))
                {
                    return new EvaluatedTypeUnion(union.Key, union.Name, union.FullName, i, tag, value, caseType);
                }
            }
        }
        throw Refuse(at, $"{Kind(value)} that is no type case of {union.Key}");
    }

    private object? MemberOfOwner(BoundType? owner, string name, CoreNode at, Frame frame)
    {
        if (owner is null)
            throw Refuse(at, $"the member {name} has no owner");
        if (Resolve(owner, frame.Analysis) is { AliasHops: > 0, Base.Identity: BoundTypeIdentity.BuiltIn })
            return InlineRejection(AliasOf(owner, at), name);
        if (RecordDeclaringInline(owner, name, frame, at) is { } record)
            return InlineRejection(record, name);
        var resolved = BaseOf(owner, frame.Analysis) ?? owner;
        if (resolved.Identity is BoundTypeIdentity.Declared declared
            && _program.Declaration(declared.ModuleName, declared.Name) is { Decl: CoreEnum @enum } found)
        {
            var member = @enum.Members.FirstOrDefault(each => each.Name == name) ?? throw Refuse(at, $"{declared.Name} has no member {name}");
            return new EvaluatedEnum($"{declared.ModuleName}.{declared.Name}", @enum.Name, Qualified(found.Module, @enum.Name), member.Name, member.Value, member.WireString);
        }
        if (BuiltInCase(owner, name, frame) is { } builtIn)
            return builtIn;
        var union = UnionOf(owner, frame.Analysis) ?? throw Refuse(at, $"the member {name} of a built-in owner");
        var index = union.Variants.ToList().FindIndex(variant => variant.Name == name);
        if (index < 0 || union.Variants[index].Fields.Length > 0)
            throw Refuse(at, $"{union.Key} has no case {name} of no payload");
        return NewCase(union, index, []);
    }

    /// <summary>A case of no payload of a built-in union the runtime lays out (such as <c>Locale.Invariant</c>):
    /// the static member the emitted C# names, or null.</summary>
    private object? BuiltInCase(BoundType owner, string name, Frame frame)
    {
        if (BuiltInNameOf(owner, frame.Analysis) is not { } builtIn
            || !VariantDomains.IsBuiltInUnionName(builtIn) && !VariantDomains.IsBuiltInErrorName(builtIn))
            return null;
        var spelled = Naming.HostTypeMapping.MapType(builtIn);
        const string global = "global::";
        var type = typeof(Locale).Assembly.GetType(spelled.StartsWith(global, StringComparison.Ordinal) ? spelled.Substring(global.Length) : spelled);
        if (type is null)
            return null;
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static;
        var value = type.GetField(name, flags)?.GetValue(null) ?? type.GetProperty(name, flags)?.GetValue(null);
        return value is not null && type.IsInstanceOfType(value) ? value : null;
    }

    /// <summary>The built-in union and the case of <paramref name="value"/>, which the runtime lays out, or null.</summary>
    internal static (string Union, string Case)? BuiltInCaseOf(object? value) =>
        value is IBuiltInVariant && value.GetType() is { BaseType: { } union } @case ? (union.Name, @case.Name) : null;

    // ── Examples ────────────────────────────────────────────────────────────────────────────────────────────────

    private readonly Dictionary<string, object?> _constants = new(StringComparer.Ordinal);

    private readonly HashSet<string> _evaluatingConstants = new(StringComparer.Ordinal);

    /// <summary>The value of the module constant <paramref name="module"/>.<paramref name="name"/>: its initializer
    /// runs on the first read and records into no row, and every later read of this interpreter gets that value. A
    /// refusal points at <paramref name="at"/>, or at the initializer when no read site is given.</summary>
    internal object? ConstantValue(string module, string name, CoreNode? at = null)
    {
        var key = $"{module}.{name}";
        if (_constants.TryGetValue(key, out var known))
            return known;
        if (_program.Constant(module, name) is not var (owner, constant))
            throw at is null
                ? new InvalidOperationException($"the constant {key} has no core IR")
                : Refuse(at, $"the constant {key} has no core IR");
        at ??= constant.Value;
        if (!_evaluatingConstants.Add(key))
            throw Refuse(at, $"the constant {key} reads itself");
        try
        {
            var frame = new Frame(owner, CoreProgram.FrameSizeOf(constant.Locals));
            var value = VerificationContext.Unrecorded(() => Settle(Eval(constant.Value, frame), constant.Type, owner.Analysis));
            _constants[key] = value;
            return value;
        }
        finally
        {
            _evaluatingConstants.Remove(key);
        }
    }

    private Dictionary<string, object?>? _examples;

    private readonly HashSet<string> _evaluatingExamples = new(StringComparer.Ordinal);

    private object? ExampleValue(BoundType? owner, string name, CoreNode at, Frame frame)
    {
        if (owner is null)
            throw Refuse(at, $"the example {name} has no owner");
        var info = RecordOf(owner, frame.Analysis, at);
        var key = $"{info.Key}.{name}";
        if (_examples is not null && _examples.TryGetValue(key, out var known))
            return known;
        var example = info.Core.Examples.FirstOrDefault(each => each.Name == name) ?? throw Refuse(at, $"{info.Key} has no example {name}");
        // A branch, lambda or rejection to the caller needs a function's context, which the example lacks.
        if (example.Fields.SelectMany(field => CoreWalk.DescendantsAndSelf(field.Value))
            .Any(node => node is CoreIf or CoreConditional or CoreDecision or CoreLambda
                or CoreLanding { Failure: not (CoreCheckFailure.None or CoreCheckFailure.Throws) }
                or CoreAliasCreate { Failure: not (CoreCheckFailure.None or CoreCheckFailure.Throws) }
                or CoreRecord { Recheck.Failure: not (CoreCheckFailure.None or CoreCheckFailure.Throws) }))
            throw Refuse(at, $"the example {key} needs a function's context when it is first read");
        if (!_evaluatingExamples.Add(key))
            throw Refuse(at, $"the example {key} reads itself");
        try
        {
            var exampleFrame = new Frame(info.Module, 1);
            var values = new object?[info.FieldNames.Count];
            var given = new bool[values.Length];
            foreach (var field in example.Fields)
            {
                var index = field.Field is not null && info.FieldIndices.TryGetValue(field.Field, out var foundIdx) ? foundIdx : -1;
                if (index < 0)
                    throw Refuse(field, $"the example {key} names no field {field.Field}");
                values[index] = Settle(Eval(field.Value, exampleFrame), info.Core.Fields[index].Type, info.Module.Analysis);
                given[index] = true;
            }
            if (given.Any(set => !set))
                throw Refuse(at, $"the example {key} leaves a field to its default");
            var built = Construct(info, values);
            (_examples ??= new Dictionary<string, object?>(StringComparer.Ordinal))[key] = built;
            return built;
        }
        finally
        {
            _evaluatingExamples.Remove(key);
        }
    }
}
