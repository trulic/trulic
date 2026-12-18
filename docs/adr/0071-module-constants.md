---
status: accepted
date: 2026-12-18
---

# ADR-0071. A module constant is one value the build computes

## Context

A rule set names its thresholds. Before [#1674](https://github.com/trulic/trulic/issues/1674), an author wrote a
threshold as a function with no parameters and a `verify` row that restated the literal. The ranking example
did this for its placeholder key (#1686). That row adds no evidence. The guide shows the function call, not the
value, so a reader of a rule cannot see the threshold the rule compares against.

A constant must not open a second way to break a rule. Its value must not depend on a capability or on host
code. It must not bypass a `transitions` block or read an `example` value (#1762, #1763). An edit to a threshold
must reach every cache and every measurement that depends on it.

## Decision

`const Name: Type = value` declares a module constant. `private const` keeps it in its module. An import reaches a
public constant by the rules for a function ([ADR-0070](0070-an-import-reaches-only-what-it-lists.md)).
Constants and functions share one namespace.

The build computes each constant once, with the Core IR evaluator that runs verify rows
([ADR-0049](0049-core-ir-evaluator.md)). It computes a constant that nothing reads too, so a defect shows at
compile time. The build refuses a cycle through constants and functions (TRULIC2210). It refuses a capability, a
contextual function, an `extern`, an escaping rejection and a failed evaluation (TRULIC2211). The rules of a
function body apply to the value as well. A refusal names no value, so a failed build does not disclose a
protected one.

A declaration that reads a constant includes the constant in its logic hash, through the dependency fold that
calls already use. A proof encodes the computed value. A local threshold and an imported threshold therefore prove
the same, and the encoder does not inline a call into another module.

Generated C# holds each constant as a static read-only property. A nested class holds the one value, and the
runtime computes it at most once, before the first read. The host reads a value, never an initializer that runs
again or a mutable copy.

The computation belongs to no row, in the evaluator and in generated C#. Otherwise the row that reads a constant
first would reach the branches of the functions its value calls, and coverage and the rows that judge a mutant
would depend on the order of the rows. A function that a constant calls needs rows of its own for its branches.

The guide shows each constant with its value, and the value beside each rule that reads it. The tag rule of
[ADR-0066](0066-tag-arguments-and-redaction.md) applies: a protected tag on the constant, or a protected value
that its value reads, redacts it.

## Alternatives and consequences

A constant as a function with no parameters keeps one construct. It also keeps the empty `verify` row, and a
call that the guide cannot replace with a value.

A constant that the SMT encoder inlines works only for an initializer in the same module. A threshold that moves
to a shared module would then lose its proof.

A constant that the emitted C# computes in a static initializer fails at type initialization. The analysis
reports the same defects at the Trulic source first.

A constant is not a mutation subject. The rows of its readers pin the threshold: a mutant of the comparison that
reads it fails a boundary row.

The guide redacts a protected constant. The generated C# still holds the value, and a host can read a public
constant. A secret that a host must not read does not belong in a constant. This rests on the assumption that the
source and the generated code are as trusted as each other.
