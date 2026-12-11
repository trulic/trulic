---
status: accepted
date: 2026-09-04
amended: 2026-12-10
supersedes: 0020
---

# `Bytes` is an immutable value type

[ADR-0020](0020-bytes-compares-by-content.md) made `Bytes` compare by content
and left the representation alone: `Bytes` lowered to a bare `byte[]`. That
statement is superseded. Content equality on a mutable array is a half-value —
the value answers correctly and then changes underneath the answer.

A host array reached the domain by REFERENCE. A shape built from one held the
caller's array, so a write to that array after construction changed the shape's
`Equals` and its `GetHashCode`. A `with` clone shared the array with its
original. `pure Same(d: Bytes): Bytes { return d; }` handed the caller its own
array back. An alias wrapper, a `TrulicList`, an `Option` and the boundary
parser each held the same reference.

The purity gate did not close it. TRULIC3011 bans ambient reads, `unsafe` and
mutable statics; it never asked whether an implementation writes through its
own parameter. Three extern bodies — `data[0] = 0; return data;`,
`Array.Reverse(data)` and `Array.Clear(data, 0, data.Length)` — passed the gate
with zero diagnostics.

The representation also gave `Bytes` the wrong members. `.reverse` and `.take`
on a `Bytes` receiver passed analysis and lowered to `TrulicList.From(…)`,
which no `Bytes` slot accepts. The program reached Roslyn as CS0029 with
Analysis clean, which breaks the guarantee in `README.md` that accepted
source compiles.

`README.md` states the rule this ADR serves: *a value never changes after it
exists, and what crosses the host boundary, in either direction, is copied or
read-only.* The sections below are the mechanism for `Bytes` and for the
host-facing result types the boundary returns.

## Decision

**`Bytes` lowers to `Trulic.Runtime.TrulicBytes`, a readonly struct over an
`ImmutableArray<byte>`.** `default(TrulicBytes)` is the empty value, the shape
`TrulicList` already uses for its backing store.

**The type closes aliasing in both directions.** Every host array that crosses
in is copied — `From(byte[])` and `From(ReadOnlySpan<byte>)` — so no caller
keeps a handle on a value. Every read hands back a read-only view or a fresh
copy. The type declares no conversion to or from `byte[]`: a conversion out
would defeat the second half, and one in would make an aliasing construction
implicit.

**A read-only view is read-only against the type system.** `MemoryMarshal`
reaches the backing array through `AsSpan()` or `Memory`, and `Unsafe` reaches
it through either. Both are already on `Purity/BannedSymbols.txt` — `Unsafe` by
type, `MemoryMarshal` under the whole `System.Runtime.InteropServices`
namespace — so an `extern` implementation, the one host code a Trulic build
compiles and checks, cannot take that route. A host outside the gate defeats it
deliberately, exactly as it defeats the generated nullable annotations. The
guarantee is what a Trulic build enforces, not a claim about arbitrary C#.

netstandard2.0 has no `ImmutableCollectionsMarshal`, so there is no true
no-copy adoption to keep private. `FromHex` builds straight into the immutable
builder. `FromUtf8` encodes into an array and copies that array in, exactly as
a host array crossing the boundary does.

**An extern implementation takes and returns the value type.** Never a
`byte[]`, and never a span. The copy happens inside `TrulicBytes.From` when an
implementation builds its result, and a BCL primitive reads its input through
`data.AsSpan()`. This is what closes the purity gate's blind spot: an
implementation has no writable view to write through, and the three bodies
above no longer compile. `MemoryMarshal` and `Unsafe` are already on
`Purity/BannedSymbols.txt`, so the reinterpretation route is closed too.

**The host ABI is `AsSpan()` + `Memory` + `ToArray()`.** `AsSpan()` allocates
nothing and grants no write; `Memory` (`ReadOnlyMemory<byte>`) serves an
asynchronous host API, which cannot hold a `ReadOnlySpan<byte>`; `ToArray()`
gives a caller that needs its own array a copy it owns.

**There is NO runtime length cap.** A cap would be a number the language
invented, wrong for every domain that did not choose it, and it would turn a
legal value into a defect at a boundary no rule named. A domain that needs a
bound states it where the rest of its rules live — an alias `check` on
`value.length`, which rejects into the domain's own error. The boundary parser
reports `InvalidLength` only where such a check exists.

**The value carries the members a value has.** `length`, `get`, `contains`,
`take`, `drop` and `reverse` lower through the type, and the three truncations
give a `Bytes` back. Every other intrinsic on a `Bytes` receiver is refused as
TRULIC2118, and so is a carried member spelled at an arity it does not take, in
both spellings — the call and the parenless one. An argument of the wrong TYPE
is a different rule: the member table states the `Integer` slot and the
narrowing rule reports it, as TRULIC2076 for a division result and TRULIC2115
for a wider scalar.
`Analysis.BytesMembers` owns that table and the refusal is derived from it, so
a name added to the intrinsic vocabulary is refused on a byte string with no
edit. The call-spelled time members are subtracted: `TemporalMemberAnalyzer`
already refuses them and says where each one lives, and one mistake earns one
report.

**The receiver decides, and the binder types it.** An alias over `Bytes`
carries the same members, so the lowering peels the alias wrapper — C# applies
no user-defined conversion to an invocation's receiver, and a chain exceeds the
one conversion a static helper's argument gets. The typing pass (`HirTyping`) types each
member's result, so a member applied to another member's result knows its own
receiver is still a byte string.

**The rule reaches the receivers the binder types, and declines the rest.
Typedness is INHERITED.** A parameter and an alias chain of any depth are typed
at the root, and so is a field read inside its own shape's `check`, one member
per SEGMENT — a dotted name's prefix is no node, so it can carry no lowering.
An index into a declared `List<T>` carries `T`. Collection callbacks and results
carry the roles selected by their intrinsic contract, including fold seeds,
reduce elements, mapped results, and map keys or values. A `let` and a field hop inherit
the type beneath them. A call result takes the callee's declared return type,
whatever its argument was. An `if`, `match`, or decision-table result carries
its type only when every branch or row resolves to the same owned type,
including nested arguments. Each match arm and table row is read in the binding
environment established by its pattern. A user UFCS call supplies a result only
when its visible function, arity, and owned receiver slot resolve. The roots the
binder does not type include an unowned lambda parameter, a match arm payload
over an untyped subject, a branch join whose types are unknown or different,
and a qualified value with no owned declaration or example; on one of those no
site is recorded and no diagnostic is written. A `with` expression preserves
its base's owned type. Established operators preserve built-in result identity,
and numeric list literals use the exact conversion lattice (ADR-0044).
Declining is the rule
(`AGENTS.md`: determine positively, or decline) — the fault is not the silence
but what fills it. A site no rule claims is answered by the emitter's member
fallthrough, which writes the Trulic name into C# as a positive claim rather
than a decline. That mechanism is issue **#810**; `byte[]` hid it, because the
collection lowering it fell into happened to bind, and `TrulicBytes` exposes
it. This change covers same-owned-type `if`, `match`, and decision-table
results. A known intrinsic whose argument conversion plan is incomplete stops
emission explicitly instead of using the member fallthrough. Closing #810
extends this rule to every remaining provenance. Each form is recorded as a
`probes/961-receiver-*` entry
and baselined on the provenance axes of `BytesReceiverGridTests`, so closing
#810 turns those remaining cells red and moves them. One axis is the receiver's node
KIND, and its population is derived from the kinds the emitter lowers; the
other is the provenance ROOT, which a node kind cannot answer because typedness
is inherited. The classification of each derived kind is enumerated, because it
is a measurement per kind; the population is not.

## Consequences

This changes the behaviour of programs that compile today, and the ABI of every
host that holds a generated type.

- A host constructing a generated record passes a `TrulicBytes`, not a
  `byte[]`. `TrulicBytes.From(array)` is the one step to add.
- An extern implementation's signature changes. A `byte[]` parameter no longer
  binds to the generated partial declaration, which is a compile error naming
  both halves rather than a silent behaviour change.
- A value built from a host array no longer tracks that array. A host that
  relied on writing through it after construction now sees the value it built.
- `.take`, `.drop` and `.reverse` on a `Bytes` receiver compile and give a
  `Bytes`. The other intrinsics stop compiling; on a receiver the binder types
  they report TRULIC2118, and on one it does not they report nothing and reach
  the host — the decline the paragraph above states.
- `Standard.Security` returns the fixed-length aliases `Standard.Digests`
  declares, so a caller holding a hash holds a type that states its length.

`TrulicEquality` and `InvariantFormat` lose their `byte[]` branches: the value
answers equality, hashing and rendering itself, so the seams hold no per-type
rule. ADR-0020's decision stands — value equality lives in the emitted type —
and only its statement about the representation is superseded.

## Enforcement

`DeclaredEqualityGateTests` still asks the emitted program whether two equal
values compare equal, and it needs no change: the name it reflects is the same.

The immutability claim is a round-trip, because no signature can state it.
`BytesValueSemanticsE2ETests` builds a shape field, a `with` clone and a
returning function from a host array, mutates that array afterwards, and
asserts the value, its `Equals` and its `GetHashCode` are unchanged.
`TrulicBytesTests` pins the same property on the type, plus the absence of any
array conversion and of any ordering, by reading the type's own members.
`PurityGateTests.AnImplReachingThroughAReadOnlyView_FiresTrulic3011` pins the
half a type cannot carry: the ban that keeps an implementation off the backing
array.

`PurityGateTests.AnImplTakingAWritableArray_DoesNotCompile` and
`AMutatingImplBody_DoesNotCompile` pin the exact host error each of the three
mutating bodies now produces, so the closure is a red test rather than a claim.

`BytesReceiverGridTests` crosses the WHOLE intrinsic vocabulary against a
`Bytes` receiver, deriving its axis from `IntrinsicMemberCalls.All`, and
crosses the carried half against the RECEIVER axis — raw, an alias, an alias
chain — because the peel is the discriminator the lowering turns on. A name
added to the vocabulary joins the grid with no edit: it either carries a
lowering, is refused here, or belongs to the time members' own analyzer, and
one assertion holds the four buckets to the whole vocabulary.
