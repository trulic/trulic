# Module: Trulic.Compiler.Analysis.CapabilityPolicy

[Source file](../../src/Trulic.Compiler/Analysis/CapabilityPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> The contextual-capability vocabulary: which names a `using [...]` clause
> may declare, and what Trulic type each one's slot holds. The set is
> CLOSED, so a spelling outside it answers with the empty name — a decline
> the seam reads as "no capability" rather than as a slot named after
> whatever was written — `using [Seed]` reaches the unknown-capability
> diagnostic like any other typo (ADR-0017). A verify row labels its
> capability inputs by their declared spelling. Labels match exactly, so the
> lowercase parameter namespace and PascalCase capability namespace do not
> collide. Compiled into
> Trulic.Compiler through the checked-in bootstrap snapshot (ADR-0018).

## Scenarios

- the closed set · `DeclaredCapabilities` · verified
- a spelling resolves to the declared name · `DeclaredCapability` · verified
- a capability's slot type · `SlotType` · verified
- only Collation is capability-only · `IsCapabilityOnlyType` · verified

**Evidence in this build** · source `9d0c53cd7780`

- **Build:** passed
- **Examples:** 19 passed ([DeclaredCapabilities](Trulic.Compiler.Analysis.CapabilityPolicy.md#/declarations/function/4465636c617265644361706162696c6974696573) 1, [DeclaredCapability](Trulic.Compiler.Analysis.CapabilityPolicy.md#/declarations/function/4465636c617265644361706162696c697479) 9, [SlotType](Trulic.Compiler.Analysis.CapabilityPolicy.md#/declarations/function/536c6f7454797065) 5, [IsCapabilityOnlyType](Trulic.Compiler.Analysis.CapabilityPolicy.md#/declarations/function/49734361706162696c6974794f6e6c7954797065) 4)
- **Claims about all inputs:** none
- **Outcomes:** 8 of 8 with passing evidence (8 by examples: [DeclaredCapability](Trulic.Compiler.Analysis.CapabilityPolicy.md#/declarations/function/4465636c617265644361706162696c697479) 4, [SlotType](Trulic.Compiler.Analysis.CapabilityPolicy.md#/declarations/function/536c6f7454797065) 4)
- **Would we notice a change?** [1 change](Trulic.Compiler.Analysis.CapabilityPolicy.md#/evidence) · 1 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/function/4465636c617265644361706162696c6974696573"></a>

### `private pure DeclaredCapabilities`(): `List<String>`

Every capability a `using [...]` clause may declare.

**Rule:** `["Moment", "CauseId", "Collation"]`

**Verified behaviors:**

- **the closed set** _[verified]_ — listed examples checked
  - `()` == ["Moment", "CauseId", "Collation"] _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

<a id="/declarations/function/4465636c617265644361706162696c697479"></a>

### `private pure DeclaredCapability`(spelling: `String`): `String`

The declared capability a written spelling names, or "" when it names none.

**Rule:** cases of `spelling`

| case | result | shown by |
|---|---|---|
| `"Moment"` | `"Moment"` | ["a spelling resolves to the declared name", row 1](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/DeclaredCapability/verify/1/row/1), ["a capability's slot type", row 1](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/SlotType/verify/1/row/1) |
| `"CauseId"` | `"CauseId"` | ["a spelling resolves to the declared name", row 4](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/DeclaredCapability/verify/1/row/4), ["a capability's slot type", row 3](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/SlotType/verify/1/row/3) |
| `"Collation"` | `"Collation"` | ["a spelling resolves to the declared name", row 6](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/DeclaredCapability/verify/1/row/6), ["a capability's slot type", row 4](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/SlotType/verify/1/row/4) |
| `_` | `""` | ["a spelling resolves to the declared name", row 2](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/DeclaredCapability/verify/1/row/2), ["a spelling resolves to the declared name", row 3](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/DeclaredCapability/verify/1/row/3), ["a spelling resolves to the declared name", row 5](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/DeclaredCapability/verify/1/row/5), ["a spelling resolves to the declared name", row 7](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/DeclaredCapability/verify/1/row/7), ["a spelling resolves to the declared name", row 8](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/DeclaredCapability/verify/1/row/8), ["a spelling resolves to the declared name", row 9](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/DeclaredCapability/verify/1/row/9), ["a capability's slot type", row 2](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/SlotType/verify/1/row/2), ["a capability's slot type", row 5](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/SlotType/verify/1/row/5) |

**Called by Trulic functions:** [Trulic.Compiler.Analysis.CapabilityPolicy.SlotType](Trulic.Compiler.Analysis.CapabilityPolicy.md#/declarations/function/536c6f7454797065)

**Verified behaviors:**

- **a spelling resolves to the declared name** _[verified]_ — listed examples checked
  - <a id="/functions/DeclaredCapability/verify/1/row/1"></a>`"Moment"` == "Moment" _[verified]_ — returned `"Moment"`
  - <a id="/functions/DeclaredCapability/verify/1/row/2"></a>`"moment"` == "" _[verified]_ — returned `""`
  - <a id="/functions/DeclaredCapability/verify/1/row/3"></a>`"MOMENT"` == "" _[verified]_ — returned `""`
  - <a id="/functions/DeclaredCapability/verify/1/row/4"></a>`"CauseId"` == "CauseId" _[verified]_ — returned `"CauseId"`
  - <a id="/functions/DeclaredCapability/verify/1/row/5"></a>`"causeid"` == "" _[verified]_ — returned `""`
  - <a id="/functions/DeclaredCapability/verify/1/row/6"></a>`"Collation"` == "Collation" _[verified]_ — returned `"Collation"`
  - <a id="/functions/DeclaredCapability/verify/1/row/7"></a>`"collation"` == "" _[verified]_ — returned `""`
  - <a id="/functions/DeclaredCapability/verify/1/row/8"></a>`"Seed"` == "" _[verified]_ — returned `""`
  - <a id="/functions/DeclaredCapability/verify/1/row/9"></a>`"NotACapability"` == "" _[verified]_ — returned `""`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

<a id="/declarations/function/536c6f7454797065"></a>

### `private pure SlotType`(spelling: `String`): `String`

The Trulic type a capability's slot holds, or "" when the spelling names no
capability. `Instant` is a zoned point in time, which is what the emitted
parameter's host type is the mapping of.

**Rule:** cases of `DeclaredCapability(spelling)`

| case | result | shown by |
|---|---|---|
| `"Moment"` | `"Instant"` | ["a capability's slot type", row 1](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/SlotType/verify/1/row/1) |
| `"CauseId"` | `"Uuid"` | ["a capability's slot type", row 3](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/SlotType/verify/1/row/3) |
| `"Collation"` | `"Collation"` | ["a capability's slot type", row 4](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/SlotType/verify/1/row/4) |
| `_` | `""` | ["a capability's slot type", row 2](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/SlotType/verify/1/row/2), ["a capability's slot type", row 5](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/SlotType/verify/1/row/5) |

**Calls:** [Trulic.Compiler.Analysis.CapabilityPolicy.DeclaredCapability](Trulic.Compiler.Analysis.CapabilityPolicy.md#/declarations/function/4465636c617265644361706162696c697479)

**Verified behaviors:**

- **a capability's slot type** _[verified]_ — listed examples checked
  - <a id="/functions/SlotType/verify/1/row/1"></a>`"Moment"` == "Instant" _[verified]_ — returned `"Instant"`
  - <a id="/functions/SlotType/verify/1/row/2"></a>`"moment"` == "" _[verified]_ — returned `""`
  - <a id="/functions/SlotType/verify/1/row/3"></a>`"CauseId"` == "Uuid" _[verified]_ — returned `"Uuid"`
  - <a id="/functions/SlotType/verify/1/row/4"></a>`"Collation"` == "Collation" _[verified]_ — returned `"Collation"`
  - <a id="/functions/SlotType/verify/1/row/5"></a>`"NotACapability"` == "" _[verified]_ — returned `""`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

<a id="/declarations/function/49734361706162696c6974794f6e6c7954797065"></a>

### `private pure IsCapabilityOnlyType`(typeName: `String`): `Boolean`

Whether a built-in type exists only as a synthesized capability slot.

**Rule:** `typeName == "Collation"`

**Verified behaviors:**

- **only Collation is capability-only** _[verified]_ — listed examples checked
  - <a id="/functions/IsCapabilityOnlyType/verify/1/row/1"></a>`"Collation"` == true _[verified]_ — returned a value
  - <a id="/functions/IsCapabilityOnlyType/verify/1/row/2"></a>`"Instant"` == false _[verified]_ — returned a value
  - <a id="/functions/IsCapabilityOnlyType/verify/1/row/3"></a>`"Uuid"` == false _[verified]_ — returned a value
  - <a id="/functions/IsCapabilityOnlyType/verify/1/row/4"></a>`"String"` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.CapabilityPolicy.IsCapabilityOnlyType` ["only Collation is capability-only", row 1](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/IsCapabilityOnlyType/verify/1/row/1), `Trulic.Compiler.Analysis.CapabilityPolicy.IsCapabilityOnlyType` ["only Collation is capability-only", row 2](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/IsCapabilityOnlyType/verify/1/row/2), `Trulic.Compiler.Analysis.CapabilityPolicy.IsCapabilityOnlyType` ["only Collation is capability-only", row 3](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/IsCapabilityOnlyType/verify/1/row/3), `Trulic.Compiler.Analysis.CapabilityPolicy.IsCapabilityOnlyType` ["only Collation is capability-only", row 4](Trulic.Compiler.Analysis.CapabilityPolicy.md#/functions/IsCapabilityOnlyType/verify/1/row/4)

## Verification work

- `Trulic.Compiler.Analysis.CapabilityPolicy.DeclaredCapability` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 9, Trace 1, Boundary 5, Draw 9. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.CapabilityPolicy.SlotType` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Boundary 7, Draw 12. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.CapabilityPolicy.IsCapabilityOnlyType` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 4, Boundary 3, Draw 13. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.CapabilityPolicy.DeclaredCapabilities` arguments · routine check · checked the full admitted domain. Population 1 before admission. Distinct inputs 1 of 1, checked 1, excluded 0, lost 0. Evaluator calls 1. Evaluator only. Sources Example 1. Independent draws 0. Generator 5, seed 42.
- Exploration · questions 4, failures 0, unresolved 3.
- Inputs from the budget 49. Evaluator calls 49, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 8 outcomes · 8 by rows · CC 10

**Mutation:** 1 change · 1 caught by examples

## Trust

No trust entries.

