---
status: accepted
date: 2026-12-31
---

# ADR-0132. Search every state of a machine from its legal starts

A door needs two approvals. Each approval clears the other, so the door never opens.
Every example passes, because one of them starts from a record with both approvals.
The guide drew an arrow to the open state and listed the state as reachable ([#2105](https://github.com/trulic/trulic/issues/2105)).

On every build with exploration, take each command and fact from each legal start until no new state appears.
Compare the whole record, never the status alone. A status alone would merge a door with one approval and a door with none.
Say that a state cannot occur only when the search took every history. Otherwise leave the state open and name the reason.
Repeat each history that the guide shows from its start, as [ADR-0101](0101-transition-histories.md) requires.
The [reference](../language-reference.md#states-that-can-occur) gives the supported inputs and the limit.

## Values that no rule reads

An order with a note has more records than any search can visit, and most machines store such a value.
So one unknown value stands for all values of an input until a rule reads it. The evaluator refuses every read of that value.
A step that ends without a read gives the same result for each value, so one step covers them all.
After a read, the search lists the values of a small type, or reports that it took only some histories.
This rests on the evaluator: an operation that answers for an unknown value without a refusal, in a rule or in the check of an input, would rule out a state that can occur.
A new operation in the evaluator must refuse such a value first.

## A warning, and no syntax

`TRULIC3028` warns about a state that an arrow enters and no history does. A project can raise it to an error.
It is no error by default, because a stored record can still hold a state that new histories no longer enter.
`TRULIC2021` keeps its own code: the arrows alone show that problem, so the editor reports it without a build.

We rejected a claim that an author writes, such as `never reaches Open`.
The answer costs little, and an author who suspects no problem would not ask for it.
`never ever` keeps its meaning. It bans a route of arrows, and its answer must not change with a guard.

## Alternatives

- **Search backwards from a state, or ask the solver.** An answer from the solver needs an invariant for each cycle. A forward search needs none and gives a history that a reader can follow.
- **Keep the sample and add budget.** More samples find more states, and never establish that one cannot occur.
- **Let an author set the limit.** The first limit covers about ten independent yes-or-no fields and costs tens of milliseconds for each machine that reaches it. [#2108](https://github.com/trulic/trulic/issues/2108) holds the choice of a longer run.

## Limits

A machine changes only through its own commands and facts. [Governance](0053-domain-governance-explicit-restoration-and-living-docs.md) refuses every other change and every other start, so the search covers each caller. A new way to change a governed record must become a step of this search.
The search takes one machine alone. It delivers no fact to another record, and a second machine can prevent a history that this one allows.
Such a history can appear in the guide although the whole system never takes it. A state that cannot occur here cannot occur there.
Reopen this decision if most machines read an amount or a time before their last state. A range of values for each rule would then decide more than a list.
