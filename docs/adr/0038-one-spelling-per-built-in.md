---
status: accepted
date: 2026-10-22
---

# One whole number, and one spelling per built-in

Trulic had four whole-number types: `Integer`, `Int64`, `Int32` and `Byte`. No
example, sample or stdlib module used more than `Integer`. The three narrower
widths owned most of the number rules in the language reference and the
changelog: implicit widening `Byte → Int32 → Integer`, an `Integer` that does
not fit an `Int32` slot, a constant judged at the slot's width, a second range
for `TRULIC2054`, `b + 1` typed as an `Int32`, a list that converts no element
between widths, fold seeds at the slot's width and constant narrowing of a
`let` beside an `Int32` (#1211). #1120 stayed open because two widths met in
one expression.

`Int64` named the same host type as `Integer`, and §3.1 called the two "not
interchangeable". `DateTime` was a civil label with no zone (ADR-0029), but a
.NET reader expects a point in time from that name, so §3.1 explained the gap
in prose and `TRULIC2115` guarded it.

The reasons C# has `byte`, `short`, `int`, `long` and the unsigned widths are
memory layout, hardware and wire formats, bit arithmetic and wrap-around. None
of them applies to a rule core that refuses overflow (ADR-0008) and owns no
buffers (`Bytes` is its own type, ADR-0033).

## Decision

**`Integer` is the only whole number.** It lowers to `long` at every slot,
field, parameter and return. A narrower range is a `check` clause on an alias,
which the generated constructor runs and a proof reads. Where a host API needs
an `int` or a `byte`, the host adapter casts, and the alias's check has already
bounded the value:

```trulic ignore
type WireId: Integer
  check value >= 0 && value <= 2147483647 rejects WireIdOutOfRange("a wire id is 32 bits")

extern Lookup(id: WireId): Option<Customer>
// generated:  public readonly record struct WireId(long Value);   // the check runs in the constructor
// adapter:    repo.Find((int)id.Value)                             // safe: the check bounds it
```

`Bytes.get` gives an `Option<Integer>` in 0..255, and an element of a `Bytes`
literal, `[0x00, 0xff]`, is judged as a constant in 0..255 (`TRULIC2142`).

**`DateTime` is spelled `LocalDateTime`.** The type, its host mapping
(`System.DateTime` with `Kind.Unspecified`), its literal forms and its boundary
parsing do not change. Only the name moves, to one that says it is a label.

**Each built-in has exactly one spelling.** `Integer`, `Decimal`, `Rational`, `Boolean` and
`String` stay as words; there is no `Int`, `Bool` or `Text`. `Uuid` stays; there
is no `Guid`. A known foreign spelling in a type position, or as a literal
constructor head, is the error `TRULIC2159`, and the message names the Trulic
type to write. The table is `TypeSpellingPolicy.trulic`:

| Written | The error says |
| :--- | :--- |
| `Int64`, `Int32`, `Byte`, `int`, `long`, `short`, `uint`, `ulong` | write `Integer`; bound it with a `check` clause |
| `DateTime` | it names no zone; write `LocalDateTime`, or `Instant` for a point in time |
| `Guid` | write `Uuid` |
| `string`, `bool`, `decimal` | write `String`, `Boolean`, `Decimal` |
| `double`, `float` | Trulic has no floating point (ADR-0007); write `Rational` for exact arithmetic, or `Decimal` for bounded storage (ADR-0044) |

A declaration of one of those names is the author's own and wins, as a
declaration of a built-in scalar's name does. `trulic compile fix` renames
`DateTime` to `LocalDateTime`, because the new name means what the old one
meant. A width gets no fix, because the bound is the author's to state.

**Rejected: keeping `Int32` as an alias of `Integer` for interop.** Two
spellings for one type is what this decision removes, and a `check` clause
states the range the rule cares about.

## Consequences

- The width rules leave with the widths. `TRULIC2115` keeps the scalar-kind
  cases and refuses implicit numeric narrowing under ADR-0044.
  `TRULIC2142` refuses a whole-number constant past the 64-bit range, naming
  `Decimal`, and a `Bytes` literal element that is not a constant in 0..255.
  `TRULIC2054` reads
  one range. The `Int32` slot rule, the constant-narrowing emit, the per-width
  signed minimum, the width join of the host arithmetic type and the `Byte`
  arithmetic rule are deleted.
- #1120 cannot occur: there is one width, so no expression mixes two.
- No Trulic type depends on a host width any more, which helps a second host
  (#19).
- The sentence of ADR-0008 that names `Int64` as `Integer`'s explicit spelling
  and `Int32` as a second lowering is superseded here. ADR-0008's split between
  a bounded Integer representation remains; ADR-0044 amends proof inputs and checked-operation obligations.
- ADR-0029's zoneless `DateTime` is this ADR's `LocalDateTime`.
- A system that used a width keeps compiling only after its author writes
  `Integer` and, where the domain has one, the bound. The pointing error names
  both.

## Related

- **ADR-0007** — no floating-point types. It stands; `double` and `float` point
  at exact arithmetic and bounded storage choices under ADR-0044.
- **ADR-0008** — bounded Integer inputs and checked operations, amended by ADR-0044.
  This ADR supersedes its width sentence.
- **ADR-0029** — the time model. `LocalDateTime` is its zoneless label.
- **ADR-0033** — `Bytes` is an immutable value type, so no buffer needs a byte
  width.
- **#1246** — the decision and its plan. **#1120** — closed by it.
