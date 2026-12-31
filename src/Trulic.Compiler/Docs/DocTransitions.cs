using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Trulic.Compiler.Docs;

public sealed record DocTransitionGraph(
    [property: DocOptional]
    [property: Description("The states the entry enters: the `init` state, or the targets of the creation arrows. Absent when the block has no entry or its states are not known here.")]
    IReadOnlyList<string> StartStates,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: Description("The states no arrow leaves for another state; the generated `IsTerminal` answers true for exactly these. Absent when the block's states are not known here.")]
    IReadOnlyList<string>? FinalStates,
    [property: DocOptional]
    [property: Description("The unions the block takes facts from.")]
    IReadOnlyList<DocHandlesGroup> Handles,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: Description("The record an `init { … }` seeds, in source order.")]
    IReadOnlyList<DocPathValue>? Init,
    [property: DocOptional]
    [property: Description("True for a block with no field, whose one state is the whole record.")]
    bool WholeRecord,
    [property: DocOptional]
    [property: Description("A whole record's commands, which no edge names.")]
    IReadOnlyList<DocCommand> Commands,
    [property: DocOptional]
    [property: Description("Capabilities the block's `using [...]` clause requires.")]
    IReadOnlyList<string> Capabilities,
    [property: Description("One edge per arrow and source: the commands' arrows, the union's creation transitions on a decorating block included, then the facts' arrows that enter a state.")]
    IReadOnlyList<DocTransitionEdge> Transitions,
    [property: DocOptional]
    [property: Description("The `otherwise rejects` fallthrough of each guarded chain, by source.")]
    IReadOnlyList<DocOtherwise> Otherwise,
    [property: Description("The block's `never` claims.")]
    IReadOnlyList<DocNeverClaim> Never,
    [property: DocOptional]
    [property: Description("The block's `verify` blocks, filed under the declaration that owns the block.")]
    IReadOnlyList<DocVerification> Verifications,
    [property: DocOptional]
    [property: Description("The block's `verify … forall` claims, filed under the declaration that owns the block.")]
    IReadOnlyList<DocForallClaim> ForallClaims,
    [property: DocOptional]
    [property: Description("The union whose graph a decorating block takes over.")]
    string? Decorates,
    [property: DocOptional]
    [property: Description("The governed union's states, in declaration order. Absent when they are not known here.")]
    IReadOnlyList<string> States,
    [property: DocOptional]
    [property: Description("The state an `init` line or an `init { … }` seed enters.")]
    string? InitState,
    [property: DocOptional]
    [property: Description("The block's own transitions that carry a doc comment.")]
    IReadOnlyList<DocTransitionNote> Notes,
    [property: DocOptional]
    [property: Description("Each `because` of a transition or an arrow: why it is there.")]
    IReadOnlyList<DocTransitionRationale> Rationale,
    [property: DocOptional]
    [property: Description("Each arrow that fulfils a reference.")]
    IReadOnlyList<DocTransitionRequirement> Requirements)
{
    public const string Entry = Analysis.TransitionGraph.Entry;

    [DocOptional]
    [Description("The fully qualified names of the documented shapes and entities that extend this union's graph, in ordinal order.")]
    public IReadOnlyList<string> DecoratedBy { get; init; } = [];

    [DocOptional]
    [Description("Documentation from a `///` comment on the `transitions` block.")]
    public string? Docs { get; init; }

    [DocOptional]
    [Description("State transition signatures in declaration order. The parameters exclude the receiver and include the parameters of a decorated union.")]
    public IReadOnlyList<DocCommandSignature> StateCommands { get; init; } = [];

    [DocOptional]
    [Description("Which states can occur. The arrows alone ignore every guard and check. Absent when no search of histories ran.")]
    public DocReach? Reach { get; init; }
}

public sealed record DocCommandSignature(
    string Name,
    [property: Description("The command key in the graph and coverage table. Overloads include parameter types and mark creation with init.")]
    string Key,
    IReadOnlyList<DocParam> Params);

public sealed record DocHandlesGroup(
    [property: Description("The union, as written.")]
    string Union,
    [property: DocOptional]
    [property: Description("The error the group's first check rejects with, as the module spells it: a value's error comes from its type (`Fault` for `Kind.Bad` over a field whose `Bad` holds a `Fault`), qualified by its module where the module does not reach it by name.")]
    string? Rejects,
    [property: Description("The variants the group names.")]
    IReadOnlyList<string> Facts,
    [property: Description("The group's members in source order (#744), each fact with what it does, as the Markdown page's fact rows show them.")]
    IReadOnlyList<DocFact> Members)
{
    [DocOptional]
    [Description("Event fields that select the entity, in identity order. Empty for host delivery.")]
    public IReadOnlyList<string> Key { get; init; } = [];
}

public sealed record DocFact(
    [property: Description("The variant the member takes as its fact.")]
    string Name,
    [property: DocOptional]
    [property: Description("The name the member binds the whole fact to (`Paid evt: …`). Omitted when it binds none.")]
    string? Binding,
    [property: DocOptional]
    [property: Description("The head pattern, when it binds names.")]
    string? Head,
    [property: Description("The fact's arrows. An arrow an earlier unguarded arrow takes from every source is left out.")]
    IReadOnlyList<DocFactArrow> Arrows,
    [property: Description("The fact's head as written.")]
    string Text);

public sealed record DocFactArrow(
    [property: Description("The states the arrow is taken from; `init` for an arrow from the seed.")]
    IReadOnlyList<string> From,
    [property: DocOptional]
    [property: Description("True when the arrow is written from `_`.")]
    bool Any,
    [property: DocOptional]
    [property: Description("Each source written as a pattern, by its state.")]
    IReadOnlyDictionary<string, string> Patterns,
    [property: DocOptional]
    [property: Description("The state the arrow enters, always a state of the union: a target that is a type case's value (`=> c`, `=> Hold { Until: u }`) names that case. Omitted when it names none and keeps the state.")]
    string? To,
    [property: DocOptional]
    [property: Description("Present and true when the arrow names no state and updates nothing: the fact changes nothing.")]
    bool Unchanged,
    [property: DocOptional]
    [property: Description("The arrow's `with { … }` updates, in source order. Omitted when it has none.")]
    IReadOnlyList<DocPathValue> With,
    [property: DocOptional]
    [property: Description("Rendered `when` guard: the arrow is taken only when it holds, and a fact's arrows are read top down. Omitted for an unguarded arrow.")]
    string? When,
    [property: DocOptional]
    [property: Description("The rationale the arrow states with `because \"...\"` right after it (§3.6.3). Omitted when it states none.")]
    string? Because,
    [property: DocOptional]
    [property: Description("The arrow's checks: a fact that fails one is refused with its `rejects` value. Omitted when it has none.")]
    IReadOnlyList<DocCheck> Checks,
    [property: DocOptional]
    [property: Description("True when the solver could not state the arrow's chain.")]
    bool Uncertified,
    [property: Description("The arrow as written, from the sources it is taken from.")]
    string Text)
{
    [DocOptional]
    [Description("Events returned by a successful live delivery, in order.")]
    public IReadOnlyList<DocArrowEvent> Emits { get; init; } = [];
}

public sealed record DocCommand(
    [property: Description("The command's name.")]
    string Name,
    [property: DocOptional]
    string? Docs,
    [property: DocOptional]
    [property: Description("The rationale the command's header states, `Name because \"...\" { … }` (§3.6.3). Omitted when it states none.")]
    string? Because,
    [property: Description("The command's parameters, in order.")]
    IReadOnlyList<DocParam> Params,
    [property: Description("The command's arrows. An arrow an earlier unguarded arrow takes first is left out.")]
    IReadOnlyList<DocCommandArrow> Arrows,
    [property: DocOptional]
    [property: Description("The rendered `rejects` value of the command's `otherwise`, taken when no guard of its chain holds. Omitted when it has none. A rejection that reads a value is followed by the declared error it rejects with (`Kind.Bad: Fault`).")]
    string? Otherwise)
{
    internal string Key { get; init; } = Name;
    internal string Anchor(string anchorBase, int index) => $"{anchorBase}/command/{Name}/{index + 1}";
}

public sealed record DocCommandArrow(
    [property: Description("`_`, the record's one state.")]
    IReadOnlyList<string> From,
    [property: DocOptional]
    [property: Description("Present and true when the arrow is written from `_`.")]
    bool Any,
    [property: DocOptional]
    [property: Description("Present and true when the arrow updates nothing: the command keeps the record.")]
    bool Unchanged,
    [property: DocOptional]
    [property: Description("The arrow's `with { … }` updates, in source order. Omitted when it has none.")]
    IReadOnlyList<DocPathValue> With,
    [property: DocOptional]
    [property: Description("Rendered `when` guard: the arrow is taken only when it holds, and a command's arrows are read top down. Omitted for an unguarded arrow.")]
    string? When,
    [property: DocOptional]
    [property: Description("The rationale the arrow states with `because \"...\"` right after it (§3.6.3). Omitted when it states none.")]
    string? Because,
    [property: DocOptional]
    [property: Description("The arrow's checks: a command that fails one is refused with its `rejects` value. Omitted when it has none.")]
    IReadOnlyList<DocCheck> Checks,
    [property: DocOptional]
    [property: Description("The requirements the arrow fulfills. Omitted when it names none.")]
    IReadOnlyList<string> Fulfills,
    [property: Description("The arrow as written.")]
    string Text)
{
    [DocOptional]
    [Description("The events on success, in order, including duplicates. Omitted when the arrow emits none.")]
    public IReadOnlyList<DocArrowEvent> Emits { get; init; } = [];

    /// <summary>The arrow's page anchor: the scope of its check anchors, under the command's overload name.</summary>
    internal string Anchor { get; init; } = "";
    internal IReadOnlyList<DocDecisionLocation> DecisionTargets { get; init; } = [];
}

public sealed record DocTransitionEdge(
    [property: Description("The source state, or `init`.")]
    string From,
    [property: Description("The state entered; the source itself for an arrow that names no state.")]
    string To,
    [property: DocOptional]
    [property: Description("True for an arrow that names no state (`=> unchanged`).")]
    bool Unchanged,
    [property: Description("The command key or fact name for this arrow.")]
    string Name,
    [property: DocOptional]
    [property: Description("The source as written, when it is a pattern that binds names.")]
    string? Pattern,
    [property: DocOptional]
    [property: Description("The guard: the edge is taken only when it holds.")]
    string? When,
    [property: DocOptional]
    [property: Description("Documentation from a `///` comment on the named transition.")]
    string? Docs,
    [property: DocOptional]
    [property: Description("The rationale the edge's arrow states with `because \"...\"` right after it (§3.6.3), a fact's arrow included. Omitted when it states none.")]
    string? Because,
    [property: DocOptional]
    [property: Description("The rationale the edge's transition states on its header, `Name because \"...\" { … }` (§3.6.3), on every edge of that transition. Omitted when it states none.")]
    string? TransitionBecause,
    [property: DocOptional]
    IReadOnlyList<DocCheck> Checks,
    [property: DocOptional]
    IReadOnlyList<string> Fulfills)
{
    [DocOptional]
    [Description("The events on success, in order, including duplicates. Omitted when the arrow emits none.")]
    public IReadOnlyList<DocArrowEvent> Emits { get; init; } = [];

    internal string? Destination { get; init; }

    /// <summary>The steps of the history to each state that take this arrow, counted from one.</summary>
    internal IReadOnlyList<(string State, int Step)> ReachSteps { get; init; } = [];

    [DocOptional, Description("Public decision targets on the command or fact and on the arrow.")]
    public IReadOnlyList<DocDecisionLocation> DecisionTargets { get; init; } = [];

    [DocOptional, Description("The examples that exercised this arrow from this source, with their own results.")]
    public IReadOnlyList<DocRouteExample> Examples { get; init; } = [];

    [DocOptional, Description("Exploration observed a completed move on this arrow.")]
    public bool Explored { get; init; }

    [DocOptional, Description("Exploration observed a rejection on this arrow.")]
    public bool ExploredRejection { get; init; }

    [DocOptional, Description("The original exploration failure occurred on this arrow.")]
    public bool ExplorationFailed { get; init; }

    [DocOptional, Description("Steps on this arrow in the original exploration failure, from one.")]
    public IReadOnlyList<int> FailureSteps { get; init; } = [];
}

public sealed record DocOtherwise(
    [property: Description("A source the transition lists whose arrows all carry a `when` guard, or `init` for a guarded creation chain.")]
    string From,
    [property: Description("The command key for this rejection.")]
    string Name,
    [property: Description("Rendered `otherwise rejects` value: what the transition rejects with when no guard of the chain holds. A rejection that reads a value is followed by the declared error it rejects with (`Kind.Bad: Fault`).")]
    string Rejects);

public sealed record DocNeverClaim(
    [property: Description("The source states, `init` first when the claim names it.")]
    IReadOnlyList<string> From,
    string To,
    [property: Description("True for `never ever`: no route at all, not only no single arrow.")]
    bool Ever,
    [property: DocOptional]
    [property: Description("Human-readable rationale from `because \"...\"`.")]
    string? Reason);

public sealed record DocTransitionNote(string Command, string Docs);

public sealed record DocTransitionRationale(
    [property: Description("The transition, or `Union.Fact` for a fact.")]
    string Command,
    [property: DocOptional]
    [property: Description("The arrow, for an arrow's `because`.")]
    string? Arrow,
    string Because);

public sealed record DocTransitionRequirement(string Command, string Arrow, IReadOnlyList<string> Fulfills);

public sealed record DocTransitionCoverage(
    [property: Description("The command keys in declaration order.")]
    IReadOnlyList<string> Commands,
    [property: Description("`init` when a command enters from it, then the states in declaration order.")]
    IReadOnlyList<string> Rows,
    [property: Description("One cell per row and command the command takes part in, row by row.")]
    IReadOnlyList<DocCoverageCell> Cells);

public sealed record DocCoverageCell(
    [property: Description("A state of the governed union, or `init`.")]
    string State,
    [property: Description("The command key from stateCommands.")]
    string Command,
    [property: Description("False when no arrow of the command leaves the state.")]
    bool Allowed,
    [property: DocOptional]
    [property: Description("The arrows of the chain top down, without an arrow an earlier unguarded arrow takes.")]
    IReadOnlyList<DocCoverageArrow> Arrows,
    [property: DocOptional]
    [property: Description("The rejection the chain falls through to. A rejection that reads a value is followed by the declared error it rejects with (`Kind.Bad: Fault`).")]
    string? Otherwise,
    [property: DocOptional]
    [property: Description("True when the solver could not state the chain.")]
    bool Uncertified);

public sealed record DocCoverageArrow(
    [property: Description("The state the arrow enters; the state itself for `=> unchanged`.")]
    string To,
    [property: Description("False for a plain arrow, which owes no row.")]
    bool RequiresEvidence,
    [property: Description("The rows and claims that took the arrow.")]
    IReadOnlyList<DocEvidenceReference> References,
    [property: DocOptional]
    [property: Description("Present when the arrow keeps the state (`=> unchanged`).")]
    bool Unchanged,
    [property: DocOptional]
    [property: Description("The source this cell's state is written as where it is a pattern that binds (`Hold h`, `Booked(g)`), rendered as source: the guard and the checks read its names. Omitted when the source names its state alone.")]
    string? Pattern,
    [property: DocOptional]
    [property: Description("The rendered `when` guard. Omitted for an unguarded arrow.")]
    string? When,
    [property: DocOptional]
    [property: Description("The checks of this arrow, in source order.")]
    IReadOnlyList<DocCheck> Checks)
{
    [DocOptional]
    [Description("The events on success, in order, including duplicates. Omitted when the arrow emits none.")]
    public IReadOnlyList<DocArrowEvent> Emits { get; init; } = [];

    /// <summary>The arrow's page anchor: the scope of its check anchors, which tells apart overloads and repeated routes.</summary>
    internal string Route { get; init; } = "";
}


public sealed record DocArrowEvent(
    [property: Description("The case the arrow names, or the union when the value selects its case at run time.")]
    string Name,
    [property: Description("The event expression with protected values hidden.")]
    string Expression);
