using System;
using System.Collections.Immutable;
using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.CoreIr;

/// <summary>A lowered <c>transitions</c> block. <see cref="TargetField"/> is the field that holds the state, or null
/// when the state is the whole value; <see cref="StateType"/> is the type of the state.
/// <see cref="Decorating"/> holds for a <c>transitions on</c> block that decorates the transitions of its state's union:
/// each of its operations delegates to the union's transition of the same name.</summary>
internal sealed record CoreStateMachine(
    CoreOrigin Origin,
    string Owner,
    string? TargetField,
    BoundType? StateType,
    bool WholeRecord,
    bool Decorating,
    CoreInit? Init,
    ImmutableArray<string> Capabilities,
    ImmutableArray<CoreOperation> Operations,
    ImmutableArray<CoreFactDispatch> Facts,
    ImmutableArray<CoreNever> Never,
    ImmutableArray<CoreVerifyBlock> Verify,
    ImmutableArray<CoreForallBlock> Forall) : CoreNode(Origin)
{
    /// <summary>The failure of a reader that needs the branch-table sites of <paramref name="machine"/>, which the
    /// lowering did not give it: its operations or fact dispatches do not match the written entries and groups.</summary>
    internal static InvalidOperationException Unsited(CoreStateMachine machine) =>
        new($"the transitions of {machine.Owner} at {machine.Origin.Location} lower without their branch-table sites");

    /// <summary>The site of <paramref name="arm"/>'s arrow, or a failure naming <paramref name="machine"/>.</summary>
    internal static CoreOrigin ArrowSiteOf(CoreStateMachine machine, CoreTransitionArm arm) =>
        arm.ArrowSite ?? throw Unsited(machine);

    /// <summary>The branch-table target of <paramref name="operation"/>, or a failure naming <paramref name="machine"/>.</summary>
    internal static string TargetOf(CoreStateMachine machine, CoreOperation operation) =>
        operation.BranchTarget ?? throw Unsited(machine);

    /// <summary>The branch-table target of <paramref name="dispatch"/>, or a failure naming <paramref name="machine"/>.</summary>
    internal static string TargetOf(CoreStateMachine machine, CoreFactDispatch dispatch) =>
        dispatch.BranchTarget ?? throw Unsited(machine);
}

/// <summary>The starting point: the case the state starts in, or the record <see cref="Record"/> builds.</summary>
internal sealed record CoreInit(CoreOrigin Origin, string? State, CoreExpr? Record, ImmutableArray<CoreLocal> Locals) : CoreNode(Origin);

internal enum CoreOperationKind
{
    /// <summary>Moves an existing state.</summary>
    Transition,

    /// <summary>Builds a state from <c>init</c>; it takes no state.</summary>
    Creation,

    /// <summary>Applies a fact of a <c>handles</c> group.</summary>
    Fact,
}

/// <summary>One transition, creation or fact. Its arms are tried in order; the first whose source test and guard hold
/// runs its checks, then gives its next state. When none holds, the operation rejects with
/// <see cref="OtherwiseRejects"/> for <see cref="OtherwiseSources"/>, else it refuses the move.
/// <see cref="Locals"/> are every local it declares, ordered by id, with ids unique within the operation.</summary>
internal sealed record CoreOperation(
    CoreOrigin Origin,
    string Name,
    CoreOperationKind Kind,
    CoreLocal? State,
    ImmutableArray<CoreLocal> Parameters,
    ImmutableArray<string> Capabilities,
    CoreDelegation? Delegation,
    ImmutableArray<CoreTransitionArm> Arms,
    CoreExpr? OtherwiseRejects,
    ImmutableArray<string> OtherwiseSources,
    ImmutableArray<CoreLocal> Locals) : CoreNode(Origin)
{
    /// <summary>The target the operation's branch table and call record are keyed by, as its emitted method keys them:
    /// <c>Module.Owner.Name</c> for a transition. Null when the block's operations do not match its written entries,
    /// so no table records them.</summary>
    public string? BranchTarget { get; init; }

    /// <summary>Where the operation's <c>otherwise</c> is written, when it has one and a table records it.</summary>
    public CoreOrigin? OtherwiseSite { get; init; }
}

/// <summary>A decorated transition runs the union's transition <see cref="Call"/> names on the state field first, and
/// binds the state it moves to as <see cref="Moved"/>.</summary>
internal sealed record CoreDelegation(CoreOrigin Origin, CoreLocal Moved, CoreTransitionCall Call, int LentParameters) : CoreNode(Origin);

/// <summary>One arm of an operation: an arrow from one source. <see cref="Source"/> tests the state;
/// <see cref="NextState"/> is the whole value the operation returns, built explicitly from the state, the target and
/// the updates. <see cref="Shadowed"/> holds when an earlier arrow already takes every state this arm takes; for a fact,
/// that arrow may belong to an earlier member of the fact's case.</summary>
internal sealed record CoreTransitionArm(
    CoreOrigin Origin,
    int ArrowIndex,
    string? SourceCase,
    CoreTest Source,
    ImmutableArray<CoreBinding> Bindings,
    CoreExpr? Guard,
    ImmutableArray<CoreCheck> Checks,
    CoreExpr NextState,
    bool Unchanged,
    bool Shadowed) : CoreNode(Origin)
{
    /// <summary>Where the arm's arrow is recorded: the arrow as written, or for an arrow a decorating block took over,
    /// where the decoration projects it. Null when no table records the arm.</summary>
    public CoreOrigin? ArrowSite { get; init; }
    public ImmutableArray<CoreExpr> Events { get; init; } = [];
}

/// <summary>The facts of one <c>handles</c> group: <c>Apply(state, fact)</c> binds the fact to
/// <see cref="CoreFactHandler.Fact"/> and runs the first handler whose head test holds.</summary>
internal sealed record CoreFactDispatch(
    CoreOrigin Origin, BoundType? Union, BoundType? Channel, ImmutableArray<CoreFactHandler> Handlers) : CoreNode(Origin)
{
    /// <summary>The target the group's branch table and call record are keyed by: <c>Module.Owner.handles:Union</c>.
    /// Null when no table records the group.</summary>
    public string? BranchTarget { get; init; }
}

/// <summary>A fact: <see cref="Head"/> tests the fact value bound to <see cref="Fact"/>, and <see cref="Bindings"/>
/// bind what its head pattern extracts before <see cref="Operation"/> runs.</summary>
internal sealed record CoreFactHandler(
    CoreOrigin Origin, CoreLocal Fact, CoreTest Head, ImmutableArray<CoreBinding> Bindings, CoreOperation Operation)
    : CoreNode(Origin);

internal sealed record CoreNever(
    CoreOrigin Origin, ImmutableArray<string> Sources, string Target, string? Because, bool Ever, bool FromInit) : CoreNode(Origin);
