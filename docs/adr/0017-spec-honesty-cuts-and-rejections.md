---
status: accepted
date: 2026-07-15
---

# ADR-0017. The language reference describes what ships

A published example passed analysis but failed when the host compiled it.
A list of proposed features also continued to call features proposals after they shipped.
Keep proposals in the issue tracker. The [language reference](../language-reference.md) describes the language an author can use.

## Evidence for examples

Analysis alone cannot expose a failure in generated C#. Compilation alone cannot show that an expected answer holds.

- Mark a complete module with `emit` so the documentation checks compile its C# and run its rows.
- Mark an intentional failure with `fails <CODE>` so the check requires the specific diagnostic.
- Use `no-verify` only when the rows of an `emit` example cannot run. Explain the reason and record the exception explicitly in the documentation checks.
  A lack of rows alone does not justify an exception.

A partial example must make its limits clear. A reader should never have to guess which parts can run.

## Language choices

An operation belongs in the language when its meaning is clear without a hidden business decision.
A mean over an empty list requires a policy. The author can choose a divisor guard and a settlement rule explicitly.
Likewise, a host should never have to supply a capability that no rule can use.

A second vocabulary for collection operations or constructors would add spellings without adding meaning.
Implicit operator lifting would make arithmetic depend on an invisible rejection context.
Keep [operators on plain values](../language-reference.md#43-operators-see-plain-values) and preserve the order of calls ([ADR-0072](0072-operands-run-once-in-source-order.md)).

## Typed .NET calls

An invalid input and a valid request that a rule refuses can require different responses.
A single generated adapter lost the type of the first rejection.
A new union for every call would choose the error policy for every application.

Let the host validate input ([ADR-0052](0052-alias-default-guards-input-wire-casing-and-json-alignment.md)) and make a [typed call](../language-reference.md#46-typed-net-calls).
The host can combine the two kinds of errors if its application needs that policy.

## Disclosure

A protected value can escape through a suggestion or a diagnostic even when the guide hides it.
A renderer cannot reconstruct the meaning of a value from the text alone.
Apply the [disclosure policy](../language-reference.md#redaction) to the bound source before a surface quotes it.
Keep safe names and public values where possible so that an author can still act on the message.
[ADR-0066](0066-tag-arguments-and-redaction.md) covers tag arguments. [ADR-0077](0077-a-protected-decision-protects-the-inputs-of-its-function.md) covers inputs that would reveal a protected decision.
