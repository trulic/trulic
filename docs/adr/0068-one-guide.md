---
status: proposed
date: 2026-12-18
---

# ADR-0068. Put the rule, its evidence and its code on one page

## Context

A reader who asks which fee applies at the boundary can miss the answer among signatures, examples and mutation counts.
The three views repeat much of the same detail (#1854).
The same reader can need the result, the check at the boundary and the code that sets it.

## Decision

Use one address for each example, as in [ADR-0063](0063-one-address-for-each-example.md).
This supersedes its decision to keep a view selection in browser history.
Show the rule first. Let the reader open the evidence or the declaration in place.
Keep failures and gaps visible. Give the whole system a report and filters, so an auditor can inspect many declarations together.

Use only facts that the build discloses.
A comparison can give the ranges in [ADR-0062](0062-conditional-rule-explanations.md).
Show examples beside those ranges only when each has a verified return and a record of the outcome it took.
An example earns credit for a change only if the mutation run names it.
Keep checked expectations separate from proofs. Preserve case order and label author notes separately.

Explain built-in types alongside the original type names. A domain name alone gives no authority to infer a unit or currency.
A mutation can establish which example failed without a trace of the new return value.
Explain a change in the result only when the disclosed comparison and its two literal branches determine it.
Keep a proposed example separate from the examples that the build verified.

A required capability can pass through a rule without any direct read.
Name what the host supplies and separate the inputs of each example from its capability values.
Identify a verification default from the build. The host still supplies the capability at runtime ([ADR-0011](0011-capabilities-required-host-supplied.md)).

Use the declaration tokens from the build for the code panel. Omit comments.
A long verification block can separate the signature from the rule. Let the reader reveal these blocks in place.
A source link alone can lead to a later edit or a file that the reader cannot open.
A copy of the file can expose protected inputs, even in a different declaration.
Withhold the listing for the whole module and its importers if a protected tag, syntax error or missing import prevents safe disclosure.

## Consequences

The page needs no extra verification run or author input.
The in-memory documentation model supplies the listing to HTML. JSON and Markdown keep their existing contracts.
A single protected declaration can suppress listings for unrelated rules in that module.
Revisit this limit when the compiler can identify each token that it can disclose.
