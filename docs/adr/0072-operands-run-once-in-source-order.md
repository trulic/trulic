---
status: accepted
date: 2026-12-18
---

# ADR-0072. Evaluate operands once in source order

An addition on the left can overflow before a call on the right rejects.
If the compiler moves the call first, the caller sees a different failure.
The order would then depend on the signature of a helper the reader might never see.

Evaluate each operand the statement reaches once, from left to right.
The first rejection or defect ends the statement.
Keep event order consistent with that sequence.
A field name selects the destination. It gives no authority to reorder work, even across nested updates.

Preserve short-circuit conditions and run only the selected branch.
A proof can use the checks of a callee only after the call has run.
Generated code may need temporary values to preserve this [source order](../../CONTEXT.md#validity-and-rejection).
That cost lets execution, samples, proofs and mutation results describe the same program.
