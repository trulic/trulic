using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.CoreIr;

internal sealed partial class CoreLowerer
{
    /// <summary>What every operation of one block shares: the owner's type, the field that holds the state, the
    /// state's type, and whether the owner re-runs its checks on an update.</summary>
    private sealed record MachineShape(BoundType? OwnerType, string? TargetField, BoundType? StateType, bool OwnerChecked);

    private CoreStateMachine? LowerStateMachine(BoundDecl owner, BoundTransitions? transitions)
    {
        if (transitions is null)
            return null;
        var ownerType = DeclaredType(owner);
        var stateType = transitions.TargetField is { } field && ownerType is not null
            ? _module.MemberTypeOf(ownerType, field)
            : ownerType;
        var ownerChecked = owner is BoundRecordDecl && (ownerType is null ? null : _analysis.DeclarationOf(ownerType)) is { } declared
            && CheckedType.OfRecord(declared.Declaration) is not null;
        var shape = new MachineShape(ownerType, transitions.TargetField, stateType, ownerChecked);
        var folded = FoldedBlock(owner);
        var decorating = folded is { Decorating: true };

        var operations = decorating
            ? [.. folded!.Entries.Select(entry => LowerDecoratedOperation(entry, transitions, shape))]
            : transitions.Entries.Select(entry => LowerOperation(
                entry, entry.IsCreation ? CoreOperationKind.Creation : CoreOperationKind.Transition, transitions, shape)).ToImmutableArray();
        var facts = transitions.Handles.Select(group => new CoreFactDispatch(
            CoreOrigin.Of(group), group.Union.Type, group.ChannelType,
            [.. group.Facts.Select(fact => LowerFact(fact, group, transitions, shape))])).ToImmutableArray();

        CoreInit? init = null;
        var initState = transitions.InitState ?? (decorating ? folded!.InitState : null);
        if (initState is not null || transitions.InitRecord is not null)
        {
            using var body = Enter(new BodyScope(null, self: null));
            var record = transitions.InitRecord is { } fields
                ? new CoreRecord(
                    CoreOrigin.Of(transitions), ownerType, [.. fields.Select(value => LowerFieldValue(value, ownerType))], Bare: false,
                    ownerChecked ? new CoreRecheck(CoreCheckFailure.Throws, []) : CoreRecheck.None)
                : null;
            init = new CoreInit(CoreOrigin.Of(transitions), initState, record, _scope.Locals);
        }

        return new CoreStateMachine(
            CoreOrigin.Of(transitions), owner.Name, transitions.TargetField, stateType, transitions.WholeRecord, decorating,
            init, transitions.CapabilitiesInForce, operations, facts,
            [.. transitions.Never.Select(never => new CoreNever(
                CoreOrigin.Of(never), never.Sources, never.Target, never.Because, never.Ever, never.FromInit))],
            LowerVerifyBlocks(transitions.Verify, ownerType), LowerForallBlocks(transitions.Forall, ownerType));
    }

    /// <summary>The block as the analysis typed it, with a decorating <c>transitions on</c> block folded into the
    /// transitions of the union it decorates.</summary>
    private TransitionsBlock? FoldedBlock(BoundDecl owner)
    {
        var written = _module.Syntax.Declarations;
        var typed = _analysis.Module.Declarations;
        for (var i = 0; i < written.Count && i < typed.Count; i++)
            if (ReferenceEquals(written[i], owner.Syntax))
                return TransitionOwnership.BlockOf(typed[i]);
        return null;
    }

    private CoreOperation LowerOperation(
        BoundTransitionEntry entry, CoreOperationKind kind, BoundTransitions transitions, MachineShape shape)
    {
        CoreLocal? state = null;
        using var body = Enter(new BodyScope(
            null, origin => state is null ? new CoreSelf(origin, shape.OwnerType) : new CoreLocalRef(origin, state.Type, state),
            transitions.CapabilitiesInForce));
        if (kind != CoreOperationKind.Creation)
            state = Declare(TransitionSurfaceState, shape.OwnerType, CoreLocalKind.State, key: null);
        var parameters = entry.Parameters
            .Select(parameter => Declare(parameter.Name, parameter.Type.Type, CoreLocalKind.Parameter, parameter.Syntax))
            .ToImmutableArray();
        var written = (TransitionEntry)entry.Syntax;
        var arms = LowerArms(entry, kind, state, shape, (arrow, source) => TransitionChains.ArmShadowed(written, arrow, source));
        var otherwise = entry.OtherwiseRejects is null ? null : LowerExpr(entry.OtherwiseRejects);
        return new CoreOperation(
            CoreOrigin.Of(entry), entry.Name, kind, state, parameters, transitions.CapabilitiesInForce, null, arms, otherwise,
            otherwise is null ? [] : [.. TransitionChains.OpenSources(written)], _scope.Locals);
    }

    private const string TransitionSurfaceState = Lowering.TransitionSurface.StateParameterName;

    private ImmutableArray<CoreTransitionArm> LowerArms(
        BoundTransitionEntry entry, CoreOperationKind kind, CoreLocal? state, MachineShape shape,
        Func<TransitionArrow, string, bool> shadowed)
    {
        var arms = ImmutableArray.CreateBuilder<CoreTransitionArm>();
        for (var index = 0; index < entry.Arrows.Length; index++)
        {
            var arrow = entry.Arrows[index];
            var origin = CoreOrigin.Of(arrow);
            var stateValue = state is null ? null : StateValue(origin, state, shape);
            if (kind == CoreOperationKind.Creation || arrow.FromInit || stateValue is null)
            {
                arms.Add(LowerArm(entry, arrow, index, null, new CoreTrue(origin), [], state, shape, shadowed: false));
                continue;
            }
            if (arrow.FromAny)
            {
                arms.Add(LowerArm(entry, arrow, index, TransitionChains.Any, new CoreTrue(origin), [], state, shape,
                    shadowed((TransitionArrow)arrow.Syntax, TransitionChains.Any)));
                continue;
            }
            if (!arrow.SourcePatterns.IsEmpty)
            {
                for (var i = 0; i < arrow.SourcePatterns.Length; i++)
                {
                    using var frame = _scope.Push();
                    var (test, bindings) = Test(arrow.SourcePatterns[i], stateValue);
                    var source = i < arrow.Sources.Length ? arrow.Sources[i] : null;
                    arms.Add(LowerArm(entry, arrow, index, source, test, bindings, state, shape,
                        source is not null && shadowed((TransitionArrow)arrow.Syntax, source)));
                }
                continue;
            }
            foreach (var source in arrow.Sources)
            {
                CoreTest test = IsEnumOwner(shape.StateType)
                    ? new CoreEnumTest(origin, stateValue, shape.StateType, source)
                    : new CoreCaseTest(origin, stateValue, shape.StateType, source);
                arms.Add(LowerArm(entry, arrow, index, source, test, [], state, shape,
                    shadowed((TransitionArrow)arrow.Syntax, source)));
            }
        }
        return arms.ToImmutable();
    }

    private static CoreExpr StateValue(CoreOrigin origin, CoreLocal state, MachineShape shape)
    {
        CoreExpr self = new CoreLocalRef(origin, state.Type, state);
        return shape.TargetField is { } field ? new CoreMember(origin, shape.StateType, self, field) : self;
    }

    private CoreTransitionArm LowerArm(
        BoundTransitionEntry entry, BoundTransitionArrow arrow, int index, string? source, CoreTest test,
        ImmutableArray<CoreBinding> bindings, CoreLocal? state, MachineShape shape, bool shadowed)
    {
        var origin = CoreOrigin.Of(arrow);
        var guard = arrow.Guard is null ? null : LowerExpr(arrow.Guard);
        var clauses = entry.Clauses is { } decoration && !ReferenceEquals(decoration, arrow) ? decoration : null;
        var checks = arrow.Checks.Concat(clauses?.Checks ?? []).Select(LowerCheck).ToImmutableArray();
        var updates = arrow.Updates.Concat(clauses?.Updates ?? []).ToList();
        var target = arrow.Target is null ? null : LowerTarget(arrow.Target, shape);
        return new CoreTransitionArm(
            origin, index, source, test, bindings, guard, checks, NextState(origin, state, shape, target, updates),
            arrow.IsUnchanged && updates.Count == 0, shadowed);
    }

    /// <summary>A bare case name as a target names a case of the state's union.</summary>
    private CoreExpr LowerTarget(BoundExpr target, MachineShape shape)
    {
        var lowered = LowerExpr(target);
        if (lowered is CoreUnresolved && HirBinder.Unwrap(target) is BoundReference { Name: var name } && shape.StateType is { } stateType)
            return IsEnumOwner(stateType)
                ? new CoreSymbolRef(lowered.Origin, stateType, CoreSymbolKind.EnumMember, name, new BoundVariantSymbol(stateType, name))
                : new CoreCaseConstruct(lowered.Origin, stateType, stateType, name, []);
        return lowered;
    }

    /// <summary>The whole value an arm returns: the state with its field moved to the target and its updates applied,
    /// or the target itself when the state is the whole value.</summary>
    private CoreExpr NextState(CoreOrigin origin, CoreLocal? state, MachineShape shape, CoreExpr? target, IReadOnlyList<BoundFieldInit> updates)
    {
        CoreExpr self = state is null ? new CoreSelf(origin, shape.OwnerType) : new CoreLocalRef(origin, state.Type, state);
        if (target is not null && shape.TargetField is null)
            return target;
        if (target is null && updates.Count == 0)
            return self;
        var written = updates.Select(update => new Update(update, [.. update.Path.Select(name => (name, (BoundExpr?)null))], update.Value)).ToList();
        var built = BuildUpdate(origin, shape.OwnerType, self, written, CoreRecheck.None);
        if (target is not null)
            built = built with
            {
                Updates = built.Updates.Insert(0, new CoreFieldValue(target.Origin, shape.TargetField, shape.StateType ?? target.Type, target)),
                Copied = built.Copied.Remove(shape.TargetField!),
            };
        return shape.OwnerChecked ? built with { Recheck = new CoreRecheck(CoreCheckFailure.Throws, []) } : built;
    }

    /// <summary>A transition of a decorating block: the union's transition moves the state field, then the block's
    /// clauses check and update the record.</summary>
    private CoreOperation LowerDecoratedOperation(TransitionEntry folded, BoundTransitions transitions, MachineShape shape)
    {
        var decoration = transitions.Entries.FirstOrDefault(entry => entry.Name == folded.Name && entry.Clauses is not null);
        // A module whose decorations were folded before it was bound holds the clauses on each inherited arrow.
        var expanded = decoration is null
            ? transitions.Entries.FirstOrDefault(entry => ReferenceEquals(entry.Syntax, folded))
              ?? transitions.Entries.FirstOrDefault(entry => entry.Name == folded.Name && entry.Arrows.Any(Inherited))
            : null;
        var origin = CoreOrigin.Of(decoration?.Syntax ?? folded);
        CoreLocal? state = null;
        using var body = Enter(new BodyScope(null, at => new CoreLocalRef(at, state!.Type, state), transitions.CapabilitiesInForce));
        state = Declare(TransitionSurfaceState, shape.OwnerType, CoreLocalKind.State, key: null);
        var lent = folded.LentParameters;
        var parameters = ImmutableArray.CreateBuilder<CoreLocal>();
        for (var i = 0; i < folded.Params.Count; i++)
        {
            var written = folded.Params[i];
            var own = decoration?.Parameters.FirstOrDefault(parameter => parameter.Name == written.Name)
                ?? (expanded is not null && i < expanded.Parameters.Length ? expanded.Parameters[i] : null);
            parameters.Add(i >= lent && own is not null
                ? Declare(own.Name, own.Type.Type, CoreLocalKind.Parameter, own.Syntax)
                : Declare(written.Name, _analysis.Typed.TypeOf(written.Type) ?? _analysis.BindType(written.Type), CoreLocalKind.Parameter, key: null));
        }
        if (!folded.Arrows.Any(arrow => arrow.Inherited))
            return new CoreOperation(
                origin, folded.Name, CoreOperationKind.Transition, state, parameters.ToImmutable(),
                transitions.CapabilitiesInForce, Delegation: null, [], null, [], _scope.Locals);
        var stateValue = StateValue(origin, state, shape);
        var unionCapabilities = FoldedUnionCapabilities(shape.StateType);
        var call = new CoreTransitionCall(
            origin, shape.StateType, shape.StateType, folded.Name,
            [stateValue, .. parameters.Take(lent).Select(parameter => (CoreExpr)new CoreLocalRef(origin, parameter.Type, parameter)),
             .. unionCapabilities.Select(name => (CoreExpr)new CoreCapabilityRef(origin, null, name))]);
        var moved = Declare("moved", shape.StateType, CoreLocalKind.Temporary, key: null);
        var clauses = decoration?.Clauses ?? expanded?.Arrows.FirstOrDefault(Inherited);
        var checks = (clauses?.Checks ?? []).Select(LowerCheck).ToImmutableArray();
        var arm = new CoreTransitionArm(
            origin, 0, TransitionChains.Any, new CoreTrue(origin), [], null, checks,
            NextState(origin, state, shape, new CoreLocalRef(origin, moved.Type, moved), clauses?.Updates ?? []),
            Unchanged: false, Shadowed: false);
        return new CoreOperation(
            origin, folded.Name, CoreOperationKind.Transition, state, parameters.ToImmutable(), transitions.CapabilitiesInForce,
            new CoreDelegation(origin, moved, call, lent), [arm], null, [], _scope.Locals);
    }

    private static bool Inherited(BoundTransitionArrow arrow) => arrow.Syntax is TransitionArrow { Inherited: true };

    private IReadOnlyList<string> FoldedUnionCapabilities(BoundType? union) =>
        (union is null ? null : _analysis.ResolvedDeclarationOf(union)?.Declaration) is UnionDecl { Transitions: { } block }
            ? block.Capabilities
            : [];

    /// <summary>A fact of a <c>handles</c> group: the fact value binds to a local, the head pattern tests it, and the
    /// fact's arrows move the state.</summary>
    private CoreFactHandler LowerFact(BoundTransitionEntry fact, BoundHandlesGroup group, BoundTransitions transitions, MachineShape shape)
    {
        CoreLocal? state = null;
        using var body = Enter(new BodyScope(null, at => new CoreLocalRef(at, state!.Type, state), transitions.CapabilitiesInForce));
        state = Declare(TransitionSurfaceState, shape.OwnerType, CoreLocalKind.State, key: null);
        var origin = CoreOrigin.Of(fact);
        var factLocal = Declare("fact", group.Union.Type, CoreLocalKind.Scrutinee, key: null);
        var factValue = new CoreLocalRef(origin, factLocal.Type, factLocal);
        var (head, bindings) = fact.HeadPattern is { } pattern
            ? Test(pattern, factValue)
            : (new CoreTrue(origin), ImmutableArray<CoreBinding>.Empty);
        if (fact.Binding is { } name && !bindings.Any(binding => binding.Local.SourceName == name))
        {
            var bindingType = fact.HeadPattern switch
            {
                BoundTypeCasePattern typeCase => typeCase.CaseType.Type,
                BoundVariantPattern variant when group.Union.Type?.Identity is BoundTypeIdentity.Declared declared =>
                    new BoundType(
                        TypeRef.Simple($"{declared.Name}.{variant.Variant}", origin.Location),
                        new BoundTypeIdentity.Case(declared.ModuleName, declared.Name, variant.Variant),
                        group.Union.Type.TypeArguments),
                _ => group.Union.Type,
            };
            CoreExpr boundFact = bindingType is not null && group.Union.Type is not null
                && !ModuleAnalysis.SameType(bindingType, group.Union.Type)
                ? new CoreNarrowed(origin, bindingType, factValue)
                : factValue;
            bindings = bindings.Add(new CoreBinding(origin, Declare(name, bindingType, CoreLocalKind.PatternBinder, key: null), boundFact));
        }
        var parameters = fact.Parameters
            .Select(parameter => Declare(parameter.Name, parameter.Type.Type, CoreLocalKind.Parameter, parameter.Syntax))
            .ToImmutableArray();
        // A fact's arms share one switch with every member of its case, so an earlier member's arrow can take a state first.
        var arms = LowerArms(fact, CoreOperationKind.Fact, state, shape, (arrow, source) => TransitionChains.FactArmShadowed(
            (HandlesGroup)group.Syntax, fact.Name, arrow, source == TransitionChains.Any ? null : source));
        var otherwise = fact.OtherwiseRejects is null ? null : LowerExpr(fact.OtherwiseRejects);
        var operation = new CoreOperation(
            origin, fact.Name, CoreOperationKind.Fact, state, parameters, transitions.CapabilitiesInForce, null, arms, otherwise,
            otherwise is null ? [] : [.. TransitionChains.OpenSources((TransitionEntry)fact.Syntax)], _scope.Locals);
        return new CoreFactHandler(origin, factLocal, head, bindings, operation);
    }
}
