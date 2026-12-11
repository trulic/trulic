using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>What a run of the evaluator reports to a caller that samples a claim over it: a check of a function that
/// fails, and a check of an alias or a record that fails where a value enters it. The caller may throw from either to
/// stop the run; the evaluator catches nothing the caller throws.</summary>
internal interface ICoreRunObserver
{
    /// <summary>Clause <paramref name="clause"/> of <paramref name="function"/> failed. The function rejects next, or
    /// throws when it declares no rejection; <paramref name="rejection"/> evaluates what it rejects with.</summary>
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
    CheckedType Type, CheckClause Check, object? Value, CoreNode? Site, CoreProgramFunction? Function, Exception Thrown);

/// <summary>A <c>forall</c> block of a function: the function, the block's core IR, and its syntax.</summary>
internal sealed class CoreForallScope
{
    internal CoreForallScope(CoreProgramFunction function, CoreForallBlock block, ForallBlock syntax)
    {
        Function = function;
        Block = block;
        Syntax = syntax;
    }

    public CoreProgramFunction Function { get; }

    public CoreForallBlock Block { get; }

    public ForallBlock Syntax { get; }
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
        var syntax = target.Syntax.ForallBlocks.FirstOrDefault(each => each.Location == at);
        return block is null || syntax is null || block.Rows.Length != syntax.Assertions.Count
            ? null
            : new CoreForallScope(target, block, syntax);
    }

    /// <summary>The frame the block's <c>where</c> and rows run in, each binder holding the value at its index.</summary>
    internal static Frame ForallFrame(CoreForallScope scope, IReadOnlyList<object?> binders)
    {
        if (binders.Count != scope.Block.Binders.Length)
            throw Refuse(scope.Block, $"the block binds {scope.Block.Binders.Length} values, and {binders.Count} are given");
        var frame = new Frame(scope.Function.Module, CoreProgram.FrameSizeOf(scope.Block.Locals));
        for (var i = 0; i < binders.Count; i++)
            frame.Bind(scope.Block.Binders[i], binders[i]);
        return frame;
    }

    /// <summary>Whether the bindings in <paramref name="frame"/> pass the block's <c>where</c>.</summary>
    internal bool ForallWhere(CoreForallScope scope, Frame frame) =>
        scope.Block.Where is not { } where || AsBool(Eval(where, frame), where);

    /// <summary>Runs row <paramref name="index"/> of the block: its inputs, the function's body, then its value or
    /// <c>is { … }</c> expectation. A rejection of the function says nothing about the row.</summary>
    internal CoreForallRowOutcome ForallRow(CoreForallScope scope, int index, Frame frame)
    {
        var row = scope.Block.Rows[index];
        var written = scope.Syntax.Assertions[index].Expected;
        var expectation = row.Expectation;
        if (expectation.Rejects is not null || expectation.Emits is not null || expectation.TaggedWith is not null
            || expectation.NotTagged)
            throw Refuse(row, "a forall row that expects a rejection, events or tags");
        var function = scope.Function;
        var arguments = new List<object?>();
        var capabilities = new Dictionary<string, object?>(StringComparer.Ordinal);
        var owned = new List<Collation>();
        try
        {
            foreach (var (slot, input) in WrittenSlots(row))
            {
                var value = Eval(input, frame);
                switch (slot.Kind)
                {
                    case BoundRowSlotKind.Parameter:
                        arguments.Add(value);
                        break;
                    case BoundRowSlotKind.Capability when CapabilityName(slot.Name) == "Collation" && value is string identifier:
                        var collation = Collation.For(identifier);
                        owned.Add(collation);
                        capabilities["Collation"] = collation;
                        break;
                    default:
                        throw Refuse(input, $"a forall row that fills the {slot.Kind} {slot.Name}");
                }
            }
            if (arguments.Count != function.Core.Parameters.Length)
                throw Refuse(row, $"a forall row that passes {arguments.Count} of {function.Core.Parameters.Length} arguments");
            foreach (var name in function.Core.Capabilities.Select(CapabilityName))
            {
                if (!capabilities.ContainsKey(name) && name == "Collation")
                    capabilities[name] = CanonicalCapabilityDefaults.Collation;
            }

            var result = InvokeBody(function, [.. arguments], capabilities);
            var returnsResult = ExternContracts.ReturnsResult(function.Syntax);
            if (returnsResult)
            {
                var outcome = ResultOf(result, row);
                if (outcome.IsError)
                    return CoreForallRowOutcome.Rejected;
                result = outcome.Value;
            }
            if (function.Emits)
                result = OutcomeOf(result).Result;

            var verdict = new RowVerdict();
            var subjectType = function.Module.Analysis.BindType(
                returnsResult ? ExternContracts.GetSuccessType(function.Syntax) : function.Syntax.ReturnType);
            if (expectation.Value is { } expected)
                Comparison(verdict, expected, written.EqualityValue, subjectType, expectation.Comparison, result, frame);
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
            foreach (var collation in owned)
                collation.Dispose();
        }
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

        public void RecordBinding(int bindingId, string name, string renderedValue, bool pii)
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
        return [.. WrittenSlots(row).Select(each => (each.Slot, Eval(each.Input, frame)))];
    }

    // ── Values of declared types ────────────────────────────────────────────────────────────────────────────────

    /// <summary>The value of <paramref name="type"/> that <paramref name="value"/>, a value of its base, lands as:
    /// each alias of the path checks it, the innermost first.</summary>
    internal object? Land(BoundType type, object? value, CoreProgramModule module, CoreNode at)
    {
        if (Resolve(type, module.Analysis) is not { AliasHops: > 0 })
            return Settle(value, type, module.Analysis);
        return CastToAlias(type, value, new Frame(module, 1), at);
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
            var fieldType = info.Core.Fields[i].Type;
            values[i] = Settle(field(info.FieldNames[i], fieldType, info.Module), fieldType, info.Module.Analysis);
        }
        return Construct(info, values, at: at);
    }

    /// <summary>The member <paramref name="name"/> of the enum, or the payload-free case of the union,
    /// <paramref name="owner"/> names.</summary>
    internal object? Member(BoundType owner, string name, CoreProgramModule module, CoreNode at) =>
        MemberOfOwner(owner, name, at, new Frame(module, 1));

    /// <summary>The module that declares <paramref name="type"/>'s base, as the program indexes it.</summary>
    internal CoreProgramModule? DeclaringModule(BoundType type, CoreProgramModule module) =>
        BaseOf(type, module.Analysis) is { Identity: BoundTypeIdentity.Declared declared }
            ? _program.Module(declared.ModuleName)
            : null;
}
