# Module: Trulic.Compiler.Lowering.ConstructorPolicy

[Source file](../../src/Trulic.Compiler/Lowering/ConstructorPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Scenarios

- a value precedes the two Zone calls · `ConstructorsOf` · verified

**Evidence in this build** · source `ae7f33a8fe28`

- **Build:** passed
- **Examples:** 2 passed ([ConstructorsOf](Trulic.Compiler.Lowering.ConstructorPolicy.md#/declarations/function/436f6e7374727563746f72734f66) 2)
- **Claims about all inputs:** none
- **Outcomes:** no branch outcomes to cover
- **Would we notice a change?** [1 change](Trulic.Compiler.Lowering.ConstructorPolicy.md#/evidence) · 1 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/const/4d656d62657273"></a>

### `private const Members`

**Type:** List\<[BuiltInMember](Trulic.Compiler.Lowering.ConstructorPolicy.md#/declarations/shape/4275696c74496e4d656d626572)\>

**Defined as:** `[BuiltInMember { Owner: "List", Name: "Range", Call: Some(IntrinsicConstructorKind.ListRange), Arity: Some(2), Denotes: None }, BuiltInMember { Owner: "Integer", Name: "tryParse", Call: Some(IntrinsicConstructorKind.IntegerTryParse), Arity: Some(1), Denotes: None }, BuiltInMember { Owner: "Decimal", Name: "tryParse", Call: Some(IntrinsicConstructorKind.DecimalTryParse), Arity: Some(1), Denotes: None }, BuiltInMember { Owner: "List", Name: "Repeat", Call: Some(IntrinsicConstructorKind.ListRepeat), Arity: Some(2), Denotes: None }, BuiltInMember { Owner: "Bytes", Name: "FromHex", Call: Some(IntrinsicConstructorKind.BytesFromHex), Arity: None, Denotes: Some("Bytes") }, BuiltInMember { Owner: "Bytes", Name: "FromString", Call: Some(IntrinsicConstructorKind.BytesFromString), Arity: None, Denotes: Some("Bytes") }, BuiltInMember { Owner: "Bytes", Name: "Empty", Call: None, Arity: Some(0), Denotes: Some("Bytes") }, BuiltInMember { Owner: "Uuid", Name: "Empty", Call: None, Arity: Some(0), Denotes: Some("Uuid") }, BuiltInMember { Owner: "Zone", Name: "Utc", Call: None, Arity: Some(0), Denotes: Some("Zone") }, BuiltInMember { Owner: "Zone", Name: "FixedOffset", Call: Some(IntrinsicConstructorKind.ZoneFixedOffset), Arity: Some(2), Denotes: Some("Zone") }, BuiltInMember { Owner: "Zone", Name: "Of", Call: Some(IntrinsicConstructorKind.ZoneOf), Arity: Some(1), Denotes: Some("Zone") }, BuiltInMember { Owner: "CalendarDuration", Name: "Of", Call: Some(IntrinsicConstructorKind.CalendarDurationOf), Arity: Some(3), Denotes: Some("CalendarDuration") }, BuiltInMember { Owner: "CalendarDuration", Name: "Years", Call: Some(IntrinsicConstructorKind.CalendarDurationYears), Arity: Some(1), Denotes: Some("CalendarDuration") }, BuiltInMember { Owner: "CalendarDuration", Name: "Months", Call: Some(IntrinsicConstructorKind.CalendarDurationMonths), Arity: Some(1), Denotes: Some("CalendarDuration") }, BuiltInMember { Owner: "CalendarDuration", Name: "Days", Call: Some(IntrinsicConstructorKind.CalendarDurationDays), Arity: Some(1), Denotes: Some("CalendarDuration") }]`

<a id="/declarations/enum/496e7472696e736963436f6e7374727563746f724b696e64"></a>

### `private enum IntrinsicConstructorKind`

| Member | Value | Wire string |
|---|---|---|
| `ListRange` | 0 | `ListRange` |
| `IntegerTryParse` | 1 | `IntegerTryParse` |
| `DecimalTryParse` | 2 | `DecimalTryParse` |
| `ListRepeat` | 3 | `ListRepeat` |
| `BytesFromHex` | 4 | `BytesFromHex` |
| `BytesFromString` | 5 | `BytesFromString` |
| `ZoneFixedOffset` | 6 | `ZoneFixedOffset` |
| `ZoneOf` | 7 | `ZoneOf` |
| `CalendarDurationOf` | 8 | `CalendarDurationOf` |
| `CalendarDurationYears` | 9 | `CalendarDurationYears` |
| `CalendarDurationMonths` | 10 | `CalendarDurationMonths` |
| `CalendarDurationDays` | 11 | `CalendarDurationDays` |

<a id="/declarations/shape/4275696c74496e4d656d626572"></a>

### `private shape BuiltInMember`

A value has no call. The Bytes analyzer checks its own literal arguments.
List.Repeat gets its result type from the repeated item.

| Field | Type |
|-------|------|
| `Owner` | `String` |
| `Name` | `String` |
| `Call` | Option\<[IntrinsicConstructorKind](Trulic.Compiler.Lowering.ConstructorPolicy.md#/declarations/enum/496e7472696e736963436f6e7374727563746f724b696e64)\> |
| `Arity` | `Option<Integer>` |
| `Denotes` | `Option<String>` |

<a id="/declarations/function/436f6e7374727563746f72734f66"></a>

### `private pure ConstructorsOf`(owner: `String`): List\<[BuiltInMember](Trulic.Compiler.Lowering.ConstructorPolicy.md#/declarations/shape/4275696c74496e4d656d626572)\>

**Rule:** `Members.filter(item => item.Owner == owner)`

**Reads constants:** [Trulic.Compiler.Lowering.ConstructorPolicy.Members](Trulic.Compiler.Lowering.ConstructorPolicy.md#/declarations/const/4d656d62657273)

**Verified behaviors:**

- **a value precedes the two Zone calls** _[verified]_ — listed examples checked
  - <a id="/functions/ConstructorsOf/verify/1/row/1"></a>`"Zone"` == [BuiltInMember { Owner: "Zone", Name: "Utc", Call: None, Arity: Some(0), Denotes: Some("Zone") }, BuiltInMember { Owner: "Zone", Name: "FixedOffset", Call: Some(IntrinsicConstructorKind.ZoneFixedOffset), Arity: Some(2), Denotes: Some("Zone") }, BuiltInMember { Owner: "Zone", Name: "Of", Call: Some(IntrinsicConstructorKind.ZoneOf), Arity: Some(1), Denotes: Some("Zone") }] _[verified]_ — returned a value
  - <a id="/functions/ConstructorsOf/verify/1/row/2"></a>`"zone"` == [] — inferred: `[]: List<BuiltInMember>` _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Lowering.ConstructorPolicy.ConstructorsOf` ["a value precedes the two Zone calls", row 1](Trulic.Compiler.Lowering.ConstructorPolicy.md#/functions/ConstructorsOf/verify/1/row/1), `Trulic.Compiler.Lowering.ConstructorPolicy.ConstructorsOf` ["a value precedes the two Zone calls", row 2](Trulic.Compiler.Lowering.ConstructorPolicy.md#/functions/ConstructorsOf/verify/1/row/2)

## Verification work

- `Trulic.Compiler.Lowering.ConstructorPolicy.ConstructorsOf` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 2, Boundary 2, Draw 8. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 1, failures 0, unresolved 1.
- Inputs from the budget 10. Evaluator calls 10, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

## Trust

No trust entries.

