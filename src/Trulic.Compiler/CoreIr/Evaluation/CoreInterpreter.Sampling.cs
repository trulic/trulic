using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>What a run of the evaluator reports to a caller that samples a claim over it: a check of a function that
/// fails, and a check of an alias or a record that fails where a value enters it. The caller may throw from either to
/// stop the run; the evaluator catches nothing the caller throws.</summary>
internal interface ICoreRunObserver
{
    /// <summary>Clause <paramref name="clause"/> of <paramref name="function"/> failed. The function rejects next;
    /// <paramref name="rejection"/> evaluates what it rejects with.</summary>
    void FunctionCheckFailed(CoreProgramFunction function, int clause, Func<object?> rejection);

    /// <summary>A check of an alias or a record failed. The run throws <see cref="CoreValueCheckFailure.Thrown"/>
    /// next; a landing whose function takes the kind turns it into the function's rejection.</summary>
    void ValueCheckFailed(CoreValueCheckFailure failure);

    /// <summary>The function whose body made the landing takes <paramref name="thrown"/>, the exception a failed
    /// check of <see cref="ValueCheckFailed"/> threw, as its rejection: the run returns that rejection next.</summary>
    void ValueCheckCarried(Exception thrown);
}

/// <summary>A failed check of an alias or a record: the checked type, the clause, the value it failed on, the node
/// where the value enters the type, the function whose body runs there (null outside every body), and the exception
/// the run throws.</summary>
internal sealed record CoreValueCheckFailure(
    CheckedType Type, BoundCheck Check, object? Value, CoreNode? Site, CoreProgramFunction? Function, Exception Thrown);

/// <summary>A function a <c>forall</c> block calls rejected: the binding says nothing about the block.</summary>
internal sealed class CoreForallRejectionException : Exception
{
    public CoreForallRejectionException(CoreProgramFunction function, object? rejection)
        : base($"the function {function.Target} rejects")
    {
        Function = function;
        Rejection = rejection;
    }

    public CoreProgramFunction Function { get; }

    public object? Rejection { get; }
}

/// <summary>A <c>forall</c> block of a function: the function, the block's core IR, and its typed IR.</summary>
internal sealed class CoreForallScope
{
    internal CoreForallScope(CoreProgramFunction function, CoreForallBlock block, BoundForall declared)
    {
        Function = function;
        Block = block;
        Declared = declared;
    }

    public CoreProgramFunction Function { get; }

    public CoreForallBlock Block { get; }

    public BoundForall Declared { get; }
}

/// <summary>How one row of a <c>forall</c> block ran for one binding.</summary>
internal enum CoreForallRowOutcome
{
    /// <summary>The row's expectation held.</summary>
    Held,

    /// <summary>The row's expectation did not hold.</summary>
    Failed,

    /// <summary>The function the row calls rejected its inputs, so the row says nothing.</summary>
    Rejected,
}

/// <summary>The runs a sampler makes: the rows of a <c>forall</c> block over drawn bindings, a function's body and its
/// checks over drawn arguments, and values of declared types built from drawn parts (ADR-0049).</summary>
internal sealed partial class CoreInterpreter
{
    private ICoreRunObserver? _observer;

    /// <summary>Whom the runs report failed checks to.</summary>
    internal ICoreRunObserver? Observer
    {
        get => _observer;
        set => _observer = value;
    }

    /// <summary>The name a capability is held by: its declared name.</summary>
    internal static string CapabilityName(string spelling) => Capabilities.Resolve(spelling) ?? spelling;

    // ── forall blocks ───────────────────────────────────────────────────────────────────────────────────────────

    internal CoreForallScope? ForallScope(string module, string function, SourceLocation at)
    {
        if (_program.Function(module, function) is not { } target)
            return null;
        var block = target.Core.Forall.FirstOrDefault(each => each.Origin.Location == at);
        var declared = target.Declared.Forall.FirstOrDefault(each => each.Location == at);
        return block is null || declared is null || block.Rows.Length != declared.Rows.Length
            ? null
            : new CoreForallScope(target, block, declared);
    }

    /// <summary>The frame the block's <c>where</c> and rows run in, each binder holding the value at its index.</summary>
    internal static Frame ForallFrame(CoreForallScope scope, IReadOnlyList<object?> binders)
    {
        if (binders.Count != scope.Block.Binders.Length)
            throw Refuse(scope.Block, $"the block binds {scope.Block.Binders.Length} values, and {binders.Count} are given");
        var frame = new Frame(scope.Function.Module, CoreProgram.FrameSizeOf(scope.Block.Locals)) { UnwrapsCalls = true };
        for (var i = 0; i < binders.Count; i++)
            frame.Bind(scope.Block.Binders[i], binders[i]);
        return frame;
    }

    /// <summary>Whether the bindings in <paramref name="frame"/> pass the block's <c>where</c>.</summary>
    internal bool ForallWhere(CoreForallScope scope, Frame frame) =>
        scope.Block.Where is not { } where || AsBool(Eval(where, frame), where);

    /// <summary>Runs row <paramref name="index"/> of the block: its inputs, the function's body, then its value or
    /// <c>is { … }</c> expectation; or an <c>assert</c> law's condition, whose own calls apply the function. A
    /// rejection excludes an input only from a value comparison.</summary>
    internal CoreForallRowOutcome ForallRow(CoreForallScope scope, int index, Frame frame, Func<int, object?[], object?>? subject,
        Action<object?[], object?>? observe, out object? rejected)
    {
        rejected = null;
        var row = scope.Block.Rows[index];
        var written = scope.Declared.Rows[index].Expectation;
        var expectation = row.Expectation;
        if (expectation.Law is { } law)
            return AsBool(Eval(law, frame), law) ? CoreForallRowOutcome.Held : CoreForallRowOutcome.Failed;
        if (expectation.Emits is not null && scope.Function.Declared.CommandEvents.IsEmpty)
            throw Refuse(row, "a forall row that expects events");
        var function = scope.Function;
        var ctx = VerificationContext.Current ?? throw Refuse(row, "a sample outside a run");
        try
        {
            using var inputs = new RowValues();
            var arguments = PrepareRow(ctx, function, row, frame, inputs);
            var result = subject is not null && frame.Capabilities is { Count: 0 }
                ? subject(index, arguments)
                : InvokeBody(function, arguments, frame.Capabilities);
            observe?.Invoke(arguments, result);
            var returnsResult = function.Declared.Synthesized ? function.Rejects : function.Declared.ReturnsResult;
            if (returnsResult)
            {
                var outcome = ResultOf(result, row);
                if (outcome.IsError)
                {
                    rejected = outcome.Error;
                    if (written.NeverRejects) return CoreForallRowOutcome.Failed;
                    if (expectation.Rejects is not { } rejection) return CoreForallRowOutcome.Rejected;
                    var check = new RowVerdict();
                    var names = NamesOf(function.Module);
                    if (function.Channels is { ListsChannels: true } channels)
                        ChannelRejectsCheck(check, () => result, written, rejection, channels, names, frame);
                    else
                        RejectsCheck(check, () => result, written, rejection, function.Declared.RejectsName,
                            function.Channels, names, function.Module, frame);
                    return check.Held switch
                    {
                        true => CoreForallRowOutcome.Held,
                        false => CoreForallRowOutcome.Failed,
                        null => throw Refuse(row, "an unresolved rejection kind"),
                    };
                }
                result = outcome.Value;
            }
            if (written.NeverRejects) return CoreForallRowOutcome.Held;
            if (written.Rejects is not null) return CoreForallRowOutcome.Failed;

            var verdict = new RowVerdict();
            var subjectType = function.Declared.Synthesized
                ? function.Declared.ReturnType.Type
                : function.Module.Core.Source.SuccessTypeOf(function.Declared);
            // The emitted body returns its value converted to the declared type, as C# widens a Decimal it returns
            // as a Rational.
            if (expectation.Emits is { } events)
            {
                EmitsCheck(verdict, () => result, written, expectation, events, subjectType, returnsResult: false, function.Emits, function.Module, frame);
                return verdict.Held switch
                {
                    true => CoreForallRowOutcome.Held,
                    false => CoreForallRowOutcome.Failed,
                    null => throw Refuse(row, "a command event that the sampler cannot compare"),
                };
            }
            if (function.Emits)
                result = OutcomeOf(result).Result;
            result = SettleTo(result, subjectType, function.Module);
            if (expectation.Value is { } expected)
                Comparison(verdict, expected, written.Equality is not null, subjectType, expectation.Comparison, result, frame);
            else if (expectation.Items is { } items)
                PatternItems(verdict, items, written.PatternItems ?? [], result, frame);
            else
                throw Refuse(row, "a forall row with no expected value");
            return verdict.Held switch
            {
                true => CoreForallRowOutcome.Held,
                false => CoreForallRowOutcome.Failed,
                null => throw Refuse(row, "a forall row whose expectation gave no verdict"),
            };
        }
        finally
        {
            frame.Capabilities = null;
        }
    }

    /// <summary>The success value of a call of <paramref name="function"/> a <c>forall</c> block makes: the value a
    /// rejecting function returns, and the result an emitting one gives. A rejection throws
    /// <see cref="CoreForallRejectionException"/>.</summary>
    private static object? SuccessOf(CoreProgramFunction function, object? returned, CoreNode at)
    {
        if (function.Rejects)
        {
            var outcome = ResultOf(returned, at);
            if (outcome.IsError)
                throw new CoreForallRejectionException(function, outcome.Error);
            returned = outcome.Value;
        }
        return function.Emits ? OutcomeOf(returned).Result : returned;
    }

    /// <summary>The verdict a row's expectation gives.</summary>
    private sealed class RowVerdict : IVerificationRunContext
    {
        public bool? Held { get; private set; }

        public DateTimeOffset Now => CanonicalCapabilityDefaults.Moment;

        public Guid CauseId => CanonicalCapabilityDefaults.CauseId;

        public Collation Collation => CanonicalCapabilityDefaults.Collation;

        public ulong Seed => CanonicalCapabilityDefaults.Seed;

        public System.Threading.CancellationToken CancellationToken => default;

        public bool CapturesBindings => false;

        public void Pass() => Held ??= true;

        public void Fail(string actual, string expected, string? message = null) => Held = false;

        public void Unverified(string reason) => throw Refuse($"a forall row is unverified: {reason}");

        public void Refused(string reason) => throw Refuse($"a forall row is refused: {reason}");

        public void RecordBranch(int branchId, int outcomeId)
        {
        }

        public void RecordBinding(int bindingId, string name, string renderedValue, string[] tags)
        {
        }

        public int EnterCall(string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities) => -1;

        public void ExitCall(int call, int stage, int line, CallExit exit, object? value)
        {
        }
    }

    // ── Functions ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The value check <paramref name="clause"/> of <paramref name="function"/>'s condition gives over
    /// <paramref name="arguments"/>.</summary>
    internal object? CheckCondition(CoreProgramFunction function, int clause, object?[] arguments)
    {
        var core = function.Core;
        if (arguments.Length != core.Parameters.Length)
            throw Refuse($"the function {function.Target} is called with {arguments.Length} arguments");
        if (clause < 0 || clause >= core.Checks.Length)
            throw Refuse($"the function {function.Target} has no check {clause}");
        var frame = new Frame(function.Module, function.FrameSize) { Function = function, BranchTarget = function.Target };
        for (var i = 0; i < arguments.Length; i++)
            frame.Bind(core.Parameters[i], Settle(arguments[i], core.Parameters[i].Type, frame.Analysis));
        return Eval(core.Checks[clause].Condition, frame);
    }

    /// <summary>The verify row of <paramref name="module"/> written at <paramref name="at"/>.</summary>
    internal CoreVerifyRow? VerifyRowAt(string module, SourceLocation at, SourceLocation? end) =>
        _program.Module(module) is { } found
            ? CoreWalk.DescendantsAndSelf(found.Core).OfType<CoreVerifyRow>()
                .FirstOrDefault(row => row.Origin.Location == at && row.Origin.End == end)
            : null;

    /// <summary>Each input <paramref name="row"/> writes, with the slot it fills, evaluated in the row's own frame.</summary>
    internal IReadOnlyList<(BoundRowSlot Slot, object? Value)> RowInputs(string module, CoreVerifyRow row)
    {
        var owner = _program.Module(module) ?? throw Refuse(row, "the row's module has no core IR");
        var frame = new Frame(owner, CoreProgram.FrameSizeOf(row.Locals));
        return RowInputs(row, frame);
    }

    internal IReadOnlyList<(BoundRowSlot Slot, object? Value)> RowInputs(CoreVerifyRow row, Frame frame) =>
        [.. WrittenSlots(row).Select(each => (each.Slot, Eval(each.Input, frame)))];

    // ── Values of declared types ────────────────────────────────────────────────────────────────────────────────

    /// <summary>The value of <paramref name="type"/> that <paramref name="value"/>, a value of its base, lands as:
    /// each alias of the path checks it, the innermost first.</summary>
    internal object? Land(BoundType type, object? value, CoreProgramModule module, CoreNode at)
    {
        if (Resolve(type, module.Analysis) is not { AliasHops: > 0 })
            return Settle(value, type, module.Analysis);
        var frame = RentFrame(module, 1);
        try { return CastToAlias(type, value, frame, at); }
        finally { ReturnFrame(frame); }
    }

    /// <summary>Attempts to land <paramref name="value"/> into <paramref name="type"/> without throwing on a failed check.</summary>
    internal bool TryLand(BoundType type, object? value, CoreProgramModule module, CoreNode at, out object? landed)
    {
        if (Resolve(type, module.Analysis) is not { AliasHops: > 0 })
        {
            landed = Settle(value, type, module.Analysis);
            return true;
        }
        return TryCastToAlias(type, value, at, out landed);
    }

    /// <summary>A record of <paramref name="type"/> whose fields <paramref name="field"/> gives by name, type and the
    /// module the type is read in; its checks run.</summary>
    internal EvaluatedRecord Record(
        BoundType type, CoreProgramModule module, Func<string, BoundType?, CoreProgramModule, object?> field, CoreNode at)
    {
        var info = RecordOf(type, module.Analysis, at);
        var values = new object?[info.FieldNames.Count];
        for (var i = 0; i < values.Length; i++)
        {
            var (fieldType, fieldAnalysis) = FieldTypeOf(info, type, i, module.Analysis);
            var fieldModule = ReferenceEquals(fieldAnalysis, info.Module.Analysis) ? info.Module : module;
            values[i] = Settle(field(info.FieldNames[i], fieldType, fieldModule), fieldType, fieldAnalysis);
        }
        return Construct(info, values, at: at);
    }

    /// <summary>Attempts to build a record of <paramref name="type"/> without throwing on a failed check.</summary>
    internal bool TryRecord(
        BoundType type, CoreProgramModule module, Func<string, BoundType?, CoreProgramModule, (bool Ok, object? Value)> field, CoreNode at, out EvaluatedRecord? built)
    {
        var info = RecordOf(type, module.Analysis, at);
        var values = new object?[info.FieldNames.Count];
        for (var i = 0; i < values.Length; i++)
        {
            var (fieldType, fieldAnalysis) = FieldTypeOf(info, type, i, module.Analysis);
            var fieldModule = ReferenceEquals(fieldAnalysis, info.Module.Analysis) ? info.Module : module;
            var (ok, val) = field(info.FieldNames[i], fieldType, fieldModule);
            if (!ok)
            {
                built = null;
                return false;
            }
            values[i] = Settle(val, fieldType, fieldAnalysis);
        }
        if (!TryGuard(info, values))
        {
            built = null;
            return false;
        }
        built = info.New(values);
        return true;
    }

    internal object PayloadCase(BoundType owner, string name, int count,
        Func<int, BoundType, CoreProgramModule, object?> field, CoreProgramModule module, CoreNode at)
    {
        var union = UnionOf(owner, module.Analysis) ?? throw Refuse(at, "a case without a union");
        var index = union.Variants.ToList().FindIndex(variant => variant.Name == name);
        if (index < 0 || union.Variants[index].Fields.Length != count)
            throw Refuse(at, $"no case {name} with {count} fields on {union.Key}");
        var values = new object?[count];
        for (var i = 0; i < count; i++)
        {
            var (type, analysis) = PayloadTypeOf(union, owner, index, i, module.Analysis);
            if (type is null) throw Refuse(at, "a payload without a type");
            values[i] = Settle(field(i, type, ReferenceEquals(analysis, union.Module.Analysis) ? union.Module : module), type, analysis);
        }
        return NewCase(union, index, values);
    }

    /// <summary>The member <paramref name="name"/> of the enum, or the payload-free case of the union,
    /// <paramref name="owner"/> names.</summary>
    internal object? Member(BoundType owner, string name, CoreProgramModule module, CoreNode at)
    {
        var frame = RentFrame(module, 1);
        try { return MemberOfOwner(owner, name, at, frame); }
        finally { ReturnFrame(frame); }
    }

    /// <summary>The value of the example <paramref name="name"/> that <paramref name="owner"/> declares.</summary>
    internal object? Example(BoundType owner, string name, CoreProgramModule module, CoreNode at)
    {
        var frame = RentFrame(module, 1);
        try { return ExampleValue(owner, name, at, frame); }
        finally { ReturnFrame(frame); }
    }

    /// <summary><paramref name="value"/> as a value of <paramref name="type"/>: a whole number or a decimal widened
    /// to the number type <paramref name="type"/> names, as C# converts a value it returns or passes. A rational a
    /// <c>Decimal</c> slot gets narrows exactly, or throws, as <c>toDecimalExact</c> does: only a program the checker
    /// refuses (TRULIC2115) puts one there, and a sample of it reads the value as the slot's type.</summary>
    internal object? SettleTo(object? value, BoundType? type, CoreProgramModule module) =>
        value is Rational exact && BuiltInNameOf(type, module.Analysis) == "Decimal" && AliasHopsOf(type, module.Analysis) == 0
            ? exact.ToDecimalExact()
            : Settle(value, type, module.Analysis);
}
