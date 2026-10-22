---
status: accepted
date: 2026-10-22
---

# Transitions on the state type, `never` claims, and a block-owned refusal

Issue #744 records the decision. This ADR records the parts that change the
language contract in the first of its four pull requests. It supersedes the
`forbidden` declaration, which no earlier ADR recorded: the language reference
(§3.6.1) and ADR-0003's out-of-scope list described it. ADR-0003 keeps its
reasoning; its pointer to the transition graph now reads as the `never` claims
below.

## Context

A host that owns a status column had to write a carrier shape to state the
rules of its lifecycle. The shape held one field, the generated entry returned
`Result<Self, E>`, and the host unwrapped the record to read the field back.

A transition refused a state it listed no arrow from with a member that the
compiler injected into the author's `error` union. When the block declared no
`check … rejects`, the compiler synthesized a whole error type for that one
member. The injected member was in every exhaustive `match` over the author's
union, in the doc artifact and in the variant domain of every analyzer. The
author never wrote it.

The `forbidden` keyword carried two claims. A direct arrow that contradicted
it was an error. A route of several arrows was a warning, which an author
could leave in place.

## Decision

1. **The graph lives on the state type.** A `union` can declare a
   `transitions { … }` block, and the whole union value is the state. A shape
   or an entity keeps `transitions on Field`. The union block generates a
   `{Union}Transitions` class with one entry per transition and
   `IsTerminal(state)`.
2. **One spelling per arrow.** `Name(params): From => To` is one arrow, and
   `Name(params) { … }` holds several. A transition with no parameters has no
   parentheses. `=> unchanged` accepts the command and keeps the state. An
   empty `with { }` is refused. A source that binds a payload is reserved.
3. **`init` is the entry.** A block declares `init State`, or uses `init` as
   the source of creation arrows, and never both. The entry gives the diagram
   its start node and reachability its root. Only a union can create its
   state from nothing.
4. **`never` and `never ever`.** `never A => B` claims that no arrow goes from
   `A` to `B` (TRULIC2020). `never ever A => B` claims that no route goes from
   `A` to `B` (TRULIC2026). Both are errors when false, and TRULIC2026 prints
   the route. A `never` claim that holds while a route exists gets a hint
   (TRULIC2159). Neither takes a guard or a payload pattern.
5. **The refusal belongs to the block.** A generated entry returns
   `Result<Self, TransitionRejection<State, E>>`. `NotAllowed(State, Command)`
   is the refusal of a state the transition lists no arrow from.
   `Rejected(E)` carries the member a `check … rejects` clause names. `E` is
   the author's union, unchanged, or `NoRejection` when the block rejects
   nothing. A verify row asserts the refusal as `rejects NotAllowed`.
6. **Terminal states are inferred.** A final state is one the graph enters
   and no arrow leaves. The dead-end heuristic (TRULIC2022) is retired.
7. **`trulic compile fix` migrates.** It rewrites the retired keyword to one
   `never` line per claim, a row that named the injected member to
   `rejects NotAllowed`, `Name()` to `Name`, an empty `with { }` to nothing,
   and a block of one arrow to the one-line form. Until the fix runs, analysis
   reports each retired spelling (TRULIC2157).

## Consequences

- An author's `error` union has exactly the members the author declared. An
  exhaustive `match` over it no longer has to cover a member that only a
  transition produced.
- A host reads a refusal by its kind: `IsNotAllowed`, or the author's error
  through `RejectedError`. This is a breaking change for every host that
  matched the injected member.
- The doc artifact moves to version 0.24: the `never` array, `startStates`,
  `finalStates` and a union's own `transitionGraph`.
- The Mermaid diagram is a flowchart, because only a flowchart can style an
  edge, so a `never` edge is red and dashed (#790).
- Guards (`when`), clause-only ownership, the command union, `Apply`,
  `Replay`, `Can`, the coverage matrix and `handles` are later steps of #744.
  Nothing in this step conflicts with them.

## Alternatives

| Option | Outcome |
| --- | --- |
| Keep the injected member and add the union block | Rejected. The author's union keeps a member nobody declared, and the synthesized error type survives for blocks that reject nothing. |
| Keep `forbidden` and make the route case an error | Rejected. One word still carries two claims, and the reader cannot tell which one the author meant. |
| `stateDiagram-v2` with a label prefix for `never` edges | Rejected. Mermaid's state grammar has no edge style, and `linkStyle` adds states that do not exist (#790). |
