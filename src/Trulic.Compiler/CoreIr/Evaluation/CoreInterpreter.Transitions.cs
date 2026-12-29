using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>The transitions and facts of a <c>transitions</c> block, as <c>TransitionEmitter</c> writes them: a
/// transition walks the checks its state and parameters hold when the block checks at entry, marks the subject, records
/// its call, takes the first arm whose source and guard hold, records the arrow, runs the arrow's checks, and gives the
/// next state; with no arm it rejects through <c>otherwise</c> or refuses the move. A fact does the same over the case
/// of the fact it is given, and a replay folds facts in order from a state.</summary>
internal sealed partial class CoreInterpreter
{
    /// <summary>One <c>transitions</c> block of the program with the facts its methods need.</summary>
    internal sealed class MachineInfo
    {
        public required CoreProgramModule Module { get; init; }

        public required CoreStateMachine Core { get; init; }

        /// <summary>The block as the typed IR binds it.</summary>
        public required Hir.BoundTransitions Block { get; init; }

        /// <summary>The owner as <c>Module.Owner</c>, which each method's target extends.</summary>
        public required string Host { get; init; }

        public required BoundType OwnerType { get; init; }

        /// <summary>Whether the owner's own checks run on the state at entry (<c>__Verify(self)</c>).</summary>
        public required bool StateChecked { get; init; }

        /// <summary>Whether the block's methods walk their inputs before the body: the owner checks, a transition's
        /// parameter carries checks, or a fact union does.</summary>
        public required bool EntryChecked { get; init; }

        /// <summary>The author's error a transition's check or <c>otherwise</c> rejects with.</summary>
        public required VariantDomain? Error { get; init; }

        public required bool OwnsTypeCases { get; init; }

        /// <summary>The full names of the type arguments of the block's rejection channel: its state and its error.</summary>
        public required (string State, string Error) Channel { get; init; }
    }

    private readonly Dictionary<string, MachineInfo> _machines = new(StringComparer.Ordinal);

    internal MachineInfo MachineOf(CoreProgramModule module, string owner, CoreNode? at)
    {
        var key = $"{module.Name}.{owner}";
        if (_machines.TryGetValue(key, out var known))
            return known;
        Exception Refused(string reason) => at is null ? Refuse(reason) : Refuse(at, reason);
        var machine = module.Core.Declarations
            .Select(declaration => declaration switch
            {
                CoreRecordDecl record => record.Transitions,
                CoreUnion union => union.Transitions,
                _ => null,
            })
            .FirstOrDefault(found => found is not null && string.Equals(found.Owner, owner, StringComparison.Ordinal))
            ?? throw Refused($"the transitions of {key} have no core IR");
        var declaration = module.Core.Source.Declarations.FirstOrDefault(each => each is Hir.BoundRecordDecl or Hir.BoundUnionDecl
            && string.Equals(each.Name, owner, StringComparison.Ordinal));
        var block = module.Core.Source.Declarations
            .Select(each => each switch
            {
                Hir.BoundRecordDecl record when record.Name == owner => record.Transitions,
                Hir.BoundUnionDecl union when union.Name == owner => union.Transitions,
                _ => null,
            })
            .FirstOrDefault(found => found is not null) ?? throw Refused($"{key} declares no transitions");
        if (machine.Operations.Length != block.Entries.Length || machine.Facts.Length != block.Handles.Length)
            throw Refused($"the transitions of {key} lower to other operations than they declare");
        var typeParameters = declaration switch
        {
            Hir.BoundRecordDecl record => record.TypeParameters,
            Hir.BoundUnionDecl union => union.TypeParameters,
            _ => [],
        };
        if (typeParameters.Length > 0)
            throw Refused($"the transitions of the generic {key}");
        var analysis = module.Analysis;
        var ownerType = analysis.BindTypeNamed(owner) ?? throw Refused($"the owner {key} has no type");
        bool Carries(BoundType type) => CheckCarriers.Carries(type, analysis, typeParametersCarry: false, new HashSet<string>(StringComparer.Ordinal));
        foreach (var parameter in block.Entries.SelectMany(entry => entry.Parameters))
        {
            if (parameter.Type.Type is { } type
                && CheckCarriers.Carries(type, analysis, typeParametersCarry: true, new HashSet<string>(StringComparer.Ordinal), static (_, _) => false))
                throw Refused($"a transition of {key} takes a value whose checks run at run time");
        }
        var stateChecked = CheckCarriers.Carries(ownerType, analysis, typeParametersCarry: true, new HashSet<string>(StringComparer.Ordinal));
        var commands = block.Entries.Any(entry => entry.Parameters.Any(parameter => parameter.Type.Type is { } type && Carries(type)));
        var facts = block.Handles.Any(group => group.Union.Type is { } union && Carries(union));
        var info = new MachineInfo
        {
            Module = module,
            Core = machine,
            Block = block,
            Host = key,
            OwnerType = ownerType,
            StateChecked = stateChecked,
            EntryChecked = stateChecked || commands || facts,
            Error = block.ErrorIn(analysis),
            OwnsTypeCases = block.TargetField is null && declaration is Hir.BoundUnionDecl { TypeCases.Length: > 0 },
            Channel = (StateTypeName(module, owner, machine, at), ErrorTypeName(block.ErrorIn(analysis), at)),
        };
        _machines[key] = info;
        return info;
    }

    private string StateTypeName(CoreProgramModule module, string owner, CoreStateMachine machine, CoreNode? at)
    {
        if (machine.TargetField is null)
            return Qualified(module, owner);
        if (machine.StateType is { Identity: BoundTypeIdentity.Declared declared, TypeArguments.Count: 0 }
            && _program.Module(declared.ModuleName) is { } declaring)
            return Qualified(declaring, declared.Name);
        throw at is null ? Refuse("a transitions block whose state is no declared type") : Refuse(at, "a transitions block whose state is no declared type");
    }

    private string ErrorTypeName(VariantDomain? error, CoreNode? at)
    {
        if (error is null)
            return "Trulic.Runtime.NoRejection";
        if (error.DeclaringModule is { } name && _program.Module(name) is { } declaring)
            return Qualified(declaring, error.Name);
        throw at is null ? Refuse($"the error {error.Name} has no module") : Refuse(at, $"the error {error.Name} has no module");
    }

    // ── Transitions ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Calls the transition at <paramref name="index"/> of <paramref name="machine"/> through its public
    /// method: the entry walk, then the body.</summary>
    private Result<object?, object?> InvokeTransition(
        MachineInfo machine, int index, object? self, object?[] parameters, IReadOnlyDictionary<string, object?> capabilities, CoreNode at)
    {
        var operation = machine.Core.Operations[index];
        var entry = machine.Block.Entries[index];
        var creation = operation.Kind == CoreOperationKind.Creation;
        if (operation.Kind == CoreOperationKind.Fact)
            throw Refuse(at, $"the fact {entry.Name} is called as a transition");
        if (parameters.Length != entry.Parameters.Length || parameters.Length != operation.Parameters.Length)
            throw Refuse(at, $"the transition {entry.Name} is called with {parameters.Length} arguments");
        var analysis = machine.Module.Analysis;
        if (machine.EntryChecked)
        {
            if (!creation && machine.StateChecked)
                WalkChecks(machine.OwnerType, self, analysis, at);
            for (var i = 0; i < entry.Parameters.Length; i++)
            {
                if (entry.Parameters[i].Type.Type is { } type && CarriesChecks(type, analysis))
                    WalkChecks(type, parameters[i], analysis, at);
            }
        }
        return TransitionBody(machine, operation, entry, self, parameters, capabilities);
    }

    /// <summary>A transition's method body: the subject mark, the call record, then the arms.</summary>
    private Result<object?, object?> TransitionBody(
        MachineInfo machine, CoreOperation operation, Hir.BoundTransitionEntry entry, object? self, object?[] parameters,
        IReadOnlyDictionary<string, object?> capabilities)
    {
        if (operation.Delegation is not null)
            throw Refuse(operation, $"the decorated transition {entry.Name}");
        var creation = operation.Kind == CoreOperationKind.Creation;
        var target = CoreStateMachine.TargetOf(machine.Core, operation);
        _budget.Enter();
        try
        {
            var normalized = NormalizedCapabilities(capabilities);
            VerificationContext.TransitionBegins();
            var frame = new Frame(machine.Module, CoreProgram.FrameSizeOf(operation.Locals))
            {
                Self = creation ? null : self,
                Intents = entry.Emits ? [] : null,
                Capabilities = normalized,
                BranchTarget = target,
            };
            if (operation.State is { } state && !creation)
                frame.Bind(state, self);
            for (var i = 0; i < parameters.Length; i++)
            {
                parameters[i] = Settle(parameters[i], operation.Parameters[i].Type, frame.Analysis);
                frame.Bind(operation.Parameters[i], parameters[i]);
            }
            object?[] recorded = creation ? [.. parameters] : [self, .. parameters];
            frame.Call = VerificationContext.IsActive ? VerificationContext.EnterCall(target, 0, recorded) : -1;
            try
            {
                var result = creation
                    ? CreationChain(machine, operation, entry, frame)
                    : ArmSwitch(machine, operation, entry, self, frame);
                return frame.Call < 0 ? result : VerificationContext.Exited(frame.Call, 0, frame.Line, result);
            }
            catch (Exception thrown) when (thrown is not CoreEvaluationRefusal)
            {
                VerificationContext.Threw(frame.Call, 0, frame.Line, thrown);
                throw;
            }
        }
        finally
        {
            _budget.Exit();
        }
    }

    /// <summary>The capabilities a method reads, an instant one at universal time as the emitted method normalizes it.</summary>
    private static Dictionary<string, object?> NormalizedCapabilities(IReadOnlyDictionary<string, object?> capabilities)
    {
        var normalized = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in capabilities)
            normalized[pair.Key] = pair.Value is DateTimeOffset instant ? instant.ToUniversalTime() : pair.Value;
        return normalized;
    }

    /// <summary>The switch over the state: the arms in order, then the sources <c>otherwise</c> rejects, then a refusal of
    /// the move.</summary>
    private static Result<object?, object?> NotAllowed(MachineInfo machine, object? state, string command) =>
        Result.Error<object?, object?>(EvaluatedTransitionRejection.NotAllowed(machine.Channel.State, machine.Channel.Error, state, command));

    private static Result<object?, object?> Rejected(MachineInfo machine, object? error) =>
        Result.Error<object?, object?>(EvaluatedTransitionRejection.Rejected(machine.Channel.State, machine.Channel.Error, error));

    private Result<object?, object?> ArmSwitch(MachineInfo machine, CoreOperation operation, Hir.BoundTransitionEntry entry, object? self, Frame frame)
    {
        var state = machine.Core.TargetField is { } field ? ReadMember(self, field, operation) : self;
        var closedAll = false;
        foreach (var arms in operation.Arms.GroupBy(arm => arm.ArrowIndex))
        {
            if (closedAll)
                break;
            foreach (var arm in arms)
            {
                if (arm.Shadowed || arm.SourceCase is null)
                    continue;
                if (ArmHolds(operation, arm, self, null, frame))
                    return ArrowOutcome(machine, arm, operation, self, frame);
                closedAll |= arm.SourceCase == TransitionChains.Any && arm.Guard is null && arm.Bindings.IsEmpty && arm.Source is CoreTrue;
            }
        }
        if (operation.OtherwiseRejects is { } rejects && operation.OtherwiseSite is { } otherwise)
        {
            foreach (var source in operation.OtherwiseSources)
            {
                var any = source == TransitionChains.Any;
                if (any || IsStateCase(state, source, machine, operation))
                    return Otherwise(machine, operation, otherwise, rejects, frame);
                closedAll |= any;
            }
        }
        if (closedAll)
            throw Refuse(operation, $"the transition {entry.Name} takes no arm of a closed switch");
        return NotAllowed(machine, state, entry.Name);
    }

    /// <summary>A creation: its arms in order, the first whose guard holds building the state.</summary>
    private Result<object?, object?> CreationChain(MachineInfo machine, CoreOperation operation, Hir.BoundTransitionEntry entry, Frame frame)
    {
        foreach (var arm in operation.Arms)
        {
            if (arm.Guard is { } guard)
            {
                frame.Line = guard.Origin.Location.Line;
                if (!Guard(guard, frame))
                    continue;
            }
            return ArrowOutcome(machine, arm, operation, self: null, frame);
        }
        if (operation.OtherwiseRejects is { } rejects && operation.OtherwiseSite is { } otherwise)
            return Otherwise(machine, operation, otherwise, rejects, frame);
        throw new InvalidOperationException($"transition '{entry.Name}' has no arrow whose guard holds");
    }

    private Result<object?, object?> Otherwise(MachineInfo machine, CoreOperation operation, CoreOrigin otherwise, CoreExpr rejects, Frame frame)
    {
        frame.Line = otherwise.Location.Line;
        RecordBranch(_sites.Of(operation), 0);
        return Rejected(machine, RejectionValue(rejects, frame));
    }

    /// <summary>Whether <paramref name="arm"/> takes the state: its source test and what it binds, then its guard. A
    /// fact's arm tests the fact's head first.</summary>
    private bool ArmHolds(CoreOperation operation, CoreTransitionArm arm, object? self, CoreFactHandler? fact, Frame frame)
    {
        var scrutinees = new Dictionary<CoreLocal, Held>(ReferenceComparer<CoreLocal>.Instance);
        if (operation.State is { } state)
            scrutinees[state] = new Held(self, state.Type);
        if (fact is not null)
            scrutinees[fact.Fact] = new Held(frame.Read(fact.Fact), fact.Fact.Type);
        var tests = new BranchTests(this, new Staged(-1, [], scrutinees, subjectEmits: false), frame);
        bool Holds(CoreTest test, IEnumerable<CoreBinding> bindings)
        {
            if (!tests.Holds(test))
                return false;
            foreach (var binding in bindings)
            {
                if (binding.Local.SourceName != "_")
                    frame.Bind(binding.Local, tests.Read(binding.Value).Value);
            }
            return true;
        }
        if (fact is not null && !Holds(fact.Head, fact.Bindings))
            return false;
        if (!Holds(arm.Source, arm.Bindings))
            return false;
        if (arm.Guard is not { } guard)
            return true;
        frame.Line = guard.Origin.Location.Line;
        return Guard(guard, frame);
    }

    /// <summary>Whether the state is the case <paramref name="source"/> of the state's union.</summary>
    private static bool IsStateCase(object? state, string source, MachineInfo machine, CoreNode at)
    {
        if (state is EvaluatedTypeUnion)
            throw Refuse(at, "an otherwise source of a union with type cases");
        return IsCase(state, machine.Core.StateType, source, tested: null, at, machine.Module.Analysis);
    }

    /// <summary>The value an arrow gives: the arrow recorded, each of its checks, then the next state.</summary>
    private Result<object?, object?> ArrowOutcome(
        MachineInfo machine, CoreTransitionArm arm, CoreOperation operation, object? self, Frame frame)
    {
        frame.Line = CoreStateMachine.ArrowSiteOf(machine.Core, arm).Location.Line;
        RecordBranch(_sites.Of(arm), 0);
        foreach (var check in arm.Checks)
        {
            frame.Line = check.Condition.Origin.Location.Line;
            if (!Guard(check.Condition, frame))
                return Rejected(machine, RejectionValue(check.Rejects, frame));
        }
        return Succeeded(arm, operation, self, frame);
    }

    private Result<object?, object?> Succeeded(CoreTransitionArm arm, CoreOperation operation, object? self, Frame frame)
    {
        var state = Success(arm, operation.State, self, frame);
        if (frame.Intents is not { } events)
            return Result.Ok<object?, object?>(state);
        foreach (var value in arm.Events)
        {
            frame.Line = value.Origin.Location.Line;
            var item = UnwrapAlias(Eval(value, frame), AliasHopsOf(value.Type, frame.Analysis));
            events.Add(item as IDomainIntent ?? throw Refuse(value, "a command emitted a value that is no event"));
        }
        return Result.Ok<object?, object?>(new DomainOutcome<object?>(state, events));
    }

    /// <summary>The state an arm moves to: the state itself, the value it becomes, or the state with its fields moved
    /// and updated, each value's line recorded and the owner's checks run again when it re-checks.</summary>
    private object? Success(CoreTransitionArm arm, CoreLocal? state, object? self, Frame frame)
    {
        var next = arm.NextState;
        if (next is CoreSelf || (next is CoreLocalRef { Local: var local } && state is not null && local == state))
            return self;
        if (next is not CoreRecordUpdate update)
        {
            frame.Line = next.Origin.Location.Line;
            return Eval(next, frame);
        }
        if (update.Updates.IsEmpty)
            return self;
        return UpdateInWrittenOrder(update, frame, linesAtLeaves: true, recheckAll: true);
    }

    /// <summary>The value a check or an <c>otherwise</c> rejects with: a value of an alias leaves its alias layers, while
    /// a kind of an alias's checks is whole.</summary>
    private object? RejectionValue(CoreExpr rejection, Frame frame)
    {
        var written = Eval(rejection, frame);
        return IsAliasRejection(rejection, frame.Analysis) || rejection is CoreCaseConstruct
            ? written
            : UnwrapAlias(written, AliasHopsOf(rejection.Type, frame.Analysis));
    }

    // ── Facts ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Takes one fact of the <c>handles</c> group at <paramref name="index"/> into the state, as the body of its
    /// <c>Apply</c> does: the subject mark, the call record, the case of the fact, then its first arm that holds.</summary>
    private object? FactBody(MachineInfo machine, int index, object? self, object? fact, CoreNode at, bool live)
    {
        var dispatch = machine.Core.Facts[index];
        var group = machine.Block.Handles[index];
        var target = CoreStateMachine.TargetOf(machine.Core, dispatch);
        var errors = group.ErrorIn(machine.Module.Analysis) is not null;
        _budget.Enter();
        try
        {
            VerificationContext.TransitionBegins();
            var frame = new Frame(machine.Module, 1)
            {
                Self = self,
                BranchTarget = target,
                Intents = live && group.ReturnsOutcome ? [] : null,
            };
            frame.Call = VerificationContext.IsActive ? VerificationContext.EnterCall(target, 0, [self, fact]) : -1;
            try
            {
                var result = FactCase(machine, dispatch, group, self, fact, errors, frame, at);
                if (frame.Call < 0)
                    return result;
                return errors
                    ? VerificationContext.Exited(frame.Call, 0, frame.Line, ResultOf(result, at))
                    : VerificationContext.Exited(frame.Call, 0, frame.Line, result);
            }
            catch (Exception thrown) when (thrown is not CoreEvaluationRefusal)
            {
                VerificationContext.Threw(frame.Call, 0, frame.Line, thrown);
                throw;
            }
        }
        finally
        {
            _budget.Exit();
        }
    }

    private object? FactCase(MachineInfo machine, CoreFactDispatch dispatch, Hir.BoundHandlesGroup group, object? self, object? fact, bool errors, Frame frame, CoreNode at)
    {
        if (fact is EvaluatedTypeUnion)
            throw Refuse(at, "a fact of a union with type cases");
        if (fact is not EvaluatedCase @case)
            throw Refuse(at, $"a fact that is {Kind(fact)}");
        if (dispatch.Handlers.Length != group.Facts.Length)
            throw Refuse(dispatch, $"the handles group at {group.Location} lowers to other facts than it declares");
        var members = dispatch.Handlers.Zip(group.Facts, (handler, written) => (Handler: handler, Fact: written))
            .Where(member => string.Equals(member.Fact.Name, @case.CaseName, StringComparison.Ordinal))
            .ToList();
        if (members.Count == 0)
#pragma warning disable CA2208 // The emitted Apply names its parameter `event`, and its message says so.
            throw new ArgumentException("not a fact of this block", "event");
#pragma warning restore CA2208
        var closedAll = false;
        foreach (var (handler, _) in members)
        {
            if (closedAll)
                break;
            var operation = handler.Operation;
            var size = CoreProgram.FrameSizeOf(operation.Locals.Append(handler.Fact));
            frame.Ensure(size - 1);
            frame.Bind(handler.Fact, fact);
            if (operation.State is { } state)
                frame.Bind(state, self);
            foreach (var arms in operation.Arms.GroupBy(arm => arm.ArrowIndex))
            {
                if (closedAll)
                    break;
                foreach (var arm in arms)
                {
                    if (arm.Shadowed || arm.SourceCase is null)
                        continue;
                    if (ArmHolds(operation, arm, self, handler, frame))
                        return FactOutcome(machine, arm, operation, self, errors, frame);
                    if (arm.SourceCase == TransitionChains.Any && arm.Guard is null)
                        closedAll = true;
                }
            }
        }
        throw new InvalidOperationException($"the fact '{@case.CaseName}' has no arrow from this state");
    }

    private object? FactOutcome(MachineInfo machine, CoreTransitionArm arm, CoreOperation operation, object? self, bool errors, Frame frame)
    {
        frame.Line = CoreStateMachine.ArrowSiteOf(machine.Core, arm).Location.Line;
        RecordBranch(_sites.Of(arm), 0);
        if (!errors)
            return Succeeded(arm, operation, self, frame).Value;
        foreach (var check in arm.Checks)
        {
            frame.Line = check.Condition.Origin.Location.Line;
            if (!Guard(check.Condition, frame))
                return Result.Error<object?, object?>(RejectionValue(check.Rejects, frame));
        }
        return Succeeded(arm, operation, self, frame);
    }

    /// <summary>Takes <paramref name="facts"/> in order into <paramref name="state"/>, as the block's <c>Replay</c>
    /// does; with an error, the first rejection is the result.</summary>
    private object? ReplayFacts(MachineInfo machine, int index, object? state, IReadOnlyList<object?> facts, CoreNode at)
    {
        VerificationContext.ReplayBegins();
        var analysis = machine.Module.Analysis;
        if (machine.EntryChecked && machine.StateChecked)
            WalkChecks(machine.OwnerType, state, analysis, at);
        var factType = machine.Block.Handles[index].Union.Type;
        var errors = machine.Block.Handles[index].ErrorIn(analysis) is not null;
        var current = state;
        foreach (var fact in facts)
        {
            if (machine.EntryChecked && factType is not null)
                WalkChecks(factType, fact, analysis, at);
            var step = FactBody(machine, index, current, fact, at, live: false);
            if (!errors)
            {
                current = step;
                continue;
            }
            var result = ResultOf(step, at);
            if (!result.IsOk)
                return result;
            current = result.Value;
        }
        return errors ? Result.Ok<object?, object?>(current) : current;
    }

    /// <summary>The state the block's <c>init</c> seeds: the record it builds, or the case it starts in.</summary>
    private object? Seed(MachineInfo machine, CoreNode at)
    {
        var plan = TransitionSurface.PlanOf([], machine.Block);
        if (plan.InitialRecord && machine.Core.Init is { Record: { } record } init)
            return Eval(record, new Frame(machine.Module, CoreProgram.FrameSizeOf(init.Locals)));
        if (plan.SeedState && machine.Block.InitState is { } initState)
            return MemberOfOwner(machine.OwnerType, initState, at, new Frame(machine.Module, 1));
        throw Refuse(at, $"the transitions of {machine.Host} seed no state");
    }

    // ── Rows ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A row of a <c>transitions</c> block, as the emitted entry runs it: a row of facts folds them, any other
    /// row calls the transition it names.</summary>
    private void TransitionRow(
        IVerificationRunContext ctx, CoreProgramModule module, string declName, BoundVerifyRow written, CoreVerifyRow row, Frame frame, int carry = 0)
    {
        var machine = MachineOf(module, declName, row);
        if (written.IsFactSequence)
            FactSequenceRow(ctx, machine, written, row, frame, carry);
        else
            CommandRow(ctx, machine, written, row, frame, carry);
    }

    internal object?[] CommandInputs(MachineInfo machine, CoreVerifyRow row)
    {
        if (row.Inputs.Length != 1 || Unconverted(row.Inputs[0].Value) is not CoreTransitionCall call
            || call.Type is { TypeArguments.Count: > 0 } || !machine.Block.CapabilitiesInForce.IsEmpty)
            throw Refuse(row, "a command without a complete set of positional inputs");
        var frame = new Frame(machine.Module, CoreProgram.FrameSizeOf(row.Locals));
        return [.. call.Arguments.Select(argument => Eval(argument, frame))];
    }

    private static CoreExpr Unconverted(CoreExpr value) => value switch
    {
        CoreConversion conversion => Unconverted(conversion.Operand),
        CoreLanding landing => Unconverted(landing.Operand),
        _ => value,
    };

    private void CommandRow(IVerificationRunContext ctx, MachineInfo machine, BoundVerifyRow written, CoreVerifyRow row, Frame frame, int carry)
    {
        var block = machine.Block;
        if (written.CalledTransition is not { } name)
            throw Refuse(row, "a row of transitions that calls no transition");
        var index = block.IndexCalledBy(written);
        if (index < 0 || index >= machine.Core.Operations.Length)
            throw Refuse(row, $"the transition {name} is not declared");
        var operation = machine.Core.Operations[index];
        var argumentNames = written.CallArgumentNames;
        var lowered = row.Inputs.Length > 0 ? Unconverted(row.Inputs[0].Value) as CoreTransitionCall : null;
        if (lowered is null)
            throw Refuse(row, "a row of transitions that lowers to no transition call");
        if (lowered.Type is { TypeArguments.Count: > 0 })
            throw Refuse(row, "a row that pins the type arguments of a transition");

        using var inputs = new RowValues();
        object? before = null;
        object? Call()
        {
            var begun = VerificationContext.BeginSubject(null);
            var positional = new List<object?>();
            var capabilities = new Dictionary<string, object?>(StringComparer.Ordinal);
            var position = 0;
            for (var i = 0; i < argumentNames.Length && i < lowered.Arguments.Length; i++)
            {
                var value = lowered.Arguments[i];
                if (argumentNames[i] is { } named)
                {
                    var capability = Capabilities.Resolve(named) ?? named;
                    capabilities[capability] = inputs.Supply(capability, Eval(value, frame));
                    continue;
                }
                var slot = block.PositionalCallSlot(machine.Core.Owner, written, position++);
                if (slot is { Kind: Analysis.Binding.RowSlotKind.Capability } held)
                    capabilities[held.Name] = inputs.Supply(held.Name, Eval(value, frame));
                else
                    positional.Add(Eval(value, frame));
            }
            var requiredCapabilities = block.CapabilitiesInForce;
            foreach (var capability in requiredCapabilities)
            {
                if (!capabilities.ContainsKey(capability) && ContextCapability(ctx, capability, row) is { } run)
                    capabilities[capability] = run.Value;
            }
            if (requiredCapabilities.Any(capability => !capabilities.ContainsKey(capability)))
                throw Refuse(row, "a row of transitions that leaves a capability with no value");
            frame.Capabilities = capabilities;
            var creation = operation.Kind == CoreOperationKind.Creation;
            if (positional.Count != operation.Parameters.Length + (creation ? 0 : 1))
                throw Refuse(row, $"the row calls {operation.Name} with {positional.Count} arguments");
            var self = creation ? null : positional[0];
            before = self;
            var parameters = creation ? positional.ToArray() : positional.Skip(1).ToArray();
            var result = VerificationContext.EndSubject(begun, InvokeTransition(machine, index, self, parameters, capabilities, row));
            if (!result.IsOk) return result;
            if (carry == 0 && row.Expectation.Emits is not null)
                return result.Value is DomainOutcome<object?> ? result
                    : Result.Ok<object?, object?>(new DomainOutcome<object?>(result.Value, []));
            return result.Value is DomainOutcome<object?> emitted ? Result.Ok<object?, object?>(emitted.Result) : result;
        }

        var expected = written.Expectation;
        var core = row.Expectation;
        if (carry > 0)
        {
            var result = ResultOf(Call(), row);
            if ((expected.Rejects is not null) == result.IsOk)
                throw new InvalidOperationException(BoundVerify.UnexpectedOutcome(written, carry));
            frame.It = expected.Rejects is not null ? before : result.Value;
            return;
        }
        if (expected.RejectsNotAllowed)
        {
            var result = ResultOf(Call(), row);
            if (!result.IsError || result.Error is not EvaluatedTransitionRejection { IsNotAllowed: true })
            {
                ctx.Fail(result.IsError ? result.Error?.ToString() ?? string.Empty : "<ok>", TransitionRejections.NotAllowed);
                return;
            }
            ctx.Pass();
        }
        else if (expected.Rejects is not null && core.Rejects is { } rejectsCore)
        {
            var error = machine.Error;
            RejectsCheck(
                ctx, Call, expected, rejectsCore, error?.Name, error is null ? null : RejectionHeads.SingleChannel(error),
                NamesOf(machine.Module), machine.Module, frame, RejectedError);
        }
        else if (core.Emits is { } events)
        {
            EmitsCheck(ctx, Call, expected, core, events, lowered.Type, returnsResult: true, carriesEvents: true, machine.Module, frame);
        }
        else if (core.Items is { } items)
        {
            var result = ResultOf(Call(), row);
            if (FailOnError(ctx, result))
                return;
            PatternItems(ctx, items, expected.PatternItems!.Value, result.Value, frame);
        }
        else if (core.Value is { } value)
        {
            var result = ResultOf(Call(), row);
            if (FailOnError(ctx, result))
                return;
            StateEquality(ctx, machine, value, core.Comparison, result.Value, frame);
        }
        else
        {
            _ = Call();
            ctx.Pass();
        }
    }

    private static object? RejectedError(object? error) =>
        error is EvaluatedTransitionRejection rejection ? rejection.RejectedError : error;

    private static int IndexOf(System.Collections.Immutable.ImmutableArray<BoundHandlesGroup> nodes, BoundHandlesGroup node)
    {
        for (var i = 0; i < nodes.Length; i++)
        {
            if (ReferenceEquals(nodes[i], node))
                return i;
        }
        return -1;
    }

    /// <summary>The value the run gives a capability a row leaves out, or null when the run gives it none.</summary>
    private static Box? ContextCapability(IVerificationRunContext ctx, string capability, CoreNode at) =>
        ManifestSurface.CapabilityContextAccess(capability) switch
        {
            null => null,
            "ctx.Now" => new Box(ctx.Now),
            "ctx.CauseId" => new Box(ctx.CauseId),
            "ctx.Collation" => new Box(ctx.Collation),
            var access => throw Refuse(at, $"a capability the run gives as {access}"),
        };

    /// <summary>The comparison of a row's state with the value it expects, as the emitted entry compares them.</summary>
    private void StateEquality(IVerificationRunContext ctx, MachineInfo machine, CoreExpr value, string op, object? actual, Frame frame)
    {
        if (machine.OwnsTypeCases)
            throw Refuse(value, "an expected state of a union with type cases");
        var expected = Eval(value, frame);
        ComparisonCheck(ctx, op, CastKind.None, actual, new Expectation(expected, null, false, null), null, frame);
    }

    private void FactSequenceRow(
        IVerificationRunContext ctx, MachineInfo machine, BoundVerifyRow written, CoreVerifyRow row, Frame frame, int carry)
    {
        var module = machine.Module;
        var block = machine.Block;
        var group = block.FactGroupOf(written, module.Analysis, module.Syntax, _program.Syntax)
            ?? throw Refuse(row, "a row of facts of no handles group");
        var index = IndexOf(block.Handles, group);
        var error = group.ErrorIn(module.Analysis);
        var facts = row.Inputs.Length > 0 && Unconverted(row.Inputs[0].Value) is CoreListLiteral list ? list.Elements : [];
        var from = row.Inputs.Length > 1 && written.HasFromState ? row.Inputs[1].Value : null;

        object? before = null;
        object? Call()
        {
            var begun = VerificationContext.BeginSubject(null);
            object? state;
            List<object?> values;
            if (from is not null)
            {
                if (block.TargetField is { } governed)
                {
                    var seed = Seed(machine, row);
                    var moved = Eval(from, frame);
                    state = seed is EvaluatedRecord record
                        ? record.With(RecordWith(record, governed, moved, row))
                        : throw Refuse(row, "a governed state seeded by no record");
                }
                else
                {
                    state = Eval(from, frame);
                }
                values = [.. facts.Select(fact => Eval(fact, frame))];
            }
            else
            {
                values = [.. facts.Select(fact => Eval(fact, frame))];
                state = written.ContinuesHistory ? frame.It : Seed(machine, row);
            }
            before = state;
            return VerificationContext.EndSubject(begun, ReplayFacts(machine, index, state, values, row));
        }

        var expected = written.Expectation;
        var core = row.Expectation;
        if (carry > 0)
        {
            var result = Call();
            if (error is not null && (expected.Rejects is not null) == ResultOf(result, row).IsOk)
                throw new InvalidOperationException(BoundVerify.UnexpectedOutcome(written, carry));
            frame.It = expected.Rejects is not null ? before : error is null ? result : ResultOf(result, row).Value;
            return;
        }
        object? folded;
        if (error is not null)
        {
            if (expected.Rejects is not null && core.Rejects is { } rejectsCore)
            {
                RejectsCheck(ctx, Call, expected, rejectsCore, error.Name, RejectionHeads.SingleChannel(error), NamesOf(module), module, frame);
                return;
            }
            var outcome = ResultOf(Call(), row);
            if (!outcome.IsOk)
            {
                ctx.Fail(HostTypeNames.NameOf(outcome.Error) ?? "<null>", "<folded state>");
                return;
            }
            folded = outcome.Value;
        }
        else
        {
            folded = Call();
        }
        if (core.Items is { } items)
            PatternItems(ctx, items, expected.PatternItems!.Value, folded, frame);
        else if (core.Value is { } value)
            StateEquality(ctx, machine, value, core.Comparison, folded, frame);
        else
            ctx.Pass();
    }

    private static object?[] RecordWith(EvaluatedRecord record, string field, object? value, CoreNode at)
    {
        var values = (object?[])record.Values.Clone();
        var index = record.FieldNames.ToList().IndexOf(field);
        if (index < 0)
            throw Refuse(at, $"the state record has no field {field}");
        values[index] = value;
        return values;
    }
}
